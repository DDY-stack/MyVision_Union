using HalconDotNet;
using MyVision.Models.Structures;
using System.IO;

internal static class TrajectoryOverlayChecks
{
    internal static void Run(Action<bool, string> require)
    {
        using var window = new HWindow(0, 0, 320, 280, IntPtr.Zero, "buffer", "");
        window.SetPart(0, 0, 279, 319);
        var points = new[]
        {
            Point(1, 40, 40), Point(2, 40, 160), Point(3, 40, 280),
            Point(4, 140, 280), Point(5, 140, 160), Point(6, 140, 40),
            Point(7, 240, 40), Point(8, 240, 160)
        };

        window.ClearWindow();
        CalibrationTrajectoryOverlay.Draw(window, Array.Empty<CalibrationPoint>());
        using (var empty = Snapshot(window))
            require(Black(empty, 40, 40), "empty trajectory draws no calibration marker");

        CalibrationTrajectoryOverlay.Draw(window, points.Take(1).ToArray());
        using (var first = Snapshot(window))
            require(Yellow(first, 40, 40), "first calibration point is highlighted as current");

        window.ClearWindow();
        window.SetDraw("fill");
        window.SetLineWidth(5);
        window.SetColor("magenta");
        using (var dash = new HTuple(5, 3)) window.SetLineStyle(dash);
        string originalFont = window.GetFont();
        CalibrationTrajectoryOverlay.Draw(window, points);
        window.GetRgb(out HTuple red, out HTuple green, out HTuple blue);
        using (red) using (green) using (blue)
        using (var restoredDash = window.GetLineStyle())
            require(window.GetDraw() == "fill" && window.GetLineWidth() == 5
                && red.I == 255 && green.I == 0 && blue.I == 255
                && restoredDash.ToDArr().SequenceEqual(new[] { 5.0, 3.0 }) && window.GetFont() == originalFont,
                "trajectory drawing restores the window draw mode, width, color, dash and font");
        using (var eighth = Snapshot(window))
        {
            require(points.Take(7).All(p => Green(eighth, (int)p.Row, (int)p.Column)),
                "eighth frame still displays every preceding calibration point");
            require(Yellow(eighth, 240, 160), "eighth point is highlighted as current");
            require(Enumerable.Range(1, points.Length - 1).All(i => Cyan(eighth,
                (int)((points[i - 1].Row + points[i].Row) / 2),
                (int)((points[i - 1].Column + points[i].Column) / 2))),
                "eighth frame contains all seven chronological connecting segments");
            require(Black(eighth, 190, 130), "trajectory remains open without a closing segment to point one");
            HOperatorSet.WriteImage(eighth, "png", 0, Path.Combine(AppContext.BaseDirectory, "calibration-trajectory-eight.png"));
        }

        window.ClearWindow();
        var nine = points.Append(Point(9, 240, 280)).ToArray();
        CalibrationTrajectoryOverlay.Draw(window, nine);
        using (var completed = Snapshot(window))
        {
            require(nine.Take(8).All(p => Green(completed, (int)p.Row, (int)p.Column))
                && Yellow(completed, 240, 280) && Cyan(completed, 240, 220),
                "completed trajectory retains all nine points and its final connection");
        }
    }

    static CalibrationPoint Point(int index, double row, double col) =>
        new() { Index = index, Row = row, Column = col };

    static HObject Snapshot(HWindow window)
    {
        HOperatorSet.DumpWindowImage(out HObject image, window);
        return image;
    }

    static int[] Pixel(HObject image, int row, int col)
    {
        HOperatorSet.GetGrayval(image, row, col, out HTuple rgb);
        using (rgb) return rgb.ToIArr();
    }

    static bool Black(HObject image, int row, int col) => Pixel(image, row, col).All(v => v < 30);
    static bool Green(HObject image, int row, int col)
    {
        var c = Pixel(image, row, col);
        return c.Length == 3 && c[0] < 50 && c[1] > 180 && c[2] < 50;
    }
    static bool Yellow(HObject image, int row, int col)
    {
        var c = Pixel(image, row, col);
        return c.Length == 3 && c[0] > 180 && c[1] > 180 && c[2] < 50;
    }
    static bool Cyan(HObject image, int row, int col)
    {
        var c = Pixel(image, row, col);
        return c.Length == 3 && c[0] < 50 && c[1] > 180 && c[2] > 180;
    }
}
