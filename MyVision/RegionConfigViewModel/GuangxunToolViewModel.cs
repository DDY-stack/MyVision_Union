using Microsoft.Win32;
using MyVision.Models.Structures;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Regions;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using RegionInfo = MyVision.Models.Structures.RegionInfo;

namespace MyVision.RegionConfigViewModel;

public sealed class GuangxunToolViewModel : BindableBase, INavigationAware
{
    static readonly Dictionary<int, Dictionary<string, string>> ProfileNames = new()
    {
        [7] = new() { ["tia"] = "TIA", ["guiguang_padim"] = "硅光 GUIGUANG" },
        [8] = new()
        {
            ["geliqi"] = "隔离器 GELIQI", ["toujing"] = "透镜 TOUJING", ["bmjsz"] = "板面金手指 BMJSZ",
            ["pd"] = "PD", ["cocjiban"] = "COC 极板"
        },
        [9] = new() { ["guiguang_diff"] = "硅光 GUIGUANG" },
        [10] = new()
        {
            ["AN1"] = "AN1", ["AN2"] = "AN2", ["AN3"] = "AN3",
            ["DIANQIYUANJIAN1"] = "电气元件正面 1", ["DIANQIYUANJIAN2"] = "电气元件正面 2"
        }
    };

    RegionInfo region;
    HalconWindowInfo windowInfo;
    RegionConfigViewModel config;
    int mode, previewVersion;
    bool hasOverlay, isIdle = true;
    string status = "";

    public GuangxunToolInfo Settings { get; private set; }
    public IReadOnlyDictionary<string, string> Profiles => ProfileNames.GetValueOrDefault(mode);
    public string Profile
    {
        get => Settings?.Profile;
        set
        {
            if (value == null || Settings == null || !Profiles.ContainsKey(value) || Profile == value) return;
            Settings.Profile = value;
        }
    }
    public IReadOnlyList<GuangxunParameterField> Parameters { get; private set; } = Array.Empty<GuangxunParameterField>();
    public string PackageLabel => mode switch { 9 => "差分模板目录", 10 => "元件模板（.npz）", _ => "训练模型目录" };
    public string StudioLabel => mode is 7 or 8 ? "打开现场工具训练模型" : "打开现场工具建立模板";
    public string PackageHint => mode switch
    {
        7 => "选择训练生成的完整目录，含 padim.pt、配准参考和阈值文件。",
        8 => "选择对应检测对象的模型目录，含 patchcore.pt、config.json 和 threshold.json。",
        9 => "选择含 template.png、align_ref.png、掩码和 params.json 的目录。参数留空时采用模板值。",
        10 when Profile == "AN1" => "路径留空使用内置 AN1。银胶检测需在所选模板旁提供同名 .silver.npz 标定文件。",
        _ => "选择与当前视图一致的元件模板；同名 .silver.npz 提供银胶标定。"
    };
    public string InputHint => Profile switch
    {
        "geliqi" => "工作区域应包含一个已裁好的隔离器。",
        "toujing" => "每个工作区域框一颗透镜，多个区域可共用模型。",
        "bmjsz" => "输入一张完整金手指图，保持与训练样本相同的视野。",
        "pd" => "工作区域需同时包含定位条和四个待测位置。",
        "cocjiban" => "工作区域需包含极板定位结构及两颗芯片。",
        _ => "工作区域应与建模参考图保持相同视野，并包含配准特征。"
    };

    public bool IsIdle { get => isIdle; private set => SetProperty(ref isIdle, value); }
    public string Status { get => status; private set => SetProperty(ref status, value); }
    public DelegateCommand BrowsePackageCmd { get; }
    public DelegateCommand BrowsePythonCmd { get; }
    public DelegateCommand OpenStudioCmd { get; }
    public DelegateCommand TestCmd { get; }

    public GuangxunToolViewModel()
    {
        BrowsePackageCmd = new DelegateCommand(BrowsePackage);
        BrowsePythonCmd = new DelegateCommand(BrowsePython);
        OpenStudioCmd = new DelegateCommand(OpenStudio);
        TestCmd = new DelegateCommand(Test);
    }

