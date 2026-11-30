using Smart_Tools.WPF.Models;

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>
    /// One band of a radial surface, from <see cref="Y0"/> to <see cref="Y1"/> (Y is the axis): the radius at each angle and height.
    /// The surface is a grid: columns go round (angle 2 pi i / N, the same for every band of a body) and rows go up. Row j of column i
    /// sits at <c>RowY(j) + Lead * i / N</c>, so with a lead the rows wind round like a thread and a profile's corners stay sharp.
    /// <see cref="RowShift"/> rows make one lead (RowY(j + RowShift) == RowY(j) + Lead), which is how the last column meets the first.
    /// Rows outside Y0..Y1 are pressed onto the ends, so a thread is cut off flat there.
    /// </summary>
    public sealed class RadialBand
    {
        public required double Y0 { get; init; }

        public required double Y1 { get; init; }

        /// <summary>The radius at (angle in radians, height). Must be &gt;= 0 and repeat every full turn.</summary>
        public required Func<double, double, double> Radius { get; init; }

        public required Func<int, double> RowY { get; init; }

        public double Lead { get; init; }

        public int RowShift { get; init; }

        public required int RowLo { get; init; }

        public required int RowHi { get; init; }

        /// <summary>A band with rows at fixed heights (no winding): a head, a hexagon, a plain bore.</summary>
        public static RadialBand Plain(double y0, double y1, Func<double, double, double> radius, params double[] innerRows)
        {
            var rows = new List<double> { y0 };
            rows.AddRange(innerRows.Where(y => y > y0 && y < y1).OrderBy(y => y));
            rows.Add(y1);
            var list = rows.ToArray();
            return new RadialBand
            {
                Y0 = y0, Y1 = y1, Radius = radius,
                RowY = j => list[Math.Clamp(j, 0, list.Length - 1)],
                RowLo = 0, RowHi = list.Length - 1,
            };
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
    }

    /// <summary>
    /// Builds a closed surface from bands stacked along Y (an outside made of bands, e.g. a threaded shank with a head on top) and an
    /// optional inside band (a bore or a nut's thread) running the full height. Each band's ends are joined to the next band (a
    /// shoulder), and the bottom and top are closed (a disc, or a ring when there is an inside). Every edge is shared by exactly two
    /// triangles. Triangles come out as three points each, counter-clockwise seen from outside, in millimetres. Pure: no WPF.
    /// </summary>
    public static class RadialBody
    {
        public static List<Vec3> Build(int columns, IReadOnlyList<RadialBand> outside, RadialBand? inside = null)
        {
            if (columns < 3) throw new ArgumentOutOfRangeException(nameof(columns));
            if (outside.Count == 0) throw new ArgumentException("A body needs at least one band.", nameof(outside));
            var tris = new List<Vec3>();
            int n = columns;

            foreach (var band in outside) Wall(tris, band, n, facingOut: true);
            for (int k = 0; k + 1 < outside.Count; k++)
            {
                var below = Ring(outside[k], n, top: true);
                var above = Ring(outside[k + 1], n, top: false);
                for (int i = 0; i < n; i++)   // the same order serves a shoulder facing up or down (see the class notes)
                    Quad(tris, below[i], below[(i + 1) % n], above[(i + 1) % n], above[i]);
            }

            var bottom = Ring(outside[0], n, top: false);
            var top = Ring(outside[^1], n, top: true);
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
                Wall(tris, inside, n, facingOut: false);
                var inTop = Ring(inside, n, top: true);
                var inBottom = Ring(inside, n, top: false);
                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n;
                    Quad(tris, top[i], top[j], inTop[j], inTop[i]);
                    Quad(tris, bottom[j], bottom[i], inBottom[i], inBottom[j]);
                }
            }
            return tris;
        }

        /// <summary>The point of column <paramref name="i"/> (0..N), row <paramref name="j"/>. Column N is column 0 one lead further.</summary>
        private static Vec3 Point(RadialBand band, int n, int i, int j)
        {
            if (i >= n) return Point(band, n, 0, j + band.RowShift);
            double theta = 2 * Math.PI * i / n;
            double y = Math.Clamp(band.RowY(j) + band.Lead * i / n, band.Y0, band.Y1);
            double r = Math.Max(0, band.Radius(theta, y));
            return new Vec3(r * Math.Cos(theta), y, -r * Math.Sin(theta));   // counter-clockwise seen from above, like Primitives
        }

        private static Vec3[] Ring(RadialBand band, int n, bool top)
        {
            var ring = new Vec3[n];
            for (int i = 0; i < n; i++) ring[i] = Point(band, n, i, top ? band.RowHi : band.RowLo);
            return ring;
        }

        private static void Wall(List<Vec3> tris, RadialBand band, int n, bool facingOut)
        {
            for (int i = 0; i < n; i++)
            {
                var a = Point(band, n, i, band.RowLo);
                var b = Point(band, n, i + 1, band.RowLo);
                for (int j = band.RowLo; j < band.RowHi; j++)
                {
                    var d = Point(band, n, i, j + 1);
                    var c = Point(band, n, i + 1, j + 1);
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
