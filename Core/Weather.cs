using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Watted.Core
{
    /// <summary>Miejsce znalezione po nazwie miasta.</summary>
    public sealed record WeatherPlace(string Name, string Region, double Lat, double Lon);

    public sealed record WeatherDay(DateTime Date, int Code, double Max, double Min);

    public sealed record WeatherNow(double Temp, double Feels, int Code, bool Day, IReadOnlyList<WeatherDay> Days, DateTime At);

    /// <summary>
    /// Pogoda z Open-Meteo (bez konta i klucza). Wysyłane są tylko: wpisana nazwa miasta przy wyszukiwaniu
    /// i zaokrąglone współrzędne przy pobieraniu pogody.
    /// </summary>
    public static class Weather
    {
        private static readonly Lazy<HttpClient> Http = new(() =>
        {
            var h = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("Watted (https://github.com/KYOT8/Watted)");
            return h;
        });

        private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        /// <summary>Jedno miejsce po przecinku to około 10 km - do pogody wystarczy, a dokładny adres zostaje na komputerze.</summary>
        public static double Round(double v) => Math.Round(v, 1);

        public static string SearchUrl(string city, string lang) =>
            "https://geocoding-api.open-meteo.com/v1/search?name=" + Uri.EscapeDataString(city.Trim()) + "&count=6&format=json&language=" + lang;

        public static string ForecastUrl(double lat, double lon, bool metric) =>
            "https://api.open-meteo.com/v1/forecast?latitude=" + N(Round(lat)) + "&longitude=" + N(Round(lon)) +
            "&current=temperature_2m,apparent_temperature,weather_code,is_day&daily=weather_code,temperature_2m_max,temperature_2m_min&forecast_days=4&timezone=auto" +
            (metric ? "" : "&temperature_unit=fahrenheit");

        public static async Task<List<WeatherPlace>> Search(string city, string lang) =>
            ParsePlaces(await Http.Value.GetStringAsync(SearchUrl(city, lang)).ConfigureAwait(false));

        public static async Task<WeatherNow?> Get(double lat, double lon, bool metric) =>
            ParseForecast(await Http.Value.GetStringAsync(ForecastUrl(lat, lon, metric)).ConfigureAwait(false), DateTime.Now);

        public static List<WeatherPlace> ParsePlaces(string json)
        {
            var list = new List<WeatherPlace>();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("results", out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
            foreach (var r in arr.EnumerateArray())
            {
                string S(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                if (!r.TryGetProperty("latitude", out var la) || !r.TryGetProperty("longitude", out var lo) || S("name").Length == 0) continue;
                string region = string.Join(", ", new[] { S("admin1"), S("country") }.Where(x => x.Length > 0));
                list.Add(new WeatherPlace(S("name"), region, la.GetDouble(), lo.GetDouble()));
            }
            return list;
        }

        public static WeatherNow? ParseForecast(string json, DateTime at)
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("current", out var c)) return null;
            double D(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
            var days = new List<WeatherDay>();
            if (doc.RootElement.TryGetProperty("daily", out var d) && d.TryGetProperty("time", out var time))
            {
                double At(string k, int i) => d.TryGetProperty(k, out var a) && i < a.GetArrayLength() && a[i].ValueKind == JsonValueKind.Number ? a[i].GetDouble() : 0;
                for (int i = 0; i < time.GetArrayLength(); i++)
                    if (DateTime.TryParse(time[i].GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                        days.Add(new WeatherDay(day, (int)At("weather_code", i), At("temperature_2m_max", i), At("temperature_2m_min", i)));
            }
            double temp = D(c, "temperature_2m");
            return new WeatherNow(temp, c.TryGetProperty("apparent_temperature", out _) ? D(c, "apparent_temperature") : temp,
                                  (int)D(c, "weather_code"), D(c, "is_day") != 0, days, at);
        }

        /// <summary>Kod pogody WMO → ikona (App.xaml) i klucz opisu.</summary>
        public static (string Icon, string Text) Describe(int code, bool day) => code switch
        {
            0 => (day ? "IcoSun" : "IcoMoon", "WxClear"),
            1 => (day ? "IcoSun" : "IcoMoon", "WxMostlyClear"),
            2 => (day ? "IcoPartly" : "IcoCloud", "WxPartly"),
            3 => ("IcoCloud", "WxCloudy"),
            45 or 48 => ("IcoFog", "WxFog"),
            >= 51 and <= 57 => ("IcoRain", "WxDrizzle"),
            >= 61 and <= 67 => ("IcoRain", "WxRain"),
            >= 71 and <= 77 => ("IcoSnow", "WxSnow"),
            >= 80 and <= 82 => ("IcoRain", "WxShowers"),
            85 or 86 => ("IcoSnow", "WxSnow"),
            >= 95 => ("IcoStorm", "WxStorm"),
            _ => ("IcoCloud", "WxCloudy"),
        };

        /// <summary>
        /// Przybliżone położenie z usługi lokalizacji Windows - tylko na wyraźne kliknięcie. Null, gdy lokalizacja jest wyłączona
        /// albo Windows jej nie zna.
        /// </summary>
        public static async Task<(double Lat, double Lon)?> Detect()
        {
            const string script =
                "Add-Type -AssemblyName System.Device;" +
                "$w=New-Object System.Device.Location.GeoCoordinateWatcher([System.Device.Location.GeoPositionAccuracy]::Default);" +
                "[void]$w.TryStart($false,[TimeSpan]::FromSeconds(4));" +
                "for($i=0;$i -lt 40 -and $w.Position.Location.IsUnknown;$i++){Start-Sleep -Milliseconds 250};" +
                "$l=$w.Position.Location;$w.Stop();" +
                "if(-not $l.IsUnknown){[string]::Format([Globalization.CultureInfo]::InvariantCulture,'{0:0.0};{1:0.0}',$l.Latitude,$l.Longitude)}";
            var psi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return null;
            var read = p.StandardOutput.ReadToEndAsync();
            using var limit = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(25));
            try { await p.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } return null; }
            return ParsePosition(await read);
        }

        public static (double Lat, double Lon)? ParsePosition(string text)
        {
            var parts = text.Trim().Split(';');
            return parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var la)
                                     && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var lo)
                                     && Math.Abs(la) <= 90 && Math.Abs(lo) <= 180 ? (Round(la), Round(lo)) : null;
        }
    }
}
