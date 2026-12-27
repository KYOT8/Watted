using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Watted.Core
{
    /// <summary>Aplikacja w podglądzie menu Start; kilka ikon ma folder.</summary>
    public sealed record StartApp(string Name, IReadOnlyList<ImageSource> Icons);

    /// <summary>
    /// Aplikacje do podglądu menu Start: przypięte (Windows zapisuje ich listę poleceniem Export-StartLayout)
    /// i wszystkie zainstalowane (folder powłoki AppsFolder). Czytane raz, w tle, dopiero po otwarciu edytora.
    /// </summary>
    public static class StartApps
    {
        public static IReadOnlyList<StartApp> Pinned { get; private set; } = Array.Empty<StartApp>();
        public static IReadOnlyList<StartApp> All { get; private set; } = Array.Empty<StartApp>();
        /// <summary>Ile przypiętych aplikacji policzyło samo menu Start; przydatne, gdy Windows nie poda ich listy.</summary>
        public static int Counted { get; set; }
        /// <summary>Lista gotowa; wywoływane z wątku w tle.</summary>
        public static event Action? Changed;

        private const int MaxAll = 48;
        private static int _running;
        private static DateTime _read = DateTime.MinValue;

        /// <summary>Odczyt w tle; kolejny dopiero po zmianie przypiętych aplikacji.</summary>
        public static void Load()
        {
            var stamp = Stamp();
            if (All.Count > 0 && stamp == _read) return;
            if (Interlocked.Exchange(ref _running, 1) == 1) return;
            var t = new Thread(() =>
            {
                try
                {
                    if (All.Count == 0) { All = ReadAll(); Changed?.Invoke(); }
                    Pinned = ReadPinned();
                    _read = stamp;
                    Changed?.Invoke();
                }
                catch (Exception ex) { Log.Write("Start apps", ex); }
                finally { Volatile.Write(ref _running, 0); }
            }) { IsBackground = true, Name = "Start apps", Priority = ThreadPriority.BelowNormal };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        /// <summary>Kiedy menu Start ostatnio zapisało przypięte aplikacje.</summary>
        private static DateTime Stamp()
        {
            var f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages",
                "Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy", "LocalState", "start2.bin");
            return File.Exists(f) ? File.GetLastWriteTimeUtc(f) : DateTime.MinValue.AddDays(1);
        }

        // ------------------------------------------------------------------ przypięte

        private static List<StartApp> ReadPinned()
        {
            var list = new List<StartApp>();
            if (!WinTweaks.IsWindows11) return list;
            string file = Path.Combine(Path.GetTempPath(), "watted-start-" + Environment.ProcessId + ".json");
            try
            {
                using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                    "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"Export-StartLayout -Path '" + file.Replace("'", "''") + "'\"")
                { UseShellExecute = false, CreateNoWindow = true });
                if (p == null) return list;
                if (!p.WaitForExit(20_000)) { p.Kill(); return list; }
                if (File.Exists(file))
                    foreach (var entry in StartPins.Parse(File.ReadAllText(file)))
                        if (Load(entry) is { } app) list.Add(app);
            }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or JsonException) { Log.Write("Start pins", ex); }
            finally { try { File.Delete(file); } catch { } }
            return list;
        }

        private static StartApp? Load(StartPins.Entry entry)
        {
            string name = entry.Name;
            var icons = new List<ImageSource>();
            foreach (var path in entry.Paths)
            {
                if (SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItem).GUID, out var item) < 0 || item == null) continue;
                try
                {
                    if (name.Length == 0) name = NameOf(item);
                    if (IconOf(item, entry.Paths.Count > 1 ? 32 : 96) is { } icon) icons.Add(icon);
                }
                finally { Marshal.ReleaseComObject(item); }
            }
            return name.Length > 0 || icons.Count > 0 ? new StartApp(name, icons) : null;
        }

        // ------------------------------------------------------------------ wszystkie

        private static List<StartApp> ReadAll()
        {
            var list = new List<StartApp>();
            if (SHCreateItemFromParsingName("shell:AppsFolder", IntPtr.Zero, typeof(IShellItem).GUID, out var folder) < 0 || folder == null) return list;
            try
            {
                if (folder.BindToHandler(IntPtr.Zero, new Guid("94f60519-2850-4924-aa5a-d15e84868039") /*BHID_EnumItems*/, typeof(IEnumShellItems).GUID, out var o) < 0 || o is not IEnumShellItems items) return list;
                while (list.Count < MaxAll && items.Next(1, out var item, out uint got) == 0 && got == 1)
                {
                    try
                    {
                        string name = NameOf(item);
                        if (name.Length > 0 && IconOf(item, 48) is { } icon) list.Add(new StartApp(name, new[] { icon }));
                    }
                    finally { Marshal.ReleaseComObject(item); }
                }
                Marshal.ReleaseComObject(items);
            }
            finally { Marshal.ReleaseComObject(folder); }
            return list.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // ------------------------------------------------------------------ powłoka Windows

        /// <summary>
        /// Ikony plików, folderów i programów, takie jak w Eksploratorze (dla zdjęć i filmów miniatury). Czytane w tle - plik na dysku
        /// sieciowym potrafi odpowiadać długo; <paramref name="done"/> dostaje je po kolei z tamtego wątku.
        /// </summary>
        public static void Pictures(IReadOnlyList<string> paths, int size, Action<int, ImageSource> done)
        {
            var t = new Thread(() =>
            {
                for (int i = 0; i < paths.Count; i++)
                    try
                    {
                        if (SHCreateItemFromParsingName(paths[i], IntPtr.Zero, typeof(IShellItem).GUID, out var item) < 0 || item == null) continue;
                        try { if (IconOf(item, size, 0) is { } icon) done(i, icon); }
                        finally { Marshal.ReleaseComObject(item); }
                    }
                    catch (Exception ex) { Log.Write("Icon", ex); }
            }) { IsBackground = true, Name = "Icons", Priority = ThreadPriority.BelowNormal };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        private static string NameOf(IShellItem item)
        {
            if (item.GetDisplayName(0 /*SIGDN_NORMALDISPLAY*/, out var p) < 0 || p == IntPtr.Zero) return "";
            string s = Marshal.PtrToStringUni(p) ?? "";
            Marshal.FreeCoTaskMem(p);
            return s.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;
        }

        private static ImageSource? IconOf(IShellItem item, int size, int flags = 0x4 /*SIIGBF_ICONONLY*/)
        {
            if (item is not IShellItemImageFactory f || f.GetImage(new Extent { W = size, H = size }, flags, out var bitmap) < 0 || bitmap == IntPtr.Zero) return null;
            var dc = CreateCompatibleDC(IntPtr.Zero);
            try
            {
                if (GetObject(bitmap, Marshal.SizeOf<Bitmap>(), out var info) == 0 || info.Width is <= 0 or > 512 || info.Height is <= 0 or > 512) return null;
                var head = new BitmapHeader { Size = Marshal.SizeOf<BitmapHeader>(), Width = info.Width, Height = -info.Height, Planes = 1, Bits = 32 };
                var data = new byte[info.Width * info.Height * 4];
                if (GetDIBits(dc, bitmap, 0, (uint)info.Height, data, ref head, 0) == 0) return null;
                bool alpha = false;
                for (int i = 3; i < data.Length && !alpha; i += 4) alpha = data[i] != 0;
                var src = BitmapSource.Create(info.Width, info.Height, 96, 96, alpha ? PixelFormats.Pbgra32 : PixelFormats.Bgr32, null, data, info.Width * 4);
                src.Freeze();
                return src;
            }
            finally { DeleteDC(dc); DeleteObject(bitmap); }
        }

        [StructLayout(LayoutKind.Sequential)] private struct Extent { public int W, H; }
        [StructLayout(LayoutKind.Sequential)] private struct Bitmap { public int Type, Width, Height, WidthBytes; public ushort Planes, BitsPixel; public IntPtr Bits; }
        [StructLayout(LayoutKind.Sequential)] private struct BitmapHeader { public int Size, Width, Height; public ushort Planes, Bits; public int Compression, SizeImage, Xppm, Yppm, Used, Important, Pad; }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            [PreserveSig] int BindToHandler(IntPtr ctx, in Guid handler, in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? result);
            [PreserveSig] int GetParent(out IShellItem parent);
            [PreserveSig] int GetDisplayName(uint kind, out IntPtr name);
            [PreserveSig] int GetAttributes(uint mask, out uint attributes);
            [PreserveSig] int Compare(IShellItem other, uint hint, out int order);
        }

        [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IEnumShellItems
        {
            [PreserveSig] int Next(uint count, out IShellItem item, out uint got);
            [PreserveSig] int Skip(uint count);
            [PreserveSig] int Reset();
            [PreserveSig] int Clone(out IEnumShellItems copy);
        }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(Extent size, int flags, out IntPtr bitmap);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr ctx, in Guid iid, out IShellItem? item);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern int GetObject(IntPtr o, int size, out Bitmap info);
        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BitmapHeader info, uint usage);
    }
}
