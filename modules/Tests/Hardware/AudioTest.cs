using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using Watted.Core;
using Watted.UI;

namespace Watted.Module.Tests.Hardware
{
    /// <summary>
    /// Test dźwięku: głośniki (lewy, prawy, oba, przemiatanie 20 Hz - 20 kHz) i mikrofon (poziom na żywo,
    /// nagranie 5 s i odsłuch). Dźwięk generowany w programie, bez plików i bez sieci.
    /// </summary>
    public sealed class AudioTestVM : ObservableObject
    {
        private readonly TestsVM _owner;
        private System.Media.SoundPlayer? _player;
        private readonly DispatcherTimer _sweepTimer;
        private DateTime _sweepStart;
        private WaveIn? _mic;
        private readonly List<short> _recording = new();
        private short[]? _recorded;
        private DateTime _lastSignal = DateTime.MinValue, _micStarted;

        public AudioTestVM(TestsVM owner)
        {
            _owner = owner;
            PlayLeft = new RelayCommand(() => Play(Tone(left: true, right: false), "AuPlayingLeft"));
            PlayRight = new RelayCommand(() => Play(Tone(left: false, right: true), "AuPlayingRight"));
            PlayBoth = new RelayCommand(() => Play(Tone(left: true, right: true), "AuPlayingBoth"));
            PlaySweep = new RelayCommand(StartSweep);
            StopSound = new RelayCommand(StopPlayback);
            MicCommand = new RelayCommand(ToggleMic);
            RecordCommand = new RelayCommand(StartRecording, () => IsMicOn && !IsRecording);
            PlayRecording = new RelayCommand(PlayRec, () => _recorded != null && !IsRecording);
            _sweepTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _sweepTimer.Tick += (_, _) => UpdateSweep();
        }

        public RelayCommand PlayLeft { get; }
        public RelayCommand PlayRight { get; }
        public RelayCommand PlayBoth { get; }
        public RelayCommand PlaySweep { get; }
        public RelayCommand StopSound { get; }
        public RelayCommand MicCommand { get; }
        public RelayCommand RecordCommand { get; }
        public RelayCommand PlayRecording { get; }

        public ObservableCollection<ChoiceVM> Outputs { get; } = new();
        public bool ManyOutputs => Outputs.Count > 1;

        private string _outputName = "", _inputName = "", _playing = "", _micStatus = "", _peakText = "—";
        private double _level, _peakLevel;
        private bool _micOn, _recordingNow;
        public string OutputName { get => _outputName; private set => Set(ref _outputName, value); }
        public string InputName { get => _inputName; private set => Set(ref _inputName, value); }
        /// <summary>Co teraz gra (pusty = cisza).</summary>
        public string Playing { get => _playing; private set { if (Set(ref _playing, value)) Raise(nameof(IsPlaying)); } }
        public bool IsPlaying => _playing.Length > 0;
        public string MicStatus { get => _micStatus; private set { if (Set(ref _micStatus, value)) Raise(nameof(HasMicStatus)); } }
        public bool HasMicStatus => _micStatus.Length > 0;
        /// <summary>Poziom 0..1 (skala od -60 dB do 0 dB).</summary>
        public double Level { get => _level; private set => Set(ref _level, value); }
        public double PeakLevel { get => _peakLevel; private set => Set(ref _peakLevel, value); }
        public string PeakText { get => _peakText; private set => Set(ref _peakText, value); }
        public bool IsMicOn
        {
            get => _micOn;
            private set
            {
                if (!Set(ref _micOn, value)) return;
                Raise(nameof(MicButtonText));
                RecordCommand.Refresh();
                _owner.RunningChanged();
            }
        }
        public string MicButtonText => Loc.T(_micOn ? "AuMicStop" : "AuMicStart");
        public bool IsRecording
        {
            get => _recordingNow;
            private set
            {
                if (!Set(ref _recordingNow, value)) return;
                RecordCommand.Refresh();
                PlayRecording.Refresh();
            }
        }

        /// <summary>Lista wyjść i nazwy urządzeń (przy otwarciu sekcji).</summary>
        public void Refresh()
        {
            try
            {
                var outs = AudioDevices.Outputs();
                Outputs.Clear();
                foreach (var o in outs)
                {
                    var c = new ChoiceVM(o.Id, o.Name, o.IsDefault ? Loc.T("AuDefault") : "", OnOutput) { Icon = "IcoSpeaker" };
                    if (o.IsDefault) c.Select(true);
                    Outputs.Add(c);
                }
                Raise(nameof(ManyOutputs));
                OutputName = AudioDevices.DefaultName(capture: false) ?? Loc.T("AuNoDevice");
                InputName = AudioDevices.DefaultName(capture: true) ?? Loc.T("AuNoDevice");
            }
            catch (Exception ex) { Log.Write("Audio refresh", ex); }
        }

