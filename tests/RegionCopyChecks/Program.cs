using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using HalconDotNet;
using MyVision.Models.Structures;
using MyVision.WorkDialogViewModel;
using MyVision.Models;
using UnsupervisedModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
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
        var source = new RegionInfo { Name = "source", ModeIndex = 1, ImageId = new() { "1", "2" } };
        source.RegionRois.Add(Rectangle(10));
        source.ReduceRois.Add(new RoiInfo { IsReduce = true, PaintedRegion = new()
        {
            Rows = new[] { 2, 3 }, ColumnBegin = new[] { 1, 1 }, ColumnEnd = new[] { 4, 4 }
        } });
        source.DeepLearningInfo.LabelInfoList.Add(new("ng") { IsWidthThreshold = true, WidthThreshold = .2 });
        source.DeepLearningInfo.ExpectedClassName = "standard";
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
        Require(copy.ModeIndex == 1 && copy.IsRun && copy.ImageId.SequenceEqual(source.ImageId), "inference routing copied");
        Require(copy.TemplateMatchingInfo.MinScore == .72, "inactive template parameters copied too");
        copy.RegionRois[0].RoiData[0] = 333;
        copy.ReduceRois[0].PaintedRegion.Rows[0] = 44;
        copy.DeepLearningInfo.LabelInfoList[0].WidthThreshold = 999;
        copy.ImageId.Clear();
        copy.TemplateMatchingInfo.MinScore = .51;
        Require(source.RegionRois[0].RoiData[0] == 10 && source.ReduceRois[0].PaintedRegion.Rows[0] == 2
            && source.DeepLearningInfo.LabelInfoList[0].WidthThreshold == .2 && source.ImageId.Count == 2
            && source.TemplateMatchingInfo.MinScore == .72, "nested parameters do not alias source");
        var copy2 = RegionCopyService.Append(regions, source, process);
        Require(copy2.Name == "source_副本2", "repeated copy has unique name");

        string snapshot = RegionCopyService.Capture(source);
        source.DeepLearningInfo.ExpectedClassName = "changed";
        string targetKey = target.RegionKey;
        var pasted = RegionCopyService.Paste(regions, snapshot, target, process);
        Require(regions.Count == 4 && ReferenceEquals(regions[1], pasted) && pasted.Index == 2, "paste replaces in place");
        Require(pasted.RegionKey == targetKey && pasted.Name == "target" && pasted.RegionRois[0].RoiData[0] == 80,
            "paste preserves identity, name and geometry");
        Require(pasted.DeepLearningInfo.ExpectedClassName == "standard" && pasted.IsRun && pasted.ModeIndex == 1, "paste applies captured snapshot");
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
        Require(failed && ReferenceEquals(regions[1], pasted) && pasted.DeepLearningInfo.ExpectedClassName == "standard",
            "failed initialization leaves original target untouched");

        CheckTemplateInitialization();
        CheckLegacyRecipe();
        CheckCommands();
        Console.WriteLine($"PASS {passed} region copy checks.");
    }

    static void CheckTemplateInitialization()
    {
        string path = Path.Combine(Path.GetTempPath(), "region-copy-" + Guid.NewGuid().ToString("N") + ".ncm");
        var source = new RegionInfo { ModeIndex = 2 };
        var regions = new ObservableCollection<RegionInfo> { source };
        try
        {
            HOperatorSet.GenRectangle1(out HObject rectangle, 12, 14, 34, 37);
            using (rectangle)
            {
                HOperatorSet.RegionToBin(rectangle, out HObject image, 220, 20, 64, 56);
                using (image)
                {
                    HOperatorSet.CreateNccModel(image, 1, -0.1, 0.2, "auto", "use_polarity", out HTuple model);
                    try { HOperatorSet.WriteNccModel(model, path); }
                    finally { HOperatorSet.ClearNccModel(model); }
                }
            }
            source.TemplateMatchingInfo.ModelPath = path;
            source.TemplateMatchingInfo.MinScore = .69;
            source.Init(throwOnError: true);
            var copy = RegionCopyService.Append(regions, source, new());
            Require(copy.ModeIndex == 2 && copy.TemplateMatchingInfo.MinScore == .69
                && copy.TemplateMatchingInfo.ModelID.Length == 1 && source.TemplateMatchingInfo.ModelID.Length == 1
                && !ReferenceEquals(copy.TemplateMatchingInfo.ModelID, source.TemplateMatchingInfo.ModelID),
                "template copy loads a fresh handle and preserves matching parameters");
            var pasted = RegionCopyService.Paste(regions, RegionCopyService.Capture(source), copy, new());
            Require(copy.TemplateMatchingInfo.ModelID.Length == 0 && pasted.TemplateMatchingInfo.ModelID.Length == 1
                && source.TemplateMatchingInfo.ModelID.Length == 1, "paste releases only the replaced template handle");
        }
        finally
        {
            foreach (var region in regions)
                region.TemplateMatchingInfo.ClearModel();
            File.Delete(path);
        }
    }

    static void CheckLegacyRecipe()
    {
        const string legacy = """
            { "LocalizationCellInfos": [ { "CellName": "mixed", "HalconWindowInfo": { "Regions": [
                { "Name": "inference", "ModeIndex": 1, "IsRun": true,
                  "DeepLearningInfo": { "AlgorithmIndex": 2, "OnnxModel": { "$type": "EfficientAD", "AnomalyScore": 0.81 } } },
                { "Name": "template", "ModeIndex": 2, "TemplateMatchingInfo": { "MinScore": 0.78 },
                  "DeepLearningInfo": { "AlgorithmIndex": 4, "OnnxModel": { "$type": "HrnetCurveHeatmap" } } },
                { "Name": "capture", "ModeIndex": 0, "IsRun": true, "ImageId": ["A"],
                  "SaveFilePath": "custom-captures", "IsBMP": false, "IsPNG": false, "IsJPG": false, "IsJPG100": true },
                { "Name": "script", "IsRun": false, "ModeIndex": 3 },
                { "Name": "difference", "IsRun": true, "ModeIndex": 4 },
                { "Name": "edge", "ModeIndex": 5, "IsRun": true,
                  "DeepLearningInfo": { "AlgorithmIndex": 4, "OnnxModel": { "$type": "HrnetCurveHeatmap" } } },
                { "Name": "oldPose", "DeepLearningInfo": { "OnnxModel": { "$type": "VitPose" }, "AlgorithmIndex": 3 }, "ModeIndex": 1 },
                { "Name": "oldHrnet", "ModeIndex": 1, "DeepLearningInfo": { "AlgorithmIndex": 4, "OnnxModel": { "$type": "HrnetCurveHeatmap" } } },
                { "Name": "missingMode", "IsRun": true }
            ] } } ] }
            """;
        var project = JsonSerializer.Deserialize<ProInfo>(legacy)!;
        CheckMixedRegions(project);
        string saved = JsonSerializer.Serialize(project);
        Require(!saved.Contains("VitPose") && !saved.Contains("HrnetCurveHeatmap"), "retired model types are omitted on save");
        CheckMixedRegions(JsonSerializer.Deserialize<ProInfo>(saved)!);
        Require(new RegionInfo().ModeIndex == 1, "a newly created region opens in model inference mode");
    }

    static void CheckMixedRegions(ProInfo project)
    {
        var regions = project.LocalizationCellInfos.Single().HalconWindowInfo.Regions.ToDictionary(r => r.Name);
        Require(regions.Count == 9, "all regions survive mixed-project loading");
        var inference = regions["inference"];
        Require(inference.ModeIndex == 1 && inference.IsRun && inference.DeepLearningInfo.OnnxModel is EfficientAD model
            && Math.Abs(model.AnomalyScore - .81) < .00001, "inference keeps its persisted tool ID and model parameters");
        var template = regions["template"];
        Require(template.ModeIndex == 2 && template.IsRun && template.TemplateMatchingInfo.MinScore == .78,
            "stale inactive edge parameters do not invalidate template matching");
        var capture = regions["capture"];
        Require(capture.ModeIndex == 0 && RegionInfo.ToolNames[0] == "图片采集" && capture.IsRun
            && capture.ImageId.SequenceEqual(new[] { "A" }), "XDJ image capture keeps its tool ID and image routing");
        Require(capture.SaveFilePath == "custom-captures" && capture.IsJPG100 && !capture.IsJPG && !capture.IsPNG && !capture.IsBMP,
            "XDJ image capture retains the destination and JPEG 100 setting");
        foreach (string name in new[] { "script", "difference", "edge", "oldPose", "oldHrnet", "missingMode" })
            Require(regions[name].ModeIndex == -1 && !RegionInfo.ToolNames.ContainsKey(regions[name].ModeIndex),
                $"{name} stays unconfigured instead of running a different tool");
        Require(!regions["script"].IsRun, "a disabled retired tool stays disabled");
    }

    static void CheckCommands()
    {
        var vm = new RegionManagerViewModel(null);
        vm.SetCell(new LocalizationCellInfo());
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
        vm.LocalizationCellInfo.HalconWindowInfo.Regions[0].ModeIndex = 2;
        vm.LocalizationCellInfo.HalconWindowInfo.Regions[1].Name = "工作区域_副本";
        vm.CopyRegionParametersCmd.Execute(vm.LocalizationCellInfo.HalconWindowInfo.Regions[0]);
        int previousTheme = MyVision.Models.GlobalData.Instance.sysInfo.ThemeIndex;
        MyVision.Models.GlobalData.Instance.sysInfo.ThemeIndex = 3;
        var view = new RegionManagerView { DataContext = vm };
        view.Measure(new Size(900, 420));
        view.Arrange(new Rect(0, 0, 900, 420));
        RenderPanel(view, "region-copy-preview.png");
        var list = (ListBox)view.FindName("RegionList");
        Require(list.Items.Count == 3 && ReferenceEquals(list.SelectedItem, vm.SelectedRegion),
            "view binds updated region list and selection");
        Console.WriteLine("UI previews: " + AppContext.BaseDirectory);
        MyVision.Models.GlobalData.Instance.sysInfo.ThemeIndex = 2;
        RenderPanel(view, "region-copy-dark-preview.png");
        MyVision.Models.GlobalData.Instance.sysInfo.ThemeIndex = 3;
        ((Expander)view.FindName("GeneratorExpander")).IsExpanded = true;
        view.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        view.Measure(new Size(900, 760));
        view.Arrange(new Rect(0, 0, 900, 760));
        RenderPanel(view, "region-copy-expanded-preview.png");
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
        RenderPanel(labelView, "defect-parameters-preview.png");
        MyVision.Models.GlobalData.Instance.sysInfo.ThemeIndex = previousTheme;
        CheckNarrowPanel(view, vm);
    }

    static void CheckNarrowPanel(RegionManagerView view, RegionManagerViewModel vm)
    {
        var window = new Window
        {
            Content = view, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            Width = 360, Height = 640, Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false
        };
        var cell = new LocalizationCellInfo();
        vm.SetCell(cell);
        var list = (ListBox)view.FindName("RegionList");
        var generator = (Expander)view.FindName("GeneratorExpander");
        var empty = (FrameworkElement)view.FindName("EmptyRegionState");
        generator.IsExpanded = false;
        try
        {
            window.Show();
            RenderPanel(view, "region-panel-empty.png");
            Require(empty.IsVisible && !list.IsVisible && generator.IsVisible,
                "empty panel offers creation without region row actions");

            var regions = cell.HalconWindowInfo.Regions;
            var first = new RegionInfo { Index = 1, Name = "工作区域", ModeIndex = 2 };
            var second = new RegionInfo { Index = 2, Name = "瓶盖检测区域_长区域名称", ModeIndex = 1, ImageId = new() { "7", "8" } };
            regions.Add(first);
            regions.Add(second);
            list.SelectedItem = first;
            foreach (int width in new[] { 360, 480 })
            {
                window.Width = width;
                RenderPanel(view, width == 360 ? "region-panel-narrow.png" : "region-panel-selected.png");
                Require(!empty.IsVisible && list.IsVisible && Math.Abs(view.ActualWidth - width) <= 1,
                    $"region list has the requested {width}-DIP workspace");
                foreach (var region in regions)
                {
                    var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(region);
                    var name = Descendants<TextBox>(row).Single();
                    var enabled = Descendants<CheckBox>(row).Single();
                    var buttons = Descendants<Button>(row).Where(b => b.IsVisible).ToArray();
                    var configure = buttons.Single(b => ReferenceEquals(b.Command, vm.OpenRegionConfigCmd));
                    Require(buttons.Length == 2 && configure.IsEnabled && ReferenceEquals(configure.CommandParameter, region),
                        "only parameters and more actions appear as row buttons");
                    var labels = Descendants<TextBlock>(row).ToArray();
                    var number = labels.Single(t => t.Text == region.Index.ToString("00"));
                    var mode = labels.Single(t => t.Text == RegionInfo.ToolNames[region.ModeIndex]);
                    var imageIds = labels.Single(t => t.Text.Contains(string.Join(", ", region.ImageId)) && t.Text.Contains("ID"));
                    var controls = new FrameworkElement[] { number, name, mode, imageIds, enabled }.Concat(buttons);
                    double center = name.TranslatePoint(new Point(0, name.ActualHeight / 2), view).Y;
                    Require(controls.All(control => {
                        var position = control.TranslatePoint(new Point(0, control.ActualHeight / 2), view);
                        return control.ActualWidth > 0 && position.X >= -1
                            && position.X + control.ActualWidth <= view.ActualWidth + 1 && Math.Abs(position.Y - center) <= 3;
                    }), $"row {region.Index} controls fit on one line at {width} DIP");
                }
            }

            var firstRow = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(first);
            var secondRow = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(second);
            var nameEditor = Descendants<TextBox>(secondRow).Single();
            nameEditor.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                { RoutedEvent = Mouse.PreviewMouseDownEvent });
            Require(ReferenceEquals(list.SelectedItem, second) && ReferenceEquals(nameEditor.ContextMenu, secondRow.ContextMenu),
                "right click on the region name selects that row and offers its own menu");
            list.SelectedItem = first;
            var sourceMenu = OpenMore(secondRow);
            var sourceCommands = sourceMenu.Items.OfType<MenuItem>().ToArray();
            var rowCommands = new ICommand[] { vm.DrawRegionCmd, vm.SaveRegionCmd, vm.CopyRegionCmd,
                vm.CopyRegionParametersCmd, vm.PasteRegionParametersCmd, vm.DelateRegionCmd };
            Require(rowCommands.All(command => sourceCommands.Any(item =>
                ReferenceEquals(item.Command, command) && ReferenceEquals(item.CommandParameter, second))),
                "all row menu commands target the row whose menu was opened");
            Require(sourceCommands.Any(item => ReferenceEquals(item.Command, vm.ClearCopiedParametersCmd)),
                "the context menu includes clearing the parameter clipboard");
            RenderPanel(sourceMenu, "region-row-menu.png");
            InvokeMenuItem(sourceMenu, vm.CopyRegionParametersCmd);
            var destinationMenu = OpenMore(firstRow);
            Require(!ReferenceEquals(destinationMenu, sourceMenu), "each region row owns its context menu");
            InvokeMenuItem(destinationMenu, vm.PasteRegionParametersCmd);
            Require(regions.Count == 2 && regions[0].RegionKey == first.RegionKey && regions[0].Name == first.Name
                && regions[0].ImageId.SequenceEqual(second.ImageId) && ReferenceEquals(regions[1], second),
                "copying from row two and pasting into row one updates only the requested destination");
            generator.IsExpanded = true;
            window.Width = 360;
            RenderPanel(view, "region-panel-generator.png");
            foreach (var button in Descendants<Button>(view).Where(b => b.IsVisible))
            {
                double left = button.TranslatePoint(new Point(), view).X;
                Require(left >= -1 && left + button.ActualWidth <= view.ActualWidth + 1,
                    $"button {button.Content} fits inside the narrow panel");
            }
        }
        finally { window.Close(); }
    }

    static ContextMenu OpenMore(ListBoxItem row)
    {
        var button = Descendants<Button>(row).Single(b => AutomationProperties.GetName(b) == "更多操作");
        var peer = new ButtonAutomationPeer(button);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        row.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var menu = row.ContextMenu;
        Require(menu is { IsOpen: true } && ReferenceEquals(menu.PlacementTarget, row),
            "more actions opens the row's context menu");
        return menu;
    }

    static void InvokeMenuItem(ContextMenu menu, ICommand command)
    {
        var item = menu.Items.OfType<MenuItem>().Single(i => ReferenceEquals(i.Command, command));
        Require(item.IsEnabled, $"{item.Header} is enabled on the intended row");
        var peer = new MenuItemAutomationPeer(item);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        menu.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        menu.IsOpen = false;
    }

    static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                yield return match;
            foreach (var nested in Descendants<T>(child))
                yield return nested;
        }
    }

    static void RenderPanel(FrameworkElement view, string fileName)
    {
        view.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        view.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(AppContext.BaseDirectory, fileName));
        encoder.Save(stream);
    }
}
