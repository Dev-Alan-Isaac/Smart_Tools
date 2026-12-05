using System.Diagnostics;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using Xunit;
using Xunit.Abstractions;

namespace Smart_Tools.WPF.Tests
{
    public class RecipeThreadTests
    {
        private readonly ITestOutputHelper _out;

        public RecipeThreadTests(ITestOutputHelper output) => _out = output;

        // ---------------- helpers ----------------

        /// <summary>Every edge a->b has exactly one b->a: closed and consistently wound.</summary>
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

        private static double PolygonArea(int n, double r) => n / 2.0 * r * r * Math.Sin(2 * Math.PI / n);

        private static ShapeRecipe R(string type, params (string Key, double Value)[] set)
        {
            var r = ThreadRecipes.New(type);
            foreach (var (k, v) in set) r = ThreadRecipes.Set(r, k, v);
            return r;
        }

        // ---------------- the radial surface ----------------

        [Fact]
        public void A_plain_band_is_a_closed_cylinder_of_the_exact_polygon_volume()
        {
            var pts = RadialBody.Build(48, new[] { RadialBand.Plain(0, 20, (_, _) => 5) });
            AssertClosed(pts);
            Assert.Equal(PolygonArea(48, 5) * 20, Volume(pts), 6);
        }

        [Fact]
        public void A_stepped_body_and_a_ring_with_a_bore_are_closed()
        {
            var stepped = RadialBody.Build(36, new[] { RadialBand.Plain(0, 10, (_, _) => 3), RadialBand.Plain(10, 14, (_, _) => 6) });
            AssertClosed(stepped);
            Assert.Equal(PolygonArea(36, 3) * 10 + PolygonArea(36, 6) * 4, Volume(stepped), 6);

            var ring = RadialBody.Build(36, new[] { RadialBand.Plain(0, 5, (_, _) => 8) }, RadialBand.Plain(0, 5, (_, _) => 3));
            AssertClosed(ring);
            Assert.Equal((PolygonArea(36, 8) - PolygonArea(36, 3)) * 5, Volume(ring), 6);
        }

        // ---------------- threads ----------------

        [Theory]
        [InlineData(1, 0)]
        [InlineData(2, 0)]
        [InlineData(3, 1)]
        public void A_threaded_rod_is_closed_and_lies_between_its_root_and_crest_cylinders(int starts, int hand)
        {
            var r = R(ThreadRecipes.Rod, ("starts", starts), ("hand", hand), ("chamfer", 0), ("length", 20));
            var pts = ThreadRecipes.Build(r);
            AssertClosed(pts);
            var t = ThreadRecipes.Spec(r, inside: false);
            double v = Volume(pts);
            Assert.InRange(v, Math.PI * t.MinorRadius * t.MinorRadius * 20 * 0.98, Math.PI * t.MajorRadius * t.MajorRadius * 20);
            Assert.All(pts, p => Assert.InRange(Math.Sqrt(p.X * p.X + p.Z * p.Z), 0, t.MajorRadius + 1e-6));
        }

        [Fact]
        public void The_thread_repeats_every_pitch_and_a_two_start_thread_every_half_turn()
        {
            var t = ThreadRecipes.Spec(R(ThreadRecipes.Rod, ("starts", 2)), inside: false);
            foreach (double y in new[] { 0.1, 0.37, 0.9 })
            {
                Assert.Equal(t.Radius(0.3, y, 10), t.Radius(0.3, y + t.Pitch, 10), 9);
                Assert.Equal(t.Radius(0, y, 10), t.Radius(Math.PI, y + t.Pitch, 10), 9);   // half a turn = one pitch further up
            }
            Assert.Equal(2 * t.Pitch, t.Lead, 9);
        }

        [Fact]
        public void An_M8_has_the_standard_pitch_and_iso_depth()
        {
            var t = ThreadRecipes.Spec(R(ThreadRecipes.Rod, ("size", IsoMetric.IndexOf("M8"))), inside: false);
            Assert.Equal(1.25, t.Pitch, 9);
            Assert.Equal(8 - 2 * 0.5413 * 1.25, 2 * t.MinorRadius, 6);
            Assert.Equal(1, t.Profile.HeightAt(0.5), 6);   // the crest is in the middle of the pitch
            Assert.Equal(0, t.Profile.HeightAt(0), 6);
        }

