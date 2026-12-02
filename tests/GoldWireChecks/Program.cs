using System.Text.Json;
using System.IO;
using Microsoft.ML.OnnxRuntime;
using OnnxLibary.GoldWire;
using OpenCvSharp;

static class Program
{
    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static void Box(Mat mask, int x, int y, int w, int h)
    {
        using var box = new Mat(mask, new Rect(x, y, w, h));
        box.SetTo(Scalar.White);
    }

    static void CheckExtraction()
    {
        using var mask = new Mat(25, 30, MatType.CV_8UC1, Scalar.Black);
        using (var empty = GoldWireComponents.Extract(mask))
        using (var blank = empty.CreateClassMask([]))
            Require(empty.Components.Length == 0 && empty.Features.Length == 0 && Cv2.CountNonZero(blank) == 0, "Empty mask");

        // A ring around an independent island exercises overlapping bounding boxes.
        Cv2.Rectangle(mask, new Rect(3, 5, 16, 14), Scalar.White, 1);
        mask.Set(10, 10, (byte)255);
        mask.Set(11, 11, (byte)255);
        using var all = GoldWireComponents.Extract(mask, GoldWireFilterMode.Off);
        Require(all.Components.Length == 2 && all.Components[1].Area == 2, "8-connected island");
        Require(all.Components[0].Contours.Length == 2 && all.Components[0].Bounds == new Rect(3, 5, 16, 14), "Ring bounds and hole contour");
        Require(all.Components[1].Contours.SelectMany(c => c).Contains(new Point(11, 11)), "Full-image contour coordinates");
        using var classes = all.CreateClassMask([true, false]);
        Require(classes.At<byte>(5, 4) == 255 && classes.At<byte>(10, 10) == 128 && classes.At<byte>(9, 8) == 0, "Class/index mapping");
        using var manual = GoldWireComponents.Extract(mask, GoldWireFilterMode.Manual, minArea: 2, maxRingSpan: 20);
        Require(manual.Components.Length == 1 && manual.Components[0].Label == 1 && manual.Labels.At<int>(10, 10) == 1 &&
            manual.Labels.At<int>(5, 4) == 0, "Renumber after removal, area equality");
    }

    static void CheckAutomatic()
    {
        using var mask = new Mat(24, 65, MatType.CV_8UC1, Scalar.Black);
        for (int i = 0; i < 3; i++) Box(mask, 8 + i * 14, 7, 10, 10);
        mask.Set(0, 54, (byte)255);
        mask.Set(4, 54, (byte)255);
        using (var onlyOneInterior = GoldWireComponents.Extract(mask))
            Require(onlyOneInterior.Components.Length == 5, "Automatic filtering preserves a lone interior speck");
        mask.Set(10, 54, (byte)255);
        using (var filtered = GoldWireComponents.Extract(mask))
            Require(filtered.Components.Length == 4 && filtered.Labels.At<int>(0, 54) != 0 &&
                filtered.Labels.At<int>(4, 54) == 0 && filtered.Labels.At<int>(10, 54) == 0, "Automatic border protection");
        Box(mask, 52, 3, 5, 3);
        Box(mask, 52, 9, 5, 3);
        using var noSplit = GoldWireComponents.Extract(mask);
        Require(noSplit.Components.Length == 6, "Keep small group over 5% total area");

        // 1 + 2 pixels account for exactly 5% of 60, and the next group starts at 4 x 2.
        using var exact = new Mat(10, 50, MatType.CV_8UC1, Scalar.Black);
        Box(exact, 1, 1, 1, 1);
        Box(exact, 5, 1, 2, 1);
        Box(exact, 10, 1, 4, 2);
        Box(exact, 20, 1, 6, 4);
        Box(exact, 35, 1, 5, 5);
        using var equalBoundary = GoldWireComponents.Extract(exact);
        Require(equalBoundary.Components.Length == 3 && equalBoundary.Components[0].Area == 8, "Inclusive automatic area and ratio boundaries");
    }

