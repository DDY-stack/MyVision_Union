using HalconDotNet;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;

namespace MyVision.Models.Guangxun;

internal sealed partial class NativeComponentModel
{
    readonly record struct Correspondence(Point Observed, Point Reference);
    readonly record struct Similarity(double A, double B, double Tx, double Ty)
    {
        internal Point Apply(Point p) => new(A * p.X - B * p.Y + Tx, B * p.X + A * p.Y + Ty);
        internal HTuple Matrix() => new(new double[] { A, B, Ty, -B, A, Tx, 0, 0, 1 });
    }

    // The two long front views contain repeating components. An isolated
    // feature match can put a defect on the neighboring component.
    static HTuple MatchFront(HObject reference, HObject observed)
    {
        var (refW, refH) = GxRegistration.Size(reference);
        var (obsW, obsH) = GxRegistration.Size(observed);
        if (Math.Abs((double)obsW / obsH * refH / refW - 1) > .12)
            throw new InvalidDataException("正面图长宽比与当前视图不匹配");
        int w = Math.Min(2160, Math.Min(refW, obsW));
        int h = Math.Max(1, (int)Math.Round(refH * (double)w / refW));
        int oh = Math.Max(1, (int)Math.Round(obsH * (double)w / obsW));
        int tw = Math.Max(16, (int)Math.Round(.10 * w)), th = Math.Max(16, (int)Math.Round(.40 * h));
        if (tw > w || th > Math.Min(h, oh)) throw new InvalidDataException("正面图过小，无法匹配元件");
        var normal = GrayFrame(reference, w, h);
        var current = GrayFrame(observed, w, oh);
        var pairs = new List<Correspondence>();
        int rx = (int)Math.Round(.08 * w), ry = (int)Math.Round(.22 * h);
        for (int row = 0; row < 3; row++)
            for (int col = 0; col < 10; col++)
            {
                int x = col * (w - tw) / 9, y = row * (h - th) / 2;
                var patch = Patch(normal, x, y, tw, th);
                double avg = patch.Average(v => (double)v);
                if (patch.Average(v => (v - avg) * (v - avg)) < 64) continue;
                int sx = Math.Max(0, x - rx), sy = Math.Max(0, y - ry);
                int sw = Math.Min(w, x + tw + rx) - sx, sh = Math.Min(oh, y + th + ry) - sy;
                if (sw < tw || sh < th) continue;
                var scores = ComponentFeatures.Correlate(Patch(current, sx, sy, sw, sh), sw, sh, patch, tw, th);
                float best = scores.Max();
                if (best < .58) continue;
                int i = Array.IndexOf(scores, best), nx = sw - tw + 1, px = i % nx, py = i / nx;
                int r = Math.Max(3, Math.Min(tw, th) / 12);
                for (int yy = Math.Max(0, py - r); yy <= Math.Min(sh - th, py + r); yy++)
                    Array.Fill(scores, -1f, yy * nx + Math.Max(0, px - r), Math.Min(nx - 1, px + r) - Math.Max(0, px - r) + 1);
                if (best - scores.Max() < .035) continue;
                pairs.Add(new(new Point(sx + px + tw * .5, sy + py + th * .5), new Point(x + tw * .5, y + th * .5)));
            }
        if (pairs.Count < 6) throw new InvalidDataException($"正面图可区分的局部匹配过少（{pairs.Count}）");

        // At most 30 patches: all two-point hypotheses fit comfortably. This
        // avoids changing the result with the order of random RANSAC samples.
        var support = Array.Empty<Correspondence>();
        double tolerance = Math.Max(2, w * .0025), lowestError = double.PositiveInfinity;
        for (int j = 0; j < pairs.Count; j++)
            for (int i = 0; i < j; i++)
            {
                if ((pairs[i].Observed - pairs[j].Observed).LengthSquared < 1) continue;
                var candidate = FitSimilarity(new[] { pairs[i], pairs[j] });
                var inliers = pairs.Where(p => (candidate.Apply(p.Observed) - p.Reference).Length <= tolerance).ToArray();
                double error = inliers.Sum(p => (candidate.Apply(p.Observed) - p.Reference).LengthSquared);
                if (inliers.Length > support.Length || inliers.Length == support.Length && error < lowestError)
                    (support, lowestError) = (inliers, error);
            }
        if (support.Length < 6 || support.Length < .55 * pairs.Count ||
            support.Select(p => Math.Min(2, (int)(3 * p.Reference.X / w))).Distinct().Count() != 3 ||
            support.Max(p => p.Reference.X) - support.Min(p => p.Reference.X) < .64 * w)
            throw new InvalidDataException("正面图左、中、右的一致匹配不足");
        var fitted = FitSimilarity(support);
        double scale = Math.Sqrt(fitted.A * fitted.A + fitted.B * fitted.B);
        if (scale < .94 || scale > 1.06 || Math.Abs(Math.Atan2(fitted.B, fitted.A)) > .10)
            throw new InvalidDataException("正面图配准超出允许尺度或角度");
        using var fittedMatrix = fitted.Matrix();
        using var toSmall = new HTuple(new double[] { (double)oh / obsH, 0, 0, 0, (double)w / obsW, 0, 0, 0, 1 });
        using var toReference = new HTuple(new double[] { (double)refH / h, 0, 0, 0, (double)refW / w, 0, 0, 0, 1 });
        using var toSmallReference = GxRegistration.Product(fittedMatrix, toSmall);
        return GxRegistration.Product(toReference, toSmallReference);
    }

    static ComponentFrame GrayFrame(HObject image, int width, int height)
    {
        using var gray = GxRegistration.Gray(image);
        HOperatorSet.ZoomImageSize(gray, out var scaled, width, height, "constant");
        using (scaled) return new(scaled);
    }

    static float[] Patch(ComponentFrame pixels, int x, int y, int w, int h)
    {
        var values = new float[w * h];
        for (int row = 0; row < h; row++)
            for (int col = 0; col < w; col++)
                values[row * w + col] = pixels.GrayPixels[(y + row) * pixels.W + x + col];
        return values;
    }

    static Similarity FitSimilarity(Correspondence[] pairs)
    {
        var a = new Point(pairs.Average(p => p.Observed.X), pairs.Average(p => p.Observed.Y));
        var b = new Point(pairs.Average(p => p.Reference.X), pairs.Average(p => p.Reference.Y));
        double dot = 0, cross = 0, variance = 0;
        foreach (var p in pairs)
        {
            Vector src = p.Observed - a, dst = p.Reference - b;
            dot += Vector.Multiply(src, dst);
            cross += Vector.CrossProduct(src, dst);
            variance += src.LengthSquared;
        }
        double cosine = dot / variance, sine = cross / variance;
        return new(cosine, sine, b.X - cosine * a.X + sine * a.Y, b.Y - sine * a.X - cosine * a.Y);
    }
}
