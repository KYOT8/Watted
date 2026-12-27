using System;
using System.Collections.Generic;
using System.Linq;

namespace Watted.Core
{
    /// <summary>
    /// Buduje model z listy części. Rozmiary są w centymetrach, zbliżone do prawdziwych, ale to schemat, a nie dokładna kopia:
    /// płyta i obudowa rosną razem z liczbą kart i dysków, żeby każda wykryta część miała swoje miejsce.
    /// </summary>
    public sealed class RigScene
    {
        public RigInfo Rig { get; }
        public List<RigShape> Shapes { get; } = new();
        /// <summary>Punkt części, do którego prowadzi linia etykiety, i przesunięcie przy rozłożeniu.</summary>
        public Dictionary<string, (V3 At, V3 Out)> Anchors { get; } = new();
        public V3 Middle { get; private set; }
        public bool HasLid { get; private set; }
        /// <summary>Głębokość laptopa (zawias leży na tylnej krawędzi) i wysokość, na której zaczyna się pokrywa z klawiaturą.</summary>
        public double Depth { get; private set; }
        public double Deck { get; private set; }

        public double Yaw { get; private set; }
        public double Pitch { get; private set; }
        public (double Min, double Max) PitchRange { get; private set; }

        private RigScene(RigInfo rig) { Rig = rig; }

        public static RigScene Build(RigInfo rig)
        {
            var s = new RigScene(rig);
            if (rig.Form == RigForm.Desktop) s.Desktop();
            else if (rig.Form == RigForm.Laptop) s.Laptop();
            else s.Mini();
            return s;
        }

        // ------------------------------------------------------------------ klocki

        /// <summary>Prostokąt z zaokrąglonymi rogami, przeciwnie do ruchu wskazówek zegara.</summary>
        public static P2[] Rect(double x, double y, double w, double h, double r = 0, int n = 4)
        {
            r = Math.Min(r, Math.Min(w, h) / 2);
            if (r <= 0.001) return new[] { new P2(x, y), new P2(x + w, y), new P2(x + w, y + h), new P2(x, y + h) };
            var list = new List<P2>(4 * (n + 1));
            foreach (var (cx, cy, a) in new[] { (x + w - r, y + r, -Math.PI / 2), (x + w - r, y + h - r, 0.0), (x + r, y + h - r, Math.PI / 2), (x + r, y + r, Math.PI) })
                for (int i = 0; i <= n; i++)
                {
                    double t = a + i * Math.PI / 2 / n;
                    list.Add(new P2(cx + Math.Cos(t) * r, cy + Math.Sin(t) * r));
                }
            return list.ToArray();
        }

        public static P2[] Ring(double x, double y, double r, int n = 36) =>
            Enumerable.Range(0, n).Select(i => new P2(x + Math.Cos(i * 2 * Math.PI / n) * r, y + Math.Sin(i * 2 * Math.PI / n) * r)).ToArray();

        private RigShape Solid(P2[] poly, double h0, double h1, Tone side, Tone? top = null, string key = "", int layer = 3, Basis? b = null,
            double heat = 0, string heatKey = "", double edge = 0.05, V3 @out = default, bool lid = false, bool deck = false, bool inner = false,
            double bevel = 0, double sheen = 0, double? shadow = null, P2[]? hole = null, double floor = 0, bool rim = false, bool apart = false)
        {
            var s = new RigShape
            {
                Kind = ShapeKind.Solid, Poly = poly, H0 = h0, H1 = h1, Side = side, Top = top ?? side, Key = key, Layer = layer, B = b ?? Basis.Up,
                Heat = heat, HeatKey = heatKey, Edge = edge, Out = @out, Lid = lid, Deck = deck, InnerOnly = inner, Bevel = bevel, Sheen = sheen,
                Shadow = shadow ?? (layer is >= 3 and <= 7 && !lid && !deck && hole == null ? Math.Min(0.7, (h1 - h0) * 0.7) : 0),
                Hole = hole ?? Array.Empty<P2>(), Floor = floor, Rim = rim, Apart = apart,
            };
            Shapes.Add(s);
            return s;
        }

        /// <summary>Obudowa z wgłębieniem na części: dno i ścianki rysują się pod nimi, a krawędź i boki na końcu.</summary>
        private RigShape Tub(P2[] poly, P2[] hole, double floor, double h, string key)
        {
            Solid(poly, 0, h, Tone.Wall, Tone.Cavity, key: key, layer: 1, hole: hole, floor: floor, edge: 0);
            return Solid(poly, 0, h, Tone.Body, Tone.BodyTop, layer: 6, hole: hole, floor: floor, rim: true, bevel: 0.12, sheen: 0.05, edge: 0.06);
        }

        /// <summary>Płaski element na kształcie (rysowany zaraz po nim).</summary>
        private static RigShape Decal(RigShape on, P2[] poly, Tone tone, double lift = 0.01, Basis? b = null, double edge = 0,
            FillKind fill = FillKind.None, bool up = false, int cell = 0, int cells = 1, bool accent = false, double? h = null, double heat = 0, double sheen = 0)
        {
            var d = new RigShape
            {
                Kind = ShapeKind.Decal, Poly = poly, H0 = (h ?? on.H1) + lift, H1 = (h ?? on.H1) + lift, Side = tone, Top = tone, Key = on.Key, Layer = on.Layer,
                B = b ?? on.B, Edge = edge, Out = on.Out, Lid = on.Lid, Deck = on.Deck, Fill = fill, FillUp = up, Cell = cell, Cells = cells, Accent = accent,
                Heat = heat, HeatKey = on.HeatKey, Sheen = sheen,
            };
            on.Decals.Add(d);
            return d;
        }

        /// <summary>Napis na wierzchu kształtu, czytany od przodu. Z caption = true to klucz podpisu z odczytów (np. pojemność dysku).</summary>
        private static void Print(RigShape on, string text, double x, double y, double size, Tone tone, double maxWidth, bool caption = false, double lift = 0.025,
            int cell = 0, int cells = 1, Basis? b = null, double? h = null)
        {
            on.Decals.Add(new RigShape
            {
                Kind = ShapeKind.Text, Text = text, Caption = caption, C = new P2(x, y), R = size, MaxWidth = maxWidth, H0 = (h ?? on.H1) + lift, H1 = (h ?? on.H1) + lift,
                Side = tone, Top = tone, Key = on.Key, Layer = on.Layer, B = b ?? on.B, Out = on.Out, Lid = on.Lid, Deck = on.Deck, Cell = cell, Cells = cells,
            });
        }

        /// <summary>Wentylator; z frame w kwadratowej ramce ze śrubami w rogach (obudowa, chłodzenie procesora), bez niej sam wirnik w otworze.</summary>
        private void Fan(double x, double y, double r, double h0, double h1, Basis b, string key, int layer, int dir = 1, V3 @out = default, bool inner = false, bool frame = false)
        {
            double f = r + 0.35;
            var s = new RigShape
            {
                Kind = ShapeKind.Fan, C = new P2(x, y), R = r, H0 = h0, H1 = h1, B = b, Key = key, Layer = layer, Dir = dir, Out = @out, InnerOnly = inner,
                Poly = frame ? Rect(x - f, y - f, 2 * f, 2 * f, 1.1) : Ring(x, y, r), Side = Tone.Rotor, Top = frame ? Tone.Rotor : Tone.Dark,
                Bevel = frame ? 0.18 : 0, Edge = frame ? 0.05 : 0.08, Shadow = frame ? 0.6 : 0,
            };
            if (frame)
            {
                Decal(s, Ring(x, y, r), Tone.Dark, edge: 0.1);
                foreach (double sx in new[] { -1, 1 })
                    foreach (double sy in new[] { -1, 1 }) Decal(s, Ring(x + sx * (f - 0.65), y + sy * (f - 0.65), 0.28, 12), Tone.Dark, 0.012);
            }
            Shapes.Add(s);
        }

        /// <summary>Drobne układy na płycie: (x, y, szerokość, wysokość).</summary>
        private void Chips(double h0, double t, Basis? b, int layer, params (double X, double Y, double W, double H)[] list)
        {
            foreach (var (x, y, w, h) in list) Solid(Rect(x, y, w, h, 0.08, 2), h0, h0 + t, Tone.Dark, key: "board", layer: layer, b: b, edge: 0.08);
        }

        /// <summary>Ścieżki na płycie: cienkie linie po kolejnych punktach.</summary>
        private static void Trace(RigShape on, params P2[] line) =>
            on.Decals.Add(new RigShape { Kind = ShapeKind.Dots, Poly = line, R = 0.07, H0 = on.H1 + 0.01, H1 = on.H1 + 0.01, Top = Tone.Trace, Side = Tone.Trace, Key = on.Key, B = on.B, Layer = on.Layer, Out = on.Out });

        /// <summary>Rząd małych otworów (głośnik).</summary>
        private static void Holes(RigShape on, P2 a, P2 b, double size, double step) =>
            on.Decals.Add(new RigShape { Kind = ShapeKind.Dots, Poly = new[] { a, b }, R = size, MaxWidth = step, H0 = on.H1 + 0.01, H1 = on.H1 + 0.01, Top = Tone.Cavity, Side = Tone.Cavity, Key = on.Key, B = on.B, Layer = on.Layer, Deck = on.Deck });

        private void Edges(double alpha, params (V3 A, V3 B)[] lines)
        {
            foreach (var (a, b) in lines) Shapes.Add(new RigShape { Kind = ShapeKind.Edge, Path = new[] { a, b }, Layer = 9, Edge = alpha });
        }

