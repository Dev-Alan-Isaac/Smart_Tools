using System.Globalization;
using System.Text;
using Smart_Tools.WPF.Models;

namespace Smart_Tools.WPF.Models
{
    // =====================================================================
    //  The plan of a design: a flat drawing seen from above (X right, Z down the page, millimetres), like a building plan. It can have
    //  a reference picture (a scanned or exported drawing) with its real scale, and lines drawn over it: walls and floor outlines that
    //  can be raised into 3D shapes, and plain lines that stay on the drawing. Plain data, no WPF.
    // =====================================================================

    public enum PlanKind
    {
        /// <summary>A wall along a path: raised into one box per stretch.</summary>
        Wall,

        /// <summary>A closed outline raised into a slab (<see cref="PlanItem.Height"/> thick).</summary>
        Floor,

        /// <summary>A line that is only part of the drawing.</summary>
        Line,
    }

    /// <summary>One drawn thing. <see cref="Thickness"/> is a wall's width; <see cref="Height"/> is a wall's height or a floor's thickness.</summary>
    public sealed record PlanItem(string Id, PlanKind Kind, IReadOnlyList<OutlinePoint> Points, bool Closed = false, double Thickness = 150, double Height = 2400)
    {
        public bool Equals(PlanItem? other) =>
            other is not null && Id == other.Id && Kind == other.Kind && Closed == other.Closed && Thickness == other.Thickness
            && Height == other.Height && Points.SequenceEqual(other.Points);

        public override int GetHashCode() => HashCode.Combine(Id, Kind, Points.Count, Closed, Thickness, Height);
    }

    /// <summary>
    /// The reference picture under the drawing: its file bytes (PNG or JPEG), its size in pixels, how many millimetres one pixel stands
    /// for, where its top left corner is, and how strongly it shows (0..1). <see cref="Calibrated"/> = the real scale has been set.
    /// </summary>
    public sealed record PlanImage(string Key, byte[] Data, int PixelWidth, int PixelHeight, double MmPerPixel, double X, double Z, double Opacity = 0.6, bool Calibrated = false)
    {
        public double Width => PixelWidth * MmPerPixel;

        public double Depth => PixelHeight * MmPerPixel;
    }

    public sealed record PlanDrawing(PlanImage? Image, IReadOnlyList<PlanItem> Items)
    {
        public static PlanDrawing Empty { get; } = new(null, Array.Empty<PlanItem>());

        public bool IsEmpty => Image == null && Items.Count == 0;

        public bool Equals(PlanDrawing? other) => other is not null && Equals(Image, other.Image) && Items.SequenceEqual(other.Items);

        public override int GetHashCode() => HashCode.Combine(Image?.Key, Items.Count);
    }

    /// <summary>What a point on the plan hit: the item, and the corner when it hit one (-1 = somewhere along it).</summary>
    public readonly record struct PlanHit(string Id, int Point);

    /// <summary>The drawing raised into 3D: the new design, the group that holds it, and how many shapes it made.</summary>
    public sealed record PlanRaised(Scene Scene, string GroupId, int Shapes);
}

namespace Smart_Tools.WPF.Controllers
{
    /// <summary>Changes to a plan drawing. Nothing is edited in place. Pure.</summary>
    public static class PlanEdit
    {
        public const int MaxItems = 400;
        public const int MaxPoints = 400;
        public const double MaxCoordinate = SceneEdit.MaxPosition;
        public const double MinThickness = 1;
        public const double MaxThickness = 5000;

