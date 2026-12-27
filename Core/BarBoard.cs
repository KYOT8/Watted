using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace Watted.Core
{
    /// <summary>
    /// Obrazy dla paska zadań w pamięci wspólnej z Eksploratorem (układ: ShareHead w native/start/bar.h) i znak życia Watted.
    /// Eksplorator działa bez uprawnień administratora, więc może tę pamięć tylko czytać. Znak życia to mutex: Windows zwalnia go
    /// także wtedy, gdy Watted zamknie się nagle, i biblioteka od razu oddaje pasek.
    /// </summary>
    public sealed class BarBoard : IDisposable
    {
        private const int Magic = 0x44544157, Start = 4096, Room = 2 << 20, Count = 4, ItemSize = 16;

        /// <summary>Nazwa ukrytego okna biblioteki w Eksploratorze; na końcu stoi numer jej wydania.</summary>
        public const string WindowClass = "WattedBar";

        private IntPtr _map, _view, _mutex;
        private readonly int _thread = Environment.CurrentManagedThreadId;

        public string Owner { get; }
        public string Share { get; }

        /// <summary>Tworzyć i zamykać w jednym wątku, żyjącym do końca programu - do niego należy mutex.</summary>
        public BarBoard()
        {
            string name = @"Local\Watted." + Guid.NewGuid().ToString("N");
            (Owner, Share) = (name + ".on", name + ".bar");
            // zapis: administratorzy i system; zalogowany użytkownik (Eksplorator) - odczyt i czekanie
            const string access = "D:(A;;GA;;;SY)(A;;GA;;;BA)(A;;GRGX;;;IU)S:(ML;;NW;;;ME)";
            if (!ConvertStringSecurityDescriptorToSecurityDescriptor(access, 1, out var sd, IntPtr.Zero)) throw new Win32Exception();
            try
            {
                var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), lpSecurityDescriptor = sd };
                _map = CreateFileMapping(new IntPtr(-1), ref sa, 4 /*PAGE_READWRITE*/, 0, Start + Count * Room, Share);
                if (_map == IntPtr.Zero) throw new Win32Exception();
                _view = MapViewOfFile(_map, 2 /*FILE_MAP_WRITE*/, 0, 0, IntPtr.Zero);
                if (_view == IntPtr.Zero) throw new Win32Exception();
                _mutex = CreateMutex(ref sa, true, Owner);
                if (_mutex == IntPtr.Zero) throw new Win32Exception();
            }
            catch { Dispose(); throw; }
            finally { LocalFree(sd); }
            Marshal.WriteInt32(_view, 4, Start + Count * Room);
            Marshal.WriteInt32(_view, 0, Magic);
        }

        public static bool Fits(int width, int height) => width is > 0 and <= 8192 && height is > 0 and <= 1024 && (long)width * height * 4 <= Room;

        /// <summary>Nowy obraz (Pbgra32, bez odstępów między wierszami). Nieparzysty licznik mówi bibliotece, że zapis trwa.</summary>
        public void Put(BarPicture picture, byte[] pixels, int width, int height, int dpi)
        {
            if (_view == IntPtr.Zero || !Fits(width, height) || pixels.Length < width * height * 4) return;
            int at = 8 + (int)picture * ItemSize, turn = Marshal.ReadInt32(_view, at);
            Marshal.WriteInt32(_view, at, turn + 1);
            Thread.MemoryBarrier();
            Marshal.WriteInt32(_view, at + 4, width);
            Marshal.WriteInt32(_view, at + 8, height);
            Marshal.WriteInt32(_view, at + 12, dpi);
            Marshal.Copy(pixels, 0, _view + Start + (int)picture * Room, width * height * 4);
            Thread.MemoryBarrier();
            Marshal.WriteInt32(_view, at, turn + 2 is 0 ? 2 : turn + 2);
            Tell(picture);
        }

        /// <summary>Ochrona OLED: o ile punktów w bok stoi teraz cały pasek.</summary>
        public void Drift(int dips)
        {
            if (_view == IntPtr.Zero || Marshal.ReadInt32(_view, 8 + Count * ItemSize) == dips) return;
            Marshal.WriteInt32(_view, 8 + Count * ItemSize, dips);
            Tell((BarPicture)Count);
        }

        /// <summary>Okna biblioteki w Eksploratorze (także z poprzedniego podłączenia - te nie robią już nic).</summary>
        private static void Tell(BarPicture picture)
        {
            for (var h = IntPtr.Zero; (h = FindWindowEx(new IntPtr(-3) /*HWND_MESSAGE*/, h, WindowClass + StartMenuRules.Library, null)) != IntPtr.Zero;)
                PostMessage(h, 0x8000 + 4, new IntPtr((int)picture), IntPtr.Zero);
        }

        public void Dispose()
        {
            if (_mutex != IntPtr.Zero)
            {
                if (_thread == Environment.CurrentManagedThreadId) ReleaseMutex(_mutex);
                CloseHandle(_mutex);
            }
            if (_view != IntPtr.Zero) UnmapViewOfFile(_view);
            if (_map != IntPtr.Zero) CloseHandle(_map);
            _mutex = _view = _map = IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; public int bInheritHandle; }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string text, int revision, out IntPtr sd, IntPtr size);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileMapping(IntPtr file, ref SECURITY_ATTRIBUTES sa, uint protect, uint high, uint low, string name);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr MapViewOfFile(IntPtr map, uint access, uint high, uint low, IntPtr size);
        [DllImport("kernel32.dll")] private static extern bool UnmapViewOfFile(IntPtr view);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateMutex(ref SECURITY_ATTRIBUTES sa, bool owner, string name);
        [DllImport("kernel32.dll")] private static extern bool ReleaseMutex(IntPtr mutex);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    }
}
