using System;
using System.Globalization;
using System.Linq;
using HalconDotNet;
using OnnxLibary.GoldWire;
using OpenCvSharp;

namespace MyVision.Models.Structures;

public sealed class GoldWireInspectionResult : IDisposable
{
    readonly GoldWireComponentBatch batch;
    readonly bool[] isNg;
    internal GoldWireOverlay Overlay { get; }
    public Mat SegmentationMask { get; }
    public int ComponentCount => batch.Components.Length;
    public int NgCount { get; }
    public bool IsOk => NgCount == 0;

    internal GoldWireInspectionResult(Mat mask, GoldWireComponentBatch batch, double[] scores, double threshold)
    {
        if (batch.Components.Length != scores.Length || scores.Any(s => !double.IsFinite(s)))
            throw new InvalidOperationException("金线分类模型的输出与前景区域不匹配。");
        this.batch = batch;
        SegmentationMask = mask;
        isNg = scores.Select(score => score >= threshold).ToArray();
        NgCount = isNg.Count(value => value);
        Overlay = new GoldWireOverlay(batch.Components, scores, isNg);
    }

    public Mat CreateClassMask() => batch.CreateClassMask(isNg);
    public void Display(HWindow window, int rowOffset = 0, int columnOffset = 0) => Overlay.Display(window, rowOffset, columnOffset);

    public void Dispose()
    {
        batch.Dispose();
        SegmentationMask.Dispose();
    }
}

// Only managed contours and scores are retained when drawing saved inspection images.
internal sealed class GoldWireOverlay(GoldWireComponent[] components, double[] scores, bool[] isNg)
{
    string Label(int i) => "NG " + scores[i].ToString("0.000", CultureInfo.InvariantCulture);

    public void Display(HWindow window, int rowOffset, int columnOffset)
    {
        window.SetColor("green");
        window.SetDraw("margin");
        using var names = new HTuple("box_color", "shadow");
        using var values = new HTuple("red", "false");
        foreach (var component in components)
            foreach (var contour in component.Contours)
            {
                if (contour.Length == 0) continue;
                if (contour.Length == 1)
                {
                    double y = contour[0].Y + rowOffset, x = contour[0].X + columnOffset;
                    window.DispLine(y, x, y, x);
                    continue;
                }
                var closed = contour.Append(contour[0]);
                using var rows = new HTuple(closed.Select(p => p.Y + rowOffset).ToArray());
                using var cols = new HTuple(closed.Select(p => p.X + columnOffset).ToArray());
                HOperatorSet.GenContourPolygonXld(out var path, rows, cols);
                using (path) window.DispObj(path);
            }
        for (int i = 0; i < components.Length; i++)
            if (isNg[i])
            {
                var bounds = components[i].Bounds;
                window.DispText(Label(i), "image", bounds.Top + rowOffset, bounds.Left + columnOffset, "white", names, values);
            }
    }

    public void Draw(Mat canvas, int rowOffset, int columnOffset)
    {
        var offset = new Point(columnOffset, rowOffset);
        foreach (var component in components)
            foreach (var contour in component.Contours)
            {
                if (contour.Length == 0) continue;
                var start = contour[0] + offset;
                if (contour.Length == 1)
                    Cv2.Circle(canvas, start, 0, Scalar.LimeGreen, -1);
                else
                    Cv2.DrawContours(canvas, new[] { contour }, 0, Scalar.LimeGreen, 1, offset: offset);
            }
        for (int i = 0; i < components.Length; i++)
            if (isNg[i])
            {
                var bounds = components[i].Bounds;
                LocalizationCellInfo.DrawBoxedText(canvas, Label(i), bounds.Left + columnOffset, bounds.Top + rowOffset,
                    Scalar.White, Scalar.Red, 0.5, 1);
            }
    }
}
