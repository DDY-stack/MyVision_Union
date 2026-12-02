using HalconDotNet;
using MyVision.Models.Structures;
using MyVision.WorkDialogViewModel;
using Prism.Services.Dialogs;
using static HalconDotNet.HDrawingObject;

internal static class Program
{
    private static int passed;

    [STAThread]
    private static void Main()
    {
        using HObject source = CreateSource();
        CheckLegacyFailure(source, reducedDomain: false);
        CheckLegacyFailure(source, reducedDomain: true);
        CheckMissingPreview(source);
        CheckValidPreviews(source);
        CheckCurrentImageSnapshot(source);
        Console.WriteLine($"PASS {passed} region parameter checks.");
    }

    private static void CheckLegacyFailure(HObject fullSource, bool reducedDomain)
    {
        HOperatorSet.GenRectangle1(out HObject domain, 0, 0, 39, 49);
        using (domain)
        {
            HOperatorSet.ReduceDomain(fullSource, domain, out HObject reduced);
            using (reduced)
            {
                HObject source = reducedDomain ? reduced : fullSource;
                RegionInfo region = CreateRegion();
                try
                {
                    // Simulate detection first so opening parameters must preserve populated runtime data.
                    using HObject detection = region.GetImagePart(fullSource);
                    region.RegionRois.Clear();
                    region.RegionRois.Add(reducedDomain ? Rectangle(60, 80, 79, 99)
                        : Rectangle(180, 200, 199, 219));
                    string name = reducedDomain ? "ROI inside canvas but outside source domain" : "ROI outside image";
                    bool reproduced = false;
                    try
                    {
                        using HObject legacy = LegacyPreview(region, source);
                    }
                    catch (HalconException exception)
                    {
                        reproduced = exception.GetErrorCode() == 3111;
                    }
                    Require(reproduced, name + " reproduces legacy CropDomain HALCON #3111");
                    VerifyNoPreview(region, source, name);
                }
                finally
                {
                    DisposeRegion(region);
                }
            }
        }
    }

    private static void CheckMissingPreview(HObject source)
    {
        RegionInfo region = CreateRegion();
        try
        {
            using HObject detection = region.GetImagePart(source);
            VerifyNoPreview(region, null, "null source");
            using HObject uninitialized = new HObject();
            VerifyNoPreview(region, uninitialized, "uninitialized source");
            HOperatorSet.GenEmptyObj(out HObject zeroObjects);
            using (zeroObjects)
                VerifyNoPreview(region, zeroObjects, "zero-object image tuple");
            HOperatorSet.ConcatObj(source, source, out HObject twoImages);
            using (twoImages)
                VerifyNoPreview(region, twoImages, "multiple-image tuple");
            HOperatorSet.GenEmptyRegion(out HObject emptyDomain);
            using (emptyDomain)
            {
                HOperatorSet.ReduceDomain(source, emptyDomain, out HObject emptyImage);
                using (emptyImage)
                    VerifyNoPreview(region, emptyImage, "image with empty domain");
            }

            region.RegionRois.Clear();
            VerifyNoPreview(region, source, "no work ROIs");
            region.RegionRois = null;
            VerifyNoPreview(region, source, "null work ROI collection");
            region.RegionRois = new();
            HOperatorSet.GenEmptyRegion(out HObject emptyWork);
            using (emptyWork)
                region.RegionRois.Add(RoiInfo.FromPaintedRegion(emptyWork));
            VerifyNoPreview(region, source, "empty work ROI region");
        }
        finally
        {
            DisposeRegion(region);
        }
    }