        private void OnOutput(ChoiceVM c)
        {
            foreach (var o in Outputs) if (!ReferenceEquals(o, c)) o.Select(false);
            if (AudioDevices.SetDefault(c.Id))
            {
                foreach (var o in Outputs) o.Sub = ReferenceEquals(o, c) ? Loc.T("AuDefault") : "";
                OutputName = c.Title;
            }
        }

        // ------------------------------------------------------------------ głośniki

        private const int Rate = 44100;
        private const double Amp = 0.3;   // ok. -10 dB - bez ryzyka głośnego trzasku w słuchawkach

        /// <summary>Ton 523 Hz (C5) przez 2 s z łagodnym narastaniem, w wybranych kanałach.</summary>
        private static byte[] Tone(bool left, bool right)
        {
            int n = Rate * 2;
            var pcm = new short[n * 2];
            for (int i = 0; i < n; i++)
            {
                double env = Math.Min(1, Math.Min(i, n - i) / (Rate * 0.08));
                // dwa szybkie "piknięcia" w każdej sekundzie - łatwiej usłyszeć, skąd dochodzi dźwięk
                double gate = (i % Rate) < Rate * 0.75 ? 1 : 0;
                short v = (short)(Math.Sin(2 * Math.PI * 523.25 * i / Rate) * Amp * env * gate * short.MaxValue);
                pcm[2 * i] = left ? v : (short)0;
                pcm[2 * i + 1] = right ? v : (short)0;
            }
            return Wav(pcm, 2);
        }

        private const double SweepSeconds = 14, SweepFrom = 20, SweepTo = 20000;

        /// <summary>Przemiatanie logarytmiczne 20 Hz - 20 kHz (oba kanały).</summary>
        private static byte[] Sweep()
        {
            int n = (int)(Rate * SweepSeconds);
            var pcm = new short[n * 2];
            double k = Math.Log(SweepTo / SweepFrom);
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / Rate;
                // faza dla częstotliwości rosnącej wykładniczo
                double phase = 2 * Math.PI * SweepFrom * SweepSeconds / k * (Math.Exp(t / SweepSeconds * k) - 1);
                double env = Math.Min(1, Math.Min(i, n - i) / (Rate * 0.05));
                short v = (short)(Math.Sin(phase) * Amp * env * short.MaxValue);
                pcm[2 * i] = v;
                pcm[2 * i + 1] = v;
            }
            return Wav(pcm, 2);
        }

