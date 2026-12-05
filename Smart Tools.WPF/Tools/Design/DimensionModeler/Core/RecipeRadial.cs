using Smart_Tools.WPF.Models;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// One band of a radial surface, from <see cref="Y0"/> to <see cref="Y1"/> (Y is the axis): the radius at each angle and height.
    /// The surface is a grid: columns go round (at the body's column angles, the same for every band of a body) and rows go up.
    /// Row j of column i sits at <c>RowY(j) + Lead * angle_i / 2 pi</c>, so with a lead the rows wind round like a thread and a
    /// profile's corners stay sharp. <see cref="RowShift"/> rows make one lead (RowY(j + RowShift) == RowY(j) + Lead), which is how
    /// the last column meets the first. Rows outside Y0..Y1 are pressed onto the ends, so a thread is cut off flat there.
    /// The radius comes from <see cref="Radius"/> (by angle) or <see cref="ColumnRadius"/> (by column: a gear's tooth outline).
    /// </summary>
    public sealed class RadialBand
    {
        public required double Y0 { get; init; }

        public required double Y1 { get; init; }

        /// <summary>The radius at (angle in radians, height). Must be &gt;= 0 and repeat every full turn.</summary>
        public Func<double, double, double>? Radius { get; init; }

        /// <summary>The radius at (column, height), used instead of <see cref="Radius"/> when set.</summary>
        public Func<int, double, double>? ColumnRadius { get; init; }

        public required Func<int, double> RowY { get; init; }

        public double Lead { get; init; }

        public int RowShift { get; init; }

        public required int RowLo { get; init; }

        public required int RowHi { get; init; }

        private static Func<int, double> FixedRows(double y0, double y1, double[] innerRows, out int count)
        {
            var rows = new List<double> { y0 };
            rows.AddRange(innerRows.Where(y => y > y0 + 1e-9 && y < y1 - 1e-9).Distinct().OrderBy(y => y));
            rows.Add(y1);
            var list = rows.ToArray();
            count = list.Length;
            return j => list[Math.Clamp(j, 0, list.Length - 1)];
        }

        /// <summary>A band with rows at fixed heights (no winding): a head, a hexagon, a plain bore.</summary>
        public static RadialBand Plain(double y0, double y1, Func<double, double, double> radius, params double[] innerRows)
        {
            var rowY = FixedRows(y0, y1, innerRows, out int count);
            return new RadialBand { Y0 = y0, Y1 = y1, Radius = radius, RowY = rowY, RowLo = 0, RowHi = count - 1 };
        }

        /// <summary>A band with rows at fixed heights whose radius is given per column (a gear's outline, the same at every height).</summary>
        public static RadialBand ByColumn(double y0, double y1, Func<int, double, double> radius, params double[] innerRows)
        {
            var rowY = FixedRows(y0, y1, innerRows, out int count);
            return new RadialBand { Y0 = y0, Y1 = y1, ColumnRadius = radius, RowY = rowY, RowLo = 0, RowHi = count - 1 };
        }

        /// <summary>
        /// A band whose rows wind round with <paramref name="lead"/> (negative = left hand), one row at each <paramref name="breaks"/>
        /// value (0..1 across one <paramref name="pitch"/>, ascending, starting at 0) of every pitch.
        /// </summary>
        public static RadialBand Helix(double y0, double y1, Func<double, double, double> radius, double pitch, double lead, IReadOnlyList<double> breaks)
        {
            int m = breaks.Count;
            int shift = (int)Math.Round(lead / pitch) * m;
            double reach = Math.Abs(lead) + pitch;
            int lo = m * ((int)Math.Floor((y0 - reach) / pitch) - 1);
            int hi = m * ((int)Math.Ceiling((y1 + reach) / pitch) + 1);
            var b = breaks.ToArray();
            return new RadialBand
            {
                Y0 = y0, Y1 = y1, Radius = radius, Lead = lead, RowShift = shift, RowLo = lo, RowHi = hi,
                RowY = j =>
                {
                    int turn = (int)Math.Floor((double)j / m);
                    return (turn + b[j - turn * m]) * pitch;
                },
            };
        }

        internal double RadiusAt(int column, double angle, double y) =>
            ColumnRadius != null ? ColumnRadius(column, y) : Radius != null ? Radius(angle, y) : 0;
    }

    /// <summary>
    /// Builds a closed surface from bands stacked along Y (an outside made of bands, e.g. a threaded shank with a head on top) and an
    /// optional inside band (a bore or a nut's thread) running the full height. Each band's ends are joined to the next band (a
    /// shoulder), and the bottom and top are closed (a disc, or a ring when there is an inside). An optional twist turns every point
    /// by an angle that depends on its height (helical gear teeth). Every edge is shared by exactly two triangles. Triangles come out
    /// as three points each, counter-clockwise seen from outside, in millimetres. Pure: no WPF.
    /// </summary>
    public static class RadialBody
    {
        /// <summary>Evenly spaced columns: 2 pi i / n.</summary>
        public static double[] EvenAngles(int n) => Enumerable.Range(0, n).Select(i => 2 * Math.PI * i / n).ToArray();

        public static List<Vec3> Build(int columns, IReadOnlyList<RadialBand> outside, RadialBand? inside = null) =>
            Build(EvenAngles(columns), outside, inside);

        /// <param name="angles">The column angles, ascending, from 0 (included) to 2 pi (left out).</param>
        /// <param name="twist">Extra turn (radians) at a height; the outline is the same at every height, only turned.</param>
        public static List<Vec3> Build(IReadOnlyList<double> angles, IReadOnlyList<RadialBand> outside, RadialBand? inside = null, Func<double, double>? twist = null)
        {
            if (angles.Count < 3) throw new ArgumentOutOfRangeException(nameof(angles));
            if (outside.Count == 0) throw new ArgumentException("A body needs at least one band.", nameof(outside));
            var tris = new List<Vec3>();
            int n = angles.Count;
            var ctx = new Ctx(angles, twist);

            foreach (var band in outside) Wall(tris, ctx, band, facingOut: true);
            for (int k = 0; k + 1 < outside.Count; k++)
            {
                var below = Ring(ctx, outside[k], top: true);
                var above = Ring(ctx, outside[k + 1], top: false);
                for (int i = 0; i < n; i++)   // the same order serves a shoulder facing up or down (see the class notes)
                    Quad(tris, below[i], below[(i + 1) % n], above[(i + 1) % n], above[i]);
            }

            var bottom = Ring(ctx, outside[0], top: false);
            var top = Ring(ctx, outside[^1], top: true);
            if (inside == null)
            {
                var low = new Vec3(0, outside[0].Y0, 0);
                var high = new Vec3(0, outside[^1].Y1, 0);
                for (int i = 0; i < n; i++)
                {
                    Tri(tris, high, top[i], top[(i + 1) % n]);
                    Tri(tris, low, bottom[(i + 1) % n], bottom[i]);
                }
            }
            else
            {
                Wall(tris, ctx, inside, facingOut: false);
                var inTop = Ring(ctx, inside, top: true);
                var inBottom = Ring(ctx, inside, top: false);
                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n;
                    Quad(tris, top[i], top[j], inTop[j], inTop[i]);
                    Quad(tris, bottom[j], bottom[i], inBottom[i], inBottom[j]);
                }
            }
            return tris;
        }

        private sealed record Ctx(IReadOnlyList<double> Angles, Func<double, double>? Twist);

        /// <summary>The point of column <paramref name="i"/> (0..N), row <paramref name="j"/>. Column N is column 0 one lead further.</summary>
        private static Vec3 Point(Ctx ctx, RadialBand band, int i, int j)
        {
            int n = ctx.Angles.Count;
            if (i >= n) return Point(ctx, band, 0, j + band.RowShift);
            double angle = ctx.Angles[i];
            double y = Math.Clamp(band.RowY(j) + band.Lead * angle / (2 * Math.PI), band.Y0, band.Y1);
            double r = Math.Max(0, band.RadiusAt(i, angle, y));
            double theta = ctx.Twist == null ? angle : angle + ctx.Twist(y);
            return new Vec3(r * Math.Cos(theta), y, -r * Math.Sin(theta));   // counter-clockwise seen from above, like Primitives
        }

        private static Vec3[] Ring(Ctx ctx, RadialBand band, bool top)
        {
            int n = ctx.Angles.Count;
            var ring = new Vec3[n];
            for (int i = 0; i < n; i++) ring[i] = Point(ctx, band, i, top ? band.RowHi : band.RowLo);
            return ring;
        }

        private static void Wall(List<Vec3> tris, Ctx ctx, RadialBand band, bool facingOut)
        {
            int n = ctx.Angles.Count;
            for (int i = 0; i < n; i++)
            {
                var a = Point(ctx, band, i, band.RowLo);
                var b = Point(ctx, band, i + 1, band.RowLo);
                for (int j = band.RowLo; j < band.RowHi; j++)
                {
                    var d = Point(ctx, band, i, j + 1);
                    var c = Point(ctx, band, i + 1, j + 1);
                    if (facingOut) Quad(tris, a, b, c, d);
                    else Quad(tris, a, d, c, b);
                    a = d;
                    b = c;
                }
            }
        }

        private static void Quad(List<Vec3> tris, Vec3 a, Vec3 b, Vec3 c, Vec3 d)
        {
            Tri(tris, a, b, c);
            Tri(tris, a, c, d);
        }

        /// <summary>Adds the triangle unless two of its corners are the same point (rows pressed onto an end meet in one point).</summary>
        private static void Tri(List<Vec3> tris, Vec3 a, Vec3 b, Vec3 c)
        {
            if (a == b || b == c || a == c) return;
            tris.Add(a);
            tris.Add(b);
            tris.Add(c);
        }
    }
}
