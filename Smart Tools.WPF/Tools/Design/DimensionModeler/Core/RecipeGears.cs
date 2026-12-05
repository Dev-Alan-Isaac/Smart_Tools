using Smart_Tools.WPF.Models;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Involute gear maths (standard full-depth teeth): pitch radius m z / 2, tip m above it, root 1.25 m below it, flanks are
    /// involutes of the base circle (pitch radius x cos of the pressure angle). Angles are radians, counter-clockwise seen from above,
    /// 0 = +X. Tooth 0's gap is centred on angle 0, its tooth on pi / z. Pure: no WPF.
    /// </summary>
    public static class GearMath
    {
        public static double PitchRadius(double module, int teeth) => module * teeth / 2;

        public static double TipRadius(double module, int teeth) => module * teeth / 2 + module;

        public static double RootRadius(double module, int teeth) => Math.Max(module * teeth / 2 - 1.25 * module, module * 0.5);

        /// <summary>Distance between the axes of two gears of the same module that mesh.</summary>
        public static double CentreDistance(double module, int teethA, int teethB) => module * (teethA + teethB) / 2;

        /// <summary>
        /// How far (radians) to turn a gear of <paramref name="teeth"/> placed on the +X side of another, so that one of its teeth points
        /// back into the other gear's gap on angle 0: half a tooth for an even count, nothing for an odd one.
        /// </summary>
        public static double MatingTurn(int teeth) => teeth % 2 == 0 ? Math.PI / teeth : 0;

        private static double Inv(double a) => Math.Tan(a) - a;

        /// <summary>
        /// The outline of one tooth period, from the gap centre (angle 0) to just before the next one (2 pi / z), as (angle, radius) with
        /// ascending angles. <paramref name="backlash"/> (mm) thins each tooth by half of it at the pitch circle (two gears = all of it).
        /// </summary>
        public static List<(double Angle, double Radius)> ToothOutline(double module, int teeth, double pressureDeg, double backlash, int flankPoints)
        {
            double alpha = pressureDeg * Math.PI / 180;
            double rp = PitchRadius(module, teeth), rb = rp * Math.Cos(alpha), ra = TipRadius(module, teeth), rf = RootRadius(module, teeth);
            double period = 2 * Math.PI / teeth, centre = period / 2;
            double halfThick = (Math.PI * module / 2 - backlash / 2) / (2 * rp);
            double Psi(double r) => halfThick + Inv(alpha) - (r <= rb ? 0 : Inv(Math.Acos(rb / r)));   // flank's angle from the tooth centre

            double rLow = Math.Max(rb, rf);
            double tipPsi = Math.Max(Psi(ra), 1e-4);
            double lowPsi = Math.Min(Psi(rLow), centre * 0.98);
            var pts = new List<(double, double)>();
            void Add(double a, double r)
            {
                if (pts.Count > 0 && a <= pts[^1].Item1 + 1e-9) a = pts[^1].Item1 + 1e-6;   // keep angles strictly ascending
                pts.Add((a, r));
            }
            int f = Math.Max(2, flankPoints);

            // root arc, then (below the base circle) a radial line up to where the involute starts
            double rootEnd = centre - lowPsi - (rb > rf ? Math.Min(0.01, 0.15 * (centre - lowPsi)) : 0);
            for (int k = 0; k < 3; k++) Add(rootEnd * k / 3, rf);
            Add(rootEnd, rf);
            // left flank (rising) and right flank (falling): involute from rLow to the tip
            var radii = Enumerable.Range(0, f).Select(k => rLow + (ra - rLow) * k / (f - 1)).ToList();
            foreach (var r in radii) Add(centre - Math.Min(Psi(r), centre * 0.98), r);
            Add(centre, ra);
            for (int k = radii.Count - 1; k >= 0; k--) Add(centre + Math.Min(Psi(radii[k]), centre * 0.98), radii[k]);
            double rootStart = period - rootEnd;
            Add(rootStart, rf);
            for (int k = 1; k < 3; k++) Add(rootStart + (period - rootStart) * k / 3, rf);
            return pts;
        }

        /// <summary>The whole gear's outline: <see cref="ToothOutline"/> repeated round, as column angles and radii.</summary>
        public static (double[] Angles, double[] Radii) Outline(double module, int teeth, double pressureDeg, double backlash, int flankPoints)
        {
            var tooth = ToothOutline(module, teeth, pressureDeg, backlash, flankPoints);
            double period = 2 * Math.PI / teeth;
            var angles = new double[tooth.Count * teeth];
            var radii = new double[angles.Length];
            for (int t = 0; t < teeth; t++)
                for (int k = 0; k < tooth.Count; k++)
                {
                    angles[t * tooth.Count + k] = tooth[k].Angle + t * period;
                    radii[t * tooth.Count + k] = tooth[k].Radius;
                }
            return (angles, radii);
        }

        /// <summary>The outline's radius at any angle (straight between outline points), for checks.</summary>
        public static double RadiusAt(double module, int teeth, double pressureDeg, double backlash, int flankPoints, double angle)
        {
            var tooth = ToothOutline(module, teeth, pressureDeg, backlash, flankPoints);
            double period = 2 * Math.PI / teeth;
            double a = angle - Math.Floor(angle / period) * period;
            var list = tooth.Append((period, tooth[0].Radius)).ToList();
            for (int k = 1; k < list.Count; k++)
                if (a <= list[k].Item1)
                {
                    var (a0, r0) = list[k - 1];
                    var (a1, r1) = list[k];
                    return a1 - a0 < 1e-12 ? r1 : r0 + (r1 - r0) * (a - a0) / (a1 - a0);
                }
            return tooth[0].Radius;
        }

        /// <summary>
        /// A rack's top edge from x = 0 to its end (a whole number of pitches), as (x, z) with the pitch line on z = 0 and the teeth
        /// pointing to +z: gap centres at k pitches, tooth centres half a pitch further.
        /// </summary>
        public static List<(double X, double Z)> RackProfile(double module, int teeth, double pressureDeg, double backlash)
        {
            double p = Math.PI * module, t = Math.Tan(pressureDeg * Math.PI / 180);
            double s = p / 2 - backlash / 2;
            double tipHalf = Math.Max(0, s / 2 - module * t), rootHalf = Math.Min(p / 2 - 1e-3, s / 2 + 1.25 * module * t);
            var pts = new List<(double, double)> { (0, -1.25 * module) };
            for (int k = 0; k < teeth; k++)
            {
                double c = (k + 0.5) * p;
                pts.Add((c - rootHalf, -1.25 * module));
                pts.Add((c - tipHalf, module));
                if (tipHalf > 1e-9) pts.Add((c + tipHalf, module));
                pts.Add((c + rootHalf, -1.25 * module));
            }
            pts.Add((teeth * p, -1.25 * module));
            return pts;
        }
    }

    /// <summary>
    /// The gear generators: spur, helical, herringbone, worm wheel and rack. A round gear lies flat (axis Y), its bottom on Y = 0, its
    /// axis at X = Z = 0; a rack lies flat along X with its teeth pointing to +Z, its pitch line on Z = 0. Pure: no WPF.
    /// </summary>
    public static class GearRecipes
    {
        public const string Spur = "spur", Helical = "helical", Herringbone = "herringbone", WormWheel = "wormwheel", Rack = "rack";

        public static readonly IReadOnlyList<string> Types = new[] { Spur, Helical, Herringbone, WormWheel, Rack };

        public static bool IsRound(string type) => type is Spur or Helical or Herringbone or WormWheel;

        private static readonly string[] Hands = { "right", "left" };

        private static RecipeParam Num(string key, string label, double def, double min, double max, double step, bool length = true, bool integer = false, Func<ShapeRecipe, bool>? shown = null) =>
            new(new ParamSpec(key, label, def, min, max, step, integer), null, length, shown);

        private static RecipeParam Pick(string key, string label, IReadOnlyList<string> choices, int def) =>
            new(new ParamSpec(key, label, def, 0, choices.Count - 1, 1, true), choices, false);

        private static bool HasHub(ShapeRecipe r) => r.Get("hubHeight") > 0;

        private static IEnumerable<RecipeParam> Round(int teeth, bool helix, bool worm)
        {
            yield return Num("module", "Module", 2, 0.3, 20, 0.05);
            yield return Num("teeth", "Teeth", teeth, 6, 200, 1, length: false, integer: true);
            yield return Num("pressure", "Pressure angle", 20, 14.5, 30, 0.5, length: false);
            yield return Num("thickness", "Thickness", 8, 1, 500, 0.5);
            if (helix) yield return Num("helix", "Helix angle", 20, 5, 45, 0.5, length: false);
            if (worm)
            {
                yield return Num("wormStarts", "Worm starts", 1, 1, 6, 1, length: false, integer: true);
                yield return Num("wormQuotient", "Worm diameter (x module)", 10, 4, 25, 0.5, length: false);
            }
            if (helix || worm) yield return Pick("hand", "Hand", Hands, 0);
            yield return Num("bore", "Centre hole", 5, 0, 1000, 0.5);
            yield return Num("hubHeight", "Hub height (0 = none)", 0, 0, 200, 0.5);
            yield return Num("hubDiameter", "Hub diameter", 16, 1, 1000, 0.5, shown: HasHub);
            yield return Num("backlash", "Backlash (play)", 0.1, 0, 1, 0.05);
            yield return Num("detail", "Smoothness (points per flank)", 8, 3, 16, 1, length: false, integer: true);
        }

        public static IReadOnlyList<RecipeParam> Params(string type) => type switch
        {
            Spur => Round(20, false, false).ToList(),
            Helical or Herringbone => Round(20, true, false).ToList(),
            WormWheel => Round(30, false, true).ToList(),
            Rack => new[]
            {
                Num("module", "Module", 2, 0.3, 20, 0.05),
                Num("length", "Length", 100, 5, 2000, 1),
                Num("thickness", "Thickness", 8, 1, 500, 0.5),
                Num("back", "Height under the teeth", 8, 1, 500, 0.5),
                Num("pressure", "Pressure angle", 20, 14.5, 30, 0.5, length: false),
                Num("backlash", "Backlash (play)", 0.1, 0, 1, 0.05),
            },
            _ => Array.Empty<RecipeParam>(),
        };

        public static ShapeRecipe New(string type) => Resolve(new ShapeRecipe(type, new Dictionary<string, double>()));

        public static ShapeRecipe Resolve(ShapeRecipe recipe)
        {
            var values = new Dictionary<string, double>();
            foreach (var p in Params(recipe.Type))
            {
                double v = recipe.Values.TryGetValue(p.Key, out var given) && double.IsFinite(given) ? given : p.Spec.Default;
                if (p.Spec.Integer) v = Math.Round(v, MidpointRounding.AwayFromZero);
                values[p.Key] = Math.Clamp(v, p.Spec.Min, p.Spec.Max);
            }
            double Get(string k) => values.TryGetValue(k, out var v) ? v : 0;
            double m = Get("module");
            if (IsRound(recipe.Type))
            {
                int z = (int)Get("teeth");
                double root = GearMath.RootRadius(m, z);
                values["backlash"] = Math.Min(Get("backlash"), m);   // never thinner than a sliver
                values["bore"] = Math.Min(Get("bore"), Math.Max(0, 2 * (root - Math.Max(0.6, m))));
                double hub = Math.Max(Get("hubDiameter"), Get("bore") + 2);
                values["hubDiameter"] = Math.Min(hub, 2 * root);
            }
            else values["backlash"] = Math.Min(Get("backlash"), m);
            return recipe with { Values = values };
        }

        public static ShapeRecipe Set(ShapeRecipe recipe, string key, double value) => Resolve(recipe.With(key, value));

        /// <summary>The helix angle in degrees: the setting for helical gears; for a worm wheel the worm's lead angle (atan starts / q).</summary>
        public static double HelixDegrees(ShapeRecipe r) => r.Type switch
        {
            Helical or Herringbone => r.Get("helix", 20),
            WormWheel => Math.Atan(r.Get("wormStarts", 1) / Math.Max(1, r.Get("wormQuotient", 10))) * 180 / Math.PI,
            _ => 0,
        };

        /// <summary>The turn (radians) of the teeth at height y: helical twists all the way, herringbone up to the middle and back.</summary>
        public static Func<double, double>? Twist(ShapeRecipe r)
        {
            double beta = HelixDegrees(r) * Math.PI / 180;
            if (beta <= 0) return null;
            double rp = GearMath.PitchRadius(r.Get("module", 2), (int)r.Get("teeth", 20));
            double k = (r.Choice("hand") == 1 ? -1 : 1) * Math.Tan(beta) / rp;
            double t = r.Get("thickness", 8);
            if (r.Type == Herringbone) return y => k * (t / 2 - Math.Abs(Math.Clamp(y, 0, t) - t / 2));
            return y => k * Math.Clamp(y, 0, t);
        }

        public static List<Vec3> Build(ShapeRecipe recipe, bool plain = false)
        {
            var r = Resolve(recipe);
            return r.Type == Rack ? BuildRack(r, plain) : BuildRound(r, plain);
        }

        private static List<Vec3> BuildRound(ShapeRecipe r, bool plain)
        {
            double m = r.Get("module"), thick = r.Get("thickness"), bore = r.Get("bore"), hubH = r.Get("hubHeight"), hubD = r.Get("hubDiameter");
            int z = (int)r.Get("teeth");
            var twist = Twist(r);
            // layers up the face: enough for the twist to look smooth, fewer flank points when the gear would get huge
            int flank = (int)r.Get("detail", 8);
            double twistTotal = twist == null ? 0 : Math.Abs(twist(r.Type == Herringbone ? thick / 2 : thick));
            int layers = twist == null ? 0 : Math.Clamp((int)Math.Ceiling(twistTotal / (2 * Math.PI / z) * 6), 2, 40);
            int Columns(int f) => z * (2 * f + 9);
            while (flank > 3 && Columns(flank) * (layers + 2) > 40000) flank--;
            if (layers > 2) layers = Math.Clamp(40000 / Columns(flank) - 2, 2, layers);   // still too many: fewer layers up the face

            double[] angles;
            Func<int, double, double> radius;
            if (plain)
            {
                angles = RadialBody.EvenAngles(48);
                double rp = GearMath.PitchRadius(m, z);
                radius = (_, _) => rp;   // the stand-in: the pitch circle, where two gears touch
                twist = null;
                layers = 0;
            }
            else
            {
                var (a, radii) = GearMath.Outline(m, z, r.Get("pressure"), r.Get("backlash"), flank);
                angles = a;
                radius = (i, _) => radii[i];
            }
            var rows = new List<double>();
            for (int k = 1; k < layers; k++) rows.Add(thick * k / layers);
            if (r.Type == Herringbone && layers > 0) rows.Add(thick / 2);
            var bands = new List<RadialBand> { RadialBand.ByColumn(0, thick, radius, rows.ToArray()) };
            if (hubH > 0) bands.Add(RadialBand.Plain(thick, thick + hubH, (_, _) => hubD / 2));
            var inside = bore > 0 ? RadialBand.Plain(0, thick + hubH, (_, _) => bore / 2) : null;
            return RadialBody.Build(angles, bands, inside, twist);
        }

        /// <summary>A rack: the tooth profile in X/Z pushed up Y by its thickness; cut into upright strips so it needs no clipping.</summary>
        private static List<Vec3> BuildRack(ShapeRecipe r, bool plain)
        {
            double m = r.Get("module"), length = r.Get("length"), thick = r.Get("thickness"), height = r.Get("back");
            int teeth = Math.Max(1, (int)Math.Round(length / (Math.PI * m)));
            var top = plain ? new List<(double X, double Z)> { (0, 0), (teeth * Math.PI * m, 0) } : GearMath.RackProfile(m, teeth, r.Get("pressure"), r.Get("backlash"));
            double back = -1.25 * m - height;
            var tris = new List<Vec3>();
            void Tri(Vec3 a, Vec3 b, Vec3 c)
            {
                tris.Add(a); tris.Add(b); tris.Add(c);
            }
            void Quad(Vec3 a, Vec3 b, Vec3 c, Vec3 d)
            {
                Tri(a, b, c);
                Tri(a, c, d);
            }
            Vec3 P(double x, double y, double zz) => new(x, y, zz);
            for (int i = 0; i + 1 < top.Count; i++)
            {
                var (x0, z0) = top[i];
                var (x1, z1) = top[i + 1];
                if (x1 - x0 > 1e-12)
                {
                    // the strip under this top edge: bottom face (y = 0) and top face (y = thick)
                    Quad(P(x0, 0, back), P(x1, 0, back), P(x1, 0, z1), P(x0, 0, z0));
                    Quad(P(x0, thick, back), P(x0, thick, z0), P(x1, thick, z1), P(x1, thick, back));
                    // the back wall under it
                    Quad(P(x0, 0, back), P(x0, thick, back), P(x1, thick, back), P(x1, 0, back));
                }
                // the toothed front wall along this edge
                Quad(P(x0, 0, z0), P(x1, 0, z1), P(x1, thick, z1), P(x0, thick, z0));
            }
            // the two ends
            var (sx, sz) = top[0];
            var (ex, ez) = top[^1];
            Quad(P(sx, 0, back), P(sx, 0, sz), P(sx, thick, sz), P(sx, thick, back));
            Quad(P(ex, 0, back), P(ex, thick, back), P(ex, thick, ez), P(ex, 0, ez));
            return tris;
        }
    }
}