        private void Anchor(string key, V3 at, V3 @out = default) => Anchors[key] = (at, @out);

        // ------------------------------------------------------------------ laptop

        /// <summary>
        /// Wnętrze laptopa ma stałe strefy: chłodzenie przy zawiasie, pod nim procesor (i osobna grafika z pamięcią), w środkowym
        /// pasie pamięć, dyski M.2 i karta Wi-Fi, z przodu bateria. Zmienia się to, co w strefie: kości w gniazdach albo wlutowane
        /// układy, jeden albo dwa wentylatory, dodatkowe dyski. Wszystko leży w zagłębieniu obudowy, a przykrywa je klawiatura.
        /// </summary>
        private void Laptop()
        {
            const double w = 31.2, d = 22.6, h = 1.4, left = -w / 2, right = w / 2, front = -d / 2, back = d / 2, z = 0.2, b0 = z + 0.17;
            Depth = d;
            Deck = h;
            HasLid = true;
            Yaw = -0.42;
            Pitch = 0.8;
            PitchRange = (0.45, 1.35);
            Middle = new V3(0, 2.2, 4.4);

            var body = Tub(Rect(left, front, w, d, 1.6, 7), Rect(left + 0.75, front + 0.75, w - 1.5, d - 1.3, 0.9), z, h, "base");
            Decal(body, Rect(-12, back - 0.5, 24, 0.36, 0.17, 3), Tone.Cavity);
            Ports(body, left, right);

            // --- środkowy pas: osiem miejsc; pamięć zawsze zaczyna od środka, dyski od prawej strony
            const double upper = 0.3, lower = -2.15, spare = -4.6;   // dolne krawędzie rzędów
            var free = new List<(double X, double Y, double W)>
            {
                (-3.4, upper, 7), (-3.4, lower, 7), (4.7, upper, 9), (4.7, lower, 9), (-13.4, lower, 9), (-13.4, upper, 9), (4.7, spare, 9), (-13.4, spare, 9), (-3.4, spare, 7),
            };
            (double X, double Y) Take(double x, double need)
            {
                int i = free.FindIndex(f => f.X == x);
                if (i < 0) i = free.FindIndex(f => f.W >= need);
                var at = free[i];
                free.RemoveAt(i);
                return (at.X, at.Y);
            }
            var ram = new List<(double X, double Y, bool Full)>();
            if (Rig.RamSoldered) { Take(-3.4, 7); Take(-3.4, 7); }
            else for (int i = 0; i < Math.Max(Rig.RamSlots, Rig.RamSticks); i++)
            {
                var (x, y) = Take(i < 2 ? -3.4 : 99, 7);
                ram.Add((x, y, i < Rig.RamSticks));
            }
            var ssd = new List<(double X, double Y)>();
            for (int i = 0; i < Rig.Nvme; i++) ssd.Add(Take(4.7, 8));
            bool third = ram.Any(r => r.Y == spare) || ssd.Any(s => s.Y == spare);
            double boardY = third ? spare - 0.35 : lower - 0.35;

            var board = Solid(Rect(left + 1.4, boardY, w - 2.8, 9.2 - boardY, 0.5), z, b0, Tone.Board, key: "board", layer: 2, edge: 0.1, bevel: 0.05);
            foreach (double tx in new[] { -0.5, 0, 0.5 }) Trace(board, new P2(-7.2 + tx, 8.8), new P2(-7.2 + tx, 5), new P2(-6.4 + tx, 4.2));
            foreach (double tx in new[] { 0, 0.4, 0.8, 1.2 }) Trace(board, new P2(-2 + tx, 3), new P2(-2 + tx, 2.75), new P2(-1.4 + tx, 2.3));

            // --- chłodzenie: wentylator, żebra przy zawiasie i rurki, które prowadzą do nich ciepło
            bool two = Rig.Fans > 1, gpu = Rig.Gpus > 0;
            const double fanX = 11, fanY = 5.55, fanR = 2.85;
            for (int s = -1; s <= (two ? 1 : -1); s += 2)
            {
                // obudowa dmuchawy przechodzi w żebra
                Solid(Rect(s * fanX - 3.35, fanY - 3, 6.7, 6.85, 1.7, 6), b0, b0 + 0.62, Tone.Part, key: "fan", bevel: 0.12, edge: 0.06);
                Fan(s * fanX, fanY, fanR, b0 + 0.62, b0 + 0.66, Basis.Up, "fan", 4, -s);
                var fins = Solid(Rect(s * fanX - 3.1, 9.4, 6.2, 1, 0.12, 2), z, b0 + 0.62, Tone.Sink, key: "fan", layer: 3, heat: 0.5, heatKey: s > 0 && gpu ? "gpu0" : "cpu0");
                for (int i = 0; i < 20; i++) Decal(fins, Rect(s * fanX - 2.98 + i * 0.302, 9.48, 0.15, 0.84), Tone.Dark);
            }
            Anchor("fan", new V3(two ? fanX : -fanX, fanY - 1.6, b0 + 0.7));

            void Pipe(double x0, double x1, double y, double t, string heat) =>
                Solid(Rect(Math.Min(x0, x1), y, Math.Abs(x1 - x0), t, t * 0.48, 4), b0 + 0.64, b0 + 0.92, Tone.Copper, layer: 5, heat: 0.45, heatKey: heat, bevel: 0.14);
            void Leg(double x, double y, string heat) =>
                Solid(Rect(x - 0.42, y, 0.84, 9.95 - y, 0.38, 4), b0 + 0.4, b0 + 0.66, Tone.Copper, layer: 5, heat: 0.45, heatKey: heat, bevel: 0.14);

            // --- procesor; grafika w środku to osobne pole na tym samym układzie
            double cx = gpu ? -4.1 : 0, cw = gpu ? 5 : 6.6, ch = gpu ? 3.9 : 4.2, cy = 3.1;
            var pad = Solid(Rect(cx - cw / 2, cy, cw, ch, 0.25, 3), b0, b0 + 0.2, Tone.Substrate, key: "cpu0", bevel: 0.05, edge: 0.08);
            for (int i = 0; i < 6; i++) Decal(pad, Rect(cx - cw / 2 + 0.6 + i * (cw - 1.2) / 6, cy + 0.14, 0.42, 0.2, 0.04, 2), Tone.Sink);
            double inner = cw - 1, dieW = Rig.Igpu ? inner * 0.56 : inner * 0.8, dieX = Rig.Igpu ? cx - inner / 2 : cx - dieW / 2, dieH = ch - 1.4;
            var die = Solid(Rect(dieX, cy + 0.5, dieW, dieH, 0.12, 3), b0 + 0.2, b0 + 0.4, Tone.Chip, key: "cpu0", layer: 4, heat: 1, bevel: 0.08, sheen: 0.07);
            Print(die, "CPU", dieX + dieW / 2, cy + 0.5 + dieH / 2, 0.95, Tone.Ink, dieW - 0.3);
            Anchor("cpu0", new V3(dieX + dieW / 2, cy + 0.75, b0 + 0.42));
            if (Rig.Igpu)
            {
                double ix = dieX + dieW + 0.18, iw = cx + inner / 2 - ix;
                var ig = Solid(Rect(ix, cy + 0.5, iw, dieH, 0.12, 3), b0 + 0.2, b0 + 0.4, Tone.Chip, key: "igpu", layer: 4, heat: 1, bevel: 0.08, sheen: 0.07);
                Print(ig, gpu ? "iGPU" : "GPU", ix + iw / 2, cy + 0.5 + dieH / 2, 0.8, Tone.Ink, iw - 0.2);
                Anchor("igpu", new V3(ix + iw / 2, cy + 0.75, b0 + 0.42));
            }
            Leg(cx - 0.6, cy + ch - 0.7, "cpu0");
            if (!gpu) Leg(cx + 0.6, cy + ch - 0.7, "cpu0");
            Pipe(-13.6, gpu && two ? 6.4 : two ? 13.6 : cx + 1.1, 9.42, 0.58, "cpu0");

            // --- osobna grafika: rdzeń i cztery kości jej pamięci
            if (gpu)
            {
                const double gx = 3.5;
                Solid(Rect(gx - 2.1, 3.1, 4.2, 4.2, 0.25, 3), b0, b0 + 0.2, Tone.Substrate, key: "gpu0", bevel: 0.05, edge: 0.08);
                var core = Solid(Rect(gx - 1.45, 3.6, 2.9, 2.6, 0.12, 3), b0 + 0.2, b0 + 0.42, Tone.Chip, key: "gpu0", layer: 4, heat: 1, bevel: 0.08, sheen: 0.07);
                Print(core, "GPU", gx, 4.9, 0.95, Tone.Ink, 2.6);
                foreach (double vx in new[] { gx - 3.75, gx + 2.4 })
                    foreach (double vy in new[] { 3.2, 5.3 })
                        Decal(Solid(Rect(vx, vy, 1.35, 1.75, 0.08, 2), b0, b0 + 0.2, Tone.Dark, key: "gpu0", bevel: 0.05, edge: 0.08), Rect(vx + 0.18, vy + 0.2, 0.2, 0.2, 0.09, 3), Tone.Sink);
                Anchor("gpu0", new V3(gx, 3.85, b0 + 0.44));
                Leg(gx + 0.6, 6.6, "gpu0");
                Leg(gx - 0.6, 6.6, "gpu0");
                Pipe(two ? 13.6 : gx + 1.2, two ? -6 : -13.6, 10.05, 0.5, "gpu0");
            }
            else Chips(b0, 0.16, null, 3, (4.3, 6.9, 0.9, 0.9), (5.6, 6.9, 0.9, 0.9), (4.3, 5.5, 0.9, 0.9), (5.6, 5.5, 0.9, 0.9), (4.5, 3.4, 1.7, 1.3), (-6.6, 6.6, 1.5, 1.5), (-6.5, 4.4, 0.8, 1.2), (-5.3, 4.4, 0.8, 1.2));
            if (!two)   // strona bez wentylatora: układy zasilania i złącza
                Chips(b0, 0.2, null, 3, (8.2, 6.4, 2.6, 1.7), (11.4, 6.4, 2.2, 1.7), (8.2, 3.6, 1.5, 1.5), (10.4, 3.6, 3.2, 1.9));

            // --- pamięć: układy wlutowane w płytę albo kości w gniazdach, w tym samym miejscu
            if (Rig.RamSoldered) Soldered(-3.3, 0.55, b0);
            else for (int i = 0; i < ram.Count; i++) Stick(i, ram[i].X, ram[i].Y, b0, ram[i].Full);
            for (int i = 0; i < ssd.Count; i++) M2(i, ssd[i].X, ssd[i].Y, b0);

            // --- karta Wi-Fi z dwoma złączami antenowymi i drobne układy w wolnym miejscu
            if (free.Any(f => f.X == -13.4 && f.Y == upper))
            {
                var wifi = Solid(Rect(-12.9, upper, 3, 2.1, 0.1, 2), b0 + 0.08, b0 + 0.22, Tone.Pcb, key: "board", edge: 0.12);
                Decal(wifi, Rect(-12.7, upper + 0.2, 2.6, 1.25, 0.08, 2), Tone.Chip, 0.02);
                Print(wifi, "Wi-Fi", -11.4, upper + 0.83, 0.62, Tone.Ink, 2.2);
                foreach (double ax in new[] { -12.3, -10.5 }) Decal(wifi, Ring(ax, upper + 1.78, 0.14, 12), Tone.Copper, 0.02);
                Chips(b0, 0.18, null, 3, (-9.2, upper + 0.2, 1.7, 1.7), (-7, upper + 0.2, 1.7, 1.7));
            }
            if (free.Any(f => f.X == -13.4 && f.Y == lower)) Chips(b0, 0.16, null, 3, (-12.9, lower + 0.35, 2.4, 1.4), (-10, lower + 0.35, 1.3, 1.4), (-8.2, lower + 0.35, 2.9, 1.4));

            // --- z przodu bateria i ewentualny dysk 2,5 cala
            double zone0 = front + 1.4, zone1 = boardY - 0.4, zoneH = zone1 - zone0, bx1 = right - 1.4;
            foreach (var key in Enumerable.Range(0, Rig.Ssd).Select(i => $"ssd:{i}").Concat(Enumerable.Range(0, Rig.Hdd).Select(i => $"hdd:{i}")))
            {
                double bh = Math.Min(zoneH, 7);
                var bay = Solid(Rect(bx1 - 9.8, zone1 - bh, 9.8, bh, 0.3, 3), z, z + 0.75, Tone.Part, key: key, heat: 0.5, bevel: 0.12, sheen: 0.05);
                if (key[0] == 'h') Decal(bay, Ring(bx1 - 4.4, zone1 - bh / 2, Math.Min(3, bh / 2 - 0.35)), Tone.Dark, edge: 0.1);
                else Decal(bay, Rect(bx1 - 9.2, zone1 - bh + 0.6, 8.6, bh - 1.2, 0.2, 2), Tone.Dark);
                Print(bay, key, bx1 - (key[0] == 'h' ? 4.4 : 4.9), zone1 - bh / 2, 1, Tone.Mark, 5, caption: true);
                Anchor(key, new V3(bx1 - 1.2, zone1 - 0.8, z + 0.77));
                bx1 -= 10.2;
            }
            if (Rig.Battery)
            {
                double bx0 = left + 1.4, bw = bx1 - bx0, bt = z + 0.8;
                int cells = Math.Clamp((int)Math.Round(bw / 9.2), 1, 4);
                double cw1 = (bw - 0.3 * (cells - 1)) / cells;
                for (int i = 0; i < cells; i++)
                {
                    double x = bx0 + i * (cw1 + 0.3);
                    var c = Solid(Rect(x, zone0, cw1, zoneH, 0.55, 5), z, bt, Tone.Dark, Tone.Pad, key: "bat", bevel: 0.2, sheen: 0.06);
                    Decal(c, Rect(x + 0.6, zone0 + 0.6, cw1 - 1.2, 0.34, 0.16, 3), Tone.Cavity, 0.012);
                    Decal(c, Rect(x + 0.6, zone0 + 0.6, cw1 - 1.2, 0.34, 0.16, 3), Tone.Light, 0.016, fill: FillKind.Charge, cell: i, cells: cells);
                    if (i == 0) Print(c, "bat", x + cw1 / 2, zone0 + zoneH / 2 + 0.35, 1.5, Tone.Mark, cw1 - 1, caption: true, cell: 0, cells: cells);
                }
                Anchor("bat", new V3(bx0 + 1.6, zone0 + zoneH - 1.2, bt + 0.02));
            }

            Beside(right);
            Lid(left, w);
            Keyboard(left, front, w, d, h);
        }

