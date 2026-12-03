using HalconDotNet;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;

namespace MyVision.Models.Structures;

public sealed class GuangxunInspectionResult
{
    public bool IsOk { get; }
    public string Message { get; }
    public double? Score { get; }
    public double? Threshold { get; }
    readonly List<(Point[] Points, string Label)> marks = new();
    public int MarkCount => marks.Count;
    public IReadOnlyList<(Point[] Points, string Label)> Marks => marks.AsReadOnly();
    public GuangxunInspectionResult(bool isOk, string message, double? score = null, double? threshold = null)
    { IsOk = isOk; Message = message; Score = score; Threshold = threshold; }

    public void AddMark(IEnumerable<Point> points, string label)
    {
        var vertices = points.ToArray();
        if (vertices.Length == 0 || vertices.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
            throw new InvalidDataException("无效的检测标记坐标。");
        marks.Add((vertices, label ?? ""));
    }
    public void Display(HWindow window, int rowOffset = 0, int colOffset = 0)
    {
        if (marks.Count == 0) return;
        window.SetColor("red");
        foreach (var (points, label) in marks)
        {
            var closed = points.Append(points[0]);
            using var rows = new HTuple(closed.Select(p => p.Y + rowOffset).ToArray());
            using var columns = new HTuple(closed.Select(p => p.X + colOffset).ToArray());
            HOperatorSet.GenContourPolygonXld(out var contour, rows, columns);
            using (contour) window.DispObj(contour);
            if (label.Length > 0)
                window.DispText(label, "image", points[0].Y + rowOffset, points[0].X + colOffset, "red", "box", "false");
        }
    }
}
