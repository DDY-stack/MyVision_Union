using HalconDotNet;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace MyVision.Models.Guangxun;

internal sealed partial class NativeComponentModel
{
    static HTuple MatchBack(HObject reference, ComponentFrame normal, HObject observed)
    {
        using var coarse = GxRegistration.Match(reference, observed, 10, requireBoardSupport: true);
        // The coarse HALCON homography is estimated on a scaled image. A few
        // pixels of residual error matter for the smallest component bodies.
        // Refine using small, distinctive full-resolution neighborhoods.
        const int size = 35, radius = 6;
        if (Math.Min(normal.W, normal.H) < 256) return new HTuple(coarse.DArr);
        using var gray = GxRegistration.Gray(observed);
        using var aligned = GxRegistration.Warp(gray, coarse, normal.W, normal.H);
        var pixels = new ComponentFrame(aligned);
        var samples = new List<Correspondence>();
        for (int row = 1; row <= 5; row++)
            for (int col = 1; col <= 6; col++)
            {
                int x = col * (normal.W - size) / 7, y = row * (normal.H - size) / 6;
                var patch = Patch(normal, x, y, size, size);
                double average = patch.Average(v => (double)v);
                if (patch.Average(v => (v - average) * (v - average)) < 36) continue;
                int n = size + 2 * radius, stride = 1 + 2 * radius;
                var scores = ComponentFeatures.Correlate(Patch(pixels, x - radius, y - radius, n, n), n, n, patch, size, size);
                float best = scores.Max();
                if (best < .75f) continue;
                int index = Array.IndexOf(scores, best), px = index % stride, py = index / stride;
                if (px == 0 || py == 0 || px == stride - 1 || py == stride - 1) continue;
                double Parabola(float left, float right)
                {
                    double divisor = 2 * (left + right - 2 * best);
                    return Math.Abs(divisor) < 1e-6 ? 0 : Math.Clamp((left - right) / divisor, -.5, .5);
                }
                double dx = px - radius + Parabola(scores[index - 1], scores[index + 1]);
                double dy = py - radius + Parabola(scores[index - stride], scores[index + stride]);
                var dst = new Point(x + (size - 1) * .5, y + (size - 1) * .5);
                samples.Add(new(dst + new Vector(dx, dy), dst));
            }
        if (samples.Count < 8) return new HTuple(coarse.DArr);
        static HTuple Solve(Correspondence[] points)
        {
            using var rows = new HTuple(points.Select(p => p.Observed.Y).ToArray());
            using var cols = new HTuple(points.Select(p => p.Observed.X).ToArray());
            using var targetRows = new HTuple(points.Select(p => p.Reference.Y).ToArray());
            using var targetCols = new HTuple(points.Select(p => p.Reference.X).ToArray());
            using var ones = new HTuple(Enumerable.Repeat(1d, points.Length).ToArray());
            HOperatorSet.HomVectorToProjHomMat2d(rows, cols, ones, targetRows, targetCols, ones, "normalized_dlt", out var correction);
            return correction;
        }
        try
        {
            using var initial = Solve(samples.ToArray());
            var good = samples.Where(p => (GxRegistration.Map(initial, p.Observed) - p.Reference).Length < 1.5).ToArray();
            if (good.Length < 8 || good.Select(p => ((int)(p.Reference.X * 2 / normal.W), (int)(p.Reference.Y * 2 / normal.H))).Distinct().Count() < 4)
                return new HTuple(coarse.DArr);
            using var final = Solve(good);
            if (GxRegistration.Corners(normal.W, normal.H).Any(p => (GxRegistration.Map(final, p) - p).Length > 2 * radius))
                return new HTuple(coarse.DArr);
            return GxRegistration.Product(final, coarse);
        }
        catch (HalconException) { return new HTuple(coarse.DArr); }
    }
}
