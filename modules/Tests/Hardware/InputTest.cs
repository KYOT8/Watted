using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Watted.Core;
using Watted.UI;

namespace Watted.Module.Tests.Hardware
{
    /// <summary>Klawisz na schemacie klawiatury (położenie i rozmiar w jednostkach szerokości klawisza).</summary>
    public sealed class KeyCellVM : ObservableObject
    {
        public const double Unit = 44;

        public KeyCellVM(string label, double x, double y, double w = 1, double h = 1)
        {
            Label = label;
            X = x * Unit;
            Y = y * Unit;
            W = w * Unit - 4;
            H = h * Unit - 4;
        }

        public string Label { get; }
        public double X { get; }
        public double Y { get; }
        public double W { get; }
        public double H { get; }

        private bool _down, _pressed;
        private int _count;
        public bool IsDown { get => _down; set => Set(ref _down, value); }
        public bool WasPressed { get => _pressed; set => Set(ref _pressed, value); }
        public int Count { get => _count; set => Set(ref _count, value); }
    }

    /// <summary>Przycisk myszy na schemacie (lewy, środkowy, prawy, boczne).</summary>
    public sealed class MouseButtonVM : ObservableObject
    {
        public MouseButtonVM(string key) { Key = key; }
        public string Key { get; }
        private string _label = "";
        private bool _down, _pressed;
        private int _count;
        public string Label { get => _label; set => Set(ref _label, value); }
        public bool IsDown { get => _down; set => Set(ref _down, value); }
        public bool WasPressed { get => _pressed; set => Set(ref _pressed, value); }
        public int Count { get => _count; set { if (Set(ref _count, value)) Raise(nameof(CountText)); } }
        public string CountText => _count.ToString(Loc.Culture);
    }

    /// <summary>
    /// Test klawiatury i myszy. W trakcie testu (tylko gdy okno Watted jest na wierzchu) klawisze są
    /// przechwytywane - nic się nie wpisuje, skróty nie działają, a Win nie otwiera menu Start.
    /// Przytrzymanie Esc albo przycisk "Zakończ" kończy test. Częstotliwość odpytywania myszy
    /// liczona z surowych zdarzeń ruchu (Raw Input).
    /// </summary>
    public sealed class InputTestVM : ObservableObject
    {
        private readonly TestsVM _owner;
        private readonly Dictionary<int, KeyCellVM> _byCode = new();
        private readonly HashSet<int> _downNow = new();
        private IntPtr _hook;
        private HookProc? _proc;
        private HwndSource? _source;
        private DateTime _escDownAt = DateTime.MinValue;

        public InputTestVM(TestsVM owner)
        {
            _owner = owner;
            BuildLayout();
            Buttons = new[] { new MouseButtonVM("left"), new MouseButtonVM("middle"), new MouseButtonVM("right"), new MouseButtonVM("x1"), new MouseButtonVM("x2") };
            StartCommand = new RelayCommand(Start, () => !IsActive);
            StopCommand = new RelayCommand(Stop, () => IsActive);
            ResetCommand = new RelayCommand(Reset);
            KeysTile = new TileVM("in.keys", "IcoKeyboard");
            RolloverTile = new TileVM("in.roll", "IcoLayers");
            PollTile = new TileVM("in.poll", "IcoMouse");
            LastTile = new TileVM("in.last", "IcoHash");
            Tiles = new[] { KeysTile, RolloverTile, PollTile, LastTile };
            Relocalize();
            Reset();
        }

        public ObservableCollection<KeyCellVM> Keys { get; } = new();
        public double BoardWidth { get; private set; }
        public double BoardHeight { get; private set; }
        public IReadOnlyList<MouseButtonVM> Buttons { get; }
        public RelayCommand StartCommand { get; }
        public RelayCommand StopCommand { get; }
        public RelayCommand ResetCommand { get; }
        public TileVM KeysTile { get; }
        public TileVM RolloverTile { get; }
        public TileVM PollTile { get; }
        public TileVM LastTile { get; }
        public IReadOnlyList<TileVM> Tiles { get; }

