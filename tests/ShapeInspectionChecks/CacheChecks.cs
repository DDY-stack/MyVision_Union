using HalconDotNet;
using MyVision.Models.Structures;
using System.Diagnostics;

static class CacheChecks
{
    // Compare against a frozen copy of the pre-cache algorithm, not against a
    // second entry point which might accidentally share the optimized code.
    public static void RunSynthetic()
    {
        int checkedRuns = 0;
        using var cache = new ShapeTemplateInspection.TemplateCache();
        using HObject plain = Make(false);
        using HObject frame = Make(true);
        using HObject thick = Make(true, 8);
        using HObject thin = Make(true, -8);
        using HObject protrusion = Paint(frame, 115, 55, 159, 92, 0);
        using HObject notch = Paint(frame, 115, 32, 159, 67, 100);
        using HObject dirt = Paint(frame, 135, 135, 163, 163, 0);
        using HObject plainDirt = Paint(plain, 135, 135, 163, 163, 0);
        object frameIdentity = new(), plainIdentity = new();
        var settings = new ShapeInspectionSettings();

        void Check(string name, HObject template, HObject current, object identity,
            ShapeInspectionSettings mode, int polarity = 2, int gray = 22,
            double area = 20, double radius = 1, int row = 0, int column = 0)
        {
            using HObject expected = PreCacheInspection.Run(template, current, polarity, gray, area, radius, mode);
            using HObject actual = cache.Run(template, current, polarity, gray, area, radius, mode, identity, row, column);
            Equal(expected, actual, name);
            // An immediate second run must have the same object count and pixels.
            using HObject warm = cache.Run(template, current, polarity, gray, area, radius, mode, identity, row, column);
            Equal(expected, warm, name + " (warm)");
            checkedRuns += 2;
        }

        Check("new no-frame cold", plain, plainDirt, plainIdentity, settings);
        foreach (int polarity in new[] { 0, 1, 2 })
        {
            Check("no-frame polarity " + polarity, plain, plainDirt, plainIdentity, settings, polarity);
            Check("legacy polarity " + polarity, frame, thick, frameIdentity, null, polarity);
            foreach (var example in new[] { ("same", frame), ("thick", thick), ("thin", thin),
                ("protrusion", protrusion), ("notch", notch), ("dirt", dirt) })
                Check(example.Item1 + " polarity " + polarity, frame, example.Item2, frameIdentity, settings, polarity);
        }

        // Detection-only settings are intentionally changed while the cache is hot.
        // They may be excluded from the cache key, but must take effect every call.
        foreach (int gray in new[] { 1, 5, 127, 128, 129, 150, 254 })
        foreach (int polarity in new[] { 0, 1, 2 })
        {
            // Existing dark/bright logic maps exactly 128 to an invalid 256
            // threshold; the cache optimization does not alter that behavior.
            if (gray == 128 && polarity != 2) continue;
            Check($"gray={gray} polarity={polarity}", frame, dirt, frameIdentity, settings, polarity, gray);
        }
        foreach (double area in new[] { 0d, 20d, 800d, 5000d })
        foreach (double radius in new[] { 0d, 2d, 8d })
            Check($"area={area} radius={radius}", frame, protrusion, frameIdentity, settings, area: area, radius: radius);

        settings.BlackThreshold = 110;
        Check("mutable black threshold", frame, dirt, frameIdentity, settings);
        settings.BlackFrameTolerance = 0;
        Check("mutable zero tolerance", frame, thick, frameIdentity, settings);
        settings.BlackThreshold = 60;
        settings.BlackFrameTolerance = 14;
        Check("mutable tolerance", frame, thick, frameIdentity, settings);
        Check("equal-valued settings replacement", frame, dirt, frameIdentity,
            new ShapeInspectionSettings { BlackThreshold = 60, BlackFrameTolerance = 14 });
        Check("switch to legacy", frame, thick, frameIdentity, null);
        Check("switch to new", frame, thick, frameIdentity, settings);

        Check("new template identity", protrusion, frame, new object(), settings);
        Check("restore template identity", frame, protrusion, frameIdentity, settings);
        Check("row offset invalidates", protrusion, frame, frameIdentity, settings, row: 17);
        Check("column offset invalidates", notch, frame, frameIdentity, settings, row: 17, column: 23);
        Check("restore offsets", frame, protrusion, frameIdentity, settings);

        using HObject domainA = Rectangle(12, 16, 281, 278);
        using HObject hole = Rectangle(105, 105, 119, 119);
        HOperatorSet.Difference(domainA, hole, out HObject domainB);
        using (domainB)
        using (HObject templateA = Reduced(frame, domainA))
        using (HObject currentA = Reduced(dirt, domainA))
        using (HObject templateB = Reduced(frame, domainB))
        using (HObject currentB = Reduced(dirt, domainB))
        {
            Check("same reduced domains", templateA, currentA, frameIdentity, settings);
            Check("current mask invalidates", templateA, currentB, frameIdentity, settings);
            Check("template mask invalidates", templateB, currentB, frameIdentity, settings);
            Check("unequal domains reverse", templateB, currentA, frameIdentity, settings);
            Check("reduced template full current", templateB, dirt, frameIdentity, settings);
            Check("full template reduced current", frame, currentB, frameIdentity, settings);
        }
        Check("return to full domains", frame, dirt, frameIdentity, settings);

        HOperatorSet.ZoomImageSize(dirt, out HObject halfImage, 150, 150, "bilinear");
        using (halfImage) Check("resize current", frame, halfImage, frameIdentity, settings);
        HOperatorSet.ZoomImageSize(frame, out HObject largerTemplate, 620, 580, "bilinear");
        HOperatorSet.ZoomImageSize(dirt, out HObject largerCurrent, 620, 580, "bilinear");
        using (largerTemplate) using (largerCurrent)
            Check("template dimensions invalidate", largerTemplate, largerCurrent, frameIdentity, settings);
        Check("restore dimensions", frame, dirt, frameIdentity, settings);

        HOperatorSet.Compose3(frame, thin, frame, out HObject colorTemplate);
        HOperatorSet.Compose3(dirt, thick, dirt, out HObject colorCurrent);
        using (colorTemplate) using (colorCurrent)
        {
            object colorIdentity = new();
            Check("color template new identity", colorTemplate, colorCurrent, colorIdentity, settings);
            Check("gray template color current", frame, colorCurrent, frameIdentity, settings);
            Check("color template gray current", colorTemplate, dirt, colorIdentity, settings);
            Check("current channels change with fixed template", colorTemplate, colorCurrent, colorIdentity, settings);
        }

        // Wide background tests the branch which preserves the old mean outside
        // the frame's influence region, not only all-influence small images.
        using (HObject large = Make(true, width: 880, height: 760))
        using (HObject farDirt = Paint(large, 620, 690, 652, 731, 0))
            Check("outside influence preserves mean", large, farDirt, new object(), settings);

        cache.Clear();
        Check("clear builds again", frame, protrusion, frameIdentity, settings);
        cache.Clear();
        cache.Clear();
        Check("clear is repeatable", plain, plainDirt, plainIdentity, null);

        // A cache is shared by parallel UI/background callers in some workflows.
        // Mixed keys force rebuilds as well as exercising cached reads.
        var concurrentCases = new[] { (frame, thick), (plain, plainDirt), (frame, notch), (frame, dirt) };
        Parallel.For(0, concurrentCases.Length, index =>
        {
            var pair = concurrentCases[index];
            object identity = index == 1 ? plainIdentity : frameIdentity;
            using HObject expected = PreCacheInspection.Run(pair.Item1, pair.Item2, 2, 5, 20, 1, settings);
            using HObject actual = cache.Run(pair.Item1, pair.Item2, 2, 5, 20, 1, settings, identity);
            Equal(expected, actual, "concurrent " + index);
        });
        checkedRuns += concurrentCases.Length;
        Console.WriteLine($"PASS cache regression: {checkedRuns} pixel-exact comparisons against frozen pre-cache implementation.");
    }

