using OpenCvSharp;

namespace OnnxLibary.GoldWire;

public enum GoldWireFilterMode { Auto, Manual, Off }

public sealed record GoldWireComponent(int Label, Rect Bounds, int Area, Point[][] Contours);

/// <summary>Labels are numbered from one. Component index i corresponds to label i+1 and feature row i.</summary>
public sealed class GoldWireComponentBatch : IDisposable
{
    public Mat Labels { get; }
    public GoldWireComponent[] Components { get; }
    public float[] Features { get; }

    internal GoldWireComponentBatch(Mat labels, GoldWireComponent[] components, float[] features)
    {
        Labels = labels;
        Components = components;
        Features = features;
    }

    public unsafe Mat CreateClassMask(bool[] isNg)
    {
        ArgumentNullException.ThrowIfNull(isNg);
        if (isNg.Length != Components.Length)
            throw new ArgumentException("每个保留的金线连通域需要一个分类结果。", nameof(isNg));
        var values = new byte[isNg.Length + 1];
        for (int i = 0; i < isNg.Length; i++)
            values[i + 1] = isNg[i] ? (byte)255 : (byte)128;
        var result = new Mat(Labels.Size(), MatType.CV_8UC1);
        for (int y = 0; y < result.Rows; y++)
        {
            int* labels = (int*)Labels.Ptr(y);
            byte* classes = (byte*)result.Ptr(y);
            for (int x = 0; x < result.Cols; x++)
                classes[x] = values[labels[x]];
        }
        return result;
    }

    public void Dispose() => Labels.Dispose();
}

public static class GoldWireComponents
{
    public static IReadOnlyList<string> FeatureNames { get; } = Array.AsReadOnly(new[]
    {
        "long_side", "short_side", "area", "aspect_ratio", "bbox_fill", "solidity", "compactness",
        "enclosed_holes", "enclosed_area", "mean_radius", "radius_variation", "wide_core_count",
        "wide_core_fraction"
    });

    private readonly record struct Region(int Label, Rect Bounds, int Area, bool TouchesBorder);

    public static GoldWireComponentBatch Extract(Mat mask, GoldWireFilterMode filterMode = GoldWireFilterMode.Auto,
        int minArea = 100, int maxRingSpan = 60)
    {
        ArgumentNullException.ThrowIfNull(mask);
        if (mask.Empty() || mask.Type() != MatType.CV_8UC1)
            throw new ArgumentException("金线掩码必须是非空的单通道字节图。", nameof(mask));
        if (!Enum.IsDefined(filterMode)) throw new ArgumentOutOfRangeException(nameof(filterMode));
        ArgumentOutOfRangeException.ThrowIfNegative(minArea);
        ArgumentOutOfRangeException.ThrowIfNegative(maxRingSpan);

        var labels = new Mat();
        try
        {
            using var stats = new Mat();
            using var centroids = new Mat();
            int count = Cv2.ConnectedComponentsWithStatsWithAlgorithm(mask, labels, stats, centroids,
                PixelConnectivity.Connectivity8, MatType.CV_32SC1, ConnectedComponentsAlgorithmsTypes.WU);
            var regions = new Region[count - 1];
            for (int label = 1; label < count; label++)
            {
                var box = new Rect(stats.At<int>(label, (int)ConnectedComponentsTypes.Left),
                    stats.At<int>(label, (int)ConnectedComponentsTypes.Top),
                    stats.At<int>(label, (int)ConnectedComponentsTypes.Width),
                    stats.At<int>(label, (int)ConnectedComponentsTypes.Height));
                bool touchesBorder = box.X == 0 || box.Y == 0 || box.Right == mask.Cols || box.Bottom == mask.Rows;
                regions[label - 1] = new Region(label, box, stats.At<int>(label, (int)ConnectedComponentsTypes.Area), touchesBorder);
            }

            var removed = new bool[count];
            if (filterMode == GoldWireFilterMode.Auto)
                MarkAutomaticExclusions(regions, removed);
            var retained = new List<GoldWireComponent>(regions.Length);
            var features = new List<float>();
            var newLabels = new int[count];
            foreach (var region in regions)
            {
                if (removed[region.Label] || (filterMode == GoldWireFilterMode.Manual && region.Area < minArea))
                    continue;
                using var labelRoi = new Mat(labels, region.Bounds);
                using var component = new Mat();
                Cv2.Compare(labelRoi, region.Label, component, CmpType.EQ);
                if (filterMode == GoldWireFilterMode.Manual && IsSmallRing(region, component, maxRingSpan))
                    continue;
                int newLabel = retained.Count + 1;
                newLabels[region.Label] = newLabel;
                Cv2.FindContours(component, out Point[][] contours, out _, RetrievalModes.CComp,
                    ContourApproximationModes.ApproxSimple, new Point(region.Bounds.X, region.Bounds.Y));
                retained.Add(new GoldWireComponent(newLabel, region.Bounds, region.Area, contours));
                AddFeatures(component, region.Area, features);
            }
            if (retained.Count != regions.Length) Relabel(labels, newLabels);
            return new GoldWireComponentBatch(labels, retained.ToArray(), features.ToArray());
        }
        catch
        {
            labels.Dispose();
            throw;
        }
    }

