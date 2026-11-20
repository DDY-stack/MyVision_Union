using HalconDotNet;
using Models.Structures;
using MyVision.Models.Structures;
using MyVision.RegionConfigView;
using MyVision.RegionConfigViewModel;
using Prism.Services.Dialogs;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static class Program
{
    static int assertions;
    static readonly BindingErrors bindingErrors = new();

    [STAThread]
    static int Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/HandyControl;component/Themes/SkinDefault.xaml")
        });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/HandyControl;component/Themes/Theme.xaml")
        });
        PresentationTraceSources.DataBindingSource.Listeners.Add(bindingErrors);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        int exit = 1;
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(35) };
        timeout.Tick += (_, _) => { Console.Error.WriteLine("FAIL UI harness timeout"); app.Shutdown(1); };
        timeout.Start();
        app.Dispatcher.BeginInvoke(async () =>
        {
            try { await Run(); exit = 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { timeout.Stop(); app.Shutdown(exit); }
        });
        app.Run();
        return exit;
    }

    static async Task Run()
    {
        using var image = MakeImage();
        var info = new TemplateMatchingInfo { ModelClass = ModelClass.shape, ModelName = "ui-open-contour" };
        var vm = new MakeTemplateViewModel();
        var view = new MakeTemplateView { DataContext = vm };
        var window = ShowWindow(view);
        try
        {
            vm.OnDialogOpened(new DialogParameters { { "Image", image }, { "TemplateMatchingInfo", info } });
            await WaitReady(vm);
            Check(vm.HalconWindowInfo.WindowControlWPF?.HalconWindow != null, "native HALCON window initialized");
            Check(vm.CanUseContourEditor && !vm.IsContourEditing, "initial editor mode");
            var regionButton = Button(view, "画区域");
            var convertButton = Button(view, "区域转轮廓");
            var eraseButton = Button(view, "擦轮廓");
            var nccButton = Descendants<RadioButton>(view).Single(b => Equals(b.Content, "灰度模板"));
            Check(convertButton.Command == vm.RegionToContoursCmd, "convert command bound");
            Check(eraseButton.Command == vm.EraseContoursCmd, "erase command bound");
            Check(regionButton.IsEnabled && !eraseButton.IsEnabled, "region controls initially enabled");
            foreach (string caption in new[] { "框选提取边缘", "重新提取", "删除整段", "撤销", "重做", "返回区域" })
                Check(!Descendants<Button>(view).Any(b => Equals(b.Content, caption)), "removed contour button " + caption);
            foreach (string title in new[] { "平滑：", "最短长度：", "低阈值：", "高阈值：" })
                Check(!Descendants<TextBlock>(view).Any(t => t.Text == title), "removed extraction parameter " + title);
            Check(!Descendants<TextBlock>(view).Any(t => t.IsVisible && (t.Text.Contains("当前使用编辑后的轮廓")
                || t.Text.Contains("滚轮可缩放") || t.Text.Contains("左键涂抹") || t.Text.Contains("开放轮廓编辑"))),
                "contour status and help text removed");
            var editorButtons = Descendants<Button>(VisualTreeHelper.GetParent(convertButton)).ToArray();
            Check(editorButtons.Length == 2 && editorButtons.Contains(eraseButton), "contour editor has only convert and erase buttons");

            vm.ThresholdValue = 128;
            vm.ThresholdRegionCmd.Execute();
            HOperatorSet.GenContourRegionXld(Field<HObject>(vm, "finalRegion"), out HObject originalBoundary, "border_holes");
            using var expectedBoundary = originalBoundary;
            HOperatorSet.GetContourXld(expectedBoundary, out HTuple expectedRows, out HTuple expectedColumns);
            using var sourceRows = expectedRows;
            using var sourceColumns = expectedColumns;
            vm.RegionToContoursCmd.Execute();
            await Idle();
            Check(vm.IsContourEditing && !vm.IsRegionEditingAllowed, "region converted to contour mode");
            Check(CountPaths(vm) == 1 && IsClosed(Paths(vm)[0]), "region conversion preserves one closed boundary");
            Check(!regionButton.IsEnabled && eraseButton.IsEnabled && !nccButton.IsEnabled, "contour mode controls bind enabled states");
            var closed = Paths(vm)[0];
            Check(closed.Rows.SequenceEqual(sourceRows.ToDArr()) && closed.Columns.SequenceEqual(sourceColumns.ToDArr()),
                "conversion preserves every original region boundary vertex without edge redetection");

            vm.BrushSize = 8;
            vm.EraseContoursCmd.Execute();
            Check(vm.DrawModel && !vm.CanEdit, "eraser enters interaction mode");
            Call(vm, "OnHMouseDown", vm.HalconWindowInfo.WindowControlWPF, MouseArgs(50, 95));
            Call(vm, "OnHMouseUp", vm.HalconWindowInfo.WindowControlWPF, MouseArgs(50, 105));
            vm.EndDrawCmd.Execute();
            Check(vm.CanEdit && !vm.DrawModel, "end edit restores editing controls");
            Check(CountPaths(vm) == 1 && !IsClosed(Paths(vm)[0]), "eraser opens closed boundary without closing gap");
            var erased = Paths(vm)[0];
            Check(erased.Rows.Length > 2, "retained contour remains usable");
            Check(TemplateContourEditor.FindNearest(Paths(vm), 50, 105, 7) == -1,
                "release endpoint included in erase sweep without intermediate move");
            vm.EraseContoursCmd.Execute();
            Call(vm, "OnHMouseDown", vm.HalconWindowInfo.WindowControlWPF, MouseArgs(10, 10));
            Call(vm, "OnHMouseUp", vm.HalconWindowInfo.WindowControlWPF, MouseArgs(15, 15));
            vm.EndDrawCmd.Execute();
            Check(CountPaths(vm) == 1 && Paths(vm)[0].Rows.SequenceEqual(erased.Rows)
                && Paths(vm)[0].Columns.SequenceEqual(erased.Columns), "eraser miss preserves every contour vertex");

            vm.BrushSize = 200;
            vm.EraseContoursCmd.Execute();
            Call(vm, "OnHMouseDown", vm.HalconWindowInfo.WindowControlWPF, MouseArgs(110, 120));
            Call(vm, "OnHMouseUp", vm.HalconWindowInfo.WindowControlWPF, MouseArgs(110, 120));
            vm.EndDrawCmd.Execute();
            Check(vm.IsContourEditing && CountPaths(vm) == 0, "erase-all retains empty contour mode instead of falling back to region");
            vm.RegionToContoursCmd.Execute();
            Check(CountPaths(vm) == 1 && Paths(vm)[0].Rows.SequenceEqual(sourceRows.ToDArr())
                && Paths(vm)[0].Columns.SequenceEqual(sourceColumns.ToDArr()), "converting again restores original region boundary");
            vm.BrushSize = 8;
            vm.EraseContoursCmd.Execute();
            Call(vm, "OnHMouseDown", vm.HalconWindowInfo.WindowControlWPF, MouseArgs(50, 95));
            Call(vm, "OnHMouseUp", vm.HalconWindowInfo.WindowControlWPF, MouseArgs(50, 105));
            vm.EndDrawCmd.Execute();

            // Preview the retained region-derived contour and its edited open gap.
            await Idle();
            string artifactDirectory = Path.Combine(AppContext.BaseDirectory, "preview");
            Directory.CreateDirectory(artifactDirectory);
            SaveScreenshot(view, Path.Combine(artifactDirectory, "contour-editor.png"));
            HOperatorSet.DumpWindowImage(out HObject nativePreview, vm.HalconWindowInfo.WindowControlWPF.HalconWindow);
            using (nativePreview)
                HOperatorSet.WriteImage(nativePreview, "png", 0, Path.Combine(artifactDirectory, "native-contours.png"));
            Console.WriteLine("UI preview: " + Path.Combine(artifactDirectory, "contour-editor.png"));

            // An existing open template can be reopened without reading or writing user files.
            HOperatorSet.CopyObj(Field<HObject>(vm, "editedContours"), out HObject existingContours, 1, -1);
            HOperatorSet.CopyObj(Field<HObject>(vm, "finalRegion"), out HObject existingRegion, 1, -1);
            var existing = new TemplateMatchingInfo { ModelClass = ModelClass.shape, ModelName = "", IsOpenContour = true };
            existing.TemplateContours.Dispose(); existing.TemplateContours = existingContours;
            existing.TemplateRegion.Dispose(); existing.TemplateRegion = existingRegion;
            await ReopenExisting(image, existing);
            existing.TemplateContours.Dispose();
            existing.TemplateRegion.Dispose();

            Check(bindingErrors.Messages.Count == 0, "no WPF binding errors: " + string.Join("\n", bindingErrors.Messages));
        }
        finally
        {
            vm.OnDialogClosed();
            Check(!Field<HObject>(vm, "editedContours").IsInitialized(), "close releases edited contours");
            window.Close();
            info.TemplateContours.Dispose(); info.TemplateRegion.Dispose();
        }
        Console.WriteLine($"PASS {assertions} native WPF/HALCON UI assertions.");
    }

    static async Task ReopenExisting(HObject image, TemplateMatchingInfo info)
    {
        var vm = new MakeTemplateViewModel();
        var view = new MakeTemplateView { DataContext = vm };
        var window = ShowWindow(view);
        try
        {
            vm.OnDialogOpened(new DialogParameters
            {
                { "Image", image }, { "TemplateMatchingInfo", info }, { "IsEdit", true }
            });
            await WaitReady(vm);
            Check(vm.IsEditMode && vm.IsContourEditing, "existing open template reopens in contour mode");
            Check(CountPaths(vm) >= 1 && Paths(vm).Any(p => !IsClosed(p)), "reopen preserves edited open gaps");
        }
        finally { vm.OnDialogClosed(); window.Close(); }
    }

    static Window ShowWindow(MakeTemplateView view)
    {
        var window = new Window
        {
            Title = "Contour editor isolated verification", Content = view,
            SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false
        };
        window.Show();
        return window;
    }

    static async Task WaitReady(MakeTemplateViewModel vm)
    {
        var timer = Stopwatch.StartNew();
        while (!vm.CanEdit && timer.Elapsed < TimeSpan.FromSeconds(8)) await Task.Delay(20);
        Check(vm.CanEdit, "dialog becomes ready");
        await Idle();
    }

    static async Task Idle()
    {
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        await Task.Delay(40);
    }

    static HObject MakeImage()
    {
        HOperatorSet.GenImageConst(out HObject dark, "byte", 240, 220);
        HOperatorSet.GenRectangle1(out HObject shape, 50, 60, 170, 180);
        using (dark) using (shape)
        {
            HOperatorSet.PaintRegion(shape, dark, out HObject image, 230, "fill");
            return image;
        }
    }

    static HSmartWindowControlWPF.HMouseEventArgsWPF MouseArgs(double row, double col) =>
        (HSmartWindowControlWPF.HMouseEventArgsWPF)Activator.CreateInstance(
            typeof(HSmartWindowControlWPF.HMouseEventArgsWPF), BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, args: new object[] { col, row, row, col, 0, (MouseButton?)MouseButton.Left }, culture: null)!;

    static List<TemplateContourPath> Paths(MakeTemplateViewModel vm) => Field<List<TemplateContourPath>>(vm, "contourPaths");
    static int CountPaths(MakeTemplateViewModel vm) => Paths(vm).Count;
    static bool IsClosed(TemplateContourPath path) => Math.Abs(path.Rows[0] - path.Rows[^1]) < 1e-6 && Math.Abs(path.Columns[0] - path.Columns[^1]) < 1e-6;
    static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;
    static object Call(object target, string name, params object[] args) => target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, args);
    static Button Button(DependencyObject view, string caption) => Descendants<Button>(view).Single(b => Equals(b.Content, caption));

    static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed) yield return typed;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    static void SaveScreenshot(FrameworkElement element, string path)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth),
            (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("FAIL " + name);
        assertions++;
        Console.WriteLine("PASS " + name);
    }

    sealed class BindingErrors : TraceListener
    {
        public List<string> Messages { get; } = new();
        public override void Write(string message) { if (!string.IsNullOrWhiteSpace(message)) Messages.Add(message); }
        public override void WriteLine(string message) => Write(message);
    }
}
