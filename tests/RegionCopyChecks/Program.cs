using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using HalconDotNet;
using MyVision.Models.Structures;
using MyVision.WorkDialogViewModel;
using OnnxLibary;
using UnsupervisedModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MyVision.WorkDialogView;
using static HalconDotNet.HDrawingObject;

internal static class Program
{
    static int passed;
    static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        passed++;
    }

    static RoiInfo Rectangle(double offset) => new(false, HDrawingObjectType.RECTANGLE1,
        new List<double> { offset, offset, offset + 30, offset + 40 }, null);

    [STAThread]
    static void Main()
    {
        var source = new RegionInfo { Name = "source", ImageId = new() { "1", "2" }, IsPNG = true };
        source.RegionRois.Add(Rectangle(10));
        source.ReduceRois.Add(new RoiInfo { IsReduce = true, PaintedRegion = new()
        {
            Rows = new[] { 2, 3 }, ColumnBegin = new[] { 1, 1 }, ColumnEnd = new[] { 4, 4 }
        } });
        source.DeepLearningInfo.LabelInfoList.Add(new("ng") { IsWidthThreshold = true, WidthThreshold = .2 });
        source.HdevProcedureInfo.HdevProcedureParamInfos.Add(new() { ParamName = "threshold", ParamValue = 123 });
        source.ImageDiffInfo.GrayDiff = 27;
        source.ImageDiffInfo.ShapeSettings.BlackFrameTolerance = 13;
        source.TemplateMatchingInfo.MinScore = .72;
        var target = new RegionInfo { Name = "target", IsRun = false };
        target.RegionRois.Add(Rectangle(80));
        var regions = new ObservableCollection<RegionInfo> { source, target };
        var process = new ProcessInfo();
        var copy = RegionCopyService.Append(regions, source, process);
        Require(regions.Count == 3 && ReferenceEquals(regions[2], copy) && copy.Index == 3, "append at bottom and renumber");
        Require(copy.RegionKey != source.RegionKey && copy.Name == "source_副本", "new identity and clear copy name");
        Require(copy.RegionRois[0].RoiData.SequenceEqual(source.RegionRois[0].RoiData), "append copies work geometry");
        Require(!ReferenceEquals(copy.Region, source.Region) && !copy.Region.IsInitialized(), "runtime regions are fresh");
        Require(copy.IsPNG && copy.ImageId.SequenceEqual(source.ImageId), "capture parameters copied");
        Require(copy.ImageDiffInfo.GrayDiff == 27 && copy.ImageDiffInfo.ShapeSettings.BlackFrameTolerance == 13
            && copy.TemplateMatchingInfo.MinScore == .72, "inactive tool parameters copied too");
        copy.RegionRois[0].RoiData[0] = 333;
        copy.ReduceRois[0].PaintedRegion.Rows[0] = 44;
        copy.DeepLearningInfo.LabelInfoList[0].WidthThreshold = 999;
        copy.ImageId.Clear();
        copy.HdevProcedureInfo.HdevProcedureParamInfos[0].ParamValue = 888;
        Require(source.RegionRois[0].RoiData[0] == 10 && source.ReduceRois[0].PaintedRegion.Rows[0] == 2
            && source.DeepLearningInfo.LabelInfoList[0].WidthThreshold == .2 && source.ImageId.Count == 2
            && source.HdevProcedureInfo.HdevProcedureParamInfos[0].ParamValue == 123, "nested parameters do not alias source");
        var copy2 = RegionCopyService.Append(regions, source, process);
        Require(copy2.Name == "source_副本2", "repeated copy has unique name");

        string snapshot = RegionCopyService.Capture(source);
        source.ImageDiffInfo.GrayDiff = 90;
        string targetKey = target.RegionKey;
        var pasted = RegionCopyService.Paste(regions, snapshot, target, process);
        Require(regions.Count == 4 && ReferenceEquals(regions[1], pasted) && pasted.Index == 2, "paste replaces in place");
        Require(pasted.RegionKey == targetKey && pasted.Name == "target" && pasted.RegionRois[0].RoiData[0] == 80,
            "paste preserves identity, name and geometry");
        Require(pasted.ImageDiffInfo.GrayDiff == 27 && pasted.IsRun && pasted.IsPNG, "paste applies captured snapshot");
        pasted.RegionRois[0].RoiData[0] = 81;
        Require(target.RegionRois[0].RoiData[0] == 80, "paste also detaches target geometry");
        var pasted2 = RegionCopyService.Paste(regions, snapshot, copy2, process);
        pasted.DeepLearningInfo.LabelInfoList[0].WidthThreshold = 900;
        Require(pasted2.DeepLearningInfo.LabelInfoList[0].WidthThreshold == .2, "repeat paste creates independent parameters");
        var restored = JsonSerializer.Deserialize<RegionInfo>(JsonSerializer.Serialize(pasted2))!;
        Require(restored.RegionKey == pasted2.RegionKey && restored.DeepLearningInfo.LabelInfoList[0].IsWidthThreshold,
            "copied parameters persist with region identity");

        // Actual initialization must rebuild configured model objects, without retaining loaded source handles.
        source.ModeIndex = 1;
        source.DeepLearningInfo.AlgorithmIndex = 2;
        source.DeepLearningInfo.OnnxModel = new EfficientAD { AnomalyScore = .83f };
        var aiCopy = RegionCopyService.Append(regions, source, process);
        Require(aiCopy.DeepLearningInfo.OnnxModel is EfficientAD ad && ad.AnomalyScore == .83f
            && !ReferenceEquals(ad, source.DeepLearningInfo.OnnxModel), "AI configuration is deep copied");
        source.DeepLearningInfo.AlgorithmIndex = 3;
        source.DeepLearningInfo.OnnxModel = null;
        var poseCopy = RegionCopyService.Append(regions, source, process);
        Require(poseCopy.ModeIndex == 5 && poseCopy.DeepLearningInfo.OnnxModel is VitPose,
            "copy calls initialization and normalizes legacy AI edge mode");
        source.ModeIndex = 5;
        source.DeepLearningInfo.AlgorithmIndex = 4;
        var hrnetCopy = RegionCopyService.Append(regions, source, process);
        Require(hrnetCopy.DeepLearningInfo.OnnxModel is HrnetCurveHeatmap, "HRNet runtime is initialized too");

        // Loading failure must neither append nor replace the original destination.
        source.ModeIndex = 1;
        source.DeepLearningInfo.AlgorithmIndex = 0;
        source.DeepLearningInfo.ModelPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".onnx");
        string invalid = RegionCopyService.Capture(source);
        int before = regions.Count;
        bool failed = false;
        try { RegionCopyService.Append(regions, source, process); }
        catch { failed = true; }
        Require(failed && regions.Count == before, "failed initialization never appends");
        failed = false;
        try { RegionCopyService.Paste(regions, invalid, pasted, process); }
        catch { failed = true; }
        Require(failed && ReferenceEquals(regions[1], pasted) && pasted.ImageDiffInfo.GrayDiff == 27,
            "failed initialization leaves original target untouched");

        CheckImageDiffInitialization();
        CheckCommands();
        Console.WriteLine($"PASS {passed} region copy checks.");
    }

    static void CheckImageDiffInitialization()
    {
        string imagePath = Path.Combine(Path.GetTempPath(), "region-copy-" + Guid.NewGuid().ToString("N") + ".png");
        HOperatorSet.GenImageConst(out HObject image, "byte", 80, 60);
        using (image)
            HOperatorSet.WriteImage(image, "png", 0, imagePath);
        try
        {
            var source = new RegionInfo { ModeIndex = 4 };
            source.ImageDiffInfo.TemplateRelPath = imagePath;
            source.Init();
            var regions = new ObservableCollection<RegionInfo> { source };
            var copy = RegionCopyService.Append(regions, source, new());
            Require(copy.ImageDiffInfo.TemplateImage?.IsInitialized() == true
                && !ReferenceEquals(copy.ImageDiffInfo.TemplateImage, source.ImageDiffInfo.TemplateImage),
                "difference copy reloads independent template image");
            var oldTemplate = copy.ImageDiffInfo.TemplateImage;
            var pasted = RegionCopyService.Paste(regions, RegionCopyService.Capture(source), copy, new());
            Require(!oldTemplate.IsInitialized() && pasted.ImageDiffInfo.TemplateImage.IsInitialized()
                && source.ImageDiffInfo.TemplateImage.IsInitialized(), "paste releases old template without touching source");
            source.ImageDiffInfo.TemplateImage.Dispose();
            pasted.ImageDiffInfo.TemplateImage.Dispose();
        }
        finally { File.Delete(imagePath); }
    }

    static void CheckCommands()
    {
        var vm = new RegionManagerViewModel(null);
        var source = new RegionInfo { Name = "source" };
        var target = new RegionInfo { Name = "target" };
        vm.LocalizationCellInfo.HalconWindowInfo.Regions.Add(source);
        vm.LocalizationCellInfo.HalconWindowInfo.Regions.Add(target);
        Require(!vm.PasteRegionParametersCmd.CanExecute(target), "paste disabled before copying");
        vm.CopyRegionParametersCmd.Execute(source);
        Require(vm.PasteRegionParametersCmd.CanExecute(target) && !vm.PasteRegionParametersCmd.CanExecute(source),
            "paste enabled only on destination rows");
        vm.PasteRegionParametersCmd.Execute(target);
        Require(vm.SelectedRegion.Name == "target" && vm.CopyStatus.Contains("重新初始化"), "paste selects result and reports reinitialization");
        vm.CopyRegionCmd.Execute(source);
        Require(ReferenceEquals(vm.SelectedRegion, vm.LocalizationCellInfo.HalconWindowInfo.Regions.Last()),
            "append selects last row for easy editing");
        vm.ClearCopiedParametersCmd.Execute();
        Require(!vm.PasteRegionParametersCmd.CanExecute(source), "clear clipboard disables paste");
        CheckView(vm);
    }

    static void CheckView(RegionManagerViewModel vm)
    {
        var app = Application.Current ?? new Application();
        app.Resources = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse("""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:mat="clr-namespace:MaterialDesignThemes.Wpf;assembly=MaterialDesignThemes.Wpf">
                <ResourceDictionary.MergedDictionaries>
                    <mat:BundledTheme BaseTheme="Light" PrimaryColor="BlueGrey" SecondaryColor="Blue"/>
                    <ResourceDictionary Source="pack://application:,,,/HandyControl;component/Themes/SkinDefault.xaml"/>
                    <ResourceDictionary Source="pack://application:,,,/MaterialDesignThemes.Wpf;component/Themes/MaterialDesign3.Defaults.xaml"/>
                    <ResourceDictionary Source="pack://application:,,,/HandyControl;component/Themes/Theme.xaml"/>
                </ResourceDictionary.MergedDictionaries>
            </ResourceDictionary>
            """);
        vm.LocalizationCellInfo.HalconWindowInfo.Regions[0].Name = "工作区域";
        vm.LocalizationCellInfo.HalconWindowInfo.Regions[0].ModeIndex = 5;
        vm.LocalizationCellInfo.HalconWindowInfo.Regions[1].Name = "工作区域_副本";
        vm.CopyRegionParametersCmd.Execute(vm.LocalizationCellInfo.HalconWindowInfo.Regions[0]);
        int previousTheme = MyVision.Models.GlobalData.Instance.sysInfo.ThemeIndex;
        MyVision.Models.GlobalData.Instance.sysInfo.ThemeIndex = 3;
        var view = new RegionManagerView { DataContext = vm };
        view.Measure(new Size(900, 420));
        view.Arrange(new Rect(0, 0, 900, 420));
        view.UpdateLayout();
        var bitmap = new RenderTargetBitmap(900, 420, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string preview = Path.Combine(AppContext.BaseDirectory, "region-copy-preview.png");
        using (var stream = File.Create(preview)) encoder.Save(stream);
        var list = (System.Windows.Controls.ListBox)view.FindName("RegionList");
        Require(list.Items.Count == 3 && ReferenceEquals(list.SelectedItem, vm.SelectedRegion),
            "view binds updated region list and selection");
        Console.WriteLine("UI preview: " + preview);
        MyVision.Models.GlobalData.Instance.sysInfo.ThemeIndex = 2;
        view.UpdateLayout();
        bitmap = new RenderTargetBitmap(900, 420, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(Path.Combine(AppContext.BaseDirectory, "region-copy-dark-preview.png"))) encoder.Save(stream);
        MyVision.Models.GlobalData.Instance.sysInfo.ThemeIndex = 3;
        ((System.Windows.Controls.Expander)view.FindName("GeneratorExpander")).IsExpanded = true;
        view.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        view.Measure(new Size(900, 760));
        view.Arrange(new Rect(0, 0, 900, 760));
        view.UpdateLayout();
        bitmap = new RenderTargetBitmap(900, 760, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(Path.Combine(AppContext.BaseDirectory, "region-copy-expanded-preview.png"))) encoder.Save(stream);
        var labelView = new MyVision.RegionConfigView.LabelInfoView
        {
            DataContext = new MyVision.RegionConfigViewModel.LabelInfoViewModel
            {
                LabelInfoList = new() { new("ng") { IsDiagonalThreshold = true, DiagonalThreshold = .5,
                    IsWidthThreshold = true, WidthThreshold = .3, IsHeightThreshold = true, HeightThreshold = .4,
                    IsSegLengthThreshold = true, SegLengthThreshold = 1.2 } }
            }
        };
        labelView.Measure(new Size(1140, double.PositiveInfinity));
        labelView.Arrange(new Rect(new System.Windows.Point(), labelView.DesiredSize));
        labelView.UpdateLayout();
        bitmap = new RenderTargetBitmap((int)Math.Ceiling(labelView.ActualWidth), (int)Math.Ceiling(labelView.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(labelView);
        encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(Path.Combine(AppContext.BaseDirectory, "defect-parameters-preview.png"))) encoder.Save(stream);
        MyVision.Models.GlobalData.Instance.sysInfo.ThemeIndex = previousTheme;
    }
}
