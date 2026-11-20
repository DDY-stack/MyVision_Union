using HalconDotNet;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MyVision.Models.Structures
{
    public static class CalibrationTrajectoryOverlay
    {
        // Coordinates are full-image match centers, in accepted acquisition order.
        // The trajectory stays open; the final point is not connected back to the first.
        public static void Draw(HWindow window, IReadOnlyList<CalibrationPoint> points)
        {
            if (window == null || points == null || points.Count == 0) return;

            string draw = window.GetDraw();
            double lineWidth = window.GetLineWidth();
            string font = window.GetFont();
            using var lineStyle = window.GetLineStyle();
            window.GetRgb(out HTuple red, out HTuple green, out HTuple blue);
            using (red) using (green) using (blue)
            {
                try
                {
                    window.GetPart(out int row1, out int col1, out int row2, out int col2);
                    window.GetWindowExtents(out _, out _, out int width, out int height);
                    double pixelSize = Math.Max((row2 - row1 + 1.0) / Math.Max(1, height),
                        (col2 - col1 + 1.0) / Math.Max(1, width));
                    window.SetDraw("margin");
                    window.SetLineWidth(2);
                    using (var solid = new HTuple()) window.SetLineStyle(solid);
                    window.SetFont("Arial-14");

                    if (points.Count >= 2)
                    {
                        using var rows = new HTuple(points.Select(p => p.Row).ToArray());
                        using var cols = new HTuple(points.Select(p => p.Column).ToArray());
                        HOperatorSet.GenContourPolygonXld(out HObject path, rows, cols);
                        using (path)
                        {
                            window.SetColor("cyan");
                            window.DispObj(path);
                        }
                    }

                    using var textNames = new HTuple("box_color", "shadow");
                    using var textValues = new HTuple("black", "false");
                    for (int i = 0; i < points.Count; i++)
                    {
                        var point = points[i];
                        string color = i == points.Count - 1 ? "yellow" : "green";
                        window.SetColor(color);
                        HOperatorSet.GenCircle(out HObject circle, point.Row, point.Column, 6 * pixelSize);
                        using (circle) window.DispObj(circle);
                        HOperatorSet.GenCrossContourXld(out HObject cross, point.Row, point.Column,
                            9 * pixelSize, Math.PI / 4);
                        using (cross) window.DispObj(cross);
                        window.DispText(point.Index.ToString(CultureInfo.InvariantCulture), "image",
                            (int)Math.Round(point.Row + 10 * pixelSize), (int)Math.Round(point.Column + 10 * pixelSize),
                            color, textNames, textValues);
                    }
                }
                finally
                {
                    window.SetDraw(draw);
                    window.SetLineWidth(lineWidth);
                    window.SetLineStyle(lineStyle);
                    window.SetRgb(red, green, blue);
                    window.SetFont(font);
                }
            }
        }
    }
}
