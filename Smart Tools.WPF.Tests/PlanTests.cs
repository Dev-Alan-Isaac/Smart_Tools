using System.IO;
using Smart_Tools.WPF.Controllers;
using Smart_Tools.WPF.Models;
using Xunit;

namespace Smart_Tools.WPF.Tests
{
    public class PlanTests
    {
        private static OutlinePoint P(double x, double z) => new(x, z);

        private static PlanItem Wall(string id, bool closed, params OutlinePoint[] points) => new(id, PlanKind.Wall, points, closed, 200, 2500);

        private static PlanImage Picture() => new(PlanEdit.KeyFor(new byte[] { 1, 2, 3, 4 }), new byte[] { 1, 2, 3, 4 }, 100, 50, 10, -500, -250, 0.5);

        private static Scene With(params PlanItem[] items) => Scene.Empty("House") with { Plan = new PlanDrawing(null, items) };

        [Fact]
        public void Calibrate_scales_picture_and_lines_about_the_first_point()
        {
            var plan = new PlanDrawing(Picture(), new[] { Wall("a", false, P(0, 0), P(100, 0)) });

            var next = PlanEdit.Calibrate(plan, P(0, 0), P(100, 0), 3000);

            Assert.True(next.Image!.Calibrated);
            Assert.Equal(300, next.Image.MmPerPixel, 6);
            Assert.Equal(-15000, next.Image.X, 6);
            Assert.Equal(P(3000, 0), next.Items[0].Points[1]);
            Assert.Equal(200, next.Items[0].Thickness);   // real sizes stay
        }

        [Fact]
        public void A_room_becomes_four_walls_with_filled_corners()
        {
            var scene = With(Wall("r", true, P(0, 0), P(4000, 0), P(4000, 3000), P(0, 3000)));

            var raised = PlanBuild.Raise(scene, "Plan", "Wall", "Floor", replace: false)!;

            Assert.Equal(4, raised.Shapes);
            var bounds = SceneEdit.BoundsOf(raised.Scene, new[] { raised.GroupId });
            Assert.Equal(-100, bounds.Min.X, 3);
            Assert.Equal(4100, bounds.Max.X, 3);
            Assert.Equal(-100, bounds.Min.Z, 3);
            Assert.Equal(3100, bounds.Max.Z, 3);
            Assert.Equal(0, bounds.Min.Y, 3);
            Assert.Equal(2500, bounds.Max.Y, 3);
            // outside minus inside, times the height
            var volume = Csg.Volume(new SceneMeshBuilder().Build(raised.Scene).Single().Triangles);
            Assert.Equal((4200.0 * 3200 - 3800 * 2800) * 2500, volume, 0);
        }

        [Fact]
        public void A_slanted_wall_runs_along_its_line()
        {
            var raised = PlanBuild.Raise(With(Wall("w", false, P(0, 0), P(3000, 4000))), "Plan", "Wall", "Floor", false)!;

            var shape = SceneEdit.All(raised.Scene).OfType<SceneShape>().Single();
            Assert.Equal(5000, shape.Size.X, 6);
            var along = Mat3.FromEuler(shape.Rotation) * new Vec3(1, 0, 0);
            Assert.Equal(0.6, along.X, 6);
            Assert.Equal(0.8, along.Z, 6);
        }

        [Fact]
        public void Floors_become_slabs_and_lines_stay_flat()
        {
            var scene = With(
                new PlanItem("f", PlanKind.Floor, new[] { P(0, 0), P(1000, 0), P(1000, 1000), P(0, 1000) }, true, 150, 100),
                new PlanItem("l", PlanKind.Line, new[] { P(0, 0), P(500, 500) }));

            var raised = PlanBuild.Raise(scene, "Plan", "Wall", "Floor", false)!;

            Assert.Equal(1, raised.Shapes);
            Assert.Equal(1000.0 * 1000 * 100, Csg.Volume(new SceneMeshBuilder().Build(raised.Scene).Single().Triangles), 0);
        }