        /// <summary>Gniazda na bokach obudowy laptopa.</summary>
        private static void Ports(RigShape body, double left, double right)
        {
            Basis l = Basis.Side(left, -1), r = Basis.Side(right, 1);
            void Port(Basis b, double y, double zz, double pw, double ph)
            {
                Decal(body, Rect(y, zz, pw, ph, ph * 0.48, 3), Tone.Cavity, 0.01, b, h: 0, edge: 0.18);
                if (ph > 0.4) Decal(body, Rect(y + 0.16, zz + ph * 0.42, pw - 0.32, ph * 0.22), Tone.Key, 0.02, b, h: 0);
            }
            Port(l, 6.6, 0.5, 1.5, 0.5);
            Port(l, 4.6, 0.55, 0.95, 0.34);
            Port(l, 3.1, 0.55, 0.95, 0.34);
            Decal(body, Ring(1.9, 0.72, 0.2, 14), Tone.Cavity, 0.01, l, h: 0, edge: 0.18);
            Port(r, 5.6, 0.48, 1.35, 0.52);
            Port(r, 3.6, 0.48, 1.35, 0.52);
        }

        /// <summary>Klapa z ekranem (współrzędne na klapie: X w poprzek, Y od zawiasu).</summary>
        private void Lid(double left, double w)
        {
            var lid = Solid(Rect(left, 0, w, 22.2, 1.5, 7), -0.42, 0, Tone.Body, Tone.BodyTop, key: "screen", layer: 0, lid: true, bevel: 0.1, edge: 0.1);
            Decal(lid, Rect(left + 0.22, 0.2, w - 0.44, 21.78, 1.3, 7), Tone.Cavity, 0.005);
            lid.Decals.Add(new RigShape { Kind = ShapeKind.Screen, Poly = Rect(left + 0.75, 1.55, w - 1.5, 19.85, 0.5), H0 = 0.01, H1 = 0.01, Key = "screen", Lid = true, Layer = 0 });
            Decal(lid, Ring(0, 21.72, 0.12, 12), Tone.Key, 0.012);
            Print(lid, "Watted", 0, 0.86, 0.72, Tone.Hub, 6);
        }

        /// <summary>Pokrywa z klawiaturą: zwykły widok laptopa. Unosi się, żeby pokazać podzespoły.</summary>
        private void Keyboard(double left, double front, double w, double d, double h)
        {
            var deck = Solid(Rect(left, front, w, d, 1.6, 7), h, h + 0.16, Tone.Body, Tone.BodyTop, key: "deck", layer: 10, deck: true, bevel: 0.12, sheen: 0.05, edge: 0.06);
            Decal(deck, Rect(-12, -front - 0.62, 24, 0.44, 0.2, 3), Tone.Cavity);
            const double kx = -13, kw = 26, unit = kw / 15, gap = 0.21, top = 9.75, row = 1.72, fn = 1.12;
            const double bottom = top - fn - 5 * row;
            // zagłębienie pod klawiszami: cień przy górnej krawędzi, jaśniejszy brzeg przy dolnej
            Decal(deck, Rect(kx - 0.24, bottom - 0.2, kw + 0.48, top - bottom + 0.4, 0.42), Tone.Pad, 0.004);
            Decal(deck, Rect(kx - 0.24, bottom - 0.12, kw + 0.48, top - bottom + 0.32, 0.4), Tone.Cavity, 0.006);

            var keys = new List<KeyCap>(84);
            void Row(double y, double rh, string spec)
            {
                double x = kx;
                foreach (var k in spec.Split(' '))
                {
                    int at = k.LastIndexOf(':');
                    string name = at > 0 ? k[..at] : k;
                    double units = at > 0 ? double.Parse(k[(at + 1)..], System.Globalization.CultureInfo.InvariantCulture) : 1;
                    if (name == "_") name = "";
                    bool letter = name.Length == 1;
                    keys.Add(new KeyCap(x + gap / 2, y + gap / 2, units * unit - gap, rh - gap, name, letter ? 0.62 : 0.4, !letter));
                    x += units * unit;
                }
            }
            Row(top - fn, fn, "Esc:1.2 F1 F2 F3 F4 F5 F6 F7 F8 F9 F10 F11 F12 Del:0.9 _:0.9");
            Row(top - fn - row, row, "` 1 2 3 4 5 6 7 8 9 0 - = Backspace:2");
            Row(top - fn - 2 * row, row, "Tab:1.5 Q W E R T Y U I O P [ ] \\:1.5");
            Row(top - fn - 3 * row, row, "Caps:1.8 A S D F G H J K L ; ' Enter:2.2");
            Row(top - fn - 4 * row, row, "Shift:2.35 Z X C V B N M , . / Shift:2.65");
            Row(bottom, row, "Ctrl:1.25 Fn Win Alt:1.25 _:5.9 Alt:1.15");
            // strzałki: górna i dolna dzielą jedno pole
            double ax = kx + 11.55 * unit, aw = 1.15 * unit, half = row / 2;
            foreach (var (n, dx, dy) in new[] { ("←", 0, 0), ("↓", 1, 0), ("→", 2, 0), ("↑", 1, 1) })
                keys.Add(new KeyCap(ax + dx * aw + gap / 2, bottom + dy * half + (dy == 0 ? gap / 2 : gap * 0.2), aw - gap, half - gap * 0.7, n, 0.4, true));
            deck.Decals.Add(new RigShape { Kind = ShapeKind.Keys, Keys = keys.ToArray(), H0 = deck.H1 + 0.01, H1 = deck.H1 + 0.27, Bevel = 0.15, Side = Tone.Dark, Top = Tone.Key, Key = "deck", Layer = 10, Deck = true });

            // gładzik w wąskim rowku, głośniki po bokach i wycięcie na palec z przodu
            Decal(deck, Rect(-6.56, front + 0.94, 13.12, 8.42, 0.62), Tone.Wall, 0.008);
            Decal(deck, Rect(-6.5, front + 1, 13, 8.3, 0.58), Tone.BodyTop, 0.012, sheen: 0.09);
            foreach (double sx in new[] { -1, 1 })
                foreach (double g in new[] { 14.1, 14.55, 15 }) Holes(deck, new P2(sx * (g - 0.15), bottom + 0.2 + (g == 14.55 ? 0.22 : 0)), new P2(sx * (g - 0.15), top - 0.2), 0.17, 0.44);
            Decal(deck, Rect(-2.1, front + 0.02, 4.2, 0.3, 0.14, 3), Tone.Wall, 0.008);
        }

