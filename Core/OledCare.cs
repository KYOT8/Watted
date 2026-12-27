using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Watted.Core
{
    /// <summary>
    /// Ochrona ekranu OLED, dwie niezależne rzeczy: pasek, widżety i nakładka co kilka minut stoją o parę punktów dalej,
    /// a gdy nikt nie rusza myszą ani klawiaturą, <see cref="Idle"/> prosi o czarny ekran z zegarem.
    /// Obciążenie: jeden zegar budzi się co <see cref="Pace"/>, drugi dopiero wtedy, gdy mógłby minąć ustawiony czas bez ruchu.
    /// </summary>
    public sealed class OledCare : IDisposable
    {
        public static readonly TimeSpan Pace = TimeSpan.FromMinutes(3);

        /// <summary>Do wyboru w ustawieniach.</summary>
        public static readonly int[] Minutes = { 1, 3, 5, 10 };

        private static readonly (int X, int Y)[] Ring = { (0, 0), (2, -2), (4, 0), (2, 2), (0, 4), (-2, 2), (-4, 0), (-2, -2), (0, -4) };

        private readonly AppSettings _s;
        private readonly SeenTimer _drift;
        private readonly DispatcherTimer _idle = new(DispatcherPriority.Background);
        private int _step;

        /// <summary>Przesunięcie w punktach (jednostki WPF).</summary>
        public static (int X, int Y) Spot(int step) => Ring[(step % Ring.Length + Ring.Length) % Ring.Length];

        public (int X, int Y) Now => _s.OledCare ? Spot(_step) : (0, 0);

        public event Action? Moved;
        /// <summary>Minął czas bez ruchu i nic nie stoi na przeszkodzie.</summary>
        public event Action? Idle;

        public OledCare(AppSettings s)
        {
            _s = s;
            _drift = new SeenTimer(Pace, () => { _step++; Moved?.Invoke(); });
            _idle.Tick += (_, _) => Look();
            ScreenState.Changed += Arm;
        }

        /// <summary>Po zmianie ustawień i po każdym zejściu czarnego ekranu.</summary>
        public void Apply()
        {
            if (_s.OledCare != _drift.IsEnabled)
            {
                if (_s.OledCare) _drift.Start(); else { _drift.Stop(); _step = 0; }
                Moved?.Invoke();
            }
            Arm();
        }

        private void Arm()
        {
            _idle.Stop();
            if (!_s.OledScreen || !ScreenState.On) return;
            _idle.Interval = Wait(Still(), Limit);
            _idle.Start();
        }

        private TimeSpan Limit => TimeSpan.FromMinutes(_s.OledMinutes);

        /// <summary>Ile czekać na następne sprawdzenie: do chwili, w której czas bez ruchu mógłby dojść do granicy.</summary>
        public static TimeSpan Wait(TimeSpan still, TimeSpan limit) => still >= limit ? TimeSpan.FromMilliseconds(500) : limit - still + TimeSpan.FromMilliseconds(200);

        private void Look()
        {
            _idle.Stop();
            if (!_s.OledScreen || !ScreenState.On) return;
            if (Still() < Limit) { Arm(); return; }
            if (Watching())
            {
                _idle.Interval = TimeSpan.FromSeconds(20);
                _idle.Start();
                return;
            }
            Idle?.Invoke();
        }

        /// <summary>Od kiedy nikt nie ruszał myszą ani klawiaturą.</summary>
        public static TimeSpan Still() => TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - LastInput()));

        /// <summary>Chwila ostatniego ruchu (licznik Windows).</summary>
        public static uint LastInput()
        {
            var i = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
            return GetLastInputInfo(ref i) ? i.Time : unchecked((uint)Environment.TickCount);
        }

        /// <summary>Film, rozmowa wideo, gra albo prezentacja: program prosi Windows o niegaszenie ekranu albo zajmuje go w całości.</summary>
        public static bool Watching()
        {
            try
            {
                if (CallNtPowerInformation(16 /*SystemExecutionState*/, IntPtr.Zero, 0, out uint state, 4) == 0 && (state & 2 /*ES_DISPLAY_REQUIRED*/) != 0) return true;
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            return TaskbarNative.IsFullscreenAppActive();
        }

        public void Dispose()
        {
            ScreenState.Changed -= Arm;
            _drift.Stop();
            _idle.Stop();
        }

        [StructLayout(LayoutKind.Sequential)] private struct LastInputInfo { public uint Size, Time; }
        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInputInfo info);
        [DllImport("powrprof.dll")] private static extern int CallNtPowerInformation(int level, IntPtr input, int inputSize, out uint output, int outputSize);
    }
}
