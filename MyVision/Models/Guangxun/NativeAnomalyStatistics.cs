using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace MyVision.Models.Guangxun;

internal sealed record GxPatchScores(float[] Heat, double Score);

internal sealed class NativeAnomalyStatistics
{
    readonly NativeAnomalyRecipe recipe;
    float[] means = [], values = [];
    bool precisionMatrix;
    internal NativeAnomalyStatistics(NativeAnomalyRecipe recipe) => this.recipe = recipe;

    bool IsGaussian => recipe.Kind == "padim";
    int Triangle => checked(recipe.Dimension * (recipe.Dimension + 1) / 2);
    int GridSize => checked(recipe.GridWidth * recipe.GridHeight);

    internal void ImportGaussian(float[] channelMeans, float[] precision)
    {
        int d = recipe.Dimension;
        if (channelMeans.Length != checked(d * GridSize) || precision.Length != checked(GridSize * d * d))
            throw new InvalidDataException("PaDiM 统计张量长度错误。");
        means = new float[channelMeans.Length];
        for (int p = 0; p < GridSize; p++)
            for (int c = 0; c < d; c++) means[p * d + c] = channelMeans[c * GridSize + p];
        values = precision;
        precisionMatrix = true;
    }

    internal void ImportBank(float[] bank)
    {
        if (bank.Length != checked(recipe.Dimension * recipe.BankSize)) throw new InvalidDataException("记忆库长度错误。");
        values = bank;
    }

    internal void Fit(IEnumerable<GxEmbedding> embeddings)
    {
        var candidates = new List<float[]>();
        long seen = 0;
        var random = new Random(519);
        int count = 0;
        foreach (var batch in embeddings)
        {
            if (count == 0)
            {
                recipe.Dimension = batch.Dimension;
                recipe.GridWidth = batch.Width;
                recipe.GridHeight = batch.Height;
                if (IsGaussian)
                {
                    means = new float[checked(GridSize * recipe.Dimension)];
                    values = new float[checked(GridSize * Triangle)];
                }
            }
            Validate(batch);
            count++;
            if (IsGaussian) UpdateGaussians(batch, count);
            else
            {
                // Reservoir sampling keeps memory bounded across an arbitrarily long image list.
                int capacity = Math.Max(2048, recipe.MaxBankSize * 8);
                for (int p = 0; p < GridSize; p++)
                {
                    seen++;
                    int chosen;
                    if (candidates.Count < capacity)
                    {
                        chosen = candidates.Count;
                        candidates.Add(new float[recipe.Dimension]);
                    }
                    else
                    {
                        long index = random.NextInt64(seen);
                        if (index >= capacity) continue;
                        chosen = (int)index;
                    }
                    Array.Copy(batch.Vectors, p * recipe.Dimension, candidates[chosen], 0, recipe.Dimension);
                }
            }
        }
        if (count < (IsGaussian ? 2 : 1))
            throw new InvalidDataException(IsGaussian ? "PaDiM 拟合协方差至少需要两张正常样本。" : "PatchCore 需要正常样本。");
        if (IsGaussian) FactorGaussians(count);
        else SelectCoreset(candidates, seen);
    }

    void Validate(GxEmbedding batch)
    {
        if (batch.Width != recipe.GridWidth || batch.Height != recipe.GridHeight || batch.Dimension != recipe.Dimension)
            throw new InvalidDataException("提取的特征图尺寸与拟合模型不匹配。");
    }

    void UpdateGaussians(GxEmbedding input, int count)
    {
        int d = recipe.Dimension, triangle = Triangle;
        Parallel.For(0, recipe.GridHeight, y =>
        {
            var delta = new float[d];
            for (int x = 0; x < recipe.GridWidth; x++)
            {
                int p = y * recipe.GridWidth + x, m = p * d, slot = p * triangle;
                for (int i = 0; i < d; i++)
                {
                    delta[i] = input.Vectors[m+i] - means[m+i];
                    means[m+i] += delta[i] / count;
                }
                for (int i = 0; i < d; i++)
                    for (int j = 0; j <= i; j++)
                        values[slot++] += delta[i] * (input.Vectors[m+j] - means[m+j]);
            }
        });
    }

    void FactorGaussians(int count)
    {
        // Packed lower Cholesky factors provide the Mahalanobis distance without explicitly inverting covariance.
        int d = recipe.Dimension, triangle = Triangle;
        Parallel.For(0, GridSize, p =>
        {
            int start = p * triangle;
            for (int i = 0; i < d; i++)
            {
                int row = start + i * (i + 1) / 2;
                for (int j = 0; j <= i; j++)
                {
                    int previous = start + j * (j + 1) / 2;
                    double sum = values[row+j] / (count - 1.0);
                    if (i == j) sum += .01; // PaDiM diagonal regularization.
                    for (int k = 0; k < j; k++) sum -= (double)values[row+k] * values[previous+k];
                    if (i == j && !(sum > 0)) throw new InvalidDataException("PaDiM 协方差无法正定分解。");
                    values[row+j] = i == j ? (float)Math.Sqrt(sum) : (float)(sum / values[previous+j]);
                }
            }
        });
    }