        /// <summary>To, co stoi obok laptopa albo małego komputera: dyski i karty graficzne podłączone z zewnątrz.</summary>
        private void Beside(double right)
        {
            Outside(right + 2.4, -10.7, 0);
            double egpu = right + (Rig.External > 0 ? 12 : 2.8);
            for (int i = 1; i < Rig.Gpus; i++, egpu += 9)
            {
                string key = "gpu" + i;
                var box = Solid(Rect(egpu, -6, 7, 17, 0.9), 0, 9, Tone.Part, key: key, layer: 1, heat: 0.15, bevel: 0.3, sheen: 0.05, apart: true);
                var side = Basis.Facing(-6);
                Decal(box, Rect(egpu + 1, 1, 5, 7, 0.5), Tone.Dark, 0.02, side, h: 0);
                for (int v = 0; v < 9; v++) Decal(box, Rect(egpu + 2.9, 1.7 + v * 0.68, 2.6, 0.26, 0.12, 3), Tone.Sink, 0.03, side, h: 0, heat: 0.9);
                Decal(box, Rect(egpu + 1.6, 1.6, 0.6, 5.8, 0.28, 3), Tone.Light, 0.03, side, fill: FillKind.Load, up: true, h: 0, accent: true);
                Print(box, "GPU", egpu + 3.5, 2.5, 1.5, Tone.Mark, 6);
                Anchor(key, new V3(egpu + 3.5, 8, 9));
            }
        }

        // ------------------------------------------------------------------ części wspólne dla laptopa i małego komputera

        /// <summary>Pamięć wlutowana: cztery układy prosto na płycie.</summary>
        private void Soldered(double x0, double y0, double b0)
        {
            for (int i = 0; i < 4; i++)
            {
                double x = x0 + i % 2 * 3.4, y = y0 - i / 2 * 2.05;
                var c = Solid(Rect(x, y, 3.2, 1.8, 0.12, 3), b0, b0 + 0.24, Tone.Dark, key: "ram", bevel: 0.07, edge: 0.1);
                Decal(c, Ring(x + 0.34, y + 1.42, 0.11, 12), Tone.Sink);
                Decal(c, Rect(x + 0.32, y + 0.26, 2.56, 0.22, 0.1, 3), Tone.Part, 0.012);
                Decal(c, Rect(x + 0.32, y + 0.26, 2.56, 0.22, 0.1, 3), Tone.Light, 0.014, fill: FillKind.Memory);
                Print(c, "RAM", x + 1.6, y + 1.1, 0.7, Tone.Mark, 2.4);
            }
            Anchor("ram", new V3(x0 + 5, y0 - 1.15, b0 + 0.26));
        }

        /// <summary>Kość w gnieździe; gniazdo z zaczepami widać także wtedy, gdy jest wolne.</summary>
        private void Stick(int i, double x, double y, double b0, bool full)
        {
            Solid(Rect(x - 0.05, y - 0.05, 7, 0.4, 0.08, 2), b0, b0 + 0.42, Tone.Key, key: "ram", bevel: 0.06, edge: 0.08);
            foreach (double cl in new[] { x - 0.2, x + 6.85 }) Solid(Rect(cl, y + 0.4, 0.28, 1.4, 0.1, 2), b0, b0 + 0.42, Tone.Chip, key: "ram", layer: 4, bevel: 0.06);
            if (i == 0) Anchor("ram", new V3(x + 6.2, y + 1.4, b0 + 0.38));
            if (!full)
            {
                var hole = Solid(Rect(x + 0.2, y + 0.4, 6.5, 1.6, 0.1, 2), b0, b0 + 0.02, Tone.Cavity, key: "ram", edge: 0.14);
                Print(hole, "ram:empty", x + 3.45, y + 1.2, 0.72, Tone.Mark, 6, caption: true);
                return;
            }
            var c = Solid(Rect(x + 0.1, y + 0.2, 6.7, 1.95, 0.08, 2), b0 + 0.16, b0 + 0.34, Tone.Pcb, key: "ram", edge: 0.14, shadow: 0.25);
            foreach (double q in new[] { 0.3, 1.45, 4.35, 5.5 }) Decal(c, Rect(x + 0.15 + q, y + 0.85, 1, 1.05, 0.05, 2), Tone.Dark, edge: 0.12);
            Print(c, $"ram:{i}", x + 3.45, y + 1.38, 0.66, Tone.Mark, 1.75, caption: true);
            Decal(c, Rect(x + 0.4, y + 0.42, 6.1, 0.22, 0.1, 3), Tone.Dark, 0.012);
            Decal(c, Rect(x + 0.4, y + 0.42, 6.1, 0.22, 0.1, 3), Tone.Light, 0.014, fill: FillKind.Memory);
        }

        /// <summary>Dysk M.2 ze śrubką na końcu.</summary>
        private void M2(int i, double x, double y, double b0)
        {
            string key = $"nvme:{i}";
            Solid(Rect(x, y + 0.15, 0.5, 1.8, 0.06, 2), b0, b0 + 0.42, Tone.Key, key: key, layer: 4, bevel: 0.06);
            var s = Solid(Rect(x + 0.3, y, 8, 2.1, 0.12, 2), b0 + 0.12, b0 + 0.28, Tone.Pcb, key: key, edge: 0.14, shadow: 0.25);
            Decal(s, Rect(x + 0.95, y + 0.4, 1.3, 1.3, 0.06, 2), Tone.Chip, 0.02, heat: 0.85, sheen: 0.06);
            Decal(s, Rect(x + 2.6, y + 0.3, 4.7, 1.5, 0.08, 2), Tone.Dark, 0.02, heat: 0.35, edge: 0.1);
            Print(s, key, x + 4.95, y + 1.05, 0.78, Tone.Mark, 4.4, caption: true, lift: 0.03);
            Decal(s, Ring(x + 7.95, y + 1.05, 0.26, 14), Tone.Light, 0.03);
            Decal(s, Rect(x + 7.8, y + 1.01, 0.3, 0.08), Tone.Dark, 0.032);
            Anchor(key, new V3(x + 1.6, y + 1.05, b0 + 0.32));
        }

        // ------------------------------------------------------------------ mały komputer

