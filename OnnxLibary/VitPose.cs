using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json.Serialization;

namespace OnnxLibary
{
    /// <summary>
    /// MMPose ViTPose UDP 热力图：在小热力图上 argmax+DARK，再把坐标还原到输入图。
    /// 不输出热力图，只返回关键点。放在 OnnxLibary 命名空间，避免和 Pose 类冲突。
    /// </summary>
    public class VitPose : IOnnxBase, IDisposable
    {
        static readonly float[] ImageNetMean255 = { 123.675f, 116.28f, 103.53f };
        static readonly float[] ImageNetStd255 = { 58.395f, 57.12f, 57.375f };
        const int DarkBlur = 11;
        const float BboxPadding = 1.25f;

        [JsonIgnore]
        InferenceSession? inferenceSession;
        [JsonIgnore]
        string? inputName;
        [JsonIgnore]
        float[]? warp;
        [JsonIgnore]
        public List<string> LastTimingLogs { get; } = new();

        public int tensorH { get; set; } = 256;
        public int tensorW { get; set; } = 192;
        public bool Standardization { get; set; } = true;

        private float keypointScore = 0.05f;
        /// <summary>
        /// 低于该分数的点不画、不参与连线
        /// </summary>
        public float KeypointScore
        {
            get => keypointScore;
            set => keypointScore = value;
        }

        private int keypointCount = 20;
        /// <summary>
        /// 点数量上限。先按 KeypointScore 筛选，再取分数最高的 N 个；0 表示不限制。
        /// </summary>
        public int KeypointCount
        {
            get => keypointCount;
            set => keypointCount = value;
        }

        /// <summary>
        /// 先按分数阈值筛选，再按分数从高到低取 KeypointCount 个（不超过已有点数）。
        /// 返回的 Index 为原始 1-based 点号。
        /// </summary>
        public List<(int Index, Pose Point)> SelectPoints(Pose[]? pose)
        {
            var list = new List<(int Index, Pose Point)>();
            if (pose == null)
                return list;
            for (int i = 0; i < pose.Length; i++)
            {
                var p = pose[i];
                if (p.V < KeypointScore)
                    continue;
                if (float.IsNaN(p.X) || float.IsInfinity(p.X) || float.IsNaN(p.Y) || float.IsInfinity(p.Y))
                    continue;
                list.Add((i + 1, p));
            }
            if (KeypointCount > 0 && list.Count > KeypointCount)
                list = list.OrderByDescending(t => t.Point.V).Take(KeypointCount).OrderBy(t => t.Index).ToList();
            return list;
        }

        public bool LoadModel(string modelPath, int Processor, int IntraOpNumThreads)
        {
            using SessionOptions options = OnnxSessionOptions.Create(Processor, IntraOpNumThreads);
            inferenceSession = new InferenceSession(modelPath, options);
            inputName = inferenceSession.InputNames.First();
            var inDim = inferenceSession.InputMetadata[inputName].Dimensions;
            int h = inDim.Length > 2 ? inDim[2] : 0;
            int w = inDim.Length > 3 ? inDim[3] : 0;
            tensorH = h > 0 ? h : 256;
            tensorW = w > 0 ? w : 192;
            Standardization = true;
            return true;
        }

        public DenseTensor<float> BuildInput(Mat bgr)
        {
            int outW = tensorW > 0 ? tensorW : 192;
            int outH = tensorH > 0 ? tensorH : 256;
            using var warped = AffineImageUdp(bgr, outW, outH, out float[] wmat);
            warp = wmat;

            var tensor = new float[3 * outH * outW];
            unsafe
            {
                byte* p = (byte*)warped.Data;
                int hw = outH * outW;
                for (int y = 0; y < outH; y++)
                {
                    for (int x = 0; x < outW; x++)
                    {
                        int si = y * (int)warped.Step() + x * 3;
                        int di = y * outW + x;
                        float b = p[si];
                        float g = p[si + 1];
                        float r = p[si + 2];
                        tensor[0 * hw + di] = (r - ImageNetMean255[0]) / ImageNetStd255[0];
                        tensor[1 * hw + di] = (g - ImageNetMean255[1]) / ImageNetStd255[1];
                        tensor[2 * hw + di] = (b - ImageNetMean255[2]) / ImageNetStd255[2];
                    }
                }
            }
            return new DenseTensor<float>(tensor, new[] { 1, 3, outH, outW });
        }

        public void Dispose()
        {
            inferenceSession?.Dispose();
            inferenceSession = null;
        }

