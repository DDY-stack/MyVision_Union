using HalconDotNet;
using MyVision.Models.Structures;
using System.Reflection;
using System.Text.Json;
using static HalconDotNet.HDrawingObject;

internal static class Program
{
    private const int SourceWidth = 320;
    private const int SourceHeight = 260;
    private const int CropRow = 40;
    private const int CropColumn = 70;
    private const int CropWidth = 192;
    private const int CropHeight = 160;
    private static int passed;

    [STAThread]
    private static void Main()
    {
        CheckConfiguration();
        string temporaryRoot = Path.GetFullPath(Path.Combine(
            Path.GetTempPath(), "NgImagePartChecks_" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(temporaryRoot);
        try
        {
            CheckDisabledSave(temporaryRoot);
            CheckSavedImages(temporaryRoot, color: false);
            CheckSavedImages(temporaryRoot, color: true);
            CheckEmptyMask();
            Console.WriteLine($"PASS {passed} NG image part checks.");
        }
        finally
        {
            DeleteOwnTemporaryOutputs(temporaryRoot);
        }
    }

    private static void CheckConfiguration()
    {
        var defaults = new ProcessInfo();
        Require(!defaults.IsSaveNgImagePart && !defaults.IsFillNgImagePartMaskGray,
            "new configuration defaults leave both NG options off");

        var oldConfiguration = JsonSerializer.Deserialize<ProcessInfo>(
            "{\"IsSaveNgImagePart\":true,\"NgImagePartSavePath\":\"legacy-path\"}");
        Require(oldConfiguration.IsSaveNgImagePart
            && !oldConfiguration.IsFillNgImagePartMaskGray
            && oldConfiguration.NgImagePartSavePath == "legacy-path",
            "old configuration preserves NG save selection and defaults new fill option off");

        foreach (bool save in new[] { false, true })
        foreach (bool fill in new[] { false, true })
        {
            var configured = new ProcessInfo
            {
                IsSaveNgImagePart = save,
                IsFillNgImagePartMaskGray = fill,
                NgImagePartSavePath = "roundtrip-path",
                SaveRawFormatIndex = 1
            };
            string json = JsonSerializer.Serialize(configured);
            var loaded = JsonSerializer.Deserialize<ProcessInfo>(json);
            Require(loaded.IsSaveNgImagePart == save
                && loaded.IsFillNgImagePartMaskGray == fill
                && loaded.NgImagePartSavePath == configured.NgImagePartSavePath
                && loaded.SaveRawFormatIndex == 1,
                $"JSON independently preserves NG save={save}, gray fill={fill}");
        }
    }

    private static void CheckDisabledSave(string temporaryRoot)
    {
        var cell = new LocalizationCellInfo("NG save checks");
        var region = CreateRegion();
        try
        {
            using HObject source = CreateSource(color: false);
            foreach (bool fill in new[] { false, true })
            {
                string saveRoot = Path.Combine(temporaryRoot, "disabled_" + fill);
                cell.ProcessInfo = new ProcessInfo
                {
                    IsSaveNgImagePart = false,
                    IsFillNgImagePartMaskGray = fill,
                    NgImagePartSavePath = saveRoot
                };
                InvokeSave(cell, source, region, "camera0");
                Require(!Directory.Exists(saveRoot),
                    $"NG save off creates no folders or images with gray fill={fill}");
            }
        }
        finally
        {
            DisposeRegion(region);
        }
    }

    private static void CheckSavedImages(string temporaryRoot, bool color)
    {
        string imageType = color ? "RGB" : "grayscale";
        int[] original = color ? new[] { 210, 60, 30 } : new[] { 210 };
        int[] marker = color ? new[] { 70, 150, 220 } : new[] { 70 };
        int[] gray = Enumerable.Repeat(114, original.Length).ToArray();
        var region = CreateRegion();
        try
        {
            using HObject source = CreateSource(color);
            HOperatorSet.CopyImage(source, out HObject sourceBefore);
            using (sourceBefore)
            using (HObject detectionCrop = region.GetImagePart(source))
            {
                Require(IsPixel(detectionCrop, 36, 36, gray, 0),
                    $"{imageType} detection crop has mask filled before saving");

                HObject workReference = region.Region;
                HObject maskReference = region.ReduceRegion;
                HObject finalReference = region.FinalRegion;
                using HObject workBefore = CopyObject(workReference);
                using HObject maskBefore = CopyObject(maskReference);
                using HObject finalBefore = CopyObject(finalReference);
                var boundsBefore = (region.X1, region.Y1, region.X2, region.Y2);
                var cell = new LocalizationCellInfo("NG save checks");

                foreach (int formatIndex in new[] { 0, 1, 2 })
                foreach (bool fill in new[] { false, true })
                {
                    var process = new ProcessInfo
                    {
                        IsSaveNgImagePart = true,
                        IsFillNgImagePartMaskGray = fill,
                        SaveRawFormatIndex = formatIndex,
                        NgImagePartSavePath = Path.Combine(temporaryRoot,
                            $"{imageType}_{formatIndex}_{fill}")
                    };
                    cell.ProcessInfo = process;
                    var (_, extension, _) = process.GetRawSaveFormat();
                    InvokeSave(cell, source, region, "camera0");
                    string[] files = Directory.Exists(process.NgImagePartSavePath)
                        ? Directory.GetFiles(process.NgImagePartSavePath, "*", SearchOption.AllDirectories)
                        : Array.Empty<string>();
                    Require(files.Length == 1
                        && Path.GetExtension(files[0]).Equals("." + extension, StringComparison.OrdinalIgnoreCase)
                        && Path.GetFileName(files[0]).StartsWith("camera0_", StringComparison.Ordinal)
                        && Path.GetFileName(files[0]).EndsWith("_NG." + extension, StringComparison.OrdinalIgnoreCase),
                        $"{imageType} {extension} gray fill={fill} actual NG saver writes one image");

                    HOperatorSet.ReadImage(out HObject decoded, files[0]);
                    using (decoded)
                    {
                        HOperatorSet.GetImageSize(decoded, out HTuple width, out HTuple height);
                        HOperatorSet.CountChannels(decoded, out HTuple channels);
                        using (width) using (height) using (channels)
                            Require(width.I == CropWidth && height.I == CropHeight
                                && channels.I == original.Length,
                                $"{imageType} {extension} gray fill={fill} preserves crop dimensions and channels");

                        // JPG checks use centers of large uniform blocks, away from compression edges.
                        int tolerance = formatIndex == 2 ? 4 : 0;
                        int[] expectedMask = fill ? gray : original;
                        Require(IsPixel(decoded, 36, 36, expectedMask, tolerance)
                            && IsPixel(decoded, 128, 152, expectedMask, tolerance)
                            && IsPixel(decoded, 120, 40, expectedMask, tolerance),
                            $"{imageType} {extension} gray fill={fill} correctly saves painted and geometric mask pixels");
                        Require(IsPixel(decoded, 64, 64, original, tolerance)
                            && IsPixel(decoded, 20, 144, marker, tolerance)
                            && IsPixel(decoded, 149, 185, original, tolerance),
                            $"{imageType} {extension} gray fill={fill} preserves painted hole, offset marker and valid pixels");
                    }
                }

                Require(EqualImages(sourceBefore, source),
                    $"{imageType} all save formats and options leave every source pixel unchanged");
                Require(ReferenceEquals(workReference, region.Region)
                    && ReferenceEquals(maskReference, region.ReduceRegion)
                    && ReferenceEquals(finalReference, region.FinalRegion)
                    && boundsBefore == (region.X1, region.Y1, region.X2, region.Y2)
                    && EqualRegions(workBefore, region.Region)
                    && EqualRegions(maskBefore, region.ReduceRegion)
                    && EqualRegions(finalBefore, region.FinalRegion)
                    && IsPixel(detectionCrop, 36, 36, gray, 0),
                    $"{imageType} saving leaves detection crop, masks, regions and bounds unchanged");
            }
        }
        finally
        {
            DisposeRegion(region);
        }
    }

    private static void CheckEmptyMask()
    {
        var region = CreateRegion();
        region.ReduceRois.Clear();
        try
        {
            using HObject source = CreateSource(color: true);
            using HObject original = region.GetNgImagePart(source, false);
            using HObject filled = region.GetNgImagePart(source, true);
            Require(EqualImages(original, filled),
                "gray fill selected with no mask preserves the RGB crop exactly");
        }
        finally
        {
            DisposeRegion(region);
        }
    }

    private static RegionInfo CreateRegion()
    {
        var region = new RegionInfo { Name = "test-region", Index = 3 };
        region.RegionRois.Add(new RoiInfo(false, HDrawingObjectType.RECTANGLE1,
            new List<double> { CropRow, CropColumn, CropRow + CropHeight - 1,
                CropColumn + CropWidth - 1 }, null));

        HOperatorSet.GenRectangle1(out HObject outer, 24, 24, 103, 103);
        HOperatorSet.GenRectangle1(out HObject hole, 48, 48, 79, 79);
        HOperatorSet.Difference(outer, hole, out HObject donut);
        HOperatorSet.GenRectangle1(out HObject island, 112, 136, 143, 175);
        HOperatorSet.ConcatObj(donut, island, out HObject disconnected);
        using (outer) using (hole) using (donut) using (island) using (disconnected)
            region.ReduceRois.Add(RoiInfo.FromPaintedRegion(disconnected));
        region.ReduceRois.Add(new RoiInfo(true, HDrawingObjectType.RECTANGLE1,
            new List<double> { 104, 24, 135, 55 }, null));
        return region;
    }

    private static HObject CreateSource(bool color)
    {
        using HObject first = CreateChannel(210, 70);
        if (!color)
        {
            HOperatorSet.CopyImage(first, out HObject grayscale);
            return grayscale;
        }
        using HObject second = CreateChannel(60, 150);
        using HObject third = CreateChannel(30, 220);
        HOperatorSet.Compose3(first, second, third, out HObject rgb);
        return rgb;
    }

    private static HObject CreateChannel(int value, int markerValue)
    {
        HOperatorSet.GenImageConst(out HObject zero, "byte", SourceWidth, SourceHeight);
        using (zero)
        {
            HOperatorSet.ScaleImage(zero, out HObject image, 1, value);
            using (image)
            {
                // Keep the marker away from the mask and cover complete JPEG chroma blocks.
                HOperatorSet.GenRectangle1(out HObject marker, CropRow + 8, CropColumn + 128,
                    CropRow + 31, CropColumn + 159);
                using (marker)
                {
                    HOperatorSet.PaintRegion(marker, image, out HObject result, markerValue, "fill");
                    return result;
                }
            }
        }
    }

    private static void InvokeSave(LocalizationCellInfo cell, HObject source, RegionInfo region, string imageKey)
    {
        // Exercise the production WriteImage path rather than duplicating its format/fill logic.
        MethodInfo method = typeof(LocalizationCellInfo).GetMethod("SaveNgImagePart",
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, types: new[] { typeof(HObject), typeof(RegionInfo), typeof(string) }, modifiers: null)
            ?? throw new InvalidOperationException("The production NG saver was not found.");
        method.Invoke(cell, new object[] { source, region, imageKey });
    }

    private static bool IsPixel(HObject image, int row, int column, int[] expected, int tolerance)
    {
        HOperatorSet.GetGrayval(image, row, column, out HTuple values);
        using (values)
        {
            double[] actual = values.ToDArr();
            bool matches = actual.Length == expected.Length
                && actual.Zip(expected).All(pair => Math.Abs(pair.First - pair.Second) <= tolerance);
            if (!matches)
                Console.Error.WriteLine($"Pixel ({row},{column}): expected [{string.Join(',', expected)}], actual [{string.Join(',', actual)}], tolerance {tolerance}");
            return matches;
        }
    }

    private static HObject CopyObject(HObject original)
    {
        HOperatorSet.CopyObj(original, out HObject copy, 1, -1);
        return copy;
    }

    private static bool EqualImages(HObject expected, HObject actual)
    {
        HOperatorSet.CountChannels(expected, out HTuple channels);
        HOperatorSet.GetDomain(expected, out HObject domain);
        using (channels) using (domain)
        {
            for (int channel = 1; channel <= channels.I; channel++)
            {
                HOperatorSet.AccessChannel(expected, out HObject expectedChannel, channel);
                HOperatorSet.AccessChannel(actual, out HObject actualChannel, channel);
                using (expectedChannel) using (actualChannel)
                {
                    HOperatorSet.AbsDiffImage(expectedChannel, actualChannel, out HObject difference, 1);
                    using (difference)
                    {
                        HOperatorSet.MinMaxGray(domain, difference, 0, out HTuple minimum,
                            out HTuple maximum, out HTuple range);
                        using (minimum) using (maximum) using (range)
                            if (maximum.D != 0) return false;
                    }
                }
            }
        }
        return true;
    }

    private static bool EqualRegions(HObject expected, HObject actual)
    {
        HOperatorSet.SymmDifference(expected, actual, out HObject difference);
        using (difference)
        {
            HOperatorSet.AreaCenter(difference, out HTuple area, out HTuple rows, out HTuple columns);
            using (area) using (rows) using (columns)
                return area.Length == 0 || area.TupleSum().D == 0;
        }
    }

    private static void DisposeRegion(RegionInfo region)
    {
        region.Region.Dispose();
        region.ReduceRegion.Dispose();
        region.FinalRegion.Dispose();
    }

    private static void DeleteOwnTemporaryOutputs(string temporaryRoot)
    {
        string root = Path.GetFullPath(temporaryRoot);
        string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        if (!root.StartsWith(temp, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(root).StartsWith("NgImagePartChecks_", StringComparison.Ordinal))
            throw new InvalidOperationException("Refusing cleanup outside this check's temporary directory.");
        string prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        string[] folders = Directory.GetDirectories(root, "*", SearchOption.AllDirectories);
        foreach (string path in files.Concat(folders))
            if (!Path.GetFullPath(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Refusing cleanup outside this check's temporary directory.");
        foreach (string file in files) File.Delete(file);
        foreach (string folder in folders.OrderByDescending(path => path.Length))
            Directory.Delete(folder, recursive: false);
        Directory.Delete(root, recursive: false);
    }

    private static void Require(bool condition, string name)
    {
        if (!condition) throw new Exception("FAIL " + name);
        Console.WriteLine("PASS " + name);
        passed++;
    }
}
