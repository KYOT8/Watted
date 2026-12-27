using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Watted.Core;

namespace Watted.Module.Tests.Bench
{
    public sealed class GpuAdapter
    {
        public int Index { get; init; }
        public string Name { get; init; } = "";
        public long DedicatedMB { get; init; }
        public long SharedMB { get; init; }
        public uint VendorId { get; init; }
    }

    public sealed class GpuBenchResult
    {
        public string Name { get; set; } = "";
        public double Fp32 { get; set; }
        public double Fp64 { get; set; } = -1;
        public double MemGBs { get; set; }
    }

    /// <summary>
    /// Strona Watted: uruchamia proces testu grafiki (ten sam plik .exe z "--gpu-worker") i czyta jego wyniki.
    /// Błąd sterownika albo reset karty kończy tylko ten proces - Watted dostaje kod wyjścia i pokazuje komunikat.
    /// </summary>
    public sealed class GpuClient : IDisposable
    {
        private Process? _proc;
        private volatile bool _done, _eof, _exited;
        private int _exitRaised;

        /// <summary>Wiersz od procesu (rozbity na pola). Wywoływane z wątku tła.</summary>
        public event Action<string[]>? Line;

        /// <summary>Proces się zakończył: (kod wyjścia, czy wysłał DONE). Wywoływane raz, z wątku tła.</summary>
        public event Action<int, bool>? Exited;

        public bool Running => _proc != null;

        /// <summary>Tylko do testów: inny program zamiast Watted.exe.</summary>
        internal static string? ExeOverride { get; set; }

