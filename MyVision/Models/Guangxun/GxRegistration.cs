using HalconDotNet;
using MyVision.Models.Structures;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;

namespace MyVision.Models.Guangxun;

public sealed record GuangxunBuildRequest
{
    public string ReferencePath { get; set; } = "";
    public string AnnotationPath { get; set; } = "";
    public string ConfigPath { get; set; } = "";
    public string OkDirectory { get; set; } = "";
    public string NgDirectory { get; set; } = "";
    public string OutputPath { get; set; } = "";
    public string BackbonePath { get; set; } = "";
    public int InsetTop { get; set; }
    public int InsetBottom { get; set; }
    public int InsetLeft { get; set; }
    public int InsetRight { get; set; }
    public bool SamplesAreCropped { get; set; }
}

internal interface IGuangxunModel : IDisposable
{
    GuangxunInspectionResult Inspect(HObject image, GuangxunToolInfo settings);
}

internal static class GxRegistration
{
    internal static (int Width, int Height) Size(HObject image)
    {
        HOperatorSet.GetImageSize(image, out var width, out var height);
        using (width) using (height) return (width.I, height.I);
    }

    internal static HObject Gray(HObject image)
    {
        HOperatorSet.CountChannels(image, out var count);
        using (count)
        {
            if (count.I == 1) return image.CopyObj(1, 1);
            if (count.I != 3) throw new InvalidDataException("需要单通道灰度图或 RGB 图。");
        }
        HOperatorSet.Rgb1ToGray(image, out var gray);
        return gray;
    }

