using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace Watted.Core
{
    /// <param name="SetupUrl">Instalator z wydania (null, gdy go nie ma - wtedy tylko strona wydania).</param>
    /// <param name="SetupSha256">Suma SHA-256 instalatora podana przez GitHub (null w starszych wydaniach).</param>
    public sealed record UpdateInfo(Version Version, string Tag, string Url, string? SetupUrl = null, long SetupSize = 0, string? SetupSha256 = null);

    /// <summary>
    /// Sprawdza na GitHubie, czy jest nowsze wydanie Watted. Wysyła tylko jedno zapytanie o najnowsze
    /// wydanie (bez żadnych danych o komputerze). Samo niczego nie pobiera - instalator pobiera
    /// <see cref="UpdateInstaller"/> dopiero po kliknięciu "Zainstaluj".
    /// </summary>
    public static class UpdateChecker
    {
        private const string Api = "https://api.github.com/repos/KYOT8/Watted/releases/latest";
        public const string ReleasesPage = "https://github.com/KYOT8/Watted/releases/latest";

        private static readonly Lazy<HttpClient> Http = new(() =>
        {
            var h = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("Watted/" + Current.Short());
            h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return h;
        });

        public static Version Current => Normalize(typeof(UpdateChecker).Assembly.GetName().Version ?? new Version(0, 0, 0));

        public static async Task<UpdateInfo?> CheckAsync()
        {
            try
            {
                using var resp = await Http.Value.GetAsync(Api).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    Log.Write($"Update check: HTTP {(int)resp.StatusCode}");
                    return null;
                }
                var json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) return null;
                if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) return null;
                if (!root.TryGetProperty("tag_name", out var tagEl) || tagEl.GetString() is not { } tag) return null;
                if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) return null;

                // otwieramy w przeglądarce tylko stronę wydań tego repozytorium
                string url = root.TryGetProperty("html_url", out var u) && u.GetString() is { } s &&
                             s.StartsWith("https://github.com/KYOT8/Watted/", StringComparison.OrdinalIgnoreCase)
                    ? s
                    : ReleasesPage;
                // instalator: Watted-Setup-x.y.z.exe z tego repozytorium (adres, rozmiar, suma SHA-256)
                string? setupUrl = null, sha = null;
                long size = 0;
                string wanted = $"Watted-Setup-{Normalize(version).Short()}.exe";
                if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in assets.EnumerateArray())
                    {
                        if (!a.TryGetProperty("name", out var n) || !string.Equals(n.GetString(), wanted, StringComparison.OrdinalIgnoreCase)) continue;
                        if (a.TryGetProperty("browser_download_url", out var d) && d.GetString() is { } du &&
                            du.StartsWith("https://github.com/KYOT8/Watted/releases/download/", StringComparison.OrdinalIgnoreCase))
                            setupUrl = du;
                        if (a.TryGetProperty("size", out var sz) && sz.TryGetInt64(out long l)) size = l;
                        if (a.TryGetProperty("digest", out var dg) && dg.GetString() is { } dgs &&
                            dgs.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) && dgs.Length == 7 + 64)
                            sha = dgs[7..];
                    }
                }
                return new UpdateInfo(Normalize(version), tag, url, setupUrl, size, sha);
            }
            catch (Exception ex)
            {
                Log.Write("Update check: " + ex.Message);
                return null;
            }
        }

        public static bool IsNewer(Version v) => Normalize(v) > Current;

        private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

        /// <summary>"4.7.14", a przy samej poprawce "4.7.14.1".</summary>
        public static string Short(this Version v) =>
            v.Revision > 0 ? $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }
}
