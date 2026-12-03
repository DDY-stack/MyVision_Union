using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using HalconDotNet;

namespace MyVision.Models.Guangxun;

internal sealed class GxBoard : IDisposable
{
    internal readonly Point[] Polygon;
    internal readonly List<Point[]> Shields = new();
    internal readonly HTuple ToBoard;
    internal readonly int Width, Height;
    internal GxBoard(HObject reference, string annotation, string label = "detect")
    {
        var size = GxRegistration.Size(reference);
        if (string.IsNullOrWhiteSpace(annotation))
        {
            (Width, Height) = size; Polygon = GxRegistration.Corners(Width, Height); ToBoard = GxRegistration.Identity(); return;
        }
        using var json = JsonDocument.Parse(File.ReadAllText(annotation));
        foreach (var shape in json.RootElement.GetProperty("shapes").EnumerateArray())
        {
            string name = shape.GetProperty("label").GetString();
            if (name != label && name != "shield") continue;
            var points = shape.GetProperty("points").EnumerateArray().Select(p => new Point(p[0].GetDouble(), p[1].GetDouble())).ToArray();
            if (points.Length == 2 && shape.TryGetProperty("shape_type", out var type) && type.GetString() == "rectangle")
                points = new[] { points[0], new Point(points[1].X, points[0].Y), points[1], new Point(points[0].X, points[1].Y) };
            if (points.Length < 3 || points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))) throw new InvalidDataException("检测区多边形无效。");
            if (name == "shield") Shields.Add(points);
            else if (Polygon == null) Polygon = points;
        }
        if (Polygon == null) throw new InvalidDataException("标注缺少检测区 " + label);
        using var rows = new HTuple(Polygon.Select(p => p.Y).ToArray()); using var cols = new HTuple(Polygon.Select(p => p.X).ToArray());
        HOperatorSet.GenContourPolygonXld(out var contour, rows, cols);
        using var ownContour = contour;
        HOperatorSet.SmallestRectangle2Xld(contour, out var r, out var c, out var phi, out var l1, out var l2);
        Point[] box;
        using (r) using (c) using (phi) using (l1) using (l2)
        {
            var center = new Point(c.D, r.D);
            Vector v = new(Math.Cos(phi.D) * l1.D, -Math.Sin(phi.D) * l1.D);
            Vector u = new(Math.Sin(phi.D) * l2.D, Math.Cos(phi.D) * l2.D);
            box = new[] { center - v - u, center + v - u, center + v + u, center - v + u };
        }
        if (Polygon.Length == 3)
        {
            var lo = new Point(Polygon.Min(p => p.X), Polygon.Min(p => p.Y)); var hi = new Point(Polygon.Max(p => p.X), Polygon.Max(p => p.Y));
            box = new[] { lo, new Point(hi.X, lo.Y), hi, new Point(lo.X, hi.Y) };
        }
        int start = Array.IndexOf(box, box.OrderBy(p => p.X + p.Y).ThenBy(p => p.Y).First());
        var quad = Enumerable.Range(0, 4).Select(i => box[(i + start) % 4]).ToArray();
        Width = (int)Math.Round((quad[1] - quad[0]).Length); Height = (int)Math.Round((quad[3] - quad[0]).Length);
        if (Width < 2 || Height < 2) throw new InvalidDataException("检测区尺寸太小。");
        var output = GxRegistration.Corners(Width, Height);
        using var x = new HTuple(quad.Select(p => p.Y).ToArray()); using var y = new HTuple(quad.Select(p => p.X).ToArray());
        using var xx = new HTuple(output.Select(p => p.Y).ToArray()); using var yy = new HTuple(output.Select(p => p.X).ToArray());
        using var ones = new HTuple(new double[] { 1, 1, 1, 1 });
        HOperatorSet.HomVectorToProjHomMat2d(x, y, ones, xx, yy, ones, "normalized_dlt", out ToBoard);
    }
    internal HObject Mask(IEnumerable<Point[]> polygons, int top, int left, int width, int height)
    {
        HOperatorSet.GenEmptyRegion(out var union);
        try
        {
            foreach (var poly in polygons)
            {
                var points = poly.Select(p => GxRegistration.Map(ToBoard, p)).ToArray();
                using var rows = new HTuple(points.Select(p => p.Y - top).ToArray()); using var cols = new HTuple(points.Select(p => p.X - left).ToArray());
                HOperatorSet.GenRegionPolygonFilled(out var part, rows, cols);
                using (part) { HOperatorSet.Union2(union, part, out var next); union.Dispose(); union = next; }
            }
            HOperatorSet.RegionToBin(union, out var mask, 255, 0, width, height); return mask;
        }
        finally { union.Dispose(); }
    }
    public void Dispose() => ToBoard.Dispose();
}
