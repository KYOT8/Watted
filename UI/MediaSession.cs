using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Watted.Core;

namespace Watted.UI
{
    public enum MediaCommand { Toggle, Next, Previous }

    /// <summary>To, co teraz gra (Spotify, przeglądarka...). <see cref="Key"/> zmienia się razem z utworem.</summary>
    public sealed record MediaInfo(string Title, string Artist, bool Playing, ImageSource? Art)
    {
        public string Key => Title + "\n" + Artist;
    }

    /// <summary>
    /// Sterowanie muzyką przez Windows (Windows.Media.Control) - działa z każdym programem, który pokazuje się w panelu multimediów.
    /// Pytamy tylko wtedy, gdy pasek głośności jest na ekranie. Wszystko blokuje - wołać w tle.
    /// </summary>
    internal static class MediaSession
    {
        private static readonly Guid IID_ManagerStatics = new("2050C4EE-11A0-57DE-AED7-C97C70338245");

        // numery metod: ManagerStatics 6 RequestAsync; Manager 6 GetCurrentSession;
        // Session: 7 TryGetMediaPropertiesAsync, 9 GetPlaybackInfo, 16 TrySkipNextAsync, 17 TrySkipPreviousAsync, 20 TryTogglePlayPauseAsync;
        // MediaProperties: 6 Title, 8 AlbumArtist, 9 Artist, 15 Thumbnail; PlaybackInfo: 7 PlaybackStatus (4 = gra);
        // IRandomAccessStreamReference: 6 OpenReadAsync

        private static IntPtr Session()
        {
            var statics = WinRt.Factory("Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager", IID_ManagerStatics);
            if (statics == IntPtr.Zero) return IntPtr.Zero;
            var manager = WinRt.Async(statics, 6);
            WinRt.Free(statics);
            var session = WinRt.Get(manager, 6);
            WinRt.Free(manager);
            return session;
        }

        /// <summary>Bieżący utwór albo null, gdy nic nie gra. Dla znanego już utworu (<paramref name="known"/>) okładka nie jest czytana drugi raz.</summary>
        public static MediaInfo? Current(string known)
        {
            var session = Session();
            if (session == IntPtr.Zero) return null;
            IntPtr props = IntPtr.Zero, info = IntPtr.Zero;
            try
            {
                props = WinRt.Async(session, 7);
                if (props == IntPtr.Zero) return null;
                string title = WinRt.Str(props, 6).Trim(), artist = WinRt.Str(props, 9).Trim();
                if (artist.Length == 0) artist = WinRt.Str(props, 8).Trim();
                if (title.Length == 0) return null;
                info = WinRt.Get(session, 9);
                var m = new MediaInfo(title, artist, WinRt.Int(info, 7) == 4, null);
                return m.Key == known ? m : m with { Art = Art(props) };
            }
            finally { WinRt.Free(info); WinRt.Free(props); WinRt.Free(session); }
        }

        public static void Send(MediaCommand cmd)
        {
            var session = Session();
            if (session == IntPtr.Zero) return;
            // wynik to zwykłe "tak/nie", nie obiekt - nie ma czego zwalniać
            try { WinRt.Async(session, cmd switch { MediaCommand.Next => 16, MediaCommand.Previous => 17, _ => 20 }, 1500); }
            finally { WinRt.Free(session); }
        }

        private static ImageSource? Art(IntPtr props)
        {
            IntPtr reference = WinRt.Get(props, 15), stream = IntPtr.Zero, com = IntPtr.Zero;
            if (reference == IntPtr.Zero) return null;
            try
            {
                stream = WinRt.Async(reference, 6);
                if (stream == IntPtr.Zero) return null;
                var iid = typeof(IStream).GUID;
                if (CreateStreamOverRandomAccessStream(stream, ref iid, out com) != 0 || com == IntPtr.Zero) return null;
                var s = (IStream)Marshal.GetObjectForIUnknown(com);
                using var ms = new MemoryStream();
                var buf = new byte[64 * 1024];
                var read = Marshal.AllocHGlobal(4);
                try
                {
                    while (ms.Length < 8 * 1024 * 1024)
                    {
                        s.Read(buf, buf.Length, read);
                        int n = Marshal.ReadInt32(read);
                        if (n <= 0) break;
                        ms.Write(buf, 0, n);
                    }
                }
                finally { Marshal.FreeHGlobal(read); Marshal.FinalReleaseComObject(s); }
                if (ms.Length == 0) return null;
                ms.Position = 0;
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.DecodePixelHeight = 120;
                img.StreamSource = ms;
                img.EndInit();
                img.Freeze();
                return img;
            }
            catch { return null; }
            finally { WinRt.Free(com); WinRt.Free(stream); WinRt.Free(reference); }
        }

        [DllImport("shcore.dll")] private static extern int CreateStreamOverRandomAccessStream(IntPtr stream, ref Guid iid, out IntPtr result);
    }
}