        private bool _active;
        public bool IsActive
        {
            get => _active;
            private set
            {
                if (!Set(ref _active, value)) return;
                Raise(nameof(IsIdle));
                StartCommand.Refresh();
                StopCommand.Refresh();
            }
        }
        public bool IsIdle => !_active;

        private int _wheelUp, _wheelDown, _doubleClicks, _rollover;
        public string WheelUpText => _wheelUp.ToString(Loc.Culture);
        public string WheelDownText => _wheelDown.ToString(Loc.Culture);
        public string DoubleText => _doubleClicks.ToString(Loc.Culture);

        // ------------------------------------------------------------------ układ klawiatury (pełny, ANSI)

        private void AddSized(string label, double x, double y, double w, double h, params int[] codes)
        {
            var k = new KeyCellVM(label, x, y, w, h);
            Keys.Add(k);
            foreach (var c in codes) _byCode[c] = k;
        }

        private void Add(string label, double x, double y, params int[] codes) => AddSized(label, x, y, 1, 1, codes);

        /// <summary>Kod: wirtualny klawisz + 0x1000 dla klawiszy "rozszerzonych" (np. Enter na klawiaturze numerycznej).</summary>
        private const int Ext = 0x1000;

        private void BuildLayout()
        {
            // rząd funkcyjny
            Add("Esc", 0, 0, 0x1B);
            for (int i = 0; i < 12; i++)
                Add("F" + (i + 1), 2 + i + (i / 4) * 0.5, 0, 0x70 + i);
            Add("PrtSc", 15.25, 0, 0x2C, 0x2C | Ext);
            Add("ScrLk", 16.25, 0, 0x91);
            Add("Pause", 17.25, 0, 0x13);

            // cyfry
            double y = 1.5;
            Add("`", 0, y, 0xC0);
            string digits = "1234567890";
            for (int i = 0; i < 10; i++) Add(digits[i].ToString(), 1 + i, y, digits[i]);
            Add("-", 11, y, 0xBD);
            Add("=", 12, y, 0xBB);
            AddSized("Backspace", 13, y, 2, 1, 0x08);
            Add("Ins", 15.25, y, 0x2D | Ext);
            Add("Home", 16.25, y, 0x24 | Ext);
            Add("PgUp", 17.25, y, 0x21 | Ext);
            Add("Num", 18.5, y, 0x90, 0x90 | Ext);
            Add("/", 19.5, y, 0x6F | Ext, 0x6F);
            Add("*", 20.5, y, 0x6A);
            Add("−", 21.5, y, 0x6D);

            y = 2.5;
            AddSized("Tab", 0, y, 1.5, 1, 0x09);
            string r1 = "QWERTYUIOP";
            for (int i = 0; i < 10; i++) Add(r1[i].ToString(), 1.5 + i, y, r1[i]);
            Add("[", 11.5, y, 0xDB);
            Add("]", 12.5, y, 0xDD);
            AddSized("\\", 13.5, y, 1.5, 1, 0xDC);
            Add("Del", 15.25, y, 0x2E | Ext);
            Add("End", 16.25, y, 0x23 | Ext);
            Add("PgDn", 17.25, y, 0x22 | Ext);
            Add("7", 18.5, y, 0x67, 0x24);
            Add("8", 19.5, y, 0x68, 0x26);
            Add("9", 20.5, y, 0x69, 0x21);
            AddSized("+", 21.5, y, 1, 2, 0x6B);

            y = 3.5;
            AddSized("Caps", 0, y, 1.75, 1, 0x14);
            string r2 = "ASDFGHJKL";
            for (int i = 0; i < 9; i++) Add(r2[i].ToString(), 1.75 + i, y, r2[i]);
            Add(";", 10.75, y, 0xBA);
            Add("'", 11.75, y, 0xDE);
            AddSized("Enter", 12.75, y, 2.25, 1, 0x0D);
            Add("4", 18.5, y, 0x64, 0x25);
            Add("5", 19.5, y, 0x65, 0x0C);
            Add("6", 20.5, y, 0x66, 0x27);

            y = 4.5;
            AddSized("Shift", 0, y, 2.25, 1, 0xA0, 0x10);
            string r3 = "ZXCVBNM";
            for (int i = 0; i < 7; i++) Add(r3[i].ToString(), 2.25 + i, y, r3[i]);
            Add(",", 9.25, y, 0xBC);
            Add(".", 10.25, y, 0xBE);
            Add("/", 11.25, y, 0xBF);
            AddSized("Shift", 12.25, y, 2.75, 1, 0xA1, 0xA1 | Ext);
            Add("↑", 16.25, y, 0x26 | Ext);
            Add("1", 18.5, y, 0x61, 0x23);
            Add("2", 19.5, y, 0x62, 0x28);
            Add("3", 20.5, y, 0x63, 0x22);
            AddSized("Enter", 21.5, y, 1, 2, 0x0D | Ext);

            y = 5.5;
            AddSized("Ctrl", 0, y, 1.25, 1, 0xA2, 0x11);
            AddSized("Win", 1.25, y, 1.25, 1, 0x5B | Ext, 0x5B);
            AddSized("Alt", 2.5, y, 1.25, 1, 0xA4, 0x12);
            AddSized(Loc.T("InSpace"), 3.75, y, 6.25, 1, 0x20);
            AddSized("Alt", 10, y, 1.25, 1, 0xA5 | Ext, 0xA5);
            AddSized("Win", 11.25, y, 1.25, 1, 0x5C | Ext, 0x5C);
            AddSized("Menu", 12.5, y, 1.25, 1, 0x5D | Ext, 0x5D);
            AddSized("Ctrl", 13.75, y, 1.25, 1, 0xA3 | Ext, 0xA3);
            Add("←", 15.25, y, 0x25 | Ext);
            Add("↓", 16.25, y, 0x28 | Ext);
            Add("→", 17.25, y, 0x27 | Ext);
            AddSized("0", 18.5, y, 2, 1, 0x60, 0x2D);
            Add(",", 20.5, y, 0x6E, 0x2E);

            BoardWidth = 22.5 * KeyCellVM.Unit;
            BoardHeight = 6.5 * KeyCellVM.Unit;
        }

