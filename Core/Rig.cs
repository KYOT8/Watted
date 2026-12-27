using System;
using System.Collections.Generic;
using System.Linq;

namespace Watted.Core
{
    public enum RigForm { Desktop, Laptop, Mini }

    /// <summary>
    /// Co jest w środku komputera - tyle, ile trzeba do narysowania modelu na pierwszym ekranie.
    /// Wszystko z wykrytego sprzętu; ręcznie wybiera się tylko obudowę i rodzaj chłodzenia, bo tych Windows nie zna.
    /// </summary>
    public sealed record RigInfo
    {
        public RigForm Form { get; init; }
        public int Cpus { get; init; } = 1;
        /// <summary>Osobne karty graficzne; w laptopie druga i kolejne stoją obok, w zewnętrznej obudowie.</summary>
        public int Gpus { get; init; }
        /// <summary>Grafika w procesorze.</summary>
        public bool Igpu { get; init; }
        public int RamSticks { get; init; } = 2;
        public int RamSlots { get; init; } = 4;
        public bool RamSoldered { get; init; }
        public int Nvme { get; init; }
        public int Ssd { get; init; }
        public int Hdd { get; init; }
        /// <summary>Dyski podłączone z zewnątrz.</summary>
        public int External { get; init; }
        /// <summary>Wentylatory obudowy (stacjonarny) albo w środku laptopa.</summary>
        public int Fans { get; init; }
        public bool Water { get; init; }
        public bool Battery { get; init; }
        /// <summary>"classic", "aquarium", "compact" albo "open".</summary>
        public string Case { get; init; } = "classic";

        /// <summary>Gdzie wisi chłodnica: "top", "front", "rear" albo "side".</summary>
        public string Radiator { get; init; } = "top";

        public static readonly string[] Cases = { "classic", "aquarium", "compact", "open" };

        /// <summary>Miejsca na chłodnicę w danej obudowie (pierwsze jest domyślne).</summary>
        public static string[] Radiators(string caseKind) => caseKind switch
        {
            "classic" => new[] { "top", "front", "rear" },
            "compact" => new[] { "top", "front" },
            _ => new[] { "top", "side" },
        };

        /// <summary>Dysk na jedną z grup: "nvme", "ssd", "hdd" albo "ext" (podłączony z zewnątrz).</summary>
        public static string DriveGroup(string type)
        {
            if (type.Contains("NVMe", StringComparison.OrdinalIgnoreCase)) return "nvme";
            if (type.Contains("USB", StringComparison.OrdinalIgnoreCase) || type.Equals("SD", StringComparison.OrdinalIgnoreCase)) return "ext";
            return type.Contains("HDD", StringComparison.OrdinalIgnoreCase) ? "hdd" : "ssd";
        }

        /// <summary>Pompa wśród wentylatorów płyty oznacza chłodzenie wodne.</summary>
        public static bool IsPump(FanReading f) =>
            !f.IsGpu && (f.Name.Contains("pump", StringComparison.OrdinalIgnoreCase) || f.Name.Contains("AIO", StringComparison.OrdinalIgnoreCase) ||
                         f.Name.Contains("W_PUMP", StringComparison.OrdinalIgnoreCase));

        public static RigInfo From(SystemSpecData? d, IReadOnlyList<ComponentReading> parts, IReadOnlyList<string> driveTypes,
            IReadOnlyList<FanReading> fans, bool battery, string caseKind, string cooler, string radiator = "top")
        {
            bool laptop = d?.IsLaptop ?? battery;
            int gpus = parts.Count(c => c.Kind == ComponentKind.Gpu && !c.IsIntegratedGpu);
            bool mini = !laptop && d is { IsMini: true } && gpus == 0;
            var cpu = parts.Where(c => c.Kind == ComponentKind.Cpu).ToList();
            string ram = d?.RamType ?? "";
            int sticks = d?.RamModules.Count ?? 0, slots = d?.RamSlots ?? 0;
            var groups = driveTypes.Select(DriveGroup).ToList();
            var caseFans = fans.Where(f => !f.IsGpu && !f.IsCpuFan && !IsPump(f)).ToList();
            string name = cpu.FirstOrDefault()?.Name ?? d?.CpuName ?? "";
            string kind = Cases.Contains(caseKind) ? caseKind : "classic";
            return new RigInfo
            {
                Form = laptop ? RigForm.Laptop : mini ? RigForm.Mini : RigForm.Desktop,
                Cpus = laptop || mini ? 1 : Math.Clamp(cpu.Count, 1, 4),
                Gpus = Math.Clamp(gpus, 0, laptop ? 3 : 4),
                Igpu = parts.Any(c => c.Kind == ComponentKind.Gpu && c.IsIntegratedGpu),
                RamSoldered = (laptop || mini) && (ram.StartsWith("LPDDR", StringComparison.OrdinalIgnoreCase) || sticks > 4),
                RamSticks = Math.Clamp(sticks == 0 ? 2 : sticks, 1, laptop || mini ? 4 : 16),
                RamSlots = Math.Clamp(Math.Max(slots, sticks), laptop || mini ? 1 : 2, laptop || mini ? 4 : 16),
                Nvme = Math.Min(groups.Count(g => g == "nvme"), laptop || mini ? 3 : 8),
                Ssd = Math.Min(groups.Count(g => g == "ssd"), laptop || mini ? 1 : 8),
                Hdd = Math.Min(groups.Count(g => g == "hdd"), laptop || mini ? 1 : 12),
                External = Math.Min(groups.Count(g => g == "ext"), 3),
                Fans = laptop || mini ? (mini ? 1 : gpus > 0 || PowerCpu(name) ? 2 : 1) : Math.Clamp(caseFans.Count, 0, 9),
                Water = !laptop && !mini && cooler switch { "water" => true, "air" => false, _ => fans.Any(f => IsPump(f) && f.Rpm > 0) },
                Battery = battery,
                Case = kind,
                Radiator = Radiators(kind).Contains(radiator) ? radiator : "top",
            };
        }

