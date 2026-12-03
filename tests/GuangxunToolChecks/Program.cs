using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;
using HalconDotNet;
using MyVision.Models.Observers;
using MyVision.Models.Structures;
using MyVision.RegionConfigView;
using MyVision.RegionConfigViewModel;
using MyVision.Views;
using OpenCvSharp;
using Prism.Ioc;
using Prism.Regions;
using Prism.Services.Dialogs;
using Window = System.Windows.Window;
using Rect = OpenCvSharp.Rect;

internal sealed class CheckApp : MyVision.App
{
    protected override Window CreateShell() => null;
    protected override void OnInitialized()
    {
        Dispatcher.BeginInvoke(() =>
        {
            var scratch = Directory.CreateTempSubdirectory("MyVision-光讯-");
            try
            {
                var region = Program.CheckNavigation(Container, scratch.FullName);
                try { Program.CheckProduction(region, scratch.FullName); }
                finally { region.DisposeInspectionModels(); }
                Console.WriteLine("PASS four region tools, native recipe builder, recipe editing and copy, production OK/NG and overlay.");
                Shutdown(0);
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); Shutdown(1); }
            finally { scratch.Delete(true); }
        });
    }
}

internal static class Program
{
    [STAThread]
    static int Main()
    {
        var app = new CheckApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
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
        return app.Run();
    }

    static void Require(bool pass, string message)
    {
        if (!pass) throw new InvalidOperationException(message);
    }