        public List<OnnxResult> Predict(DenseTensor<float> ImageTensor, int Processor, int IntraOpNumThreads)
        {
            LastTimingLogs.Clear();
            if (inferenceSession == null || inputName == null)
                return new List<OnnxResult>();

            var total = Stopwatch.StartNew();
            IReadOnlyCollection<NamedOnnxValue> container = new List<NamedOnnxValue>
            {
                NamedOnnxValue.CreateFromTensor(inputName, ImageTensor)
            };
            var step = Stopwatch.StartNew();
            using var runResults = inferenceSession.Run(container);
            LastTimingLogs.Add($"推理 {step.Elapsed.TotalMilliseconds:F0}ms");
            var first = runResults.First();
            var hm = first.AsTensor<float>();
            var dims = hm.Dimensions.ToArray();
            int n, hmH, hmW;
            if (dims.Length == 4)
            {
                n = dims[1];
                hmH = dims[2];
                hmW = dims[3];
            }
            else if (dims.Length == 3)
            {
                n = dims[0];
                hmH = dims[1];
                hmW = dims[2];
            }
            else
                return new List<OnnxResult>();

            var heatmaps = new float[n * hmH * hmW];
            int idx = 0;
            if (dims.Length == 4)
            {
                for (int k = 0; k < n; k++)
                    for (int y = 0; y < hmH; y++)
                        for (int x = 0; x < hmW; x++)
                            heatmaps[idx++] = hm[0, k, y, x];
            }
            else
            {
                for (int k = 0; k < n; k++)
                    for (int y = 0; y < hmH; y++)
                        for (int x = 0; x < hmW; x++)
                            heatmaps[idx++] = hm[k, y, x];
            }

            step.Restart();
            var (pts, scores) = HeatmapsToOriginal(heatmaps, n, hmH, hmW, tensorW, tensorH, warp);
            var pose = new Pose[n];
            for (int i = 0; i < n; i++)
            {
                pose[i] = new Pose
                {
                    X = pts[i, 0],
                    Y = pts[i, 1],
                    V = scores[i]
                };
            }
            LastTimingLogs.Add($"后处理 {step.Elapsed.TotalMilliseconds:F0}ms");
            LastTimingLogs.Add($"合计 {total.Elapsed.TotalMilliseconds:F0}ms");
            return new List<OnnxResult>
            {
                new OnnxResult
                {
                    basic = new ResultDataBasic { Label = 0, Confidence = scores.Length > 0 ? scores.Max() : 0 },
                    pose = pose
                }
            };
        }

        static Mat AffineImageUdp(Mat bgr, int outW, int outH, out float[] warp)
        {
            int imgH = bgr.Rows;
            int imgW = bgr.Cols;
            float cx = imgW * 0.5f;
            float cy = imgH * 0.5f;
            float sw = imgW * BboxPadding;
            float sh = imgH * BboxPadding;
            float aspect = (float)outW / outH;
            if (sw > aspect * sh)
                sh = sw / aspect;
            else
                sw = sh * aspect;

            warp = GetUdpWarpMatrix(cx, cy, sw, sh, 0, outW, outH);
            using var warpMat = new Mat(2, 3, MatType.CV_32FC1);
            warpMat.Set<float>(0, 0, warp[0]);
            warpMat.Set<float>(0, 1, warp[1]);
            warpMat.Set<float>(0, 2, warp[2]);
            warpMat.Set<float>(1, 0, warp[3]);
            warpMat.Set<float>(1, 1, warp[4]);
            warpMat.Set<float>(1, 2, warp[5]);
            var warped = new Mat();
            Cv2.WarpAffine(bgr, warped, warpMat, new Size(outW, outH), InterpolationFlags.Linear, BorderTypes.Constant, Scalar.Black);
            return warped;
        }

        static float[] GetUdpWarpMatrix(float cx, float cy, float scaleW, float scaleH, float rotDeg, int outW, int outH)
        {
            float inputW = cx * 2f;
            float inputH = cy * 2f;
            double rot = rotDeg * Math.PI / 180.0;
            float cos = (float)Math.Cos(rot);
            float sin = (float)Math.Sin(rot);
            float scaleX = (outW - 1) / scaleW;
            float scaleY = (outH - 1) / scaleH;
            var m = new float[6];
            m[0] = cos * scaleX;
            m[1] = -sin * scaleX;
            m[2] = scaleX * (-0.5f * inputW * cos + 0.5f * inputH * sin + 0.5f * scaleW);
            m[3] = sin * scaleY;
            m[4] = cos * scaleY;
            m[5] = scaleY * (-0.5f * inputW * sin - 0.5f * inputH * cos + 0.5f * scaleH);
            return m;
        }