    private static void CheckValidPreviews(HObject source)
    {
        RegionInfo region = CreateRegion();
        try
        {
            using HObject detection = region.GetImagePart(source);
            VerifyPreview(region, source, "rectangular work ROI", expectedWidth: 60, expectedHeight: 40,
                expectedOrigin: (20, 30));
            using (HObject preview = region.GetConfigurationImage(source))
            {
                HOperatorSet.GetGrayval(preview, 10, 10, out HTuple previewGray);
                HOperatorSet.GetGrayval(detection, 10, 10, out HTuple detectionGray);
                using (previewGray) using (detectionGray)
                    Require(previewGray.I == 213 && detectionGray.I == 114,
                        "configuration preview ignores reduce ROI while detection still paints its mask");
            }

            HOperatorSet.Compose3(source, source, source, out HObject rgb);
            using (rgb)
                VerifyPreview(region, rgb, "RGB source", expectedWidth: 60, expectedHeight: 40);

            region.RegionRois.Clear();
            region.RegionRois.Add(Rectangle(-10, -15, 24, 34));
            VerifyPreview(region, source, "partially clipped work ROI", expectedWidth: 35, expectedHeight: 25);

            region.RegionRois.Clear();
            region.RegionRois.Add(new RoiInfo(false, HDrawingObjectType.CIRCLE,
                new List<double> { 55, 75, 18 }, null));
            VerifyPreview(region, source, "circle work ROI");

            HOperatorSet.GenRectangle1(out HObject outer, 15, 20, 84, 109);
            HOperatorSet.GenRectangle1(out HObject hole, 30, 45, 59, 79);
            HOperatorSet.Difference(outer, hole, out HObject donut);
            using (outer) using (hole) using (donut)
            {
                region.RegionRois.Clear();
                region.RegionRois.Add(RoiInfo.FromPaintedRegion(donut));
                VerifyPreview(region, source, "painted work region with a hole", expectedWidth: 90, expectedHeight: 70);
            }

            // The valid part must follow the actual source domain, including a hole, instead of the image canvas.
            HOperatorSet.GenRectangle1(out HObject reducedBounds, 28, 48, 83, 102);
            HOperatorSet.GenRectangle1(out HObject cut, 45, 65, 54, 74);
            HOperatorSet.Difference(reducedBounds, cut, out HObject irregularDomain);
            using (reducedBounds) using (cut) using (irregularDomain)
            {
                HOperatorSet.ReduceDomain(source, irregularDomain, out HObject reduced);
                using (reduced)
                    VerifyPreview(region, reduced, "nonrectangular reduced source domain", expectedOrigin: (28, 48));
            }
        }
        finally
        {
            DisposeRegion(region);
        }
    }

