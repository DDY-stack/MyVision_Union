using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using HalconDotNet;
using MyVision.Models.Structures;

namespace MyVision.Models.Guangxun;

internal sealed class NativeAnomalyRecipe
{
    public string Format { get; set; } = "MyVision.Guangxun.Anomaly.1";
    public string Kind { get; set; }
    public string Profile { get; set; }
    public string Backbone { get; set; }
    public string[] Layers { get; set; }
    public int Width { get; set; } = 256;
    public int Height { get; set; } = 256;
    public int FeatureCount { get; set; } = 24;
    public int[] Channels { get; set; } = [];
    public int GridWidth { get; set; }
    public int GridHeight { get; set; }
    public int Dimension { get; set; }
    public int Neighbors { get; set; } = 9;
    public double SamplingRatio { get; set; } = .1;
    public int MaxBankSize { get; set; } = 512;
    public int BankSize { get; set; }
    public double Threshold { get; set; }
    public int NormalSamples { get; set; }
    public int DefectiveSamples { get; set; }

    internal static string KindFor(int mode, string profile) => mode switch
    {
        GuangxunToolInfo.Padim when profile is "tia" or "guiguang_padim" => "padim",
        GuangxunToolInfo.PatchCore when profile is "geliqi" or "bmjsz" or "toujing" or "pd" or "cocjiban" => "patchcore",
        _ => throw new InvalidDataException("异常模型工艺与工具类型不匹配。")
    };

    internal static NativeAnomalyRecipe ForTraining(int mode, string profile, string configPath)
    {
        bool gaussian = mode == GuangxunToolInfo.Padim;
        var r = new NativeAnomalyRecipe
        {
            Kind = KindFor(mode, profile), Profile = profile,
            Backbone = gaussian || profile == "cocjiban" ? "resnet18" : "wide_resnet50_2",
            Layers = gaussian ? ["layer1","layer2","layer3"] : ["layer2","layer3"],
            Width = profile == "cocjiban" ? 832 : 256, Height = profile == "cocjiban" ? 232 : 256
        };
        if (!string.IsNullOrWhiteSpace(configPath))
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(configPath));
            var root = json.RootElement;
            // The workbench writes top-level PaDiM options; old GUIGUANG training exports also do so.
            JsonElement cfg = default;
            if (!gaussian && root.TryGetProperty(profile, out var section) && section.TryGetProperty(r.Kind, out var specific))
                cfg = specific;
            else if (root.TryGetProperty(r.Kind, out var common)) cfg = common;
            else if (root.TryGetProperty(profile, out var part) && part.TryGetProperty(r.Kind, out var scoped)) cfg = scoped;
            if (cfg.ValueKind == JsonValueKind.Object)
            {
                if (cfg.TryGetProperty("target_size", out var size))
                {
                    if (size.GetArrayLength() != 2) throw new InvalidDataException("target_size 须为 [高,宽]。");
                    r.Height = size[0].GetInt32(); r.Width = size[1].GetInt32();
                }
                if (cfg.TryGetProperty("backbone", out var b)) r.Backbone = b.GetString();
                if (cfg.TryGetProperty("layers", out var l)) r.Layers = l.EnumerateArray().Select(x => x.GetString()).ToArray();
                if (cfg.TryGetProperty("n_features", out var f)) r.FeatureCount = f.GetInt32();
                if (cfg.TryGetProperty("coreset_sampling_ratio", out var s)) r.SamplingRatio = s.GetDouble();
                if (cfg.TryGetProperty("num_neighbors", out var k)) r.Neighbors = k.GetInt32();
                if (cfg.TryGetProperty("max_bank_size", out var m)) r.MaxBankSize = m.GetInt32();
            }
        }
        r.ValidateConfig();
        return r;
    }

    internal void ValidateConfig()
    {
        if (Format != "MyVision.Guangxun.Anomaly.1" || Width is < 16 or > 8192 || Height is < 16 or > 8192 ||
            Backbone is not ("resnet18" or "wide_resnet50_2") || Layers == null || Layers.Length == 0 ||
            Layers.Any(k => k is not ("layer1" or "layer2" or "layer3")) || !Layers.SequenceEqual(Layers.Distinct().Order()) ||
            FeatureCount is < 1 or > 1024 || Neighbors < 1 || MaxBankSize is < 1 or > 65536 ||
            !(SamplingRatio > 0 && SamplingRatio <= 1) || !double.IsFinite(Threshold))
            throw new InvalidDataException("原生异常配方中的网络尺寸、特征层、特征数或记忆库参数无效。");
    }
}

