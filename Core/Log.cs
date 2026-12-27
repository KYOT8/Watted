using System;
using System.IO;

namespace Watted.Core
{
    /// <summary>Prosty log błędów do %AppData%\Watted\watted.log (max ~1 MB).</summary>
    public static class Log
    {
        private static readonly object Gate = new();

        public static string Folder { get; } =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Watted");

        private static string FilePath => Path.Combine(Folder, "watted.log");

        /// <summary>Ostatnie wiersze dziennika (do informacji diagnostycznych).</summary>
        public static string[] Tail(int lines)
        {
            try
            {
                lock (Gate)
                {
                    if (!File.Exists(FilePath)) return Array.Empty<string>();
                    var all = File.ReadAllLines(FilePath);
                    return all.Length <= lines ? all : all[^lines..];
                }
            }
            catch { return Array.Empty<string>(); }
        }

        public static void Write(string where, Exception ex) => Write($"{where}: {ex.GetType().Name}: {ex.Message}");

        public static void Write(string message)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(Folder);
                    var fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > 1_000_000) fi.Delete();
                    File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
                }
            }
            catch
            {
                // logowanie nigdy nie może wywalić aplikacji
            }
        }
    }
}