    public static void RunPair(HObject template, HObject current, string name)
    {
        using var cache = new ShapeTemplateInspection.TemplateCache();
        var settings = new ShapeInspectionSettings();
        object identity = new();
        foreach (int polarity in new[] { 0, 1, 2 })
        foreach (int threshold in new[] { 5, 15 })
        {
            using HObject expected = PreCacheInspection.Run(template, current, polarity, threshold, 10000, 10, settings);
            using HObject actual = cache.Run(template, current, polarity, threshold, 10000, 10, settings, identity);
            Equal(expected, actual, $"real {name} polarity={polarity} threshold={threshold}");
        }
        Console.WriteLine($"PASS real pair cache parity: {name}, 6 pixel-exact cases.");
        Benchmark(template, current, name);
    }

    public static void Equal(HObject expected, HObject actual, string name)
    {
        HOperatorSet.CountObj(expected, out HTuple expectedCount);
        HOperatorSet.CountObj(actual, out HTuple actualCount);
        using (expectedCount) using (actualCount)
        {
            if (expectedCount.I != actualCount.I)
                throw new Exception($"{name}: region count {actualCount.I}, expected {expectedCount.I}");
            for (int i = 1; i <= expectedCount.I; i++)
            {
                HOperatorSet.SelectObj(expected, out HObject expectedRegion, i);
                HOperatorSet.SelectObj(actual, out HObject actualRegion, i);
                using (expectedRegion) using (actualRegion)
                {
                    HOperatorSet.TestEqualRegion(expectedRegion, actualRegion, out HTuple equal);
                    using (equal)
                        if (equal.I == 0) throw new Exception($"{name}: pixels differ in region {i}");
                }
            }
        }
    }