    void BuildParameters()
    {
        var s = Settings;
        var fields = new List<GuangxunParameterField>();
        if (mode is 7 or 8)
            fields.Add(new("异常判定阈值", s.Threshold, v => s.Threshold = v, -double.MaxValue, double.MaxValue));
        if (mode is 7 or 9)
            fields.Add(new("最少配准内点", s.MinInliers, v => s.MinInliers = (int)v.Value, 4, int.MaxValue, required: true, integer: true));
        if (mode == 8 && Profile == "pd")
            fields.Add(new("定位最低匹配分", s.PdMinScore, v => s.PdMinScore = v.Value, 0, 1, required: true));
        if (mode == 9)
        {
            fields.Add(new("差值百分位（%）", s.Pct, v => s.Pct = v, 0, 100));
            fields.Add(new("最小面积（px²）", s.MinArea, v => s.MinArea = v, 0, double.MaxValue));
            fields.Add(new("开运算核（px）", s.OpenK, v => s.OpenK = (int?)v, 0, int.MaxValue, integer: true));
            fields.Add(new("最大长宽比", s.MaxAspect, v => s.MaxAspect = v, 0, double.MaxValue));
        }
        if (mode == 10 && !string.IsNullOrWhiteSpace(s.PackagePath)
            && HasSilverProfile(s.PackagePath))
            fields.Add(new("银胶面积（px²）", s.SilverArea, v => s.SilverArea = (int)v.Value, 100, 800, required: true, integer: true));
        Parameters = fields;
        RaisePropertyChanged(nameof(Parameters));
    }

    static bool HasSilverProfile(string package)
    {
        try { return File.Exists(Path.ChangeExtension(Path.GetFullPath(package.Trim(), AppContext.BaseDirectory), ".silver.npz")); }
        catch (ArgumentException) { return false; }
    }

    void BrowsePackage()
    {
        if (Settings == null) return;
        if (mode == 10)
        {
            var dialog = new OpenFileDialog { Title = "选择当前视图的元件模板", Filter = "元件模板 (*.npz)|*.npz" };
            if (dialog.ShowDialog() == true) Settings.PackagePath = dialog.FileName;
        }
        else
        {
            var dialog = new OpenFolderDialog { Title = "选择" + PackageLabel };
            if (dialog.ShowDialog() == true) Settings.PackagePath = dialog.FolderName;
        }
    }

    void BrowsePython()
    {
        if (Settings == null) return;
        var dialog = new OpenFileDialog { Title = "选择算法环境的 Python 解释器", Filter = "Python 解释器 (python.exe)|python.exe|可执行文件 (*.exe)|*.exe" };
        if (dialog.ShowDialog() == true) Settings.PythonPath = dialog.FileName;
    }

    void OpenStudio()
    {
        if (Settings == null) return;
        try
        {
            Settings.OpenStudio(mode, Profile);
            Status = "现场工具已打开。完成建模后，回到这里选择生成的" + PackageLabel + "。";
        }
        catch (Exception ex) { Status = "打开现场工具失败：" + ex.Message; }
    }

    async void Test()
    {
        if (!IsIdle || Settings == null) return;
        if (Parameters.Any(field => field.Error.Length > 0))
        {
            Status = "请先修正标出的参数。";
            return;
        }
        var source = windowInfo?.MyImage;
        if (source == null || !source.IsInitialized()) { Status = "请先加载工位图像并设置工作区域。"; return; }
        ClearPreview();
        int version = previewVersion, selectedMode = mode;
        var settings = Settings;
        try
        {
            IsIdle = false;
            Status = "正在检测…";
            var timer = Stopwatch.StartNew();
            using var input = region.GetGuangxunInput(source);
            var result = await Task.Run(() => settings.Inspect(selectedMode, input));
            if (version != previewVersion || !ReferenceEquals(source, windowInfo?.MyImage)) return;
            var window = windowInfo.WindowControlWPF?.HalconWindow;
            if (window != null)
            {
                window.ClearWindow();
                window.DispObj(source);
                result.Display(window);
                hasOverlay = true;
            }
            string score = result.Score.HasValue ? $"　分数 {result.Score:G5}" : "";
            string threshold = result.Threshold.HasValue ? $"　阈值 {result.Threshold:G5}" : "";
            Status = $"{(result.IsOk ? "OK" : "NG")}{score}{threshold}　{timer.ElapsedMilliseconds} ms\n{result.Message}";
        }
        catch (Exception ex)
        {
            if (version == previewVersion) Status = "检测失败：" + ex.Message;
        }
        finally { IsIdle = true; }
    }