        // ------------------------------------------------------------------ start / stop

        private void Start()
        {
            try
            {
                _proc ??= HookCallback;
                _hook = SetWindowsHookEx(WhKeyboardLl, _proc, GetModuleHandle(null), 0);
                if (_hook == IntPtr.Zero) Log.Write("Input test: keyboard hook failed " + Marshal.GetLastWin32Error());
                var main = Application.Current?.MainWindow;
                if (main != null && PresentationSource.FromVisual(main) is HwndSource src)
                {
                    _source = src;
                    src.AddHook(WndProc);
                    var dev = new[] { new RawInputDevice { UsagePage = 1, Usage = 2, Flags = 0, Target = src.Handle } };
                    if (!RegisterRawInputDevices(dev, 1, Marshal.SizeOf<RawInputDevice>()))
                        Log.Write("Input test: raw input failed " + Marshal.GetLastWin32Error());
                }
                IsActive = true;
                _owner.RunningChanged();
            }
            catch (Exception ex)
            {
                Log.Write("Input test start", ex);
                Stop();
            }
        }

        public void Stop()
        {
            if (_hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
            if (_source != null)
            {
                try
                {
                    var dev = new[] { new RawInputDevice { UsagePage = 1, Usage = 2, Flags = RidevRemove, Target = IntPtr.Zero } };
                    RegisterRawInputDevices(dev, 1, Marshal.SizeOf<RawInputDevice>());
                    _source.RemoveHook(WndProc);
                }
                catch { }
                _source = null;
            }
            foreach (var k in Keys) k.IsDown = false;
            foreach (var b in Buttons) b.IsDown = false;
            _downNow.Clear();
            if (IsActive)
            {
                IsActive = false;
                _owner.RunningChanged();
            }
        }

        private void Reset()
        {
            foreach (var k in Keys) { k.WasPressed = false; k.Count = 0; k.IsDown = false; }
            foreach (var b in Buttons) { b.WasPressed = false; b.Count = 0; b.IsDown = false; }
            _downNow.Clear();
            _rollover = 0;
            _wheelUp = _wheelDown = _doubleClicks = 0;
            _moves.Clear();
            _pollBest = 0;
            _lastKey = "";
            RaiseMouse();
            UpdateTiles();
        }

        // ------------------------------------------------------------------ klawiatura (hak niskiego poziomu)

        private const int WhKeyboardLl = 13;
        private const int LlkhfExtended = 0x01, LlkhfInjected = 0x10, LlkhfUp = 0x80;
        private string _lastKey = "";

        private IntPtr HookCallback(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code < 0 || !IsActive) return CallNextHookEx(_hook, code, wParam, lParam);
            var data = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
            // tylko gdy okno Watted jest na wierzchu; wstrzyknięte (programowe) naciśnięcia pomijamy
            if ((data.Flags & LlkhfInjected) != 0 || !IsOurWindowForeground()) return CallNextHookEx(_hook, code, wParam, lParam);
            bool up = (data.Flags & LlkhfUp) != 0;
            int vk = (int)data.VkCode;
            int key = vk | ((data.Flags & LlkhfExtended) != 0 ? Ext : 0);
            try { OnKey(key, vk, up); }
            catch (Exception ex) { Log.Write("Input test key", ex); }
            return (IntPtr)1;   // przechwycone: nie trafia do programów (Win nie otworzy menu Start)
        }

