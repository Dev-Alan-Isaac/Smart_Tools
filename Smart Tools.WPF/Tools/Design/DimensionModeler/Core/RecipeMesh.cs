using System.Collections.Concurrent;
using Smart_Tools.WPF.Models;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// A generated shape as the modeler uses every shape: polygons inside the unit box -0.5..0.5, scaled by the shape's Size. The
    /// natural size (what Size must be for true millimetres) and the plain stand-in shown while editing come with it; the stand-in is
    /// placed with the real shape's box so the two line up. Results are kept by recipe (thread-safe), so asking again is free.
    /// Pure: no WPF.
    /// </summary>
    public static class RecipeMesh
    {
        public sealed record Result(IReadOnlyList<IReadOnlyList<Vec3>> Unit, IReadOnlyList<IReadOnlyList<Vec3>> PlainUnit, Vec3 NaturalSize, int Triangles);

        private const int MaxKept = 48;
        private static readonly ConcurrentDictionary<string, Result> Kept = new();

        /// <summary>The generators by recipe type.</summary>
        public static bool IsKnown(string? type) => type != null && ThreadRecipes.Types.Contains(type);

        public static IReadOnlyList<RecipeParam> Params(string type) => ThreadRecipes.Params(type);

        public static ShapeRecipe New(string type) => ThreadRecipes.New(type);

        public static ShapeRecipe Resolve(ShapeRecipe recipe) => IsKnown(recipe.Type) ? ThreadRecipes.Resolve(recipe) : recipe;

        public static ShapeRecipe Set(ShapeRecipe recipe, string key, double value) => ThreadRecipes.Set(recipe, key, value);

        /// <summary>True for a generated shape that is cut out of something (a threaded hole, a nut's inside counts as its own).</summary>
        public static bool IsInsideThread(ShapeRecipe? recipe) => recipe?.Type == ThreadRecipes.Hole;

        public static Result Get(ShapeRecipe recipe)
        {
            string key = recipe.Key();
            if (Kept.TryGetValue(key, out var hit)) return hit;
            var real = ThreadRecipes.Build(recipe);
            var plain = ThreadRecipes.Build(recipe, plain: true);
            var box = Bounds3.Of(real);
            if (box.IsEmpty) box = new Bounds3(new Vec3(-0.5, -0.5, -0.5), new Vec3(0.5, 0.5, 0.5));
            var size = new Vec3(Math.Max(box.Size.X, 1e-6), Math.Max(box.Size.Y, 1e-6), Math.Max(box.Size.Z, 1e-6));
            var result = new Result(ToUnit(real, box.Centre, size), ToUnit(plain, box.Centre, size), size, real.Count / 3);
            if (Kept.Count >= MaxKept) Kept.Clear();   // simple bound: a design rarely has more than a few dozen different recipes
            Kept[key] = result;
            return result;
        }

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
