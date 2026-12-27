using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Watted.Core
{
    /// <summary>
    /// Najprostsze wywołania WinRT bez dodatkowej biblioteki (ta z Windows SDK waży ~25 MB): fabryka klasy i metody z tablicy metod.
    /// Numer metody liczy się po 3 metodach IUnknown i 3 IInspectable, czyli pierwsza metoda interfejsu ma numer 6.
    /// Wszystko blokuje - wołać w tle.
    /// </summary>
    internal static class WinRt
    {
        private static readonly Guid IID_IAsyncInfo = new("00000036-0000-0000-C000-000000000046");

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int OutPtr(IntPtr self, out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int OutInt(IntPtr self, out int value);

        private static T Call<T>(IntPtr obj, int slot) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size));

        /// <summary>Wynik metody bez argumentów (obiekt albo napis); zero przy błędzie. Obiekt trzeba zwolnić.</summary>
        public static IntPtr Get(IntPtr obj, int slot) =>
            obj != IntPtr.Zero && Call<OutPtr>(obj, slot)(obj, out var v) == 0 ? v : IntPtr.Zero;

        public static int Int(IntPtr obj, int slot, int fallback = 0) =>
            obj != IntPtr.Zero && Call<OutInt>(obj, slot)(obj, out int v) == 0 ? v : fallback;

        public static string Str(IntPtr obj, int slot)
        {
            var h = Get(obj, slot);
            if (h == IntPtr.Zero) return "";   // pusty napis WinRT to zero
            try { return Marshal.PtrToStringUni(WindowsGetStringRawBuffer(h, out uint n), (int)n) ?? ""; }
            finally { WindowsDeleteString(h); }
        }

        /// <summary>Czeka na operację (metoda zwracająca IAsyncOperation) i oddaje jej wynik; zero przy błędzie albo po czasie.</summary>
        public static IntPtr Async(IntPtr obj, int slot, int ms = 3000)
        {
            var op = Get(obj, slot);
            if (op == IntPtr.Zero) return IntPtr.Zero;
            try { return Wait(op, ms) ? Get(op, 8) : IntPtr.Zero; }
            finally { Marshal.Release(op); }
        }

        private static bool Wait(IntPtr op, int ms)
        {
            var iid = IID_IAsyncInfo;
            if (Marshal.QueryInterface(op, in iid, out var info) != 0 || info == IntPtr.Zero) return false;
            try
            {
                var sw = Stopwatch.StartNew();
                while (true)
                {
                    int st = Int(info, 7, -1);
                    if (st == 1) return true;              // Completed
                    if (st != 0 || sw.ElapsedMilliseconds > ms) return false;
                    Thread.Sleep(10);
                }
            }
            finally { Marshal.Release(info); }
        }

        public static IntPtr Factory(string cls, Guid iid)
        {
            if (WindowsCreateString(cls, cls.Length, out var hs) != 0) return IntPtr.Zero;
            try { return RoGetActivationFactory(hs, ref iid, out var f) == 0 ? f : IntPtr.Zero; }
            finally { WindowsDeleteString(hs); }
        }

        public static void Free(IntPtr p) { if (p != IntPtr.Zero) Marshal.Release(p); }

        [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string src, int length, out IntPtr hstring);
        [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr hstring);
        [DllImport("combase.dll")] private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);
        [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr cls, ref Guid iid, out IntPtr factory);
    }
}
