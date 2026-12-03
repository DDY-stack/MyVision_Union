using HalconDotNet;
using Microsoft.Win32;
using MyVision.Models.Guangxun;
using MyVision.Models.Structures;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using FilePath = System.IO.Path;
using RegionInfo = MyVision.Models.Structures.RegionInfo;

namespace MyVision.RegionConfigView;

public partial class GuangxunBuildWindow : Window
{
    sealed record Area(string Role, Point[] Points)
    {
        public int[][] Coordinates => Points.Select(p => new[] { (int)p.X, (int)p.Y }).ToArray();
        public int[] Bounds => new[] { (int)Points.Min(p => p.X), (int)Points.Min(p => p.Y), (int)Points.Max(p => p.X), (int)Points.Max(p => p.Y) };
    }

    readonly int mode;
    readonly string profile;
    readonly GuangxunToolInfo settings;
    readonly HObject currentImage;
    readonly List<Area> areas = new();
    readonly List<Point> polygon = new();
    readonly Dictionary<string, string> roles;
    DirectoryInfo scratch;
    string referencePath = "";
    Point? dragStart, dragEnd;
    double zoom = 1;
    bool busy;
    public string BuiltPath { get; private set; }

    bool IsAnomaly => mode is GuangxunToolInfo.Padim or GuangxunToolInfo.PatchCore;
    bool IsRegister => profile is "pd" or "cocjiban";
    bool UsesAnnotations => mode != GuangxunToolInfo.PatchCore;
    string RoleKey => Role.SelectedValue as string;

    public GuangxunBuildWindow(int mode, string profile, GuangxunToolInfo settings, HObject currentImage)
    {
        this.mode = mode;
        this.profile = profile;
        this.settings = settings;
        this.currentImage = currentImage;
        InitializeComponent();
        Title = IsAnomaly ? "训练异常检测模型" : "建立检测模板";
        ProfileName.Text = RegionInfo.ToolNames[mode] + " · " + profile.ToUpperInvariant();
        DataHint.Text = mode switch
        {
            GuangxunToolInfo.Components => "选择同视图主参考和至少一张独立 OK 图。每个元件画一个矩形，或导入已有元件标注。",
            GuangxunToolInfo.Difference => "选择主参考图，示教检测区及需要排除的区域。可选择同款 OK 图建立模板。",
            GuangxunToolInfo.Padim => "选择配准参考图和检测区。OK 图用于训练，NG 图用于阈值标定。",
            _ when profile == "pd" => "在参考原图画一个定位条框和四个检测框。可直接导入已建好的 PD 配准配置。",
            _ when profile == "cocjiban" => "分别框出上、下芯片。已有工艺可直接导入含摆正坐标的 COC 配准配置。",
            _ => "选择与当前工作区域视野一致的单件 OK 样本。NG 样本用于阈值标定。"
        };
        roles = mode switch
        {
            GuangxunToolInfo.Components => new() { ["component"] = "元件框" },
            GuangxunToolInfo.Difference => new() { ["detect"] = "检测区", ["shield"] = "屏蔽区" },
            GuangxunToolInfo.Padim => new() { ["detect"] = "检测区" },
            _ when profile == "pd" => new() { ["strip"] = "定位条", ["box"] = "检测位置" },
            _ when profile == "cocjiban" => new() { ["upper"] = "上芯片", ["lower"] = "下芯片" },
            _ => new()
        };
        Role.ItemsSource = roles;
        if (roles.Count > 0) Role.SelectedIndex = 0;
        SetVisible(TeachControls, roles.Count > 0);
        SetVisible(AnnotationPanel, UsesAnnotations);
        SetVisible(RoiLabelPanel, mode is GuangxunToolInfo.Padim or GuangxunToolInfo.Difference);
        SetVisible(ConfigPanel, IsAnomaly);
        SetVisible(NgPanel, IsAnomaly);
        SetVisible(NetworkPanel, IsAnomaly);
        SetVisible(FeaturesPanel, mode == GuangxunToolInfo.Padim);
        SetVisible(MemoryPanel, mode == GuangxunToolInfo.PatchCore);
        SetVisible(SamplesAreCropped, mode == GuangxunToolInfo.Padim || IsRegister);
        SetVisible(InsetPanel, mode is GuangxunToolInfo.Difference or GuangxunToolInfo.Padim);
        SetVisible(PdPanel, profile == "pd");
        SetVisible(CocPanel, profile == "cocjiban");
        CurrentReferenceButton.IsEnabled = currentImage?.IsInitialized() == true;
        OutputName.Text = $"{profile}_{DateTime.Now:yyyyMMdd_HHmmss}" + (mode == GuangxunToolInfo.Components ? ".npz" : "");
        RefreshDrawing();
    }

