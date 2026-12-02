using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HalconDotNet;
using MaterialDesignThemes.Wpf;
using MyLibrary0;
using MyVision.Models;
using MyVision.Models.Observers;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using MyVision.Views;
using MyVision.WorkDialogView;
using MyVision.WorkDialogViewModel;
using Prism.Services.Dialogs;

internal static class Program
{
    static int assertions;
    [STAThread]
    static int Main()
    {
        var temp = Directory.CreateTempSubdirectory("MyVision-WorkPanel-");
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", temp.FullName + Path.DirectorySeparatorChar);
        try
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources = (ResourceDictionary)XamlReader.Parse("""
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
            app.Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    await Run(timeout.Token);
                    app.Shutdown(0);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine(ex);
                    app.Shutdown(1);
                }
            });
            return app.Run();
        }
        finally
        {
            if (temp.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetTempPath())
                && temp.Name.StartsWith("MyVision-WorkPanel-", StringComparison.Ordinal))
                temp.Delete(recursive: true);
        }
    }

    static async Task Run(CancellationToken token)
    {
        var global = GlobalData.Instance;
        global.ProjectSelected = "work-panel-check";
        var dialogs = new RecordingDialogs();
        using var server = new TcpServerHelper(IPAddress.Loopback, 0);
        var vm = new WorkViewModel(dialogs, null, new ImageObservable(), server);
        var work = new WorkView { DataContext = vm };
        var window = new Window
        {
            Content = work, Width = 1440, Height = 880, Left = -10000, Top = -10000,
            WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false
        };
        try
        {
            window.Show();
            await Idle(token);
            await VerifyWorkspace(work, vm, dialogs, token);
            Console.WriteLine($"PASS {assertions} work panel assertions");
        }
        finally
        {
            if (vm.IsRunning) vm.StopRun();
            window.Close();
        }
    }

    static LocalizationCellInfo Station(string name, string regionName)
    {
        var cell = new LocalizationCellInfo { CellName = name };
        cell.HalconWindowInfo.Regions.Add(new RegionInfo { Name = regionName, ModeIndex = 2 });
        return cell;
    }

    static async Task VerifyWorkspace(WorkView work, WorkViewModel vm, RecordingDialogs dialogs, CancellationToken token)
    {
        var global = GlobalData.Instance;
        var tabs = (TabControl)work.FindName("SideTabs");
        var management = (TabControl)work.FindName("ManagementTabs");
        Check(tabs != null && management != null, "right-side management tabs exist");
        Check(vm.SelectedCell == null && vm.ProcessingPanel.LocalizationCellInfo == null
            && vm.RegionPanel.LocalizationCellInfo == null, "empty project has no active editing target");

        var first = Station("A", "template A");
        var second = Station("B", "template B");
        var cells = global.proInfo.LocalizationCellInfos;
        cells.Add(first);
        cells.Add(second);
        await Idle(token);
        PressStation(work, first);
        await Idle(token);
        CheckSelection(vm, first);
        PressStation(work, second);
        await Idle(token);
        CheckSelection(vm, second);
        Check(dialogs.Calls.Count == 0, "selecting the station card opens no dialog");
        var viewport = first.HalconWindowInfo.WindowControlWPF;
        Check(viewport?.HalconWindow != null, "station A's rendered HALCON window initialized");
        bool imagePressed = false;
        viewport.HMouseDown += (_, _) => imagePressed = true;
        UIElement imageSurface = (UIElement)Find<Image>(viewport).FirstOrDefault() ?? viewport;
        imageSurface.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = Mouse.MouseDownEvent
        });
        await Idle(token);
        Check(imagePressed && ReferenceEquals(vm.SelectedCell, first), "HALCON image click selects its station");

        PressStation(work, second);
        Check(SelectTab(management, "流程管理"), "flow tab is available for the selected station");
        await Idle(token);
        Check(tabs.SelectedIndex == 0 && management.SelectedIndex == 0, "flow tab opens the embedded editor");
        var flow = Find<ProcessingView>(work).Single(v => v.IsVisible);
        Check(ReferenceEquals(flow.DataContext, vm.ProcessingPanel) && Window.GetWindow(flow) == Window.GetWindow(work),
            "flow editor shares the workbench window and view model");
        var tcp = Find<ToggleButton>(flow).Single(toggle =>
            toggle.GetBindingExpression(ToggleButton.IsCheckedProperty)?.ParentBinding.Path.Path == "LocalizationCellInfo.ProcessInfo.IsTcpTrigger");
        tcp.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
        await Idle(token);
        Check(!second.ProcessInfo.IsTcpTrigger && first.ProcessInfo.IsTcpTrigger, "bound input edits only the selected station");
        await VerifyFlowOptions(work, flow, second, first, token);

        Check(SelectTab(management, "区域管理"), "region tab is available for the selected station");
        await Idle(token);
        Check(tabs.SelectedIndex == 0 && management.SelectedIndex == 1, "region tab opens the embedded editor");
        var editor = Find<RegionManagerView>(work).Single(v => v.IsVisible);
        var regionList = (ListBox)editor.FindName("RegionList");
        Check(ReferenceEquals(editor.DataContext, vm.RegionPanel) && Window.GetWindow(editor) == Window.GetWindow(work)
            && ReferenceEquals(regionList.ItemsSource, second.HalconWindowInfo.Regions), "embedded region list belongs to station B");
        var leftCards = Find<Border>(work).Where(b => b.Name == "WindowCard").ToList();
        foreach (var card in leftCards)
        {
            var actions = Find<Button>(card).Where(b => ReferenceEquals(b.CommandParameter, card.DataContext)).ToList();
            Check(actions.Count == 2
                && actions.Any(b => ReferenceEquals(b.Command, vm.RunningCmd) && Equals(b.ToolTip, "运行测试"))
                && actions.Any(b => ReferenceEquals(b.Command, vm.DelLocalizationCellCmd) && Equals(b.ToolTip, "删除窗口")),
                "station toolbar contains only run test and delete window");
        }
        double panelLeft = tabs.TranslatePoint(new Point(), work).X;
        Check(leftCards.Count == 2 && leftCards.All(b => b.TranslatePoint(new Point(b.ActualWidth, 0), work).X <= panelLeft + 1)
            && tabs.ActualWidth >= 300 && panelLeft + tabs.ActualWidth <= work.ActualWidth + 1,
            $"rendered stations stay to the left of the {tabs.ActualWidth:F0}-DIP management panel");
        var otherRegion = new RegionInfo { Name = "second region", ModeIndex = 2 };
        second.HalconWindowInfo.Regions.Add(otherRegion);
        regionList.SelectedIndex = 0;
        await Idle(token);
        var configure = Find<Button>(editor).Single(b => ReferenceEquals(b.Command, vm.RegionPanel.OpenRegionConfigCmd)
            && ReferenceEquals(b.CommandParameter, otherRegion));
        InvokeButton(configure);
        await Idle(token);
        Check(dialogs.Calls.Count == 1 && dialogs.Calls[0] == ("RegionConfigView", true, otherRegion),
            "each row opens its own modal parameters even when another region was selected");
        second.HalconWindowInfo.Regions.Remove(otherRegion);

        VerifyDrawingOwnership(work, vm.RegionPanel, second, first);
        PressStation(work, first);
        await Idle(token);
        CheckSelection(vm, first);
        Check(ReferenceEquals(regionList.ItemsSource, first.HalconWindowInfo.Regions)
            && !ReferenceEquals(vm.RegionPanel.SelectedRegion, second.HalconWindowInfo.Regions[0]),
            "changing station releases the previous region selection");
        Check(dialogs.Calls.Count == 1, "switching management tabs keeps their content on the workbench");

        vm.StartRun();
        await Idle(token);
        var activeButton = Find<Button>(editor).Single(b => ReferenceEquals(b.Command, vm.RegionPanel.OpenRegionConfigCmd));
        Check(vm.IsRunning && !activeButton.IsEnabled, "running locks region edits");
        bool reachedFlow = SelectTab(management, "流程管理");
        if (reachedFlow)
        {
            await Idle(token);
            var activeFlow = Find<ProcessingView>(work).Single(v => v.IsVisible);
            Check(!Find<ToggleButton>(activeFlow).Any(t => t.IsEnabled), "running locks flow edits");
        }
        else Check(!management.IsEnabled, "running locks both management tabs");
        vm.StopRun();
        Check(SelectTab(management, "流程管理"), "flow tab is available after stopping");
        await Idle(token);
        Check(Find<ProcessingView>(work).Where(v => v.IsVisible).SelectMany(Find<ToggleButton>).Any(b => b.IsEnabled),
            "stopping restores the flow editor");

        foreach (string header in new[] { "日志", "项目配置" })
        {
            Check(SelectTab(tabs, header), header + " tab remains accessible");
            await Idle(token);
            Check(ReferenceEquals(vm.SelectedCell, first), header + " tab preserves the selected station");
        }
        cells.Remove(first);
        await Idle(token);
        Check(!ReferenceEquals(vm.SelectedCell, first) && !ReferenceEquals(vm.ProcessingPanel.LocalizationCellInfo, first)
            && !ReferenceEquals(vm.RegionPanel.LocalizationCellInfo, first), "deleting the current station releases both editors");
        PressStation(work, second);
        await Idle(token);
        CheckSelection(vm, second);

        var replacement = Station(second.CellName, "replacement template");
        var newProject = new ProInfo();
        newProject.LocalizationCellInfos.Add(replacement);
        global.proInfo = newProject;
        await Idle(token);
        Check(!ReferenceEquals(vm.SelectedCell, second) && !ReferenceEquals(vm.RegionPanel.LocalizationCellInfo, second),
            "replacing the project releases the previous same-named station");
        PressStation(work, replacement);
        await Idle(token);
        CheckSelection(vm, replacement);
        newProject.LocalizationCellInfos.Clear();
        await Idle(token);
        Check(vm.SelectedCell == null && vm.ProcessingPanel.LocalizationCellInfo == null
            && vm.RegionPanel.LocalizationCellInfo == null, "removing the last station clears both editors");
    }

    static void CheckSelection(WorkViewModel vm, LocalizationCellInfo cell)
    {
        Check(ReferenceEquals(vm.SelectedCell, cell) && ReferenceEquals(vm.ProcessingPanel.LocalizationCellInfo, cell)
            && ReferenceEquals(vm.RegionPanel.LocalizationCellInfo, cell), "card click binds both editors to " + cell.CellName);
    }

    static async Task VerifyFlowOptions(WorkView work, ProcessingView flow, LocalizationCellInfo cell,
        LocalizationCellInfo other, CancellationToken token)
    {
        TextBox Field(string name) => Find<TextBox>(flow)
            .SingleOrDefault(box => AutomationProperties.GetName(box) == name && box.IsVisible);
        void Toggle(string property, bool enabled)
        {
            var button = Find<ToggleButton>(flow).Single(b =>
                b.GetBindingExpression(ToggleButton.IsCheckedProperty)?.ParentBinding.Path?.Path.Split('.').Last() == property);
            Check(button.IsVisible && button.IsEnabled, property + " is reachable");
            button.SetCurrentValue(ToggleButton.IsCheckedProperty, enabled);
            flow.UpdateLayout();
        }

        flow.Width = 360;
        flow.HorizontalAlignment = HorizontalAlignment.Left;
        await Idle(token);
        Toggle(nameof(ProcessInfo.IsTcpTrigger), true);
        Check(Field("图像宽度") == null && Field("原图保存目录") == null && Field("结果图保存目录") == null
            && Field("NG 区域保存目录") == null, "unused crop and save settings are hidden");
        Check(Field("像素精度") != null, "calibration is accessible with cropping disabled");
        var cropSwitch = Find<CheckBox>(flow).Single(b => AutomationProperties.GetName(b) == "启用图像定位裁剪");
        Check(cropSwitch.ActualWidth >= 275 && cropSwitch.InputHitTest(new Point(4, cropSwitch.ActualHeight / 2)) != null,
            "the crop switch can be clicked on the label side of its row");
        SaveFlowPreview(flow, "flow-panel-default.png");

        Toggle(nameof(ProcessInfo.IsPosition), true);
        var testPosition = Find<Button>(flow).Single(b => Equals(b.Content, "定位测试"));
        Check(!testPosition.IsEnabled, "position test waits for the selection of a procedure");
        Field("图像宽度").SetCurrentValue(TextBox.TextProperty, "144");
        Check(Field("允许偏差") == null, "crop tolerance waits for the size check");
        Toggle(nameof(ProcessInfo.IsCheckPositionSize), true);
        Field("允许偏差").SetCurrentValue(TextBox.TextProperty, "7");
        Toggle(nameof(ProcessInfo.IsPosition), false);
        Check(Field("允许偏差") == null && cell.ProcessInfo.ImageWidth == 144 && cell.ProcessInfo.PositionSizeTolerance == 7,
            "disabling crop preserves its width and tolerance");
        Toggle(nameof(ProcessInfo.IsPosition), true);
        Check(Field("允许偏差")?.Text == "7", "reopening crop restores the edited tolerance");

        Toggle(nameof(ProcessInfo.IsSaveOKImage), true);
        string path = @"D:\检测归档\产品 A\一号工位\白班\批次记录\本地检测图片\图像原始数据";
        Field("原图保存目录").SetCurrentValue(TextBox.TextProperty, path);
        Check(Equals(Field("原图保存目录").ToolTip, path), "raw path tooltip shows the complete edited directory");
        Toggle(nameof(ProcessInfo.IsSaveNGImage), true);
        Toggle(nameof(ProcessInfo.IsSaveOKImage), false);
        Check(Field("原图保存目录") != null && Field("结果图保存目录") == null, "NG raw images keep only the raw directory visible");
        Toggle(nameof(ProcessInfo.IsSaveNGImage), false);
        Check(Field("原图保存目录") == null && cell.ProcessInfo.ImageSavePath == path, "hiding the raw directory keeps its value");
        Toggle(nameof(ProcessInfo.IsSaveNGImage), true);
        Toggle(nameof(ProcessInfo.IsSaveOKResult), true);
        Toggle(nameof(ProcessInfo.IsSaveNGResult), true);
        Toggle(nameof(ProcessInfo.IsSaveOKResult), false);
        Toggle(nameof(ProcessInfo.IsSaveNgImagePart), true);
        Toggle(nameof(ProcessInfo.IsSaveByQrCode), true);
        Check(Field("原图保存目录")?.Text == path && Field("结果图保存目录") != null && Field("NG 区域保存目录") != null,
            "each enabled output presents its own directory");
        var browseButtons = Find<Button>(flow).Where(b => b.IsVisible && b.CommandParameter is "image" or "result" or "ngpart").ToList();
        Check(browseButtons.Count == 3 && browseButtons.All(b => Find<PackIcon>(b)
            .Any(icon => icon.Kind == PackIconKind.FolderOutline && icon.IsVisible && icon.ActualWidth > 0)),
            "all three directory buttons display folder icons");
        Check(Find<Button>(flow).Where(b => b.IsVisible).All(b => {
            var left = b.TranslatePoint(new Point(), flow).X;
            return left >= -1 && left + b.ActualWidth <= flow.ActualWidth + 1;
        }), "all visible flow buttons fit within a 360-DIP panel");
        SaveFlowPreview(flow, "flow-panel-configured.png");

        PressStation(work, other);
        await Idle(token);
        Check(Field("图像宽度") == null && Field("原图保存目录") == null && !other.ProcessInfo.IsSaveByQrCode,
            "station switch hides options disabled for the new station");
        PressStation(work, cell);
        await Idle(token);
        Check(Field("图像宽度")?.Text == "144" && Field("原图保存目录")?.Text == path && cell.ProcessInfo.IsSaveByQrCode,
            "switching back restores the original station settings");
        flow.ClearValue(FrameworkElement.WidthProperty);
        flow.ClearValue(FrameworkElement.HorizontalAlignmentProperty);
    }

    static void SaveFlowPreview(ProcessingView flow, string name)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(flow.ActualWidth), (int)Math.Ceiling(flow.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        bitmap.Render(flow);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var directory = Path.GetDirectoryName(typeof(Program).Assembly.Location);
        using var file = File.Create(Path.Combine(directory, name));
        encoder.Save(file);
    }

    static void VerifyDrawingOwnership(WorkView work, RegionManagerViewModel panel,
        LocalizationCellInfo owner, LocalizationCellInfo next)
    {
        var window = owner.HalconWindowInfo;
        var saved = window.Regions.Single();
        saved.RegionRois.Add(new RoiInfo(false, HDrawingObject.HDrawingObjectType.RECTANGLE1,
            new List<double> { 20, 20, 40, 40 }, null));
        owner.RegionWidth = owner.RegionHeight = 20;
        owner.RowNum = 1;
        owner.ColNum = 2;
        using var image = new HImage("byte", 160, 160);
        window.ShowImage(image);
        window.DrawRoiCmd.Execute("r1");
        try
        {
            foreach (bool array in new[] { false, true })
            {
                PressStation(work, owner);
                var manual = window.DrawingObjList.ToList();
                if (array) panel.GenerateRoisCmd.Execute();
                else panel.DrawRegionCmd.Execute(saved);
                var preview = window.DrawingObjList.Except(manual).Select(r => r.DrawingObject).ToList();
                string mode = array ? "array" : "saved region";
                Check(preview.Count == (array ? 2 : 1) && preview.All(h => h.IsInitialized()), mode + " preview attaches live handles");
                window.DrawRoiCmd.Execute("r1");
                manual.Add(window.DrawingObjList.Last());
                PressStation(work, next);
                Check(window.DrawingObjList.SequenceEqual(manual)
                    && manual.All(r => RoiInfo.TryFromDrawingObject(r.DrawingObject, out _))
                    && preview.All(h => !h.IsInitialized()), mode + " switch clears only the panel's handles and preserves manual ROIs");
            }
        }
        finally { window.ClearAllRoi(); }
    }

    static bool SelectTab(TabControl tabs, string title)
    {
        var tab = tabs.Items.OfType<TabItem>().Single(t => Equals(t.Header, title));
        if (!tab.IsEnabled) return false;
        tab.SetCurrentValue(TabItem.IsSelectedProperty, true);
        return true;
    }

    static async Task Idle(CancellationToken token)
    {
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle, token);
    }

    static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var item = stack.Pop();
            if (item is T match) yield return match;
            for (int i = VisualTreeHelper.GetChildrenCount(item) - 1; i >= 0; i--)
                stack.Push(VisualTreeHelper.GetChild(item, i));
        }
    }

    static void PressStation(WorkView work, LocalizationCellInfo cell)
    {
        var title = Find<CellNameEditor>(work).Single(editor => ReferenceEquals(editor.DataContext, cell));
        var target = Find<TextBlock>(title).First();
        var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = Mouse.PreviewMouseDownEvent
        };
        target.RaiseEvent(click);
    }

    static void InvokeButton(Button button)
    {
        var peer = new ButtonAutomationPeer(button);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
    }

    static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        assertions++;
        Console.WriteLine("PASS " + label);
    }

    sealed class RecordingDialogs : IDialogService
    {
        public List<(string Name, bool Modal, RegionInfo Region)> Calls { get; } = new();

        public void ShowDialog(string name, IDialogParameters parameters, Action<IDialogResult> callback)
            => Calls.Add((name, true, parameters.GetValue<RegionInfo>("RegionInfo")));

        public void ShowDialog(string name, IDialogParameters parameters, Action<IDialogResult> callback, string windowName)
            => ShowDialog(name, parameters, callback);

        public void Show(string name, IDialogParameters parameters, Action<IDialogResult> callback)
            => Calls.Add((name, false, null));

        public void Show(string name, IDialogParameters parameters, Action<IDialogResult> callback, string windowName)
            => Show(name, parameters, callback);
    }
}
