using Smart_Tools.WPF.Models;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// The shape of one thread tooth across one pitch: points (U along the axis 0..1, H from the root 0 to the crest 1), starting and
    /// ending on the root, plus the depth (crest above root) as a share of the pitch. Pure: no WPF.
    /// </summary>
    public sealed record ThreadProfile(IReadOnlyList<ProfilePoint> Points, double DepthOfPitch)
    {
        /// <summary>The preset profiles, in the order of the "profile" choice.</summary>
        public static readonly IReadOnlyList<string> Presets = new[] { "iso", "v", "trapezoid", "acme", "square", "buttress", "round", "numbers", "drawn" };

        public const int Iso = 0, SharpV = 1, Trapezoid = 2, Acme = 3, Square = 4, Buttress = 5, Round = 6, Numbers = 7, Drawn = 8;

        /// <summary>Depth, crest flat (both as a share of the pitch) and the two flank angles (degrees from square to the axis) of a preset.</summary>
        public static (double Depth, double Crest, double FlankDown, double FlankUp) PresetNumbers(int preset) => preset switch
        {
            Iso => (0.5413, 0.125, 30, 30),          // ISO metric: 5/8 of the 60 degree triangle, flat P/8 at the crest, P/4 at the root
            SharpV => (0.85, 0.02, 30, 30),
            Trapezoid => (0.5, 0.366, 15, 15),       // metric trapezoid (Tr), 30 degrees
            Acme => (0.5, 0.3707, 14.5, 14.5),       // ACME, 29 degrees
            Square => (0.5, 0.5, 0, 0),
            Buttress => (0.6, 0.12, 45, 7),          // steep side up: takes a push from above
            Round => (0.5, 0, 30, 30),
            _ => (0.5413, 0.125, 30, 30),
        };

        /// <summary>A tooth with straight flanks: up the lower flank, along the crest, down the upper flank, the rest is root.</summary>
        public static ThreadProfile FromNumbers(double depth, double crest, double flankDown, double flankUp)
        {
            depth = Math.Clamp(depth, 0.05, 1.5);
            double tDown = Math.Tan(Math.Clamp(flankDown, 0, 60) * Math.PI / 180);
            double tUp = Math.Tan(Math.Clamp(flankUp, 0, 60) * Math.PI / 180);
            if (depth * (tDown + tUp) > 0.95) depth = 0.95 / (tDown + tUp);   // flanks wider than a pitch: make the tooth shallower
            double wDown = depth * tDown, wUp = depth * tUp;
            crest = Math.Clamp(crest, 0, Math.Max(0, 0.98 - wDown - wUp));
            double root = 1 - wDown - wUp - crest;
            var pts = new List<ProfilePoint> { new(0, 0) };
            double u = root / 2;
            Add(pts, u, 0);
            Add(pts, u += wDown, 1);
            Add(pts, u += crest, 1);
            Add(pts, u + wUp, 0);
            Add(pts, 1, 0);
            return new ThreadProfile(pts, depth);
        }

        // ---------------- a profile drawn by hand ----------------

        public const int MaxDrawnPoints = 64;

        /// <summary>Why a drawn profile cannot be used.</summary>
        public enum DrawnProblem { None, TooFewPoints, TooManyPoints, NotLeftToRight, EndsDiffer, Flat }

        /// <summary>
        /// A drawn tooth must go left to right across exactly one pitch (U from 0 to 1, each point further than the last), start and end
        /// at the same height so the next pitch carries on, and rise somewhere (it cannot be flat). Heights are any 0..1 before
        /// <see cref="Normalize"/>.
        /// </summary>
        public static DrawnProblem CheckDrawn(IReadOnlyList<ProfilePoint>? points)
        {
            if (points == null || points.Count < 3) return DrawnProblem.TooFewPoints;
            if (points.Count > MaxDrawnPoints) return DrawnProblem.TooManyPoints;
            if (points.Any(p => !double.IsFinite(p.U) || !double.IsFinite(p.H))) return DrawnProblem.NotLeftToRight;
            if (Math.Abs(points[0].U) > 1e-9 || Math.Abs(points[^1].U - 1) > 1e-9) return DrawnProblem.NotLeftToRight;
            for (int i = 1; i < points.Count; i++)
                if (points[i].U - points[i - 1].U < 1e-4) return DrawnProblem.NotLeftToRight;
            if (Math.Abs(points[0].H - points[^1].H) > 1e-9) return DrawnProblem.EndsDiffer;
            return points.Max(p => p.H) - points.Min(p => p.H) < 0.02 ? DrawnProblem.Flat : DrawnProblem.None;
        }

        /// <summary>The lowest point becomes the root (0) and the highest the crest (1); the tooth depth setting then gives it its size.</summary>
        public static List<ProfilePoint> Normalize(IReadOnlyList<ProfilePoint> points)
        {
            double lo = points.Min(p => p.H), span = Math.Max(1e-9, points.Max(p => p.H) - lo);
            return points.Select(p => new ProfilePoint(p.U, Math.Round((p.H - lo) / span, 9))).ToList();
        }

        /// <summary>A drawn tooth (checked and normalised), <paramref name="depth"/> deep as a share of the pitch; null when it fails the check.</summary>
        public static ThreadProfile? FromDrawn(IReadOnlyList<ProfilePoint>? points, double depth) =>
            CheckDrawn(points) == DrawnProblem.None ? new ThreadProfile(Normalize(points!), Math.Clamp(depth, 0.05, 1.5)) : null;

        /// <summary>A profile as stored in the settings: U, H pairs.</summary>
        public static double[] Pack(IReadOnlyList<ProfilePoint> points) => points.SelectMany(p => new[] { p.U, p.H }).ToArray();

        /// <summary>A stored profile back, or null when it is broken.</summary>
        public static List<ProfilePoint>? Unpack(double[]? raw)
        {
            if (raw == null || raw.Length % 2 != 0) return null;
            var pts = Enumerable.Range(0, raw.Length / 2).Select(i => new ProfilePoint(raw[2 * i], raw[2 * i + 1])).ToList();
            return CheckDrawn(pts) == DrawnProblem.None ? Normalize(pts) : null;
        }

        /// <summary>A rounded (knuckle) tooth: a smooth wave, root to crest and back.</summary>
        public static ThreadProfile Rounded(double depth)
        {
            var pts = new List<ProfilePoint>();
            const int steps = 12;
            for (int k = 0; k <= steps; k++)
            {
                double u = (double)k / steps;
                pts.Add(new ProfilePoint(u, 0.5 - 0.5 * Math.Cos(2 * Math.PI * u)));
            }
            return new ThreadProfile(pts, Math.Clamp(depth, 0.05, 1.5));
        }

        private static void Add(List<ProfilePoint> pts, double u, double h)
        {
            if (u - pts[^1].U > 1e-9) pts.Add(new ProfilePoint(Math.Min(u, 1), h));
            else pts[^1] = new ProfilePoint(pts[^1].U, h);   // two corners at the same place (no crest): keep the last height
        }

        /// <summary>The U of every corner (0 included, 1 left out): one row of the thread surface at each.</summary>
        public IReadOnlyList<double> Breaks() => Points.Select(p => p.U).Where(u => u < 1 - 1e-9).Distinct().ToList();

        /// <summary>The height (0..1) at <paramref name="u"/>, any value (one pitch repeats).</summary>
        public double HeightAt(double u)
        {
            u -= Math.Floor(u);
            for (int k = 1; k < Points.Count; k++)
            {
                var a = Points[k - 1];
                var b = Points[k];
                if (u <= b.U + 1e-12)
                    return b.U - a.U < 1e-12 ? b.H : a.H + (b.H - a.H) * (u - a.U) / (b.U - a.U);
            }
            return Points[^1].H;
        }
    }

    /// <summary>
    /// What a thread looks like in millimetres. <see cref="Major"/> is the outside diameter; for an inside thread (a nut, a threaded
    /// hole) everything is made <see cref="Clearance"/> bigger all round, so a screw of the same settings goes in. Lead = pitch x starts.
    /// </summary>
    public sealed record ThreadSpec(double Major, double Pitch, int Starts, bool LeftHand, ThreadProfile Profile, double Clearance = 0, double TaperDegrees = 0)
    {
        public double Lead => Pitch * Starts;

        public double Depth => Profile.DepthOfPitch * Pitch;

        public double MajorRadius => Major / 2 + Clearance;

        public double MinorRadius => MajorRadius - Depth;

        /// <summary>The radius of the thread at (angle, height), the thread's top (widest end when tapered) at <paramref name="yTop"/>.</summary>
        public double Radius(double theta, double y, double yTop)
        {
            double phase = y - (LeftHand ? -1 : 1) * Lead * theta / (2 * Math.PI);
            double r = MinorRadius + Depth * Profile.HeightAt(phase / Pitch);
            if (TaperDegrees > 0) r -= (yTop - y) * Math.Tan(TaperDegrees * Math.PI / 180);
            return r;
        }

        public RadialBand Band(double y0, double y1, Func<double, double, double> radius) =>
            RadialBand.Helix(y0, y1, radius, Pitch, (LeftHand ? -1 : 1) * Lead, Profile.Breaks());
    }

    /// <summary>The standard metric (ISO coarse) sizes: thread, hex across flats, hex head height, nut height, socket head diameter.</summary>
    public static class IsoMetric
    {
        public sealed record Size(string Name, double Diameter, double Pitch, double HexWidth, double HeadHeight, double NutHeight, double CapDiameter);

        public static readonly IReadOnlyList<Size> All = new Size[]
        {
            new("M2", 2, 0.4, 4, 1.4, 1.6, 3.8),
            new("M2.5", 2.5, 0.45, 5, 1.7, 2, 4.5),
            new("M3", 3, 0.5, 5.5, 2, 2.4, 5.5),
            new("M4", 4, 0.7, 7, 2.8, 3.2, 7),
            new("M5", 5, 0.8, 8, 3.5, 4.7, 8.5),
            new("M6", 6, 1, 10, 4, 5.2, 10),
            new("M8", 8, 1.25, 13, 5.3, 6.8, 13),
            new("M10", 10, 1.5, 16, 6.4, 8.4, 16),
            new("M12", 12, 1.75, 18, 7.5, 10.8, 18),
            new("M14", 14, 2, 21, 8.8, 12.8, 21),
            new("M16", 16, 2, 24, 10, 14.8, 24),
            new("M20", 20, 2.5, 30, 12.5, 18, 30),
            new("M24", 24, 3, 36, 15, 21.5, 36),
        };

        /// <summary>The "size" choice: every standard size, then "custom".</summary>
        public static IReadOnlyList<string> Choices { get; } = All.Select(s => s.Name).Append("custom").ToList();

        public static int Custom => All.Count;

        public static int IndexOf(string name) => All.ToList().FindIndex(s => s.Name == name);
    }

    /// <summary>
    /// The thread generators: screw, threaded rod, threaded hole, nut and worm. Each turns a <see cref="ShapeRecipe"/> into a closed
    /// surface in millimetres standing on Y = 0 with its axis on Y. Pure: no WPF.
    /// </summary>
    public static class ThreadRecipes
    {
        public const string Screw = "screw", Rod = "rod", Hole = "hole", Nut = "nut", Worm = "worm";

        public static readonly IReadOnlyList<string> Types = new[] { Screw, Rod, Hole, Nut, Worm };

        public static readonly IReadOnlyList<string> Heads = new[] { "hex", "cap", "flat", "pan", "none" };
        public const int HeadHex = 0, HeadCap = 1, HeadFlat = 2, HeadPan = 3, HeadNone = 4;

        private static readonly string[] Hands = { "right", "left" };
        private static readonly string[] YesNo = { "no", "yes" };

        // ---------------- settings ----------------

        private static RecipeParam Num(string key, string label, double def, double min, double max, double step, bool length = true, bool integer = false, Func<ShapeRecipe, bool>? shown = null) =>
            new(new ParamSpec(key, label, def, min, max, step, integer), null, length, shown);

        private static RecipeParam Pick(string key, string label, IReadOnlyList<string> choices, int def, Func<ShapeRecipe, bool>? shown = null) =>
            new(new ParamSpec(key, label, def, 0, choices.Count - 1, 1, true), choices, false, shown);

        private static bool HasHead(ShapeRecipe r) => r.Choice("head") != HeadNone;

        private static bool NotDrawn(ShapeRecipe r) => r.Choice("profile") != ThreadProfile.Drawn;

        private static IEnumerable<RecipeParam> ThreadParams(int size, double length, double clearance, bool chamferDefault)
        {
            var iso = IsoMetric.All[size];
            yield return Pick("size", "Size", IsoMetric.Choices, size);
            yield return Num("diameter", "Outside diameter", iso.Diameter, 1, 200, 0.5);
            yield return Num("pitch", "Pitch", iso.Pitch, 0.2, 30, 0.05);
            yield return Num("starts", "Starts", 1, 1, 8, 1, length: false, integer: true);
            yield return Pick("hand", "Hand", Hands, 0);
            yield return Pick("profile", "Profile", ThreadProfile.Presets, ThreadProfile.Iso);
            yield return Num("depth", "Tooth depth (x pitch)", 0.5413, 0.05, 1.5, 0.01, length: false);
            yield return Num("crest", "Crest flat (x pitch)", 0.125, 0, 0.9, 0.01, length: false, shown: NotDrawn);
            yield return Num("flankDown", "Lower flank angle", 30, 0, 60, 0.5, length: false, shown: NotDrawn);
            yield return Num("flankUp", "Upper flank angle", 30, 0, 60, 0.5, length: false, shown: NotDrawn);
            yield return Num("length", "Length", length, 1, 2000, 1);
            if (clearance >= 0) yield return Num("clearance", "Clearance", clearance, 0, 2, 0.05);
            yield return Num("taper", "Taper angle", 0, 0, 10, 0.25, length: false);
            yield return Pick("chamfer", "Chamfer the ends", YesNo, chamferDefault ? 1 : 0);
            yield return Num("quality", "Smoothness (sides per turn)", 48, 12, 120, 6, length: false, integer: true);
        }

        /// <summary>The settings of each generator, in the order the Properties panel shows them.</summary>
        public static IReadOnlyList<RecipeParam> Params(string type) => type switch
        {
            Screw => ThreadParams(IsoMetric.IndexOf("M8"), 30, -1, true).Concat(new[]
            {
                Num("threadLength", "Threaded length", 30, 1, 2000, 1),
                Pick("head", "Head", Heads, HeadHex),
                Num("headSize", "Head size", 13, 1, 400, 0.5, shown: HasHead),
                Num("headHeight", "Head height", 5.3, 0.5, 200, 0.1, shown: HasHead),
            }).ToList(),
            Rod => ThreadParams(IsoMetric.IndexOf("M8"), 50, -1, true).ToList(),
            Hole => ThreadParams(IsoMetric.IndexOf("M8"), 20, 0.3, false).ToList(),
            Nut => ThreadParams(IsoMetric.IndexOf("M8"), 6.8, 0.3, false).Where(p => p.Key != "length").Concat(new[]
            {
                Num("width", "Width across flats", 13, 2, 400, 0.5),
                Num("height", "Height", 6.8, 0.5, 200, 0.1),
            }).ToList(),
            Worm => new[]
            {
                Num("module", "Module", 1.5, 0.3, 10, 0.05),
                Num("starts", "Starts", 1, 1, 6, 1, length: false, integer: true),
                Num("quotient", "Diameter (x module)", 10, 4, 25, 0.5, length: false),
                Num("pressure", "Pressure angle", 20, 10, 30, 0.5, length: false),
                Pick("hand", "Hand", Hands, 0),
                Num("length", "Length", 40, 2, 2000, 1),
                Num("bore", "Centre hole", 5, 0, 200, 0.5),
                Pick("chamfer", "Chamfer the ends", YesNo, 1),
                Num("quality", "Smoothness (sides per turn)", 48, 12, 120, 6, length: false, integer: true),
            },
            _ => Array.Empty<RecipeParam>(),
        };

        /// <summary>A new recipe of <paramref name="type"/> with every setting at its default.</summary>
        public static ShapeRecipe New(string type) => Resolve(new ShapeRecipe(type, new Dictionary<string, double>()));

        /// <summary>Every setting present, inside its range, whole where it must be, and the rules between them kept.</summary>
        public static ShapeRecipe Resolve(ShapeRecipe recipe)
        {
            var values = new Dictionary<string, double>();
            foreach (var p in Params(recipe.Type))
            {
                double v = recipe.Values.TryGetValue(p.Key, out var given) && double.IsFinite(given) ? given : p.Spec.Default;
                if (p.Spec.Integer) v = Math.Round(v, MidpointRounding.AwayFromZero);
                values[p.Key] = Math.Clamp(v, p.Spec.Min, p.Spec.Max);
            }
            var r = recipe with { Values = values };
            double Get(string k) => values.TryGetValue(k, out var v) ? v : 0;

            // "drawn" needs a drawn profile that passes the check; a broken or missing one falls back to the numbers
            if (values.ContainsKey("profile") && (int)Get("profile") == ThreadProfile.Drawn && ThreadProfile.CheckDrawn(recipe.Profile) != ThreadProfile.DrawnProblem.None)
                values["profile"] = ThreadProfile.Numbers;
            if (recipe.Profile != null && ThreadProfile.CheckDrawn(recipe.Profile) != ThreadProfile.DrawnProblem.None) r = r with { Profile = null };
            else if (recipe.Profile != null) r = r with { Profile = ThreadProfile.Normalize(recipe.Profile) };

            if (values.ContainsKey("pitch"))
            {
                // no more than 1000 turns, so a long rod with a fine pitch cannot make millions of triangles
                double turnsCap = Get("pitch") * 1000;
                foreach (var k in new[] { "length", "threadLength", "height" })
                    if (values.ContainsKey(k)) values[k] = Math.Min(values[k], turnsCap);
                if (values.ContainsKey("threadLength")) values["threadLength"] = Math.Min(values["threadLength"], Get("length"));
            }
            if (recipe.Type == Screw && Get("head") != HeadNone)
                values["headSize"] = Math.Max(Get("headSize"), Get("diameter") * 1.1 + 0.5);
            if (recipe.Type == Nut)
                values["width"] = Math.Max(Get("width"), (Get("diameter") / 2 + Get("clearance")) * 2 * 1.15 + 1);
            if (recipe.Type == Worm)
            {
                double m = Get("module");
                double root = m * Get("quotient") - 2.5 * m;
                values["bore"] = Math.Min(Get("bore"), Math.Max(0, root - 2 * Math.Max(1, m)));
            }
            return r;
        }

        /// <summary>
        /// One setting changed the way the Properties panel does it: picking a standard size fills in its diameter, pitch and head/nut
        /// sizes; picking a profile fills in its numbers; typing a diameter or pitch makes the size "custom", typing a profile number makes
        /// the profile "numbers". Returns the resolved recipe.
        /// </summary>
        public static ShapeRecipe Set(ShapeRecipe recipe, string key, double value)
        {
            var r = recipe.With(key, value);
            switch (key)
            {
                case "size" when (int)Math.Round(value) is int i && i >= 0 && i < IsoMetric.All.Count:
                    var iso = IsoMetric.All[i];
                    r = r.With("diameter", iso.Diameter).With("pitch", iso.Pitch);
                    if (recipe.Type == Screw)
                    {
                        int head = recipe.Choice("head");
                        r = head == HeadCap ? r.With("headSize", iso.CapDiameter).With("headHeight", iso.Diameter)
                          : head == HeadFlat ? r.With("headSize", iso.Diameter * 2).With("headHeight", iso.Diameter * 0.5)
                          : head == HeadPan ? r.With("headSize", iso.Diameter * 2).With("headHeight", iso.Diameter * 0.6)
                          : r.With("headSize", iso.HexWidth).With("headHeight", iso.HeadHeight);
                    }
                    if (recipe.Type == Nut) r = r.With("width", iso.HexWidth).With("height", iso.NutHeight);
                    break;
                case "head" when recipe.Choice("size") is int s && s >= 0 && s < IsoMetric.All.Count:
                    r = Set(r, "size", s);   // a standard screw gets the standard head of its size
                    break;
                case "diameter" or "pitch":
                    r = r.With("size", IsoMetric.Custom);
                    break;
                case "profile" when (int)Math.Round(value) is int p && p != ThreadProfile.Numbers && p != ThreadProfile.Drawn:
                    var (depth, crest, down, up) = ThreadProfile.PresetNumbers(p);
                    r = r.With("depth", depth).With("crest", crest).With("flankDown", down).With("flankUp", up);
                    break;
                case "depth" when recipe.Choice("profile") == ThreadProfile.Drawn:
                    break;   // a drawn tooth keeps its shape, only deeper or shallower
                case "depth" or "crest" or "flankDown" or "flankUp":
                    r = r.With("profile", ThreadProfile.Numbers);
                    break;
            }
            return Resolve(r);
        }

        // ---------------- surfaces ----------------

        public static ThreadSpec Spec(ShapeRecipe r, bool inside)
        {
            int profile = r.Choice("profile");
            var shape = profile == ThreadProfile.Drawn && ThreadProfile.FromDrawn(r.Profile, r.Get("depth", 0.5)) is { } drawn ? drawn
                : profile == ThreadProfile.Round
                ? ThreadProfile.Rounded(r.Get("depth", 0.5))
                : ThreadProfile.FromNumbers(r.Get("depth", 0.5413), r.Get("crest", 0.125), r.Get("flankDown", 30), r.Get("flankUp", 30));
            return new ThreadSpec(r.Get("diameter", 8), r.Get("pitch", 1.25), (int)Math.Max(1, r.Get("starts", 1)), r.Choice("hand") == 1,
                shape, inside ? r.Get("clearance") : 0, r.Get("taper"));
        }

        /// <summary>The worm's thread from its module: axial pitch pi x m, tooth depth 2.25 m, flanks at the pressure angle.</summary>
        public static ThreadSpec WormSpec(ShapeRecipe r)
        {
            double m = r.Get("module", 1.5), alpha = r.Get("pressure", 20) * Math.PI / 180;
            double pitch = Math.PI * m;
            double crest = Math.Max(0, (Math.PI / 2 - 2 * Math.Tan(alpha)) / Math.PI);   // tooth thickness at the tip, as a share of the pitch
            var profile = ThreadProfile.FromNumbers(2.25 / Math.PI, crest, r.Get("pressure", 20), r.Get("pressure", 20));
            return new ThreadSpec(m * r.Get("quotient", 10) + 2 * m, pitch, (int)Math.Max(1, r.Get("starts", 1)), r.Choice("hand") == 1, profile);
        }

        /// <summary>Sides round: the smoothness setting (a multiple of 6, so a hexagon's corners fall on a side), fewer when the shape would be huge.</summary>
        public static int Columns(ShapeRecipe r, double rows)
        {
            int n = (int)Math.Round(r.Get("quality", 48) / 6) * 6;
            n = Math.Clamp(n, 12, 120);
            while (n > 12 && 2 * n * rows > 60000) n -= 6;
            return n;
        }

        /// <summary>The surface (three points per triangle, mm), or the plain stand-in shown while editing (no thread, the pitch diameter).</summary>
        public static List<Vec3> Build(ShapeRecipe recipe, bool plain = false)
        {
            var r = Resolve(recipe);
            return r.Type switch
            {
                Screw => BuildScrew(r, plain),
                Rod or Hole => BuildRod(r, Spec(r, inside: r.Type == Hole), r.Get("length"), plain, bore: 0),
                Nut => BuildNut(r, plain),
                Worm => BuildRod(r, WormSpec(r), r.Get("length"), plain, r.Get("bore")),
                _ => new List<Vec3>(),
            };
        }

        private static double Rows(ThreadSpec t, double length) => (length / t.Pitch + 4) * Math.Max(2, t.Profile.Breaks().Count);

        /// <summary>
        /// The thread's radius with the ends chamfered at 45 degrees when asked: an outside thread gets narrower towards the end (a lead-in
        /// tip), an inside thread wider (a countersunk entry, so a screw finds the thread).
        /// </summary>
        private static Func<double, double, double> ThreadRadius(ThreadSpec t, double y0, double y1, bool chamferLow, bool chamferHigh, bool plain, bool inside = false)
        {
            double pitchRadius = t.MajorRadius - t.Depth / 2;
            double tip = t.MinorRadius, mouth = t.MajorRadius;
            return (theta, y) =>
            {
                double r = plain ? pitchRadius : t.Radius(theta, y, y1);
                if (inside)
                {
                    if (chamferLow) r = Math.Max(r, mouth - (y - y0));
                    if (chamferHigh) r = Math.Max(r, mouth - (y1 - y));
                }
                else
                {
                    if (chamferLow) r = Math.Min(r, tip + (y - y0));
                    if (chamferHigh) r = Math.Min(r, tip + (y1 - y));
                }
                return Math.Max(r, 0.01);
            };
        }

        /// <summary>The thread band; the plain stand-in gets rows only where its outline bends (chamfers, run-out).</summary>
        private static RadialBand ThreadBand(ThreadSpec t, double y0, double y1, Func<double, double, double> radius, bool plain, params double[] bends) =>
            plain ? RadialBand.Plain(y0, y1, radius, bends.Concat(new[] { y0 + t.Depth, y1 - t.Depth }).ToArray()) : t.Band(y0, y1, radius);

        private static List<Vec3> BuildRod(ShapeRecipe r, ThreadSpec t, double length, bool plain, double bore)
        {
            bool chamfer = r.Choice("chamfer") == 1;
            var band = ThreadBand(t, 0, length, ThreadRadius(t, 0, length, chamfer, chamfer, plain, inside: r.Type == Hole), plain);
            RadialBand? inside = bore > 0 ? RadialBand.Plain(0, length, (_, _) => bore / 2) : null;
            return RadialBody.Build(plain ? 32 : Columns(r, Rows(t, length)), new[] { band }, inside);
        }

        private static List<Vec3> BuildScrew(ShapeRecipe r, bool plain)
        {
            var t = Spec(r, inside: false);
            double length = r.Get("length"), threaded = Math.Min(r.Get("threadLength"), length);
            bool chamfer = r.Choice("chamfer") == 1;
            var thread = ThreadRadius(t, 0, length, chamfer, false, plain);
            double minor = t.MinorRadius, major = t.MajorRadius;
            // above the threaded part the thread runs out over one pitch into the plain shank
            Func<double, double, double> shank = threaded >= length - 1e-9 ? thread : (theta, y) =>
            {
                double ramp = Math.Clamp((y - threaded) / t.Pitch, 0, 1);
                return Math.Max(thread(theta, y), minor + (major - minor) * ramp);
            };
            var bands = new List<RadialBand> { ThreadBand(t, 0, length, shank, plain, threaded, threaded + t.Pitch) };
            int head = r.Choice("head");
            if (head != HeadNone) bands.Add(HeadBand(head, length, r.Get("headSize"), r.Get("headHeight"), major));
            return RadialBody.Build(plain ? 36 : Columns(r, Rows(t, length)), bands);
        }

        private static RadialBand HeadBand(int head, double y0, double size, double height, double shankRadius)
        {
            double y1 = y0 + height, half = size / 2;
            switch (head)
            {
                case HeadHex:
                    return RadialBand.Plain(y0, y1, (theta, _) => Hexagon(theta, half));
                case HeadFlat:
                {
                    double cone = Math.Min(height * 0.85, Math.Max(0, half - shankRadius));   // 90 degree countersink, then a thin edge
                    return RadialBand.Plain(y0, y1, (_, y) => y - y0 < cone ? shankRadius + (y - y0) : half, y0 + cone);
                }
                case HeadPan:
                {
                    var rows = Enumerable.Range(1, 5).Select(k => y0 + height * (0.4 + 0.6 * k / 6.0)).ToArray();
                    return RadialBand.Plain(y0, y1, (_, y) =>
                    {
                        double s = Math.Clamp((y - y0 - height * 0.4) / (height * 0.6), 0, 1);
                        return half * Math.Sqrt(Math.Max(0, 1 - s * s)) * 0.85 + half * 0.15;   // a rounded top
                    }, rows);
                }
                default:
                    return RadialBand.Plain(y0, y1, (_, _) => half);
            }
        }

        /// <summary>The radius of a hexagon with corners at 0, 60, 120... degrees, <paramref name="acrossFlats"/>/2 to its sides.</summary>
        public static double Hexagon(double theta, double halfAcrossFlats)
        {
            double sector = Math.PI / 3;
            double phi = theta - Math.Floor(theta / sector) * sector - sector / 2;
            return halfAcrossFlats / Math.Cos(phi);
        }

        private static List<Vec3> BuildNut(ShapeRecipe r, bool plain)
        {
            var t = Spec(r, inside: true);
            double height = r.Get("height"), half = r.Get("width") / 2;
            var outside = RadialBand.Plain(0, height, (theta, _) => Hexagon(theta, half));
            bool chamfer = r.Choice("chamfer") == 1;
            var inside = ThreadBand(t, 0, height, ThreadRadius(t, 0, height, chamfer, chamfer, plain, inside: true), plain);
            return RadialBody.Build(plain ? 36 : Columns(r, Rows(t, height)), new[] { outside }, inside);
        }
    }
}
