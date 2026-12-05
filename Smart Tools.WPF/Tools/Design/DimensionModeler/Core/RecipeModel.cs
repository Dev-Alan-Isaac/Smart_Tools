using System.Globalization;
using System.Text;

namespace Smart_Tools.WPF.Models
{
    /// <summary>
    /// The settings of a generated shape (a screw, a nut, a gear...): which generator (<see cref="Type"/>) and its numbers by key.
    /// Choices (head type, profile, hand) are stored as their index. <see cref="Profile"/> is a drawn thread profile, when there is one.
    /// The shape is rebuilt from these, so a value can be changed at any time. Compared by value.
    /// </summary>
    public sealed record ShapeRecipe(string Type, IReadOnlyDictionary<string, double> Values, IReadOnlyList<ProfilePoint>? Profile = null)
    {
        public double Get(string key, double fallback = 0) => Values.TryGetValue(key, out var v) && double.IsFinite(v) ? v : fallback;

        public int Choice(string key) => (int)Math.Round(Get(key));

        public ShapeRecipe With(string key, double value)
        {
            var copy = new Dictionary<string, double>(Values) { [key] = value };
            return this with { Values = copy };
        }

        /// <summary>Everything that changes the surface, written out: equal text = equal shape.</summary>
        public string Key()
        {
            var sb = new StringBuilder(Type);
            foreach (var pair in Values.OrderBy(p => p.Key, StringComparer.Ordinal))
                sb.Append(';').Append(pair.Key).Append('=').Append(pair.Value.ToString("R", CultureInfo.InvariantCulture));
            if (Profile != null)
            {
                sb.Append(";p");
                foreach (var p in Profile) sb.Append(':').Append(p.U.ToString("R", CultureInfo.InvariantCulture)).Append(',').Append(p.H.ToString("R", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        public bool Equals(ShapeRecipe? other) => other is not null && Key() == other.Key();

        public override int GetHashCode() => Key().GetHashCode(StringComparison.Ordinal);
    }

    /// <summary>One point of a thread profile: U across one pitch (0..1, along the axis), H from the root (0) to the crest (1).</summary>
    public readonly record struct ProfilePoint(double U, double H);

    /// <summary>
    /// One setting of a generator. A number has a range (<see cref="ParamSpec"/>); a choice has <see cref="Choices"/> (ids, the
    /// view looks each up as Str_Modeler_Recipe_&lt;key&gt;_&lt;id&gt;). <see cref="IsLength"/> = shown in the chosen unit.
    /// <see cref="Shown"/> hides a setting that does not apply (no head size when there is no head).
    /// </summary>
    public sealed record RecipeParam(ParamSpec Spec, IReadOnlyList<string>? Choices = null, bool IsLength = false, Func<ShapeRecipe, bool>? Shown = null)
    {
        public string Key => Spec.Key;

        public bool IsChoice => Choices is { Count: > 0 };
    }
}
