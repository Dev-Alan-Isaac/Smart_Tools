using System.Diagnostics;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using Xunit;
using Xunit.Abstractions;

namespace Smart_Tools.WPF.Tests
{
    public class RecipeGearTests
    {
        private readonly ITestOutputHelper _out;

        public RecipeGearTests(ITestOutputHelper output) => _out = output;

        private static void AssertClosed(IReadOnlyList<Vec3> pts)
        {
            Assert.True(pts.Count > 0 && pts.Count % 3 == 0);
            var edges = new Dictionary<(Vec3, Vec3), int>();
            for (int i = 0; i < pts.Count; i += 3)
                for (int k = 0; k < 3; k++)
                {
                    var e = (pts[i + k], pts[i + (k + 1) % 3]);
                    edges[e] = edges.GetValueOrDefault(e) + 1;
                }
            foreach (var ((a, b), count) in edges)
            {
                Assert.Equal(1, count);
                Assert.Equal(1, edges.GetValueOrDefault((b, a)));
            }
        }

        private static double Volume(IReadOnlyList<Vec3> pts)
        {
            double v = 0;
            for (int i = 0; i < pts.Count; i += 3) v += Vec3.Dot(pts[i], Vec3.Cross(pts[i + 1], pts[i + 2])) / 6;
            return v;
        }

        private static ShapeRecipe G(string type, params (string Key, double Value)[] set)
        {
            var r = GearRecipes.New(type);
            foreach (var (k, v) in set) r = GearRecipes.Set(r, k, v);
            return r;
        }

        private static SceneShape Shape(ShapeRecipe r, Vec3 rotation = default)
        {
            var shape = new SceneShape(SceneEdit.NewId(), r.Type, ShapeKind.Recipe, Vec3.Zero, RecipeMesh.Get(r).NaturalSize, rotation, Recipe: r);
            return shape with { Position = RecipeMesh.PositionFor(shape, new Vec3(0, 0, 0)) };
        }

        // ---------------- shapes ----------------

        [Theory]
        [InlineData(GearRecipes.Spur, 6)]
        [InlineData(GearRecipes.Spur, 20)]
        [InlineData(GearRecipes.Spur, 120)]
        [InlineData(GearRecipes.Helical, 17)]
        [InlineData(GearRecipes.Herringbone, 24)]
        [InlineData(GearRecipes.WormWheel, 30)]
        public void Every_gear_is_closed_and_sits_between_its_root_and_tip_circles(string type, int teeth)
        {
            var r = G(type, ("teeth", teeth), ("hubHeight", 4), ("hubDiameter", 14));
            var pts = GearRecipes.Build(r);
            AssertClosed(pts);
            double m = r.Get("module"), t = r.Get("thickness");
            double ra = GearMath.TipRadius(m, teeth), rf = GearMath.RootRadius(m, teeth);
            double v = Volume(pts);
            double bore = Math.PI * Math.Pow(r.Get("bore") / 2, 2) * (t + 4);
            double hub = Math.PI * Math.Pow(r.Get("hubDiameter") / 2, 2) * 4 - Math.PI * Math.Pow(r.Get("bore") / 2, 2) * 4;
            Assert.InRange(v, Math.PI * rf * rf * t - bore + hub, Math.PI * ra * ra * t + hub);
            Assert.All(pts.Where(p => p.Y <= t + 1e-9), p => Assert.True(Math.Sqrt(p.X * p.X + p.Z * p.Z) <= ra + 1e-6));
            AssertClosed(GearRecipes.Build(r, plain: true));
        }

        [Fact]
        public void A_spur_gear_has_its_tip_and_root_where_the_standard_says()
        {
            var r = G(GearRecipes.Spur, ("module", 2), ("teeth", 20), ("bore", 0));
            var pts = GearRecipes.Build(r);
            double max = pts.Max(p => Math.Sqrt(p.X * p.X + p.Z * p.Z));
            Assert.Equal(22, max, 6);                                       // m (z + 2) / 2
            Assert.Equal(17.5, GearMath.RootRadius(2, 20), 9);             // m (z - 2.5) / 2
            // 20 teeth: the outline reaches the tip circle 20 times round
            var outline = GearMath.ToothOutline(2, 20, 20, 0.1, 8);
            Assert.Contains(outline, p => Math.Abs(p.Radius - 22) < 1e-9);
            Assert.True(outline.Zip(outline.Skip(1)).All(x => x.Second.Angle > x.First.Angle));
        }