        /// <summary>Mini PC widziany bez pokrywy: procesor z jednym wentylatorem, pod nimi pamięć i dyski w tylu rzędach, ilu trzeba.</summary>
        private void Mini()
        {
            const double w = 21, h = 3, gap = 0.6, rowH = 2.55, z = 1.55, b0 = z + 0.17;
            var items = new List<(string Kind, int I, double W)>();
            if (Rig.RamSoldered) items.Add(("solder", 0, 6.6));
            else for (int i = 0; i < Math.Max(Rig.RamSlots, Rig.RamSticks); i++) items.Add(("ram", i, 7));
            for (int i = 0; i < Rig.Nvme; i++) items.Add(("nvme", i, 8.4));
            var rows = new List<List<(string Kind, int I, double W)>> { new() };
            double used = 0;
            foreach (var it in items)
            {
                if (used > 0 && used + gap + it.W > w - 3.4) { rows.Add(new()); used = 0; }
                rows[^1].Add(it);
                used += (used > 0 ? gap : 0) + it.W;
            }
            double extra = Rig.RamSoldered ? 2.1 : 0, bays = Rig.Ssd + Rig.Hdd > 0 ? 7.4 : 0;
            double d = 3.6 + 7 + rows.Count * rowH + extra + bays, left = -w / 2, right = w / 2, front = -d / 2, back = d / 2;
            Depth = d;
            Yaw = -0.42;
            Pitch = 0.86;
            PitchRange = (0.45, 1.35);
            Middle = new V3(0, 0, 1);

            var body = Tub(Rect(left, front, w, d, 2, 8), Rect(left + 0.75, front + 0.75, w - 1.5, d - 1.5, 1.3), z, h, "");
            // przód: włącznik, USB i gniazdo słuchawek
            var fr = Basis.Facing(front);
            Decal(body, Ring(right - 3, 1.6, 0.55, 20), Tone.BodyTop, 0.01, fr, h: 0, edge: 0.25);
            foreach (double px in new[] { left + 2.6, left + 4.6 })
            {
                Decal(body, Rect(px, 1.35, 1.35, 0.55, 0.06, 2), Tone.Cavity, 0.01, fr, h: 0, edge: 0.2);
                Decal(body, Rect(px + 0.16, 1.6, 1.03, 0.16), Tone.Key, 0.02, fr, h: 0);
            }
            Decal(body, Rect(left + 6.7, 1.45, 0.95, 0.36, 0.17, 3), Tone.Cavity, 0.01, fr, h: 0, edge: 0.2);
            Decal(body, Ring(left + 8.8, 1.62, 0.2, 14), Tone.Cavity, 0.01, fr, h: 0, edge: 0.2);

            double top = back - 1.6, chips = top - 7;
            double y = chips, bottom = chips - rows.Count * rowH - extra - 0.1;
            Solid(Rect(left + 1.5, bottom, w - 3, top - bottom, 0.5), z, b0, Tone.Board, key: "board", layer: 2, edge: 0.1, bevel: 0.05);

            Solid(Rect(left + 1.95, chips + 0.05, 6.7, 6.7, 1.7, 6), b0, b0 + 0.62, Tone.Part, key: "fan", bevel: 0.12, edge: 0.06);
            Fan(left + 5.3, chips + 3.4, 2.95, b0 + 0.62, b0 + 0.66, Basis.Up, "fan", 4);
            Anchor("fan", new V3(left + 4, chips + 2, b0 + 0.7));
            const double cw = 6.6, inner = cw - 1;
            double cx = right - 5.4, cy = chips + 1.2;
            var pad = Solid(Rect(cx - cw / 2, cy, cw, 4.2, 0.25, 3), b0, b0 + 0.2, Tone.Substrate, key: "cpu0", bevel: 0.05, edge: 0.08);
            for (int i = 0; i < 6; i++) Decal(pad, Rect(cx - cw / 2 + 0.6 + i * (cw - 1.2) / 6, cy + 0.14, 0.42, 0.2, 0.04, 2), Tone.Sink);
            double dieW = Rig.Igpu ? inner * 0.56 : inner * 0.8, dieX = Rig.Igpu ? cx - inner / 2 : cx - dieW / 2;
            var die = Solid(Rect(dieX, cy + 0.5, dieW, 2.8, 0.12, 3), b0 + 0.2, b0 + 0.4, Tone.Chip, key: "cpu0", layer: 4, heat: 1, bevel: 0.08, sheen: 0.07);
            Print(die, "CPU", dieX + dieW / 2, cy + 1.9, 0.95, Tone.Ink, dieW - 0.3);
            Anchor("cpu0", new V3(dieX + dieW / 2, cy + 0.75, b0 + 0.42));
            if (Rig.Igpu)
            {
                double ix = dieX + dieW + 0.18, iw = cx + inner / 2 - ix;
                var ig = Solid(Rect(ix, cy + 0.5, iw, 2.8, 0.12, 3), b0 + 0.2, b0 + 0.4, Tone.Chip, key: "igpu", layer: 4, heat: 1, bevel: 0.08, sheen: 0.07);
                Print(ig, "GPU", ix + iw / 2, cy + 1.9, 0.8, Tone.Ink, iw - 0.2);
                Anchor("igpu", new V3(ix + iw / 2, cy + 0.75, b0 + 0.42));
            }
            Solid(Rect(left + 7.6, cy + 3.5, cx - left - 6.8, 0.8, 0.38, 4), b0 + 0.64, b0 + 0.92, Tone.Copper, layer: 5, heat: 0.45, heatKey: "cpu0", bevel: 0.14);

            foreach (var row in rows)
            {
                double x = -(row.Sum(i => i.W) + gap * (row.Count - 1)) / 2;
                y -= rowH + (row.Any(i => i.Kind == "solder") ? extra : 0);
                foreach (var (kind, i, iw) in row)
                {
                    if (kind == "nvme") M2(i, x, y + 0.2, b0);
                    else if (kind == "ram") Stick(i, x, y + 0.2, b0, i < Rig.RamSticks);
                    else Soldered(x, y + 0.2 + 2.05, b0);
                    x += iw + gap;
                }
            }

            double bx = right - 1.5, bay1 = bottom - 0.4, bh = 6.6;
            foreach (var key in Enumerable.Range(0, Rig.Ssd).Select(i => $"ssd:{i}").Concat(Enumerable.Range(0, Rig.Hdd).Select(i => $"hdd:{i}")))
            {
                var bay = Solid(Rect(bx - 8.8, bay1 - bh, 8.8, bh, 0.3, 3), z, z + 0.7, Tone.Part, key: key, heat: 0.5, bevel: 0.12, sheen: 0.05);
                Print(bay, key, bx - 4.4, bay1 - bh / 2, 1.1, Tone.Mark, 6, caption: true);
                Anchor(key, new V3(bx - 1.2, bay1 - 0.8, z + 0.72));
                bx -= 9.2;
            }
            Beside(right);
        }

        /// <summary>Chłodnica: ciemna rama ze zbiornikami na końcach, w środku gęste żebra, które przejmują ciepło od procesora.</summary>
        private void Radiator(P2[] poly, double h0, double h1, Basis b, int layer, V3 @out, bool inner = false)
        {
            var rad = Solid(poly, h0, h1, Tone.Rotor, key: "cool", layer: layer, b: b, @out: @out, inner: inner, bevel: 0.2, sheen: 0.04);
            double x0 = poly.Min(p => p.X), x1 = poly.Max(p => p.X), y0 = poly.Min(p => p.Y), y1 = poly.Max(p => p.Y);
            bool along = x1 - x0 >= y1 - y0;
            double end = 1.9, side = 0.8, a0 = (along ? x0 : y0) + end, a1 = (along ? x1 : y1) - end;
            rad.Decals.Add(new RigShape
            {
                Kind = ShapeKind.Decal, Poly = along ? Rect(a0, y0 + side, a1 - a0, y1 - y0 - 2 * side) : Rect(x0 + side, a0, x1 - x0 - 2 * side, a1 - a0), H0 = h1 + 0.01, H1 = h1 + 0.01,
                Side = Tone.Sink, Top = Tone.Sink, Key = "cool", HeatKey = "cpu0", Heat = 0.75, Layer = layer, B = b, Out = @out,
            });
            // żebra w poprzek i dwa kanały wzdłuż
            int n = (int)((a1 - a0) / 0.62);
            for (int i = 1; i < n; i++)
            {
                double f = a0 + (a1 - a0) * i / n;
                Slit(rad, along ? new P2(f, y0 + side) : new P2(x0 + side, f), along ? new P2(f, y1 - side) : new P2(x1 - side, f), 0.2);
            }
            foreach (double c in new[] { 0.33, 0.67 })
                Decal(rad, along ? Rect(a0, y0 + (y1 - y0) * c - 0.14, a1 - a0, 0.28) : Rect(x0 + (x1 - x0) * c - 0.14, a0, 0.28, a1 - a0), Tone.Rotor, 0.014);
        }

        /// <summary>Wąska ciemna szczelina: jedna linia o podanej szerokości.</summary>
        private static void Slit(RigShape on, P2 a, P2 b, double width, Tone tone = Tone.Dark, Basis? basis = null, double? h = null) =>
            on.Decals.Add(new RigShape { Kind = ShapeKind.Dots, Poly = new[] { a, b }, R = width, H0 = (h ?? on.H1) + 0.012, H1 = (h ?? on.H1) + 0.012, Top = tone, Side = tone, Key = on.Key, B = basis ?? on.B, Layer = on.Layer, Out = on.Out });

        /// <summary>Dyski zewnętrzne leżą obok komputera.</summary>
        private void Outside(double x, double y, double z)
        {
            for (int i = 0; i < Rig.External; i++)
            {
                double yy = y + i * 6.4;
                var s = Solid(Rect(x, yy, 7.6, 5.2, 0.9, 5), z, z + 0.95, Tone.Part, key: $"ext:{i}", layer: 1, heat: 0.4, bevel: 0.16, sheen: 0.06, apart: true);
                Decal(s, Ring(x + 6.7, yy + 0.95, 0.16, 12), Tone.Light, 0.01);
                Anchor($"ext:{i}", new V3(x + 3.8, yy + 2.6, z + 1));
            }
        }

        private void Nvme(string key, double x, double y, double h, Basis b, int layer, V3 @out)
        {
            // na płytach do komputerów stacjonarnych dysk przykrywa zwykle radiator
            var s = Solid(Rect(x, y, 8, 2.1, 0.12, 2), h, h + 0.5, Tone.Sink, key: key, layer: layer, b: b, @out: @out, bevel: 0.14, sheen: 0.05);
            for (int i = 0; i < 3; i++) Slit(s, new P2(x + 5.6 + i * 0.6, y + 0.35), new P2(x + 5.6 + i * 0.6, y + 1.75), 0.18);
            Decal(s, Rect(x + 0.6, y + 0.92, 4.2, 0.26, 0.12, 3), Tone.Chip, 0.012, heat: 1);
        }

