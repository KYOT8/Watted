using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Niezapisane zmiany na stronie (Personalizacja, Widżet): stan ustawień z chwili otwarcia strony (albo ostatniego
    /// "Zapisz"), sprawdzenie, czy coś się od tego czasu zmieniło, i cofnięcie zmian do zapamiętanego stanu.
    /// Zmiany działają od razu (widać je na pasku i w aplikacji) - pasek "Zapisz / Cofnij" pyta, czy je zostawić.
    /// </summary>
    public sealed class ChangeTracker
    {
        private sealed class Entry
        {
            public string Name = "";
            public Func<object?> Get = () => null;
            public Action<object?> Set = _ => { };
        }

        private readonly List<Entry> _entries = new();
        private object?[]? _snap;

        /// <summary>Śledzenie włączone (strona otwarta).</summary>
        public bool Active => _snap != null;

        /// <summary>Właściwości obiektu (odczyt i zapis przez ich własne gettery i settery - te same, których używa strona).</summary>
        public ChangeTracker Track(object owner, params string[] props)
        {
            foreach (var p in props)
            {
                var pi = owner.GetType().GetProperty(p, BindingFlags.Public | BindingFlags.Instance);
                if (pi == null || !pi.CanRead || !pi.CanWrite)
                {
                    Log.Write("Change tracker: no property " + owner.GetType().Name + "." + p);
                    continue;
                }
                _entries.Add(new Entry { Name = p, Get = () => pi.GetValue(owner), Set = v => pi.SetValue(owner, v) });
            }
            return this;
        }

        /// <summary>Wartość spoza właściwości (np. listy pozycji widżetu, tapeta). Get musi zwracać kopię.</summary>
        public ChangeTracker Track(string name, Func<object?> get, Action<object?> set)
        {
            _entries.Add(new Entry { Name = name, Get = get, Set = set });
            return this;
        }

        public void Snapshot()
        {
            var snap = new object?[_entries.Count];
            for (int i = 0; i < _entries.Count; i++)
            {
                try { snap[i] = _entries[i].Get(); }
                catch (Exception ex) { Log.Write("Change tracker " + _entries[i].Name, ex); snap[i] = null; }
            }
            _snap = snap;
        }

        public void Stop() => _snap = null;

        /// <summary>
        /// Obecne wartości wskazanych pozycji stają się zapamiętanymi (zmiana zrobiona przez Watted, nie przez użytkownika -
        /// np. harmonogram trybu ciemnego - nie ma wywoływać paska "Zapisz").
        /// </summary>
        public void Rebase(params string[] names)
        {
            var snap = _snap;
            if (snap == null) return;
            for (int i = 0; i < _entries.Count; i++)
            {
                if (Array.IndexOf(names, _entries[i].Name) < 0) continue;
                try { snap[i] = _entries[i].Get(); } catch { }
            }
        }

        /// <summary>Czy coś różni się od zapamiętanego stanu.</summary>
        public bool Changed()
        {
            var snap = _snap;
            if (snap == null) return false;
            for (int i = 0; i < _entries.Count; i++)
            {
                try
                {
                    if (!Same(_entries[i].Get(), snap[i])) return true;
                }
                catch { }
            }
            return false;
        }

        /// <summary>Przywraca zapamiętane wartości (tylko te, które się zmieniły; w kolejności dodania).</summary>
        public void Revert()
        {
            var snap = _snap;
            if (snap == null) return;
            for (int i = 0; i < _entries.Count; i++)
            {
                try
                {
                    if (!Same(_entries[i].Get(), snap[i])) _entries[i].Set(snap[i]);
                }
                catch (Exception ex) { Log.Write("Revert " + _entries[i].Name, ex); }
            }
        }

        /// <summary>Porównanie wartości: zwykłe Equals, listy i słowniki - po zawartości.</summary>
        private static bool Same(object? a, object? b)
        {
            if (a is IDictionary da && b is IDictionary db)
            {
                if (da.Count != db.Count) return false;
                foreach (DictionaryEntry e in da)
                    if (!db.Contains(e.Key) || !Equals(db[e.Key], e.Value)) return false;
                return true;
            }
            if (a is IEnumerable ea && b is IEnumerable eb && a is not string && b is not string)
                return ea.Cast<object?>().SequenceEqual(eb.Cast<object?>());
            return Equals(a, b);
        }
    }
}
