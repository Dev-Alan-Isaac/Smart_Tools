using Smart_Tools.WPF.Models;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// Parts that mesh with a picked one, already in place: a second gear at the right distance and turned so a tooth sits in the
    /// first gear's gap (opposite hand for helical and herringbone), a rack under a spur gear with a tooth in the gear's gap, and a
    /// worm wheel across a worm. Works in the picked part's own frame, so a turned part gets a turned partner. Pure: no WPF.
    /// </summary>
    public static class RecipePairs
    {
        private static Mat3 Turn(SceneShape s) => Mat3.FromEuler(s.Rotation);

        private static SceneShape Place(string name, ShapeRecipe recipe, Vec3 rotation, Vec3 origin)
        {
            var shape = new SceneShape("", name, ShapeKind.Recipe, Vec3.Zero, RecipeMesh.Get(recipe).NaturalSize, rotation, Recipe: recipe);
            return shape with { Position = RecipeMesh.PositionFor(shape, origin) };
        }

        /// <summary>A gear of <paramref name="teeth"/> meshing with <paramref name="gear"/> on its own +X side; null for anything but a spur, helical or herringbone gear.</summary>
        public static SceneShape? Gear(SceneShape gear, int teeth, string name)
        {
            if (gear.Recipe is not { } r || r.Type is not (GearRecipes.Spur or GearRecipes.Helical or GearRecipes.Herringbone)) return null;
            var made = GearRecipes.Resolve(r.With("teeth", teeth).With("hand", 1 - r.Choice("hand")));
            double a = GearMath.CentreDistance(r.Get("module"), (int)r.Get("teeth"), (int)made.Get("teeth"));
            var turn = Turn(gear);
            var rotation = (turn * Mat3.RotationY(GearMath.MatingTurn((int)made.Get("teeth")) * 180 / Math.PI)).ToEuler();
            return Place(name, made, rotation, RecipeMesh.OriginOf(gear) + turn * new Vec3(a, 0, 0));
        }

        /// <summary>
        /// A rack under a spur gear (on the gear's own -Z side, teeth towards it), about as long as <paramref name="length"/>, centred on
        /// the gear and shifted so that one of its teeth sits in the gear's gap. Null for anything but a spur gear.
        /// </summary>
        public static SceneShape? Rack(SceneShape gear, double length, string name)
        {
            if (gear.Recipe is not { Type: GearRecipes.Spur } r) return null;
            double m = r.Get("module");
            int z = (int)r.Get("teeth");
            var made = GearRecipes.Resolve(new ShapeRecipe(GearRecipes.Rack, new Dictionary<string, double>
            {
                ["module"] = m, ["length"] = length, ["thickness"] = r.Get("thickness"), ["pressure"] = r.Get("pressure"), ["backlash"] = r.Get("backlash"),
            }));
            double p = Math.PI * m;
            int rackTeeth = Math.Max(1, (int)Math.Round(made.Get("length") / p));
            // the gear's nearest gap before the contact point (angle pi/2, its -Z side) lies u pitches to +X of it
            double u = z / 4.0 - Math.Floor(z / 4.0);
            double phase = (u - 0.5) * p;
            double start = phase + p * Math.Round((-rackTeeth * p / 2 - phase) / p);
            var turn = Turn(gear);
            return Place(name, made, gear.Rotation, RecipeMesh.OriginOf(gear) + turn * new Vec3(start, 0, -GearMath.PitchRadius(m, z)));
        }

        /// <summary>The worm wheel for a worm: same module, lead angle and hand, its axis across the worm's, at the meshing distance.</summary>
        public static SceneShape? Wheel(SceneShape worm, int teeth, string name)
        {
            if (worm.Recipe is not { Type: ThreadRecipes.Worm } w) return null;
            double m = w.Get("module"), q = w.Get("quotient");
            var made = GearRecipes.Resolve(new ShapeRecipe(GearRecipes.WormWheel, new Dictionary<string, double>
            {
                ["module"] = m, ["teeth"] = teeth, ["pressure"] = w.Get("pressure"), ["wormStarts"] = w.Get("starts"), ["wormQuotient"] = q,
                ["hand"] = w.Choice("hand"), ["thickness"] = Math.Round(m * q * 0.7 * 2) / 2,
            }));
            double a = (m * q + m * made.Get("teeth")) / 2;
            var turn = Turn(worm);
            var wheelTurn = turn * Mat3.RotationZ(-90);   // the wheel's axis (its own Y) along the worm's own X
            var wormMiddle = RecipeMesh.OriginOf(worm) + turn * new Vec3(0, w.Get("length") / 2, 0);
            var wheelMiddle = wormMiddle + turn * new Vec3(0, 0, a);
            var origin = wheelMiddle - wheelTurn * new Vec3(0, made.Get("thickness") / 2, 0);
            return Place(name, made, wheelTurn.ToEuler(), origin);
        }
    }
}