        /// <summary>Mocny procesor do laptopa (125H, 9955HX, 7840HS) - takie modele mają zwykle dwa wentylatory.</summary>
        private static bool PowerCpu(string name) =>
            System.Text.RegularExpressions.Regex.IsMatch(name, @"\d(H|HX|HS|HK|HQ)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    public readonly record struct V3(double X, double Y, double Z)
    {
        public static V3 operator +(V3 a, V3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static V3 operator -(V3 a, V3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static V3 operator *(V3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);
        public double Dot(V3 b) => X * b.X + Y * b.Y + Z * b.Z;
        public V3 Cross(V3 b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
    }

    public readonly record struct P2(double X, double Y);

    /// <summary>Układ, w którym leży kształt: podstawa w (U, V), grubość wzdłuż W.</summary>
    public readonly record struct Basis(V3 O, V3 U, V3 V, V3 W)
    {
        public V3 At(double u, double v, double w) => O + U * u + V * v + W * w;
        public double Handed => U.Cross(V).Dot(W) < 0 ? -1 : 1;
        public static readonly Basis Up = new(default, new(1, 0, 0), new(0, 1, 0), new(0, 0, 1));
        /// <summary>Pionowa ścianka przodem do patrzącego, w odległości y.</summary>
        public static Basis Facing(double y) => new(new(0, y, 0), new(1, 0, 0), new(0, 0, 1), new(0, -1, 0));
        /// <summary>Ścianka boczna: patrzy w lewo (dir = -1) albo w prawo (dir = 1).</summary>
        public static Basis Side(double x, int dir) => new(new(x, 0, 0), new(0, 1, 0), new(0, 0, 1), new(dir, 0, 0));
    }

    public enum Tone { Body, BodyTop, Cavity, Frame, Tray, Board, Sink, Part, Dark, Chip, Substrate, Copper, Light, Cell, Rotor, Blade, Hub, Key, Tube, Pcb, Ink, Mark, Pad, Wall, Trace }
    public enum ShapeKind { Solid, Decal, Fan, Tube, Edge, Screen, Text, Keys, Dots, Glass }
    public enum FillKind { None, Charge, Memory, Load }

    /// <summary>Klawisz: położenie na pokrywie, napis i wielkość liter.</summary>
    public readonly record struct KeyCap(double X, double Y, double W, double H, string Text, double Size, bool Dim = false);

    /// <summary>Jeden element modelu. Kształty powstają raz, przy zmianie sprzętu; przy obracaniu zmienia się tylko widok.</summary>
    public sealed class RigShape
    {
        public ShapeKind Kind { get; init; }
        /// <summary>Część, do której należy: "cpu0", "gpu1", "nvme:2"... Pusty - element obudowy.</summary>
        public string Key { get; init; } = "";
        public int Layer { get; init; }
        public Basis B { get; init; } = Basis.Up;
        public P2[] Poly { get; init; } = Array.Empty<P2>();
        public double H0 { get; init; }
        public double H1 { get; init; }
        public Tone Side { get; init; }
        public Tone Top { get; init; }
        /// <summary>Jak mocno element przejmuje kolor temperatury (0 - wcale).</summary>
        public double Heat { get; init; }
        /// <summary>Z której części brać temperaturę, gdy innej niż <see cref="Key"/>.</summary>
        public string HeatKey { get; init; } = "";
        /// <summary>Jasność obrysu; przy krawędziach szyb - ich widoczność.</summary>
        public double Edge { get; init; } = 0.13;
        /// <summary>Ścięta górna krawędź (szerokość skosu): to ona łapie światło i daje wrażenie grubości.</summary>
        public double Bevel { get; init; }
        /// <summary>Lekkie przejście jasności na wierzchu, jak na szczotkowanym metalu (0 - płasko).</summary>
        public double Sheen { get; init; }
        /// <summary>Cień rzucany na to, na czym element leży (0 - bez cienia).</summary>
        public double Shadow { get; init; }
        /// <summary>Wgłębienie w obudowie: obrys otworu i poziom dna. Dno i ścianki rysują się przed częściami, a krawędź po nich.</summary>
        public P2[] Hole { get; init; } = Array.Empty<P2>();
        public double Floor { get; init; }
        public bool Rim { get; init; }
        /// <summary>Stoi obok komputera: rysuje się przed nim albo za nim, zależnie od kąta.</summary>
        public bool Apart { get; init; }
        public KeyCap[] Keys { get; init; } = Array.Empty<KeyCap>();
        /// <summary>Przesunięcie przy rozłożeniu modelu.</summary>
        public V3 Out { get; init; }
        /// <summary>Należy do klapy laptopa (obraca się na zawiasie) albo do pokrywy z klawiaturą (unosi się i znika).</summary>
        public bool Lid { get; init; }
        public bool Deck { get; init; }
        /// <summary>Widoczne tylko od wewnętrznej strony (ściany obudowy).</summary>
        public bool InnerOnly { get; init; }
        public List<RigShape> Decals { get; } = new();

        // wypełnienie zależne od odczytu: prostokąt od U0 (albo V0) do pełnej długości
        public FillKind Fill { get; init; }
        public bool FillUp { get; init; }
        public int Cell { get; init; }
        public int Cells { get; init; } = 1;
        /// <summary>W kolorze akcentu (pasek obciążenia karty).</summary>
        public bool Accent { get; init; }

        /// <summary>Napis (albo klucz podpisu, gdy <see cref="Caption"/>); środek w <see cref="C"/>, wysokość liter w <see cref="R"/>.</summary>
        public string Text { get; init; } = "";
        public bool Caption { get; init; }
        public double MaxWidth { get; init; }

        // wentylator
        public P2 C { get; init; }
        public double R { get; init; }
        public int Dir { get; init; } = 1;
        /// <summary>Przewód / krawędź: kolejne punkty.</summary>
        public V3[] Path { get; init; } = Array.Empty<V3>();

        private P2[]? _inner;
        /// <summary>Wierzch wewnątrz ściętej krawędzi.</summary>
        public P2[] Inner => _inner ??= Bevel > 0 ? Inset(Poly, Bevel) : Poly;

        private P2[]? _halo;
        /// <summary>Obrys nieco większy od kształtu - zewnętrzny brzeg cienia.</summary>
        public P2[] Halo => _halo ??= Inset(Poly, -0.1);

        private (P2[] Foot, P2[] Head, P2[]? Dish)[]? _caps;
        /// <summary>Obrysy klawiszy: podstawa, węższy wierzch i zagłębienie na palec (na dużych klawiszach).</summary>
        public (P2[] Foot, P2[] Head, P2[]? Dish)[] Caps => _caps ??= Array.ConvertAll(Keys, k => (
            RigScene.Rect(k.X, k.Y, k.W, k.H, 0.26, 2),
            RigScene.Rect(k.X + Bevel, k.Y + Bevel, k.W - 2 * Bevel, k.H - 2 * Bevel, 0.2, 2),
            k.H > 1.2 ? RigScene.Rect(k.X + Bevel * 2.2, k.Y + Bevel * 2, k.W - 4.4 * Bevel, k.H - 4.2 * Bevel, 0.28, 2) : null));

        /// <summary>Obrys przesunięty do środka o e (ujemne - na zewnątrz); wierzchołków jest tyle samo.</summary>
        public static P2[] Inset(P2[] poly, double e)
        {
            int n = poly.Length;
            var q = new P2[n];
            for (int i = 0; i < n; i++)
            {
                P2 a = poly[(i + n - 1) % n], p = poly[i], c = poly[(i + 1) % n];
                double ax = p.X - a.X, ay = p.Y - a.Y, cx = c.X - p.X, cy = c.Y - p.Y;
                double al = Math.Max(1e-9, Math.Sqrt(ax * ax + ay * ay)), cl = Math.Max(1e-9, Math.Sqrt(cx * cx + cy * cy));
                // normalne do wewnątrz obu sąsiednich krawędzi (obrys biegnie przeciwnie do wskazówek zegara)
                double nx = -ay / al - cy / cl, ny = ax / al + cx / cl, k = e / Math.Max(0.35, 1 + (ax * cx + ay * cy) / (al * cl));
                q[i] = new P2(p.X + nx * k, p.Y + ny * k);
            }
            return q;
        }

        private V3? _center;
        public V3 Center => _center ??= FindCenter();

        private V3 FindCenter()
        {
            if (Kind == ShapeKind.Fan) return B.At(C.X, C.Y, (H0 + H1) / 2);
            if (Path.Length > 0) return Path[Path.Length / 2];
            double x0 = Poly.Min(p => p.X), x1 = Poly.Max(p => p.X), y0 = Poly.Min(p => p.Y), y1 = Poly.Max(p => p.Y);
            return B.At((x0 + x1) / 2, (y0 + y1) / 2, (H0 + H1) / 2);
        }
    }
}