        static (float[,] pts, float[] scores) HeatmapsToOriginal(
            float[] heatmaps, int n, int hmH, int hmW, int inW, int inH, float[]? warpMat)
        {
            var pts = new float[n, 2];
            var scores = new float[n];
            for (int k = 0; k < n; k++)
            {
                int off = k * hmH * hmW;
                int best = 0;
                float bestV = heatmaps[off];
                for (int i = 1; i < hmH * hmW; i++)
                {
                    float v = heatmaps[off + i];
                    if (v > bestV)
                    {
                        bestV = v;
                        best = i;
                    }
                }
                scores[k] = bestV;
                pts[k, 0] = best % hmW;
                pts[k, 1] = best / hmW;
            }

            RefineDarkUdp(pts, heatmaps, n, hmH, hmW);

            float sx = (inW - 1) / (float)Math.Max(hmW - 1, 1);
            float sy = (inH - 1) / (float)Math.Max(hmH - 1, 1);
            for (int k = 0; k < n; k++)
            {
                pts[k, 0] *= sx;
                pts[k, 1] *= sy;
            }

            if (warpMat != null && warpMat.Length >= 6)
            {
                using var src = new Mat(2, 3, MatType.CV_32FC1);
                src.Set<float>(0, 0, warpMat[0]);
                src.Set<float>(0, 1, warpMat[1]);
                src.Set<float>(0, 2, warpMat[2]);
                src.Set<float>(1, 0, warpMat[3]);
                src.Set<float>(1, 1, warpMat[4]);
                src.Set<float>(1, 2, warpMat[5]);
                using var inv = new Mat();
                Cv2.InvertAffineTransform(src, inv);
                float a = inv.At<float>(0, 0), b = inv.At<float>(0, 1), c = inv.At<float>(0, 2);
                float d = inv.At<float>(1, 0), e = inv.At<float>(1, 1), f = inv.At<float>(1, 2);
                for (int k = 0; k < n; k++)
                {
                    float x = pts[k, 0];
                    float y = pts[k, 1];
                    pts[k, 0] = a * x + b * y + c;
                    pts[k, 1] = d * x + e * y + f;
                }
            }
            return (pts, scores);
        }

        static void RefineDarkUdp(float[,] pts, float[] heatmaps, int n, int hmH, int hmW)
        {
            int ksize = DarkBlur % 2 == 1 ? DarkBlur : DarkBlur + 1;
            for (int k = 0; k < n; k++)
            {
                var slice = new float[hmH * hmW];
                Array.Copy(heatmaps, k * hmH * hmW, slice, 0, slice.Length);
                using var hm = new Mat(hmH, hmW, MatType.CV_32FC1);
                unsafe
                {
                    float* dst = (float*)hm.DataPointer;
                    for (int i = 0; i < slice.Length; i++)
                        dst[i] = slice[i];
                }
                using var blur = new Mat();
                Cv2.GaussianBlur(hm, blur, new Size(ksize, ksize), 0);
                Cv2.Max(blur, 1e-10, blur);
                Cv2.Log(blur, blur);
                int px = (int)Math.Round(pts[k, 0]);
                int py = (int)Math.Round(pts[k, 1]);
                if (px < 2 || px >= hmW - 2 || py < 2 || py >= hmH - 2)
                    continue;
                float At(int y, int x) => blur.At<float>(y, x);
                float dx = 0.5f * (At(py, px + 1) - At(py, px - 1));
                float dy = 0.5f * (At(py + 1, px) - At(py - 1, px));
                float dxx = 0.25f * (At(py, px + 2) - 2 * At(py, px) + At(py, px - 2));
                float dxy = 0.25f * (At(py + 1, px + 1) - At(py - 1, px + 1) - At(py + 1, px - 1) + At(py - 1, px - 1));
                float dyy = 0.25f * (At(py + 2, px) - 2 * At(py, px) + At(py - 2, px));
                float det = dxx * dyy - dxy * dxy;
                if (Math.Abs(det) < 1e-6f)
                    continue;
                float inv00 = dyy / det;
                float inv01 = -dxy / det;
                float inv11 = dxx / det;
                pts[k, 0] += -(inv00 * dx + inv01 * dy);
                pts[k, 1] += -(inv01 * dx + inv11 * dy);
            }
        }
    }
}