internal sealed class NativeAnomalyModel : IGuangxunModel
{
    const string Manifest = "anomaly.json", Network = "features.onnx", Distribution = "distribution.bin";
    readonly NativeAnomalyRecipe recipe;
    readonly NativeAnomalyFeatures features;
    readonly NativeAnomalyStatistics statistics;
    readonly GxPartGeometry geometry;
    readonly NativeAnomalyLegacy legacy;
    public NativeAnomalyModel(int mode, string profile, string packagePath)
    {
        string manifest = Path.Combine(packagePath, Manifest);
        if (!File.Exists(manifest))
        {
            legacy = new NativeAnomalyLegacy(mode, profile, packagePath);
            recipe = legacy.Recipe; statistics = legacy.Statistics; features = legacy.Features;
            try { geometry = new GxPartGeometry(profile, packagePath); }
            catch { features.Dispose(); throw; }
            return;
        }
        recipe = JsonSerializer.Deserialize<NativeAnomalyRecipe>(File.ReadAllBytes(manifest)) ??
                 throw new InvalidDataException("读取原生异常模型清单失败。");
        recipe.ValidateConfig();
        if (recipe.Kind != NativeAnomalyRecipe.KindFor(mode, profile) || recipe.Profile != profile ||
            recipe.GridWidth <= 0 || recipe.GridHeight <= 0 || recipe.Dimension <= 0 || recipe.Channels == null ||
            (recipe.Kind == "padim" && (recipe.FeatureCount != recipe.Dimension || recipe.Channels.Length != recipe.Dimension ||
              recipe.Channels.Any(v => v < 0) || recipe.Channels.Distinct().Count() != recipe.Dimension)) ||
            (recipe.Kind == "patchcore" && (recipe.BankSize < 1 || recipe.BankSize > recipe.MaxBankSize)))
            throw new InvalidDataException("模型包的工艺、特征或记忆库规格不匹配。");
        statistics = new NativeAnomalyStatistics(recipe);
        statistics.Load(Path.Combine(packagePath, Distribution));
        geometry = new GxPartGeometry(profile, packagePath);
        try { features = new NativeAnomalyFeatures(Path.Combine(packagePath, Network), recipe); }
        catch { geometry.Dispose(); throw; }
    }

