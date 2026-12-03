using HalconDotNet;
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;

namespace MyVision.Models.Guangxun;

internal sealed record ComponentBox(string Id, int X, int Y, int Right, int Bottom, string Rule)
{
    public int W => Right - X;
    public int H => Bottom - Y;
    public Int32Rect Body => W >= H
        ? new(X + (int)(W * .25), Y + (int)(H * .15), (int)(W * .75) - (int)(W * .25), (int)(H * .85) - (int)(H * .15))
        : new(X + (int)(W * .15), Y + (int)(H * .25), (int)(W * .85) - (int)(W * .15), (int)(H * .75) - (int)(H * .25));

    public Int32Rect SearchArea(int width, int height)
    {
        var b = Body;
        int radius = Math.Max(12, (int)(Math.Min(W, H) * .45));
        int left = Math.Max(0, b.X - radius), top = Math.Max(0, b.Y - radius);
        return new(left, top, Math.Min(width, b.X + b.Width + radius) - left,
            Math.Min(height, b.Y + b.Height + radius) - top);
    }
}

internal sealed class ComponentFrame
{
    internal readonly int W, H;
    internal readonly byte[] R, G, B, GrayPixels;
    internal ComponentFrame(HObject image)
    {
        (W, H) = GxRegistration.Size(image);
        using var channels = new HImage(image);
        using var type = channels.GetImageType();
        using var count = channels.CountChannels();
        if (type.S != "byte") throw new InvalidDataException("元件检测要求8位图像");
        int n = checked(W * H);
        R = new byte[n];
        if (count.I == 1)
        {
            var ptr = channels.GetImagePointer1(out string _, out _, out _);
            Marshal.Copy(ptr, R, 0, n);
            // A mono acquisition represents the same intensity in R, G and B.
            // Its green-exposure evidence is zero, as in the field reader.
            G = B = GrayPixels = R;
        }
        else
        {
            if (count.I != 3) throw new InvalidDataException("元件检测要求灰度或RGB图像");
            channels.GetImagePointer3(out IntPtr red, out IntPtr green, out IntPtr blue, out _, out _, out _);
            G = new byte[n]; B = new byte[n];
            Marshal.Copy(red, R, 0, n); Marshal.Copy(green, G, 0, n); Marshal.Copy(blue, B, 0, n);
            using var gray = GxRegistration.Gray(image);
            using var plane = new HImage(gray);
            GrayPixels = new byte[n];
            Marshal.Copy(plane.GetImagePointer1(out string _, out _, out _), GrayPixels, 0, n);
        }
    }

    internal bool Same(ComponentFrame other) => W == other.W && H == other.H &&
        R.AsSpan().SequenceEqual(other.R) && G.AsSpan().SequenceEqual(other.G) && B.AsSpan().SequenceEqual(other.B);

    internal string SourceHash()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] row = new byte[checked(W * 3)];
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                int i = y * W + x;
                row[3 * x] = B[i]; row[3 * x + 1] = G[i]; row[3 * x + 2] = R[i];
            }
            hash.AppendData(row);
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    internal byte Gray(int i) => GrayPixels[i];
    internal float Green(int i) => (G[i] - R[i]) / (float)(B[i] + G[i] + R[i] + 1);
    internal byte Value(int i) => Math.Min(B[i], Math.Min(G[i], R[i]));
    internal bool IsGreen(int i) => Green(i) > .025f && G[i] > 1.08f * B[i] && B[i] + G[i] + R[i] + 1 > 30;
    internal float[] Patch(Int32Rect body, bool green)
    {
        float[] values = new float[body.Width * body.Height];
        int[] hist = green ? null : new int[256];
        for (int y = 0, k = 0; y < body.Height; y++)
            for (int x = 0; x < body.Width; x++, k++)
            {
                int i = (body.Y + y) * W + body.X + x;
                if (green) values[k] = Green(i);
                else { var gray = Gray(i); values[k] = gray; hist[gray]++; }
            }
        if (!green)
        {
            int GrayAt(int rank)
            {
                for (int v = 0; v < hist.Length; v++) if ((rank -= hist[v]) < 0) return v;
                return 255;
            }
            double Percentile(double fraction)
            {
                double rank = fraction * (values.Length - 1);
                int lo = (int)rank;
                return GrayAt(lo) + (rank - lo) * (GrayAt((int)Math.Ceiling(rank)) - GrayAt(lo));
            }
            double low = Percentile(.05), range = Math.Max(1, Percentile(.95) - low);
            for (int i = 0; i < values.Length; i++) values[i] = (float)Math.Clamp((values[i] - low) / range, 0, 1);
        }
        return values;
    }
}

