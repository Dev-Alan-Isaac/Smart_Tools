using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    public class RecipeDrawnProfileTests
    {
        private static List<ProfilePoint> P(params double[] uh) =>
            Enumerable.Range(0, uh.Length / 2).Select(i => new ProfilePoint(uh[2 * i], uh[2 * i + 1])).ToList();

        // a lopsided saw tooth: slow rise, sharp drop, raised a little and not reaching 1 (Normalize fixes both)
        private static readonly List<ProfilePoint> Saw = P(0, 0.2, 0.7, 0.8, 0.75, 0.2, 1, 0.2);

        [Fact]
        public void The_check_accepts_a_good_tooth_and_names_what_is_wrong_with_a_bad_one()
        {
            Assert.Equal(ThreadProfile.DrawnProblem.None, ThreadProfile.CheckDrawn(Saw));
            Assert.Equal(ThreadProfile.DrawnProblem.TooFewPoints, ThreadProfile.CheckDrawn(P(0, 0, 1, 0)));
            Assert.Equal(ThreadProfile.DrawnProblem.NotLeftToRight, ThreadProfile.CheckDrawn(P(0, 0, 0.6, 1, 0.4, 0.5, 1, 0)));   // goes back
            Assert.Equal(ThreadProfile.DrawnProblem.NotLeftToRight, ThreadProfile.CheckDrawn(P(0.1, 0, 0.5, 1, 1, 0)));        // not from 0
            Assert.Equal(ThreadProfile.DrawnProblem.EndsDiffer, ThreadProfile.CheckDrawn(P(0, 0, 0.5, 1, 1, 0.3)));
            Assert.Equal(ThreadProfile.DrawnProblem.Flat, ThreadProfile.CheckDrawn(P(0, 0.5, 0.5, 0.51, 1, 0.5)));
            var many = Enumerable.Range(0, ThreadProfile.MaxDrawnPoints + 1).Select(i => new ProfilePoint(i / (double)ThreadProfile.MaxDrawnPoints, i % 2)).ToList();
            Assert.Equal(ThreadProfile.DrawnProblem.TooManyPoints, ThreadProfile.CheckDrawn(many));
        }

        [Fact]
        public void A_drawn_tooth_is_stretched_to_run_from_root_to_crest()
        {
            var n = ThreadProfile.Normalize(Saw);
            Assert.Equal(0, n.Min(p => p.H), 9);
            Assert.Equal(1, n.Max(p => p.H), 9);
            Assert.Equal(Saw.Select(p => p.U), n.Select(p => p.U));
        }

        [Fact]
        public void A_screw_with_a_drawn_profile_follows_it_and_is_closed()
        {
            var r = ThreadRecipes.New(ThreadRecipes.Rod) with { Profile = Saw };
            r = ThreadRecipes.Set(r, "profile", ThreadProfile.Drawn);
            Assert.Equal(ThreadProfile.Drawn, r.Choice("profile"));
            var t = ThreadRecipes.Spec(r, inside: false);
            Assert.Equal(1, t.Profile.HeightAt(0.7), 9);     // the crest is where it was drawn
            Assert.Equal(0, t.Profile.HeightAt(0.9), 9);
            Assert.True(t.Profile.HeightAt(0.35) is > 0.4 and < 0.6);   // halfway up the slow rise

            var pts = ThreadRecipes.Build(ThreadRecipes.Set(r, "chamfer", 0));
            var edges = new Dictionary<(Vec3, Vec3), int>();
            for (int i = 0; i < pts.Count; i += 3)
                for (int k = 0; k < 3; k++)
                {
                    var e = (pts[i + k], pts[i + (k + 1) % 3]);
                    edges[e] = edges.GetValueOrDefault(e) + 1;
                }
            Assert.All(edges, e => Assert.Equal(1, edges.GetValueOrDefault((e.Key.Item2, e.Key.Item1))));
        }

        [Fact]
        public void Changing_the_depth_keeps_a_drawn_tooth_but_typing_flank_numbers_leaves_it()
        {
            var r = ThreadRecipes.Set(ThreadRecipes.New(ThreadRecipes.Screw) with { Profile = Saw }, "profile", ThreadProfile.Drawn);
            r = ThreadRecipes.Set(r, "depth", 0.4);
            Assert.Equal(ThreadProfile.Drawn, r.Choice("profile"));
            Assert.Equal(0.4, ThreadRecipes.Spec(r, false).Profile.DepthOfPitch, 9);
            Assert.Equal(ThreadProfile.Numbers, ThreadRecipes.Set(r, "flankUp", 10).Choice("profile"));
        }

        [Fact]
        public void Drawn_without_a_usable_tooth_falls_back_to_the_numbers()
        {
            var none = ThreadRecipes.Set(ThreadRecipes.New(ThreadRecipes.Rod), "profile", ThreadProfile.Drawn);
            Assert.Equal(ThreadProfile.Numbers, none.Choice("profile"));
            var broken = ThreadRecipes.Resolve(ThreadRecipes.New(ThreadRecipes.Rod).With("profile", ThreadProfile.Drawn) with { Profile = P(0, 0, 0.5, 1, 1, 0.7) });
            Assert.Equal(ThreadProfile.Numbers, broken.Choice("profile"));
            Assert.Null(broken.Profile);
        }

        [Fact]
        public void A_drawn_tooth_survives_saving_and_my_profiles_pack_and_unpack()
        {
            var r = ThreadRecipes.Set(ThreadRecipes.New(ThreadRecipes.Rod) with { Profile = Saw }, "profile", ThreadProfile.Drawn);
            var shape = new SceneShape(SceneEdit.NewId(), "rod", ShapeKind.Recipe, new Vec3(0, 25, 0), RecipeMesh.Get(r).NaturalSize, Vec3.Zero, Recipe: r);
            var scene = Scene.Empty("t") with { Nodes = new SceneNode[] { shape } };
            Assert.True(SceneJson.TryRead(SceneJson.ToJson(scene), out var back, out _));
            var read = Assert.IsType<SceneShape>(back.Nodes[0]).Recipe!;
            Assert.Equal(ThreadProfile.Drawn, read.Choice("profile"));
            Assert.Equal(r, read);

            var unpacked = ThreadProfile.Unpack(ThreadProfile.Pack(Saw))!;
            Assert.Equal(ThreadProfile.Normalize(Saw), unpacked);
            Assert.Null(ThreadProfile.Unpack(new[] { 0.0, 0, 0.5 }));                 // odd count
            Assert.Null(ThreadProfile.Unpack(new[] { 0.0, 0, 0.5, 1, 0.3, 0, 1, 0 })); // goes back
        }

        [Fact]
        public void A_matching_nut_can_carry_the_same_drawn_tooth()
        {
            var screw = ThreadRecipes.Set(ThreadRecipes.New(ThreadRecipes.Screw) with { Profile = Saw }, "profile", ThreadProfile.Drawn);
            var nut = ThreadRecipes.Resolve(ThreadRecipes.New(ThreadRecipes.Nut).With("profile", ThreadProfile.Drawn) with { Profile = screw.Profile });
            var a = ThreadRecipes.Spec(screw, inside: false);
            var b = ThreadRecipes.Spec(nut, inside: true);
            foreach (double u in new[] { 0.1, 0.5, 0.72, 0.95 })
                Assert.Equal(a.Profile.HeightAt(u), b.Profile.HeightAt(u), 9);
        }
    }
}