    internal static string[] Images(string folder, bool optional)
    {
        if (optional && string.IsNullOrWhiteSpace(folder)) return [];
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) throw new DirectoryNotFoundException("样本目录不存在：" + folder);
        string[] files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".png" or ".bmp" or ".jpg" or ".jpeg" or ".tif" or ".tiff")
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
        if (!optional && files.Length == 0) throw new InvalidDataException("正常样本目录没有图像。");
        return files;
    }

    public static void Build(int mode, string profile, GuangxunBuildRequest request, GuangxunToolInfo settings)
    {
        var recipe = NativeAnomalyRecipe.ForTraining(mode, profile, request.ConfigPath);
        string backbone = string.IsNullOrWhiteSpace(request.BackbonePath)
            ? Path.Combine(AppContext.BaseDirectory, "Assets", "Guangxun", "Backbones", recipe.Backbone + ".safetensors")
            : request.BackbonePath;
        if (!File.Exists(backbone)) throw new FileNotFoundException("找不到 ResNet 预训练特征骨干。", backbone);
        string[] ok = Images(request.OkDirectory, false), ng = Images(request.NgDirectory, true);
        Directory.CreateDirectory(request.OutputPath);
        string modelPath = Path.Combine(request.OutputPath, Network);
        if (Path.GetExtension(backbone).Equals(".onnx", StringComparison.OrdinalIgnoreCase))
            File.Copy(backbone, modelPath);
        else
            NativeAnomalyBackbone.Export(backbone, modelPath, recipe.Backbone);
        GxPartGeometry.Teach(profile, request);
        using var partGeometry = new GxPartGeometry(profile, request.OutputPath);
        using var extractor = new NativeAnomalyFeatures(modelPath, recipe);
        var distribution = new NativeAnomalyStatistics(recipe);

        IEnumerable<GxEmbedding> ExtractFile(string file)
        {
            HOperatorSet.ReadImage(out HObject image, file);
            using (image)
            {
                if (request.SamplesAreCropped) yield return extractor.Extract(image);
                else
                {
                    var parts = partGeometry.Split(image, settings);
                    try { foreach (var part in parts) yield return extractor.Extract(part.Image); }
                    finally { foreach (var part in parts) part.Dispose(); }
                }
            }
        }
        distribution.Fit(ok.SelectMany(ExtractFile));
        double PartScore(GxEmbedding embedding)
        {
            var scores = distribution.Score(embedding);
            if (recipe.Kind != "padim") return scores.Score;
            using var map = SmoothedMap(scores.Heat, recipe);
            return MaxScore(map);
        }
        // An NG raw image labels the whole workpiece. PD and COC reject on their worst subregion.
        double[] Calibrate(string[] files) => files.Select(file => ExtractFile(file).Max(PartScore)).ToArray();
        double[] normal = Calibrate(ok), defective = Calibrate(ng);
        recipe.NormalSamples = normal.Length;
        recipe.DefectiveSamples = defective.Length;
        recipe.Threshold = ChooseThreshold(recipe.Kind, normal, defective);
        distribution.Save(Path.Combine(request.OutputPath, Distribution));
        File.WriteAllText(Path.Combine(request.OutputPath, Manifest),
            JsonSerializer.Serialize(recipe, new JsonSerializerOptions { WriteIndented = true }));
    }

    static double ChooseThreshold(string kind, double[] ok, double[] ng)
    {
        if (ok.Concat(ng).Any(v => !double.IsFinite(v))) throw new InvalidDataException("样本异常分数无效。");
        Array.Sort(ok);
        if (ng.Length == 0)
        {
            double p99 = ok[(int)Math.Ceiling(.99 * (ok.Length - 1))];
            return Math.Max(Math.BitIncrement(p99), 1.2 * p99);
        }
        Array.Sort(ng);
        if (kind == "padim" && ng[0] > ok[^1]) return ok[^1] + .3 * (ng[0] - ok[^1]);
        double[] scores = ok.Concat(ng).Distinct().Order().ToArray();
        double bestF1 = -1, threshold = scores[0];
        int goodBelow = 0, badBelow = 0;
        foreach (double cutoff in scores)
        {
            while (goodBelow < ok.Length && ok[goodBelow] < cutoff) goodBelow++;
            while (badBelow < ng.Length && ng[badBelow] < cutoff) badBelow++;
            int tp = ng.Length - badBelow, fp = ok.Length - goodBelow;
            double f1 = 2.0 * tp / (2.0 * tp + fp + badBelow);
            if (f1 > bestF1) { bestF1 = f1; threshold = cutoff; }
        }
        return threshold;
    }

    static unsafe HObject SmoothedMap(float[] values, NativeAnomalyRecipe recipe)
    {
        HObject raw;
        fixed (float* p = values) HOperatorSet.GenImage1(out raw, "real", recipe.GridWidth, recipe.GridHeight, (IntPtr)p);
        using (raw)
        {
            HOperatorSet.ZoomImageSize(raw, out HObject resized, recipe.Width, recipe.Height, "bilinear");
            using (resized)
            {
                HOperatorSet.DerivateGauss(resized, out HObject smoothed, 4.0, "none");
                return smoothed;
            }
        }
    }

    static double MaxScore(HObject map)
    {
        HOperatorSet.MinMaxGray(map, map, 0, out HTuple min, out HTuple max, out HTuple range);
        using (min) using (max) using (range) return max.D;
    }

    static List<Point[]> Hotspots(HObject map, GxImagePart part, NativeAnomalyRecipe recipe)
    {
        HOperatorSet.GetImagePointer1(map, out HTuple address, out HTuple type, out HTuple width, out HTuple height);
        var data = new float[recipe.Width * recipe.Height];
        using (address) using (type) using (width) using (height) Marshal.Copy(address.IP, data, 0, data.Length);
        Array.Sort(data);
        var marks = new List<Point[]>();
        float floor = data[(int)((data.Length - 1) * .9)];
        if (floor >= data[^1]) return marks;
        HOperatorSet.Threshold(map, out HObject active, MathF.BitIncrement(floor), data[^1]);
        using (active)
        {
            HOperatorSet.Connection(active, out HObject regions);
            using (regions)
            {
                HOperatorSet.RegionFeatures(regions, "area", out HTuple areas);
                HOperatorSet.SmallestRectangle1(regions, out HTuple rows1, out HTuple cols1, out HTuple rows2, out HTuple cols2);
                using (areas) using (rows1) using (cols1) using (rows2) using (cols2)
                {
                    var (w, h) = GxRegistration.Size(part.Image);
                    foreach (int i in Enumerable.Range(0, areas.Length).Where(i => areas[i].D >= 4).OrderByDescending(i => areas[i].D).Take(5))
                    {
                        double x0 = cols1[i].D * w / recipe.Width, y0 = rows1[i].D * h / recipe.Height;
                        double x1 = Math.Min(w - 1, (cols2[i].D + 1) * w / recipe.Width);
                        double y1 = Math.Min(h - 1, (rows2[i].D + 1) * h / recipe.Height);
                        marks.Add([part.MapToInput(new(x0,y0)),part.MapToInput(new(x1,y0)),
                                   part.MapToInput(new(x1,y1)),part.MapToInput(new(x0,y1))]);
                    }
                }
            }
        }
        return marks;
    }

    public GuangxunInspectionResult Inspect(HObject image, GuangxunToolInfo settings)
    {
        double threshold = settings.Threshold ?? recipe.Threshold;
        if (!double.IsFinite(threshold)) throw new InvalidDataException("异常阈值必须是有限数值。");
        var parts = geometry.Split(image, settings);
        try
        {
            int expected = recipe.Profile switch { "pd" => 4, "cocjiban" => 2, _ => 1 };
            if (parts.Count != expected) throw new InvalidDataException($"未能完整取得 {expected} 个待测区。");
            var scores = new List<double>();
            var marks = new List<(Point[] Points, string Label)>();
            foreach (var part in parts)
            {
                var distances = statistics.Score(features.Extract(part.Image));
                double fieldMaximum = 0;
                using var map = legacy != null
                    ? NativeAnomalySampling.FieldMap(distances.Heat, recipe, legacy, out fieldMaximum)
                    : SmoothedMap(distances.Heat, recipe);
                double score = recipe.Kind == "patchcore" ? distances.Score :
                    legacy == null ? MaxScore(map) : legacy.Score(fieldMaximum);
                if (!double.IsFinite(score)) throw new InvalidDataException("异常模型输出无效分数。");
                scores.Add(score);
                if (score >= threshold)
                {
                    string label = $"{recipe.Profile.ToUpperInvariant()} {scores.Count} NG {score:G5}";
                    var regions = expected == 1 ? Hotspots(map, part, recipe) : [];
                    if (regions.Count == 0) regions.Add(part.Outline);
                    foreach (var polygon in regions) marks.Add((polygon, label));
                }
            }
            double max = scores.Max();
            var result = new GuangxunInspectionResult(max < threshold,
                $"{recipe.Profile.ToUpperInvariant()} 分数 {string.Join(" / ", scores.Select(v => v.ToString("G6")))}，阈值 {threshold:G6}", max, threshold);
            foreach (var mark in marks) result.AddMark(mark.Points, mark.Label);
            return result;
        }
        finally { foreach (var part in parts) part.Dispose(); }
    }

    public void Dispose() { features.Dispose(); geometry.Dispose(); }
}