    // All public matrices use row/column pixel centers, in row-major order.
    internal static HTuple Identity() => new(new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 });
    internal static HTuple Translation(double row, double col) => new(new double[] { 1, 0, row, 0, 1, col, 0, 0, 1 });
    internal static HTuple Product(HTuple left, HTuple right)
    {
        var a = left.DArr; var b = right.DArr; var result = new double[9];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                for (int k = 0; k < 3; k++) result[i * 3 + j] += a[i * 3 + k] * b[k * 3 + j];
        return new HTuple(result);
    }

    internal static HTuple Inverse(HTuple matrix)
    {
        HOperatorSet.HomMat2dInvert(matrix, out var inverse);
        return inverse;
    }

    internal static Point Map(HTuple matrix, Point p)
    {
        var a = matrix.DArr;
        double scale = a[6] * p.Y + a[7] * p.X + a[8];
        if (Math.Abs(scale) < 1e-10) throw new InvalidDataException("配准坐标无效。");
        return new Point((a[3] * p.Y + a[4] * p.X + a[5]) / scale, (a[0] * p.Y + a[1] * p.X + a[2]) / scale);
    }

    internal static HObject Warp(HObject image, HTuple matrix, int width, int height)
    {
        using var plus = Translation(.5, .5); using var minus = Translation(-.5, -.5);
        using var shifted = Product(plus, matrix); using var edge = Product(shifted, minus);
        HOperatorSet.ProjectiveTransImageSize(image, out var output, edge, "bilinear", width, height, "false");
        return output;
    }

    internal static Point[] Corners(int width, int height) =>
        new[] { new Point(0, 0), new Point(width - 1, 0), new Point(width - 1, height - 1), new Point(0, height - 1) };

    internal static HTuple Match(HObject reference, HObject observed, int minInliers = 12, bool requireBoardSupport = false)
    {
        if (minInliers < 4) throw new InvalidDataException("最少配准内点必须大于等于 4。");
        var (w, h) = Size(observed); var (rw, rh) = Size(reference);
        double scale = Math.Min(1, (requireBoardSupport ? 1946d : 1200d) / Math.Max(Math.Max(w, h), Math.Max(rw, rh)));
        using var src = Gray(observed); using var dst = Gray(reference);
        HOperatorSet.ZoomImageFactor(src, out var smallSrc, scale, scale, "constant");
        using var ownSrc = smallSrc;
        HOperatorSet.ZoomImageFactor(dst, out var smallDst, scale, scale, "constant");
        using var ownDst = smallDst;
        var first = Features(smallSrc); using var r1 = first.Row; using var c1 = first.Col;
        var second = Features(smallDst); using var r2 = second.Row; using var c2 = second.Col;
        if (Math.Min(r1.Length, r2.Length) < minInliers) throw new InvalidDataException("配准失败，参考图或采集图的角点数量不足。");
        // 搜索窗口必须是有意义的量级：允许整幅图的位移会让灰度匹配退化，
        // 上千个点各自匹配到"长得一样"的另一颗元件上，内点反而塌到个位数。
        // 上限压到 100：重复元件多的板（如 AN1）在 110 附近会突然塌陷到个位数。
        var (scaledW, scaledH) = Size(smallSrc);
        int tolerance = (int)Math.Clamp(.05 * Math.Min(scaledW, scaledH), 40, 100);
        HTuple Estimate(HTuple rotation)
        {
            HOperatorSet.ProjMatchPointsRansac(smallSrc, smallDst, r1, c1, r2, c2, "ncc", 11, 0, 0,
                tolerance, tolerance, rotation, .72, "normalized_dlt", 2, 23,
                out var matrix, out var matched1, out var matched2);
            using (matrix) using (matched1) using (matched2)
            {
                if (matched1.Length < minInliers) throw new InvalidDataException($"配准内点 {matched1.Length}，要求至少 {minInliers}。");
                if (requireBoardSupport)
                {
                    var (sw, sh) = Size(smallDst);
                    var points = Enumerable.Range(0, matched2.Length).Select(i => matched2[i].I).Select(index => new Point(c2[index].D, r2[index].D)).ToArray();
                    int cells = points.Select(p => (Math.Clamp((int)(p.X * 4 / sw), 0, 3), Math.Clamp((int)(p.Y * 4 / sh), 0, 3))).Distinct().Count();
                    using var rs = new HTuple(points.Select(p => p.Y).ToArray()); using var cs = new HTuple(points.Select(p => p.X).ToArray());
                    HOperatorSet.GenRegionPoints(out var sites, rs, cs); using var ownSites = sites;
                    HOperatorSet.ShapeTrans(sites, out var hull, "convex"); using var ownHull = hull;
                    HOperatorSet.AreaCenter(hull, out var area, out var cy, out var cx);
                    using var ownArea = area; using var ownCy = cy; using var ownCx = cx;
                    var srcSize = Size(smallSrc);
                    var corners = Corners(srcSize.Width, srcSize.Height).Select(p => Map(matrix, p)).ToArray();
                    double[] cross = Enumerable.Range(0, 4).Select(i => Vector.CrossProduct(corners[(i + 1) % 4] - corners[i], corners[(i + 2) % 4] - corners[(i + 1) % 4])).ToArray();
                    if (cells < 4 || area.D < .08 * sw * sh || !(cross.All(v => v > 0) || cross.All(v => v < 0)))
                        throw new InvalidDataException("配准内点分布不足或投影形状无效。");
                }
                return new HTuple(matrix.DArr);
            }
        }
        // 内点够只是必要条件：重复元件多的板（AN1 全是同型号电容电阻）会让 RANSAC 收敛到
        // 一个"自洽但错位"的解，甚至把放反的板按 0° 匹配上。对齐后的相关性才是判据。
        double Coherence(HTuple matrix)
        {
            var (dw, dh) = Size(smallDst);
            using var aligned = Warp(smallSrc, matrix, dw, dh);
            // byte 图像直接相乘会饱和到 255，统计量完全失真（NCC 会跑到 ±1 之外）。
            HOperatorSet.ConvertImageType(aligned, out var realA, "real"); using var ownA = realA;
            HOperatorSet.ConvertImageType(smallDst, out var realR, "real"); using var ownR = realR;
            HOperatorSet.Intensity(realA, realA, out var ma, out var da);
            HOperatorSet.Intensity(realR, realR, out var mr, out var dr);
            using (ma) using (da) using (mr) using (dr)
            {
                if (da.D < 1e-6 || dr.D < 1e-6) return double.NegativeInfinity;
                HOperatorSet.MultImage(realA, realR, out var rough, 1, 0);
                using var product = rough;
                HOperatorSet.Intensity(product, product, out var mp, out var dp);
                using (mp) using (dp) return (mp.D - ma.D * mr.D) / (da.D * dr.D);
            }
        }
        // 参考图与实拍图出自同一台相机、同一工位，两者之间只可能是近似相似变换（旋转+均匀缩放+平移）。
        // 重复元件误配的典型症状就是出现强各向异性或剪切，这里直接判死。
        static bool Similarity(HTuple matrix)
        {
            var a = matrix.DArr;
            double det = a[0] * a[4] - a[1] * a[3];
            double norm = (a[0] * a[0] + a[1] * a[1] + a[3] * a[3] + a[4] * a[4]) / 2;
            if (norm < 1e-9) return false;
            double ratio = det / norm;
            return ratio > .85 && ratio < 1.15;
        }
        HTuple best = null; double bestScore = double.NegativeInfinity; Exception failure = null;
        foreach (var rotation in new[]
        {
            new HTuple(0.0),
            new HTuple(new[] { -Math.PI / 4, Math.PI / 4 }),
            // 工件放反时整板与参考图成 180°，0°/±45° 都覆盖不到这个区间。
            new HTuple(new[] { Math.PI * 3 / 4, Math.PI * 5 / 4 })
        })
        {
            try
            {
                var matrix = Estimate(rotation);
                if (!Similarity(matrix))
                {
                    matrix.Dispose();
                    throw new InvalidDataException("配准变换畸变（强各向异性），判为误配。");
                }
                double score = Coherence(matrix);
                if (score > bestScore) { best?.Dispose(); bestScore = score; best = matrix; }
                else matrix.Dispose();
                if (bestScore >= CoherenceFloor) break;
            }
            catch (Exception ex) when (ex is HalconException or InvalidDataException) { failure = ex; }
            finally { rotation.Dispose(); }
        }
        if (best == null || bestScore < CoherenceFloor)
        {
            string message = best != null
                ? $"HALCON 特征配准失败：对齐一致性仅 {bestScore:F2}，变换不可信。"
                : "HALCON 特征配准失败：" + (failure?.Message ?? "无可用解。");
            best?.Dispose();
            throw new InvalidDataException(message, failure);
        }
        using (best)
        {
            using var down = new HTuple(new double[] { scale, 0, (scale - 1) / 2, 0, scale, (scale - 1) / 2, 0, 0, 1 });
            using var up = Inverse(down); using var scaled = Product(best, down);
            return Product(up, scaled);
        }
    }

    // 对齐后两图的结构相关下限：正确解通常在 .7 以上，错位解在 .1 以下。
    const double CoherenceFloor = .35;

    static (HTuple Row, HTuple Col) Features(HObject image)
    {
        // Lepetit 点具有旋转与光照不变性，适合参考图与实拍图之间的宽基线配准；
        // Harris 只在小位移下稳定，实测同一工件只平移几像素时内点也只有个位数。
        HOperatorSet.PointsLepetit(image, 5, 5, 15, 30, "interpolation", out var rows, out var cols);
        const int limit = 5000;
        if (rows.Length <= limit) return (rows, cols);
        using (rows) using (cols)
        {
            var indices = Enumerable.Range(0, limit).Select(i => (int)((long)i * rows.Length / limit)).ToArray();
            return (new HTuple(indices.Select(i => rows[i].D).ToArray()), new HTuple(indices.Select(i => cols[i].D).ToArray()));
        }
    }

    internal static IEnumerable<string> Images(string path) => string.IsNullOrWhiteSpace(path)
        ? Array.Empty<string>() : Directory.EnumerateFiles(path).Where(f => new[] { ".png", ".bmp", ".jpg", ".jpeg", ".tif", ".tiff" }
            .Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
}

internal sealed class GxImagePart : IDisposable
{
    internal HObject Image { get; }
    internal Point[] Outline { get; }
    readonly HTuple toInput;
    internal GxImagePart(HObject image, HTuple transform)
    {
        Image = image; toInput = transform;
        var (w, h) = GxRegistration.Size(image);
        Outline = GxRegistration.Corners(w, h).Select(MapToInput).ToArray();
    }
    internal Point MapToInput(Point p) => GxRegistration.Map(toInput, p);
    public void Dispose() { Image.Dispose(); toInput.Dispose(); }
}
