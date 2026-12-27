using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Watted.Core
{
    /// <summary>Widżety z plikami: przypięte rzeczy i foldery.</summary>
    public static class DeskPins
    {
        public const int Max = 32, MaxFolders = 8;

        /// <summary>Lista po dodaniu; powtórzone i puste odpadają, a przepełniona nie przyjmuje więcej.</summary>
        public static List<string> Add(IEnumerable<string> now, IEnumerable<string> more) =>
            now.Concat(more).Select(Clean).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(Max).ToList();

        private static string Clean(string? path)
        {
            string p = (path ?? "").Trim().Trim('"');
            return p.Length > 3 ? p.TrimEnd('\\') : p;
        }

        /// <summary>Folder Pobrane tego użytkownika (także przeniesiony na inny dysk).</summary>
        public static string Downloads
        {
            get
            {
                string p = WinTweaks.GetString(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders", "{374DE290-123F-4565-9164-39C4925E467B}") ?? "";
                return p.Length > 0 ? p : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            }
        }

        public static string NameOf(string path) => Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path;

        /// <summary>Nazwa folderu taka jak w Eksploratorze ("Pobrane" zamiast "Downloads"). Dysku sieciowego nie pyta, bo mógłby długo nie odpowiadać.</summary>
        public static string TitleOf(string folder)
        {
            try
            {
                if (folder.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(folder[..1]).DriveType == DriveType.Network) return NameOf(folder);
                var i = new FileInfoW();
                return SHGetFileInfo(folder, 0, ref i, Marshal.SizeOf<FileInfoW>(), 0x200 /*DISPLAYNAME*/) != IntPtr.Zero && i.Name.Length > 0 ? i.Name : NameOf(folder);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException) { return NameOf(folder); }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct FileInfoW
        {
            public IntPtr Icon;
            public int Index;
            public uint Attributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string Type;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref FileInfoW info, int size, uint flags);
    }

    /// <summary>Widżety z plikami, które mają leżeć na pulpicie: półka, foldery i przypięte.</summary>
    public static class DeskBoards
    {
        /// <summary>W kolejności układania; Id jest też nazwą miejsca w <see cref="AppSettings.DeskPos"/>.</summary>
        public static List<(string Id, string Kind, string Path)> Wanted(AppSettings s)
        {
            var list = new List<(string, string, string)>();
            if (!s.DeskEnabled) return list;
            if (s.DeskItems.Contains("shelf")) list.Add(("shelf", "shelf", ""));
            if (s.DeskItems.Contains("folders")) list.AddRange(s.DeskFolders.Select(f => (AppSettings.FolderKey(f), "folder", f)));
            if (s.DeskItems.Contains("pins")) list.Add(("pins", "pins", ""));
            return list;
        }

        /// <summary>Wiersze dla programu półki (native/shelf): rodzaj|folder|tytuł i przypięte rzeczy.</summary>
        public static IEnumerable<(string Key, string Value)> Lines(AppSettings s)
        {
            var want = Wanted(s);
            foreach (var (_, kind, path) in want)
                yield return ("board", kind + "|" + path + "|" + (kind == "shelf" ? Loc.T("ShTab") : kind == "folder" ? DeskPins.TitleOf(path) : ""));
            if (want.Any(w => w.Kind == "pins")) foreach (var p in s.DeskPins) yield return ("pinned", p);
        }
    }

    /// <summary>Widżet "Odliczanie": ile dni do daty.</summary>
    public static class Countdown
    {
        public static DateTime? Parse(string? text) =>
            DateTime.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : null;

        public static string Text(DateTime day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>Dni do daty (ujemne: ile minęło) i klucz podpisu pod liczbą.</summary>
        public static (int Days, string Unit) Left(DateTime day, DateTime today)
        {
            int n = (int)(day.Date - today.Date).TotalDays;
            return (n, n == 0 ? "DkDayNow" : n == 1 ? "DkDayOne" : n > 1 ? "DkDayMany" : n == -1 ? "DkDayAgoOne" : "DkDayAgoMany");
        }
    }
}
