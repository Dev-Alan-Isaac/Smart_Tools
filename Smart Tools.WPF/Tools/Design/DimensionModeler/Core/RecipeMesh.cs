using System.Collections.Concurrent;
using Smart_Tools.WPF.Models;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// A generated shape as the modeler uses every shape: polygons inside the unit box -0.5..0.5, scaled by the shape's Size. The
    /// natural size (what Size must be for true millimetres), the plain stand-in shown while editing, and where the generator's own
    /// origin (a gear's axis, a rack's pitch line start) sits in the unit box come with it; the stand-in is placed with the real shape's
    /// box so the two line up. Results are kept by recipe (thread-safe), so asking again is free. Pure: no WPF.
    /// </summary>
    public static class RecipeMesh
    {
        public sealed record Result(IReadOnlyList<IReadOnlyList<Vec3>> Unit, IReadOnlyList<IReadOnlyList<Vec3>> PlainUnit, Vec3 NaturalSize, Vec3 Origin, int Triangles);

        private const int MaxKept = 48;
        private static readonly ConcurrentDictionary<string, Result> Kept = new();

        private static bool IsThread(string type) => ThreadRecipes.Types.Contains(type);

        private static bool IsGear(string type) => GearRecipes.Types.Contains(type);

        public static bool IsKnown(string? type) => type != null && (IsThread(type) || IsGear(type));

        public static IReadOnlyList<RecipeParam> Params(string type) => IsGear(type) ? GearRecipes.Params(type) : ThreadRecipes.Params(type);

        public static ShapeRecipe New(string type) => IsGear(type) ? GearRecipes.New(type) : ThreadRecipes.New(type);

        public static ShapeRecipe Resolve(ShapeRecipe recipe) =>
            IsGear(recipe.Type) ? GearRecipes.Resolve(recipe) : IsThread(recipe.Type) ? ThreadRecipes.Resolve(recipe) : recipe;

        public static ShapeRecipe Set(ShapeRecipe recipe, string key, double value) =>
            IsGear(recipe.Type) ? GearRecipes.Set(recipe, key, value) : ThreadRecipes.Set(recipe, key, value);

        private static List<Vec3> Build(ShapeRecipe recipe, bool plain) =>
            IsGear(recipe.Type) ? GearRecipes.Build(recipe, plain) : ThreadRecipes.Build(recipe, plain);

        /// <summary>True for a generated shape that is cut out of something (a threaded hole).</summary>
        public static bool IsInsideThread(ShapeRecipe? recipe) => recipe?.Type == ThreadRecipes.Hole;

        public static Result Get(ShapeRecipe recipe)
        {
            string key = recipe.Key();
            if (Kept.TryGetValue(key, out var hit)) return hit;
            var real = Build(recipe, plain: false);
            var plain = Build(recipe, plain: true);
            var box = Bounds3.Of(real);
            if (box.IsEmpty) box = new Bounds3(new Vec3(-0.5, -0.5, -0.5), new Vec3(0.5, 0.5, 0.5));
            var size = new Vec3(Math.Max(box.Size.X, 1e-6), Math.Max(box.Size.Y, 1e-6), Math.Max(box.Size.Z, 1e-6));
            var centre = box.Centre;
            var origin = new Vec3(-centre.X / size.X, -centre.Y / size.Y, -centre.Z / size.Z);
            var result = new Result(ToUnit(real, centre, size), ToUnit(plain, centre, size), size, origin, real.Count / 3);
            if (Kept.Count >= MaxKept) Kept.Clear();   // simple bound: a design rarely has more than a few dozen different recipes
            Kept[key] = result;
            return result;
        }

        /// <summary>Where the generator's origin (a gear's axis at its bottom) is in the scene for this shape.</summary>
        public static Vec3 OriginOf(SceneShape shape) =>
            shape.Recipe == null ? shape.Position : shape.Position + Primitives.Matrix(shape) * Get(shape.Recipe).Origin;

        /// <summary>The Position that puts this shape's generator origin at <paramref name="origin"/> (its Size and Rotation as they are).</summary>
        public static Vec3 PositionFor(SceneShape shape, Vec3 origin) =>
            shape.Recipe == null ? origin : origin - Primitives.Matrix(shape) * Get(shape.Recipe).Origin;

        private static IReadOnlyList<IReadOnlyList<Vec3>> ToUnit(List<Vec3> points, Vec3 centre, Vec3 size)
        {
            var polys = new List<IReadOnlyList<Vec3>>(points.Count / 3);
            Vec3 U(Vec3 p) => new((p.X - centre.X) / size.X, (p.Y - centre.Y) / size.Y, (p.Z - centre.Z) / size.Z);
            for (int i = 0; i + 2 < points.Count; i += 3)
                polys.Add(new[] { U(points[i]), U(points[i + 1]), U(points[i + 2]) });
            return polys;
        }
    }
}
