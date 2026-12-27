using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Watted.Core
{
    /// <summary>
    /// Czy ktoś może teraz widzieć ekran: jest włączony i komputer nie jest zablokowany.
    /// Gdy nie, okna i widżety stoją, a czujniki czytane są rzadko. Zmiany przychodzą od Windows - nic tu nie odpytuje.
    /// </summary>
    public static class ScreenState
    {
        // GUID_SESSION_DISPLAY_STATUS: 0 = zgaszony, 1 = świeci, 2 = przyciemniony
        private static readonly Guid SessionDisplay = new("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5");
        private const int WmPowerBroadcast = 0x0218, PowerSettingChange = 0x8013;

        private static volatile bool _on = true;
        private static bool _dark, _locked, _away, _covered;
        private static IntPtr _registration;
        private static Dispatcher? _dispatcher;

        /// <summary>Ekran świeci, nie jest zablokowany i nie zasłania go czarny zegar.</summary>
        public static bool On => _on;

        /// <summary>To samo, ale czarny zegar się nie liczy - pyta o to on sam.</summary>
        public static bool Lit => !_dark && !_locked && !_away;

        /// <summary>Zmiana <see cref="On"/>. Zawsze w wątku okien.</summary>
        public static event Action? Changed;

        public static void Attach(IntPtr hwnd)
        {
            if (_registration != IntPtr.Zero || hwnd == IntPtr.Zero) return;
            _dispatcher = Dispatcher.CurrentDispatcher;
            var id = SessionDisplay;
            _registration = RegisterPowerSettingNotification(hwnd, ref id, 0);
            SystemEvents.SessionSwitch += OnSession;
        }

        public static void Detach()
        {
            if (_registration == IntPtr.Zero) return;
            UnregisterPowerSettingNotification(_registration);
            _registration = IntPtr.Zero;
            SystemEvents.SessionSwitch -= OnSession;
        }

        /// <summary>Wiadomości okna głównego.</summary>
        public static void OnMessage(int msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg != WmPowerBroadcast || wParam.ToInt64() != PowerSettingChange || lParam == IntPtr.Zero) return;
            if (Marshal.PtrToStructure<Guid>(lParam) != SessionDisplay || Marshal.ReadInt32(lParam, 16) < 4) return;
            _dark = Marshal.ReadInt32(lParam, 20) == 0;
            Update();
        }

        private static void OnSession(object sender, SessionSwitchEventArgs e) =>
            _dispatcher?.BeginInvoke(new Action(() => Session(e.Reason)));

        internal static void Session(SessionSwitchReason reason)
        {
            switch (reason)
            {
                case SessionSwitchReason.SessionLock: _locked = true; break;
                case SessionSwitchReason.SessionUnlock: _locked = _away = false; break;
                case SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect: _away = true; break;
                case SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect: _away = false; break;
                default: return;
            }
            Update();
        }

        /// <summary>Ktoś klika w okno programu - ekran na pewno widać, nawet gdy Windows nie przysłał wiadomości.</summary>
        public static void Seen()
        {
            if (_on) return;
            _dark = _locked = _away = false;
            Update();
        }

        /// <summary>Czarny zegar (ochrona OLED) stanął na ekranie albo zszedł.</summary>
        public static void Cover(bool on)
        {
            _covered = on;
            Update();
        }

        private static void Update()
        {
            bool on = Lit && !_covered;
            if (on == _on) return;
            _on = on;
            try { Changed?.Invoke(); }
            catch (Exception ex) { Log.Write("Screen state", ex); }
        }

        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, int flags);
        [DllImport("user32.dll")] private static extern bool UnregisterPowerSettingNotification(IntPtr handle);
    }

    /// <summary>Zegar okien, który stoi, gdy nikt nie widzi ekranu. Po powrocie tyka od razu.</summary>
    public sealed class SeenTimer
    {
        private readonly DispatcherTimer _timer;
        private readonly Action _tick;
        private bool _wanted;

        public SeenTimer(TimeSpan interval, Action tick)
        {
            _tick = tick;
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = interval };
            _timer.Tick += (_, _) => _tick();
        }

        public bool IsEnabled => _wanted;

        public TimeSpan Interval
        {
            get => _timer.Interval;
            set { if (_timer.Interval != value) _timer.Interval = value; }
        }

        public void Start()
        {
            if (!_wanted) { _wanted = true; ScreenState.Changed += Sync; }
            if (ScreenState.On) _timer.Start();
        }

        public void Stop()
        {
            if (_wanted) { _wanted = false; ScreenState.Changed -= Sync; }
            _timer.Stop();
        }

        private void Sync()
        {
            if (!ScreenState.On) { _timer.Stop(); return; }
            _timer.Start();
            _tick();
        }
    }
}
