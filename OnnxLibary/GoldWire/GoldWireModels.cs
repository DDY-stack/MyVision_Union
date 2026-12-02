using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;

namespace OnnxLibary.GoldWire;

/// <summary>现场金线分割与形状分类模型。实例可供多张图复用。</summary>
public sealed class GoldWireModels : IDisposable
{
    private readonly InferenceSession segmentation;
    private readonly InferenceSession forest;
    private readonly string[] imageInput;
    private readonly string[] probabilityMapOutput;
    private readonly string[] featuresInput;
    private readonly string[] scoresOutput;
    private readonly float[][] normalized;
    private readonly ResizeWeights[]? resizeWeights;

    public int TileSize { get; }
    public int NetworkSize { get; }
    public int Overlap { get; }
    public double SegmentationThreshold { get; }
    public double NgThreshold { get; }

    public GoldWireModels(string? assetsDirectory = null)
        : this(DefaultModel(assetsDirectory, "hrnet", "hrnet.onnx"),
               DefaultModel(assetsDirectory, "forest", "wire_rf.onnx")) { }

    public GoldWireModels(string? segmentationModelPath, string? forestModelPath)
    {
        string hrnetPath = Resolve(segmentationModelPath, "hrnet", "hrnet.onnx");
        string rfPath = Resolve(forestModelPath, "forest", "wire_rf.onnx");
        using var hrnetJson = ReadConfig(hrnetPath);
        using var rfJson = ReadConfig(rfPath);
        var hrnet = hrnetJson.RootElement;
        var rf = rfJson.RootElement;
        (TileSize, NetworkSize, Overlap, SegmentationThreshold) = ReadSettings(hrnet);
        NgThreshold = ValidateThreshold(rf.GetProperty("ng_threshold").GetDouble());
        imageInput = [NodeName(hrnet.GetProperty("input"))];
        probabilityMapOutput = [NodeName(hrnet.GetProperty("output"))];
        featuresInput = [NodeName(rf.GetProperty("input"))];
        var outputs = rf.GetProperty("outputs").EnumerateArray().ToArray();
        scoresOutput = [NodeName(outputs.Single(o => o.GetProperty("type").GetString() == "float64"))];
        string labelName = NodeName(outputs.Single(o => o.GetProperty("type").GetString() == "bool"));
        if (!rf.GetProperty("feature_names").EnumerateArray().Select(n => n.GetString())
                .SequenceEqual(GoldWireComponents.FeatureNames))
            throw new InvalidDataException("金线分类模型的 13 项特征顺序与检测工具不匹配。");
        normalized = BuildNormalization(hrnet.GetProperty("preprocessing"));
        if (TileSize != NetworkSize)
            resizeWeights = BuildResizeWeights(TileSize, NetworkSize);

        using var options = new SessionOptions();
        segmentation = new InferenceSession(hrnetPath, options);
        try
        {
            RequireTensor(segmentation.InputMetadata, imageInput[0], typeof(float), 1, 3, NetworkSize, NetworkSize);
            RequireTensor(segmentation.OutputMetadata, probabilityMapOutput[0], typeof(float), 1, 1, TileSize, TileSize);
            forest = new InferenceSession(rfPath, options);
            try
            {
                RequireTensor(forest.InputMetadata, featuresInput[0], typeof(float), -1, 13);
                RequireTensor(forest.OutputMetadata, scoresOutput[0], typeof(double), -1);
                RequireTensor(forest.OutputMetadata, labelName, typeof(bool), -1);
            }
            catch { forest.Dispose(); throw; }
        }
        catch { segmentation.Dispose(); throw; }
    }

    public static (int TileSize, int NetworkSize, int Overlap, double Threshold) ReadSegmentationSettings(
        string? segmentationModelPath = null)
    {
        using var config = ReadConfig(Resolve(segmentationModelPath, "hrnet", "hrnet.onnx"));
        return ReadSettings(config.RootElement);
    }

