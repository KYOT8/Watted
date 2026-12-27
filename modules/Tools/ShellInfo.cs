using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Watted.Core;

namespace Watted.Module.Tools
{
    /// <summary>Zainstalowany pakiet aplikacji (MSIX): nazwa, rodzina i folder.</summary>
    public sealed record PackageInfo(string FullName, string Family, string Title, string Folder);

    /// <summary>
    /// Wspólne dla autostartu i menu pod prawym: plik z wiersza polecenia, opis i ikona programu, nazwy z zasobów Windows,
    /// lista pakietów z rejestru (bez PowerShella).
    /// </summary>
    public static class ShellInfo
    {
        /// <summary>
        /// Plik programu z wiersza polecenia: w cudzysłowie, ze zmiennymi (%AppData%), także ze spacjami bez cudzysłowu
        /// (wtedy najkrótszy początek, który istnieje albo kończy się na .exe).
        /// </summary>
        public static string ExeFrom(string command, Func<string, bool>? exists = null)
        {
            exists ??= File.Exists;
            string c = Environment.ExpandEnvironmentVariables((command ?? "").Trim());
            if (c.Length == 0) return "";
            if (c[0] == '"')
            {
                int end = c.IndexOf('"', 1);
                return end > 1 ? c[1..end].Trim() : c.Trim('"').Trim();
            }
            int from = 0;
            while (true)
            {
                int sp = c.IndexOf(' ', from);
                string part = sp < 0 ? c : c[..sp];
                if (exists(part) || part.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return part;
                if (sp < 0) break;
                from = sp + 1;
            }
            int first = c.IndexOf(' ');
            string head = first < 0 ? c : c[..first];
            return exists(head + ".exe") ? head + ".exe" : head;
        }

        /// <summary>
        /// Program, który naprawdę działa: rundll32 i podobne tylko uruchamiają inny plik, a Squirrel ("Update.exe --processStart X.exe") - program obok.
        /// </summary>
        public static string RealTarget(string command, string exe)
        {
            string name = exe.Split('\\', '/')[^1];
            if (name.Equals("rundll32.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("rundll32", StringComparison.OrdinalIgnoreCase))
            {
                int i = command.IndexOf("rundll32", StringComparison.OrdinalIgnoreCase);
                string rest = command[(i + 8)..];
                if (rest.StartsWith(".exe", StringComparison.OrdinalIgnoreCase)) rest = rest[4..];
                rest = rest.TrimStart('"', ' ');
                int comma = rest.IndexOf(',');
                return Environment.ExpandEnvironmentVariables((comma > 0 ? rest[..comma] : rest).Trim().Trim('"'));
            }
            int ps = command.IndexOf("--processStart", StringComparison.OrdinalIgnoreCase);
            if (ps > 0 && name.Equals("Update.exe", StringComparison.OrdinalIgnoreCase))
            {
                string rest = command[(ps + 14)..].TrimStart(' ', '=');
                string target = rest.StartsWith('"') && rest.IndexOf('"', 1) is > 1 and var q ? rest[1..q] : rest.Split(' ')[0];
                return target.Length > 0 ? target : exe;
            }
            return exe;
        }

        /// <summary>Opis i wydawca z pliku; puste, gdy pliku nie ma albo nic nie podaje.</summary>
        public static (string Title, string Company) Describe(string file)
        {
            try
            {
                if (!File.Exists(file)) return ("", "");
                var v = FileVersionInfo.GetVersionInfo(file);
                string t = (v.FileDescription ?? "").Trim();
                if (t.Length == 0) t = (v.ProductName ?? "").Trim();
                return (t, (v.CompanyName ?? "").Trim());
            }
            catch { return ("", ""); }
        }

        private static readonly ConcurrentDictionary<string, ImageSource?> Icons = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Ikona programu 32×32 (zamrożona - można tworzyć w tle).</summary>
        public static ImageSource? Icon(string file)
        {
            if (string.IsNullOrEmpty(file)) return null;
            return Icons.GetOrAdd(file, static f =>
            {
                try
                {
                    if (!File.Exists(f)) return null;
                    var info = new ShFileInfo();
                    if (SHGetFileInfo(f, 0, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), 0x100 /*ICON*/) == IntPtr.Zero || info.Icon == IntPtr.Zero) return null;
                    try
                    {
                        var src = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
                        src.Freeze();
                        return src;
                    }
                    finally { DestroyIcon(info.Icon); }
                }
                catch { return null; }
            });
        }

        /// <summary>Tekst z zasobów Windows ("@shell32.dll,-8506", "@{Pakiet?ms-resource://...}") albo ten sam tekst.</summary>
        public static string Resolve(string? text)
        {
            text = (text ?? "").Trim();
            if (!text.StartsWith('@')) return text;
            try
            {
                var sb = new StringBuilder(512);
                if (SHLoadIndirectString(text, sb, sb.Capacity, IntPtr.Zero) == 0 && sb.Length > 0) return sb.ToString().Trim();
            }
            catch { }
            return "";
        }

        /// <summary>"Otwórz w &amp;Code" → "Otwórz w Code".</summary>
        public static string NoAmp(string s) => s.Replace("&&", "\u0001").Replace("&", "").Replace('\u0001', '&').Trim();

        public static List<PackageInfo> Packages()
        {
            var list = new List<PackageInfo>();
            try
            {
                using var root = Registry.CurrentUser.OpenSubKey(
                    @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
                if (root == null) return list;
                foreach (var full in root.GetSubKeyNames())
                {
                    using var k = root.OpenSubKey(full);
                    if (k == null) continue;
                    string folder = k.GetValue("PackageRootFolder") as string ?? "";
                    list.Add(new PackageInfo(full, FamilyOf(full), k.GetValue("DisplayName") as string ?? "", folder));
                }
            }
            catch (Exception ex) { Log.Write("Packages", ex); }
            return list;
        }

        /// <summary>Nazwa_Wersja_Procesor_Zasób_Wydawca → Nazwa_Wydawca.</summary>
        public static string FamilyOf(string fullName)
        {
            var p = fullName.Split('_');
            return p.Length >= 5 ? p[0] + "_" + p[^1] : fullName;
        }

        /// <summary>Nazwa pakietu dla człowieka: z zasobów, a gdy się nie da - z nazwy technicznej.</summary>
        public static string TitleOf(PackageInfo p)
        {
            string t = Resolve(p.Title);
            if (t.Length > 0 && !t.StartsWith("ms-resource", StringComparison.OrdinalIgnoreCase)) return t;
            string n = p.FullName.Split('_')[0];
            int dot = n.IndexOf('.');
            if (dot > 0) n = n[(dot + 1)..];
            return System.Text.RegularExpressions.Regex.Replace(n.Replace('.', ' '), "(?<=[a-z])(?=[A-Z])", " ");
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ShFileInfo
        {
            public IntPtr Icon;
            public int IconIndex;
            public uint Attributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref ShFileInfo info, uint size, uint flags);
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        private static extern int SHLoadIndirectString(string source, StringBuilder buffer, int size, IntPtr reserved);
    }
}