        [Fact]
        public void Making_the_walls_again_replaces_them_and_keeps_added_holes()
        {
            var first = PlanBuild.Raise(With(Wall("w", false, P(0, 0), P(3000, 0))), "Plan", "Wall", "Floor", false)!;
            var door = new SceneShape("door", "Door", ShapeKind.Box, new Vec3(1000, 1000, 0), new Vec3(900, 2000, 400), Vec3.Zero, IsHole: true);
            var group = (GroupNode)first.Scene.Nodes.Single();
            var edited = first.Scene with
            {
                Nodes = new SceneNode[] { group with { Children = group.Children.Append(door).ToList() } },
                Plan = new PlanDrawing(null, new[] { Wall("w", false, P(0, 0), P(5000, 0)) }),
            };

            var again = PlanBuild.Raise(edited, "Plan", "Wall", "Floor", replace: true)!;

            var made = (GroupNode)again.Scene.Nodes.Single();
            Assert.Equal(first.GroupId, made.Id);
            Assert.Equal(2, made.Children.Count);
            Assert.Contains(made.Children, c => c.Id == "door");
            Assert.Equal(5000, ((SceneShape)made.Children[0]).Size.X, 6);
            Assert.Equal(2, PlanBuild.Raise(edited, "Plan", "Wall", "Floor", replace: false)!.Scene.Nodes.Count);
        }

        [Fact]
        public void A_building_longer_than_ten_metres_keeps_its_size()
        {
            var raised = PlanBuild.Raise(With(Wall("w", false, P(0, 0), P(25000, 0))), "Plan", "Wall", "Floor", false)!;

            Assert.Equal(25000, SceneEdit.All(raised.Scene).OfType<SceneShape>().Single().Size.X, 6);
        }

        [Fact]
        public void The_plan_is_part_of_the_design_file()
        {
            var scene = With(Wall("w", true, P(0, 0), P(100, 0), P(100, 100))) with { };
            scene = scene with { Plan = scene.Plan with { Image = Picture() } };

            Assert.True(SceneJson.TryRead(SceneJson.ToJson(scene), out var read, out var error), error);

            Assert.Equal(scene.Plan.Items, read.Plan.Items);
            Assert.Equal(scene.Plan.Image!.Data, read.Plan.Image!.Data);
            Assert.Equal(10, read.Plan.Image.MmPerPixel);
            Assert.NotEqual(scene, scene with { Plan = PlanDrawing.Empty });   // so undo records plan changes
        }

        [Fact]
        public void Settings_keep_the_picture_in_a_file_of_its_own()
        {
            var folder = Directory.CreateTempSubdirectory("plan-test").FullName;
            try
            {
                var path = Path.Combine(folder, "dimension_modeler.json");
                var settings = new ModelerSettings();
                ModelerSceneStore.Save(settings, Scene.Empty("x") with { Plan = new PlanDrawing(Picture(), Array.Empty<PlanItem>()) });

                DimensionModelerManager.SaveSettings(settings, path);

                Assert.DoesNotContain("\"Data\"", File.ReadAllText(path));
                var loaded = ModelerSceneStore.Load(DimensionModelerManager.LoadSettings(path), "x");
                Assert.Equal(new byte[] { 1, 2, 3, 4 }, loaded.Plan.Image!.Data);
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Fact]
        public void The_drawing_exports_at_true_size_divided_by_the_scale()
        {
            var plan = new PlanDrawing(Picture(), new[] { Wall("w", false, P(0, 0), P(10000, 0)) });

            var svg = PlanSvg.Write(plan, "A <house>", 100, LengthUnit.Millimetres);

            var doc = System.Xml.Linq.XDocument.Parse(svg);
            double view = double.Parse(doc.Root!.Attribute("viewBox")!.Value.Split(' ')[2], System.Globalization.CultureInfo.InvariantCulture);
            double width = double.Parse(doc.Root.Attribute("width")!.Value.Replace("mm", ""), System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(view / 100, width, 2);
            Assert.Contains("data:image/png;base64,", svg);
            Assert.Contains("A &lt;house&gt;", svg);
        }

        [Fact]
        public void Points_snap_to_corners_before_the_grid_and_shift_keeps_them_straight()
        {
            var plan = new PlanDrawing(null, new[] { Wall("w", false, P(103, 7), P(500, 7)) });

            Assert.Equal(P(103, 7), PlanEdit.Snap(plan, P(105, 9), 100, 20));
            Assert.Equal(P(300, 200), PlanEdit.Snap(plan, P(290, 210), 100, 20));
            Assert.Equal(P(900, 7), PlanEdit.Snap(plan, P(890, 90), 100, 20, straightFrom: P(103, 7)));
        }
    }
}