        // ------------------------------------------------------------------ komputer stacjonarny

        private void Desktop()
        {
            bool aqua = Rig.Case == "aquarium", open = Rig.Case == "open", compact = Rig.Case == "compact", classic = !aqua && !open && !compact;
            const double floor = 1.1, trayY = 12;
            var face = Basis.Facing(trayY);

            // --- płyta: szerokość z procesorów i pamięci, wysokość z kart i dysków M.2
            int perCpu = Math.Clamp((int)Math.Ceiling(Rig.RamSlots / (double)Rig.Cpus), 2, 8);
            double pitch = perCpu <= 4 ? 1.5 : 1.05, cpuW = 13.6 + perCpu * pitch + 0.9;
            string place = Rig.Water ? Rig.Radiator : "";
            bool onTop = place == "top", onSide = place is "side" or "front";
            const double radT = 2.7;   // grubość chłodnicy; wentylatory stoją wtedy na niej
            double boardX = place == "rear" ? 8.2 : 2.4, boardW = Math.Max(compact ? 19 : 24.4, 3.4 + Rig.Cpus * cpuW);
            int perRow = Math.Max(1, (int)((boardW - 1) / 8.8)), nRows = (int)Math.Ceiling(Rig.Nvme / (double)perRow);
            int above = Rig.Gpus == 0 ? nRows : Math.Min(nRows, 2), below = nRows - above;
            double gpuT = Rig.Gpus > 2 ? 4.4 : 5.4, gpuStep = gpuT + (Rig.Gpus > 1 ? 3 : 1.2);
            const double cpuZone = 15.4;
            double boardH = Math.Max(compact ? 19 : 28, cpuZone + above * 2.9 + Rig.Gpus * gpuStep + (below > 0 ? 4 + 2.9 * below : 1.6));

            bool psu = classic || open, drives = Rig.Hdd + Rig.Ssd > 0;
            double shelf = drives || psu ? 9.6 : 0, zB = floor + (shelf > 0 ? shelf + 1 : 1.8), zT = zB + boardH;
            double top = zT + 2.4 + (onTop ? 3.4 : 0);

            // --- długość obudowy: karta graficzna, wentylatory obok płyty, dyski na dole
            double gpuLen = compact ? 26 : 32.5, fanX = boardX + boardW + 1.2;
            int fanRows = Math.Max(1, (int)((top - floor - 0.6) / 12.6)), fanCols = 0, fanCount = 0;
            if (aqua) { fanCount = Math.Max(3, Rig.Fans); fanCols = Math.Clamp((int)Math.Ceiling(fanCount / (double)fanRows), 1, 2); fanCount = Math.Min(fanCount, fanRows * fanCols); }
            else if (open) { fanCount = Math.Min(onSide ? Math.Max(2, Rig.Fans) : Rig.Fans, fanRows); fanCols = fanCount > 0 ? 1 : 0; }
            else fanCount = Math.Clamp(Rig.Fans == 0 ? 2 : Rig.Fans, 1, Math.Min(3, fanRows));
            double driveX = psu ? 19.6 : 2.6, drivesW = Rig.Hdd * 3.3 + Rig.Ssd * 1.7;
            double len = Math.Max(fanX + fanCols * 12.6 + 0.8, boardX + (Rig.Gpus > 0 ? gpuLen + 2 : 0) + (classic || compact ? 3.4 + (onSide ? radT : 0) : 1.5));
            len = Math.Max(len, driveX + Math.Min(drivesW, 36) + 2.6);

            Yaw = 0.42;
            Pitch = 0.3;
            PitchRange = (0.06, 0.8);
            Middle = new V3(len / 2, 0, (top + (onTop ? 3 : 0)) / 2);

            // --- obudowa: podstawa na nóżkach i tylna ścianka
            foreach (double fx in new[] { 1.6, len - 5.6 }) Solid(Rect(fx, -11, 4, 22, 0.8, 3), -0.9, 0, Tone.Dark, layer: -1);
            Solid(Rect(0, -12.4, len, 24.8, 1.4, 6), 0, floor, Tone.Frame, layer: 0, bevel: 0.22, sheen: 0.05);
            RigShape tray = open
                ? Solid(Rect(boardX - 1.2, floor, boardW + 2.4, zT + 1.2 - floor, 0.6), -0.3, 0.35, Tone.Tray, layer: 1, b: face, bevel: 0.12, sheen: 0.06)
                : Solid(Rect(0.5, floor, len - 1, top - floor, 0.5), -0.2, 0.35, Tone.Tray, layer: 1, b: face, sheen: 0.07);
            if (!aqua && !open && len - boardX - boardW > 3.4)
                foreach (double gz in new[] { zB + 2, zT - 8 }) Decal(tray, Rect(boardX + boardW + 0.6, gz, 1.2, 6, 0.58), Tone.Dark, edge: 0.1);
            V3 radEnd = default;   // gdzie kończą się przewody
            if (classic || compact)
            {
                // przednia ścianka z wentylatorami; z drugiej strony widać tylko jej krawędzie
                var wall = Basis.Side(len, -1);
                Solid(Rect(-11.9, floor, 23.8, top - floor, 0.4), 0, 0.5, Tone.Tray, layer: 1, b: wall, inner: true, sheen: 0.07);
                double lift = onSide ? radT : 0, span = (top - floor) / fanCount, fr = Math.Min(5.8, span / 2 - 0.4);
                if (onSide)
                {
                    double rh = Math.Min(top - floor - 1, 39);
                    Radiator(Rect(-8, top - 0.5 - rh, 13, rh, 0.5), 0.5, 0.5 + radT, wall, 2, default, inner: true);
                    Anchor("cool", wall.At(-6.6, top - 1.6, 0.6 + radT));
                    radEnd = wall.At(3, top - rh * 0.35, 0.6 + radT);
                }
                for (int i = 0; i < fanCount; i++) Fan(-1.5, top - span * (i + 0.5), fr, 0.5 + lift, 2.8 + lift, wall, "fan", onSide ? 3 : 2, inner: true, frame: true);
                Anchor("fan", wall.At(-3, top - span / 2, 2.9 + lift));
            }
            else if (fanCount > 0)
            {
                double step = Math.Min(12.9, (top - floor - 0.8) / fanRows);
                var o = new V3(0, -1.5, 0);
                double lift = onSide ? radT : 0;
                if (open) Solid(Rect(fanX - 0.3, floor, 13, top - floor, 0.6), -0.3, 0.35, Tone.Tray, layer: 1, b: face, bevel: 0.12, sheen: 0.06);
                if (onSide)
                {
                    double rh = Math.Min(top - floor - 0.8, 39);
                    Radiator(Rect(fanX - 0.3, top - 0.2 - rh, 13, rh, 0.5), 0.35, 0.35 + radT, face, 2, o * 0.5);
                    Anchor("cool", face.At(fanX + 0.8, top - 1.4, 0.45 + radT), o * 0.5);
                    radEnd = face.At(fanX + 1, top - rh * 0.5, 0.4 + radT);
                }
                for (int i = 0; i < fanCount; i++)
                {
                    double x = fanX + 6.2 + i / fanRows * 12.5, zf = top - 6.4 - i % fanRows * step, l = i < fanRows ? lift : 0;
                    Fan(x, zf, 5.75, 0.35 + l, 2.7 + l, face, "fan", onSide ? 3 : 2, 1, o, frame: true);
                }
                int lastCol = (fanCount - 1) / fanRows;
                Anchor("fan", face.At(fanX + 6.2 + lastCol * 12.5, top - 6.4, 2.8 + (lastCol == 0 ? lift : 0)), o);
            }

            // --- chłodnica z tyłu: mała, przy lewej ściance; wentylator po jej wewnętrznej stronie
            if (place == "rear")
            {
                var back = Basis.Side(0.9, -1);
                Radiator(Rect(-6.5, zT - 13.6, 13, 13, 0.5), -radT, 0, back, 6, default);
                Solid(Rect(-6, zT - 13.1, 12, 12, 0.8), -radT - 2.3, -radT, Tone.Rotor, key: "fan", layer: 5, b: back, edge: 0.1, shadow: 0);
                Anchor("cool", new V3(2, -6.5, zT - 4));
                radEnd = new V3(4.4, -4.5, zT - 9);
            }

            Board(face, boardX, zB, boardW, boardH, zT, cpuW, perCpu * pitch, below > 0, cpuZone + above * 2.9 + Rig.Gpus * gpuStep);

            // --- procesory z pamięcią
            var coolOut = new V3(0, -2.5, 0);
            var ramOut = new V3(0, -1, 0);
            double radZ = zT + 1.2, radOut = 3.2;
            int sticksLeft = Rig.RamSticks;
            for (int i = 0; i < Rig.Cpus; i++)
            {
                string key = "cpu" + i;
                double cx = boardX + 3.4 + 6.5 + i * cpuW, cz = zT - 7.7;
                var vrm = Solid(Rect(cx - 4.6, zT - 1.7, 9.2, 1.2, 0.3), 0.8, 2.6, Tone.Sink, key: "board", layer: 4, b: face, bevel: 0.16);
                for (int f = 1; f < 12; f++) Slit(vrm, new P2(cx - 4.6 + f * 0.767, zT - 1.5), new P2(cx - 4.6 + f * 0.767, zT - 0.7), 0.16);
                Solid(Rect(cx - 3.6, cz - 3.6, 7.2, 7.2, 0.4), 0.8, 1.15, Tone.Chip, key: key, layer: 4, b: face, heat: 1, bevel: 0.1);
                if (Rig.Water)
                {
                    Solid(Rect(cx - 3.9, cz - 3.9, 7.8, 7.8, 0.9), 1.2, 2.4, Tone.Part, key: key, layer: 5, b: face, @out: coolOut, bevel: 0.25);
                    V3 near = onTop ? new V3(Math.Min(cx + 9 + i * 2, len - 6), -1, radZ + radOut) : radEnd, apart = onTop ? new V3(4, 0, 0) : new V3(0, 0, 3.6);
                    // przewody wychodzą z boku pompy po stronie chłodnicy, żeby nie zasłaniać jej wyświetlacza
                    int dir = near.X < cx ? -1 : 1;
                    Tube(onTop ? new V3(cx + 1.5, trayY - 5.6, cz + 2.9) : new V3(cx + dir * 3.1, trayY - 5, cz + 1.3), near + apart, dir);
                    Tube(onTop ? new V3(cx - 1.4, trayY - 5.6, cz + 2.9) : new V3(cx + dir * 3.1, trayY - 5, cz - 1.3), near, dir);
                    // pompa: pierścień przyjmuje kolor temperatury, a na wyświetlaczu są stopnie
                    var pump = Solid(Ring(cx, cz, 3.6, 40), 2.4, 5.6, Tone.Dark, key: key, layer: 6, b: face, edge: 0.12, @out: coolOut, bevel: 0.35);
                    Decal(pump, Ring(cx, cz, 2.95, 40), Tone.Chip, 0.012, heat: 1);
                    Decal(pump, Ring(cx, cz, 2.62, 40), Tone.Cavity, 0.016);
                    Print(pump, "temp:" + key, cx, cz, 1.55, Tone.Mark, 3.9, caption: true);
                    Anchor(key, face.At(cx - 2, cz + 2, 5.65), coolOut);
                }
                else
                {
                    var fins = Solid(Rect(cx - 5.3, cz - 5.3, 10.6, 10.6, 0.4), 1.6, 5.2, Tone.Sink, key: key, layer: 5, b: face, heat: 0.85, @out: coolOut, bevel: 0.12);
                    var up = new Basis(default, new V3(1, 0, 0), new V3(0, 1, 0), new V3(0, 0, 1));
                    var sideB = Basis.Side(cx - 5.3, -1);
                    // żebra widać od góry i z boku
                    for (int f = 0; f < 9; f++)
                    {
                        double fy = trayY - 5.05 + f * 0.4;
                        Slit(fins, new P2(cx - 5.1, fy), new P2(cx + 5.1, fy), 0.16, basis: up, h: cz + 5.3);
                        Slit(fins, new P2(fy, cz - 5.1), new P2(fy, cz + 5.1), 0.16, basis: sideB, h: 0);
                    }
                    Fan(cx, cz, 4.85, 5.3, 7.4, face, key, 6, @out: coolOut, frame: true);
                    Anchor(key, face.At(cx - 4.4, cz + 4.4, 7.45), coolOut);
                }
                if (Rig.Igpu && i == 0)
                {
                    Solid(Rect(cx - 1.6, cz - 7.4, 3.2, 1.7, 0.15, 2), 0.8, 1.35, Tone.Chip, key: "igpu", layer: 4, b: face, heat: 1, bevel: 0.1);
                    Anchor("igpu", face.At(cx, cz - 6.5, 1.4));
                }

                int mine = (int)Math.Ceiling(sticksLeft / (double)(Rig.Cpus - i));
                sticksLeft -= mine;
                // przy połowie obsadzonych gniazd kości siedzą co drugie (tak zalecają producenci płyt)
                var order = Enumerable.Range(0, perCpu).OrderBy(s => mine * 2 <= perCpu && s % 2 == 0 ? 1 : 0).ThenBy(s => s).Take(mine).ToHashSet();
                double rx = cx + 7;
                for (int s = 0; s < perCpu; s++)
                {
                    double x = rx + s * pitch, sw = Math.Min(0.85, pitch - 0.3);
                    if (!order.Contains(s))
                    {
                        var slot = Solid(Rect(x, zT - 14.4, sw, 13.4, 0.1, 2), 0.8, 1.15, Tone.Dark, key: "ram", layer: 4, b: face, edge: 0.08);
                        Slit(slot, new P2(x + sw / 2, zT - 14), new P2(x + sw / 2, zT - 1.4), 0.2, Tone.Cavity);
                        continue;
                    }
                    var stick = Solid(Rect(x, zT - 14.4, sw, 13.4, 0.15, 2), 0.8, 4.4, Tone.Part, key: "ram", layer: 4, b: face, @out: ramOut, bevel: 0.12, sheen: 0.05);
                    Decal(stick, Rect(x + sw * 0.32, zT - 13.9, sw * 0.36, 12.4, 0.1, 2), Tone.Dark);
                    Decal(stick, Rect(x + sw * 0.32, zT - 13.9, sw * 0.36, 12.4, 0.1, 2), Tone.Light, 0.014, fill: FillKind.Memory, up: true);
                    Anchor("ram", face.At(x + sw / 2, zT - 5, 4.45), ramOut);
                }
            }

            // --- dyski M.2: najpierw nad kartą graficzną, reszta pod kartami
            var m2Out = new V3(0, -0.6, 0);
            double cur = zT - cpuZone;
            int m2 = 0;
            void M2Row(double z)
            {
                for (int c = 0; c < perRow && m2 < Rig.Nvme; c++, m2++)
                {
                    string key = $"nvme:{m2}";
                    double x = boardX + 0.7 + c * 8.8;
                    Nvme(key, x, z, 0.8, face, 4, m2Out);
                    Anchor(key, face.At(x + 1.5, z + 1.1, 1.35), m2Out);
                }
            }
            for (int r = 0; r < above; r++) { cur -= 2.9; M2Row(cur + 0.3); }

            // --- karty graficzne (od dołu, żeby wyższa zasłaniała niższą)
            for (int i = Rig.Gpus - 1; i >= 0; i--)
            {
                string key = "gpu" + i;
                double z1 = cur - 0.8 - i * gpuStep, z0 = z1 - gpuT, x = boardX - 0.6, y = -2.6;
                var o = new V3(0, -5, 0);
                // śledź z gniazdami obrazu
                var plate = Solid(Rect(x - 0.5, y + 0.4, 0.4, 13, 0.1, 2), z0 - 0.3, z1 + 0.2, Tone.Sink, key: key, layer: 7, @out: o, bevel: 0.08, shadow: 0);
                var outer = Basis.Side(x - 0.5, -1);
                for (int g = 0; g < 4; g++) Decal(plate, Rect(y + 2 + g * 2.7, z0 + 1, 1.7, 0.7, 0.12, 2), Tone.Cavity, 0.02, outer, h: 0, edge: 0.2);
                for (int g = 0; g < 9; g++) Decal(plate, Rect(y + 1.4 + g * 1.25, z0 + gpuT * 0.52, 0.7, gpuT * 0.26, 0.3, 3), Tone.Cavity, 0.02, outer, h: 0);
                var card = Solid(Rect(x, y, gpuLen, 13.6, 0.9, 5), z0, z1, Tone.Part, Tone.Pad, key: key, layer: 7, @out: o, bevel: 0.35, sheen: 0.06, shadow: 0);
                // tył karty: nazwa, a na końcu przewiew z widocznymi żebrami - to one się nagrzewają
                double vw = gpuLen * 0.27, vx = x + gpuLen - vw - 1.5;
                Decal(card, Rect(x + 1, y + 1, gpuLen - 2, 11.6, 0.6), Tone.Part, 0.008, sheen: 0.06);
                Print(card, key, x + 1 + (vx - x - 1) / 2, y + 6.8, 2.2, Tone.Mark, vx - x - 3, caption: true);
                Decal(card, Rect(vx, y + 1.8, vw, 10, 0.7), Tone.Cavity, 0.012, edge: 0.08);
                Decal(card, Rect(vx + 0.35, y + 2.15, vw - 0.7, 9.3, 0.4), Tone.Sink, 0.014, heat: 1);
                int nf = (int)((vw - 0.7) / 0.62);
                for (int f = 1; f < nf; f++) Slit(card, new P2(vx + 0.35 + (vw - 0.7) * f / nf, y + 2.15), new P2(vx + 0.35 + (vw - 0.7) * f / nf, y + 11.45), 0.26, Tone.Cavity);
                var fr = Basis.Facing(y);
                Decal(card, Rect(x + 1.6, z0 + gpuT * 0.24, gpuLen - 3.2, gpuT * 0.52, 0.5), Tone.Dark, 0.02, fr, h: 0);
                Decal(card, Rect(x + 2.4, z0 + gpuT * 0.5 - 0.27, gpuLen - 4.8, 0.54, 0.25, 3), Tone.Pad, 0.025, fr, h: 0);
                Decal(card, Rect(x + 2.4, z0 + gpuT * 0.5 - 0.27, gpuLen - 4.8, 0.54, 0.25, 3), Tone.Light, 0.03, fr, fill: FillKind.Load, h: 0, accent: true);
                Anchor(key, new V3(x + 4, y, (z0 + z1) / 2), o);
            }
            cur -= Rig.Gpus * gpuStep + (below > 0 ? 4 : 0);
            for (int r = 0; r < below; r++) { cur -= 2.9; M2Row(cur + 0.3); }

            // --- chłodnica u góry
            if (onTop)
            {
                double rl = Math.Min(len - 5, 39), rx = Math.Max(1.5, boardX - 0.5);
                var o = new V3(0, 0, radOut);
                Radiator(Rect(rx, -7, rl, 13, 0.5), radZ, radZ + radT, Basis.Up, 8, o);
                Anchor("cool", new V3(rx + rl - 4, -7, radZ + 1.4), o);
            }

            // --- zasilacz i dyski na dole
            if (psu)
            {
                var box = Solid(Rect(1.6, -7, 16, 15.5, 0.5), floor, floor + 8.4, Tone.Part, layer: 5, bevel: 0.25, sheen: 0.05);
                for (int g = 0; g < 5; g++) Decal(box, Ring(9.6, 0.75, 6.2 - g * 1.1, 36), Tone.Dark, 0.01 + g * 0.002, edge: 0.22);
                Decal(box, Ring(9.6, 0.75, 1.1, 20), Tone.Sink, 0.022);
                var fr = Basis.Facing(-7);
                Decal(box, Rect(3.2, floor + 1.6, 9.4, 5, 0.3), Tone.Dark, 0.02, fr, h: 0);
                for (int g = 0; g < 4; g++) Slit(box, new P2(4.1, floor + 5.6 - g * 1.05), new P2(g == 0 ? 7.6 : 11.7 - g, floor + 5.6 - g * 1.05), g == 0 ? 0.5 : 0.2, g == 0 ? Tone.Hub : Tone.Sink, fr, 0.02);
            }
            if (drives)
            {
                double room = len - driveX - (classic || compact ? 4 : 2), k = Math.Min(1, room / drivesW), x = driveX;
                for (int i = 0; i < Rig.Hdd; i++, x += 3.3 * k)
                {
                    double hw = Math.Min(2.5, 3.3 * k - 0.4);
                    var hd = Solid(Rect(x, -4, hw, 13, 0.2, 2), floor, floor + 8.6, Tone.Sink, key: $"hdd:{i}", layer: 5, heat: 0.6, bevel: Math.Min(0.14, hw * 0.12), sheen: 0.05);
                    var fr = Basis.Facing(-4);
                    Decal(hd, Rect(x + hw * 0.16, floor + 0.9, hw * 0.68, 6.8, 0.15, 2), Tone.Dark, 0.02, fr, h: 0);
                    Decal(hd, Rect(x + hw * 0.3, floor + 1.5, hw * 0.4, 0.4, 0.1, 2), Tone.Light, 0.03, fr, h: 0);
                    Anchor($"hdd:{i}", new V3(x + hw / 2, -4, floor + 4.5));
                }
                for (int i = 0; i < Rig.Ssd; i++, x += 1.7 * k)
                {
                    Solid(Rect(x, -1, 0.8, 10, 0.15, 2), floor, floor + 7, Tone.Hub, key: $"ssd:{i}", layer: 5, heat: 0.6, bevel: 0.1);
                    Anchor($"ssd:{i}", new V3(x + 0.4, -1, floor + 5));
                }
            }

            Outside(len + 3, -11, 0);
            if (!open) Frame(len, floor, top, aqua);

            void Tube(V3 a, V3 d, int dir)
            {
                // z bloku wychodzi do przodu, łukiem do chłodnicy: od dołu, gdy jest u góry, a od przodu w innych miejscach
                V3 b = onTop ? new(a.X, -7, a.Z + 2.2) : new(a.X + dir * 4, a.Y - 4, a.Z), c = onTop ? new V3(d.X, -7, d.Z - 4) : new V3(d.X * 0.8 + a.X * 0.2, Math.Min(d.Y, a.Y) - 9, d.Z);
                var pts = new V3[25];
                for (int t = 0; t <= 24; t++)
                {
                    double u = t / 24.0, v = 1 - u;
                    pts[t] = a * (v * v * v) + b * (3 * v * v * u) + c * (3 * v * u * u) + d * (u * u * u);
                }
                Shapes.Add(new RigShape { Kind = ShapeKind.Tube, Path = pts, R = 0.6, Key = "cool", Layer = 6, Side = Tone.Tube });
            }
        }