    static void SetVisible(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    string Scratch(string name) => FilePath.Combine((scratch ??= Directory.CreateTempSubdirectory("MyVision-build-")).FullName, name);

    void PickReference(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFileDialog { Title = "选择配方参考图", Filter = "图像|*.bmp;*.png;*.jpg;*.jpeg;*.tif;*.tiff" };
        if (dialog.ShowDialog(this) == true) Attempt(() => LoadReference(dialog.FileName));
    }

    void UseCurrent(object sender, RoutedEventArgs args) => Attempt(() =>
    {
        string path = Scratch(Guid.NewGuid().ToString("N") + ".png");
        HOperatorSet.WriteImage(currentImage, "png", 0, path);
        LoadReference(path, "当前工作区域");
    });

    void LoadReference(string path, string display = null)
    {
        var bitmap = new BitmapImage();
        using (var stream = File.OpenRead(path))
        {
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
        }
        bitmap.Freeze();
        if (areas.Count + polygon.Count > 0 && MessageBox.Show(this, "更换参考图会清除当前画出的区域，继续吗？",
            Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        CancelDrag();
        areas.Clear();
        polygon.Clear();
        Reference.Source = bitmap;
        ImageFrame.Width = bitmap.PixelWidth;
        ImageFrame.Height = bitmap.PixelHeight;
        referencePath = path;
        ReferenceName.Text = $"{display ?? FilePath.GetFileName(path)}　{bitmap.PixelWidth} × {bitmap.PixelHeight} px";
        zoom = 1;
        UpdateScale();
        Status.Text = "";
    }

    void FitImage(object sender, RoutedEventArgs args) { zoom = 1; UpdateScale(); }
    void ZoomIn(object sender, RoutedEventArgs args) { zoom = Math.Min(32, zoom * 1.5); UpdateScale(); }
    void ZoomOut(object sender, RoutedEventArgs args) { zoom = Math.Max(1, zoom / 1.5); UpdateScale(); }
    void ViewerResized(object sender, SizeChangedEventArgs args) => UpdateScale();
    void UpdateScale()
    {
        if (Reference?.Source == null || Viewer.ActualWidth <= 0 || Viewer.ActualHeight <= 0) return;
        double fit = Math.Min(Math.Max(1, Viewer.ActualWidth - 18) / ImageFrame.Width,
                              Math.Max(1, Viewer.ActualHeight - 18) / ImageFrame.Height);
        ImageScale.ScaleX = ImageScale.ScaleY = fit * zoom;
        RefreshDrawing();
    }

    void RoleChanged(object sender, SelectionChangedEventArgs args)
    {
        if (PolygonMode == null) return;
        SetVisible(PolygonMode, RoleKey is "detect" or "shield");
        PolygonMode.IsChecked = false;
        DrawingModeChanged(sender, args);
    }

    void DrawingModeChanged(object sender, RoutedEventArgs args)
    {
        polygon.Clear();
        CancelDrag();
        bool multiPoint = PolygonMode.IsChecked == true;
        SetVisible(FinishPolygonButton, multiPoint);
        TeachHint.Text = multiPoint ? "依次单击顶点，右键或点击“完成多边形”闭合。" : "在参考图上按住左键拖出矩形。";
        RefreshDrawing();
    }

    Point Pixel(MouseEventArgs args)
    {
        var point = args.GetPosition(Drawing);
        return new Point(Math.Clamp(Math.Round(point.X), 0, ImageFrame.Width), Math.Clamp(Math.Round(point.Y), 0, ImageFrame.Height));
    }

    void BeginDraw(object sender, MouseButtonEventArgs args)
    {
        if (busy || Reference.Source == null || RoleKey == null) return;
        if (PolygonMode.IsChecked == true) polygon.Add(Pixel(args));
        else
        {
            dragStart = dragEnd = Pixel(args);
            Drawing.CaptureMouse();
        }
        RefreshDrawing();
        args.Handled = true;
    }

    void MoveDraw(object sender, MouseEventArgs args)
    {
        if (dragStart.HasValue) { dragEnd = Pixel(args); RefreshDrawing(); }
    }

    void EndDraw(object sender, MouseButtonEventArgs args)
    {
        if (dragStart is not Point first) return;
        var second = Pixel(args);
        CancelDrag();
        if (Math.Abs(first.X - second.X) >= 2 && Math.Abs(first.Y - second.Y) >= 2)
            AddArea(RectanglePoints(first, second));
        else RefreshDrawing();
        args.Handled = true;
    }

    static Point[] RectanglePoints(Point first, Point second)
    {
        double x = Math.Min(first.X, second.X), y = Math.Min(first.Y, second.Y);
        double r = Math.Max(first.X, second.X), b = Math.Max(first.Y, second.Y);
        return new[] { new Point(x, y), new Point(r, y), new Point(r, b), new Point(x, b) };
    }

    void CancelDrag() { if (Drawing.IsMouseCaptured) Drawing.ReleaseMouseCapture(); dragStart = dragEnd = null; }
    void FinishPolygon(object sender, RoutedEventArgs args)
    {
        if (polygon.Count < 3)
        {
            if (polygon.Count > 0) Status.Text = "多边形至少需要三个顶点。";
            return;
        }
        var points = polygon.ToArray();
        polygon.Clear();
        AddArea(points);
        args.Handled = true;
    }

    void AddArea(Point[] points)
    {
        if (RoleKey is "detect" or "strip" or "upper" or "lower") areas.RemoveAll(area => area.Role == RoleKey);
        if (RoleKey == "box" && areas.Count(area => area.Role == "box") >= 4)
        { Status.Text = "PD 已有四个检测框，可先撤销最近的框。"; RefreshDrawing(); return; }
        areas.Add(new Area(RoleKey, points));
        if (UsesAnnotations) AnnotationFile.Clear();
        Status.Text = "";
        RefreshDrawing();
    }

    void Undo(object sender, RoutedEventArgs args)
    {
        if (polygon.Count > 0) polygon.RemoveAt(polygon.Count - 1);
        else if (areas.Count > 0) areas.RemoveAt(areas.Count - 1);
        RefreshDrawing();
    }

    void RefreshDrawing()
    {
        if (Drawing == null) return;
        Drawing.Children.Clear();
        double thickness = 2.0 / Math.Max(.01, ImageScale.ScaleX);
        void Outline(IEnumerable<Point> points, Brush brush, bool closed)
        {
            var vertices = new PointCollection(points);
            if (vertices.Count == 0) return;
            if (closed) vertices.Add(vertices[0]);
            var line = new Polyline { Stroke = brush, StrokeThickness = thickness, Points = vertices, IsHitTestVisible = false };
            Drawing.Children.Add(line);
            if (vertices.Count == 1)
            {
                var dot = new Ellipse { Fill = brush, Width = thickness * 2, Height = thickness * 2 };
                Canvas.SetLeft(dot, vertices[0].X - thickness); Canvas.SetTop(dot, vertices[0].Y - thickness);
                Drawing.Children.Add(dot);
            }
        }
        foreach (var area in areas)
            Outline(area.Points, area.Role == "shield" ? Brushes.OrangeRed : Brushes.SpringGreen, true);
        Outline(polygon, Brushes.Gold, false);
        if (dragStart is Point start && dragEnd is Point end) Outline(RectanglePoints(start, end), Brushes.Gold, true);
        AreaSummary.Text = string.Join("　", areas.GroupBy(area => area.Role).Select(group => $"{roles[group.Key]} {group.Count()}"));
    }

    void BrowseFile(object sender, RoutedEventArgs args)
    {
        string kind = (string)((Button)sender).Tag;
        var dialog = new OpenFileDialog { Filter = kind == "backbone" ? "特征骨干|*.safetensors;*.onnx" : "JSON 文件 (*.json)|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        if (kind == "backbone") { BackboneFile.Text = dialog.FileName; return; }
        Attempt(() =>
        {
            var json = ReadObject(dialog.FileName);
            if (kind == "annotation")
            {
                if (json["shapes"] is not JsonArray { Count: > 0 }) throw new InvalidDataException("标注文件缺少 shapes 区域。");
                SelectAnnotation(dialog.FileName);
                Status.Text = "将使用导入标注的原始几何和编号。重新示教可替换该标注。";
            }
            else
            {
                PopulateRegistration(json, dialog.FileName);
                ConfigFile.Text = dialog.FileName;
                Status.Text = "工艺配置已选取。左侧有示教区域时采用本次示教的配准框。";
            }
        });
    }

    void SelectAnnotation(string path)
    {
        areas.Clear(); polygon.Clear(); RefreshDrawing();
        AnnotationFile.Text = path;
        if (mode == GuangxunToolInfo.Components) return;
        var labels = (ReadObject(path)["shapes"] as JsonArray)?.Select(s => (string)s?["label"])
            .Where(s => !string.IsNullOrWhiteSpace(s) && s != "shield").Distinct().ToArray() ?? Array.Empty<string>();
        RoiLabel.ItemsSource = labels;
        RoiLabel.Text = labels.Contains("detect") ? "detect" : labels.Contains("codex_roi") ? "codex_roi" : labels.FirstOrDefault() ?? "detect";
    }

    void PopulateRegistration(JsonObject config, string path)
    {
        JsonNode data = mode == GuangxunToolInfo.Padim ? config[profile]?["board"] ?? config["board"]
            : IsRegister ? config[profile]?["register"] ?? config["register"] ?? config : null;
        if (data == null) return;
        string Resolve(string key)
        {
            string value = (string)data[key];
            return string.IsNullOrWhiteSpace(value) ? "" : FilePath.GetFullPath(value, FilePath.GetDirectoryName(path));
        }
        string reference = Resolve("reference_image");
        if (File.Exists(reference)) LoadReference(reference);
        if (mode == GuangxunToolInfo.Padim)
        {
            string annotation = Resolve("reference_json");
            if (File.Exists(annotation))
            {
                SelectAnnotation(annotation);
                if (data["roi_label"] != null) RoiLabel.Text = (string)data["roi_label"];
            }
            var inset = data["inset"];
            foreach (var (key, field) in new[] { ("top", InsetTop), ("bottom", InsetBottom), ("left", InsetLeft), ("right", InsetRight) })
                if (inset != null) field.Text = (inset is JsonObject ? inset[key]?.ToString() : inset.ToString()) ?? "0";
        }
        else if (profile == "pd") PdSize.Text = data["roi_size"]?.ToString() ?? "180";
        else
        {
            Search.Text = data["search"]?.ToString() ?? "100";
            MatchScore.Text = data["score_th"]?.ToString() ?? "0.55";
            var margins = new[] { MarginT, MarginB, MarginL, MarginR };
            var margin = data["margin"];
            var defaults = new[] { "120", "30", "120", "120" };
            for (int i = 0; i < margins.Length; i++) margins[i].Text = margin is JsonArray { Count: 4 } a ? a[i].ToString() : margin is JsonValue ? margin.ToString() : defaults[i];
        }
    }

    void BrowseFolder(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog(this) != true) return;
        var field = (string)((Button)sender).Tag switch { "ok" => OkDirectory, "ng" => NgDirectory, _ => OutputParent };
        field.Text = dialog.FolderName;
    }

    void SaveTeaching(object sender, RoutedEventArgs args) => Attempt(() =>
    {
        var config = IsRegister ? ConfigJson() : null;
        string annotation = IsRegister ? null : AnnotationJson();
        var save = new SaveFileDialog { DefaultExt = ".json", Filter = "JSON 文件|*.json", FileName = profile + (IsRegister ? "_工艺.json" : "_标注.json") };
        if (save.ShowDialog(this) != true) return;
        if (config != null && scratch != null && FilePath.GetDirectoryName(referencePath) == scratch.FullName)
        {
            // A reference captured from the work region currently exists only for this dialog.
            string stem = FilePath.GetFileNameWithoutExtension(save.FileName) + "_参考";
            string folder = FilePath.GetDirectoryName(save.FileName), name = stem + ".png";
            for (int n = 2; File.Exists(FilePath.Combine(folder, name)); n++) name = $"{stem}_{n}.png";
            File.Copy(referencePath, FilePath.Combine(folder, name));
            config[profile]["register"]["reference_image"] = name;
        }
        File.WriteAllText(save.FileName, config?.ToJsonString(Pretty) ?? annotation);
    });

    static readonly JsonSerializerOptions Pretty = new(JsonSerializerOptions.Default) { WriteIndented = true };
    static JsonObject ReadObject(string path) => JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException("工艺或标注 JSON 必须是对象。");
    string AnnotationJson()
    {
        if (polygon.Count > 0) throw new InvalidDataException("请先完成正在绘制的多边形。");
        if (!string.IsNullOrWhiteSpace(AnnotationFile.Text))
        {
            var original = ReadObject(AnnotationFile.Text.Trim());
            if (mode == GuangxunToolInfo.Components) return original.ToJsonString(Pretty);
            var imported = original["shapes"] as JsonArray ?? throw new InvalidDataException("标注缺少 shapes 区域。");
            string label = RoiLabel.Text.Trim();
            var choice = imported.Where(s => (string)s?["label"] == label).ToList();
            if (label == "shield" || choice.Count != 1) throw new InvalidDataException("所选标签须对应一个检测区。");
            var subset = new JsonArray();
            var detect = choice[0].DeepClone(); detect["label"] = "detect"; subset.Add(detect);
            foreach (var shield in imported.Where(s => (string)s?["label"] == "shield")) subset.Add(shield.DeepClone());
            original["shapes"] = subset;
            return original.ToJsonString(Pretty);
        }
        if (mode == GuangxunToolInfo.Components ? areas.Count == 0 : !areas.Any(area => area.Role == "detect"))
            throw new InvalidDataException("请在参考图上示教检测区域，或选择已有标注。");
        var shapes = areas.Select((area, index) => new
        {
            label = area.Role, description = area.Role == "component" ? $"{profile}-P{index + 1:0000}" : "",
            shape_type = area.Role == "component" ? "rectangle" : "polygon",
            points = area.Role == "component" ? new[] { area.Coordinates[0], area.Coordinates[2] } : area.Coordinates
        });
        return JsonSerializer.Serialize(new { imageWidth = (int)ImageFrame.Width, imageHeight = (int)ImageFrame.Height, shapes }, Pretty);
    }

    static JsonObject Section(JsonObject parent, string key)
    {
        if (parent[key] is JsonObject value) return value;
        if (parent[key] != null) throw new InvalidDataException($"工艺配置的 {key} 须为 JSON 对象。");
        var section = new JsonObject(); parent[key] = section; return section;
    }

    JsonObject ConfigJson()
    {
        string path = ConfigFile.Text.Trim();
        var config = path.Length == 0 ? new JsonObject() : ReadObject(path);
        var product = Section(config, profile);
        if (IsRegister && areas.Count > 0)
        {
            var reg = Section(product, "register");
            reg["reference_image"] = referencePath;
            if (profile == "pd")
            {
                var strip = areas.SingleOrDefault(a => a.Role == "strip");
                var boxes = areas.Where(a => a.Role == "box").ToList();
                if (strip == null || boxes.Count != 4) throw new InvalidDataException("PD 需要一个定位条和四个检测框。");
                reg["jianjie_bbox"] = JsonSerializer.SerializeToNode(strip.Bounds);
                reg["boxes"] = JsonSerializer.SerializeToNode(boxes.Select(a => a.Bounds));
            }
            else
            {
                var upper = areas.SingleOrDefault(a => a.Role == "upper");
                var lower = areas.SingleOrDefault(a => a.Role == "lower");
                if (upper == null || lower == null) throw new InvalidDataException("COC 极板需要分别框选上芯片和下芯片。");
                reg.Remove("boxes");
                reg["source_boxes"] = JsonSerializer.SerializeToNode(new[] { upper.Bounds, lower.Bounds });
            }
        }
        else if (IsRegister)
        {
            var reg = product["register"] as JsonObject ?? config["register"] as JsonObject;
            if (reg == null && (config["boxes"] != null || config["source_boxes"] != null)) reg = config;
            if (reg == null) throw new InvalidDataException("请示教定位区域，或导入该工件的配准配置。");
            if (reg.Parent != product) { reg = (JsonObject)reg.DeepClone(); product["register"] = reg; }
            string old = (string)reg["reference_image"];
            if (referencePath.Length > 0) reg["reference_image"] = referencePath;
            else if (!string.IsNullOrEmpty(old)) reg["reference_image"] = FilePath.GetFullPath(old, FilePath.GetDirectoryName(FilePath.GetFullPath(path)));
        }
        if (IsRegister)
        {
            var reg = Section(product, "register");
            if (profile == "pd") reg["roi_size"] = ReadInt(PdSize, "波导口裁图边长", 1);
            else
            {
                reg["search"] = ReadInt(Search, "精修搜索半径", 0);
                reg["score_th"] = ReadDouble(MatchScore, "精修最低匹配分", 0, 1);
                reg["margin"] = JsonSerializer.SerializeToNode(new[] { MarginT, MarginB, MarginL, MarginR }.Select(f => ReadInt(f, "摆正裁图边距", 0)));
            }
        }
        if (mode == GuangxunToolInfo.Padim) Section(config, "board")["roi_label"] = "detect";
        if (IsAnomaly)
        {
            string key = mode == GuangxunToolInfo.Padim ? "padim" : "patchcore";
            var options = (JsonObject)((product[key] as JsonObject ?? config[key] as JsonObject)?.DeepClone() ?? new JsonObject());
            if (Backbone.SelectedIndex > 0) options["backbone"] = (string)((ComboBoxItem)Backbone.SelectedItem).Content;
            if (InputWidth.Text.Length != 0 || InputHeight.Text.Length != 0)
                options["target_size"] = new JsonArray(ReadInt(InputHeight, "输入高", 1), ReadInt(InputWidth, "输入宽", 1));
            if (mode == GuangxunToolInfo.Padim)
            {
                if (FeatureCount.Text.Length != 0) options["n_features"] = ReadInt(FeatureCount, "特征数", 1);
                config["padim"] = options.DeepClone();
            }
            else
            {
                if (BankSize.Text.Length != 0) options["max_bank_size"] = ReadInt(BankSize, "记忆库最大样本数", 1);
                if (Neighbors.Text.Length != 0) options["num_neighbors"] = ReadInt(Neighbors, "近邻数", 1);
                if (BankRatio.Text.Length != 0) options["coreset_sampling_ratio"] = ReadDouble(BankRatio, "采样比例", double.Epsilon, 1);
            }
            product[key] = options;
        }
        return config;
    }

    static int ReadInt(TextBox field, string label, int min)
    {
        if (!int.TryParse(field.Text.Trim(), out var value) || value < min) throw new InvalidDataException($"{label}须为 ≥ {min} 的整数。");
        return value;
    }
    static double ReadDouble(TextBox field, string label, double min, double max)
    {
        if (!double.TryParse(field.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var value)
            || !double.IsFinite(value) || value < min || value > max) throw new InvalidDataException($"{label}数值超出范围。");
        return value;
    }

    GuangxunBuildRequest Request()
    {
        if (polygon.Count > 0 || dragStart.HasValue) throw new InvalidDataException("请先完成正在示教的区域。");
        if (UsesAnnotations && !File.Exists(referencePath)) throw new InvalidDataException("请先选择主参考图。");
        string parent = OutputParent.Text.Trim(), name = OutputName.Text.Trim();
        if (!Directory.Exists(parent)) throw new InvalidDataException("请选择现有的保存目录。");
        if (string.IsNullOrEmpty(name) || name != FilePath.GetFileName(name) || name.IndexOfAny(FilePath.GetInvalidFileNameChars()) >= 0 || name is "." or "..")
            throw new InvalidDataException("请填写模型或模板名称。");
        if (mode == GuangxunToolInfo.Components && !name.EndsWith(".npz", StringComparison.OrdinalIgnoreCase)) name += ".npz";
        string output = FilePath.Combine(FilePath.GetFullPath(parent), name);
        if (File.Exists(output) || Directory.Exists(output)) throw new IOException("输出已存在，请使用新名称。");
        string ok = OkDirectory.Text.Trim(), ng = NgDirectory.Text.Trim(), weights = BackboneFile.Text.Trim();
        if ((IsAnomaly || mode == GuangxunToolInfo.Components || ok.Length > 0) && !Directory.Exists(ok))
            throw new InvalidDataException("请选择包含正常样本的 OK 目录。");
        if (ng.Length > 0 && !Directory.Exists(ng)) throw new DirectoryNotFoundException("NG 目录不存在。");
        if (weights.Length > 0 && !File.Exists(weights)) throw new FileNotFoundException("找不到指定的骨干权重。");
        var request = new GuangxunBuildRequest
        {
            ReferencePath = referencePath, OutputPath = output, OkDirectory = ok, NgDirectory = ng,
            BackbonePath = weights, SamplesAreCropped = SamplesAreCropped.IsChecked == true,
            InsetTop = ReadInt(InsetTop, "上收缩", 0), InsetBottom = ReadInt(InsetBottom, "下收缩", 0),
            InsetLeft = ReadInt(InsetLeft, "左收缩", 0), InsetRight = ReadInt(InsetRight, "右收缩", 0)
        };
        if (UsesAnnotations)
        {
            string file = AnnotationFile.Text.Trim();
            if (file.Length > 0 && !File.Exists(file)) throw new FileNotFoundException("找不到选择的标注 JSON。");
            if (file.Length == 0 || mode != GuangxunToolInfo.Components)
            { file = Scratch("annotations.json"); File.WriteAllText(file, AnnotationJson()); }
            request.AnnotationPath = file;
        }
        if (IsAnomaly)
        {
            request.ConfigPath = Scratch("config.json");
            File.WriteAllText(request.ConfigPath, ConfigJson().ToJsonString(Pretty));
        }
        return request;
    }

    async void StartBuild(object sender, RoutedEventArgs args)
    {
        if (busy) return;
        try
        {
            var request = Request();
            busy = true;
            Editor.IsEnabled = StartButton.IsEnabled = false;
            BusyBar.Visibility = Visibility.Visible;
            Status.Text = IsAnomaly ? "正在读取样本、训练模型并标定阈值…" : "正在配准参考样本并建立模板…";
            BuiltPath = await Task.Run(() => settings.Build(mode, request));
            busy = false;
            DialogResult = true;
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { busy = false; Editor.IsEnabled = StartButton.IsEnabled = true; BusyBar.Visibility = Visibility.Collapsed; }
    }

    void Attempt(Action action) { try { action(); } catch (Exception ex) { Status.Text = ex.Message; } }
    void ClosingWindow(object sender, CancelEventArgs args)
    {
        if (busy) { args.Cancel = true; Status.Text = "正在建立模型，请等待写入完成。"; }
    }
    void ClosedWindow(object sender, EventArgs args)
    {
        try { scratch?.Delete(true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