    private static unsafe void Relabel(Mat labels, int[] newLabels)
    {
        for (int y = 0; y < labels.Rows; y++)
        {
            int* row = (int*)labels.Ptr(y);
            for (int x = 0; x < labels.Cols; x++)
                row[x] = newLabels[row[x]];
        }
    }

    private static void MarkAutomaticExclusions(Region[] regions, bool[] removed)
    {
        if (regions.Length < 5) return;
        var sorted = regions.OrderBy(region => region.Area).ToArray();
        long totalArea = sorted.Sum(region => (long)region.Area);
        long smallArea = totalArea - sorted[^1].Area - sorted[^2].Area;
        // The first qualifying split, scanning from the largest areas, is final
        // even when border protection subsequently keeps all small components.
        for (int smallCount = sorted.Length - 3; smallCount >= 2; smallCount--)
        {
            smallArea -= sorted[smallCount].Area;
            if (sorted[smallCount].Area < 4L * sorted[smallCount - 1].Area || 20L * smallArea > totalArea)
                continue;
            var interior = sorted.Take(smallCount).Where(region => !region.TouchesBorder).ToArray();
            if (interior.Length >= 2)
                foreach (var region in interior) removed[region.Label] = true;
            break;
        }
    }

    private static bool IsSmallRing(Region region, Mat component, int maxRingSpan)
    {
        int longSide = Math.Max(component.Rows, component.Cols);
        int shortSide = Math.Min(component.Rows, component.Cols);
        if (region.TouchesBorder || longSide > maxRingSpan || shortSide < 3 ||
            longSide > 2L * shortSide || region.Area == (long)longSide * shortSide)
            return false;
        using var filled = new Mat();
        Cv2.CopyMakeBorder(component, filled, 1, 1, 1, 1, BorderTypes.Constant, Scalar.Black);
        Cv2.FloodFill(filled, new Point(0, 0), Scalar.White, out _, flags: FloodFillFlags.Link4);
        long holes = filled.Total() - Cv2.CountNonZero(filled);
        return 20 * holes >= region.Area + holes;
    }