        private static byte[] Wav(short[] samples, int channels, int rate = Rate)
        {
            using var ms = new MemoryStream(44 + samples.Length * 2);
            using var w = new BinaryWriter(ms);
            int bytes = samples.Length * 2;
            w.Write("RIFF"u8.ToArray()); w.Write(36 + bytes); w.Write("WAVE"u8.ToArray());
            w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)channels);
            w.Write(rate); w.Write(rate * channels * 2); w.Write((short)(channels * 2)); w.Write((short)16);
            w.Write("data"u8.ToArray()); w.Write(bytes);
            foreach (var s in samples) w.Write(s);
            w.Flush();
            return ms.ToArray();
        }

        private void Play(byte[] wav, string what)
        {
            StopPlayback();
            try
            {
                _player = new System.Media.SoundPlayer(new MemoryStream(wav));
                _player.Play();
                Playing = Loc.T(what);
                // napis znika po końcu dźwięku
                double seconds = (wav.Length - 44) / (double)Math.Max(1, BitConverter.ToInt32(wav, 28));
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds + 0.2) };
                var player = _player;
                t.Tick += (_, _) =>
                {
                    t.Stop();
                    if (ReferenceEquals(player, _player) && !_sweepTimer.IsEnabled) Playing = "";
                };
                t.Start();
            }
            catch (Exception ex)
            {
                Log.Write("Audio play", ex);
                Playing = "";
                MicStatus = Loc.F("AuPlayError", ex.Message);
            }
        }

        private void StartSweep()
        {
            Play(Sweep(), "AuPlayingSweep");
            _sweepStart = DateTime.Now;
            _sweepTimer.Start();
        }

        private void UpdateSweep()
        {
            double t = (DateTime.Now - _sweepStart).TotalSeconds;
            if (t >= SweepSeconds || !IsPlaying)
            {
                _sweepTimer.Stop();
                Playing = "";
                return;
            }
            double f = SweepFrom * Math.Exp(t / SweepSeconds * Math.Log(SweepTo / SweepFrom));
            Playing = Loc.F("AuSweepAt", f >= 1000 ? (f / 1000).ToString("0.0", Loc.Culture) + " kHz" : f.ToString("0", Loc.Culture) + " Hz");
        }

        private void StopPlayback()
        {
            _sweepTimer.Stop();
            try { _player?.Stop(); _player?.Dispose(); } catch { }
            _player = null;
            Playing = "";
        }

        // ------------------------------------------------------------------ mikrofon

        private void ToggleMic()
        {
            if (IsMicOn) { StopMic(); return; }
            try
            {
                _mic = new WaveIn(Rate);
                _mic.Data += OnMicData;
                _mic.Start();
                _micStarted = DateTime.Now;
                _lastSignal = DateTime.MinValue;
                IsMicOn = true;
                MicStatus = "";
                PeakLevel = 0;
                PeakText = "—";
                InputName = AudioDevices.DefaultName(capture: true) ?? Loc.T("AuNoDevice");
            }
            catch (Exception ex)
            {
                Log.Write("Mic start", ex);
                _mic?.Dispose();
                _mic = null;
                MicStatus = Loc.T("AuMicError");
            }
        }

        public void StopMic()
        {
            try { _mic?.Dispose(); } catch { }
            _mic = null;
            if (IsRecording) FinishRecording();
            IsMicOn = false;
            Level = 0;
        }

        private void StartRecording()
        {
            lock (_recording) _recording.Clear();
            IsRecording = true;
            MicStatus = Loc.T("AuRecording");
        }

        private void FinishRecording()
        {
            lock (_recording) _recorded = _recording.ToArray();
            IsRecording = false;
            MicStatus = Loc.T("AuRecorded");
            PlayRecording.Refresh();
        }

        private void PlayRec()
        {
            if (_recorded == null) return;
            Play(Wav(_recorded, 1), "AuPlayingRec");
        }

        /// <summary>Wątek nagrywania: 100 ms próbek.</summary>
        private void OnMicData(short[] buf, int count)
        {
            int peak = 0;
            double sum = 0;
            for (int i = 0; i < count; i++)
            {
                int a = Math.Abs((int)buf[i]);
                if (a > peak) peak = a;
                sum += (double)buf[i] * buf[i];
            }
            double rms = count > 0 ? Math.Sqrt(sum / count) / short.MaxValue : 0;
            double peakDb = peak > 0 ? 20 * Math.Log10(peak / (double)short.MaxValue) : double.NegativeInfinity;
            bool done = false;
            if (IsRecording)
            {
                lock (_recording)
                {
                    for (int i = 0; i < count; i++) _recording.Add(buf[i]);
                    done = _recording.Count >= Rate * 5;
                }
            }
            _owner.Ui.BeginInvoke(new Action(() =>
            {
                double db = rms > 0 ? 20 * Math.Log10(rms) : -100;
                Level = Math.Clamp((db + 60) / 60, 0, 1);
                double pl = double.IsNegativeInfinity(peakDb) ? 0 : Math.Clamp((peakDb + 60) / 60, 0, 1);
                if (pl > PeakLevel) PeakLevel = pl;
                else PeakLevel = Math.Max(pl, PeakLevel - 0.02);   // powolne opadanie wskaźnika szczytu
                if (peak > 30) _lastSignal = DateTime.Now;
                PeakText = double.IsNegativeInfinity(peakDb) ? "—" : peakDb.ToString("0", Loc.Culture) + " dB";
                if (done && IsRecording) FinishRecording();
                // cisza przez 3 s od włączenia: wyciszony mikrofon albo brak zgody w ustawieniach prywatności
                if (_lastSignal == DateTime.MinValue && (DateTime.Now - _micStarted).TotalSeconds > 3 && !HasMicStatus)
                    MicStatus = Loc.T("AuMicSilent");
                else if (_lastSignal != DateTime.MinValue && MicStatus == Loc.T("AuMicSilent"))
                    MicStatus = "";
            }));
        }

        public void Stop()
        {
            StopMic();
            StopPlayback();
        }

        public void Relocalize()
        {
            Raise(nameof(MicButtonText));
            Refresh();
        }
    }

    /// <summary>Nagrywanie z domyślnego mikrofonu (waveIn, 16 bit mono): bufory po 100 ms, wątek w tle.</summary>
    internal sealed class WaveIn : IDisposable
    {
        private const int Buffers = 4;
        private IntPtr _handle;
        private readonly IntPtr[] _headers = new IntPtr[Buffers];
        private readonly IntPtr[] _data = new IntPtr[Buffers];
        private readonly int _bytes;
        private readonly Thread _thread;
        private volatile bool _stop;

        public event Action<short[], int>? Data;

        public WaveIn(int rate)
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "Watted.Mic" };
            var fmt = new WaveFormat { Tag = 1, Channels = 1, Rate = rate, AvgBytes = rate * 2, Align = 2, Bits = 16, Size = 0 };
            int r = waveInOpen(out _handle, WaveMapper, ref fmt, IntPtr.Zero, IntPtr.Zero, 0 /* CALLBACK_NULL */);
            if (r != 0) { _handle = IntPtr.Zero; throw new InvalidOperationException("waveInOpen " + r); }
            _bytes = rate / 10 * 2;
            try
            {
                for (int i = 0; i < Buffers; i++)
                {
                    _data[i] = Marshal.AllocHGlobal(_bytes);
                    _headers[i] = Marshal.AllocHGlobal(HeaderSize);
                    for (int b = 0; b < HeaderSize; b++) Marshal.WriteByte(_headers[i], b, 0);
                    Marshal.WriteIntPtr(_headers[i], 0, _data[i]);
                    Marshal.WriteInt32(_headers[i], 8, _bytes);
                    Check(waveInPrepareHeader(_handle, _headers[i], HeaderSize));
                    Check(waveInAddBuffer(_handle, _headers[i], HeaderSize));
                }
            }
            catch
            {
                // urządzenie nie może zostać otwarte po nieudanym starcie (mikrofon zajęty do zamknięcia programu)
                Dispose();
                throw;
            }
        }

        private static void Check(int r) { if (r != 0) throw new InvalidOperationException("waveIn " + r); }

        public void Start()
        {
            Check(waveInStart(_handle));
            _thread.Start();
        }

        private void Loop()
        {
            var samples = new short[_bytes / 2];
            while (!_stop)
            {
                bool any = false;
                for (int i = 0; i < Buffers && !_stop; i++)
                {
                    int flags = Marshal.ReadInt32(_headers[i], FlagsOffset);
                    if ((flags & WhdrDone) == 0) continue;
                    any = true;
                    int got = Math.Min(Marshal.ReadInt32(_headers[i], 12), _bytes);
                    Marshal.Copy(_data[i], samples, 0, got / 2);
                    try { Data?.Invoke(samples, got / 2); } catch (Exception ex) { Log.Write("Mic data", ex); }
                    Marshal.WriteInt32(_headers[i], FlagsOffset, flags & ~WhdrDone);
                    Marshal.WriteInt32(_headers[i], 12, 0);
                    if (!_stop) waveInAddBuffer(_handle, _headers[i], HeaderSize);
                }
                if (!any) Thread.Sleep(15);
            }
        }

        public void Dispose()
        {
            _stop = true;
            if (_thread.IsAlive) _thread.Join(500);
            if (_handle != IntPtr.Zero)
            {
                waveInReset(_handle);
                for (int i = 0; i < Buffers; i++)
                    if (_headers[i] != IntPtr.Zero) waveInUnprepareHeader(_handle, _headers[i], HeaderSize);
                waveInClose(_handle);
                _handle = IntPtr.Zero;
            }
            for (int i = 0; i < Buffers; i++)
            {
                if (_headers[i] != IntPtr.Zero) Marshal.FreeHGlobal(_headers[i]);
                if (_data[i] != IntPtr.Zero) Marshal.FreeHGlobal(_data[i]);
                _headers[i] = _data[i] = IntPtr.Zero;
            }
        }

        // WAVEHDR (x64): lpData 8, dwBufferLength 4, dwBytesRecorded 4, dwUser 8, dwFlags 4, dwLoops 4, lpNext 8, reserved 8
        private const int HeaderSize = 48, FlagsOffset = 24, WhdrDone = 1;
        private const uint WaveMapper = 0xFFFFFFFF;

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WaveFormat
        {
            public short Tag, Channels;
            public int Rate, AvgBytes;
            public short Align, Bits, Size;
        }

        [DllImport("winmm.dll")] private static extern int waveInOpen(out IntPtr handle, uint device, ref WaveFormat fmt, IntPtr callback, IntPtr instance, int flags);
        [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] private static extern int waveInAddBuffer(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] private static extern int waveInStart(IntPtr h);
        [DllImport("winmm.dll")] private static extern int waveInReset(IntPtr h);
        [DllImport("winmm.dll")] private static extern int waveInClose(IntPtr h);
    }
}
