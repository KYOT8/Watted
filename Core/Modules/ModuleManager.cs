using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Watted.Core.Modules
{
    /// <summary>Opis modułu znanego tej wersji Watted.</summary>
    public sealed class ModuleInfo
    {
        public ModuleInfo(string id, string file, string titleKey, string descKey, string icon, bool requiresPawnIo = false)
        {
            Id = id;
            File = file;
            TitleKey = titleKey;
            DescKey = descKey;
            Icon = icon;
            RequiresPawnIo = requiresPawnIo;
        }

        public string Id { get; }
        /// <summary>Nazwa pliku biblioteki w folderze modules\.</summary>
        public string File { get; }
        public string TitleKey { get; }
        public string DescKey { get; }
        /// <summary>Ikona (zasób "Ico..." w App.xaml).</summary>
        public string Icon { get; }
        /// <summary>
        /// Moduł potrzebuje sterownika PawnIO (Testy: temperatura procesora i automatyczne zatrzymanie testu).
        /// Pobranie modułu instaluje wtedy też sterownik - tak samo pilnuje tego instalator.
        /// </summary>
        public bool RequiresPawnIo { get; }
    }

    public static class ModuleCatalog
    {
        public static readonly ModuleInfo Tests = new("tests", "Watted.Module.Tests.dll", "ModTests", "ModTestsDesc", "IcoShield", requiresPawnIo: true);
        public static readonly ModuleInfo Tools = new("tools", "Watted.Module.Tools.dll", "ModTools", "ModToolsDesc", "IcoTools");
        public static readonly ModuleInfo[] All = { Tests, Tools };

        public static ModuleInfo? Find(string id) => All.FirstOrDefault(m => m.Id == id);
    }

    /// <summary>Stan modułu. Ready: plik jest i pasuje, ale moduł wczyta się dopiero przy pierwszym otwarciu zakładki.</summary>
    public enum ModuleState { Missing, Loaded, WrongVersion, Failed, PendingRemoval, Ready }

    /// <summary>
    /// Wczytywanie modułów z folderu modules\ obok Watted.exe (w Program Files - zapis tylko dla administratora,
    /// więc nikt nie podrzuci tam obcej biblioteki), pobieranie brakujących z wydania tej samej wersji na GitHubie
    /// (z kontrolą SHA-256 z pliku modules.json) i usuwanie (przy następnym uruchomieniu - wczytanej biblioteki
    /// nie da się skasować w trakcie pracy).
    /// </summary>
    public static class ModuleManager
    {
        private static readonly object Gate = new();
        private static readonly Dictionary<string, IWattedModule> Loaded = new();
        private static readonly Dictionary<string, string> Errors = new();

        public static string Folder => Path.Combine(AppContext.BaseDirectory, "modules");
        private static string PendingFile => Path.Combine(Folder, "remove.txt");

        public static Version AppVersion => typeof(ModuleManager).Assembly.GetName().Version ?? new Version(0, 0, 0);

        private static string VersionText(Version v) => v.Short();
        public static string AppVersionText => VersionText(AppVersion);

        /// <summary>Adres wydania tej wersji (pliki modułów i modules.json).</summary>
        public static string ReleaseBase => $"https://github.com/KYOT8/Watted/releases/download/v{AppVersionText}/";

        public static string PathOf(ModuleInfo m) => Path.Combine(Folder, m.File);

        // ------------------------------------------------------------------ stan i wczytywanie

        public static ModuleState State(ModuleInfo m)
        {
            lock (Gate)
            {
                if (IsPendingRemoval(m)) return ModuleState.PendingRemoval;
                if (Loaded.ContainsKey(m.Id)) return ModuleState.Loaded;
                if (!File.Exists(PathOf(m))) return ModuleState.Missing;
                if (!Known(m, out var v)) return ModuleState.Ready;   // sprawdza się w tle; inna wersja zgłosi się przez Checked
                if (v == null) return ModuleState.Failed;
                if (!SameVersion(v)) return ModuleState.WrongVersion;
                return Errors.ContainsKey(m.Id) ? ModuleState.Failed : ModuleState.Ready;
            }
        }

        public static string? Error(ModuleInfo m)
        {
            lock (Gate) return Errors.TryGetValue(m.Id, out var e) ? e : null;
        }

        private static readonly Dictionary<string, (long Stamp, Version? Version)> Versions = new();
        private static readonly HashSet<string> Checking = new();

        /// <summary>Wersja pliku sprawdzona w tle (z wątku puli) - stan modułu mógł się zmienić.</summary>
        public static event Action<ModuleInfo>? Checked;

        private static long Stamp(ModuleInfo m)
        {
            try { var f = new FileInfo(PathOf(m)); return f.Exists ? f.LastWriteTimeUtc.Ticks ^ f.Length : 0; }
            catch { return 0; }
        }

        /// <summary>
        /// Wersja pliku modułu bez wczytywania go. Wynik jest pamiętany: samo otwarcie nowej biblioteki potrafi trwać
        /// kilka sekund (skanuje ją antywirus), więc plik czyta się raz.
        /// </summary>
        public static Version? FileVersion(ModuleInfo m)
        {
            long stamp = Stamp(m);
            lock (Versions)
                if (Versions.TryGetValue(m.Id, out var hit) && hit.Stamp == stamp) return hit.Version;
            Version? v;
            try { v = AssemblyName.GetAssemblyName(PathOf(m)).Version; }
            catch { v = null; }
            lock (Versions) Versions[m.Id] = (stamp, v);
            return v;
        }

        /// <summary>Znana już wersja pliku; gdy jeszcze jej nie ma, rusza sprawdzanie w tle.</summary>
        private static bool Known(ModuleInfo m, out Version? version)
        {
            long stamp = Stamp(m);
            lock (Versions)
            {
                version = null;
                if (Versions.TryGetValue(m.Id, out var hit) && hit.Stamp == stamp) { version = hit.Version; return true; }
                if (!Checking.Add(m.Id)) return false;
            }
            System.Threading.Tasks.Task.Run(() =>
            {
                try { FileVersion(m); }
                finally { lock (Versions) Checking.Remove(m.Id); }
                Checked?.Invoke(m);
            });
            return false;
        }

        private static bool SameVersion(Version v)
        {
            var a = AppVersion;
            return v.Major == a.Major && v.Minor == a.Minor && Math.Max(0, v.Build) == Math.Max(0, a.Build) && Math.Max(0, v.Revision) == Math.Max(0, a.Revision);
        }

        public static bool IsInstalled(ModuleInfo m) => File.Exists(PathOf(m)) && !IsPendingRemoval(m);

        private static readonly Dictionary<string, object> LoadGates = ModuleCatalog.All.ToDictionary(m => m.Id, _ => new object());

        /// <summary>
        /// Wczytany moduł albo null (brak, inna wersja, błąd). Samo wczytywanie ma osobną blokadę: przy pierwszym razie
        /// antywirus potrafi trzymać plik kilka sekund, a w tym czasie okno dalej pyta o stan i o działające moduły.
        /// </summary>
        public static IWattedModule? Get(ModuleInfo m)
        {
            if (Running(m) is { } ready) return ready;
            lock (LoadGates[m.Id])
            {
                if (Running(m) is { } done) return done;
                if (IsPendingRemoval(m)) return null;
                string path = PathOf(m);
                if (!File.Exists(path)) return null;
                try
                {
                    var v = FileVersion(m);
                    if (v == null || !SameVersion(v))
                    {
                        lock (Gate) Errors[m.Id] = "version " + (v == null ? "?" : VersionText(v));
                        return null;
                    }
                    var asm = AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
                    var attr = asm.GetCustomAttribute<WattedModuleAttribute>()
                               ?? throw new InvalidOperationException("no WattedModule attribute");
                    if (Activator.CreateInstance(attr.ModuleType) is not IWattedModule created)
                        throw new InvalidOperationException("module type does not implement IWattedModule");
                    if (created.Id != m.Id) throw new InvalidOperationException("module id mismatch: " + created.Id);
                    lock (Gate)
                    {
                        Loaded[m.Id] = created;
                        Errors.Remove(m.Id);
                    }
                    Log.Write($"Module {m.Id} loaded ({VersionText(v)})");
                    return created;
                }
                catch (Exception ex)
                {
                    lock (Gate) Errors[m.Id] = ex.Message;
                    Log.Write("Module " + m.Id, ex);
                    return null;
                }
            }
        }

        private static IWattedModule? Running(ModuleInfo m)
        {
            lock (Gate) return Loaded.TryGetValue(m.Id, out var mod) ? mod : null;
        }

        /// <summary>Moduły, które już działają (np. do przekazywania odczytów czujników).</summary>
        public static IReadOnlyList<IWattedModule> LoadedModules()
        {
            lock (Gate) return Loaded.Values.ToList();
        }

        /// <summary>Proces roboczy (np. "--gpu-worker"): moduł, który go obsługuje.</summary>
        public static IWorkerModule? WorkerFor(string[] args)
        {
            foreach (var m in ModuleCatalog.All)
                if (Get(m) is IWorkerModule w && w.IsWorker(args)) return w;
            return null;
        }

        // ------------------------------------------------------------------ usuwanie (przy następnym starcie)

        private static HashSet<string> ReadPending()
        {
            try
            {
                if (File.Exists(PendingFile))
                    return File.ReadAllLines(PendingFile).Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            catch { }
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        private static bool IsPendingRemoval(ModuleInfo m) => ReadPending().Contains(m.File);

        /// <summary>
        /// Usunięcie modułu. Jeśli nie był wczytany, plik znika od razu; wczytany - przy następnym uruchomieniu Watted.
        /// Zwraca true, gdy usunięto od razu.
        /// </summary>
        public static bool Remove(ModuleInfo m)
        {
            lock (Gate)
            {
                string path = PathOf(m);
                if (!Loaded.ContainsKey(m.Id))
                {
                    try
                    {
                        if (File.Exists(path)) File.Delete(path);
                        Errors.Remove(m.Id);
                        return true;
                    }
                    catch (Exception ex) { Log.Write("Module remove " + m.Id, ex); }
                }
                var pending = ReadPending();
                pending.Add(m.File);
                try
                {
                    Directory.CreateDirectory(Folder);
                    File.WriteAllLines(PendingFile, pending);
                }
                catch (Exception ex) { Log.Write("Module remove list", ex); }
                return false;
            }
        }

        /// <summary>Cofnięcie usunięcia zaplanowanego na następny start.</summary>
        public static void CancelRemove(ModuleInfo m)
        {
            lock (Gate)
            {
                var pending = ReadPending();
                if (!pending.Remove(m.File)) return;
                try
                {
                    if (pending.Count == 0) File.Delete(PendingFile);
                    else File.WriteAllLines(PendingFile, pending);
                }
                catch (Exception ex) { Log.Write("Module remove list", ex); }
            }
        }

        /// <summary>Na starcie, zanim cokolwiek zostanie wczytane: kasuje moduły oznaczone do usunięcia.</summary>
        public static void ApplyPendingRemovals()
        {
            var pending = ReadPending();
            if (pending.Count == 0) return;
            foreach (var file in pending)
            {
                if (file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || file.Contains("..")) continue;
                try
                {
                    string p = Path.Combine(Folder, file);
                    if (File.Exists(p)) File.Delete(p);
                    Log.Write("Module removed: " + file);
                }
                catch (Exception ex) { Log.Write("Module remove " + file, ex); }
            }
            try { File.Delete(PendingFile); } catch { }
        }

        // ------------------------------------------------------------------ pobieranie

        private sealed class Manifest
        {
            public string Version { get; set; } = "";
            public List<Entry> Modules { get; set; } = new();
        }

        private sealed class Entry
        {
            public string Id { get; set; } = "";
            public string File { get; set; } = "";
            public long Size { get; set; }
            public string Sha256 { get; set; } = "";
        }

        public sealed class DownloadException : Exception
        {
            public DownloadException(string key, string? detail = null) : base(detail ?? key) { Key = key; }
            /// <summary>Klucz tekstu do pokazania (Loc).</summary>
            public string Key { get; }
        }

        private static readonly HttpClient Http = CreateHttp();

        private static HttpClient CreateHttp()
        {
            var h = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("Watted/" + AppVersionText);
            return h;
        }

        /// <summary>
        /// Pobiera moduł w tej samej wersji co Watted z wydania na GitHubie, sprawdza rozmiar i SHA-256
        /// z modules.json i zapisuje do folderu modules\. progress: 0..1.
        /// </summary>
        public static async Task DownloadAsync(ModuleInfo m, IProgress<double>? progress, CancellationToken ct)
        {
            Manifest manifest;
            try
            {
                using var res = await Http.GetAsync(ReleaseBase + "modules.json", ct);
                if (res.StatusCode == System.Net.HttpStatusCode.NotFound) throw new DownloadException("ModErrNoRelease");
                res.EnsureSuccessStatusCode();
                manifest = JsonSerializer.Deserialize<Manifest>((await res.Content.ReadAsStringAsync(ct)).TrimStart('\uFEFF'),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new DownloadException("ModErrManifest");
            }
            catch (DownloadException) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { throw new DownloadException("ModErrNetwork", ex.Message); }

            var entry = manifest.Modules.FirstOrDefault(e => e.Id == m.Id);
            if (entry == null || !entry.File.Equals(m.File, StringComparison.OrdinalIgnoreCase) || entry.Sha256.Length != 64)
                throw new DownloadException("ModErrManifest");

            Directory.CreateDirectory(Folder);
            string temp = PathOf(m) + ".download";
            try
            {
                using (var res = await Http.GetAsync(ReleaseBase + entry.File, HttpCompletionOption.ResponseHeadersRead, ct))
                {
                    if (res.StatusCode == System.Net.HttpStatusCode.NotFound) throw new DownloadException("ModErrNoRelease");
                    res.EnsureSuccessStatusCode();
                    long total = res.Content.Headers.ContentLength ?? entry.Size;
                    if (total > 64L << 20) throw new DownloadException("ModErrManifest");
                    await using var src = await res.Content.ReadAsStreamAsync(ct);
                    await using var dst = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None);
                    var buf = new byte[81920];
                    long done = 0;
                    int n;
                    while ((n = await src.ReadAsync(buf, ct)) > 0)
                    {
                        await dst.WriteAsync(buf.AsMemory(0, n), ct);
                        done += n;
                        if (done > 64L << 20) throw new DownloadException("ModErrManifest");
                        if (total > 0) progress?.Report(Math.Min(1, done / (double)total));
                    }
                }

                // kontrola: rozmiar i SHA-256 muszą się zgadzać z listą wydania
                var info = new FileInfo(temp);
                if (entry.Size > 0 && info.Length != entry.Size) throw new DownloadException("ModErrHash");
                string hash;
                await using (var fs = File.OpenRead(temp))
                    hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
                if (!hash.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase)) throw new DownloadException("ModErrHash");

                lock (Gate)
                {
                    CancelRemove(m);
                    string final = PathOf(m);
                    if (Loaded.ContainsKey(m.Id)) throw new DownloadException("ModErrInUse");
                    File.Move(temp, final, overwrite: true);
                    Errors.Remove(m.Id);
                }
                Log.Write($"Module {m.Id} downloaded ({entry.Size} B)");
            }
            catch (DownloadException) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (UnauthorizedAccessException ex) { throw new DownloadException("ModErrAccess", ex.Message); }
            catch (Exception ex) { throw new DownloadException("ModErrNetwork", ex.Message); }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }
    }
}