        /// <summary>Start procesu. Wyjątek, gdy nie da się go uruchomić.</summary>
        public void Start(string mode, int adapter = 0, int seconds = 0)
        {
            if (_proc != null) throw new InvalidOperationException("already running");
            string exe = ExeOverride ?? Environment.ProcessPath ?? throw new InvalidOperationException("no process path");
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
                StandardOutputEncoding = new UTF8Encoding(false),
            };
            psi.ArgumentList.Add(GpuWorker.Argument);
            psi.ArgumentList.Add(mode);
            psi.ArgumentList.Add("--adapter=" + adapter.ToString(CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("--seconds=" + seconds.ToString(CultureInfo.InvariantCulture));
            psi.ArgumentList.Add("--parent=" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

            _done = _eof = _exited = false;
            _exitRaised = 0;
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) =>
            {
                if (e.Data == null) { _eof = true; RaiseExit(p); return; } // koniec strumienia
                var fields = e.Data.Split('|');
                if (fields.Length == 0 || fields[0].Length == 0) return;
                if (fields[0] == "DONE") _done = true;
                try { Line?.Invoke(fields); } catch (Exception ex) { Log.Write("GPU line", ex); }
            };
            p.Exited += (_, _) => { _exited = true; RaiseExit(p); };
            _proc = p;
            try
            {
                if (!p.Start()) throw new InvalidOperationException("Process.Start failed");
                p.BeginOutputReadLine();
            }
            catch
            {
                _proc = null;
                p.Dispose();
                throw;
            }
        }

        private void RaiseExit(Process p)
        {
            // koniec procesu zgłaszamy dopiero, gdy proces się zakończył I przeczytaliśmy całe jego wyjście
            // (zdarzenia przychodzą w dowolnej kolejności, a ostatni wiersz to DONE)
            if (!_eof || !_exited) return;
            if (Interlocked.Exchange(ref _exitRaised, 1) == 1) return;
            int code;
            try { code = p.ExitCode; }
            catch { code = -1; }
            _proc = null;
            try { Exited?.Invoke(code, _done); } catch (Exception ex) { Log.Write("GPU exit", ex); }
            try { p.Dispose(); } catch { }
        }

        public void Stop()
        {
            var p = _proc;
            if (p == null) return;
            try
            {
                if (!p.HasExited) p.Kill(entireProcessTree: true);
            }
            catch (Exception ex) { Log.Write("GPU stop", ex); }
        }

        public void Dispose() => Stop();

        /// <summary>Opis kodu wyjścia procesu, który skończył się bez DONE (np. 0xC0000005 = błąd w sterowniku).</summary>
        public static string ExitCodeText(int code) => code < 0 || code > 255 ? $"0x{code:X8}" : code.ToString(CultureInfo.InvariantCulture);

        // ------------------------------------------------------------------ jednorazowe zadania

        /// <summary>Lista kart graficznych (osobny proces, ułamek sekundy).</summary>
        public static Task<List<GpuAdapter>> ListAsync(CancellationToken ct = default)
        {
            var tcs = new TaskCompletionSource<List<GpuAdapter>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var list = new List<GpuAdapter>();
            string? error = null;
            var c = new GpuClient();
            c.Line += f =>
            {
                if (f[0] == "ADAPTER" && f.Length >= 6)
                {
                    list.Add(new GpuAdapter
                    {
                        Index = ParseInt(f[1]),
                        DedicatedMB = ParseInt(f[2]),
                        SharedMB = ParseInt(f[3]),
                        VendorId = (uint)ParseInt(f[4]),
                        Name = string.Join("|", f.Skip(5)).Trim(),
                    });
                }
                else if (f[0] == "ERROR") error = f.Length > 1 ? f[1] : "?";
            };
            c.Exited += (code, done) =>
            {
                if (done) tcs.TrySetResult(list);
                else tcs.TrySetException(new GpuException(error ?? "exit " + ExitCodeText(code)));
            };
            ct.Register(() => { c.Stop(); tcs.TrySetCanceled(); });
            // samo uruchomienie procesu potrafi trwać (antywirus) - nie w wątku okna
            Task.Run(() =>
            {
                try { c.Start("list"); }
                catch (Exception ex) { tcs.TrySetException(ex); }
            });
            _ = Task.Delay(20000).ContinueWith(_ =>
            {
                if (tcs.Task.IsCompleted) return;
                c.Stop();
                tcs.TrySetException(new GpuException("timeout"));
            }, TaskScheduler.Default);
            return tcs.Task;
        }

        /// <summary>Benchmark karty: FP32, FP64 i pamięć. progress dostaje nazwę etapu po każdym wyniku.</summary>
        public static Task<GpuBenchResult> BenchAsync(int adapter, Action<string>? progress, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<GpuBenchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var r = new GpuBenchResult();
            string? error = null;
            var c = new GpuClient();
            c.Line += f =>
            {
                switch (f[0])
                {
                    case "READY" when f.Length > 1:
                        r.Name = f[1];
                        progress?.Invoke("ready");
                        break;
                    case "RESULT" when f.Length > 2:
                        double v = ParseDouble(f[2]);
                        if (f[1] == "fp32") r.Fp32 = v;
                        else if (f[1] == "fp64") r.Fp64 = v;
                        else if (f[1] == "mem") r.MemGBs = v;
                        progress?.Invoke(f[1]);
                        break;
                    case "ERROR":
                        error = f.Length > 1 ? f[1] : "?";
                        break;
                }
            };
            c.Exited += (code, done) =>
            {
                if (ct.IsCancellationRequested) tcs.TrySetCanceled();
                else if (done) tcs.TrySetResult(r);
                else tcs.TrySetException(new GpuException(error ?? "exit " + ExitCodeText(code)));
            };
            ct.Register(() => c.Stop());
            try { c.Start("bench", adapter); }
            catch (Exception ex) { tcs.TrySetException(ex); }
            return tcs.Task;
        }

        public static int ParseInt(string s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;

        public static double ParseDouble(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;

        /// <summary>Czy błąd to "potrzebne uprawnienia administratora" (ERROR_ELEVATION_REQUIRED).</summary>
        public static bool IsElevationError(Exception ex) => ex is Win32Exception w && w.NativeErrorCode == 740;
    }
}
