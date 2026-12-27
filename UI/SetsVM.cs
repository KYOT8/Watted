using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>Jeden zestaw w galerii: gotowy albo zapisany przez użytkownika.</summary>
    public sealed class LookSetVM : ObservableObject
    {
        private readonly SetsVM _owner;
        private bool _selected, _on;

        public LookSetVM(SetsVM owner, LookSet set) => (_owner, Look) = (owner, set);

        public LookSet Look { get; }
        public bool IsMine => Look.Mine != null;
        public string Name => Look.Mine?.Name ?? Loc.T("Set_" + Look.Key);
        /// <summary>Tak wygląda teraz.</summary>
        public bool IsOn { get => _on; set => Set(ref _on, value); }
        public bool IsSelected { get => _selected; set { if (Set(ref _selected, value) && value) _owner.Selected = this; } }
        internal void Texts() => Raise(nameof(Name));
    }

    /// <summary>Galeria gotowych zestawów: wybór, co z zestawu włączyć, i własne zapisane wyglądy.</summary>
    public sealed class SetsVM : ObservableObject
    {
        private readonly AppSettings _s;
        private LookSetVM? _selected;

        public SetsVM(AppSettings s)
        {
            _s = s;
            Fill();
            Loc.Changed += () => { foreach (var i in Items) i.Texts(); };
        }

        public ObservableCollection<LookSetVM> Items { get; } = new();

        public LookSetVM? Selected
        {
            get => _selected;
            set
            {
                if (!Set(ref _selected, value)) return;
                foreach (var i in Items) i.IsSelected = i == value;
                foreach (var n in new[] { nameof(HasSelected), nameof(IsMine), nameof(HasWall) }) Raise(n);
            }
        }

        public bool HasSelected => _selected != null;
        public bool IsMine => _selected?.IsMine == true;
        /// <summary>Zestaw ma tapetę - bez niej wybór "Tapeta" nic by nie zmieniał.</summary>
        public bool HasWall => _selected?.Look.Art.Length > 0;
        public bool CanUndo => _s.LookUndo != null;
        internal void RaiseUndo() => Raise(nameof(CanUndo));

        private bool Part(string key) => !_s.SetSkip.Contains(key);
        private void Part(string key, bool on, string name)
        {
            if (Part(key) == on) return;
            if (on) _s.SetSkip.Remove(key); else _s.SetSkip.Add(key);
            _s.Save();
            Raise(name);
        }
        public bool PartBar { get => Part("bar"); set => Part("bar", value, nameof(PartBar)); }
        public bool PartStart { get => Part("start"); set => Part("start", value, nameof(PartStart)); }
        public bool PartColors { get => Part("colors"); set => Part("colors", value, nameof(PartColors)); }
        public bool PartWall { get => Part("wall"); set => Part("wall", value, nameof(PartWall)); }
        public bool PartDesk { get => Part("desk"); set => Part("desk", value, nameof(PartDesk)); }
        public bool PartSound { get => Part("sound"); set => Part("sound", value, nameof(PartSound)); }
        public bool HasStart => WinTweaks.IsWindows11;

        public IReadOnlyCollection<string> Parts => LookSets.Parts.Select(p => p.Key).Where(Part).ToList();

        /// <summary>Lista od nowa: po zapisaniu, wczytaniu albo usunięciu własnego wyglądu.</summary>
        public void Fill(string? select = null)
        {
            string? was = select ?? _selected?.Name;
            Items.Clear();
            foreach (var s in LookSets.All) Items.Add(new LookSetVM(this, s));
            foreach (var p in _s.LookProfiles) Items.Add(new LookSetVM(this, LookSet.From(p)));
            Refresh();
            Selected = was == null ? null : Items.LastOrDefault(i => i.Name == was);
        }

        /// <summary>Który zestaw jest teraz włączony.</summary>
        public void Refresh()
        {
            foreach (var i in Items) i.IsOn = LookSets.IsOn(i.Look, _s);
        }

        private string _newName = "";
        public string NewName { get => _newName; set => Set(ref _newName, value); }
    }
}