        [Theory]
        [InlineData(ThreadRecipes.HeadHex)]
        [InlineData(ThreadRecipes.HeadCap)]
        [InlineData(ThreadRecipes.HeadFlat)]
        [InlineData(ThreadRecipes.HeadPan)]
        [InlineData(ThreadRecipes.HeadNone)]
        public void Every_screw_head_makes_a_closed_screw(int head)
        {
            var r = R(ThreadRecipes.Screw, ("head", head), ("threadLength", 18));
            var pts = ThreadRecipes.Build(r);
            AssertClosed(pts);
            Assert.True(Volume(pts) > 0);
            AssertClosed(ThreadRecipes.Build(r, plain: true));
        }

        [Fact]
        public void A_nut_is_closed_and_its_thread_clears_the_screw()
        {
            var nut = R(ThreadRecipes.Nut, ("clearance", 0.3));
            var pts = ThreadRecipes.Build(nut);
            AssertClosed(pts);
            var inner = ThreadRecipes.Spec(nut, inside: true);
            var screw = ThreadRecipes.Spec(R(ThreadRecipes.Screw), inside: false);
            Assert.Equal(screw.MajorRadius + 0.3, inner.MajorRadius, 9);
            Assert.Equal(screw.MinorRadius + 0.3, inner.MinorRadius, 9);
            Assert.All(pts, p => Assert.True(Math.Sqrt(p.X * p.X + p.Z * p.Z) >= inner.MinorRadius - 1e-6));
            double hex = 3 * Math.Sqrt(3) / 2 * Math.Pow(nut.Get("width") / Math.Sqrt(3), 2) * nut.Get("height");
            Assert.InRange(Volume(pts), hex * 0.3, hex);
        }

        [Fact]
        public void A_worm_is_closed_with_its_bore_and_its_size_comes_from_the_module()
        {
            var r = R(ThreadRecipes.Worm, ("module", 2), ("quotient", 10), ("bore", 6));
            var pts = ThreadRecipes.Build(r);
            AssertClosed(pts);
            var t = ThreadRecipes.WormSpec(r);
            Assert.Equal(2 * 12, t.Major, 9);
            Assert.Equal(Math.PI * 2, t.Pitch, 9);
            Assert.Equal(2.25 * 2, t.Depth, 6);
        }

        [Fact]
        public void Picking_sizes_and_profiles_fills_the_numbers_and_typing_numbers_makes_them_custom()
        {
            var r = R(ThreadRecipes.Screw, ("size", IsoMetric.IndexOf("M5")));
            Assert.Equal(0.8, r.Get("pitch"), 9);
            Assert.Equal(8, r.Get("headSize"), 9);
            r = ThreadRecipes.Set(r, "pitch", 1.1);
            Assert.Equal(IsoMetric.Custom, r.Choice("size"));
            r = ThreadRecipes.Set(r, "profile", ThreadProfile.Acme);
            Assert.Equal(14.5, r.Get("flankDown"), 9);
            r = ThreadRecipes.Set(r, "flankUp", 5);
            Assert.Equal(ThreadProfile.Numbers, r.Choice("profile"));
        }

        [Fact]
        public void Settings_are_kept_in_range_and_follow_the_rules_between_them()
        {
            var r = ThreadRecipes.Resolve(new ShapeRecipe(ThreadRecipes.Screw, new Dictionary<string, double>
            {
                ["pitch"] = 0.2, ["length"] = 2000, ["threadLength"] = 5000, ["headSize"] = 1, ["starts"] = 2.6, ["diameter"] = double.NaN,
            }));
            Assert.Equal(200, r.Get("length"), 9);                 // 1000 turns at most
            Assert.Equal(200, r.Get("threadLength"), 9);           // never longer than the screw
            Assert.Equal(3, r.Get("starts"), 9);
            Assert.True(r.Get("headSize") > r.Get("diameter"));    // the head is wider than the thread
            Assert.Equal(8, r.Get("diameter"), 9);                 // a broken number goes back to the default
        }

        [Fact]
        public void A_bad_drawn_or_numbers_profile_still_gives_a_valid_tooth()
        {
            var p = ThreadProfile.FromNumbers(1.5, 0.9, 60, 60);   // far too wide for one pitch
            Assert.True(p.Points.All(q => q.U >= 0 && q.U <= 1));
            Assert.True(p.Points.Zip(p.Points.Skip(1)).All(x => x.Second.U > x.First.U));
            Assert.Equal(0, p.Points[0].H);
            Assert.Equal(0, p.Points[^1].H);
        }