    /// <summary>传入 8 位灰度、BGR 或 BGRA 图，返回调用方负责释放的同尺寸 0/255 掩码。</summary>
    public Mat Segment(Mat image, double? threshold = null, int? overlap = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.Empty() || image.Depth() != MatType.CV_8U)
            throw new ArgumentException("金线检测需要非空的 8 位图像。", nameof(image));
        double cutoff = ValidateThreshold(threshold ?? SegmentationThreshold);
        int stride = TileStride(TileSize, overlap ?? Overlap);
        var conversion = image.Channels() switch
        {
            1 => ColorConversionCodes.GRAY2RGB,
            3 => ColorConversionCodes.BGR2RGB,
            4 => ColorConversionCodes.BGRA2RGB,
            _ => throw new ArgumentException("金线检测只支持灰度、BGR 或 BGRA 图像。", nameof(image))
        };
        using var rgb = new Mat();
        Cv2.CvtColor(image, rgb, conversion);
        using var tile = new Mat(TileSize, TileSize, MatType.CV_8UC3);
        using var resized = new Mat();
        using var horizontal = new Mat();
        if (resizeWeights != null)
        {
            horizontal.Create(TileSize, NetworkSize, MatType.CV_8UC3);
            resized.Create(NetworkSize, NetworkSize, MatType.CV_8UC3);
        }
        var input = new float[checked(3 * NetworkSize * NetworkSize)];
        using var tensor = OrtValue.CreateTensorValueFromMemory(input, new long[] { 1, 3, NetworkSize, NetworkSize });
        using var runOptions = new RunOptions();
        var feeds = new[] { tensor };
        var sums = new float[checked(image.Width * image.Height)];
        var counts = new int[sums.Length];
        for (int y = 0; ; y += stride)
        {
            int height = Math.Min(TileSize, image.Height - y);
            for (int x = 0; ; x += stride)
            {
                int width = Math.Min(TileSize, image.Width - x);
                if (width < TileSize || height < TileSize)
                    tile.SetTo(Scalar.Black);
                using var source = new Mat(rgb, new Rect(x, y, width, height));
                using var target = new Mat(tile, new Rect(0, 0, width, height));
                source.CopyTo(target);
                if (resizeWeights != null)
                    ResizeRgb(tile, horizontal, resized, resizeWeights);
                Normalize(resizeWeights == null ? tile : resized, input);
                using var output = segmentation.Run(runOptions, imageInput, feeds, probabilityMapOutput);
                var probability = output[0].GetTensorDataAsSpan<float>();
                for (int row = 0; row < height; row++)
                {
                    int dest = (y + row) * image.Width + x;
                    int start = row * TileSize;
                    for (int col = 0; col < width; col++)
                    {
                        sums[dest + col] += probability[start + col];
                        counts[dest + col]++;
                    }
                }
                // 第一次覆盖至右/下边界后结束，最后一块不回退到图像边缘。
                if (width == image.Width - x) break;
            }
            if (height == image.Height - y) break;
        }
        var mask = new Mat(image.Size(), MatType.CV_8UC1);
        unsafe
        {
            for (int y = 0; y < image.Height; y++)
            {
                var row = (byte*)mask.Ptr(y);
                int start = y * image.Width;
                for (int x = 0; x < image.Width; x++)
                    row[x] = (double)sums[start + x] / counts[start + x] >= cutoff ? (byte)255 : (byte)0;
            }
        }
        return mask;
    }

    /// <summary>按连通域顺序传入 N×13 特征，返回同顺序的 NG 概率。</summary>
    public double[] Score(float[] features)
    {
        ArgumentNullException.ThrowIfNull(features);
        if (features.Length % 13 != 0 || Array.Exists(features, v => !float.IsFinite(v)))
            throw new ArgumentException("每个金线连通域需要 13 个有限的形状特征。", nameof(features));
        if (features.Length == 0) return [];
        using var tensor = OrtValue.CreateTensorValueFromMemory(features, new long[] { features.Length / 13, 13 });
        using var runOptions = new RunOptions();
        using var output = forest.Run(runOptions, featuresInput, new[] { tensor }, scoresOutput);
        return output[0].GetTensorDataAsSpan<double>().ToArray();
    }

    public void Dispose()
    {
        forest.Dispose();
        segmentation.Dispose();
    }

    private static string DefaultModel(string? assetsDirectory, string subdir, string file)
    {
        string dir = string.IsNullOrWhiteSpace(assetsDirectory) ? Path.Combine("Assets", "GoldWire") : assetsDirectory;
        return Path.GetFullPath(Path.Combine(dir, subdir, file), AppContext.BaseDirectory);
    }

    private static string Resolve(string? path, string subdir, string file) =>
        string.IsNullOrWhiteSpace(path) ? DefaultModel(null, subdir, file) : Path.GetFullPath(path, AppContext.BaseDirectory);

    private static JsonDocument ReadConfig(string modelPath)
    {
        string path = Path.Combine(Path.GetDirectoryName(modelPath)!, "model_io.json");
        if (!File.Exists(path)) throw new FileNotFoundException($"金线模型缺少导出配置：{path}", path);
        using var stream = File.OpenRead(path);
        return JsonDocument.Parse(stream);
    }

    private static (int, int, int, double) ReadSettings(JsonElement hrnet)
    {
        int tile = hrnet.GetProperty("tile_size").GetInt32();
        int side = hrnet.GetProperty("network_size").GetInt32();
        int overlap = hrnet.GetProperty("overlap").GetInt32();
        if (side <= 0 || tile <= 0) throw new InvalidDataException("金线模型的切块及网络边长必须为正数。");
        TileStride(tile, overlap);
        return (tile, side, overlap, ValidateThreshold(hrnet.GetProperty("threshold").GetDouble()));
    }

    private static int TileStride(int tile, int overlap) =>
        overlap >= 0 && overlap < tile ? tile - overlap :
            throw new ArgumentOutOfRangeException(nameof(overlap), $"金线切块重叠须在 0 到 {tile - 1} 像素之间。");

    private static double ValidateThreshold(double value) =>
        double.IsFinite(value) && value >= 0 && value <= 1 ? value :
            throw new ArgumentOutOfRangeException(nameof(value), "金线概率阈值须在 0 到 1 之间。");

    private static string NodeName(JsonElement node) =>
        node.GetProperty("name").GetString() ?? throw new InvalidDataException("金线模型导出配置缺少节点名称。");

    private static void RequireTensor(IReadOnlyDictionary<string, NodeMetadata> nodes, string name, Type type, params int[] shape)
    {
        if (!nodes.TryGetValue(name, out var node) || !node.IsTensor || node.ElementType != type ||
            !node.Dimensions.SequenceEqual(shape))
            throw new InvalidDataException($"金线模型节点 {name} 与导出配置不匹配，应为 {type.Name}[{string.Join(",", shape)}]。");
    }

    private static float[][] BuildNormalization(JsonElement preprocessing)
    {
        var mean = preprocessing.GetProperty("mean");
        var std = preprocessing.GetProperty("std");
        float divisor = preprocessing.GetProperty("scale_divisor").GetSingle();
        var table = new float[3][];
        for (int c = 0; c < 3; c++)
        {
            table[c] = new float[256];
            float center = mean[c].GetSingle();
            float scale = std[c].GetSingle();
            if (!(divisor > 0 && scale > 0 && float.IsFinite(divisor) && float.IsFinite(scale) && float.IsFinite(center)))
                throw new InvalidDataException("金线分割模型的 RGB 标准化参数无效。");
            for (int v = 0; v < 256; v++) table[c][v] = (v / divisor - center) / scale;
        }
        return table;
    }

    private unsafe void Normalize(Mat rgb, float[] data)
    {
        int plane = NetworkSize * NetworkSize;
        for (int y = 0; y < NetworkSize; y++)
        {
            var row = (byte*)rgb.Ptr(y);
            for (int x = 0; x < NetworkSize; x++)
            {
                int i = y * NetworkSize + x;
                data[i] = normalized[0][row[3 * x]];
                data[plane + i] = normalized[1][row[3 * x + 1]];
                data[2 * plane + i] = normalized[2][row[3 * x + 2]];
            }
        }
    }

    // Pillow 的 RGB 8 位 BILINEAR：缩小时扩大三角核，每次一维重采样均以 22 位定点系数舍入至字节。
    private sealed record ResizeWeights(int First, int[] Taps);
    private const int WeightBits = 22;
    private static ResizeWeights[] BuildResizeWeights(int src, int dst)
    {
        var weights = new ResizeWeights[dst];
        double ratio = (double)src / dst, support = Math.Max(ratio, 1);
        for (int i = 0; i < dst; i++)
        {
            double center = (i + 0.5) * ratio;
            int first = Math.Max(0, (int)(center - support + 0.5));
            int end = Math.Min(src, (int)(center + support + 0.5));
            var values = new double[end - first];
            double total = 0;
            for (int k = 0; k < values.Length; k++)
            {
                values[k] = Math.Max(0, 1 - Math.Abs((first + k + 0.5 - center) / support));
                total += values[k];
            }
            var taps = new int[values.Length];
            for (int k = 0; k < taps.Length; k++)
                taps[k] = (int)(values[k] / total * (1 << WeightBits) + 0.5);
            weights[i] = new(first, taps);
        }
        return weights;
    }

    private static unsafe void ResizeRgb(Mat source, Mat scratch, Mat target, ResizeWeights[] weights)
    {
        for (int y = 0; y < source.Rows; y++)
        {
            var row = (byte*)source.Ptr(y);
            var dest = (byte*)scratch.Ptr(y);
            for (int x = 0; x < target.Cols; x++)
            {
                var w = weights[x];
                for (int c = 0; c < 3; c++)
                {
                    int sum = 1 << (WeightBits - 1);
                    for (int k = 0; k < w.Taps.Length; k++)
                        sum += w.Taps[k] * row[3 * (w.First + k) + c];
                    dest[3 * x + c] = (byte)Math.Clamp(sum >> WeightBits, 0, 255);
                }
            }
        }
        int step = checked((int)scratch.Step());
        for (int y = 0; y < target.Rows; y++)
        {
            var w = weights[y];
            var top = (byte*)scratch.Ptr(w.First);
            var dest = (byte*)target.Ptr(y);
            for (int x = 0; x < target.Cols * 3; x++)
            {
                int sum = 1 << (WeightBits - 1);
                for (int k = 0; k < w.Taps.Length; k++) sum += w.Taps[k] * top[k * step + x];
                dest[x] = (byte)Math.Clamp(sum >> WeightBits, 0, 255);
            }
        }
    }
}