    private static void VerifyNoPreview(RegionInfo region, HObject source, string name)
    {
        using RuntimeSnapshot runtime = new(region);
        using HObject before = source != null && source.IsInitialized() ? CopyImageTuple(source) : new HObject();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            using HObject preview = region.GetConfigurationImage(source);
            Require(!preview.IsInitialized(), name + $": open {attempt + 1} has no initialized preview");
        }
        using RecordingDialogService dialog = OpenConfiguration(region, source);
        Require(dialog.CallCount == 3 && dialog.Name == "RegionConfigView"
            && ReferenceEquals(dialog.Region, region) && !dialog.HasPreview
            && !string.IsNullOrWhiteSpace(dialog.PreviewStatus),
            name + ": actual command opens editable dialog with no-preview message");
        Require(runtime.IsUnchanged(region), name + ": opening parameters preserves detection regions and coordinates");
        Require(SourceUnchanged(before, source), name + ": opening parameters preserves source object and domain");
    }

    private static void VerifyPreview(RegionInfo region, HObject source, string name, int? expectedWidth = null,
        int? expectedHeight = null, (int Row, int Column)? expectedOrigin = null)
    {
        using RuntimeSnapshot runtime = new(region);
        using HObject sourceBefore = CopyImageTuple(source);
        using HObject expected = LegacyPreview(region, source);
        var expectedSize = (expectedWidth ?? Size(expected).Width, expectedHeight ?? Size(expected).Height);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            using HObject preview = region.GetConfigurationImage(source);
            Require(preview.IsInitialized() && EqualImages(expected, preview)
                && Size(preview) == expectedSize,
                name + $": open {attempt + 1} matches legacy crop dimensions, domain and pixels");
        }
        using RecordingDialogService dialog = OpenConfiguration(region, source);
        Require(dialog.CallCount == 3 && dialog.Name == "RegionConfigView"
            && ReferenceEquals(dialog.Region, region) && dialog.HasPreview
            && dialog.PreviewStatus == "" && EqualImages(expected, dialog.PreviewCopy),
            name + ": actual command opens dialog with valid preview and keeps copied image usable");
        if (expectedOrigin is { } origin)
        {
            var (width, height) = Size(source);
            Require(dialog.PreviewSource == (origin.Row, origin.Column, width, height),
                name + ": sends the preview origin and full image dimensions for machine coordinate display");
        }
        Require(runtime.IsUnchanged(region), name + ": opening parameters preserves detection regions and coordinates");
        Require(EqualImages(sourceBefore, source), name + ": disposing previews leaves source image and domain valid");
    }

    private static RecordingDialogService OpenConfiguration(RegionInfo region, HObject source)
    {
        var dialog = new RecordingDialogService();
        var manager = new RegionManagerViewModel(dialog);
        var cell = new LocalizationCellInfo();
        cell.HalconWindowInfo.Regions.Add(region);
        manager.SetCell(cell);
        HObject previous = manager.LocalizationCellInfo.HalconWindowInfo.MyImage;
        try
        {
            manager.LocalizationCellInfo.HalconWindowInfo.MyImage = source;
            for (int attempt = 0; attempt < 3; attempt++)
                manager.OpenRegionConfigCmd.Execute(region);
            return dialog;
        }
        finally
        {
            manager.LocalizationCellInfo.HalconWindowInfo.MyImage = previous;
            previous.Dispose();
        }
    }

    private static void CheckCurrentImageSnapshot(HObject source)
    {
        var window = new HalconWindowInfo();
        window.MyImage.Dispose();
        window.MyImage = CopyImageTuple(source);
        try
        {
            using HObject snapshot = window.CopyCurrentImage();
            window.MyImage.Dispose();
            HOperatorSet.GenImageConst(out HObject replacement, "byte", 9, 7);
            window.MyImage = replacement;
            Require(EqualImages(source, snapshot),
                "current-image snapshot remains valid after displayed image is disposed and replaced");
            window.MyImage.Dispose();
            window.MyImage = new HObject();
            using HObject unavailable = window.CopyCurrentImage();
            Require(!unavailable.IsInitialized(), "current-image snapshot handles an uninitialized image");
            window.MyImage.Dispose();
            HOperatorSet.GenEmptyObj(out HObject zeroObjects);
            window.MyImage = zeroObjects;
            using HObject empty = window.CopyCurrentImage();
            Require(!empty.IsInitialized(), "current-image snapshot handles a zero-object image tuple");
        }
        finally
        {
            window.MyImage.Dispose();
            window.MyImageWidth.Dispose();
            window.MyImageHeight.Dispose();
        }
    }

    private static HObject LegacyPreview(RegionInfo region, HObject source)
    {
        using HObject work = region.UnionRegion(region.RegionRois.ToList());
        HOperatorSet.ReduceDomain(source, work, out HObject reduced);
        using (reduced)
        {
            HOperatorSet.CropDomain(reduced, out HObject preview);
            return preview;
        }
    }

    private static HObject CreateSource()
    {
        HOperatorSet.GenImageConst(out HObject blank, "byte", 160, 120);
        using (blank)
        {
            HOperatorSet.ScaleImage(blank, out HObject image, 1, 57);
            HOperatorSet.GenRectangle1(out HObject marker, 27, 37, 42, 52);
            using (image) using (marker)
            {
                HOperatorSet.PaintRegion(marker, image, out HObject result, 213, "fill");
                return result;
            }
        }
    }

    private static RegionInfo CreateRegion()
    {
        var region = new RegionInfo { Name = "configuration checks" };
        region.RegionRois.Add(Rectangle(20, 30, 59, 89));
        region.ReduceRois.Add(new RoiInfo(true, HDrawingObjectType.RECTANGLE1,
            new List<double> { 6, 6, 18, 18 }, null));
        return region;
    }

    private static RoiInfo Rectangle(double row1, double column1, double row2, double column2)
        => new(false, HDrawingObjectType.RECTANGLE1, new List<double> { row1, column1, row2, column2 }, null);

    private static HObject CopyObject(HObject original)
    {
        HOperatorSet.CopyObj(original, out HObject copy, 1, -1);
        return copy;
    }

    private static HObject CopyImageTuple(HObject original)
    {
        HOperatorSet.CountObj(original, out HTuple count);
        using (count)
        {
            if (count.I == 0) return CopyObject(original);
            HOperatorSet.CopyImage(original, out HObject copy);
            return copy;
        }
    }

    private static (int Width, int Height) Size(HObject image)
    {
        HOperatorSet.GetImageSize(image, out HTuple width, out HTuple height);
        using (width) using (height)
            return (width.I, height.I);
    }

    private static bool SourceUnchanged(HObject before, HObject source)
    {
        if (!before.IsInitialized()) return source == null || !source.IsInitialized();
        if (source == null || !source.IsInitialized()) return false;
        HOperatorSet.CountObj(before, out HTuple beforeCount);
        HOperatorSet.CountObj(source, out HTuple afterCount);
        using (beforeCount) using (afterCount)
        {
            if (beforeCount.I != afterCount.I) return false;
            for (int index = 1; index <= beforeCount.I; index++)
            {
                HOperatorSet.SelectObj(before, out HObject beforeImage, index);
                HOperatorSet.SelectObj(source, out HObject afterImage, index);
                using (beforeImage) using (afterImage)
                    if (!EqualImages(beforeImage, afterImage)) return false;
            }
            return true;
        }
    }

    private static bool EqualImages(HObject expected, HObject actual)
    {
        if (!actual.IsInitialized() || Size(expected) != Size(actual)) return false;
        HOperatorSet.GetDomain(expected, out HObject expectedDomain);
        HOperatorSet.GetDomain(actual, out HObject actualDomain);
        HOperatorSet.CountChannels(expected, out HTuple expectedChannels);
        HOperatorSet.CountChannels(actual, out HTuple actualChannels);
        using (expectedDomain) using (actualDomain) using (expectedChannels) using (actualChannels)
        {
            if (expectedChannels.I != actualChannels.I || !EqualRegions(expectedDomain, actualDomain)) return false;
            HOperatorSet.AreaCenter(expectedDomain, out HTuple area, out HTuple rows, out HTuple columns);
            using (area) using (rows) using (columns)
                if (area.Length == 0 || area.D == 0) return true;
            for (int channel = 1; channel <= expectedChannels.I; channel++)
            {
                HOperatorSet.AccessChannel(expected, out HObject expectedChannel, channel);
                HOperatorSet.AccessChannel(actual, out HObject actualChannel, channel);
                using (expectedChannel) using (actualChannel)
                {
                    HOperatorSet.AbsDiffImage(expectedChannel, actualChannel, out HObject difference, 1);
                    using (difference)
                    {
                        HOperatorSet.MinMaxGray(expectedDomain, difference, 0, out HTuple minimum,
                            out HTuple maximum, out HTuple range);
                        using (minimum) using (maximum) using (range)
                            if (maximum.D != 0) return false;
                    }
                }
            }
            return true;
        }
    }

    private static bool EqualRegions(HObject expected, HObject actual)
    {
        HOperatorSet.SymmDifference(expected, actual, out HObject difference);
        using (difference)
        {
            HOperatorSet.AreaCenter(difference, out HTuple area, out HTuple rows, out HTuple columns);
            using (area) using (rows) using (columns)
            using (HTuple total = area.TupleSum())
                return area.Length == 0 || total.D == 0;
        }
    }

    private static void DisposeRegion(RegionInfo region)
    {
        region?.Region.Dispose();
        region?.ReduceRegion.Dispose();
        region?.FinalRegion.Dispose();
    }

    private static void Require(bool condition, string name)
    {
        if (!condition) throw new Exception("FAIL " + name);
        Console.WriteLine("PASS " + name);
        passed++;
    }

    private sealed class RuntimeSnapshot : IDisposable
    {
        private readonly HObject workReference, reduceReference, finalReference;
        private readonly HObject work, reduce, final;
        private readonly (int, int, int, int) bounds;

        public RuntimeSnapshot(RegionInfo region)
        {
            workReference = region.Region;
            reduceReference = region.ReduceRegion;
            finalReference = region.FinalRegion;
            work = CopyObject(workReference);
            reduce = CopyObject(reduceReference);
            final = CopyObject(finalReference);
            bounds = (region.X1, region.Y1, region.X2, region.Y2);
        }

        public bool IsUnchanged(RegionInfo region) => ReferenceEquals(workReference, region.Region)
            && ReferenceEquals(reduceReference, region.ReduceRegion)
            && ReferenceEquals(finalReference, region.FinalRegion)
            && bounds == (region.X1, region.Y1, region.X2, region.Y2)
            && EqualRegions(work, region.Region) && EqualRegions(reduce, region.ReduceRegion)
            && EqualRegions(final, region.FinalRegion);

        public void Dispose()
        {
            work.Dispose();
            reduce.Dispose();
            final.Dispose();
        }
    }

    private sealed class RecordingDialogService : IDialogService, IDisposable
    {
        public int CallCount { get; private set; }
        public string Name { get; private set; }
        public RegionInfo Region { get; private set; }
        public string PreviewStatus { get; private set; }
        public (int Row, int Column, int Width, int Height) PreviewSource { get; private set; }
        public bool HasPreview { get; private set; }
        public HObject PreviewCopy { get; private set; } = new HObject();

        public void ShowDialog(string name, IDialogParameters parameters, Action<IDialogResult> callback)
        {
            CallCount++;
            Name = name;
            Region = parameters.GetValue<RegionInfo>("RegionInfo");
            PreviewStatus = parameters.GetValue<string>("PreviewStatus");
            PreviewSource = parameters.GetValue<(int, int, int, int)>("PreviewSource");
            HObject image = parameters.GetValue<HObject>("Image");
            HasPreview = image != null && image.IsInitialized();
            if (HasPreview)
            {
                PreviewCopy.Dispose();
                PreviewCopy = CopyObject(image);
            }
        }

        public void ShowDialog(string name, IDialogParameters parameters, Action<IDialogResult> callback, string windowName)
            => ShowDialog(name, parameters, callback);

        public void Show(string name, IDialogParameters parameters, Action<IDialogResult> callback)
            => ShowDialog(name, parameters, callback);

        public void Show(string name, IDialogParameters parameters, Action<IDialogResult> callback, string windowName)
            => ShowDialog(name, parameters, callback);

        public void Dispose() => PreviewCopy.Dispose();
    }
}
