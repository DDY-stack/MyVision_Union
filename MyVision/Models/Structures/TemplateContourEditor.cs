using System;
using System.Collections.Generic;

namespace MyVision.Models.Structures
{
    /// <summary>A single polyline in image coordinates. A repeated final point denotes a closed path.</summary>
    public sealed class TemplateContourPath
    {
        public double[] Rows { get; }
        public double[] Columns { get; }

        public TemplateContourPath(double[] rows, double[] columns)
        {
            if (rows == null) throw new ArgumentNullException(nameof(rows));
            if (columns == null) throw new ArgumentNullException(nameof(columns));
            if (rows.Length != columns.Length || rows.Length < 2)
                throw new ArgumentException("A contour needs at least two matching row/column coordinates.");
            for (int i = 0; i < rows.Length; i++)
                if (!double.IsFinite(rows[i]) || !double.IsFinite(columns[i]))
                    throw new ArgumentException("Contour coordinates must be finite.");
            Rows = (double[])rows.Clone();
            Columns = (double[])columns.Clone();
        }
    }

    /// <summary>Edits the actual polyline, without converting it to a filled region.</summary>
    public static class TemplateContourEditor
    {
        private const double Epsilon = 1e-10;

        /// <summary>
        /// Removes a continuous brush stroke. Radius is the circle radius or square half-size,
        /// in image pixels. Sparse contour segments are clipped exactly at the brush boundary.
        /// Untouched paths retain their identity; edited paths are split into surviving polylines.
        /// </summary>
        public static List<TemplateContourPath> Erase(IReadOnlyList<TemplateContourPath> paths,
            double startRow, double startCol, double endRow, double endCol, double radius, bool rectangular)
        {
            if (paths == null) throw new ArgumentNullException(nameof(paths));
            ValidatePoint(startRow, startCol);
            ValidatePoint(endRow, endCol);
            if (!double.IsFinite(radius) || radius <= 0)
                throw new ArgumentOutOfRangeException(nameof(radius));

            var start = new Point(startRow, startCol);
            var end = new Point(endRow, endCol);
            List<Point> polygon = rectangular ? SweptSquare(start, end, radius) : null;
            var output = new List<TemplateContourPath>();
            foreach (var path in paths)
            {
                if (path == null) throw new ArgumentException("Contours cannot contain null paths.", nameof(paths));
                var fragments = new List<List<Point>>();
                List<Point> active = null;
                bool changed = false;
                for (int i = 1; i < path.Rows.Length; i++)
                {
                    var a = new Point(path.Rows[i - 1], path.Columns[i - 1]);
                    var b = new Point(path.Rows[i], path.Columns[i]);
                    bool intersects = rectangular
                        ? ClipPolygon(a, b, polygon, out double enter, out double exit)
                        : ClipCapsule(a, b, start, end, radius, out enter, out exit);
                    if (!intersects || exit - enter <= Epsilon)
                    {
                        Append(ref active, fragments, a, b);
                        continue;
                    }

                    changed = true;
                    if (enter > Epsilon)
                        Append(ref active, fragments, a, Lerp(a, b, enter));
                    Finish(ref active, fragments);
                    if (exit < 1 - Epsilon)
                        Append(ref active, fragments, Lerp(a, b, exit), b);
                }
                Finish(ref active, fragments);
                if (!changed)
                {
                    output.Add(path);
                    continue;
                }

                // A closed contour has an arbitrary seam. Join survivors across that seam,
                // so erasing one arc yields one open contour instead of two artificial pieces.
                var seam = new Point(path.Rows[0], path.Columns[0]);
                var final = new Point(path.Rows[path.Rows.Length - 1], path.Columns[path.Columns.Length - 1]);
                if (Same(seam, final) && fragments.Count > 1)
                {
                    var first = fragments[0];
                    var last = fragments[fragments.Count - 1];
                    if (Same(first[0], seam) && Same(last[last.Count - 1], seam))
                    {
                        for (int i = 1; i < first.Count; i++) last.Add(first[i]);
                        fragments[0] = last;
                        fragments.RemoveAt(fragments.Count - 1);
                    }
                }
                foreach (var fragment in fragments)
                {
                    var rows = new double[fragment.Count];
                    var columns = new double[fragment.Count];
                    for (int i = 0; i < fragment.Count; i++)
                    {
                        rows[i] = fragment[i].Row;
                        columns[i] = fragment[i].Col;
                    }
                    output.Add(new TemplateContourPath(rows, columns));
                }
            }
            return output;
        }