        // ---------------- in the scene ----------------

        private static SceneShape Shape(ShapeRecipe r, bool hole = false)
        {
            var mesh = RecipeMesh.Get(r);
            return SceneEdit.Sanitize(new SceneShape(SceneEdit.NewId(), r.Type, ShapeKind.Recipe, new Vec3(0, mesh.NaturalSize.Y / 2, 0), mesh.NaturalSize, Vec3.Zero,
                IsHole: hole, Recipe: r));
        }

        [Fact]
        public void At_its_natural_size_a_generated_shape_is_true_millimetres()
        {
            var r = R(ThreadRecipes.Rod, ("length", 30), ("chamfer", 0));
            var b = Primitives.Bounds(Shape(r), null);
            Assert.Equal(30, b.Size.Y, 6);
            Assert.InRange(b.Size.X, 7.9, 8.0001);
        }

        [Fact]
        public void A_recipe_survives_saving_and_an_unknown_one_becomes_a_box()
        {
            var screw = Shape(R(ThreadRecipes.Screw, ("size", IsoMetric.IndexOf("M6")), ("hand", 1)));
            var scene = Scene.Empty("t") with { Nodes = new SceneNode[] { screw } };
            Assert.True(SceneJson.TryRead(SceneJson.ToJson(scene), out var back, out _));
            var read = Assert.IsType<SceneShape>(back.Nodes[0]);
            Assert.Equal(ShapeKind.Recipe, read.Kind);
            Assert.Equal(screw.Recipe, read.Recipe);

            string odd = SceneJson.ToJson(scene).Replace("\"Type\": \"screw\"", "\"Type\": \"spaceship\"");
            Assert.True(SceneJson.TryRead(odd, out var oddScene, out _));
            Assert.Equal(ShapeKind.Box, Assert.IsType<SceneShape>(oddScene.Nodes[0]).Kind);
        }

        [Fact]
        public void A_threaded_hole_in_a_group_is_plain_while_editing_and_real_for_export()
        {
            var hole = Shape(R(ThreadRecipes.Hole, ("length", 20)), hole: true);
            var block = new SceneShape(SceneEdit.NewId(), "block", ShapeKind.Box, new Vec3(0, 7.5, 0), new Vec3(30, 15, 30), Vec3.Zero);
            var scene = Scene.Empty("t") with { Nodes = new SceneNode[] { new GroupNode(SceneEdit.NewId(), "g", new SceneNode[] { block, hole }) } };

            var sw = Stopwatch.StartNew();
            var plain = new SceneMeshBuilder().Build(scene, realThreads: false).Single();
            long plainMs = sw.ElapsedMilliseconds;
            sw.Restart();
            var real = new SceneMeshBuilder().Build(scene, realThreads: true).Single();
            long realMs = sw.ElapsedMilliseconds;
            _out.WriteLine($"M8 hole in a block: plain {plainMs} ms ({plain.Triangles.Count} triangles), real {realMs} ms ({real.Triangles.Count} triangles)");
            Assert.True(real.Triangles.Count > plain.Triangles.Count * 5);

            // the block keeps more than with a hole at the outside diameter and less than with one at the root: a thread is left inside
            var t = ThreadRecipes.Spec(hole.Recipe!, inside: true);
            double left = Volume(real.Triangles.SelectMany(x => new[] { x.Triangle.A, x.Triangle.B, x.Triangle.C }).ToList());
            double box = 30 * 15 * 30;
            Assert.InRange(left, box - Math.PI * t.MajorRadius * t.MajorRadius * 15, box - Math.PI * t.MinorRadius * t.MinorRadius * 15);
        }

        [Fact]
        public void A_screw_builds_quickly()
        {
            var r = R(ThreadRecipes.Screw, ("length", 30), ("threadLength", 30));
            ThreadRecipes.Build(r);   // warm up
            var sw = Stopwatch.StartNew();
            var pts = ThreadRecipes.Build(r);
            _out.WriteLine($"M8 x 30 screw: {pts.Count / 3} triangles in {sw.ElapsedMilliseconds} ms");
            Assert.True(sw.ElapsedMilliseconds < 1000);
        }
    }
}