internal sealed class ComponentFeatures
{
    internal static readonly string[] Keys = { "green_fraction", "template_diff", "edge_density", "shift_magnitude_fraction", "body_gray_mean", "outside_low_green_fraction" };
    internal readonly double[] Values = new double[Keys.Length];
    internal ComponentFeatures(ComponentFrame frame, ComponentBox box, float[] normal, float[] green, bool training)
    {
        var body = box.Body;
        var normalized = frame.Patch(body, false);
        if (normal.Length != normalized.Length || green.Length != normalized.Length)
            throw new InvalidDataException($"元件 {box.Id} 的统计图尺寸不符");
        int greenCount = 0, low = 0, outside = 0;
        double delta = 0, graySum = 0;
        var search = box.SearchArea(frame.W, frame.H);
        for (int y = search.Y; y < search.Y + search.Height; y++)
            for (int x = search.X; x < search.X + search.Width; x++)
            {
                int i = y * frame.W + x;
                if (x >= body.X && x < body.X + body.Width && y >= body.Y && y < body.Y + body.Height)
                {
                    if (frame.IsGreen(i)) greenCount++;
                    graySum += frame.Gray(i);
                    int k = (y - body.Y) * body.Width + x - body.X;
                    delta += Math.Abs(normalized[k] - normal[k]);
                }
                else { outside++; if (frame.Green(i) < .02f) low++; }
            }
        Values[0] = (double)greenCount / normal.Length;
        Values[1] = delta / normal.Length;
        Values[4] = graySum / normal.Length;
        Values[5] = outside == 0 ? 0 : (double)low / outside;
        // Edge density is recorded in new templates. V8 verdicts only use green,
        // normalized difference, displacement and the surrounding PCB evidence.
        if (training)
        {
            var gray = new byte[normal.Length];
            for (int y = 0; y < body.Height; y++)
                for (int x = 0; x < body.Width; x++) gray[y * body.Width + x] = frame.Gray((body.Y + y) * frame.W + body.X + x);
            using var im = Image(gray, body.Width, body.Height);
            HOperatorSet.EdgesImage(im, out var amp, out var dir, "canny", 1, "nms", 45, 130);
            using (amp) using (dir)
            {
                HOperatorSet.Threshold(amp, out var edges, 1, 1e10);
                using (edges)
                {
                    HOperatorSet.AreaCenter(edges, out var area, out var row, out var col);
                    using (area) using (row) using (col) Values[2] = area.D / normal.Length;
                }
            }
        }
    }

    internal void MeasureShift(ComponentFrame frame, ComponentBox box, float[] normalGreen)
    {
        var b = box.Body;
        var area = box.SearchArea(frame.W, frame.H);
        int left = area.X, top = area.Y, width = area.Width, height = area.Height;
        var search = new float[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                search[y * width + x] = frame.Green((y + top) * frame.W + left + x);
        var scores = Correlate(search, width, height, normalGreen, b.Width, b.Height);
        int best = Array.IndexOf(scores, scores.Max()), stride = width - b.Width + 1;
        double dx = best % stride + left - b.X, dy = best / stride + top - b.Y;
        Values[3] = Math.Sqrt(dx * dx + dy * dy) / Math.Min(box.W, box.H);
    }

    // Zero-mean normalized cross-correlation at every position where the full
    // template fits. FFT gives the cross-products, integral images the variance.
    internal static float[] Correlate(float[] search, int width, int height, float[] template, int tw, int th)
    {
        var padded = new float[search.Length];
        var scores = new float[(width - tw + 1) * (height - th + 1)];
        var sum = new double[(width + 1) * (height + 1)]; var squares = new double[sum.Length];
        int pitch = width + 1;
        for (int y = 0; y < height; y++)
        {
            double line = 0, lineSq = 0;
            for (int x = 0; x < width; x++)
            {
                float value = search[y * width + x];
                line += value; lineSq += (double)value * value;
                int i = (y + 1) * pitch + x + 1;
                sum[i] = sum[i - pitch] + line; squares[i] = squares[i - pitch] + lineSq;
            }
        }
        double mean = template.Average(v => (double)v), energy = 0;
        for (int y = 0; y < th; y++) for (int x = 0; x < tw; x++)
        {
            float centered = (float)(template[y * tw + x] - mean);
            padded[y * width + x] = centered;
            energy += (double)centered * centered;
        }
        if (energy > 1e-14)
        {
            using var s = Image(search, width, height); using var t = Image(padded, width, height);
            HOperatorSet.FftGeneric(s, out var sf, "to_freq", -1, "none", "dc_edge", "complex");
            using (sf)
            {
                HOperatorSet.FftGeneric(t, out var tf, "to_freq", -1, "none", "dc_edge", "complex");
                using (tf)
                {
                    HOperatorSet.CorrelationFft(tf, sf, out var product);
                    using (product)
                    {
                        HOperatorSet.FftGeneric(product, out var corr, "from_freq", 1, "n", "dc_edge", "real");
                        using (corr)
                        {
                            var dot = Floats(corr, width * height);
                            double Window(double[] v, int i) => v[i + th * pitch + tw] - v[i + th * pitch] - v[i + tw] + v[i];
                            for (int y = 0; y <= height - th; y++) for (int x = 0; x <= width - tw; x++)
                            {
                                int i = y * pitch + x; double total = Window(sum, i);
                                double denom = Math.Sqrt(Math.Max(0, Window(squares, i) - total * total / template.Length) * energy);
                                scores[y * (width - tw + 1) + x] = denom > 1e-12 ? (float)(dot[y * width + x] / denom) : 0;
                            }
                        }
                    }
                }
            }
        }
        return scores;
    }

    internal static unsafe HObject Image(byte[] data, int w, int h)
    {
        if (data.Length != checked(w * h)) throw new InvalidDataException("字节图尺寸不符");
        fixed (byte* ptr = data) { HOperatorSet.GenImage1(out var im, "byte", w, h, (IntPtr)ptr); return im; }
    }
    internal static unsafe HObject Image(float[] data, int w, int h)
    {
        if (data.Length != checked(w * h)) throw new InvalidDataException("实数图尺寸不符");
        fixed (float* ptr = data) { HOperatorSet.GenImage1(out var im, "real", w, h, (IntPtr)ptr); return im; }
    }
    internal static float[] Floats(HObject im, int n)
    {
        using var image = new HImage(im);
        var ptr = image.GetImagePointer1(out string _, out _, out _);
        var data = new float[n]; Marshal.Copy(ptr, data, 0, n); return data;
    }
}
