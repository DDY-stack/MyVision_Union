using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using HalconDotNet;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace MyVision.Models.Guangxun;

internal sealed record GxEmbedding(int Width, int Height, int Dimension, float[] Vectors);

internal sealed class NativeAnomalyFeatures : IDisposable
{
    readonly InferenceSession session;
    readonly string inputName;
    readonly NativeAnomalyRecipe recipe;

    internal NativeAnomalyFeatures(string path, NativeAnomalyRecipe recipe)
    {
        this.recipe = recipe;
        using var options = new SessionOptions { IntraOpNumThreads = Math.Max(1, Math.Min(8, Environment.ProcessorCount)) };
        session = new InferenceSession(path, options);
        try
        {
            var input = session.InputMetadata.Single();
            inputName = input.Key;
            if (input.Value.ElementType != typeof(float) || input.Value.Dimensions.Length != 4 ||
                input.Value.Dimensions[1] != 3 || recipe.Layers.Any(k => !session.OutputMetadata.ContainsKey(k)))
                throw new InvalidDataException("骨干需要 RGB NCHW 输入及指定的 ResNet 特征层输出。");
        }
        catch { session.Dispose(); throw; }
    }

    DenseTensor<float> Input(HObject image)
    {
        HOperatorSet.GetImageType(image, out HTuple type);
        using (type) if (type.S != "byte") throw new InvalidDataException("光讯异常检测需要 8 位图像。");
        HOperatorSet.CountChannels(image, out HTuple channels);
        int n;
        using (channels) n = channels.I;
        if (n is not (1 or 3)) throw new InvalidDataException("光讯异常检测需要灰度或 RGB 图。");
        var (sourceWidth, sourceHeight) = GxRegistration.Size(image);
        var resampler = new NativeAnomalySampling(sourceWidth, sourceHeight, recipe.Width, recipe.Height);
        int pixels = checked(recipe.Width * recipe.Height);
        var values = new float[checked(3 * pixels)];
        var plane = new byte[checked(sourceWidth * sourceHeight)];
        float[] sampled = null;
        float[] means = [.485f, .456f, .406f], deviations = [.229f, .224f, .225f];
        for (int c = 0; c < 3; c++)
        {
            if (c == 0 || n == 3)
            {
                HOperatorSet.AccessChannel(image, out HObject single, n == 1 ? 1 : c + 1);
                using (single)
                {
                    HOperatorSet.GetImagePointer1(single, out HTuple address, out HTuple pixelType,
                                                  out HTuple width, out HTuple height);
                    using (address) using (pixelType) using (width) using (height)
                        Marshal.Copy(address.IP, plane, 0, plane.Length);
                }
                sampled = resampler.ResizeBytePlane(plane);
            }
            for (int p = 0; p < pixels; p++)
                values[c * pixels + p] = (sampled[p] - means[c]) / deviations[c];
        }
        return new DenseTensor<float>(values, [1, 3, recipe.Height, recipe.Width]);
    }

    internal GxEmbedding Extract(HObject image)
    {
        var input = NamedOnnxValue.CreateFromTensor(inputName, Input(image));
        using var results = session.Run([input], recipe.Layers);
        var layers = recipe.Layers.Select(name => results.Single(r => r.Name == name).AsTensor<float>()).ToArray();
        if (layers.Any(t => t.Rank != 4 || t.Dimensions[0] != 1 || t.Dimensions[1] <= 0 ||
                            t.Dimensions[2] <= 0 || t.Dimensions[3] <= 0))
            throw new InvalidDataException("骨干输出必须是单图 NCHW 特征图。");
        int w = layers[0].Dimensions[3], h = layers[0].Dimensions[2], points = checked(w * h);
        int total = layers.Sum(t => t.Dimensions[1]);
        bool gaussian = recipe.Kind == "padim";
        if (gaussian && recipe.Channels.Length == 0)
        {
            if (recipe.FeatureCount > total) throw new InvalidDataException("PaDiM 特征数超过骨干通道数。");
            int[] indices = Enumerable.Range(0, total).ToArray();
            new Random(42).Shuffle(indices);
            recipe.Channels = indices.Take(recipe.FeatureCount).Order().ToArray();
        }
        if (gaussian && recipe.Channels.Any(c => c >= total))
            throw new InvalidDataException("PaDiM 训练通道索引超出当前骨干。");
        int dim = gaussian ? recipe.Channels.Length : total;
        var vectors = new float[checked(points * dim)];
        int channelStart = 0;
        foreach (var layer in layers)
        {
            int sh = layer.Dimensions[2], sw = layer.Dimensions[3], n = layer.Dimensions[1];
            var data = layer.ToArray();
            if (!gaussian) data = Pool3x3(data, n, sw, sh);
            int first = channelStart;
            Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    int dest = (y * w + x) * dim;
                    if (gaussian)
                    {
                        int index = y * sh / h * sw + x * sw / w;
                        for (int j = 0; j < dim; j++)
                        {
                            int c = recipe.Channels[j] - first;
                            if ((uint)c < n) vectors[dest + j] = data[c * sw * sh + index];
                        }
                    }
                    else
                    {
                        float sx = Math.Clamp((x + .5f) * sw / w - .5f, 0, sw - 1);
                        float sy = Math.Clamp((y + .5f) * sh / h - .5f, 0, sh - 1);
                        int x0 = (int)sx, y0 = (int)sy;
                        int x1 = Math.Min(x0 + 1, sw - 1), y1 = Math.Min(y0 + 1, sh - 1);
                        float fx = sx - x0, fy = sy - y0;
                        for (int c = 0; c < n; c++)
                        {
                            int start = c * sw * sh;
                            float a = data[start + y0 * sw + x0], b = data[start + y0 * sw + x1];
                            float d = data[start + y1 * sw + x0], e = data[start + y1 * sw + x1];
                            vectors[dest + first + c] = (a + (b - a) * fx) * (1 - fy) + (d + (e - d) * fx) * fy;
                        }
                    }
                }
            });
            channelStart += n;
        }
        if (Array.Exists(vectors, v => !float.IsFinite(v))) throw new InvalidDataException("骨干输出无效特征。");
        return new GxEmbedding(w, h, dim, vectors);
    }

    // PatchCore performs a 3×3 average pool with one zero-padding pixel on each side.
    static float[] Pool3x3(float[] source, int channels, int w, int h)
    {
        var output = new float[source.Length];
        Parallel.For(0, channels, c =>
        {
            int start = c * w * h;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float sum = 0;
                    for (int row = Math.Max(0, y - 1); row <= Math.Min(h - 1, y + 1); row++)
                        for (int col = Math.Max(0, x - 1); col <= Math.Min(w - 1, x + 1); col++)
                            sum += source[start + row * w + col];
                    output[start + y * w + x] = sum / 9f;
                }
        });
        return output;
    }

    public void Dispose() => session.Dispose();
}