    void ClearPreview()
    {
        if (hasOverlay) windowInfo?.DisplayReduceRegions();
        PreviewChanged();
    }

    void PreviewChanged()
    {
        previewVersion++;
        Status = "";
        hasOverlay = false;
    }

    void SettingsChanged(object sender, PropertyChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, Settings)) return;
        ClearPreview();
        if (e.PropertyName == nameof(GuangxunToolInfo.Profile))
        {
            RaisePropertyChanged(nameof(Profile));
            RaisePropertyChanged(nameof(PackageHint));
            RaisePropertyChanged(nameof(InputHint));
            BuildParameters();
        }
        else if (e.PropertyName == nameof(GuangxunToolInfo.PackagePath) && mode == 10)
            BuildParameters();
    }

    public void OnNavigatedTo(NavigationContext context)
    {
        Detach();
        region = context.Parameters.GetValue<RegionInfo>("RegionInfo");
        mode = region.ModeIndex;
        windowInfo = context.Parameters.GetValue<HalconWindowInfo>("HalconWindowInfo");
        config = context.Parameters.GetValue<RegionConfigViewModel>("RegionConfig");
        Settings = region.GuangxunInfo;
        if (string.IsNullOrEmpty(Profile) || !Profiles.ContainsKey(Profile)) Settings.Profile = Profiles.Keys.First();
        PropertyChangedEventManager.AddHandler(Settings, SettingsChanged, "");
        config.PreviewReplaced += PreviewChanged;
        RaisePropertyChanged(nameof(Settings));
        RaisePropertyChanged(nameof(Profiles));
        RaisePropertyChanged(nameof(Profile));
        RaisePropertyChanged(nameof(PackageLabel));
        RaisePropertyChanged(nameof(PackageHint));
        RaisePropertyChanged(nameof(InputHint));
        RaisePropertyChanged(nameof(StudioLabel));
        BuildParameters();
    }

    public bool IsNavigationTarget(NavigationContext context) => true;
    public void OnNavigatedFrom(NavigationContext context) => Detach();

    void Detach()
    {
        if (config != null) config.PreviewReplaced -= PreviewChanged;
        if (Settings != null) PropertyChangedEventManager.RemoveHandler(Settings, SettingsChanged, "");
        ClearPreview();
        Settings = null;
        windowInfo = null;
        region = null;
        config = null;
    }
}

public sealed class GuangxunParameterField : BindableBase
{
    readonly Action<double?> apply;
    readonly double min, max;
    readonly bool required, integer;
    string text, error = "";
    public string Label { get; }
    public string Placeholder => required ? "" : "沿用配方";
    public string Error { get => error; private set => SetProperty(ref error, value); }
    public string Text
    {
        get => text;
        set
        {
            if (!SetProperty(ref text, value)) return;
            if (string.IsNullOrWhiteSpace(value) && !required)
            {
                Error = "";
                apply(null);
                return;
            }
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out double parsed)
                || !double.IsFinite(parsed) || parsed < min || parsed > max || (integer && parsed != Math.Truncate(parsed)))
            {
                string bounds = min == -double.MaxValue ? "须为有限数值"
                    : max is int.MaxValue or double.MaxValue ? $"至少为 {min}" : $"范围 {min} 至 {max}";
                Error = $"请输入{(integer ? "整数" : "数值")}，{bounds}。";
                return;
            }
            Error = "";
            apply(parsed);
        }
    }

    internal GuangxunParameterField(string label, double? value, Action<double?> apply, double min, double max,
        bool required = false, bool integer = false)
    {
        Label = label;
        this.apply = apply;
        this.min = min;
        this.max = max;
        this.required = required;
        this.integer = integer;
        text = value?.ToString(CultureInfo.CurrentCulture) ?? "";
    }
}
