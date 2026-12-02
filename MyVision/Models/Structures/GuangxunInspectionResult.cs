using HalconDotNet;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace MyVision.Models.Structures;

public sealed class GuangxunInspectionResult
{
    public bool IsOk { get; private init; }
    public string Message { get; private init; }
    public double? Score { get; private init; }
    public double? Threshold { get; private init; }
    readonly List<(Point2d[] Points, string Label)> marks = new();
    public int MarkCount => marks.Count;

    internal static GuangxunInspectionResult Read(JsonElement data)
    {
        string status = data.GetProperty("status").GetString();
        if (status is not ("OK" or "NG")) throw new InvalidDataException("检测引擎返回未知判定：" + status);
        double? Number(string name) => data.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.Number
            ? item.GetDouble() : null;
        var result = new GuangxunInspectionResult
        {
            IsOk = status == "OK", Message = data.GetProperty("message").GetString() ?? status,
            Score = Number("score"), Threshold = Number("threshold")
        };
        foreach (var mark in data.GetProperty("marks").EnumerateArray())
        {
            var points = mark.GetProperty("points").EnumerateArray().Select(p => new Point2d(p[0].GetDouble(), p[1].GetDouble())).ToArray();
            if (points.Length == 0 || points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
                throw new InvalidDataException("检测引擎返回无效标记坐标。");
            result.marks.Add((points, mark.GetProperty("label").GetString() ?? ""));
        }
        return result;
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

    internal void Draw(Mat target, int rowOffset, int colOffset)
    {
        foreach (var (vertices, label) in marks)
        {
            var points = vertices.Select(p => new Point((int)Math.Round(p.X) + colOffset, (int)Math.Round(p.Y) + rowOffset)).ToArray();
            Cv2.Polylines(target, new[] { points }, true, Scalar.Red, 2);
            LocalizationCellInfo.DrawBoxedText(target, label.Length == 0 ? "NG" : label, points[0].X, points[0].Y,
                Scalar.White, Scalar.Red, .5, 1);
        }
    }
}
