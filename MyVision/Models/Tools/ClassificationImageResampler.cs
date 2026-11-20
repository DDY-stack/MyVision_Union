using System;
using System.Buffers;

namespace MyVision.Models.Tools
{
    internal sealed class ClassificationImageResampler
    {
        // Pillow 对 8 位图像采用 22 位定点权重，两次插值各自舍入为字节。
        private const int FractionBits = 22;
        private const int WeightScale = 1 << FractionBits;
        private const int RoundOffset = WeightScale / 2;

        private readonly int sourceWidth;
        private readonly Sample[] columns;
        private readonly Sample[] rows;

        private readonly record struct Sample(int Start, int[] Weights);

        public ClassificationImageResampler(int srcW, int srcH, int scaledW, int scaledH, int targetW, int targetH)
        {
            sourceWidth = srcW;
            columns = BuildSamples(srcW, scaledW, targetW);
            rows = BuildSamples(srcH, scaledH, targetH);
        }

        public void ResizeChannel(ReadOnlySpan<byte> source, Span<float> destination)
        {
            int firstRow = rows[0].Start;
            int lastRow = rows[^1].Start + rows[^1].Weights.Length;
            int width = columns.Length;
            byte[] horizontal = ArrayPool<byte>.Shared.Rent(checked((lastRow - firstRow) * width));
            try
            {
                for (int y = firstRow; y < lastRow; y++)
                {
                    var sourceRow = source.Slice(y * sourceWidth, sourceWidth);
                    var resizedRow = horizontal.AsSpan((y - firstRow) * width, width);
                    for (int x = 0; x < width; x++)
                    {
                        var sample = columns[x];
                        int value = RoundOffset;
                        int index = sample.Start;
                        foreach (int weight in sample.Weights)
                            value += sourceRow[index++] * weight;
                        resizedRow[x] = (byte)Math.Clamp(value >> FractionBits, 0, 255);
                    }
                }

                for (int y = 0; y < rows.Length; y++)
                {
                    var sample = rows[y];
                    int rowOffset = (sample.Start - firstRow) * width;
                    var destinationRow = destination.Slice(y * width, width);
                    for (int x = 0; x < width; x++)
                    {
                        int value = RoundOffset;
                        int index = rowOffset + x;
                        foreach (int weight in sample.Weights)
                        {
                            value += horizontal[index] * weight;
                            index += width;
                        }
                        destinationRow[x] = Math.Clamp(value >> FractionBits, 0, 255) / 255.0f;
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(horizontal);
            }
        }

        private static Sample[] BuildSamples(int sourceSize, int scaledSize, int targetSize)
        {
            var samples = new Sample[targetSize];
            double scale = (double)sourceSize / scaledSize;
            double radius = Math.Max(1, scale);
            double inverseRadius = 1 / radius;
            int cropOffset = (int)Math.Round((scaledSize - targetSize) / 2.0);
            var coefficients = new double[checked(2 * (int)Math.Ceiling(radius) + 1)];

            // 只计算中心裁剪保留的位置。缩小时扩大三角核以减少混叠。
            for (int i = 0; i < targetSize; i++)
            {
                double center = (cropOffset + i + 0.5) * scale;
                int start = Math.Max(0, (int)(center - radius + 0.5));
                int end = Math.Min(sourceSize, (int)(center + radius + 0.5));
                int count = end - start;
                double sum = 0;
                for (int tap = 0; tap < count; tap++)
                {
                    double distance = Math.Abs((start + tap - center + 0.5) * inverseRadius);
                    coefficients[tap] = Math.Max(0, 1 - distance);
                    sum += coefficients[tap];
                }

                var weights = new int[count];
                for (int tap = 0; tap < count; tap++)
                    weights[tap] = (int)(coefficients[tap] / sum * WeightScale + 0.5);
                samples[i] = new Sample(start, weights);
            }
            return samples;
        }
    }
}