        /// <summary>Returns the nearest contour within tolerance, or -1. Distances use complete segments.</summary>
        public static int FindNearest(IReadOnlyList<TemplateContourPath> paths, double row, double col, double tolerance)
        {
            if (paths == null) throw new ArgumentNullException(nameof(paths));
            ValidatePoint(row, col);
            if (!double.IsFinite(tolerance) || tolerance < 0)
                throw new ArgumentOutOfRangeException(nameof(tolerance));
            var point = new Point(row, col);
            double best = tolerance * tolerance;
            int nearest = -1;
            for (int index = 0; index < paths.Count; index++)
            {
                var path = paths[index];
                if (path == null) throw new ArgumentException("Contours cannot contain null paths.", nameof(paths));
                for (int i = 1; i < path.Rows.Length; i++)
                {
                    var a = new Point(path.Rows[i - 1], path.Columns[i - 1]);
                    var b = new Point(path.Rows[i], path.Columns[i]);
                    var ab = b - a;
                    double lengthSquared = Dot(ab, ab);
                    double t = lengthSquared > 0 ? Math.Clamp(Dot(point - a, ab) / lengthSquared, 0, 1) : 0;
                    var delta = point - Lerp(a, b, t);
                    double distance = Dot(delta, delta);
                    if (distance <= best && (nearest == -1 || distance < best))
                    {
                        best = distance;
                        nearest = index;
                    }
                }
            }
            return nearest;
        }

        private static void ValidatePoint(double row, double col)
        {
            if (!double.IsFinite(row) || !double.IsFinite(col))
                throw new ArgumentException("Brush coordinates must be finite.");
        }

        private static void Append(ref List<Point> active, List<List<Point>> fragments, Point a, Point b)
        {
            if (Same(a, b)) return;
            if (active != null && !Same(active[active.Count - 1], a)) Finish(ref active, fragments);
            if (active == null) active = new List<Point> { a };
            active.Add(b);
        }

        private static void Finish(ref List<Point> active, List<List<Point>> fragments)
        {
            if (active != null && active.Count >= 2) fragments.Add(active);
            active = null;
        }

        private static bool ClipCapsule(Point a, Point b, Point start, Point end, double radius,
            out double enter, out double exit)
        {
            enter = 1;
            exit = 0;
            if (ClipCircle(a, b, start, radius, out double lo, out double hi))
            {
                enter = lo;
                exit = hi;
            }
            if (ClipCircle(a, b, end, radius, out lo, out hi))
            {
                enter = Math.Min(enter, lo);
                exit = Math.Max(exit, hi);
            }
            var stroke = end - start;
            double length = Math.Sqrt(Dot(stroke, stroke));
            if (length > Epsilon)
            {
                var along = new Point(stroke.Row / length, stroke.Col / length);
                var normal = new Point(-along.Col, along.Row);
                var offset = a - start;
                var direction = b - a;
                lo = 0;
                hi = 1;
                if (ClipRange(Dot(offset, along), Dot(direction, along), 0, length, ref lo, ref hi)
                    && ClipRange(Dot(offset, normal), Dot(direction, normal), -radius, radius, ref lo, ref hi))
                {
                    enter = Math.Min(enter, lo);
                    exit = Math.Max(exit, hi);
                }
            }
            return exit >= enter;
        }