    static void Benchmark(HObject template, HObject current, string name)
    {
        // Image loading, position, region checks and artifact writing are excluded.
        // First-build latency is reported separately from steady-state samples.
        using var cache = new ShapeTemplateInspection.TemplateCache();
        var settings = new ShapeInspectionSettings();
        object identity = new();
        Func<HObject> baseline = () => PreCacheInspection.Run(template, current, 2, 5, 10000, 10, settings);
        Func<HObject> optimized = () => cache.Run(template, current, 2, 5, 10000, 10, settings, identity);
        double firstBaseline = Time(baseline), firstCached = Time(optimized);
        for (int i = 0; i < 2; i++) { Time(baseline); Time(optimized); }
        var before = new double[7];
        var after = new double[7];
        for (int i = 0; i < before.Length; i++)
        {
            // Alternate order to limit bias from thermal drift / native workers.
            if (i % 2 == 0) { before[i] = Time(baseline); after[i] = Time(optimized); }
            else { after[i] = Time(optimized); before[i] = Time(baseline); }
        }
        Array.Sort(before);
        Array.Sort(after);
        double baselineMedian = before[before.Length / 2], cachedMedian = after[after.Length / 2];
        Console.WriteLine($"BENCH {name}: first baseline={firstBaseline:F1} ms, first cache build={firstCached:F1} ms;");
        Console.WriteLine($"BENCH {name}: 7 interleaved samples, median baseline={baselineMedian:F1} ms, warm cache={cachedMedian:F1} ms, " +
            $"speedup={baselineMedian / cachedMedian:F2}x, reduction={(1 - cachedMedian / baselineMedian) * 100:F1}%.");
        Console.WriteLine($"BENCH {name}: baseline range={before[0]:F1}..{before[^1]:F1} ms, warm range={after[0]:F1}..{after[^1]:F1} ms.");
    }

    static double Time(Func<HObject> run)
    {
        var stopwatch = Stopwatch.StartNew();
        using (HObject result = run()) { }
        stopwatch.Stop();
        return stopwatch.Elapsed.TotalMilliseconds;
    }

    static HObject Make(bool frame, int change = 0, int width = 300, int height = 300)
    {
        HOperatorSet.GenImageConst(out HObject zero, "byte", width, height);
        using (zero)
        {
            HOperatorSet.ScaleImage(zero, out HObject background, 1, 210);
            using (background)
            {
                if (!frame) return Paint(background, 60, 60, 239, 239, 100);
                using HObject outer = Paint(background, 30, 30, 269, 269, 0);
                return Paint(outer, 60 + change, 60 + change, 239 - change, 239 - change, 100);
            }
        }
    }

    static HObject Rectangle(int row1, int column1, int row2, int column2)
    {
        HOperatorSet.GenRectangle1(out HObject region, row1, column1, row2, column2);
        return region;
    }

    static HObject Reduced(HObject source, HObject domain)
    {
        HOperatorSet.ReduceDomain(source, domain, out HObject result);
        return result;
    }

    static HObject Paint(HObject source, int row1, int column1, int row2, int column2, int gray)
    {
        using HObject region = Rectangle(row1, column1, row2, column2);
        HOperatorSet.PaintRegion(region, source, out HObject result, gray, "fill");
        return result;
    }
}
