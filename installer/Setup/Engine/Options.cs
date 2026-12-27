using System;
using System.Collections.Generic;
using System.Linq;

namespace Watted.Setup.Engine
{
    public enum UiMode { Full, Silent, VerySilent }

    /// <summary>
    /// Wiersz poleceń. Rozumie też przełączniki w stylu Inno Setup, bo tak uruchamia instalator
    /// aktualizacja z Watted 3.5.0 (/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH).
    /// </summary>
    public sealed class SetupArgs
    {
        public UiMode Mode { get; private set; } = UiMode.Full;
        /// <summary>Po instalacji uruchomić Watted (aktualizacja z programu).</summary>
        public bool Relaunch { get; private set; }
        public string? Dir { get; private set; }
        /// <summary>Dokładny wybór części (bez rdzenia - on jest zawsze), null = domyślny.</summary>
        public HashSet<string>? Components { get; private set; }
        public string? Lang { get; private set; }
        public bool? DesktopIcon { get; private set; }
        public bool? Autostart { get; private set; }
        public List<string> Unknown { get; } = new List<string>();

        public static SetupArgs Parse(IEnumerable<string> args)
        {
            var a = new SetupArgs();
            foreach (var raw in args)
            {
                string arg = raw.Trim();
                if (arg.Length == 0) continue;
                string key = arg, value = "";
                int eq = arg.IndexOf('=');
                if (eq > 0) { key = arg.Substring(0, eq); value = arg.Substring(eq + 1).Trim().Trim('"'); }
                key = key.TrimStart('/', '-').ToLowerInvariant();
                switch (key)
                {
                    case "silent":
                    case "s":
                        if (a.Mode == UiMode.Full) a.Mode = UiMode.Silent;
                        break;
                    case "verysilent":
                    case "quiet":
                    case "q":
                        a.Mode = UiMode.VerySilent;
                        break;
                    case "relaunch":
                        a.Relaunch = true;
                        break;
                    case "dir":
                        if (value.Length > 0) a.Dir = value;
                        break;
                    case "components":
                        a.Components = new HashSet<string>(value.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(s => s.Trim().ToLowerInvariant())
                            .Where(s => Catalog.Find(s) != null && s != Catalog.Core));
                        break;
                    case "lang":
                        a.Lang = value.ToLowerInvariant().StartsWith("en") ? "en" : value.ToLowerInvariant().StartsWith("pl") ? "pl" : null;
                        break;
                    case "desktopicon":
                        a.DesktopIcon = value.Length == 0 || value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);
                        break;
                    case "autostart":
                        a.Autostart = value.Length == 0 || value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);
                        break;
                    // przełączniki Inno Setup bez znaczenia tutaj (instalator i tak nie pyta i nie restartuje)
                    case "suppressmsgboxes":
                    case "norestart":
                    case "closeapplications":
                    case "nocloseapplications":
                    case "sp-":
                        break;
                    default:
                        a.Unknown.Add(raw);
                        break;
                }
            }
            return a;
        }
    }

    /// <summary>Co dokładnie zrobić.</summary>
    public sealed class InstallPlan
    {
        public string TargetDir { get; set; } = "";
        /// <summary>Wybrane części (rdzeń zawsze; PawnIO tylko gdy go jeszcze nie ma).</summary>
        public HashSet<string> Components { get; set; } = new HashSet<string> { Catalog.Core };
        public bool DesktopIcon { get; set; }
        /// <summary>null = nie zmieniać (aktualizacja).</summary>
        public bool? Autostart { get; set; }
        public bool IsUpgrade { get; set; }
        public string? PreviousVersion { get; set; }
        /// <summary>Folder poprzedniej instalacji, gdy był inny niż docelowy (przeniesienie).</summary>
        public string? PreviousDir { get; set; }

        public bool Has(string id) => Components.Contains(id);
    }
}