        private static bool IsOurWindowForeground()
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
            return pid == (uint)Environment.ProcessId;
        }

        private void OnKey(int key, int vk, bool up)
        {
            if (!_byCode.TryGetValue(key, out var cell)) _byCode.TryGetValue(key & ~Ext, out cell);

            // przytrzymanie Esc przez 1,5 s kończy test
            if (vk == 0x1B)
            {
                if (!up && _escDownAt == DateTime.MinValue) _escDownAt = DateTime.Now;
                else if (!up && (DateTime.Now - _escDownAt).TotalSeconds >= 1.5) { _escDownAt = DateTime.MinValue; Stop(); return; }
                if (up) _escDownAt = DateTime.MinValue;
            }

            if (up)
            {
                _downNow.Remove(key);
                if (cell != null)
                {
                    cell.IsDown = false;
                    if (!cell.WasPressed) { cell.WasPressed = true; cell.Count++; }   // np. PrtSc daje tylko puszczenie
                }
            }
            else
            {
                bool repeat = !_downNow.Add(key);
                if (cell != null)
                {
                    cell.IsDown = true;
                    if (!repeat) cell.Count++;
                    cell.WasPressed = true;
                }
                if (!repeat)
                {
                    _rollover = Math.Max(_rollover, _downNow.Count);
                    _lastKey = (cell?.Label ?? "?") + $"  ·  VK 0x{vk:X2}" + ((key & Ext) != 0 ? " E" : "");
                }
            }
            UpdateTiles();
        }

        // ------------------------------------------------------------------ mysz

        public void MouseDown(string button)
        {
            var b = Buttons.FirstOrDefault(x => x.Key == button);
            if (b == null) return;
            b.IsDown = true;
            b.WasPressed = true;
            b.Count++;
        }

        public void MouseUp(string button)
        {
            var b = Buttons.FirstOrDefault(x => x.Key == button);
            if (b != null) b.IsDown = false;
        }

        public void Wheel(int delta)
        {
            if (delta > 0) _wheelUp++;
            else if (delta < 0) _wheelDown++;
            RaiseMouse();
        }

        public void DoubleClick()
        {
            _doubleClicks++;
            RaiseMouse();
        }

        private void RaiseMouse()
        {
            Raise(nameof(WheelUpText));
            Raise(nameof(WheelDownText));
            Raise(nameof(DoubleText));
        }

