using MyVision.Models.Camera;
using MyVision.Models.Structures;
using MyVision.RegionConfigView;
using MyVision.RegionConfigViewModel;
using MyVision.WorkDialogView;
using MyVision.WorkDialogViewModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static class UiChecks
{
    public static void Render()
    {
        if (Application.Current == null)
            throw new InvalidOperationException("Create the themed application on the STA entry thread before running UI checks.");
        var cell = new LocalizationCellInfo();
        cell.ProcessInfo.IsModbusTrigger = true;
        cell.ProcessInfo.IsBnLocateMode = true;
        var region = new RegionInfo { ModeIndex = 2, Name = "BN 区域 1" };
        region.TemplateMatchingInfo.BnResultAddress = "510";
        cell.HalconWindowInfo.Regions.Add(region);
        var processVm = new ProcessingViewModel(new CameraService()) { LocalizationCellInfo = cell };
        var processView = new ProcessingView { DataContext = processVm };
        Layout(processView, 800, 600);
        if (Descendants<ToggleButton>(processView).Any(b => BindingOperations.GetBinding(b, ToggleButton.IsCheckedProperty)
            ?.Path.Path == "LocalizationCellInfo.ProcessInfo.IsBnLocateMode"))
            throw new InvalidOperationException("BN switch must be configured in personalization.");
        var oldTriggerList = Descendants<ItemsControl>(processView).Single(c => BindingOperations.GetBinding(c, ItemsControl.ItemsSourceProperty)
            ?.Path.Path == "LocalizationCellInfo.ProcessInfo.ModbusTriggers");
        if (HasVisibleAncestors(oldTriggerList)) throw new InvalidOperationException("Original trigger list must be hidden in BN mode.");
        Save(processView, 800, 600, "bn-process-ui.png");

        var vm = new PersonalizationViewModel();
        var parameters = new Prism.Services.Dialogs.DialogParameters();
        parameters.Add("RegionInfo", region);
        parameters.Add("LocalizationCellInfo", cell);
        vm.OnDialogOpened(parameters);
        if (!ReferenceEquals(vm.LocalizationCellInfo, cell) || !ReferenceEquals(vm.RegionInfo, region))
            throw new InvalidOperationException("Personalization must edit the original flow and region.");
        var personalization = new PersonalizationView { DataContext = vm };
        Layout(personalization, 620, 760);
        var toggle = Descendants<CheckBox>(personalization).Single(b => BindingOperations.GetBinding(b, ToggleButton.IsCheckedProperty)
            ?.Path.Path == "LocalizationCellInfo.ProcessInfo.IsBnLocateMode");
        if (toggle.IsChecked != true) throw new InvalidOperationException("BN switch binding did not read the enabled mode.");
        toggle.IsChecked = false; Pump();
        if (cell.ProcessInfo.IsBnLocateMode) throw new InvalidOperationException("BN switch must update the original flow.");
        toggle.IsChecked = true; Pump();
        var triggerBox = FindBox(personalization, "LocalizationCellInfo.ProcessInfo.BnTriggerAddress");
        if (triggerBox.Text != "500" || !HasVisibleAncestors(triggerBox))
            throw new InvalidOperationException("BN trigger binding failed in personalization.");
        triggerBox.Text = "600";
        triggerBox.GetBindingExpression(TextBox.TextProperty).UpdateSource();
        if (cell.ProcessInfo.BnTriggerAddress != "600") throw new InvalidOperationException("Trigger changes must update the existing configuration.");
        Save(personalization, 620, 760, "bn-personalization-ui.png");
        var resultBox = FindBox(personalization, "RegionInfo.TemplateMatchingInfo.BnResultAddress");
        if (resultBox.Text != "510" || !HasVisibleAncestors(resultBox))
            throw new InvalidOperationException("BN region result binding failed in personalization.");
        resultBox.BringIntoView(); Pump();
        Save(personalization, 620, 760, "bn-personalization-output-ui.png");
        cell.ProcessInfo.IsFreeTcpTrigger = true;
        vm.OnDialogOpened(parameters);
        Layout(personalization, 620, 760);
        if (vm.SelectedTabIndex != 1) throw new InvalidOperationException("Free TCP flows should open their personalization tab.");
        var standardX = FindBox(personalization, "RegionInfo.PersonalizedConfig.FreeTcpStandardX");
        var standardY = FindBox(personalization, "RegionInfo.PersonalizedConfig.FreeTcpStandardY");
        var relativeOutput = Descendants<CheckBox>(personalization).Single(b =>
            BindingOperations.GetBinding(b, ToggleButton.IsCheckedProperty)?.Path.Path == "RegionInfo.PersonalizedConfig.FreeTcpUseRelativeCompensation");
        if (relativeOutput.IsChecked != false || standardX.IsEnabled || standardY.IsEnabled)
            throw new InvalidOperationException("The absolute-coordinate default must leave the relative translation settings disabled.");
        relativeOutput.IsChecked = true;
        Pump();
        if (!region.PersonalizedConfig.FreeTcpUseRelativeCompensation || !standardX.IsEnabled || !standardY.IsEnabled)
            throw new InvalidOperationException("Enabling relative compensation must update the region and enable its position settings.");
        standardX.Text = "125.5"; standardX.GetBindingExpression(TextBox.TextProperty).UpdateSource();
        standardY.Text = "-45.25"; standardY.GetBindingExpression(TextBox.TextProperty).UpdateSource();
        if (region.PersonalizedConfig.FreeTcpStandardX != 125.5 || region.PersonalizedConfig.FreeTcpStandardY != -45.25
            || !HasVisibleAncestors(standardX) || !HasVisibleAncestors(standardY))
            throw new InvalidOperationException("Free TCP standard position bindings must edit the current region.");
        var compensationX = FindBox(personalization, "RegionInfo.PersonalizedConfig.FreeTcpCompensationX");
        var compensationY = FindBox(personalization, "RegionInfo.PersonalizedConfig.FreeTcpCompensationY");
        var compensationAngle = FindBox(personalization, "RegionInfo.TemplateMatchingInfo.AutoCalibration.AngleOffset");
        compensationX.Text = "1.25"; compensationX.GetBindingExpression(TextBox.TextProperty).UpdateSource();
        compensationY.Text = "-0.5"; compensationY.GetBindingExpression(TextBox.TextProperty).UpdateSource();
        compensationAngle.Text = "3"; compensationAngle.GetBindingExpression(TextBox.TextProperty).UpdateSource();
        if (region.PersonalizedConfig.FreeTcpCompensationX != 1.25 || region.PersonalizedConfig.FreeTcpCompensationY != -0.5
            || region.TemplateMatchingInfo.AutoCalibration.AngleOffset != 3)
            throw new InvalidOperationException("Compensation rows must update the existing region and shared angle offset.");
        foreach (string axis in new[] { "X", "Y", "Angle" })
        {
            var invert = Descendants<CheckBox>(personalization).Single(b => BindingOperations.GetBinding(b, ToggleButton.IsCheckedProperty)
                ?.Path.Path == "RegionInfo.PersonalizedConfig.FreeTcpInvert" + axis);
            if (invert.IsChecked != false || !HasVisibleAncestors(invert))
                throw new InvalidOperationException("Output inversion should default off and be visible.");
            invert.IsChecked = true; Pump();
        }
        if (!region.PersonalizedConfig.FreeTcpInvertX || !region.PersonalizedConfig.FreeTcpInvertY || !region.PersonalizedConfig.FreeTcpInvertAngle)
            throw new InvalidOperationException("Output inversion checkboxes must update the current region.");
        Save(personalization, 620, 760, "free-tcp-personalization-ui.png");
        vm.SelectedTabIndex = 0; Layout(personalization, 620, 760);
        var templateView = new FindModelModeView { DataContext = new FindModelModeViewModel(null) { RegionInfo = region } };
        Layout(templateView, 620, 850);
        if (Descendants<TextBox>(templateView).Any(b => BindingOperations.GetBinding(b, TextBox.TextProperty)
            ?.Path.Path == "RegionInfo.TemplateMatchingInfo.BnResultAddress"))
            throw new InvalidOperationException("BN result parameters must be removed from template matching.");
        region.TemplateMatchingInfo.IsOffsetMode = true; Pump();
        if (!resultBox.IsEnabled) throw new InvalidOperationException("BN result configuration must support offset mode.");
        region.TemplateMatchingInfo.IsDefectMode = true; Pump();
        if (!resultBox.IsEnabled) throw new InvalidOperationException("BN result configuration must support defect mode.");
        var inspection = new RegionInfo { ModeIndex = 1 };
        cell.HalconWindowInfo.Regions.Add(inspection);
        var inspectionParameters = new Prism.Services.Dialogs.DialogParameters();
        inspectionParameters.Add("RegionInfo", inspection);
        inspectionParameters.Add("LocalizationCellInfo", cell);
        vm.OnDialogOpened(inspectionParameters);
        Layout(personalization, 620, 760);
        var needle = Descendants<CheckBox>(personalization).Single(b => BindingOperations.GetBinding(b, ToggleButton.IsCheckedProperty)
            ?.Path.Path == "RegionInfo.DeepLearningInfo.IsBeautyNeedlePatch");
        needle.IsChecked = true;
        Pump();
        if (!HasVisibleAncestors(needle) || !inspection.DeepLearningInfo.IsBeautyNeedlePatch)
            throw new InvalidOperationException("Opening a deep-learning region must retain the editable beauty-needle tab.");
        Console.WriteLine("PASS BN UI bindings, mode visibility and render checks.");
    }

    static TextBox FindBox(DependencyObject root, string path) => Descendants<TextBox>(root).Single(b =>
        BindingOperations.GetBinding(b, TextBox.TextProperty)?.Path.Path == path);

    // Offscreen rendering has no presentation source, so IsVisible would be false even for
    // controls whose full ancestor chain is visible. Check layout visibility instead.
    static bool HasVisibleAncestors(DependencyObject element)
    {
        for (var current = element; current != null; current = VisualTreeHelper.GetParent(current))
            if (current is UIElement ui && ui.Visibility != Visibility.Visible) return false;
        return true;
    }

    static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    static void Layout(FrameworkElement view, int width, int height)
    {
        view.Measure(new Size(width, height));
        view.Arrange(new Rect(0, 0, width, height));
        view.UpdateLayout(); Pump();
    }

    static void Save(FrameworkElement view, int width, int height, string filename)
    {
        view.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        string output = Path.Combine(AppContext.BaseDirectory, filename);
        using var file = File.Create(output);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(file);
        Console.WriteLine("UI render: " + output);
    }
}
