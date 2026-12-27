using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Watted.Core
{
    /// <summary>Tekst zaszyfrowany przez Windows (DPAPI): odczyta go tylko to samo konto na tym samym komputerze.</summary>
    public static class Secret
    {
        public static string? Hide(string text)
        {
            var b = Run(Encoding.UTF8.GetBytes(text), true);
            return b == null ? null : Convert.ToBase64String(b);
        }

        public static string? Show(string hidden)
        {
            var raw = new byte[hidden.Length];
            if (hidden.Length == 0 || !Convert.TryFromBase64String(hidden, raw, out int n) || Run(raw[..n], false) is not { } b) return null;
            return Encoding.UTF8.GetString(b);
        }

        private static byte[]? Run(byte[] data, bool hide)
        {
            var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                var from = new Blob { Size = data.Length, Data = pin.AddrOfPinnedObject() };
                Blob to;
                bool ok = hide
                    ? CryptProtectData(ref from, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1 /*UI_FORBIDDEN*/, out to)
                    : CryptUnprotectData(ref from, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out to);
                if (!ok) return null;
                try
                {
                    var b = new byte[to.Size];
                    Marshal.Copy(to.Data, b, 0, b.Length);
                    return b;
                }
                finally { LocalFree(to.Data); }
            }
            finally { pin.Free(); }
        }

        [StructLayout(LayoutKind.Sequential)] private struct Blob { public int Size; public IntPtr Data; }

        [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptProtectData(ref Blob from, string? description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob to);
        [DllImport("crypt32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptUnprotectData(ref Blob from, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob to);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
    }
}
