using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Watted.Core
{
    /// <summary>
    /// Przełączniki radia Wi-Fi i Bluetooth - ten sam przełącznik co w szybkich ustawieniach Windows
    /// (Windows.Devices.Radios). Wywołania WinRT bez dodatkowych bibliotek: fabryka klasy i metody z tablicy
    /// metod obiektu. Wszystko blokuje (czeka na wynik operacji) - wołać w tle, nie w wątku okien.
    /// Każda nieoczekiwana odpowiedź = brak wyniku (null / false), wtedy panel odsyła do Ustawień Windows.
    /// </summary>
    public static class Radios
    {
        public const int WiFi = 1, Bluetooth = 3;

        private static readonly Guid IID_IRadioStatics = new("5FB6A12E-67CB-46AE-AAE9-65919F86EFF4");
        private static readonly Guid IID_IAsyncInfo = new("00000036-0000-0000-C000-000000000046");

        // tablica metod (po 3 metodach IUnknown i 3 IInspectable):
        // IRadioStatics: 6 GetRadiosAsync, 7 GetDeviceSelector, 8 FromIdAsync, 9 RequestAccessAsync
        // IRadio: 6 SetStateAsync, 7/8 zdarzenie StateChanged, 9 State, 10 Name, 11 Kind
        // IAsyncInfo: 6 Id, 7 Status, 8 ErrorCode, 9 Cancel, 10 Close; IAsyncOperation<T>: 8 GetResults
        // IVectorView<T>: 6 GetAt, 7 Size

        private static bool _logged;

        /// <summary>Stan radiów: rodzaj (1 Wi-Fi, 3 Bluetooth) → włączone. Pusty słownik = brak danych.</summary>
        public static Dictionary<int, bool> States()
        {
            var res = new Dictionary<int, bool>();
            WithRadios(radios =>
            {
                foreach (var r in radios)
                {
                    // kilka radiów jednego rodzaju (rzadko): włączone, gdy którekolwiek jest włączone
                    bool on = r.State == 1;
                    res[r.Kind] = res.TryGetValue(r.Kind, out bool was) ? was || on : on;
                }
                return true;
            }, requestAccess: false);
            return res;
        }

        /// <summary>Włącza / wyłącza radia danego rodzaju; true, gdy Windows przyjął zmianę.</summary>
        public static bool Set(int kind, bool on)
        {
            bool ok = false;
            WithRadios(radios =>
            {
                foreach (var r in radios)
                {
                    if (r.Kind != kind) continue;
                    if (Call<IntOutPtr>(r.Ptr, 6)(r.Ptr, on ? 1 : 2, out var op) != 0 || op == IntPtr.Zero) continue;
                    try
                    {
                        // wynik: RadioAccessStatus (1 = Allowed)
                        if (Await(op, 6000) && Call<OutPtr>(op, 8)(op, out var res) == 0 && Low(res) == 1) ok = true;
                    }
                    finally { Marshal.Release(op); }
                }
                return ok;
            }, requestAccess: true);
            return ok;
        }

        private sealed record Radio(int Kind, int State, IntPtr Ptr);

        private static void WithRadios(Func<List<Radio>, bool> use, bool requestAccess)
        {
            int init = RoInitialize(1 /*MULTITHREADED*/);
            IntPtr statics = IntPtr.Zero, vector = IntPtr.Zero;
            var radios = new List<Radio>();
            try
            {
                statics = Factory("Windows.Devices.Radios.Radio", IID_IRadioStatics);
                if (statics == IntPtr.Zero) return;

                if (requestAccess && Call<OutPtr>(statics, 9)(statics, out var acc) == 0 && acc != IntPtr.Zero)
                {
                    // aplikacje klasyczne dostają zgodę od razu; bez tego wywołania zmiana stanu bywa odrzucona
                    try { Await(acc, 3000); }
                    finally { Marshal.Release(acc); }
                }

                if (Call<OutPtr>(statics, 6)(statics, out var op) != 0 || op == IntPtr.Zero) return;
                try
                {
                    if (!Await(op, 5000)) return;
                    if (Call<OutPtr>(op, 8)(op, out vector) != 0) { vector = IntPtr.Zero; return; }
                }
                finally { Marshal.Release(op); }
                if (vector == IntPtr.Zero) return;

                if (Call<OutPtr>(vector, 7)(vector, out var sizeRaw) != 0) return;
                int size = Low(sizeRaw);
                if (size is < 0 or > 16) return; // nieoczekiwana odpowiedź - nic nie ruszamy
                for (int i = 0; i < size; i++)
                {
                    if (Call<UIntOutPtr>(vector, 6)(vector, (uint)i, out var radio) != 0 || radio == IntPtr.Zero) continue;
                    int kind = Call<OutPtr>(radio, 11)(radio, out var k) == 0 ? Low(k) : -1;
                    int state = Call<OutPtr>(radio, 9)(radio, out var s) == 0 ? Low(s) : -1;
                    // RadioKind 0-4, RadioState 0-3 - inne wartości = coś nie tak, to radio pomijamy
                    if (kind is < 0 or > 4 || state is < 0 or > 3)
                    {
                        Marshal.Release(radio);
                        continue;
                    }
                    radios.Add(new Radio(kind, state, radio));
                }
                use(radios);
            }
            catch (Exception ex)
            {
                if (!_logged) { _logged = true; Log.Write("Radios", ex); }
            }
            finally
            {
                foreach (var r in radios) Marshal.Release(r.Ptr);
                if (vector != IntPtr.Zero) Marshal.Release(vector);
                if (statics != IntPtr.Zero) Marshal.Release(statics);
                if (init >= 0) RoUninitialize();
            }
        }

        /// <summary>Czeka na koniec operacji WinRT (Completed = true; błąd, anulowanie albo limit czasu = false).</summary>
        private static bool Await(IntPtr op, int ms)
        {
            var iid = IID_IAsyncInfo;
            if (Marshal.QueryInterface(op, in iid, out var info) != 0 || info == IntPtr.Zero) return false;
            try
            {
                var status = Call<OutPtr>(info, 7);
                var sw = Stopwatch.StartNew();
                while (true)
                {
                    if (status(info, out var s) != 0) return false;
                    int st = Low(s);
                    if (st == 1) return true;   // Completed
                    if (st != 0) return false;  // Canceled / Error
                    if (sw.ElapsedMilliseconds > ms) return false;
                    Thread.Sleep(15);
                }
            }
            finally { Marshal.Release(info); }
        }

        private static IntPtr Factory(string cls, Guid iid)
        {
            if (WindowsCreateString(cls, cls.Length, out var hs) != 0) return IntPtr.Zero;
            try { return RoGetActivationFactory(hs, ref iid, out var f) == 0 ? f : IntPtr.Zero; }
            finally { WindowsDeleteString(hs); }
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int OutPtr(IntPtr self, out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int IntOutPtr(IntPtr self, int arg, out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int UIntOutPtr(IntPtr self, uint arg, out IntPtr value);

        private static T Call<T>(IntPtr obj, int slot) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size));

        /// <summary>Wartość 32-bitowa (enum / liczba) zapisana w miejscu na wskaźnik.</summary>
        private static int Low(IntPtr v) => unchecked((int)(v.ToInt64() & 0xFFFFFFFF));

        [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string src, int length, out IntPtr hstring);
        [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr hstring);
        [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr cls, ref Guid iid, out IntPtr factory);
        [DllImport("combase.dll")] private static extern int RoInitialize(int type);
        [DllImport("combase.dll")] private static extern void RoUninitialize();
    }
}