        private static bool ClipCircle(Point a, Point b, Point center, double radius, out double lo, out double hi)
        {
            var direction = b - a;
            var offset = a - center;
            double aa = Dot(direction, direction);
            double bb = Dot(offset, direction);
            double cc = Dot(offset, offset) - radius * radius;
            lo = 0;
            hi = 1;
            if (aa <= Epsilon * Epsilon) return cc <= 0;
            // Distance from the circle center to the infinite line avoids subtracting two
            // large squared distances when contour segments have very distant endpoints.
            double cross = Cross(direction, offset);
            double halfSquared = (radius * radius - cross * cross / aa) / aa;
            if (halfSquared < 0) return false;
            double centerT = -bb / aa;
            double half = Math.Sqrt(halfSquared);
            lo = Math.Max(0, centerT - half);
            hi = Math.Min(1, centerT + half);
            return hi >= lo;
        }

        private static bool ClipRange(double value, double change, double min, double max, ref double lo, ref double hi)
        {
            if (Math.Abs(change) <= Epsilon) return value >= min && value <= max;
            double first = (min - value) / change;
            double second = (max - value) / change;
            lo = Math.Max(lo, Math.Min(first, second));
            hi = Math.Min(hi, Math.Max(first, second));
            return hi >= lo;
        }

        private static List<Point> SweptSquare(Point start, Point end, double radius)
        {
            var corners = new List<Point>();
            foreach (var center in new[] { start, end })
                foreach (int r in new[] { -1, 1 })
                    foreach (int c in new[] { -1, 1 })
                        corners.Add(new Point(center.Row + r * radius, center.Col + c * radius));
            corners.Sort((a, b) => a.Row != b.Row ? a.Row.CompareTo(b.Row) : a.Col.CompareTo(b.Col));
            var hull = new List<Point>();
            foreach (var point in corners)
            {
                while (hull.Count >= 2 && Cross(hull[hull.Count - 1] - hull[hull.Count - 2], point - hull[hull.Count - 1]) <= 0)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(point);
            }
            int lower = hull.Count;
            for (int i = corners.Count - 2; i >= 0; i--)
            {
                var point = corners[i];
                while (hull.Count > lower && Cross(hull[hull.Count - 1] - hull[hull.Count - 2], point - hull[hull.Count - 1]) <= 0)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(point);
            }
            hull.RemoveAt(hull.Count - 1);
            return hull;
        }

        private static bool ClipPolygon(Point a, Point b, List<Point> polygon, out double lo, out double hi)
        {
            lo = 0;
            hi = 1;
            var direction = b - a;
            for (int i = 0; i < polygon.Count; i++)
            {
                var vertex = polygon[i];
                var edge = polygon[(i + 1) % polygon.Count] - vertex;
                double value = Cross(edge, a - vertex);
                double change = Cross(edge, direction);
                if (Math.Abs(change) <= Epsilon)
                {
                    if (value < 0) return false;
                }
                else
                {
                    double t = -value / change;
                    if (change > 0) lo = Math.Max(lo, t);
                    else hi = Math.Min(hi, t);
                    if (hi < lo) return false;
                }
            }
            return true;
        }

        private static double Dot(Point a, Point b) => a.Row * b.Row + a.Col * b.Col;
        private static double Cross(Point a, Point b) => a.Row * b.Col - a.Col * b.Row;
        private static bool Same(Point a, Point b) => Math.Abs(a.Row - b.Row) <= Epsilon && Math.Abs(a.Col - b.Col) <= Epsilon;
        private static Point Lerp(Point a, Point b, double t) => new Point(a.Row + (b.Row - a.Row) * t, a.Col + (b.Col - a.Col) * t);

        private readonly struct Point
        {
            public double Row { get; }
            public double Col { get; }
            public Point(double row, double col) { Row = row; Col = col; }
            public static Point operator -(Point a, Point b) => new Point(a.Row - b.Row, a.Col - b.Col);
        }
    }
}