    static void CheckManual()
    {
        using var backing = new Mat(30, 70, MatType.CV_8UC1, Scalar.Black);
        using var mask = new Mat(backing, new Rect(3, 4, 62, 22));
        Box(mask, 0, 5, 5, 4); mask.Set(6, 2, (byte)0);
        Box(mask, 12, 5, 5, 4); mask.Set(6, 14, (byte)0);
        Box(mask, 26, 5, 7, 5); mask.Set(6, 28, (byte)0);
        mask.Set(12, 41, (byte)255);
        using var all = GoldWireComponents.Extract(mask, GoldWireFilterMode.Manual, 0, 0);
        Require(all.Components.Length == 4, "Zero manual limits");
        using var kept = GoldWireComponents.Extract(mask, GoldWireFilterMode.Manual, 2, 7);
        Require(kept.Components.Length == 2 && kept.Labels.At<int>(5, 0) != 0 && kept.Labels.At<int>(5, 12) == 0 &&
            kept.Labels.At<int>(5, 26) != 0 && kept.Labels.At<int>(12, 41) == 0, "Ring 5% equality, image edge and area");

        using var ring = new Mat(7, 7, MatType.CV_8UC1, Scalar.Black);
        Box(ring, 2, 2, 3, 3);
        ring.Set(2, 2, (byte)0);
        ring.Set(3, 3, (byte)0);
        using var diagonalOpening = GoldWireComponents.Extract(ring, GoldWireFilterMode.Manual, 0, 3);
        using var blank = diagonalOpening.CreateClassMask([]);
        Require(diagonalOpening.Components.Length == 0 && Cv2.CountNonZero(blank) == 0, "Four-connected background flooding and all-filtered result");
    }

    static void CheckThinDownsampling()
    {
        const int size = 1920;
        using var mask = new Mat(size, size, MatType.CV_8UC1, Scalar.Black);
        Cv2.Line(mask, new Point(0, 0), new Point(size - 1, size - 1), Scalar.White);
        using var batch = GoldWireComponents.Extract(mask);
        Require(batch.Components.Length == 1 && batch.Components[0].Area == size &&
            batch.Features.All(float.IsFinite) && batch.Features[5] == 1f,
            "Thin diagonal survives zero-thresholded area downsampling");
    }

    static void CheckModel(string directory)
    {
        string rf = Directory.EnumerateFiles(directory, "wire_rf.onnx", SearchOption.AllDirectories).Single();
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(rf)!, "model_io.json")));
        JsonElement contract = doc.RootElement;
        Require(contract.GetProperty("feature_names").EnumerateArray().Select(s => s.GetString()).SequenceEqual(GoldWireComponents.FeatureNames), "Feature ordering");
        var rows = new List<float>();
        var cases = contract.GetProperty("test_cases").EnumerateArray().ToArray();
        foreach (var sample in cases)
        {
            var shape = sample.GetProperty("mask_shape");
            using var mask = new Mat(shape[0].GetInt32(), shape[1].GetInt32(), MatType.CV_8UC1, Scalar.Black);
            foreach (var run in sample.GetProperty("foreground_runs").EnumerateArray())
                Box(mask, run[1].GetInt32(), run[0].GetInt32(), run[2].GetInt32(), 1);
            using var extracted = GoldWireComponents.Extract(mask);
            Require(extracted.Components.Length == 1, "Single fixture component");
            var expected = sample.GetProperty("features");
            for (int i = 0; i < GoldWireComponents.FeatureNames.Count; i++)
                Require(Math.Abs(extracted.Features[i] - expected[i].GetSingle()) < 1e-6,
                    $"{sample.GetProperty("name")} {GoldWireComponents.FeatureNames[i]}: expected {expected[i]}, actual {extracted.Features[i]}");
            rows.AddRange(extracted.Features);
        }
        using var session = new InferenceSession(rf);
        using var input = OrtValue.CreateTensorValueFromMemory(rows.ToArray(), new long[] { cases.Length, GoldWireComponents.FeatureNames.Count });
        using var options = new RunOptions();
        using var outputs = session.Run(options, new[] { "features" }, new[] { input }, new[] { "ng_probability", "is_ng" });
        var probabilities = outputs[0].GetTensorDataAsSpan<double>();
        var decisions = outputs[1].GetTensorDataAsSpan<bool>();
        for (int i = 0; i < cases.Length; i++)
        {
            double expected = cases[i].GetProperty("ng_probability").GetDouble();
            Require(Math.Abs(probabilities[i] - expected) < 1e-6 && decisions[i] == cases[i].GetProperty("is_ng").GetBoolean(),
                $"RF {cases[i].GetProperty("name")}: expected {expected}, actual {probabilities[i]}");
            Console.WriteLine($"{cases[i].GetProperty("name")}: 13 features verified, NG probability {probabilities[i]:F8}");
        }
    }

    [STAThread]
    static void Main(string[] args)
    {
        CheckExtraction();
        CheckAutomatic();
        CheckManual();
        CheckThinDownsampling();
        SegmentationChecks.Run();
        CheckModel(args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "Assets", "GoldWire", "forest"));
        ProductionChecks.Run();
        Console.WriteLine("Gold wire component and model checks passed.");
    }
}