        [Fact]
        public void Helical_teeth_turn_by_thickness_times_tan_helix_over_pitch_radius_and_herringbone_comes_back()
        {
            var helical = G(GearRecipes.Helical, ("module", 2), ("teeth", 20), ("thickness", 10), ("helix", 30));
            var twist = GearRecipes.Twist(helical)!;
            Assert.Equal(10 * Math.Tan(Math.PI / 6) / 20, twist(10), 9);
            Assert.Equal(-twist(10), GearRecipes.Twist(GearRecipes.Set(helical, "hand", 1))!(10), 9);

            var herring = G(GearRecipes.Herringbone, ("thickness", 10), ("helix", 30));
            var t2 = GearRecipes.Twist(herring)!;
            Assert.Equal(0, t2(0), 9);
            Assert.Equal(0, t2(10), 9);
            Assert.True(t2(5) > 0);
        }

        [Fact]
        public void A_rack_is_closed_and_its_teeth_are_one_pitch_apart()
        {
            var r = G(GearRecipes.Rack, ("module", 1.5), ("length", 60));
            var pts = GearRecipes.Build(r);
            AssertClosed(pts);
            Assert.True(Volume(pts) > 0);
            var profile = GearMath.RackProfile(1.5, 13, 20, 0.1);
            var tips = profile.Where(p => Math.Abs(p.Z - 1.5) < 1e-9).Select(p => p.X).ToList();
            Assert.Equal(Math.PI * 1.5, tips[2] - tips[0], 9);   // two points per tip flat: every second one is a pitch further
        }

        [Fact]
        public void Settings_follow_the_rules()
        {
            var r = GearRecipes.Resolve(new ShapeRecipe(GearRecipes.Spur, new Dictionary<string, double>
            {
                ["module"] = 1, ["teeth"] = 12.4, ["bore"] = 500, ["backlash"] = 9, ["hubDiameter"] = 2, ["hubHeight"] = 3,
            }));
            Assert.Equal(12, r.Get("teeth"));
            Assert.True(r.Get("bore") < 2 * GearMath.RootRadius(1, 12));
            Assert.True(r.Get("backlash") <= 1);
            Assert.True(r.Get("hubDiameter") >= r.Get("bore") + 2 - 1e-9);
        }

        [Fact]
        public void A_big_helical_gear_stays_reasonable_and_quick()
        {
            var r = G(GearRecipes.Helical, ("teeth", 200), ("thickness", 30), ("helix", 45));
            var sw = Stopwatch.StartNew();
            var pts = GearRecipes.Build(r);
            _out.WriteLine($"200-tooth helical gear: {pts.Count / 3} triangles in {sw.ElapsedMilliseconds} ms");
            Assert.True(pts.Count / 3 < 120000);
            AssertClosed(pts);
        }

        // ---------------- pairs ----------------

        /// <summary>How deep (mm) any point of the partner's outline goes into the gear's teeth (0 = it never does).</summary>
        private static double Intrusion(SceneShape gear, IEnumerable<Vec3> worldPoints)
        {
            var r = gear.Recipe!;
            double m = r.Get("module");
            int z = (int)r.Get("teeth");
            var origin = RecipeMesh.OriginOf(gear);
            var back = Mat3.FromEuler(gear.Rotation).Transpose;
            double worst = 0;
            foreach (var w in worldPoints)
            {
                var local = back * (w - origin);
                double rr = Math.Sqrt(local.X * local.X + local.Z * local.Z);
                if (rr > GearMath.TipRadius(m, z)) continue;
                double angle = Math.Atan2(-local.Z, local.X);
                double edge = GearMath.RadiusAt(m, z, r.Get("pressure"), r.Get("backlash"), (int)r.Get("detail"), angle);
                worst = Math.Max(worst, edge - rr);
            }
            return worst;
        }

        private static IEnumerable<Vec3> GearOutlineWorld(SceneShape gear)
        {
            var r = gear.Recipe!;
            var (angles, radii) = GearMath.Outline(r.Get("module"), (int)r.Get("teeth"), r.Get("pressure"), r.Get("backlash"), 24);
            var origin = RecipeMesh.OriginOf(gear);
            var turn = Mat3.FromEuler(gear.Rotation);
            for (int i = 0; i < angles.Length; i++)
                yield return origin + turn * new Vec3(radii[i] * Math.Cos(angles[i]), 0, -radii[i] * Math.Sin(angles[i]));
        }

