using System.Reflection;
using HalconDotNet;
using MyVision.Models.Structures;
using MyVision.Views;

internal static class Program
{
    private static int passed;
    private static readonly FieldInfo ImageSync = typeof(HalconWindowInfo)
        .GetField("imageSync", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo MouseMove = typeof(HalconWindowInfo)
        .GetMethod("HSmart_HMouseMove", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly ConstructorInfo MouseArgs = typeof(HSmartWindowControlWPF.HMouseEventArgsWPF)
        .GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Single();

    [STAThread]
    private static void Main()
    {
        CheckGrayscaleAndCoordinates();
        CheckChannelFormats();
        CheckMissingAndInvalidImages();
        CheckDomainAndSourcePreservation();
        CheckActualMouseHandler();
        CheckLegacyDeletedImage();
        CheckActualShowImageAndConcurrentReads();
        Console.WriteLine($"PASS {passed} window pixel checks.");
    }

    private static void CheckGrayscaleAndCoordinates()
    {
        using HObject source = Constant("byte", 8, 6, 57);
        HOperatorSet.SetGrayval(source, 2, 3, 211);
        var window = NewWindow(source);
        try
        {
            ExpectPixel(window, 0, 0, (57, 57, 57), "first pixel");
            ExpectPixel(window, 5, 7, (57, 57, 57), "last pixel");
            ExpectPixel(window, 2.99, 3.99, (211, 211, 211), "fractional coordinates floor to the pixel");
            ExpectPixel(window, 5.99999, 7.99999, (57, 57, 57), "fractional coordinate inside bottom right edge");
            ExpectMissing(window, 6, 0, "row equal to height");
            ExpectMissing(window, 0, 8, "column equal to width");
            ExpectMissing(window, -0.001, 0, "negative fractional row");
            ExpectMissing(window, 0, -0.001, "negative fractional column");
            foreach (double value in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, double.MaxValue })
            {
                ExpectMissing(window, value, 0, $"invalid row {value}");
                ExpectMissing(window, 0, value, $"invalid column {value}");
            }
            window.MyImageWidth.Dispose();
            window.MyImageHeight.Dispose();
            window.MyImageWidth = new HTuple(0);
            window.MyImageHeight = new HTuple(0);
            ExpectPixel(window, 5, 7, (57, 57, 57), "undersized stale display metadata does not suppress valid pixels");
            window.MyImageWidth.Dispose();
            window.MyImageHeight.Dispose();
            window.MyImageWidth = new HTuple(999);
            window.MyImageHeight = new HTuple(999);
            ExpectMissing(window, 7, 9, "oversized stale display metadata cannot permit out of bounds reads");
        }
        finally { DisposeWindow(window); }
    }

    private static void CheckChannelFormats()
    {
        using HObject red = Constant("byte", 8, 6, 19);
        using HObject green = Constant("byte", 8, 6, 71);
        using HObject blue = Constant("byte", 8, 6, 233);
        HOperatorSet.Compose3(red, green, blue, out HObject rgb);
        using (rgb)
        {
            var window = NewWindow(rgb);
            try
            {
                ExpectPixel(window, 2.5, 4.5, (19, 71, 233), "RGB channel order");
                HOperatorSet.AppendChannel(red, green, out HObject twoChannels);
                using (twoChannels)
                {
                    Replace(window, twoChannels);
                    ExpectPixel(window, 2, 4, (19, 19, 19), "two channels retain first-channel grayscale behavior");
                }
                HOperatorSet.AppendChannel(rgb, green, out HObject fourChannels);
                using (fourChannels)
                {
                    Replace(window, fourChannels);
                    ExpectPixel(window, 2, 4, (19, 19, 19), "four channels retain first-channel grayscale behavior");
                }
                using HObject uint16 = Constant("uint2", 8, 6, 40000);
                Replace(window, uint16);
                ExpectPixel(window, 2, 4, (40000, 40000, 40000), "integer grayscale preserves values above byte range");
                using HObject real = Constant("real", 8, 6, 2.5);
                Replace(window, real);
                ExpectMissing(window, 2, 4, "unsupported real-valued pixel cannot escape the mouse boundary");
            }
            finally { DisposeWindow(window); }
        }
    }

    private static void CheckMissingAndInvalidImages()
    {
        using HObject source = Constant("byte", 8, 6, 57);
        var window = NewWindow(source);
        try
        {
            Replace(window, null);
            ExpectMissing(window, 0, 0, "null current image");
            using HObject uninitialized = new HObject();
            Replace(window, uninitialized);
            ExpectMissing(window, 0, 0, "uninitialized current image");
            Replace(window, source);
            window.MyImage.Dispose();
            ExpectMissing(window, 0, 0, "disposed current image");
            HOperatorSet.GenEmptyObj(out HObject zero);
            using (zero)
            {
                Replace(window, zero);
                ExpectMissing(window, 0, 0, "zero-image tuple");
            }
            HOperatorSet.ConcatObj(source, source, out HObject two);
            using (two)
            {
                Replace(window, two);
                ExpectMissing(window, 0, 0, "multiple-image tuple");
            }
            HOperatorSet.GenEmptyRegion(out HObject emptyDomain);
            using (emptyDomain)
            {
                HOperatorSet.ReduceDomain(source, emptyDomain, out HObject empty);
                using (empty)
                {
                    Replace(window, empty);
                    ExpectMissing(window, 0, 0, "empty image domain");
                }
            }
            HOperatorSet.GenRectangle1(out HObject nonImage, 0, 0, 4, 4);
            using (nonImage)
            {
                Replace(window, nonImage);
                ExpectMissing(window, 0, 0, "wrong iconic type HALCON exception is contained");
            }
        }
        finally { DisposeWindow(window); }
    }

    private static void CheckDomainAndSourcePreservation()
    {
        using HObject source = Constant("byte", 8, 6, 57);
        HOperatorSet.GenRectangle1(out HObject canvas, 0, 0, 5, 7);
        HOperatorSet.GenRectangle1(out HObject hole, 2, 3, 3, 4);
        HOperatorSet.Difference(canvas, hole, out HObject domain);
        using (canvas) using (hole) using (domain)
        {
            HOperatorSet.ReduceDomain(source, domain, out HObject reduced);
            using (reduced)
            {
                var window = NewWindow(reduced);
                try
                {
                    ExpectPixel(window, 1, 3, (57, 57, 57), "domain immediately above hole");
                    ExpectMissing(window, 2, 3, "top left of domain hole");
                    ExpectMissing(window, 3.9, 4.9, "fractional position floors into domain hole");
                    ExpectPixel(window, 4, 4, (57, 57, 57), "domain immediately below hole");
                    for (int read = 0; read < 100; read++)
                        if (!window.TryReadPixelColor(0, 0, out int r, out int g, out int b) || (r, g, b) != (57, 57, 57))
                            throw new Exception("Repeated reads failed.");
                    HOperatorSet.GetDomain(reduced, out HObject afterDomain);
                    using (afterDomain)
                    {
                        HOperatorSet.AreaCenter(afterDomain, out HTuple area, out HTuple row, out HTuple column);
                        using (area) using (row) using (column)
                            Require(area.D == 44, "repeated snapshot disposal preserves source domain area");
                        HOperatorSet.TestRegionPoint(afterDomain, 2, 3, out HTuple inside);
                        using (inside)
                            Require(inside.I == 0, "repeated reads preserve source domain hole");
                    }
                    HOperatorSet.GetGrayval(reduced, 0, 0, out HTuple pixel);
                    using (pixel)
                        Require(pixel.I == 57 && reduced.IsInitialized(), "repeated reads preserve original source pixels and ownership");
                }
                finally { DisposeWindow(window); }
            }
        }
    }

    private static void CheckActualMouseHandler()
    {
        using HObject source = Rgb(8, 6, 19, 71, 233);
        var window = NewWindow(source);
        try
        {
            MoveMouse(window, 2.9, 4.9);
            Require((window.ShowR, window.ShowG, window.ShowB) == (19, 71, 233), "actual mouse handler commits correct RGB");
            Require(window.mouseCurRow == 2.9 && window.mouseCurCol == 4.9,
                "actual mouse handler retains fractional position");
            MoveMouse(window, 99, 99);
            Require((window.ShowR, window.ShowG, window.ShowB) == (19, 71, 233), "out of bounds mouse event preserves last complete RGB");
            window.MyImage.Dispose();
            MoveMouse(window, 0, 0);
            Require((window.ShowR, window.ShowG, window.ShowB) == (19, 71, 233), "disposed image mouse event cannot crash or partially clear RGB");
            using HObject real = Constant("real", 8, 6, 2.5);
            Replace(window, real);
            MoveMouse(window, 0, 0);
            Require((window.ShowR, window.ShowG, window.ShowB) == (19, 71, 233), "HALCON conversion exception in actual event preserves last complete RGB");
        }
        finally { DisposeWindow(window); }
    }

    private static void CheckLegacyDeletedImage()
    {
        using HObject source = Rgb(8, 6, 19, 71, 233);
        var window = NewWindow(source);
        try
        {
            using HObject snapshot = window.CopyCurrentImage();
            HObject formerImage = window.MyImage;
            // ClearObj deletes the native database object while retaining the managed key,
            // deterministically reproducing a stale key at the same access_channel boundary.
            // Reset that already-cleared key before Dispose, avoiding a second native delete;
            // the new snapshot owns a separate valid reference.
            HOperatorSet.ClearObj(formerImage);
            try
            {
                int legacyError = 0;
                try
                {
                    HOperatorSet.AccessChannel(formerImage, out HObject legacyChannel, 1);
                    legacyChannel.Dispose();
                }
                catch (HalconException exception) { legacyError = exception.GetErrorCode(); }
                Require(legacyError == 4051, "legacy access_channel deterministically reproduces deleted-object HALCON #4051");
                ExpectMissing(window, 0, 0, "stale native database object is contained by new reader");
            }
            finally
            {
                typeof(HObject).GetField("key", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(formerImage, IntPtr.Zero);
                formerImage.Dispose();
            }
            using HObject replacement = Rgb(3, 2, 181, 29, 101);
            Replace(window, replacement);
            HOperatorSet.GetGrayval(snapshot, 5, 7, out HTuple oldPixel);
            using (oldPixel)
                Require(oldPixel.Length == 3 && (oldPixel[0].I, oldPixel[1].I, oldPixel[2].I) == (19, 71, 233),
                    "snapshot retains old dimensions and RGB after original image deletion and replacement");
            ExpectPixel(window, 1, 2, (181, 29, 101), "new reader observes replacement frame");
        }
        finally { DisposeWindow(window); }
    }

    private static void CheckActualShowImageAndConcurrentReads()
    {
        using HObject small = Rgb(8, 6, 19, 71, 233);
        using HObject large = Rgb(17, 11, 181, 29, 101);
        var window = new HalconWindowInfo();
        // The control is never attached to or shown in a desktop Window. A native buffer
        // window lets the actual production ShowImage/ClearAll/DispObj path execute.
        using HWindow buffer = new HWindow(0, 0, 32, 32, IntPtr.Zero, "buffer", "");
        var control = new MyHSmartWindowControlWPF();
        FieldInfo nativeWindow = typeof(HSmartWindowControlWPF).GetField("_hwindow", BindingFlags.Instance | BindingFlags.NonPublic);
        nativeWindow.SetValue(control, buffer);
        window.WindowControlWPF = control;
        try
        {
            Require(window.ShowImage(small), "actual ShowImage writes first frame into non-visible buffer control");
            using HObject firstSnapshot = window.CopyCurrentImage();
            Require(window.ShowImage(large), "actual ShowImage replaces first frame with different dimensions");
            HOperatorSet.GetGrayval(firstSnapshot, 5, 7, out HTuple retainedPixel);
            using (retainedPixel)
                Require((retainedPixel[0].I, retainedPixel[1].I, retainedPixel[2].I) == (19, 71, 233),
                    "snapshot survives actual ShowImage disposal");
            MoveMouse(window, 10, 16);
            Require((window.ShowR, window.ShowG, window.ShowB) == (181, 29, 101), "actual mouse event reads replacement frame after ShowImage");

            using var start = new ManualResetEventSlim();
            using var ready = new CountdownEvent(3);
            using var stop = new CancellationTokenSource();
            int reads = 0;
            int largeOnlyPixels = 0;
            int smallReadsDuringSwaps = 0;
            int largeReadsDuringSwaps = 0;
            int writerActive = 0;
            Task[] readers = Enumerable.Range(0, 3).Select(_ => Task.Run(() =>
            {
                start.Wait();
                ready.Signal();
                while (!stop.IsCancellationRequested)
                {
                    if (!window.TryReadPixelColor(2.9, 3.9, out int r, out int g, out int b)
                        || ((r, g, b) != (19, 71, 233) && (r, g, b) != (181, 29, 101)))
                        throw new Exception($"Concurrent same-frame RGB failed: {r}/{g}/{b}.");
                    if (Volatile.Read(ref writerActive) != 0)
                    {
                        if ((r, g, b) == (19, 71, 233)) Interlocked.Increment(ref smallReadsDuringSwaps);
                        else Interlocked.Increment(ref largeReadsDuringSwaps);
                    }
                    bool available = window.TryReadPixelColor(10.9, 16.9, out r, out g, out b);
                    if (available)
                    {
                        if ((r, g, b) != (181, 29, 101))
                            throw new Exception($"Concurrent dimensions and palette belong to different frames: {r}/{g}/{b}.");
                        Interlocked.Increment(ref largeOnlyPixels);
                    }
                    else if ((r, g, b) != (0, 0, 0))
                        throw new Exception("Concurrent unavailable read leaked partial RGB.");
                    Interlocked.Increment(ref reads);
                }
            })).ToArray();
            start.Set();
            try
            {
                if (!ready.Wait(5000))
                    throw new Exception("Concurrent readers did not reach the ready handshake.");
                Volatile.Write(ref writerActive, 1);
                for (int frame = 0; frame < 2000; frame++)
                {
                    int previousReads = Volatile.Read(ref reads);
                    window.ShowImage((frame & 1) == 0 ? small : large);
                    MoveMouse(window, 2.9, 3.9);
                    var expected = (frame & 1) == 0 ? (19, 71, 233) : (181, 29, 101);
                    if ((window.ShowR, window.ShowG, window.ShowB) != expected)
                        throw new Exception("Actual mouse handler palette differs from displayed frame.");
                    // Alternating checkpoints guarantee reader progress on both palettes
                    // before the replacement loop ends, including single-core hosts.
                    if (frame % 127 == 0
                        && !SpinWait.SpinUntil(() => Volatile.Read(ref reads) >= previousReads + 10, 5000))
                        throw new Exception("Concurrent readers made no progress during ShowImage replacements.");
                }
                Volatile.Write(ref writerActive, 0);
                // Guarantee useful scheduling even on a single-core test host.
                if (!SpinWait.SpinUntil(() => Volatile.Read(ref reads) >= 1000, 5000))
                    throw new Exception("Concurrent readers did not perform enough work.");
            }
            finally
            {
                Volatile.Write(ref writerActive, 0);
                stop.Cancel();
                if (!Task.WaitAll(readers, 10000))
                {
                    // Exit immediately: disposing image/window state while stuck readers
                    // still use it could obscure the deadlock with native cleanup failures.
                    Console.Error.WriteLine("FAIL Concurrent pixel readers did not stop within 10 seconds.");
                    Environment.Exit(1);
                }
            }
            Require(reads >= 1000, $"{reads} concurrent read pairs survive 2000 actual ShowImage replacements");
            Require(largeOnlyPixels > 0 && smallReadsDuringSwaps > 0 && largeReadsDuringSwaps > 0,
                $"concurrent bounds and RGB palette come from the same frame; active swaps saw {smallReadsDuringSwaps} small and {largeReadsDuringSwaps} large reads");
            Require((window.ShowR, window.ShowG, window.ShowB) == (181, 29, 101), "2000 actual mouse events retain complete RGB");
        }
        finally
        {
            nativeWindow.SetValue(control, null);
            DisposeWindow(window);
        }
    }

    private static HObject Constant(string type, int width, int height, double value)
    {
        HOperatorSet.GenImageConst(out HObject blank, type, width, height);
        using (blank)
        {
            HOperatorSet.ScaleImage(blank, out HObject image, 1, value);
            return image;
        }
    }

    private static HObject Rgb(int width, int height, int r, int g, int b)
    {
        using HObject red = Constant("byte", width, height, r);
        using HObject green = Constant("byte", width, height, g);
        using HObject blue = Constant("byte", width, height, b);
        HOperatorSet.Compose3(red, green, blue, out HObject rgb);
        return rgb;
    }

    private static HalconWindowInfo NewWindow(HObject image)
    {
        var window = new HalconWindowInfo();
        Replace(window, image);
        return window;
    }

    private static void Replace(HalconWindowInfo window, HObject image)
    {
        lock (ImageSync.GetValue(window))
        {
            HObject replacement;
            if (image == null) replacement = null;
            else if (!image.IsInitialized()) replacement = new HObject();
            else HOperatorSet.CopyObj(image, out replacement, 1, -1);
            window.MyImage?.Dispose();
            window.MyImage = replacement;
        }
    }

    private static void DisposeWindow(HalconWindowInfo window)
    {
        window.MyImage?.Dispose();
        window.MyImageWidth.Dispose();
        window.MyImageHeight.Dispose();
    }

    private static void MoveMouse(HalconWindowInfo window, double row, double column)
    {
        object args = MouseArgs.Invoke(new object[] { 0d, 0d, row, column, 0, null });
        MouseMove.Invoke(window, new object[] { null, args });
    }

    private static void ExpectPixel(HalconWindowInfo window, double row, double column, (int R, int G, int B) expected, string name)
    {
        bool available = window.TryReadPixelColor(row, column, out int r, out int g, out int b);
        Require(available && (r, g, b) == expected, name + $": expected {expected}, got {available} / {r}/{g}/{b}");
    }

    private static void ExpectMissing(HalconWindowInfo window, double row, double column, string name)
    {
        bool available = window.TryReadPixelColor(row, column, out int r, out int g, out int b);
        Require(!available && (r, g, b) == (0, 0, 0), name + ": false returns zero outputs");
    }

    private static void Require(bool condition, string name)
    {
        if (!condition) throw new Exception("FAIL " + name);
        passed++;
        Console.WriteLine("PASS " + name);
    }
}
