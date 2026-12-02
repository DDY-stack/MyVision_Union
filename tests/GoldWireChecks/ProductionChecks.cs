using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using HalconDotNet;
using MyVision.Models.Observers;
using MyVision.Models.Structures;
using MyVision.Views;
using OpenCvSharp;

static class ProductionChecks
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static RoiInfo Box(int top, int left, int bottom, int right) =>
        new(false, HDrawingObject.HDrawingObjectType.RECTANGLE1, new() { top, left, bottom, right }, null);

    public static void Run()
    {
        var scratch = Directory.CreateTempSubdirectory("MyVision-GoldWire-");
        try
        {
            string original = Path.Combine(AppContext.BaseDirectory, "Assets", "GoldWire", "hrnet");
            string model = Path.Combine(scratch.FullName, "hrnet.onnx");
            File.Copy(Path.Combine(original, "hrnet.onnx"), model);
            var contract = JsonNode.Parse(File.ReadAllText(Path.Combine(original, "model_io.json")))!;
            // An exported threshold of zero makes every tile pixel foreground, independently of
            // execution-provider rounding. This isolates domain clipping and RF classification.
            contract["threshold"] = 0;
            File.WriteAllText(Path.Combine(scratch.FullName, "model_io.json"), contract.ToJsonString());
            CheckInspection(scratch, model);
        }
        finally { scratch.Delete(true); }
    }

    static void CheckInspection(DirectoryInfo output, string segmentationPath)
    {
        var region = new RegionInfo { ModeIndex = GoldWireInfo.ToolId, ImageId = new() { "wire" } };
        region.RegionRois.Add(Box(94, 160, 100, 170));
        region.RegionRois.Add(Box(108, 185, 108, 185)); // detached pixel outside the ring bounding box
        region.ReduceRois.Add(Box(2, 2, 4, 8));
        region.GoldWireInfo.SegmentationModelPath = segmentationPath;
        region.GoldWireInfo.NgThreshold = 1;
        region.GoldWireInfo.FilterMode = 2;
        var cell = new LocalizationCellInfo();
        var regions = cell.HalconWindowInfo.Regions;
        regions.Add(region);
        var copy = RegionCopyService.Append(regions, region, cell.ProcessInfo);
        var restored = JsonSerializer.Deserialize<RegionInfo>(RegionCopyService.Capture(copy))!;
        Check(restored.ModeIndex == GoldWireInfo.ToolId && restored.GoldWireInfo.NgThreshold == 1
            && restored.GoldWireInfo.TileSize == 512 && restored.GoldWireInfo.Overlap == -1
            && restored.GoldWireInfo.SegmentationModelPath == segmentationPath, "Gold wire recipe round trip");
        regions.Clear();
        copy.GoldWireInfo.ReleaseModels();
        regions.Add(restored);

        using var source = new HImage("byte", 300, 180);
        using var crop = restored.GetConfigurationImage(source);
        using var valid = restored.GetGoldWirePreviewImage(crop);
        using (var result = restored.GoldWireInfo.Inspect(valid))
        using (var classes = result.CreateClassMask())
        {
            Check(result.IsOk && result.ComponentCount == 2 && result.NgCount == 0,
                $"Two classified regions, found {result.ComponentCount}, NG {result.NgCount}, foreground {Cv2.CountNonZero(result.SegmentationMask)} at {classes.Size()}");
            Check(classes.At<byte>(1, 1) == 128 && classes.At<byte>(3, 3) == 0 &&
                classes.At<byte>(14, 25) == 128 && classes.At<byte>(8, 15) == 0 &&
                Cv2.CountNonZero(result.SegmentationMask) == 57, "ROI, foreground and exclusion masks");
        }

        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var view = new MyHSmartWindowControlWPF { DataContext = cell };
        var window = new System.Windows.Window { Content = view, Width = 320, Height = 240, Left = -10000, Top = -10000,
            WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            window.Show();
            var timeout = System.Diagnostics.Stopwatch.StartNew();
            while (view.HalconWindow == null && timeout.Elapsed.TotalSeconds < 10)
                app.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Check(view.HalconWindow != null, "HALCON display initialized");
            cell.HalconWindowInfo.WindowControlWPF = view;
            cell.ProcessInfo.IsSaveOKResult = cell.ProcessInfo.IsSaveNGResult = true;
            cell.ProcessInfo.ResultSavePath = output.FullName;
            var image = new ImageInfo { key = "wire", Image = source };
            Check(cell.Run(image), "Production result OK");
            string file = Directory.EnumerateFiles(output.FullName, "*_OK.jpg", SearchOption.AllDirectories).Single();
            using var saved = Cv2.ImRead(file);
            var edge = saved.At<Vec3b>(100, 165);
            Check(saved.Width == 300 && saved.Height == 180 && edge.Item1 > edge.Item0 + 10 && edge.Item1 > edge.Item2 + 10,
                "Saved overlay uses the original-image coordinates");
            restored.GoldWireInfo.NgThreshold = 0.001;
            using (var ng = restored.GoldWireInfo.Inspect(valid))
            using (var classes = ng.CreateClassMask())
                Check(!ng.IsOk && classes.At<byte>(1, 1) == 255, "Overridden RF threshold controls the class mask");
            Check(!cell.Run(image) && Directory.EnumerateFiles(output.FullName, "*_NG.jpg", SearchOption.AllDirectories).Any(),
                "Production NG and saved overlay");
            restored.GoldWireInfo.SegmentationThreshold = 1;
            using var empty = restored.GoldWireInfo.Inspect(valid);
            Check(empty.IsOk && empty.ComponentCount == 0 && Cv2.CountNonZero(empty.SegmentationMask) == 0,
                "Empty foreground yields no classified defects");
            Console.WriteLine("PASS recipe, work ROI, mask export, production OK/NG and saved overlay.");
        }
        finally
        {
            window.Close();
            restored.GoldWireInfo.ReleaseModels();
        }
    }
}