    void SelectCoreset(List<float[]> candidates, long seen)
    {
        int d = recipe.Dimension;
        recipe.BankSize = (int)Math.Clamp(Math.Ceiling(seen * recipe.SamplingRatio), 1,
                                           Math.Min(candidates.Count, recipe.MaxBankSize));
        values = new float[checked(recipe.BankSize * d)];
        // Greedy farthest-first selection in a deterministic channel subspace; store the complete vectors.
        int[] channels = Enumerable.Range(0, d).ToArray();
        new Random(719).Shuffle(channels);
        channels = channels.Take(Math.Min(32, d)).ToArray();
        float[][] reduced = candidates.Select(v => channels.Select(i => v[i]).ToArray()).ToArray();
        var nearest = Enumerable.Repeat(float.PositiveInfinity, candidates.Count).ToArray();
        var used = new bool[candidates.Count];
        int next = 0;
        for (int k = 0; k < recipe.BankSize; k++)
        {
            Array.Copy(candidates[next], 0, values, k * d, d);
            used[next] = true;
            float[] pivot = reduced[next];
            float far = -1f;
            for (int i = 0; i < candidates.Count; i++)
            {
                if (used[i]) continue;
                nearest[i] = Math.Min(nearest[i], Squared(pivot, reduced[i]));
                if (nearest[i] > far) { far = nearest[i]; next = i; }
            }
        }
    }

    static float Squared(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var sums = Vector<float>.Zero;
        int i = 0, size = Vector<float>.Count;
        for (; i <= a.Length - size; i += size)
        {
            var delta = new Vector<float>(a.Slice(i)) - new Vector<float>(b.Slice(i));
            sums += delta * delta;
        }
        float total = Vector.Sum(sums);
        for (; i < a.Length; i++) { float delta = a[i] - b[i]; total += delta * delta; }
        return total;
    }

    internal GxPatchScores Score(GxEmbedding batch)
    {
        Validate(batch);
        int d = recipe.Dimension;
        var heat = new float[GridSize];
        if (IsGaussian)
        {
            int triangle = Triangle;
            Parallel.For(0, batch.Height, y =>
            {
                var solved = new double[d];
                for (int x = 0; x < batch.Width; x++)
                {
                    int p = y * batch.Width + x, m = p * d, slot = p * triangle;
                    double squared = 0;
                    if (precisionMatrix)
                    {
                        for (int i = 0; i < d; i++) solved[i] = batch.Vectors[m+i] - means[m+i];
                        int row = checked(m * d);
                        for (int i = 0; i < d; i++)
                        {
                            double element = 0;
                            for (int j = 0; j < d; j++) element += values[row++] * solved[j];
                            squared += solved[i] * element;
                        }
                        heat[p] = (float)Math.Sqrt(Math.Max(0, squared));
                        continue;
                    }
                    for (int i = 0; i < d; i++)
                    {
                        double residual = batch.Vectors[m+i] - means[m+i];
                        for (int j = 0; j < i; j++) residual -= values[slot++] * solved[j];
                        solved[i] = residual / values[slot++];
                        squared += solved[i] * solved[i];
                    }
                    heat[p] = (float)Math.Sqrt(squared);
                }
            });
            return new(heat, heat.Max());
        }
        var closest = new int[GridSize];
        Parallel.For(0, GridSize, p =>
        {
            var test = batch.Vectors.AsSpan(p * d, d);
            float best = float.PositiveInfinity;
            for (int k = 0; k < recipe.BankSize; k++)
            {
                float score = Squared(test, values.AsSpan(k*d, d));
                if (score < best) { best = score; closest[p] = k; }
            }
            heat[p] = MathF.Sqrt(best);
        });
        int peak = Array.IndexOf(heat, heat.Max());
        double maximum = heat[peak];
        if (recipe.Neighbors == 1) return new(heat, maximum);
        if (recipe.BankSize == 1) return new(heat, 0);
        int nearestIndex = closest[peak];
        var support = Enumerable.Range(0, recipe.BankSize)
            .OrderBy(i => Squared(values.AsSpan(nearestIndex*d, d), values.AsSpan(i*d, d)))
            .Take(recipe.Neighbors).ToArray();
        double[] distances = support.Select(i => Math.Sqrt(Squared(batch.Vectors.AsSpan(peak*d, d), values.AsSpan(i*d, d)))).ToArray();
        double shift = distances.Max();
        double weight = 1 - Math.Exp(maximum - shift) / distances.Sum(v => Math.Exp(v - shift));
        return new(heat, weight * maximum);
    }

    internal void Save(string path)
    {
        using var stream = File.Create(path);
        stream.Write(MemoryMarshal.AsBytes(means.AsSpan()));
        stream.Write(MemoryMarshal.AsBytes(values.AsSpan()));
    }

    internal void Load(string path)
    {
        int nMeans = IsGaussian ? checked(GridSize * recipe.Dimension) : 0;
        int nValues = IsGaussian ? checked(GridSize * Triangle) : checked(recipe.BankSize * recipe.Dimension);
        using var stream = File.OpenRead(path);
        if (stream.Length != ((long)nMeans + nValues) * sizeof(float))
            throw new InvalidDataException("光讯异常模型统计文件长度不匹配。");
        means = new float[nMeans]; values = new float[nValues];
        stream.ReadExactly(MemoryMarshal.AsBytes(means.AsSpan()));
        stream.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan()));
        if (Array.Exists(values, v => !float.IsFinite(v)) || Array.Exists(means, v => !float.IsFinite(v)))
            throw new InvalidDataException("光讯异常模型统计量无效。");
        if (IsGaussian)
        {
            int triangle = Triangle;
            for (int p = 0; p < GridSize; p++)
                for (int i = 0; i < recipe.Dimension; i++)
                    if (!(values[p * triangle + (i+1)*(i+2)/2 - 1] > 0))
                        throw new InvalidDataException("PaDiM 协方差分解参数无效。");
        }
    }
}