    static void ShowOffscreen(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = window.Top = -10000;
        window.ShowInTaskbar = window.ShowActivated = false;
        window.Show();
        Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    public static RegionInfo CheckNavigation(IContainerProvider container, string output)
    {
        var region = new RegionInfo { ModeIndex = 7, ImageId = new() { "工位1" } };
        var cfg = container.Resolve<RegionConfigViewModel>();
        var dialog = new DialogWindow { DataContext = cfg, Content = new RegionConfigView { DataContext = cfg } };
        try
        {
            ShowOffscreen(dialog);
            using var reference = new HImage("byte", 160, 120);
            cfg.OnDialogOpened(new DialogParameters { { "RegionInfo", region }, { "Image", reference }, { "PreviewStatus", "" } });
            foreach (var (mode, profile, options) in new[] { (7, "tia", 2), (8, "pd", 5), (9, "guiguang_diff", 1), (10, "AN2", 5) })
            {
                region.ModeIndex = mode;
                var active = RegionManager.GetRegionManager(dialog).Regions["ModeRegion"].ActiveViews.Single();
                Require(active is GuangxunToolView, "Prism must activate the Guangxun parameter panel for tool " + mode);
                var editor = (GuangxunToolViewModel)((GuangxunToolView)active).DataContext;
                Require(ReferenceEquals(editor.Settings, region.GuangxunInfo) && editor.Profiles.Count == options,
                    "Prism passed the selected mode's own settings");
                editor.Profile = profile;
                Require(editor.Settings.Profile == profile, "Changing the selection updates the recipe");
                if (mode is 7 or 8)
                {
                    var threshold = editor.Parameters.Single(p => p.Label == "异常判定阈值");
                    threshold.Text = "2";
                    Require(region.GuangxunInfo.Threshold == 2, "Threshold overrides can exceed one");
                    threshold.Text = "nan";
                    Require(threshold.Error.Length > 0 && region.GuangxunInfo.Threshold == 2, "Nonfinite input rejected");
                    threshold.Text = "";
                    Require(threshold.Error.Length == 0 && region.GuangxunInfo.Threshold == null, "Clearing restores model threshold");
                    threshold.Text = mode.ToString();
                    Require(editor.Parameters.Any(p => p.Label == "定位最低匹配分") == (mode == 8), "PD-specific registration controls");
                }
                if (mode == 9)
                    Require(editor.Parameters.Count == 5, "All template difference controls visible");
                CheckBuildDialog(editor, mode, output);
            }
            region.ModeIndex = 9;
            var saved = JsonSerializer.Deserialize<RegionInfo>(RegionCopyService.Capture(region));
            Require(saved.ModeIndex == 9 && saved.GuangxunTools.Count == 4, "Retain current tool and all four independent recipes");
            saved.ModeIndex = 7;
            Require(saved.GuangxunInfo.Threshold == 7, "PaDiM settings survive switch and serialization");
            saved.ModeIndex = 8;
            Require(saved.GuangxunInfo.Threshold == 8 && saved.GuangxunInfo.Profile == "pd", "PatchCore settings survive");
            saved.ModeIndex = 10;
            Require(saved.GuangxunInfo.Profile == "AN2", "Selected component view survives");
            saved.ModeIndex = 9;
            return saved;
        }
        finally { dialog.Close(); region.DisposeInspectionModels(); }
    }

    static void CheckBuildDialog(GuangxunToolViewModel editor, int mode, string output)
    {
        Exception failed = null;
        var dispatcher = Application.Current.Dispatcher;
        var timeout = Stopwatch.StartNew();
        var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        dispatcher.BeginInvoke(() =>
        {
            var builder = Application.Current.Windows.OfType<GuangxunBuildWindow>().Single();
            try
            {
                T Field<T>(string name) where T : FrameworkElement => (T)builder.FindName(name);
                Require(Field<FrameworkElement>("NetworkPanel").IsVisible == (mode is 7 or 8), "Training settings match active algorithm");
                Require(Field<FrameworkElement>("PdPanel").IsVisible == (mode == 8), "PD setup accepts reference and registration boxes");
                if (mode != 9) { builder.Close(); return; }
                Field<Button>("CurrentReferenceButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(Field<TextBlock>("ReferenceName").Text.Contains("160 × 120"), "Use current ROI as reference");
                File.WriteAllText(Path.Combine(output, "示教.json"), """
                    {"imageWidth":160,"imageHeight":120,"shapes":[{"label":"detect","shape_type":"polygon","points":[[10,10],[145,10],[145,105],[10,105]]}]}
                    """);
                Field<TextBox>("AnnotationFile").Text = Path.Combine(output, "示教.json");
                Field<TextBox>("OutputParent").Text = output;
                Field<TextBox>("OutputName").Text = "原生窗口模板";
                watch.Tick += (_, _) =>
                {
                    if (!builder.IsVisible) { watch.Stop(); return; }
                    if (Field<Button>("StartButton").IsEnabled || timeout.Elapsed.TotalSeconds > 60)
                    {
                        failed = new Exception("Native template builder failed: " + Field<TextBlock>("Status").Text);
                        watch.Stop(); builder.Close();
                    }
                };
                watch.Start();
                Field<Button>("StartButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception ex) { failed = ex; watch.Stop(); builder.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        editor.BuildCmd.Execute();
        watch.Stop();
        if (failed != null) throw failed;
        if (mode == 9)
            Require(editor.Settings.PackagePath == Path.Combine(output, "原生窗口模板") &&
                File.Exists(Path.Combine(editor.Settings.PackagePath, "template.png")), "Build button creates and selects a native difference package");
    }

    public static void CheckProduction(RegionInfo region, string output)
    {
        const int width = 240, height = 180, left = 83, top = 61;
        var defect = new Rect(133, 73, 15, 12);
        string package = Directory.CreateDirectory(Path.Combine(output, "差分模板")).FullName;
        using var reference = new Mat(height, width, MatType.CV_8UC1);
        byte[] pixels = new byte[height * width];
        new Random(327).NextBytes(pixels);
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(45 + pixels[i] / 2);
        System.Runtime.InteropServices.Marshal.Copy(pixels, 0, reference.Data, pixels.Length);
        Cv2.GaussianBlur(reference, reference, new OpenCvSharp.Size(3, 3), 0.8);
        Cv2.ImWrite(Path.Combine(package, "template.png"), reference);
        Cv2.ImWrite(Path.Combine(package, "align_ref.png"), reference);
        File.WriteAllText(Path.Combine(package, "params.json"), """{"pct":95,"min_area":40,"open_k":1,"max_aspect":0}""");
        var cell = new LocalizationCellInfo();
        region.RegionRois.Add(new RoiInfo(false, HDrawingObject.HDrawingObjectType.RECTANGLE1,
            new() { top, left, top + height - 1, left + width - 1 }, null));
        region.GuangxunInfo.PackagePath = package;
        cell.HalconWindowInfo.Regions.Add(region);
        var copy = RegionCopyService.Append(cell.HalconWindowInfo.Regions, region, cell.ProcessInfo);
        copy.GuangxunInfo.MinArea = 61;
        Require(region.GuangxunInfo.MinArea == null && copy.GuangxunTools[7].Threshold == 7, "Tool settings copied independently");
        copy.DisposeInspectionModels();
        cell.HalconWindowInfo.Regions.Remove(copy);

        using var full = new Mat(height + top + 25, width + left + 30, MatType.CV_8UC1, Scalar.Black);
        using var work = new Mat(full, new Rect(left, top, width, height));
        reference.CopyTo(work);
        string imagePath = Path.Combine(output, "工位图.png");
        Cv2.ImWrite(imagePath, full);
        using var ok = new HImage(imagePath);
        Cv2.Rectangle(work, defect, Scalar.White, -1);
        Cv2.ImWrite(imagePath, full);
        using var ng = new HImage(imagePath);
        var display = new MyHSmartWindowControlWPF { DataContext = cell };
        var window = new Window { Content = display, Width = 500, Height = 340 };
        try
        {
            ShowOffscreen(window);
            var timer = Stopwatch.StartNew();
            while (display.HalconWindow == null && timer.Elapsed.TotalSeconds < 10)
                Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Require(display.HalconWindow != null, "HALCON display initialized");
            cell.HalconWindowInfo.WindowControlWPF = display;
            cell.ProcessInfo.IsSaveOKResult = cell.ProcessInfo.IsSaveNGResult = true;
            cell.ProcessInfo.ResultSavePath = output;
            bool Run(HImage image) => cell.Run(new ImageInfo { key = "工位1", Image = image });
            Require(Run(ok), "Reference image must pass the production path");
            Require(!Run(ng), "Injected defect must fail the production path");
            string saved = Directory.EnumerateFiles(output, "*_NG.jpg", SearchOption.AllDirectories).Single();
            using var overlay = Cv2.ImRead(saved);
            int x = left + defect.X, y = top + defect.Y + defect.Height - 1;
            Require(overlay.Width == full.Width && overlay.Height == full.Height &&
                Enumerable.Range(y - 3, 7).Any(row => Enumerable.Range(x + 2, defect.Width - 4)
                    .Any(col => { var pixel = overlay.At<Vec3b>(row, col); return pixel.Item2 > pixel.Item0 + 65 && pixel.Item2 > pixel.Item1 + 65; })),
                "Saved defect outline overlaps the injected defect in full-image coordinates");
            region.GuangxunInfo.MinArea = 2000;
            Require(Run(ng), "Changing the area threshold updates the active native model");
            region.GuangxunInfo.PackagePath = Path.Combine(package, "不存在");
            Require(!Run(ok), "Missing package must fail the production region");
        }
        finally { window.Close(); }
    }
}
