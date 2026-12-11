using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace Watted.Core
{
    public sealed class PowerPlan
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = "";
        public string Description { get; init; } = "";
        public bool IsBuiltIn => PowerPlans.BuiltIn.Contains(Id);
    }

    /// <summary>Wartości jednego ustawienia planu: na zasilaczu (AC) i na baterii (DC).</summary>
    public readonly record struct AcDc(uint? Ac, uint? Dc);

    /// <summary>
    /// Plany zasilania Windows przez powrprof.dll - to samo, co robi Panel sterowania i powercfg.
    /// Tryb zasilania (Najlepsza efektywność / Zrównoważony / Najlepsza wydajność) to tzw. "overlay"
    /// - funkcja nieopisana oficjalnie, ale używana przez Windows od 10 (1709) do dziś.
    /// </summary>
    public static class PowerPlans
    {
        // --- plany wbudowane w Windows
        public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
        public static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
        public static readonly Guid PowerSaver = new("a1841308-3541-4fab-bc81-f71556f20b4a");
        public static readonly Guid Ultimate = new("e9a42b02-d5df-448d-aa00-03f14749eb61");
        public static readonly HashSet<Guid> BuiltIn = new() { Balanced, HighPerformance, PowerSaver, Ultimate };

        // --- tryb zasilania (overlay)
        public static readonly Guid ModeEfficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
        public static readonly Guid ModeBalanced = Guid.Empty;
        public static readonly Guid ModePerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");
        private static readonly Guid ModeBetterBattery = new("3af9b8d9-7c97-431d-ad78-34a8bfea439f");

        // --- ustawienia w planie
        public static readonly Guid SubVideo = new("7516b95f-f776-4464-8c53-06167f40cc99");
        public static readonly Guid VideoIdle = new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");      // s
        public static readonly Guid SubSleep = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
        public static readonly Guid StandbyIdle = new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");    // s
        public static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
        public static readonly Guid ProcMax = new("bc5038f7-23e0-4960-96da-33abaf5935ec");        // %
        public static readonly Guid ProcBoost = new("be337238-0d82-4146-a960-4f3749d470c7");      // 0 = wył.
        public static readonly Guid ProcMin = new("893dee8e-2bef-41e0-89c6-b55d0929964c");        // %
        public static readonly Guid ProcEpp = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");        // 0 = wydajność, 100 = oszczędzanie

        private const uint AccessScheme = 16;
        private const uint ErrorNoMoreItems = 259;

        // ================================================================== plany

        public static List<PowerPlan> List()
        {
            var list = new List<PowerPlan>();
            try
            {
                var buf = new byte[16];
                for (uint i = 0; ; i++)
                {
                    uint size = 16;
                    uint r = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, i, buf, ref size);
                    if (r == ErrorNoMoreItems) break;
                    if (r != 0) { Log.Write($"PowerEnumerate error {r}"); break; }
                    var id = new Guid(buf);
                    list.Add(new PowerPlan { Id = id, Name = ReadName(id), Description = ReadDescription(id) });
                }
            }
            catch (Exception ex) { Log.Write("Power plans list", ex); }
            return list;
        }

        public static Guid? Active()
        {
            try
            {
                if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr p) != 0 || p == IntPtr.Zero) return null;
                try { return Marshal.PtrToStructure<Guid>(p); }
                finally { LocalFree(p); }
            }
            catch (Exception ex) { Log.Write("Power active", ex); return null; }
        }

        public static bool SetActive(Guid id)
        {
            try
            {
                uint r = PowerSetActiveScheme(IntPtr.Zero, ref id);
                if (r != 0) Log.Write($"PowerSetActiveScheme error {r}");
                return r == 0;
            }
            catch (Exception ex) { Log.Write("Power set active", ex); return false; }
        }

        /// <summary>Dodaje kopię planu wbudowanego (tak jak powercfg -duplicatescheme). Zwraca Guid nowego planu.</summary>
        public static Guid? Duplicate(Guid source)
        {
            try
            {
                IntPtr dest = IntPtr.Zero;
                uint r = PowerDuplicateScheme(IntPtr.Zero, ref source, ref dest);
                if (r != 0 || dest == IntPtr.Zero) { Log.Write($"PowerDuplicateScheme {source} error {r}"); return null; }
                try { return Marshal.PtrToStructure<Guid>(dest); }
                finally { LocalFree(dest); }
            }
            catch (Exception ex) { Log.Write("Power duplicate", ex); return null; }
        }

        public static bool Delete(Guid id)
        {
            try
            {
                uint r = PowerDeleteScheme(IntPtr.Zero, ref id);
                if (r != 0) Log.Write($"PowerDeleteScheme error {r}");
                return r == 0;
            }
            catch (Exception ex) { Log.Write("Power delete", ex); return false; }
        }

        // ================================================================== tryb zasilania

        /// <summary>Czy ta wersja Windows ma tryb zasilania (overlay).</summary>
        public static bool ModeSupported
        {
            get
            {
                try { return PowerGetEffectiveOverlayScheme(out _) == 0; }
                catch { return false; }
            }
        }

        private static string ModeName(Guid g) =>
            g == ModePerformance ? "performance" : g == ModeEfficiency || g == ModeBetterBattery ? "efficiency" : "balanced";

        private static Guid ModeGuid(string mode) =>
            mode switch { "performance" => ModePerformance, "efficiency" => ModeEfficiency, _ => ModeBalanced };

        /// <summary>
        /// Tryb wybrany w Ustawieniach Windows dla danego źródła zasilania ("efficiency" / "balanced" / "performance").
        /// Windows 11 ma do tego oficjalne funkcje (PowerGet/SetUserConfigured...PowerMode); na starszych
        /// systemach zwracamy tryb faktycznie działający (overlay).
        /// </summary>
        public static string? GetMode(bool onAc)
        {
            try
            {
                uint r = onAc ? PowerGetUserConfiguredACPowerMode(out var g) : PowerGetUserConfiguredDCPowerMode(out g);
                if (r == 0) return ModeName(g);
            }
            catch (EntryPointNotFoundException) { }
            catch (Exception ex) { Log.Write("Power mode get", ex); }

            try { return PowerGetEffectiveOverlayScheme(out var o) == 0 ? ModeName(o) : null; }
            catch { return null; }
        }

        /// <summary>
        /// Ustawia tryb zasilania tak, jak zrobiłyby to Ustawienia Windows - widać go potem
        /// w Ustawienia → System → Zasilanie. ac/dc: dla którego źródła zasilania zapisać.
        /// </summary>
        public static bool SetMode(string mode, bool ac = true, bool dc = true)
        {
            var g = ModeGuid(mode);
            bool userApi = false, ok = true;
            try
            {
                if (ac) { var t = g; uint r = PowerSetUserConfiguredACPowerMode(ref t); if (r != 0) { Log.Write($"SetUserConfiguredAC error {r}"); ok = false; } }
                if (dc) { var t = g; uint r = PowerSetUserConfiguredDCPowerMode(ref t); if (r != 0) { Log.Write($"SetUserConfiguredDC error {r}"); ok = false; } }
                userApi = true;
            }
            catch (EntryPointNotFoundException) { }
            catch (Exception ex) { Log.Write("Power mode set", ex); ok = false; }

            // starsze Windows (i natychmiastowe zastosowanie na bieżącym źródle zasilania)
            try
            {
                uint r = PowerSetActiveOverlayScheme(g);
                if (r != 0) { Log.Write($"PowerSetActiveOverlayScheme error {r}"); if (!userApi) ok = false; }
            }
            catch (Exception ex) { Log.Write("Power overlay", ex); if (!userApi) ok = false; }
            return ok;
        }

        // ================================================================== ustawienia planu

        public static AcDc Read(Guid scheme, Guid sub, Guid setting)
        {
            uint? ac = null, dc = null;
            try { if (PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint v) == 0) ac = v; } catch { }
            try { if (PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint v) == 0) dc = v; } catch { }
            return new AcDc(ac, dc);
        }

        /// <summary>Zapisuje wartość i od razu ją stosuje (ponowne ustawienie aktywnego planu).</summary>
        public static bool Write(Guid scheme, Guid sub, Guid setting, bool ac, uint value)
        {
            try
            {
                uint r = ac
                    ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, value)
                    : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, value);
                if (r != 0) { Log.Write($"PowerWrite{(ac ? "AC" : "DC")} error {r}"); return false; }
                if (Active() == scheme) SetActive(scheme);
                return true;
            }
            catch (Exception ex) { Log.Write("Power write", ex); return false; }
        }

        // ================================================================== nazwy

        /// <summary>Nazwa planu wbudowanego w języku Windows (null, gdy Windows go nie ma nawet ukrytego).</summary>
        public static string? TemplateName(Guid id)
        {
            var n = ReadName(id);
            return n == id.ToString() || string.IsNullOrWhiteSpace(n) ? null : n;
        }

        private static string ReadName(Guid id)
        {
            try
            {
                uint size = 0;
                PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, null, ref size);
                if (size == 0) return id.ToString();
                var buf = new byte[size];
                if (PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, buf, ref size) != 0) return id.ToString();
                return Encoding.Unicode.GetString(buf).TrimEnd('\0');
            }
            catch { return id.ToString(); }
        }

        private static string ReadDescription(Guid id)
        {
            try
            {
                uint size = 0;
                PowerReadDescription(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, null, ref size);
                if (size == 0) return "";
                var buf = new byte[size];
                if (PowerReadDescription(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, buf, ref size) != 0) return "";
                return Encoding.Unicode.GetString(buf).TrimEnd('\0');
            }
            catch { return ""; }
        }

        // ================================================================== P/Invoke

        [DllImport("powrprof.dll")]
        private static extern uint PowerEnumerate(IntPtr rootPowerKey, IntPtr schemeGuid, IntPtr subGroupGuid,
            uint accessFlags, uint index, byte[] buffer, ref uint bufferSize);

        [DllImport("powrprof.dll")]
        private static extern uint PowerReadFriendlyName(IntPtr rootPowerKey, ref Guid schemeGuid, IntPtr subGroupGuid,
            IntPtr powerSettingGuid, byte[]? buffer, ref uint bufferSize);

        [DllImport("powrprof.dll")]
        private static extern uint PowerReadDescription(IntPtr rootPowerKey, ref Guid schemeGuid, IntPtr subGroupGuid,
            IntPtr powerSettingGuid, byte[]? buffer, ref uint bufferSize);

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerDuplicateScheme(IntPtr rootPowerKey, ref Guid sourceSchemeGuid, ref IntPtr destinationSchemeGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerDeleteScheme(IntPtr rootPowerKey, ref Guid schemeGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid,
            ref Guid powerSettingGuid, out uint acValueIndex);

        [DllImport("powrprof.dll")]
        private static extern uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid,
            ref Guid powerSettingGuid, out uint dcValueIndex);

        [DllImport("powrprof.dll")]
        private static extern uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid,
            ref Guid powerSettingGuid, uint acValueIndex);

        [DllImport("powrprof.dll")]
        private static extern uint PowerWriteDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subGroupGuid,
            ref Guid powerSettingGuid, uint dcValueIndex);

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetEffectiveOverlayScheme(out Guid overlaySchemeGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerSetActiveOverlayScheme(Guid overlaySchemeGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetUserConfiguredACPowerMode(out Guid powerModeGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetUserConfiguredDCPowerMode(out Guid powerModeGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerSetUserConfiguredACPowerMode(ref Guid powerModeGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerSetUserConfiguredDCPowerMode(ref Guid powerModeGuid);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);
    }
}