        [Theory]
        [InlineData(20, 20, 0)]
        [InlineData(20, 13, 0)]
        [InlineData(15, 32, 0)]
        [InlineData(17, 24, 37)]
        public void A_matching_gear_meshes_without_teeth_going_into_each_other(int z1, int z2, double turnDeg)
        {
            var first = Shape(G(GearRecipes.Spur, ("teeth", z1)), new Vec3(0, turnDeg, 0));
            var second = RecipePairs.Gear(first, z2, "g2")!;
            var a = RecipeMesh.OriginOf(second) - RecipeMesh.OriginOf(first);
            Assert.Equal(GearMath.CentreDistance(2, z1, z2), a.Length, 6);
            Assert.True(Intrusion(first, GearOutlineWorld(second)) < 0.05, "the new gear's teeth cut into the first one");

            // the check can fail: the same gear turned by half a tooth more runs tooth into tooth
            var wrong = second with { Rotation = (Mat3.FromEuler(second.Rotation) * Mat3.RotationY(180.0 / z2)).ToEuler() };
            Assert.True(Intrusion(first, GearOutlineWorld(wrong)) > 0.5);
        }

        [Fact]
        public void A_matching_helical_gear_has_the_other_hand()
        {
            var first = Shape(G(GearRecipes.Helical, ("teeth", 18)));
            var second = RecipePairs.Gear(first, 30, "g2")!;
            Assert.Equal(1, second.Recipe!.Choice("hand"));
        }

        [Theory]
        [InlineData(20)]
        [InlineData(21)]
        [InlineData(22)]
        [InlineData(23)]
        public void A_matching_rack_has_a_tooth_in_the_gears_gap(int teeth)
        {
            var gear = Shape(G(GearRecipes.Spur, ("teeth", teeth), ("module", 2)));
            var rack = RecipePairs.Rack(gear, 120, "rack")!;
            var r = rack.Recipe!;
            int n = Math.Max(1, (int)Math.Round(r.Get("length") / (Math.PI * 2)));
            var origin = RecipeMesh.OriginOf(rack);
            var pts = GearMath.RackProfile(2, n, 20, r.Get("backlash")).Select(p => origin + new Vec3(p.X, 0, p.Z)).ToList();
            Assert.True(Intrusion(gear, pts) < 0.05, "the rack's teeth cut into the gear");
            Assert.True(Intrusion(gear, pts.Select(p => p + new Vec3(Math.PI, 0, 0))) > 0.5);   // half a pitch off would clash
        }

        [Fact]
        public void A_worm_wheel_sits_across_the_worm_at_the_meshing_distance()
        {
            var wormRecipe = ThreadRecipes.New(ThreadRecipes.Worm);
            var worm = new SceneShape(SceneEdit.NewId(), "worm", ShapeKind.Recipe, Vec3.Zero, RecipeMesh.Get(wormRecipe).NaturalSize, Vec3.Zero, Recipe: wormRecipe);
            worm = worm with { Position = RecipeMesh.PositionFor(worm, Vec3.Zero) };
            var wheel = RecipePairs.Wheel(worm, 30, "wheel")!;
            var wheelAxis = Mat3.FromEuler(wheel.Rotation) * new Vec3(0, 1, 0);
            Assert.Equal(0, Vec3.Dot(wheelAxis, new Vec3(0, 1, 0)), 6);   // across the worm (its axis is Y)
            double m = wormRecipe.Get("module"), q = wormRecipe.Get("quotient");
            var middle = RecipeMesh.OriginOf(wheel) + wheelAxis * (wheel.Recipe!.Get("thickness") / 2);
            var wormMiddle = new Vec3(0, wormRecipe.Get("length") / 2, 0);
            Assert.Equal(m * (q + 30) / 2, (middle - wormMiddle).Length, 6);
            Assert.Equal(Math.Atan(1 / q) * 180 / Math.PI, GearRecipes.HelixDegrees(wheel.Recipe!), 6);
            AssertClosed(GearRecipes.Build(wheel.Recipe!));
        }

        [Fact]
        public void A_gear_survives_saving()
        {
            var gear = Shape(G(GearRecipes.Herringbone, ("teeth", 31), ("helix", 25)));
            var scene = Scene.Empty("t") with { Nodes = new SceneNode[] { gear } };
            Assert.True(SceneJson.TryRead(SceneJson.ToJson(scene), out var back, out _));
            Assert.Equal(gear.Recipe, Assert.IsType<SceneShape>(back.Nodes[0]).Recipe);
        }
    }
}
