using System;
using System.ComponentModel;
using System.Linq;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Strona "Menu Start": wybory obok podglądu. Wszystkie czytają i zmieniają ten sam zapisany układ
    /// (<see cref="SettingsVM.DraftStart"/>), więc podgląd, gotowe układy i kafelki zawsze się zgadzają.
    /// Do prawdziwego menu Start układ trafia dopiero po zapisaniu.
    /// </summary>
    public sealed class StartMenuVM : ObservableObject
    {
        private readonly SettingsVM _settings;

        public StartMenuVM(SettingsVM settings)
        {
            _settings = settings;
            _settings.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(SettingsVM.DraftStart) or nameof(SettingsVM.DraftStartDirty)) Raise(""); };
            Loc.Changed += () => Raise(nameof(OpenText));
        }

        public string Design { get => _settings.DraftStart; set => _settings.DraftStart = value; }

        /// <summary>Otwarcie prawdziwego menu pokazuje zapisany układ, więc niezapisany trzeba najpierw zapisać.</summary>
        public string OpenText => Loc.T(_settings.DraftStartDirty ? "StSaveShow" : "StShow");

        private StartDesign D => StartDesign.Parse(Design);
        private void Change(Func<StartDesign, StartDesign> f) => Design = f(D).ToString();

        /// <summary>Gotowy układ równy obecnemu albo pusty tekst.</summary>
        public string Preset
        {
            get { var d = D; return StartDesign.Presets.FirstOrDefault(p => p.Design.Equals(d)).Key ?? ""; }
            set { foreach (var p in StartDesign.Presets) if (p.Key == value) Design = p.Design.ToString(); }
        }

        public int Icon { get => D.Icon; set => Change(d => d with { Icon = value }); }

        /// <summary>"name", "icon", "tile" (nazwa i tło) albo "tileicon" (samo tło).</summary>
        public string Tile
        {
            get { var d = D; return d.Plates ? d.Names ? "tile" : "tileicon" : d.Names ? "name" : "icon"; }
            set => Change(d => d with { Plates = value.StartsWith("tile", StringComparison.Ordinal), Names = value is "name" or "tile" });
        }

        /// <summary>"windows", "style" albo kolor.</summary>
        public string Back
        {
            get { var b = D.Back; return b.Length == 0 ? "style" : b; }
            set => Change(d => d with { Back = value == "style" ? StartDesign.StyleBack : value });
        }

        /// <summary>Tło Windows ma własną przezroczystość.</summary>
        public bool OwnBack => D.Back != StartDesign.WindowsBack;

        public int Transparency { get => 100 - D.Opacity; set => Change(d => d with { Opacity = 100 - value }); }

        /// <summary>Okno wyszukiwania w tym samym wyglądzie; bez zmian tła i rogów nie ma czego przenosić.</summary>
        public bool SearchToo { get => !D.PlainSearch; set => Change(d => d with { PlainSearch = !value }); }
        public bool HasLook => D.HasLook;

        private bool _searchFailed;
        /// <summary>Wyszukiwania w tym wydaniu Windows nie udało się zmienić.</summary>
        public bool SearchFailed { get => _searchFailed; set => Set(ref _searchFailed, value); }

        private bool _oldMenu;
        /// <summary>W tym Windows działa starsze menu Start - ma inne części, więc zmienia się tylko jego wygląd.</summary>
        public bool OldMenu { get => _oldMenu; set => Set(ref _oldMenu, value); }

        private string _notice = "";
        /// <summary>Dlaczego menu Start wróciło do wyglądu Windows.</summary>
        public string Notice { get => _notice; set { if (Set(ref _notice, value)) Raise(nameof(HasNotice)); } }
        public bool HasNotice => _notice.Length > 0;
    }
}