        /// <summary>Płyta główna: osłona złączy, radiator chipsetu, ścieżki i drobne układy tam, gdzie nic ich nie zasłoni.</summary>
        private void Board(Basis face, double x, double zB, double w, double h, double zT, double cpuW, double ramW, bool lowDrives, double busy)
        {
            var pcb = Solid(Rect(x, zB, w, h, 0.4), 0.4, 0.8, Tone.Board, key: "board", layer: 3, b: face, bevel: 0.06, sheen: 0.05, shadow: 0.5);
            var io = Solid(Rect(x + 0.3, zT - 13.6, 2.7, 12.4, 0.3), 0.8, 3, Tone.Sink, key: "board", layer: 4, b: face, bevel: 0.3, sheen: 0.06);
            Decal(io, Rect(x + 1.5, zT - 12.4, 0.2, 10, 0.1, 2), Tone.Hub);
            Anchor("board", face.At(x + 1.6, zB + 1.2, 0.85));

            // od procesora do pamięci biegną równoległe ścieżki
            for (int i = 0; i < Rig.Cpus; i++)
            {
                double cx = x + 3.4 + 6.5 + i * cpuW, cz = zT - 7.7;
                for (int t = 0; t < 6; t++) Trace(pcb, new P2(cx + 3.6, cz - 2.2 - t * 0.5), new P2(cx + 4.8, cz - 2.2 - t * 0.5), new P2(cx + 5.6, cz - 3 - t * 0.5), new P2(cx + 6.9 + ramW, cz - 3 - t * 0.5));
                for (int c = 0; c < 5; c++)
                {
                    var cap = Solid(Ring(cx - 5.6, cz + 3.4 - c * 1.3, 0.42, 14), 0.8, 1.5, Tone.Hub, key: "board", layer: 4, b: face, bevel: 0.1);
                    Decal(cap, Rect(cx - 5.95, cz + 3.4 - c * 1.3 - 0.05, 0.7, 0.1), Tone.Dark);
                }
            }
            if (Rig.Cpus == 1 && w - 16.9 - ramW > 1.4)
            {
                var atx = Solid(Rect(x + w - 1.35, zT - 13.4, 1, 5.2, 0.1, 2), 0.8, 1.9, Tone.Dark, key: "board", layer: 4, b: face, edge: 0.12);
                for (int c = 0; c < 6; c++) Decal(atx, Rect(x + w - 1.1, zT - 13.1 + c * 0.8, 0.5, 0.5, 0.06, 2), Tone.Cavity, edge: 0.1);
            }

            // dolna część: radiator chipsetu, bateryjka, gniazda i złącza przy krawędzi
            double room = h - busy - 0.6;
            if (lowDrives || room < 1.6) return;
            if (w >= 21)
            {
                double ch = Math.Min(5.6, room - 0.4);
                var chip = Solid(Rect(x + w - 7, zB + 0.9, 5.6, ch, 0.4), 0.8, 1.5, Tone.Sink, key: "board", layer: 4, b: face, bevel: 0.22, sheen: 0.06);
                if (ch > 3) for (int c = 0; c < 3; c++) Slit(chip, new P2(x + w - 6.2 + c * 0.7, zB + 1.7), new P2(x + w - 4.6 + c * 0.7, zB + ch + 0.1), 0.2);
            }
            if (room > 2.8)
            {
                Solid(Ring(x + 4.6, zB + 1.9, 1, 24), 0.8, 1.1, Tone.Chip, key: "board", layer: 4, b: face, bevel: 0.1, sheen: 0.08);
                for (int c = 0; c < 4; c++) Trace(pcb, new P2(x + 7 + c * 0.45, zB + 0.8), new P2(x + 7 + c * 0.45, zB + room - 0.6), new P2(x + 7.7 + c * 0.45, zB + room + 0.1));
            }
            for (int c = 0; c < 5; c++) Decal(pcb, Rect(x + 9.4 + c * 1.25, zB + 0.35, 0.95, 0.42, 0.05, 2), Tone.Dark, edge: 0.12);
        }

