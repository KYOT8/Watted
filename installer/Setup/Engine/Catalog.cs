using System;
using System.Collections.Generic;
using System.Linq;

namespace Watted.Setup.Engine
{
    /// <summary>Część do zainstalowania.</summary>
    public sealed class ComponentDef
    {
        public ComponentDef(string id, bool required, params string[] requires)
        {
            Id = id;
            Required = required;
            Requires = requires;
        }

        public string Id { get; }
        /// <summary>Zawsze instalowana (sam program).</summary>
        public bool Required { get; }
        /// <summary>Części, bez których ta nie działa (instalowane razem z nią, o ile już ich nie ma w systemie).</summary>
        public string[] Requires { get; }
    }

    /// <summary>Zmiana, którą wybór zrobił sam z powodu zależności - instalator o niej mówi.</summary>
    public sealed class AutoChange
    {
        public AutoChange(string id, bool selected, string because)
        {
            Id = id;
            Selected = selected;
            Because = because;
        }

        public string Id { get; }
        public bool Selected { get; }
        /// <summary>Część, której wybór to spowodował.</summary>
        public string Because { get; }
    }

    /// <summary>
    /// Co można zainstalować i co od czego zależy. Moduł Testy potrzebuje sterownika PawnIO
    /// (temperatura procesora - automatyczne zatrzymanie testu stabilności). Sterownik, który już
    /// jest w systemie, spełnia zależność i nie jest instalowany drugi raz.
    /// </summary>
    public static class Catalog
    {
        public const string Core = "core", Tests = "tests", Tools = "tools", PawnIo = "pawnio";

        public static readonly ComponentDef[] All =
        {
            new ComponentDef(Core, true),
            new ComponentDef(Tests, false, PawnIo),
            new ComponentDef(Tools, false),
            new ComponentDef(PawnIo, false),
        };

        public static ComponentDef? Find(string id) => All.FirstOrDefault(c => c.Id == id);

        /// <summary>Moduły (pliki w {app}\modules).</summary>
        public static readonly string[] Modules = { Tests, Tools };

        public static string ModuleFile(string id) => id == Tests ? "Watted.Module.Tests.dll" : id == Tools ? "Watted.Module.Tools.dll" : "";

        /// <summary>
        /// Zaznacza albo odznacza część i pilnuje zależności:
        /// włączenie dobiera to, czego część wymaga (jeśli tego nie ma w systemie),
        /// wyłączenie wyłącza części, które bez niej by nie działały.
        /// </summary>
        public static HashSet<string> Toggle(IEnumerable<string> current, string id, bool on, Func<string, bool> presentOnSystem, List<AutoChange>? changes = null)
        {
            var sel = new HashSet<string>(current);
            var def = Find(id);
            if (def == null) return sel;
            if (def.Required) { sel.Add(id); return sel; }
            if (presentOnSystem(id) && IsSystemPart(id)) { return Normalize(sel, presentOnSystem); }   // np. PawnIO już jest

            if (on)
            {
                sel.Add(id);
                AddRequirements(sel, id, presentOnSystem, changes);
            }
            else
            {
                sel.Remove(id);
                RemoveDependents(sel, id, presentOnSystem, changes);
            }
            return sel;
        }

        /// <summary>Doprowadza wybór do zgodności z zależnościami (np. wybór z wiersza poleceń).</summary>
        public static HashSet<string> Normalize(IEnumerable<string> current, Func<string, bool> presentOnSystem, List<AutoChange>? changes = null)
        {
            var sel = new HashSet<string>(current.Where(id => Find(id) != null));
            foreach (var c in All.Where(c => c.Required)) sel.Add(c.Id);
            // część systemowa, która już jest, nie jest instalowana drugi raz
            foreach (var c in All)
                if (IsSystemPart(c.Id) && presentOnSystem(c.Id)) sel.Remove(c.Id);
            foreach (var id in sel.ToList()) AddRequirements(sel, id, presentOnSystem, changes);
            return sel;
        }

        /// <summary>Część poza folderem programu (sterownik) - jej obecność sprawdza się w systemie, nie w Watted.</summary>
        public static bool IsSystemPart(string id) => id == PawnIo;

        /// <summary>Czy część po instalacji będzie dostępna (wybrana albo już w systemie).</summary>
        public static bool Satisfied(IEnumerable<string> sel, string id, Func<string, bool> presentOnSystem) =>
            sel.Contains(id) || (IsSystemPart(id) && presentOnSystem(id));

        /// <summary>Brakujące zależności wybranych części (pusta lista = wybór jest spójny).</summary>
        public static List<(string Id, string Missing)> Missing(IEnumerable<string> sel, Func<string, bool> presentOnSystem)
        {
            var list = new List<(string, string)>();
            var s = sel.ToList();
            foreach (var id in s)
                foreach (var req in Find(id)?.Requires ?? new string[0])
                    if (!Satisfied(s, req, presentOnSystem)) list.Add((id, req));
            return list;
        }

        private static void AddRequirements(HashSet<string> sel, string id, Func<string, bool> presentOnSystem, List<AutoChange>? changes)
        {
            foreach (var req in Find(id)?.Requires ?? new string[0])
            {
                if (Satisfied(sel, req, presentOnSystem)) continue;
                sel.Add(req);
                changes?.Add(new AutoChange(req, true, id));
                AddRequirements(sel, req, presentOnSystem, changes);
            }
        }

        private static void RemoveDependents(HashSet<string> sel, string id, Func<string, bool> presentOnSystem, List<AutoChange>? changes)
        {
            if (Satisfied(sel, id, presentOnSystem)) return;
            foreach (var c in All)
            {
                if (!sel.Contains(c.Id) || c.Required || !c.Requires.Contains(id)) continue;
                sel.Remove(c.Id);
                changes?.Add(new AutoChange(c.Id, false, id));
                RemoveDependents(sel, c.Id, presentOnSystem, changes);
            }
        }
    }
}
