using HalconDotNet;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;

namespace MyVision.Models.Guangxun;

internal sealed class NativeComponentSilver
{
    readonly int width, height, halfWidth, halfHeight;
    readonly byte[] pcbMask, clean;
    readonly double[] envelope;
    readonly Point[][] bands;
    readonly double[] limits;
    readonly int[] crop;

    internal NativeComponentSilver(string template, string path, int w, int h)
    {
        using var zip = ZipFile.OpenRead(path);
        if (NativeNumpy.Read(zip, "version").Doubles().Single() != 1) throw new InvalidDataException("未知的银胶标定版本");
        using var input = File.OpenRead(template);
        string hash = Convert.ToHexString(SHA256.HashData(input));
        if (!string.Equals(hash, NativeNumpy.Read(zip, "template_sha256").Text(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("银胶标定与元件模板不匹配");
        if (!NativeNumpy.Read(zip, "board_shape").Doubles().SequenceEqual(new double[] { h, w }))
            throw new InvalidDataException("银胶标定与板图尺寸不匹配");
        width = w; height = h; halfWidth = (int)Math.Round(w * .5); halfHeight = (int)Math.Round(h * .5);
        byte[] Bytes(string key, params int[] shape)
        {
            var a = NativeNumpy.Read(zip, key);
            if (!a.Shape.SequenceEqual(shape) || a.Descriptor is not ("|u1" or "|b1")) throw new InvalidDataException("银胶标定数组无效：" + key);
            return a.Data;
        }
        pcbMask = Bytes("pcb_mask", halfHeight, halfWidth);
        // Some calibration exports keep their clean-image envelope in signed 16 bits.
        var env = NativeNumpy.Read(zip, "pcb_envelope");
        if (!env.Shape.SequenceEqual(new[] { halfHeight, halfWidth })) throw new InvalidDataException("银胶基准掩码尺寸不匹配");
        envelope = env.Doubles();
        var polys = NativeNumpy.Read(zip, "polygons");
        if (polys.Shape.Length != 3 || polys.Shape[1] != 4 || polys.Shape[2] != 2) throw new InvalidDataException("银胶边缘四边形格式不符");
        var coords = polys.Doubles();
        bands = Enumerable.Range(0, polys.Shape[0]).Select(i => Enumerable.Range(0, 4).Select(j => new Point(coords[i * 8 + j * 2], coords[i * 8 + j * 2 + 1])).ToArray()).ToArray();
        limits = NativeNumpy.Read(zip, "limits").Doubles();
        if (limits.Length != bands.Length || limits.Any(n => !double.IsFinite(n))) throw new InvalidDataException("银胶标定阈值不完整");
        crop = NativeNumpy.Read(zip, "crop").Doubles().Select(n => checked((int)n)).ToArray();
        if (crop.Length != 4 || crop[0] < 0 || crop[1] < 0 || crop[2] > w || crop[3] > h || crop[2] <= crop[0] || crop[3] <= crop[1])
            throw new InvalidDataException("银胶标定裁剪区超界");
        clean = Bytes("clean", crop[3] - crop[1], crop[2] - crop[0], 3);
    }

    internal IEnumerable<(Point[] Points, string Label)> Measure(HObject aligned, ComponentFrame frame, HTuple inverse, int inputW, int inputH, int areaLimit)
    {
        if (areaLimit < 100 || areaLimit > 800) throw new InvalidDataException("银胶面积阈值须在 100 到 800 像素之间");
        var marks = new List<(Point[], string)>();
        var raw = new byte[halfWidth * halfHeight];
        HOperatorSet.ZoomImageSize(aligned, out var half, halfWidth, halfHeight, "weighted");
        using var reduced = half;
        var small = new ComponentFrame(reduced);
        var a = inverse.DArr;
        bool Visible(double x, double y)
        {
            double d = a[6] * y + a[7] * x + a[8];
            return NativeComponentModel.IsVisible(new Point((a[3] * y + a[4] * x + a[5]) / d, (a[0] * y + a[1] * x + a[2]) / d), inputW, inputH);
        }
        for (int y = 0; y < halfHeight; y++)
            for (int x = 0; x < halfWidth; x++)
            {
                int i = y * halfWidth + x;
                if (pcbMask[i] == 0 || !Visible(2 * x, 2 * y) || !Visible(Math.Min(width - 1, 2 * x + 1), Math.Min(height - 1, 2 * y + 1))) continue;
                int r = small.R[i], g = small.G[i], b = small.B[i], v = Math.Min(r, Math.Min(g, b));
                if (v >= 132 && v >= .64 * Math.Max(r, Math.Max(g, b)) && v - envelope[i] >= 42) raw[i] = 255;
            }
        using (var im = ComponentFeatures.Image(raw, halfWidth, halfHeight))
        {
            HOperatorSet.Threshold(im, out var region, 1, 255);
            using (region)
            {
                // Field calibration uses this 5x5 ellipse with one pixel at each tip.
                using var rows = new HTuple(new[] { -2, -1, 0, 1, 2 });
                using var starts = new HTuple(new[] { 0, -2, -2, -2, 0 }); using var ends = new HTuple(new[] { 0, 2, 2, 2, 0 });
                HOperatorSet.GenRegionRuns(out var element, rows, starts, ends);
                using (element)
                {
                    HOperatorSet.Closing(region, element, out var closed);
                    using (closed)
                    {
                        foreach (var blob in Groups(closed, region))
                        {
                            var q = blob.Box;
                            if (blob.Count >= 70 && Math.Min(q.Width, q.Height) >= 6 && blob.Count >= .08 * q.Width * q.Height)
                                marks.Add((NativeComponentModel.Corners(q.X * 2, q.Y * 2, (q.X + q.Width) * 2, (q.Y + q.Height) * 2), $"PCB 银胶或异物 {blob.Count * 4} px"));
                        }
                    }
                }
            }
        }
        if (bands.Length == 0) return marks;
        var values = new byte[width * height];
        for (int i = 0; i < values.Length; i++) values[i] = frame.Value(i);
        using var minImage = ComponentFeatures.Image(values, width, height);
        var local = bands.Length > 4 ? LocalDifference(frame) : Array.Empty<int>();
        double factor = Math.Clamp(Math.Sqrt(areaLimit / 200d), .75, 1.5);
        for (int i = 0; i < bands.Length; i++)
        {
            var poly = bands[i];
            string reason = null;
            if (poly.Any(p => !Visible(p.X, p.Y))) reason = "边缘检测区未完整入镜";
            else if (i >= 4 && local == null) reason = "元件局部配准不足";
            else if (LineScore(minImage, poly) >= limits[i] * factor) reason = "边缘连续亮痕";
            else if (i >= 4 && local[i - 4] >= areaLimit) reason = "边缘银胶候选";
            if (reason != null) marks.Add((poly, $"E{i + 1} {reason}"));
        }
        return marks;
    }

    static List<(Int32Rect Box, int Count)> Groups(HObject joined, HObject original)
    {
        var result = new List<(Int32Rect, int)>();
        HOperatorSet.Connection(joined, out var components);
        using (components)
        {
            int count = components.CountObj();
            for (int i = 1; i <= count; i++)
            {
                using var component = components.SelectObj(i);
                HOperatorSet.Intersection(component, original, out var measured);
                using (measured)
                {
                    HOperatorSet.AreaCenter(measured, out var area, out var row, out var col);
                    using (area) using (row) using (col)
                    {
                        if (area.Length == 0 || area.D < 1) continue;
                        HOperatorSet.SmallestRectangle1(component, out var y0, out var x0, out var y1, out var x1);
                        using (y0) using (x0) using (y1) using (x1)
                            result.Add((new Int32Rect(x0.I, y0.I, x1.I - x0.I + 1, y1.I - y0.I + 1), area.I));
                    }
                }
            }
        }
        return result;
    }

    static byte[] BytePixels(HObject image, int count)
    {
        using var im = new HImage(image);
        var ptr = im.GetImagePointer1(out string _, out _, out _);
        var array = new byte[count]; Marshal.Copy(ptr, array, 0, count); return array;
    }

    static double LineScore(HObject minImage, Point[] original)
    {
        var q = original;
        if ((q[1] - q[0]).Length > (q[3] - q[0]).Length) q = new[] { q[1], q[2], q[3], q[0] };
        int w = (int)Math.Round((q[1] - q[0]).Length), h = (int)Math.Round((q[3] - q[0]).Length);
        if (w < 1 || h < 60) return -1;
        const int margin = 24;
        using var r = new HTuple(q.Select(p => p.Y).ToArray()); using var c = new HTuple(q.Select(p => p.X).ToArray());
        using var tr = new HTuple(new[] { 0d, 0, h - 1d, h - 1d }); using var tc = new HTuple(new[] { (double)margin, margin + w - 1, margin + w - 1, margin });
        using var e = new HTuple();
        HOperatorSet.VectorToProjHomMat2d(r, c, tr, tc, "normalized_dlt", e, e, e, e, e, e, out var matrix, out var cov);
        using var ownMatrix = matrix; using var ownCov = cov;
        using var strip = GxRegistration.Warp(minImage, matrix, w + 2 * margin, h);
        var weights = Enumerable.Range(-2, 5).Select(i => Math.Exp(-i * i / (2 * 1.2 * 1.2))).ToArray();
        using var kernel = new HTuple(new object[] { 5, 5, weights.Sum() * weights.Sum() }
            .Concat(weights.SelectMany(y => weights.Select(x => (object)(y * x)))).ToArray());
        HOperatorSet.ConvertImageType(strip, out var realStrip, "real");
        using var source = realStrip;
        HOperatorSet.ConvolImage(source, out var filtered, kernel, "mirrored");
        using var realFiltered = filtered;
        HOperatorSet.ConvertImageType(realFiltered, out var smoothed, "byte");
        using var smooth = smoothed;
        HOperatorSet.GrayOpeningRect(smooth, out var baseImage, 1, 31);
        using var background = baseImage;
        HOperatorSet.SubImage(smooth, background, out var contrast, 1, 0);
        using var difference = contrast;
        HOperatorSet.GrayDilationRect(difference, out var dilated, 1, 9);
        using var high = dilated;
        var pixels = BytePixels(high, (w + 2 * margin) * h);
        int count = h / 12;
        var blocks = new double[count, w]; var samples = new byte[12]; var five = new double[5];
        for (int section = 0; section < count; section++) for (int x = 0; x < w; x++)
        {
            for (int k = 0; k < 12; k++) samples[k] = pixels[(section * 12 + k) * (w + margin * 2) + x + margin];
            Array.Sort(samples); blocks[section, x] = (samples[5] + samples[6]) * .5;
        }
        double best = -1;
        for (int y = 0; y <= count - 5; y++) for (int x = 0; x < w; x++)
        {
            for (int k = 0; k < 5; k++) five[k] = blocks[y + k, x];
            Array.Sort(five); best = Math.Max(best, five[1]);
        }
        return best;
    }

    int[] LocalDifference(ComponentFrame frame)
    {
        int x0 = crop[0], y0 = crop[1], w = crop[2] - x0, h = crop[3] - y0;
        var red = new byte[w * h]; var green = new byte[w * h]; var blue = new byte[w * h];
        var observed = new byte[w * h]; var cleanValue = new byte[w * h]; var observedValue = new byte[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
        {
            int i = y * w + x, j = (y + y0) * frame.W + x + x0;
            byte b = clean[i * 3], g = clean[i * 3 + 1], r = clean[i * 3 + 2];
            red[i] = r; green[i] = g; blue[i] = b; observed[i] = frame.Gray(j);
            cleanValue[i] = Math.Min(b, Math.Min(g, r)); observedValue[i] = frame.Value(j);
        }
        using var rPlane = ComponentFeatures.Image(red, w, h); using var gPlane = ComponentFeatures.Image(green, w, h); using var bPlane = ComponentFeatures.Image(blue, w, h);
        HOperatorSet.Compose3(rPlane, gPlane, bPlane, out var cleanRgb);
        using var cleanColor = cleanRgb;
        using var refGray = GxRegistration.Gray(cleanColor); using var obsGray = ComponentFeatures.Image(observed, w, h);
        using var cleanIm = ComponentFeatures.Image(cleanValue, w, h); using var obsIm = ComponentFeatures.Image(observedValue, w, h);
        // The local silver calibration allows rigid motion; HALCON NCC supplies
        // translation and in-plane rotation with the same 0.80 acceptance threshold.
        int mx = Math.Max(1, w / 10), my = Math.Max(1, h / 10);
        HOperatorSet.GenRectangle1(out var center, my, mx, h - 1 - my, w - 1 - mx);
        using var roi = center;
        HOperatorSet.ReduceDomain(refGray, roi, out var reduced);
        using var template = reduced;
        HOperatorSet.CreateNccModel(template, "auto", -.12, .24, "auto", "use_polarity", out var model);
        using var id = model;
        try
        {
            HOperatorSet.FindNccModel(obsGray, id, -.12, .24, .8, 1, .5, "true", 0, out var r, out var c, out var angle, out var score);
            using (r) using (c) using (angle) using (score)
            {
                if (score.Length == 0) return null;
                HOperatorSet.VectorAngleToRigid(r.D, c.D, angle.D, (h - 1) / 2d, (w - 1) / 2d, 0, out var t);
                using var transform = t;
                using var map = new HTuple(t.DArr.Concat(new[] { 0d, 0, 1 }).ToArray());
                using var registered = GxRegistration.Warp(obsIm, map, w, h);
                HOperatorSet.GaussFilter(cleanIm, out var normal, 3); using var smoothRef = normal;
                HOperatorSet.GaussFilter(registered, out var current, 3); using var smoothInput = current;
                HOperatorSet.GrayDilationShape(smoothRef, out var bound, 7, 7, "octagon"); using var envelope = bound;
                var a = BytePixels(smoothInput, w * h); var b = BytePixels(envelope, w * h);
                for (int i = 0; i < a.Length; i++) a[i] = (byte)(a[i] >= 64 && a[i] - b[i] >= 24 ? 255 : 0);
                using var im = ComponentFeatures.Image(a, w, h);
                HOperatorSet.Threshold(im, out var marked, 1, 255); using var evidence = marked;
                return bands.Skip(4).Select(poly =>
                {
                    using var rows = new HTuple(poly.Select(p => p.Y - y0).ToArray()); using var columns = new HTuple(poly.Select(p => p.X - x0).ToArray());
                    HOperatorSet.GenRegionPolygonFilled(out var p, rows, columns); using var support = p;
                    HOperatorSet.Intersection(evidence, support, out var parts); using var fragments = parts;
                    HOperatorSet.DilationRectangle1(fragments, out var joined, 5, 5); using var groups = joined;
                    return Groups(groups, fragments).Select(v => v.Count).DefaultIfEmpty().Max();
                }).ToArray();
            }
        }
        finally { HOperatorSet.ClearNccModel(id); }
    }
}