        /// <summary>Rama obudowy i szyby. Akwarium nie ma słupka w przednim rogu: tam szkło styka się ze szkłem.</summary>
        private void Frame(double len, double floor, double top, bool aqua)
        {
            const double t = 0.6, y0 = -12.4, y1 = 12.4;
            void Bar(double x, double y, double w, double d, double h0, double h1, int layer) =>
                Solid(Rect(x, y, w, d, 0.2, 2), h0, h1, Tone.Frame, layer: layer, bevel: 0.1, shadow: 0);
            // tylne słupki i belki stoją za częściami, przednie przed nimi
            Bar(0, y1 - t, t, t, floor, top, 1);
            Bar(0, y1 - t, len, t, top, top + t, 1);
            Bar(0, y0, t, t, floor, top, 9);
            Bar(0, y0, t, y1 - y0, top, top + t, 9);
            Bar(len - t, y0, t, y1 - y0, top, top + t, 9);
            Bar(0, y0, len, t, top, top + t, 10);
            if (!aqua) Bar(len - t, y0, t, t, floor, top, 9);
            else Edges(0.12, (new V3(len - 0.3, y0 + 0.3, floor), new V3(len - 0.3, y0 + 0.3, top)));
            // odblask na przedniej szybie: dwa skośne pasy
            foreach (var (a, w) in new[] { (0.52, 0.13), (0.68, 0.045) })
            {
                double x0 = len * a, slant = Math.Min(len * 0.2, (top - floor) * 0.45), x1 = x0 + len * w;
                Shapes.Add(new RigShape { Kind = ShapeKind.Glass, Path = new[] { new V3(x0, y0, floor), new V3(x1, y0, floor), new V3(x1 + slant, y0, top), new V3(x0 + slant, y0, top) }, Layer = 9, Edge = 0.028 });
            }
        }
    }
}