        /// <summary>The key of a picture: the same bytes always give the same key.</summary>
        public static string KeyFor(byte[] data) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data))[..16].ToLowerInvariant();

        /// <summary>The item made safe, or null when too little of it is left to draw.</summary>
        public static PlanItem? Sanitize(PlanItem item)
        {
            static double Safe(double v, double min, double max, double fallback) => double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;
            var points = new List<OutlinePoint>();
            foreach (var p in item.Points)
            {
                if (!double.IsFinite(p.X) || !double.IsFinite(p.Z)) continue;
                var q = new OutlinePoint(Math.Clamp(p.X, -MaxCoordinate, MaxCoordinate), Math.Clamp(p.Z, -MaxCoordinate, MaxCoordinate));
                if (points.Count == 0 || Distance(points[^1], q) > 1e-6) points.Add(q);
                if (points.Count >= MaxPoints) break;
            }
            if (points.Count > 1 && Distance(points[0], points[^1]) <= 1e-6)
            {
                points.RemoveAt(points.Count - 1);
                item = item with { Closed = true };
            }
            var kind = Enum.IsDefined(item.Kind) ? item.Kind : PlanKind.Line;
            bool closed = kind == PlanKind.Floor || (item.Closed && points.Count >= 3);
            if (points.Count < (kind == PlanKind.Floor ? 3 : 2)) return null;
            return item with
            {
                Kind = kind,
                Points = points,
                Closed = closed,
                Thickness = Safe(item.Thickness, MinThickness, MaxThickness, 150),
                Height = Safe(item.Height, Extrude.MinHeight, SceneEdit.MaxSize, 2400),
            };
        }

        public static PlanDrawing Add(PlanDrawing plan, PlanItem item)
        {
            if (plan.Items.Count >= MaxItems || Sanitize(item) is not { } safe) return plan;
            return plan with { Items = plan.Items.Append(safe).ToList() };
        }

        public static PlanDrawing Remove(PlanDrawing plan, string id) => plan with { Items = plan.Items.Where(i => i.Id != id).ToList() };

        public static PlanDrawing Replace(PlanDrawing plan, PlanItem item) =>
            Sanitize(item) is not { } safe ? plan : plan with { Items = plan.Items.Select(i => i.Id == safe.Id ? safe : i).ToList() };

        public static PlanItem Moved(PlanItem item, double dx, double dz) =>
            item with { Points = item.Points.Select(p => new OutlinePoint(p.X + dx, p.Z + dz)).ToList() };

        public static PlanItem MovedPoint(PlanItem item, int index, OutlinePoint to) =>
            item with { Points = item.Points.Select((p, i) => i == index ? to : p).ToList() };

        /// <summary>
        /// Sets the real scale: the stretch from <paramref name="a"/> to <paramref name="b"/> is really <paramref name="realMm"/> long.
        /// The picture and everything drawn grow or shrink together about <paramref name="a"/>, so lines stay on the picture.
        /// Wall widths and heights are real sizes already and are kept.
        /// </summary>
        public static PlanDrawing Calibrate(PlanDrawing plan, OutlinePoint a, OutlinePoint b, double realMm)
        {
            double now = Distance(a, b);
            if (now < 1e-6 || !double.IsFinite(realMm) || realMm <= 0) return plan;
            double f = realMm / now;
            OutlinePoint Grow(OutlinePoint p) => new(a.X + (p.X - a.X) * f, a.Z + (p.Z - a.Z) * f);
            var image = plan.Image;
            if (image != null)
            {
                var corner = Grow(new OutlinePoint(image.X, image.Z));
                image = image with { MmPerPixel = image.MmPerPixel * f, X = corner.X, Z = corner.Z, Calibrated = true };
            }
            var items = plan.Items.Select(i => Sanitize(i with { Points = i.Points.Select(Grow).ToList() })).OfType<PlanItem>().ToList();
            return new PlanDrawing(image, items);
        }

        public static double Distance(OutlinePoint a, OutlinePoint b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));

        /// <summary>The stretches of an item (a closed one also runs from its last corner back to its first).</summary>
        public static IEnumerable<(OutlinePoint A, OutlinePoint B)> Segments(PlanItem item)
        {
            for (int i = 0; i + 1 < item.Points.Count; i++) yield return (item.Points[i], item.Points[i + 1]);
            if (item.Closed && item.Points.Count > 2) yield return (item.Points[^1], item.Points[0]);
        }

        public static double DistanceToSegment(OutlinePoint p, OutlinePoint a, OutlinePoint b)
        {
            double dx = b.X - a.X, dz = b.Z - a.Z, len = dx * dx + dz * dz;
            double t = len < 1e-12 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Z - a.Z) * dz) / len, 0, 1);
            return Distance(p, new OutlinePoint(a.X + t * dx, a.Z + t * dz));
        }

        /// <summary>What lies under <paramref name="p"/>: a corner wins over a stretch, and what was drawn later wins over what is under it.</summary>
        public static PlanHit? HitTest(PlanDrawing plan, OutlinePoint p, double reach)
        {
            for (int i = plan.Items.Count - 1; i >= 0; i--)
            {
                var item = plan.Items[i];
                for (int k = 0; k < item.Points.Count; k++)
                    if (Distance(item.Points[k], p) <= reach) return new PlanHit(item.Id, k);
            }
            for (int i = plan.Items.Count - 1; i >= 0; i--)
            {
                var item = plan.Items[i];
                double wide = item.Kind == PlanKind.Wall ? Math.Max(reach, item.Thickness / 2) : reach;
                if (Segments(item).Any(s => DistanceToSegment(p, s.A, s.B) <= wide)) return new PlanHit(item.Id, -1);
            }
            return null;
        }

        /// <summary>
        /// Where a clicked point lands: on a corner already drawn when one is within <paramref name="reach"/>, else on the grid.
        /// With <paramref name="straightFrom"/> (Shift) the stretch from that point is kept level or upright.
        /// </summary>
        public static OutlinePoint Snap(PlanDrawing plan, OutlinePoint p, double grid, double reach, IEnumerable<OutlinePoint>? extra = null,
            OutlinePoint? straightFrom = null, string? except = null)
        {
            OutlinePoint? best = null;
            double nearest = reach;
            foreach (var corner in plan.Items.Where(i => i.Id != except).SelectMany(i => i.Points).Concat(extra ?? Enumerable.Empty<OutlinePoint>()))
            {
                double d = Distance(corner, p);
                if (d <= nearest) (best, nearest) = (corner, d);
            }
            var result = best ?? (grid > 0 ? new OutlinePoint(Math.Round(p.X / grid) * grid, Math.Round(p.Z / grid) * grid) : p);
            if (straightFrom is { } from)
                result = Math.Abs(p.X - from.X) >= Math.Abs(p.Z - from.Z) ? new OutlinePoint(result.X, from.Z) : new OutlinePoint(from.X, result.Z);
            return result;
        }

        /// <summary>The box around everything on the plan, or null when it is empty.</summary>
        public static (double MinX, double MinZ, double MaxX, double MaxZ)? Bounds(PlanDrawing plan)
        {
            double minX = double.MaxValue, minZ = double.MaxValue, maxX = double.MinValue, maxZ = double.MinValue;
            void Take(double x, double z, double pad)
            {
                minX = Math.Min(minX, x - pad); maxX = Math.Max(maxX, x + pad);
                minZ = Math.Min(minZ, z - pad); maxZ = Math.Max(maxZ, z + pad);
            }
            if (plan.Image is { } image)
            {
                Take(image.X, image.Z, 0);
                Take(image.X + image.Width, image.Z + image.Depth, 0);
            }
            foreach (var item in plan.Items)
                foreach (var p in item.Points) Take(p.X, p.Z, item.Kind == PlanKind.Wall ? item.Thickness / 2 : 0);
            return minX > maxX ? null : (minX, minZ, maxX, maxZ);
        }
    }

    /// <summary>
    /// Raising the drawing into 3D: every stretch of wall becomes a box and every floor outline a slab, together in one group that
    /// lies exactly where it was drawn. Doors and windows are then holes added to that group; making the walls again keeps them.
    /// </summary>
    public static class PlanBuild
    {
        public const string GroupPrefix = "plan-model-";
        private const string ShapePrefix = "pl-";

        /// <summary>The group an earlier "Make 3D" left in the design, or null.</summary>
        public static GroupNode? Made(Scene scene) => scene.Nodes.OfType<GroupNode>().LastOrDefault(g => g.Id.StartsWith(GroupPrefix, StringComparison.Ordinal));

        public static bool HasSomethingToRaise(PlanDrawing plan) => plan.Items.Any(i => i.Kind != PlanKind.Line);

        /// <summary>
        /// Adds the walls and floors to the design. With <paramref name="replace"/> the group made before gets the new shapes instead,
        /// keeping whatever else was put into it. Null when there is nothing to raise or the design would have too many shapes.
        /// </summary>
        public static PlanRaised? Raise(Scene scene, string groupName, string wallName, string floorName, bool replace)
        {
            var plan = scene.Plan;
            var shapes = new List<SceneNode>();
            var meshes = new Dictionary<string, MeshData>(scene.Meshes);
            var ends = plan.Items.Where(i => i.Kind == PlanKind.Wall && !i.Closed).SelectMany(i => new[] { (i.Id, P: i.Points[0]), (i.Id, P: i.Points[^1]) }).ToList();
            int walls = 0, floors = 0;
            foreach (var item in plan.Items)
            {
                if (item.Kind == PlanKind.Floor)
                {
                    if (Extrude.Make($"{floorName} {floors + 1}", item.Points, item.Height) is not { } slab) continue;
                    floors++;
                    meshes[slab.Mesh.Id] = slab.Mesh;
                    shapes.Add(slab.Shape with { Id = ShapePrefix + SceneEdit.NewId() });
                }
                else if (item.Kind == PlanKind.Wall)
                {
                    var stretches = PlanEdit.Segments(item).ToList();
                    for (int s = 0; s < stretches.Count; s++)
                    {
                        var (a, b) = stretches[s];
                        double length = PlanEdit.Distance(a, b);
                        if (length < 1e-6) continue;
                        // where two walls meet, each reaches half a width further so the corner is filled
                        bool Joined(OutlinePoint p) => ends.Any(e => e.Id != item.Id && PlanEdit.Distance(e.P, p) < 1e-3);
                        double atStart = item.Closed || s > 0 || Joined(a) ? item.Thickness / 2 : 0;
                        double atEnd = item.Closed || s < stretches.Count - 1 || Joined(b) ? item.Thickness / 2 : 0;
                        double ux = (b.X - a.X) / length, uz = (b.Z - a.Z) / length;
                        double middle = (length + atEnd - atStart) / 2;
                        shapes.Add(SceneEdit.Sanitize(new SceneShape(ShapePrefix + SceneEdit.NewId(), $"{wallName} {++walls}", ShapeKind.Box,
                            new Vec3(a.X + ux * middle, item.Height / 2, a.Z + uz * middle),
                            new Vec3(length + atStart + atEnd, item.Height, item.Thickness),
                            new Vec3(0, Math.Atan2(-uz, ux) * 180 / Math.PI, 0))));
                    }
                }
            }
            if (shapes.Count == 0) return null;

            var before = replace ? Made(scene) : null;
            var kept = before?.Children.Where(c => !c.Id.StartsWith(ShapePrefix, StringComparison.Ordinal)).ToList() ?? new List<SceneNode>();
            string id = before?.Id ?? GroupPrefix + SceneEdit.NewId();
            var group = before != null
                ? before with { Children = shapes.Concat(kept).ToList() }
                : new GroupNode(id, SceneEdit.UniqueName(scene, groupName), shapes);
            var nodes = before != null ? scene.Nodes.Select(n => n.Id == id ? group : n).ToList() : scene.Nodes.Append(group).ToList();
            var next = scene with { Nodes = nodes, Meshes = meshes };
            return SceneEdit.ShapeCount(next) > SceneEdit.MaxShapes ? null : new PlanRaised(next, id, shapes.Count);
        }
    }

    /// <summary>
    /// The drawing as an SVG file at true size (divided by the print scale: 100 means 1:100): the reference picture, walls at their
    /// width, floor outlines, lines, and the length of every stretch.
    /// </summary>
    public static class PlanSvg
    {
        public static string Write(PlanDrawing plan, string title, double ratio, LengthUnit unit)
        {
            var c = CultureInfo.InvariantCulture;
            string N(double v) => Math.Round(v, 3).ToString(c);
            var b = PlanEdit.Bounds(plan) ?? (0, 0, 1000, 1000);
            double size = Math.Max(b.MaxX - b.MinX, b.MaxZ - b.MinZ);
            double margin = Math.Max(size * 0.04, 1), font = Math.Max(size / 90, 0.5), thin = font / 8;
            double x = b.MinX - margin, z = b.MinZ - margin, w = b.MaxX - b.MinX + 2 * margin, d = b.MaxZ - b.MinZ + 2 * margin;
            double scale = 1 / Math.Max(1, double.IsFinite(ratio) ? ratio : 1);

            var svg = new StringBuilder();
            svg.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
            svg.Append(c, $"<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"{N(w * scale)}mm\" height=\"{N(d * scale)}mm\" viewBox=\"{N(x)} {N(z)} {N(w)} {N(d)}\">\n");
            svg.Append("<title>").Append(Escape(title)).Append("</title>\n");
            svg.Append(c, $"<rect x=\"{N(x)}\" y=\"{N(z)}\" width=\"{N(w)}\" height=\"{N(d)}\" fill=\"#ffffff\"/>\n");
            if (plan.Image is { Opacity: > 0 } image)
            {
                string type = image.Data.Length > 3 && image.Data[0] == 0xFF && image.Data[1] == 0xD8 ? "jpeg" : "png";
                svg.Append(c, $"<image x=\"{N(image.X)}\" y=\"{N(image.Z)}\" width=\"{N(image.Width)}\" height=\"{N(image.Depth)}\" opacity=\"{N(image.Opacity)}\" preserveAspectRatio=\"none\" xlink:href=\"data:image/{type};base64,")
                    .Append(Convert.ToBase64String(image.Data)).Append("\"/>\n");
            }
            foreach (var item in plan.Items.OrderBy(i => i.Kind == PlanKind.Floor ? 0 : i.Kind == PlanKind.Wall ? 1 : 2))
            {
                string points = string.Join(" ", item.Points.Select(p => $"{N(p.X)},{N(p.Z)}"));
                string tag = item.Closed ? "polygon" : "polyline";
                string look = item.Kind switch
                {
                    PlanKind.Floor => $"fill=\"#8fb0e8\" fill-opacity=\"0.22\" stroke=\"#4a6490\" stroke-width=\"{N(thin)}\"",
                    PlanKind.Wall => $"fill=\"none\" stroke=\"#2b2f36\" stroke-width=\"{N(item.Thickness)}\" stroke-linejoin=\"miter\" stroke-linecap=\"{(item.Closed ? "butt" : "square")}\"",
                    _ => $"fill=\"none\" stroke=\"#c0392b\" stroke-width=\"{N(thin * 1.5)}\"",
                };
                svg.Append('<').Append(tag).Append(" points=\"").Append(points).Append("\" ").Append(look).Append("/>\n");
            }
            foreach (var item in plan.Items)
            {
                double off = (item.Kind == PlanKind.Wall ? item.Thickness / 2 : 0) + font * 0.5;
                foreach (var (p, q) in PlanEdit.Segments(item))
                {
                    double length = PlanEdit.Distance(p, q);
                    if (length < font * 3) continue;
                    double angle = Math.Atan2(q.Z - p.Z, q.X - p.X) * 180 / Math.PI;
                    if (angle > 90) angle -= 180;
                    if (angle <= -90) angle += 180;
                    double mx = (p.X + q.X) / 2, mz = (p.Z + q.Z) / 2;
                    svg.Append(c, $"<text transform=\"translate({N(mx)} {N(mz)}) rotate({N(angle)})\" y=\"{N(-off)}\" font-family=\"Segoe UI, Arial, sans-serif\" font-size=\"{N(font)}\" text-anchor=\"middle\" fill=\"#1b4f9c\">")
                        .Append(Escape(LengthFormat.Format(length, unit))).Append("</text>\n");
                }
            }
            svg.Append("</svg>\n");
            return svg.ToString();
        }

        private static string Escape(string text) =>
            new string(text.Where(ch => ch >= ' ' || ch == '\t').ToArray()).Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
    }
}