    private static void AddFeatures(Mat component, int area, List<float> features)
    {
        int longSide = Math.Max(component.Rows, component.Cols);
        int shortSide = Math.Min(component.Rows, component.Cols);
        using var work = new Mat();
        if (longSide > 192)
        {
            double scale = 192d / longSide;
            var size = new Size(Math.Max(1, (int)Math.Round(component.Cols * scale)),
                Math.Max(1, (int)Math.Round(component.Rows * scale)));
            using var resized = new Mat();
            using var binary = new Mat();
            Cv2.Resize(component, resized, size, interpolation: InterpolationFlags.Area);
            Cv2.Compare(resized, 32, binary, CmpType.GE);
            if (Cv2.CountNonZero(binary) == 0)
            {
                using var floating = new Mat();
                component.ConvertTo(floating, MatType.CV_32FC1);
                Cv2.Resize(floating, resized, size, interpolation: InterpolationFlags.Area);
                Cv2.Compare(resized, 0, binary, CmpType.GT);
            }
            Cv2.CopyMakeBorder(binary, work, 1, 1, 1, 1, BorderTypes.Constant, Scalar.Black);
        }
        else
        {
            Cv2.CopyMakeBorder(component, work, 1, 1, 1, 1, BorderTypes.Constant, Scalar.Black);
        }
        int pixels = Cv2.CountNonZero(work);
        Cv2.FindContours(work, out Point[][] contours, out HierarchyIndex[] hierarchy,
            RetrievalModes.CComp, ContourApproximationModes.ApproxSimple);
        var exterior = new List<Point>();
        double perimeter = 0, holeArea = 0;
        int holeCount = 0;
        for (int i = 0; i < contours.Length; i++)
        {
            perimeter += Cv2.ArcLength(contours[i], true);
            if (hierarchy[i].Parent < 0)
                exterior.AddRange(contours[i]);
            else
            {
                holeCount++;
                holeArea += Cv2.ContourArea(contours[i]);
            }
        }
        int hullPixels = CountHullPixels(work.Size(), exterior);
        using var radius = new Mat();
        Cv2.DistanceTransform(work, radius, DistanceTypes.L2, DistanceTransformMasks.Mask5);
        Cv2.MinMaxLoc(radius, out double _, out double maxRadius);
        Cv2.MeanStdDev(radius, out Scalar mean, out Scalar std, work);
        using var core = new Mat();
        Cv2.Compare(radius, 0.58 * maxRadius, core, CmpType.GE);
        using var coreLabels = new Mat();
        int coreCount = Cv2.ConnectedComponents(core, coreLabels, PixelConnectivity.Connectivity8) - 1;
        features.Add((float)(Math.Log2(1d + longSide) / 12));
        features.Add((float)(Math.Log2(1d + shortSide) / 12));
        features.Add((float)(Math.Log2(1d + area) / 20));
        features.Add((float)shortSide / longSide);
        features.Add((float)(area / ((double)longSide * shortSide)));
        features.Add((float)pixels / Math.Max(1, hullPixels));
        features.Add((float)Math.Min(1, 4 * Math.PI * pixels / Math.Max(1, perimeter * perimeter)));
        features.Add((float)(Math.Log2(1d + holeCount) / 4));
        features.Add((float)(holeArea / (pixels + holeArea)));
        features.Add((float)(mean.Val0 / maxRadius));
        features.Add((float)(std.Val0 / maxRadius));
        features.Add((float)(Math.Log2(1d + coreCount) / 4));
        features.Add((float)Cv2.CountNonZero(core) / pixels);
    }

    private static unsafe int CountHullPixels(Size size, List<Point> exterior)
    {
        Point[] hull = Cv2.ConvexHull(exterior);
        if (hull.Length == 1) return 1;
        using var outline = new Mat(size, MatType.CV_8UC1, Scalar.Black);
        Cv2.Polylines(outline, new[] { hull }, true, Scalar.White, 1, LineTypes.Link8);
        // A convex polygon has one contiguous filled span per scanline.
        // Counting between its rasterized edges avoids version-specific polygon fill rounding.
        int area = 0;
        for (int y = 0; y < outline.Rows; y++)
        {
            byte* row = (byte*)outline.Ptr(y);
            int left = 0, right = outline.Cols - 1;
            while (left <= right && row[left] == 0) left++;
            while (left <= right && row[right] == 0) right--;
            area += right - left + 1;
        }
        return area;
    }
}
