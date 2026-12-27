using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Watted.Core
{
    /// <summary>
    /// Aktualizacja z programu: pobiera instalator z wydania na GitHubie (tylko z repozytorium Watted),
    /// sprawdza rozmiar i sumę SHA-256 podaną przez GitHub, a potem uruchamia go po zamknięciu Watted.
    /// Instalator zachowuje wybrane wcześniej moduły i po instalacji uruchamia Watted ponownie.
    /// </summary>
    public static class UpdateInstaller
    {
        public sealed class UpdateException : Exception
        {
            public UpdateException(string key, string? detail = null) : base(detail ?? key) { Key = key; }
            public string Key { get; }
        }

        private static readonly Lazy<HttpClient> Http = new(() =>
        {
            var h = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("Watted/" + UpdateChecker.Current.ToString(3));
            return h;
        });

        private static string Folder => Path.Combine(Path.GetTempPath(), "Watted-update");

        private const string UninstallKey =
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{6E1B8C2A-4F7D-4C1E-9A3B-57D2E0B9F1A4}_is1";

        /// <summary>
        /// Ta kopia została zainstalowana instalatorem (a nie rozpakowana z wersji portable).
        /// Tylko wtedy aktualizacja przez instalator ma sens - inaczej powstałaby druga kopia w Program Files.
        /// </summary>
        public static bool IsInstalledCopy()
        {
            try
            {
                using var hive = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64);
                using var key = hive.OpenSubKey(UninstallKey);
                return key?.GetValue("InstallLocation") is string loc && SameFolder(loc, AppContext.BaseDirectory);
            }
            catch { return false; }
        }

        internal static bool SameFolder(string a, string b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
            try
            {
                static string N(string p) => Path.GetFullPath(p.Trim().Trim('"')).TrimEnd('\\', '/');
                return string.Equals(N(a), N(b), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>Pobiera instalator; zwraca ścieżkę sprawdzonego pliku. progress: 0..1.</summary>
        public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken ct)
        {
            if (info.SetupUrl is not { } url || !url.StartsWith("https://github.com/KYOT8/Watted/releases/download/", StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("UpNoSetup");
            try { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); } catch { }
            Directory.CreateDirectory(Folder);
            string path = Path.Combine(Folder, $"Watted-Setup-{info.Version.ToString(3)}.exe");
            string temp = path + ".download";
            try
            {
                using (var res = await Http.Value.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    res.EnsureSuccessStatusCode();
                    long total = res.Content.Headers.ContentLength ?? info.SetupSize;
                    if (total > 600L << 20) throw new UpdateException("UpBadFile");
                    await using var src = await res.Content.ReadAsStreamAsync(ct);
                    await using var dst = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None);
                    var buf = new byte[1 << 16];
                    long done = 0;
                    int n;
                    while ((n = await src.ReadAsync(buf, ct)) > 0)
                    {
                        await dst.WriteAsync(buf.AsMemory(0, n), ct);
                        done += n;
                        if (done > 600L << 20) throw new UpdateException("UpBadFile");
                        if (total > 0) progress?.Report(Math.Min(1, done / (double)total));
                    }
                }
                var len = new FileInfo(temp).Length;
                if (info.SetupSize > 0 && len != info.SetupSize) throw new UpdateException("UpBadFile");
                if (info.SetupSha256 != null)
                {
                    string hash;
                    await using (var fs = File.OpenRead(temp))
                        hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
                    if (!hash.Equals(info.SetupSha256, StringComparison.OrdinalIgnoreCase)) throw new UpdateException("UpBadFile");
                }
                else Log.Write("Update: release has no SHA-256 digest, size checked only");
                File.Move(temp, path, overwrite: true);
                Log.Write($"Update downloaded: {Path.GetFileName(path)} ({len} B)");
                return path;
            }
            catch (UpdateException) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { throw new UpdateException("UpDownloadFailed", ex.Message); }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
        }

        /// <summary>
        /// Uruchamia instalator kilka sekund po zamknięciu Watted (instalator nie może wystartować,
        /// dopóki program działa). /RELAUNCH = po cichej instalacji uruchom Watted ponownie.
        /// </summary>
        public static bool RunAfterExit(string setupPath)
        {
            if (!File.Exists(setupPath)) return false;
            try
            {
                string q(string s) => "\"" + s + "\"";
                // ping zamiast timeout: działa także bez konsoli
                string cmd = "ping -n 5 127.0.0.1 >nul & start \"\" " + q(setupPath) +
                             " /SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH";
                Process.Start(new ProcessStartInfo("cmd.exe", "/c " + cmd)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = Path.GetTempPath(),
                });
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("Update run", ex);
                return false;
            }
        }
    }
}