        // surowe zdarzenia ruchu: znaczniki czasu z ostatniej chwili
        private readonly Queue<long> _moves = new();
        private double _pollBest;
        private long _pollShownAt;

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WmInput || !IsActive) return IntPtr.Zero;
            try
            {
                uint size = 0;
                uint header = (uint)Marshal.SizeOf<RawInputHeader>();
                GetRawInputData(lParam, RidInput, IntPtr.Zero, ref size, header);
                if (size == 0 || size > 1024) return IntPtr.Zero;
                IntPtr buf = Marshal.AllocHGlobal((int)size);
                try
                {
                    if (GetRawInputData(lParam, RidInput, buf, ref size, header) != size) return IntPtr.Zero;
                    var h = Marshal.PtrToStructure<RawInputHeader>(buf);
                    if (h.Type != 0) return IntPtr.Zero;   // tylko mysz
                    int dx = Marshal.ReadInt32(buf, (int)header + 12);
                    int dy = Marshal.ReadInt32(buf, (int)header + 16);
                    if (dx != 0 || dy != 0) OnRawMove();
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch (Exception ex) { Log.Write("Input test raw", ex); }
            return IntPtr.Zero;
        }

        private void OnRawMove()
        {
            long now = Stopwatch.GetTimestamp();
            _moves.Enqueue(now);
            long window = Stopwatch.Frequency / 4;   // 250 ms
            while (_moves.Count > 0 && now - _moves.Peek() > window) _moves.Dequeue();
            // ruch ciągły przez całe okno pomiaru: liczba zdarzeń × 4 = zdarzenia na sekundę
            if (_moves.Count >= 20 && now - _moves.Peek() > window * 9 / 10)
            {
                double rate = _moves.Count * (double)Stopwatch.Frequency / (now - _moves.Peek());
                if (rate > _pollBest) _pollBest = rate;
                if (now - _pollShownAt > Stopwatch.Frequency / 5)
                {
                    _pollShownAt = now;
                    UpdateTiles();
                }
            }
        }

        private static int Nearest(double rate)
        {
            int[] std = { 125, 250, 500, 1000, 2000, 4000, 8000 };
            return std.OrderBy(s => Math.Abs(Math.Log(rate / s))).First();
        }

        // ------------------------------------------------------------------ wyniki

        private void UpdateTiles()
        {
            int pressed = Keys.Count(k => k.WasPressed);
            KeysTile.Value = $"{pressed} / {Keys.Count}";
            KeysTile.Sub = Loc.T("InKeysSub");
            RolloverTile.Value = _rollover.ToString(Loc.Culture);
            RolloverTile.Sub = Loc.T("InRollSub");
            if (_pollBest > 0)
            {
                PollTile.Value = $"{_pollBest:0} Hz";
                PollTile.Sub = Loc.F("InPollSub", Nearest(_pollBest));
            }
            else
            {
                PollTile.Value = "—";
                PollTile.Sub = Loc.T("InPollHint");
            }
            LastTile.Value = _lastKey.Length > 0 ? _lastKey.Split("  ·  ")[0] : "—";
            LastTile.Sub = _lastKey.Length > 0 ? _lastKey.Split("  ·  ")[1] : Loc.T("InLastHint");
        }

        public void Relocalize()
        {
            KeysTile.Title = Loc.T("InTileKeys");
            RolloverTile.Title = Loc.T("InTileRoll");
            PollTile.Title = Loc.T("InTilePoll");
            LastTile.Title = Loc.T("InTileLast");
            string[] names = { "InLeft", "InMiddle", "InRight", "InBack", "InForward" };
            for (int i = 0; i < Buttons.Count; i++) Buttons[i].Label = Loc.T(names[i]);
            UpdateTiles();
            RaiseMouse();
        }

        // ------------------------------------------------------------------ Win32

        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KbdLlHookStruct
        {
            public uint VkCode, ScanCode, Flags, Time;
            public IntPtr ExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RawInputDevice
        {
            public ushort UsagePage, Usage;
            public uint Flags;
            public IntPtr Target;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RawInputHeader
        {
            public uint Type, Size;
            public IntPtr Device, WParam;
        }

        private const int WmInput = 0x00FF;
        private const uint RidInput = 0x10000003, RidevRemove = 0x00000001;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);

        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hook);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string? name);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint count, int size);

        [DllImport("user32.dll")]
        private static extern uint GetRawInputData(IntPtr input, uint command, IntPtr data, ref uint size, uint headerSize);
    }
}
