using HalconDotNet;
using MyVision.Models.Structures;

static class PairChecks
{
    // Reproduces the user's 黑左 configuration, including the actual Position script.
    public static void Run(string templateFile, string imageFile, string script, string output)
    {
        Directory.CreateDirectory(output);
        using var program = new HDevProgram(script);
        using var procedure = new HDevProcedure(program, "Position");
        using HObject template = Position(templateFile, procedure);
        using HObject current = Position(imageFile, procedure);
        CacheChecks.RunPair(template, current, Path.GetFileName(imageFile));
        if (Path.GetFileName(imageFile) == "C12.jpg")
        {
            foreach (int threshold in new[] { 5, 8, 10, 12, 15, 20 })
            {
                using HObject trial = ShapeTemplateInspection.Run(template, current, 2, threshold, 10000, 10, new());
                HOperatorSet.CountObj(trial, out HTuple n);
                HOperatorSet.AreaCenter(trial, out HTuple a, out _, out _);
                Console.WriteLine($"THRESHOLD {threshold}: count={n.I}, area={(a.Length == 0 ? 0 : a.TupleSum().D)}");
            }
        }
        using HObject defects = ShapeTemplateInspection.Run(template, current, 2, 5, 10000, 10, new());
        HOperatorSet.GetImageSize(current, out HTuple width, out HTuple height);
        HOperatorSet.CountObj(defects, out HTuple count);
        Console.WriteLine($"PAIR size={width.I}x{height.I}, regions={count.I}");
        if (Path.GetFileName(imageFile) == "11111.jpg" && count.I != 0)
            throw new Exception("Regression: original pair produces false candidates.");
        HOperatorSet.WriteRegion(defects, Path.Combine(output, "defects.reg"));
        for (int i = 1; i <= count.I; i++)
        {
            HOperatorSet.SelectObj(defects, out HObject one, i);
            using (one)
            {
                HOperatorSet.AreaCenter(one, out HTuple area, out _, out _);
                HOperatorSet.SmallestRectangle1(one, out HTuple r1, out HTuple c1, out HTuple r2, out HTuple c2);
                Console.WriteLine($"REGION {i}: area={area.D}, bbox=({r1.D},{c1.D})-({r2.D},{c2.D})");
            }
        }
        HOperatorSet.GenRectangle1(out HObject bottom, height.I - 500, 0, height.I - 1, width.I - 1);
        using (bottom)
        {
            HOperatorSet.Intersection(defects, bottom, out HObject bottomDefects);
            using (bottomDefects)
            {
                HOperatorSet.AreaCenter(bottomDefects, out HTuple area, out _, out _);
                Console.WriteLine($"BOTTOM area={(area.Length > 0 ? area.TupleSum().D : 0)}");
            }
        }
        HObject red, black;
        if (count.I > 0)
        {
            HOperatorSet.Union1(defects, out HObject union);
            using (union)
            {
                HOperatorSet.PaintRegion(union, current, out red, 255, "margin");
                HOperatorSet.PaintRegion(union, current, out black, 0, "margin");
            }
        }
        else
        {
            HOperatorSet.CopyImage(current, out red);
            HOperatorSet.CopyImage(current, out black);
        }
        using (red) using (black)
        {
            HOperatorSet.Compose3(red, black, black, out HObject rgb);
            using (rgb)
            {
                HOperatorSet.CropPart(rgb, out HObject crop, height.I - 650, 0, width.I, 650);
                using (crop) HOperatorSet.WriteImage(crop, "png", 0, Path.Combine(output, "bottom.png"));
            }
        }
        // A real dark object near the bottom must remain detectable after halo suppression.
        HOperatorSet.GenRectangle1(out HObject foreign, height.I - 260, 1000, height.I - 140, 1120);
        using (foreign)
        {
            HOperatorSet.PaintRegion(foreign, current, out HObject injected, 0, "fill");
            using (injected)
            using (HObject result = ShapeTemplateInspection.Run(template, injected, 2,
                Path.GetFileName(imageFile) == "C12.jpg" ? 15 : 5, 10000, 10, new()))
            {
                using var cache = new ShapeTemplateInspection.TemplateCache();
                var settings = new ShapeInspectionSettings();
                object identity = new();
                // Prime with the clean current image, then verify the next image
                // is still processed freshly when the template key stays equal.
                using (HObject warmup = cache.Run(template, current, 2, 5, 10000, 10, settings, identity)) { }
                using HObject expected = PreCacheInspection.Run(template, injected, 2,
                    Path.GetFileName(imageFile) == "C12.jpg" ? 15 : 5, 10000, 10, settings);
                using HObject cached = cache.Run(template, injected, 2,
                    Path.GetFileName(imageFile) == "C12.jpg" ? 15 : 5, 10000, 10, settings, identity);
                CacheChecks.Equal(expected, cached, "real injected foreign object cached parity");
                HOperatorSet.Intersection(result, foreign, out HObject hit);
                using (hit)
                {
                    HOperatorSet.AreaCenter(hit, out HTuple area, out _, out _);
                    double detected = area.Length > 0 ? area.TupleSum().D : 0;
                    if (detected < 10000) throw new Exception($"Near-frame foreign object lost: {detected}");
                    Console.WriteLine($"PASS near-frame injected foreign area={detected}");
                }
            }
        }
    }

    static HObject Position(string file, HDevProcedure procedure)
    {
        HOperatorSet.ReadImage(out HObject image, file);
        using (image)
        using (var call = new HDevProcedureCall(procedure))
        {
            HOperatorSet.CountChannels(image, out HTuple channels);
            HObject gray;
            if (channels.I == 1) HOperatorSet.CopyImage(image, out gray);
            else HOperatorSet.Rgb1ToGray(image, out gray);
            using (gray)
            {
            call.SetInputIconicParamObject("Image", gray);
            call.SetInputCtrlParamTuple("Height", 3160);
            call.SetInputCtrlParamTuple("Width", 1490);
            call.SetInputCtrlParamTuple("RowOffset", 0);
            call.SetInputCtrlParamTuple("ColOffset", 0);
            call.Execute();
            return call.GetOutputIconicParamObject("ImageBack");
            }
        }
    }
}
