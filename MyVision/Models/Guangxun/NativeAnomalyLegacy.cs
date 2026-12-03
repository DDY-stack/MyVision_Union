using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using HalconDotNet;

namespace MyVision.Models.Guangxun;

/// <summary>Imports the tensor layouts and score calibration saved by the field anomalib workbench.</summary>
internal sealed class NativeAnomalyLegacy
{
    internal NativeAnomalyRecipe Recipe { get; }
    internal NativeAnomalyStatistics Statistics { get; }
    internal NativeAnomalyFeatures Features { get; }
    readonly Calibration imageScale, pixelScale;

    readonly record struct Calibration(float Minimum, float Maximum, float Center)
    {
        internal float Apply(float x)
        {
            if (float.IsNaN(Minimum) || float.IsNaN(Maximum)) return x;
            float center = float.IsNaN(Center) ? (Maximum + Minimum) / 2 : Center;
            return Math.Clamp((x - center) / (Maximum - Minimum) + .5f, 0, 1);
        }
    }

    internal double Score(double value) => imageScale.Apply((float)value);
    internal void NormalizePixels(float[] values)
    {
        for (int i = 0; i < values.Length; i++) values[i] = pixelScale.Apply(values[i]);
    }

    internal NativeAnomalyLegacy(int mode, string profile, string package)
    {
        string config = Path.Combine(package, "config.json");
        Recipe = NativeAnomalyRecipe.ForTraining(mode, profile, config);
        bool gaussian = Recipe.Kind == "padim";
        using var json = JsonDocument.Parse(File.ReadAllText(config));
        var root = json.RootElement;
        if (gaussian)
        {
            string recorded = root.GetProperty("board").GetProperty("name").GetString()?.ToLowerInvariant();
            if (recorded is not ("tia" or "guiguang_padim") && root.TryGetProperty("active_module", out var module))
                recorded = module.GetString()?.ToLowerInvariant();
            if (recorded is "tia" or "guiguang_padim" && recorded != profile)
                throw new InvalidDataException($"PaDiM 模型包属于 {recorded}，当前工艺为 {profile}。");
        }
        else if (!root.TryGetProperty(profile, out var section) || !section.TryGetProperty("patchcore", out _))
            throw new InvalidDataException($"模型包缺少 {profile} 的 PatchCore 配方。");
        using var calibration = JsonDocument.Parse(File.ReadAllText(Path.Combine(package, "threshold.json")));
        Recipe.Threshold = calibration.RootElement.GetProperty("threshold").GetDouble();
        Recipe.ValidateConfig();
        int stride = 2 << (Recipe.Layers[0][^1] - '0');
        Recipe.GridWidth = (Recipe.Width + stride - 1) / stride;
        Recipe.GridHeight = (Recipe.Height + stride - 1) / stride;
        int n = checked(Recipe.GridWidth * Recipe.GridHeight);
        int stem = Recipe.Backbone == "resnet18" ? 64 : 256;
        int channels = Recipe.Layers.Sum(l => stem << (l[^1] - '1'));
        using var weights = new GxTorchArchive(Path.Combine(package, Recipe.Kind + ".pt"));
        GxTorchTensor Tensor(string name) => weights.Tensors.TryGetValue(name, out var t) ? t :
            throw new InvalidDataException("现场模型缺少张量 " + name);
        float Scalar(string name)
        {
            var t = Tensor("post_processor." + name);
            if (t.Count != 1) throw new InvalidDataException("后处理参数应为标量 " + name);
            return t.ReadFloats()[0];
        }
        Statistics = new NativeAnomalyStatistics(Recipe);
        if (gaussian)
        {
            var idx = Tensor("model.idx");
            Recipe.Channels = idx.ReadInt64s().Select(v => checked((int)v)).ToArray();
            Recipe.Dimension = Recipe.Channels.Length;
            int d = Recipe.Dimension;
            var mean = Tensor("model.gaussian.mean");
            var inv = Tensor("model.gaussian.inv_covariance");
            if (d != Recipe.FeatureCount || !idx.Shape.SequenceEqual([(long)d]) ||
                Recipe.Channels.Any(c => c < 0 || c >= channels) || Recipe.Channels.Distinct().Count() != d ||
                !mean.Shape.SequenceEqual([(long)d,n]) || !inv.Shape.SequenceEqual([(long)n,d,d]))
                throw new InvalidDataException("现场 PaDiM 的通道、均值、逆协方差与网络输入不匹配。");
            Statistics.ImportGaussian(mean.ReadFloats(), inv.ReadFloats());
            float imgThreshold = Scalar("_image_threshold"), pixThreshold = Scalar("_pixel_threshold");
            imageScale = new(Scalar("image_min"), Scalar("image_max"), float.IsNaN(imgThreshold) ? pixThreshold : imgThreshold);
            pixelScale = new(Scalar("pixel_min"), Scalar("pixel_max"), float.IsNaN(pixThreshold) ? imgThreshold : pixThreshold);
        }
        else
        {
            var bank = Tensor("model.memory_bank");
            if (bank.Shape.Length != 2 || bank.Shape[0] < 1 || bank.Shape[1] != channels)
                throw new InvalidDataException("现场 PatchCore 记忆库与骨干特征维数不匹配。");
            Recipe.BankSize = checked((int)bank.Shape[0]); Recipe.Dimension = channels;
            Statistics.ImportBank(bank.ReadFloats());
        }
        // ORT loads the graph into the session. The source package and checkpoint remain read-only.
        string dir = Directory.CreateTempSubdirectory("MyVisionGX-").FullName;
        string safe = Path.Combine(dir,"weights.safetensors"), onnx = Path.Combine(dir,"features.onnx");
        try
        {
            WriteBackbone(weights.Tensors, safe);
            NativeAnomalyBackbone.Export(safe, onnx, Recipe.Backbone, Recipe.Layers[^1][^1]-'0');
            Features = new NativeAnomalyFeatures(onnx, Recipe);
        }
        finally { File.Delete(onnx); File.Delete(safe); Directory.Delete(dir); }
    }

    static void WriteBackbone(IReadOnlyDictionary<string,GxTorchTensor> state, string path)
    {
        var stem = state.Keys.SingleOrDefault(k => k.EndsWith("feature_extractor.conv1.weight", StringComparison.Ordinal))
                   ?? throw new InvalidDataException("现场模型缺少 ResNet 卷积骨干。");
        string prefix = stem[..^"conv1.weight".Length];
        var selected = new List<GxTorchTensor>();
        var header = new Dictionary<string,object>();
        long offset = 0;
        foreach (var (key,tensor) in state)
        {
            if (!key.StartsWith(prefix, StringComparison.Ordinal) || key.EndsWith(".num_batches_tracked", StringComparison.Ordinal)) continue;
            string local = key[prefix.Length..];
            if (!(local.StartsWith("conv1.") || local.StartsWith("bn1.") || local.StartsWith("layer1.") ||
                  local.StartsWith("layer2.") || local.StartsWith("layer3."))) continue;
            long end = checked(offset + tensor.Count * sizeof(float));
            header.Add(local,new { dtype = "F32", shape = tensor.Shape, data_offsets = new[] { offset,end } });
            offset = end;
            selected.Add(tensor);
        }
        using var stream = File.Create(path);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(header);
        using var writer = new BinaryWriter(stream);
        writer.Write((long)json.Length);
        writer.Write(json);
        foreach (var t in selected)
        {
            if (t.DType == "Float") t.CopyRawTo(stream);
            else stream.Write(MemoryMarshal.AsBytes(t.ReadFloats().AsSpan()));
        }
    }
}
