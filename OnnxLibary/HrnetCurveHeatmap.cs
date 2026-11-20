using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using Company.ModelProtection;
using System.Text.Json.Serialization;

namespace OnnxLibary
{
    /// <summary>
    /// HRNet 三通道曲线热图。后处理对齐 hrnet_curve_heatmap_predict_final.py：
    /// 普通预测质检、融合补救、端点续线、可选闭环提取。
    /// </summary>
    public class HrnetCurveHeatmap : IOnnxBase, IDisposable
    {
        // 私有主密钥：不参与界面绑定或工程序列化。
        private static readonly byte[] MasterKey = Convert.FromBase64String("r+NwX4UJY3geqDlg5KsctM8TSetV8wplFzeBr9/O7Vc=");

        public bool IsEncryptedModel { get; set; }

        static readonly float[] ImageNetMean = { 0.485f, 0.456f, 0.406f };
        static readonly float[] ImageNetStd = { 0.229f, 0.224f, 0.225f };

        const float MinEndpointDistanceRatio = 0.12f;
        const float MinCurveLengthRatio = 0.15f;
        const float MaxLowProbabilityRatio = 0.38f;
        const float MaxContinuousLowRatio = 0.20f;
        const float MaxTortuosity = 2.8f;
        const float LowProbability = 0.08f;
        const float RidgeStep = 2.5f;

        [JsonIgnore]
        InferenceSession? inferenceSession;
        [JsonIgnore]
        string? inputName;
        [JsonIgnore]
        bool inputFloat16;
        [JsonIgnore]
        Mat? sourceBgr;
        [JsonIgnore]
        float[]? hannWindow;
        [JsonIgnore]
        public List<string> LastTimingLogs { get; } = new();

        public int tensorH { get; set; } = 768;
        public int tensorW { get; set; } = 768;
        public bool Standardization { get; set; } = true;

        /// <summary>滑窗重叠像素</summary>
        public int TileOverlap { get; set; } = 128;
        /// <summary>路径搜索下采样倍数</summary>
        public int TraceScale { get; set; } = 2;
        /// <summary>热图山脊精修半径</summary>
        public float RefineRadius { get; set; } = 5f;
        /// <summary>最终曲线平滑强度</summary>
        public float CurveSmoothness { get; set; } = 2.5f;
        /// <summary>最终曲线点数</summary>
        public int OutputPoints { get; set; } = 200;
        /// <summary>0 自动判断，1 开放曲线，2 闭合曲线</summary>
        public int CurveTypeIndex { get; set; } = 0;
        /// <summary>普通结果不合格时做融合补救</summary>
        public bool AutoRescue { get; set; } = true;
        /// <summary>续线最大弱响应步数</summary>
        public int RidgeMaxWeakSteps { get; set; } = 14;
        /// <summary>续线单步最大转角</summary>
        public float RidgeMaxTurnDeg { get; set; } = 55f;
        /// <summary>续线前方观察距离</summary>
        public int RidgeLookAhead { get; set; } = 45;

        public DenseTensor<float> BuildInput(Mat bgr)
        {
            sourceBgr?.Dispose();
            sourceBgr = bgr.Clone();
            return new DenseTensor<float>(new float[3], new[] { 1, 3, 1, 1 });
        }

        public bool LoadModel(string modelPath, int Processor, int IntraOpNumThreads)
        {
            using SessionOptions options = OnnxSessionOptions.Create(Processor, IntraOpNumThreads);
            InferenceSession nextSession;
            if (IsEncryptedModel)
            {
                byte[] modelBytes = HrnetEncryptedModelReader.ReadOnnx(modelPath, keyId =>
                    keyId == 1 ? MasterKey : throw new CryptographicException("不支持的模型密钥编号。"));
                try
                {
                    nextSession = new InferenceSession(modelBytes, options);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(modelBytes);
                }
            }
            else
            {
                nextSession = new InferenceSession(modelPath, options);
            }
            inferenceSession?.Dispose();
            inferenceSession = nextSession;
            inputName = inferenceSession.InputNames.First();
            var inputMeta = inferenceSession.InputMetadata[inputName];
            inputFloat16 = inputMeta.ElementDataType == TensorElementType.Float16;
            var inDim = inputMeta.Dimensions;
            int h = inDim.Length > 2 ? inDim[2] : 0;
            int w = inDim.Length > 3 ? inDim[3] : 0;
            tensorH = h > 0 ? h : 768;
            tensorW = w > 0 ? w : 768;
            Standardization = true;
            hannWindow = null;
            return true;
        }

        public void Dispose()
        {
            inferenceSession?.Dispose();
            inferenceSession = null;
            sourceBgr?.Dispose();
            sourceBgr = null;
        }

        public List<OnnxResult> Predict(DenseTensor<float> ImageTensor, int Processor, int IntraOpNumThreads)
        {
            LastTimingLogs.Clear();
            if (inferenceSession == null || inputName == null || sourceBgr == null || sourceBgr.Empty())
            {
                LastTimingLogs.Add("识别失败 模型或图像无效");
                return new List<OnnxResult>();
            }

            var total = Stopwatch.StartNew();
            var step = new Stopwatch();
            try
            {
                int patch = tensorH > 0 ? tensorH : 768;
                int imgH = sourceBgr.Rows;
                int imgW = sourceBgr.Cols;
                int overlap = Math.Min(Math.Max(0, TileOverlap), patch - 32);

                step.Restart();
                float[] ordinaryMaps = InferTiles(sourceBgr, patch, overlap, out int ordinaryTiles);
                AddTiming($"第一次推理 {ordinaryTiles}窗", step);

                step.Restart();
                SplitMaps(ordinaryMaps, imgH * imgW, out float[] center, out float[] startMap, out float[] endMap);
                var (start, startScore) = Endpoint(startMap, center, imgH, imgW);
                var (end, endScore) = Endpoint(endMap, center, imgH, imgW);
                float diagonal = Hypot(imgW, imgH);
                float endpointRatio = Hypot(end.X - start.X, end.Y - start.Y) / Math.Max(diagonal, 1e-6f);
                AddTiming("找端点", step);

                bool tryClosed = CurveTypeIndex == 2
                    || (CurveTypeIndex == 0 && endpointRatio < MinEndpointDistanceRatio);
                if (tryClosed)
                {
                    step.Restart();
                    bool closedOk = false;
                    float[,] closedCurve = new float[0, 2];
                    string closedError = "";
                    try
                    {
                        closedOk = TryClosedCurve(center, imgH, imgW, out closedCurve);
                    }
                    catch (Exception ex)
                    {
                        closedOk = false;
                        closedError = ex.Message;
                    }
                    AddTiming(closedOk ? "闭环提取" : "闭环提取失败", step);
                    if (!string.IsNullOrWhiteSpace(closedError))
                        LastTimingLogs.Add(closedError);
                    if (closedOk)
                        return ToResult(closedCurve, center, imgH, imgW, startScore, endScore);
                    if (CurveTypeIndex == 2)
                    {
                        LastTimingLogs.Add(string.IsNullOrWhiteSpace(closedError)
                            ? "识别失败 闭环提取失败"
                            : $"识别失败 {closedError}");
                        return new List<OnnxResult>();
                    }
                }

                using var ordinaryCenter = FloatMat(center, imgH, imgW);
                Quality ordinaryQuality;
                step.Restart();
                float[,]? ordinaryCurve = TryRunCurve(center, ordinaryCenter, start, end, imgH, imgW, startScore, endScore, out ordinaryQuality);
                AddTiming($"普通后处理 质检{(ordinaryQuality.Qualified ? "合格" : "不合格")}{FormatReason(ordinaryQuality.Reason)}", step);

                float[]? fusedCenterArr = null;
                Quality? fusedQuality = null;
                float[,]? fusedCurve = null;
                if ((ordinaryCurve == null || !ordinaryQuality.Qualified) && AutoRescue)
                {
                    try
                    {
                        float[] fusedMaps = InferFused(sourceBgr, patch, overlap, ordinaryMaps);
                        step.Restart();
                        SplitMaps(fusedMaps, imgH * imgW, out fusedCenterArr, out float[] fStart, out float[] fEnd);
                        var (fs, fe, fss, fes) = SelectEndpointPair(fStart, fEnd, fusedCenterArr, imgH, imgW);
                        using var fusedCenter = FloatMat(fusedCenterArr, imgH, imgW);
                        fusedCurve = TryRunCurve(fusedCenterArr, fusedCenter, fs, fe, imgH, imgW, fss, fes, out Quality fq);
                        fusedQuality = fq;
                        AddTiming($"融合后处理 质检{(fq.Qualified ? "合格" : "不合格")}{FormatReason(fq.Reason)}", step);
                    }
                    catch (Exception ex)
                    {
                        fusedCurve = null;
                        fusedQuality = Quality.Failed(ex.Message);
                        LastTimingLogs.Add($"融合补救失败 {ex.Message}");
                    }
                }
                else
                {
                    LastTimingLogs.Add("融合补救 未触发");
                }

                float[,] finalCurve;
                float[] selectedCenter;
                Quality finalQuality;
                if (ordinaryCurve != null && fusedCurve != null && fusedQuality.HasValue)
                {
                    if (fusedQuality.Value.Score > ordinaryQuality.Score)
                    {
                        finalCurve = fusedCurve;
                        selectedCenter = fusedCenterArr!;
                        finalQuality = fusedQuality.Value;
                    }
                    else
                    {
                        finalCurve = ordinaryCurve;
                        selectedCenter = center;
                        finalQuality = ordinaryQuality;
                    }
                }
                else if (ordinaryCurve != null)
                {
                    finalCurve = ordinaryCurve;
                    selectedCenter = center;
                    finalQuality = ordinaryQuality;
                }
                else if (fusedCurve != null && fusedQuality.HasValue)
                {
                    finalCurve = fusedCurve;
                    selectedCenter = fusedCenterArr!;
                    finalQuality = fusedQuality.Value;
                }
                else
                {
                    string why = string.Join("；", new[]
                    {
                        ordinaryQuality.Reason,
                        fusedQuality?.Reason
                    }.Where(s => !string.IsNullOrWhiteSpace(s)));
                    LastTimingLogs.Add(string.IsNullOrWhiteSpace(why) ? "识别失败 未找到曲线" : $"识别失败 {why}");
                    return new List<OnnxResult>();
                }

                using var selectedMat = FloatMat(selectedCenter, imgH, imgW);
                step.Restart();
                float[,] extended = finalCurve;
                int added = 0;
                try
                {
                    (extended, added) = ExtendCurve(finalCurve, selectedMat, imgH, imgW);
                }
                catch (Exception ex)
                {
                    LastTimingLogs.Add($"续线失败 {ex.Message}");
                    extended = finalCurve;
                    added = 0;
                }
                if (added >= 8)
                {
                    Quality extQuality = Assess(extended, selectedMat, imgH, imgW, finalQuality.StartScore, finalQuality.EndScore);
                    bool enoughLonger = extQuality.CurveLengthRatio >= finalQuality.CurveLengthRatio + 0.025f;
                    bool notDestroyed = extQuality.Score >= finalQuality.Score - 0.25f;
                    if (enoughLonger && notDestroyed)
                    {
                        finalCurve = extended;
                        finalQuality = extQuality;
                    }
                }
                AddTiming($"续线 +{added}点", step);
                if (!finalQuality.Qualified)
                    LastTimingLogs.Add(string.IsNullOrWhiteSpace(finalQuality.Reason)
                        ? "识别失败"
                        : $"识别失败 {finalQuality.Reason}");

                return ToResult(finalCurve, selectedCenter, imgH, imgW, finalQuality.StartScore, finalQuality.EndScore);
            }
            catch (Exception ex)
            {
                LastTimingLogs.Add($"识别失败 {ex.Message}");
                return new List<OnnxResult>();
            }
            finally
            {
                AddTiming("合计", total);
            }
        }

        void AddTiming(string name, Stopwatch sw)
        {
            LastTimingLogs.Add($"{name} {sw.Elapsed.TotalMilliseconds:F0}ms");
        }

        static string FormatReason(string reason) =>
            string.IsNullOrWhiteSpace(reason) ? "" : " " + reason;

        float[,]? TryRunCurve(float[] center, Mat centerMat, Point2f start, Point2f end, int imgH, int imgW,
            float startScore, float endScore, out Quality quality)
        {
            quality = Quality.Failed("寻路失败");
            var raw = Trace(center, imgH, imgW, start, end);
            if (raw == null || raw.GetLength(0) < 2)
                return null;
            float[,] curve;
            try
            {
                curve = FinishCurve(raw, centerMat);
            }
            catch (Exception ex)
            {
                quality = Quality.Failed(ex.Message);
                return null;
            }
            ClipCurve(curve, imgW, imgH);
            quality = Assess(curve, centerMat, imgH, imgW, startScore, endScore);
            return curve;
        }

        float[,] FinishCurve(float[,] raw, Mat centerMat)
        {
            int pointCount = Math.Max(20, OutputPoints);
            float smooth = CurveSmoothness;
            var curve = Smooth(raw, Math.Max(300, pointCount * 2), smooth);
            curve = Refine(curve, centerMat, RefineRadius);
            curve = Smooth(curve, pointCount, Math.Max(0.5f, smooth * 0.75f));
            return Refine(curve, centerMat, RefineRadius);
        }

        List<OnnxResult> ToResult(float[,] curve, float[] center, int imgH, int imgW, float startScore, float endScore)
        {
            using var centerMat = FloatMat(center, imgH, imgW);
            int n = curve.GetLength(0);
            var pose = new Pose[n];
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            var xs = new float[n];
            var ys = new float[n];
            for (int i = 0; i < n; i++)
            {
                float x = Math.Clamp(curve[i, 0], 0, imgW - 1);
                float y = Math.Clamp(curve[i, 1], 0, imgH - 1);
                xs[i] = x;
                ys[i] = y;
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            }
            float[] scores = Sample(centerMat, xs, ys);
            float meanScore = 0;
            for (int i = 0; i < n; i++)
            {
                pose[i] = new Pose { X = xs[i], Y = ys[i], V = scores[i] };
                meanScore += scores[i];
            }
            meanScore /= Math.Max(n, 1);
            return new List<OnnxResult>
            {
                new OnnxResult
                {
                    basic = new ResultDataBasic
                    {
                        X1 = minX,
                        Y1 = minY,
                        X2 = maxX,
                        Y2 = maxY,
                        Confidence = Math.Max(meanScore, Math.Max(startScore, endScore)),
                        Label = 0
                    },
                    pose = pose
                }
            };
        }

        float[] InferTiles(Mat image, int patch, int overlap, out int tileCount)
        {
            tileCount = 0;
            int h = image.Rows;
            int w = image.Cols;
            overlap = Math.Min(Math.Max(0, overlap), patch - 32);
            int step = Math.Max(32, patch - overlap);
            var result = new float[3 * h * w];
            var weights = new float[h * w];
            float[] window = GetHannWindow(patch);
            var inputBuf = new float[3 * patch * patch];
            var tensor = new DenseTensor<float>(inputBuf, new[] { 1, 3, patch, patch });

            foreach (int y0 in Starts(h, patch, step))
            {
                foreach (int x0 in Starts(w, patch, step))
                {
                    int tw = Math.Min(w - x0, patch);
                    int th = Math.Min(h - y0, patch);
                    using var tileRoi = new Mat(image, new Rect(x0, y0, tw, th));
                    Mat tile = tileRoi;
                    Mat? padded = null;
                    if (th < patch || tw < patch)
                    {
                        padded = new Mat();
                        Cv2.CopyMakeBorder(tileRoi, padded, 0, patch - th, 0, patch - tw, BorderTypes.Reflect101);
                        tile = padded;
                    }

                    FillRgbImageNet(tile, inputBuf, patch);
                    padded?.Dispose();

                    IReadOnlyCollection<NamedOnnxValue> container = new List<NamedOnnxValue>
                    {
                        OnnxHelper.CreateInput(inputName!, tensor, inputFloat16)
                    };
                    using var runResults = inferenceSession!.Run(container);
                    var hm = OnnxHelper.AsFloatTensor(runResults.First());
                    BlendTile(result, weights, hm, window, x0, y0, th, tw, h, w, patch);
                    tileCount++;
                }
            }

            for (int i = 0; i < h * w; i++)
            {
                float wt = Math.Max(weights[i], 1e-6f);
                result[i] /= wt;
                result[h * w + i] /= wt;
                result[2 * h * w + i] /= wt;
            }
            return result;
        }

        float[] InferFused(Mat image, int patch, int overlap, float[] ordinary)
        {
            int altOverlap = Math.Min(patch - 32, Math.Max(overlap + 64, (patch + overlap) / 2));
            var step = Stopwatch.StartNew();
            float[] shifted = InferTiles(image, patch, altOverlap, out int shiftedTiles);
            AddTiming($"密窗推理 {shiftedTiles}窗", step);
            using var flipped = new Mat();
            Cv2.Flip(image, flipped, FlipMode.Y);
            step.Restart();
            float[] flippedMaps = InferTiles(flipped, patch, overlap, out int flippedTiles);
            FlipHeatmapsHorizontal(flippedMaps, image.Rows, image.Cols);
            AddTiming($"镜像推理 {flippedTiles}窗", step);

            int hw = image.Rows * image.Cols;
            var fused = new float[3 * hw];
            for (int i = 0; i < hw; i++)
                fused[i] = Math.Max(ordinary[i], Math.Max(shifted[i], flippedMaps[i]));
            for (int i = 0; i < hw; i++)
            {
                fused[hw + i] = (ordinary[hw + i] + shifted[hw + i] + flippedMaps[hw + i]) / 3f;
                fused[2 * hw + i] = (ordinary[2 * hw + i] + shifted[2 * hw + i] + flippedMaps[2 * hw + i]) / 3f;
            }
            BlurChannel(fused, 0, image.Rows, image.Cols, 0.7);
            BlurChannel(fused, 1, image.Rows, image.Cols, 0.7);
            BlurChannel(fused, 2, image.Rows, image.Cols, 0.7);
            return fused;
        }

        static void BlurChannel(float[] maps, int channel, int h, int w, double sigma)
        {
            int hw = h * w;
            var slice = new float[hw];
            Array.Copy(maps, channel * hw, slice, 0, hw);
            using var mat = FloatMat(slice, h, w);
            using var blur = new Mat();
            Cv2.GaussianBlur(mat, blur, new Size(0, 0), sigma);
            CopyMatTo(blur, maps, channel * hw);
        }

        static void FlipHeatmapsHorizontal(float[] maps, int h, int w)
        {
            int hw = h * w;
            for (int c = 0; c < 3; c++)
            {
                int off = c * hw;
                for (int y = 0; y < h; y++)
                {
                    int row = off + y * w;
                    for (int x = 0; x < w / 2; x++)
                    {
                        int a = row + x;
                        int b = row + (w - 1 - x);
                        (maps[a], maps[b]) = (maps[b], maps[a]);
                    }
                }
            }
        }

        static void FillRgbImageNet(Mat bgr, float[] tensor, int patch)
        {
            int hw = patch * patch;
            unsafe
            {
                byte* p = (byte*)bgr.Data;
                int stride = (int)bgr.Step();
                for (int y = 0; y < patch; y++)
                {
                    byte* row = p + y * stride;
                    for (int x = 0; x < patch; x++)
                    {
                        int si = x * 3;
                        int di = y * patch + x;
                        float b = row[si] / 255f;
                        float g = row[si + 1] / 255f;
                        float r = row[si + 2] / 255f;
                        tensor[0 * hw + di] = (r - ImageNetMean[0]) / ImageNetStd[0];
                        tensor[1 * hw + di] = (g - ImageNetMean[1]) / ImageNetStd[1];
                        tensor[2 * hw + di] = (b - ImageNetMean[2]) / ImageNetStd[2];
                    }
                }
            }
        }

        static void BlendTile(
            float[] result, float[] weights, Tensor<float> hm, float[] window,
            int x0, int y0, int th, int tw, int imgH, int imgW, int patch)
        {
            int imgHw = imgH * imgW;
            var dims = hm.Dimensions.ToArray();
            bool nchw = dims.Length == 4;
            for (int y = 0; y < th; y++)
            {
                for (int x = 0; x < tw; x++)
                {
                    float local = window[y * patch + x];
                    int dst = (y0 + y) * imgW + (x0 + x);
                    weights[dst] += local;
                    for (int c = 0; c < 3; c++)
                    {
                        float logit = nchw ? hm[0, c, y, x] : hm[c, y, x];
                        result[c * imgHw + dst] += Sigmoid(logit) * local;
                    }
                }
            }
        }

        static float Sigmoid(float v)
        {
            if (v > 20) return 1;
            if (v < -20) return 0;
            return 1f / (1f + MathF.Exp(-v));
        }

        float[] GetHannWindow(int patch)
        {
            if (hannWindow != null && hannWindow.Length == patch * patch)
                return hannWindow;
            var h1 = Hanning(patch);
            hannWindow = new float[patch * patch];
            for (int y = 0; y < patch; y++)
            {
                for (int x = 0; x < patch; x++)
                    hannWindow[y * patch + x] = Math.Max(h1[y] * h1[x], 0.05f);
            }
            return hannWindow;
        }

        static float[] Hanning(int n)
        {
            var w = new float[n];
            if (n == 1)
            {
                w[0] = 1;
                return w;
            }
            for (int i = 0; i < n; i++)
                w[i] = 0.5f - 0.5f * MathF.Cos(2f * MathF.PI * i / (n - 1));
            return w;
        }

        static List<int> Starts(int length, int patch, int step)
        {
            if (length <= patch)
                return new List<int> { 0 };
            var values = new List<int>();
            for (int v = 0; v <= length - patch; v += step)
                values.Add(v);
            if (values[^1] != length - patch)
                values.Add(length - patch);
            return values;
        }

        static (Point2f Point, float Score) Endpoint(float[] heatmap, float[] center, int h, int w)
        {
            using var centerMat = FloatMat(center, h, w);
            using var support = new Mat();
            Cv2.GaussianBlur(centerMat, support, new Size(0, 0), 5);
            int best = 0;
            float bestScore = float.NegativeInfinity;
            unsafe
            {
                float* s = (float*)support.DataPointer;
                int n = h * w;
                for (int i = 0; i < n; i++)
                {
                    float support01 = Math.Clamp(s[i] * 2f, 0, 1);
                    float score = heatmap[i] * (0.25f + 0.75f * support01);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = i;
                    }
                }
            }
            int y = best / w;
            int x = best % w;
            return (new Point2f(x, y), heatmap[best]);
        }

        static List<(Point2f Point, float Score)> LocalMaxima(float[] heatmap, float[] center, int h, int w, int count = 16, int radius = 32)
        {
            using var centerMat = FloatMat(center, h, w);
            using var support = new Mat();
            Cv2.GaussianBlur(centerMat, support, new Size(0, 0), 5);
            using var work = new Mat(h, w, MatType.CV_32FC1);
            unsafe
            {
                float* s = (float*)support.DataPointer;
                float* d = (float*)work.DataPointer;
                int n = h * w;
                for (int i = 0; i < n; i++)
                    d[i] = heatmap[i] * (0.25f + 0.75f * Math.Clamp(s[i] * 2f, 0, 1));
            }
            var result = new List<(Point2f, float)>();
            for (int k = 0; k < count; k++)
            {
                Cv2.MinMaxLoc(work, out _, out double maxVal, out _, out Point maxLoc);
                if (maxVal <= 0)
                    break;
                result.Add((new Point2f(maxLoc.X, maxLoc.Y), (float)maxVal));
                Cv2.Circle(work, maxLoc, radius, Scalar.All(0), -1);
            }
            return result;
        }

        static (Point2f Start, Point2f End, float StartScore, float EndScore) SelectEndpointPair(
            float[] startMap, float[] endMap, float[] center, int h, int w)
        {
            var starts = LocalMaxima(startMap, center, h, w);
            var ends = LocalMaxima(endMap, center, h, w);
            if (starts.Count == 0 || ends.Count == 0)
                throw new InvalidOperationException("端点热图没有有效候选");

            float startFloor = 0.20f * starts.Max(t => t.Score);
            float endFloor = 0.20f * ends.Max(t => t.Score);
            starts = starts.Where(t => t.Score >= startFloor).ToList();
            ends = ends.Where(t => t.Score >= endFloor).ToList();
            float diagonal = Hypot(w, h);

            bool hasValid = false;
            float bestScore = float.NegativeInfinity;
            Point2f bestS = starts[0].Point, bestE = ends[0].Point;
            float bestSs = starts[0].Score, bestEs = ends[0].Score;
            foreach (var (sp, ss) in starts)
            {
                foreach (var (ep, es) in ends)
                {
                    float separation = Hypot(ep.X - sp.X, ep.Y - sp.Y) / diagonal;
                    float score = MathF.Sqrt(Math.Max(ss, 0) * Math.Max(es, 0));
                    bool valid = separation >= MinEndpointDistanceRatio;
                    if (valid && !hasValid)
                    {
                        hasValid = true;
                        bestScore = float.NegativeInfinity;
                    }
                    if (valid == hasValid && score > bestScore)
                    {
                        bestScore = score;
                        bestS = sp;
                        bestE = ep;
                        bestSs = ss;
                        bestEs = es;
                    }
                }
            }
            return (bestS, bestE, bestSs, bestEs);
        }

        float[,]? Trace(float[] center, int h, int w, Point2f start, Point2f end)
        {
            int scale = Math.Max(1, TraceScale);
            int sw = Math.Max(2, (int)Math.Round(w / (double)scale));
            int sh = Math.Max(2, (int)Math.Round(h / (double)scale));
            using var src = FloatMat(center, h, w);
            using var smallMat = new Mat();
            Cv2.Resize(src, smallMat, new Size(sw, sh), 0, 0, InterpolationFlags.Area);
            var cost = new double[sh * sw];
            double minCost = double.PositiveInfinity;
            unsafe
            {
                float* p = (float*)smallMat.DataPointer;
                int step = (int)(smallMat.Step() / sizeof(float));
                for (int y = 0; y < sh; y++)
                {
                    for (int x = 0; x < sw; x++)
                    {
                        float heat = Math.Clamp(p[y * step + x], 1e-5f, 1f);
                        double nlog = -Math.Log(heat);
                        double c = 0.01 + nlog * nlog;
                        cost[y * sw + x] = c;
                        if (c < minCost)
                            minCost = c;
                    }
                }
            }

            int sx = Math.Clamp((int)Math.Round(start.X / scale), 0, sw - 1);
            int sy = Math.Clamp((int)Math.Round(start.Y / scale), 0, sh - 1);
            int gx = Math.Clamp((int)Math.Round(end.X / scale), 0, sw - 1);
            int gy = Math.Clamp((int)Math.Round(end.Y / scale), 0, sh - 1);

            int n = sh * sw;
            var dist = new double[n];
            var parent = new int[n];
            var closed = new byte[n];
            Array.Fill(dist, double.PositiveInfinity);
            Array.Fill(parent, -1);
            dist[sy * sw + sx] = 0;

            var pq = new PriorityQueue<(int X, int Y, double G), (double F, double G, int Seq)>();
            int seq = 0;
            pq.Enqueue((sx, sy, 0), (0, 0, seq++));
            int[] dx = { -1, -1, -1, 0, 0, 1, 1, 1 };
            int[] dy = { -1, 0, 1, -1, 1, -1, 0, 1 };
            while (pq.Count > 0)
            {
                var (x, y, queued) = pq.Dequeue();
                int idx = y * sw + x;
                double current = dist[idx];
                double tolerance = 1e-10 * Math.Max(1.0, Math.Max(Math.Abs(current), Math.Abs(queued)));
                if (queued > current + tolerance || closed[idx] != 0)
                    continue;
                closed[idx] = 1;
                if (x == gx && y == gy)
                    break;
                for (int m = 0; m < 8; m++)
                {
                    int nx = x + dx[m];
                    int ny = y + dy[m];
                    if ((uint)nx >= (uint)sw || (uint)ny >= (uint)sh)
                        continue;
                    int nidx = ny * sw + nx;
                    if (closed[nidx] != 0)
                        continue;
                    double stepLen = dx[m] != 0 && dy[m] != 0 ? 1.41421356 : 1.0;
                    double value = current + stepLen * cost[nidx];
                    if (value < dist[nidx])
                    {
                        dist[nidx] = value;
                        parent[nidx] = idx;
                        double heuristic = minCost * Math.Sqrt((gx - nx) * (gx - nx) + (gy - ny) * (gy - ny));
                        pq.Enqueue((nx, ny, value), (value + heuristic, value, seq++));
                    }
                }
            }

            int goal = gy * sw + gx;
            if (!double.IsFinite(dist[goal]))
                return null;

            var path = new List<Point2f>();
            int cx = gx, cy = gy;
            while (true)
            {
                path.Add(new Point2f(cx * scale, cy * scale));
                if (cx == sx && cy == sy)
                    break;
                int value = parent[cy * sw + cx];
                if (value < 0)
                    return null;
                cy = value / sw;
                cx = value % sw;
            }
            path.Reverse();
            var arr = new float[path.Count, 2];
            for (int i = 0; i < path.Count; i++)
            {
                arr[i, 0] = path[i].X;
                arr[i, 1] = path[i].Y;
            }
            return arr;
        }

        Quality Assess(float[,] curve, Mat center, int h, int w, float startScore, float endScore)
        {
            int n = curve.GetLength(0);
            if (n < 2)
                return Quality.Failed();
            float diagonal = Hypot(w, h);
            double length = 0;
            for (int i = 1; i < n; i++)
                length += Hypot(curve[i, 0] - curve[i - 1, 0], curve[i, 1] - curve[i - 1, 1]);
            float endpointDistance = Hypot(curve[n - 1, 0] - curve[0, 0], curve[n - 1, 1] - curve[0, 1]);
            var xs = new float[n];
            var ys = new float[n];
            for (int i = 0; i < n; i++)
            {
                xs[i] = curve[i, 0];
                ys[i] = curve[i, 1];
            }
            float[] probability = Sample(center, xs, ys);
            int lowCount = 0, longestLow = 0, currentLow = 0;
            float meanP = 0;
            for (int i = 0; i < n; i++)
            {
                meanP += probability[i];
                if (probability[i] < LowProbability)
                {
                    lowCount++;
                    currentLow++;
                    longestLow = Math.Max(longestLow, currentLow);
                }
                else
                {
                    currentLow = 0;
                }
            }
            meanP /= n;
            float lowRatio = lowCount / (float)n;
            float longestLowRatio = longestLow / (float)n;
            float tortuosity = (float)(length / Math.Max(endpointDistance, 1f));
            float lengthRatio = (float)(length / Math.Max(diagonal, 1e-6f));
            float endpointRatio = endpointDistance / Math.Max(diagonal, 1e-6f);
            var reasons = new List<string>();
            if (endpointRatio < MinEndpointDistanceRatio)
                reasons.Add("起终点过近");
            if (lengthRatio < MinCurveLengthRatio)
                reasons.Add("曲线过短");
            if (lowRatio > MaxLowProbabilityRatio)
                reasons.Add("低热度占比过高");
            if (longestLowRatio > MaxContinuousLowRatio)
                reasons.Add("存在过长连续断段");
            if (tortuosity > MaxTortuosity)
                reasons.Add("曲线折返异常");
            bool qualified = reasons.Count == 0;
            float score = 2.8f * meanP
                + 0.35f * Math.Min(lengthRatio, 1.2f)
                + 0.20f * MathF.Sqrt(Math.Max(startScore * endScore, 0))
                - 1.4f * lowRatio
                - 1.8f * longestLowRatio
                - 0.18f * Math.Max(0, tortuosity - 1.4f);
            return new Quality
            {
                Qualified = qualified,
                Score = score,
                CurveLengthRatio = lengthRatio,
                StartScore = startScore,
                EndScore = endScore,
                Reason = qualified ? "" : string.Join("、", reasons)
            };
        }

        (float[,] Curve, int Added) ExtendCurve(float[,] curve, Mat center, int h, int w)
        {
            var startExt = ExtendOneSide(curve, center, h, w, true);
            var endExt = ExtendOneSide(curve, center, h, w, false);
            int added = startExt.GetLength(0) + endExt.GetLength(0);
            if (added == 0)
                return (curve, 0);

            int n = (startExt.GetLength(0) > 0 ? startExt.GetLength(0) : 0)
                + curve.GetLength(0)
                + (endExt.GetLength(0) > 0 ? endExt.GetLength(0) : 0);
            var combined = new float[n, 2];
            int idx = 0;
            for (int i = startExt.GetLength(0) - 1; i >= 0; i--, idx++)
            {
                combined[idx, 0] = startExt[i, 0];
                combined[idx, 1] = startExt[i, 1];
            }
            for (int i = 0; i < curve.GetLength(0); i++, idx++)
            {
                combined[idx, 0] = curve[i, 0];
                combined[idx, 1] = curve[i, 1];
            }
            for (int i = 0; i < endExt.GetLength(0); i++, idx++)
            {
                combined[idx, 0] = endExt[i, 0];
                combined[idx, 1] = endExt[i, 1];
            }
            combined = Smooth(combined, Math.Max(20, OutputPoints), Math.Max(0.6f, CurveSmoothness * 0.65f));
            ClipCurve(combined, w, h);
            return (combined, added);
        }

        float[,] ExtendOneSide(float[,] curve, Mat center, int h, int w, bool atStart)
        {
            int n = curve.GetLength(0);
            if (n < 2)
                return new float[0, 2];
            var source = new float[n, 2];
            if (atStart)
            {
                for (int i = 0; i < n; i++)
                {
                    source[i, 0] = curve[n - 1 - i, 0];
                    source[i, 1] = curve[n - 1 - i, 1];
                }
            }
            else
            {
                Array.Copy(curve, source, curve.Length);
            }

            int anchorCount = Math.Min(10, n - 1);
            var point = new Point2f(source[n - 1, 0], source[n - 1, 1]);
            var direction = Unit(source[n - 1, 0] - source[n - 1 - anchorCount, 0],
                source[n - 1, 1] - source[n - 1 - anchorCount, 1]);
            float threshold = RidgeThreshold(center, h, w);
            if (!ForwardSupport(point, direction, center, threshold))
                return new float[0, 2];

            var history = new List<Point2f>(n + 64);
            for (int i = 0; i < n; i++)
                history.Add(new Point2f(source[i, 0], source[i, 1]));

            var extension = new List<Point2f>();
            int weakSteps = 0;
            int lastGood = -1;
            int maxSteps = (int)(1.15 * Hypot(w, h) / RidgeStep);
            float[] angles = Linspace(-RidgeMaxTurnDeg, RidgeMaxTurnDeg, 15);
            var candX = new float[angles.Length];
            var candY = new float[angles.Length];
            var look1X = new float[angles.Length];
            var look1Y = new float[angles.Length];
            var look2X = new float[angles.Length];
            var look2Y = new float[angles.Length];
            var dirs = new Point2f[angles.Length];

            for (int step = 0; step < maxSteps; step++)
            {
                for (int i = 0; i < angles.Length; i++)
                {
                    dirs[i] = Rotate(direction, angles[i]);
                    candX[i] = point.X + dirs[i].X * RidgeStep;
                    candY[i] = point.Y + dirs[i].Y * RidgeStep;
                    look1X[i] = candX[i] + dirs[i].X * RidgeStep * 2;
                    look1Y[i] = candY[i] + dirs[i].Y * RidgeStep * 2;
                    look2X[i] = candX[i] + dirs[i].X * RidgeStep * 5;
                    look2Y[i] = candY[i] + dirs[i].Y * RidgeStep * 5;
                }
                float[] probability = Sample(center, candX, candY);
                float[] p1 = Sample(center, look1X, look1Y);
                float[] p2 = Sample(center, look2X, look2Y);
                int choice = -1;
                float best = float.NegativeInfinity;
                for (int i = 0; i < angles.Length; i++)
                {
                    bool inside = candX[i] >= 1 && candX[i] < w - 1 && candY[i] >= 1 && candY[i] < h - 1;
                    if (!inside)
                        continue;
                    float turn = Math.Abs(angles[i]) / Math.Max(RidgeMaxTurnDeg, 1e-6f);
                    float score = probability[i] + 0.45f * p1[i] + 0.20f * p2[i] - 0.055f * turn;
                    if (score > best)
                    {
                        best = score;
                        choice = i;
                    }
                }
                if (choice < 0)
                    break;

                var next = new Point2f(candX[choice], candY[choice]);
                if (history.Count > 20)
                {
                    int limit = history.Count - 15;
                    bool looped = false;
                    for (int i = 0; i < limit; i++)
                    {
                        if (Hypot(history[i].X - next.X, history[i].Y - next.Y) < RidgeStep * 1.4f)
                        {
                            looped = true;
                            break;
                        }
                    }
                    if (looped)
                        break;
                }

                extension.Add(next);
                history.Add(next);
                point = next;
                var chosenDir = dirs[choice];
                direction = Unit(0.72f * direction.X + 0.28f * chosenDir.X, 0.72f * direction.Y + 0.28f * chosenDir.Y);
                if (probability[choice] >= threshold)
                {
                    weakSteps = 0;
                    lastGood = extension.Count - 1;
                }
                else
                {
                    weakSteps++;
                    if (weakSteps > Math.Max(0, RidgeMaxWeakSteps))
                        break;
                }
            }

            if (lastGood < 0)
                return new float[0, 2];
            var arr = new float[lastGood + 1, 2];
            for (int i = 0; i <= lastGood; i++)
            {
                arr[i, 0] = extension[i].X;
                arr[i, 1] = extension[i].Y;
            }
            return arr;
        }

        bool ForwardSupport(Point2f point, Point2f direction, Mat center, float threshold)
        {
            float[] angles = { -50, -35, -20, 0, 20, 35, 50 };
            float best = 0;
            int look = Math.Max(5, RidgeLookAhead);
            var distances = Arange(5f, look + 0.1f, 3f);
            var xs = new float[distances.Length];
            var ys = new float[distances.Length];
            foreach (float angle in angles)
            {
                var ray = Rotate(direction, angle);
                for (int i = 0; i < distances.Length; i++)
                {
                    xs[i] = point.X + ray.X * distances[i];
                    ys[i] = point.Y + ray.Y * distances[i];
                }
                float[] values = Sample(center, xs, ys);
                best = Math.Max(best, Percentile(values, 75));
            }
            return best >= threshold;
        }

        static float RidgeThreshold(Mat center, int h, int w)
        {
            var data = new float[h * w];
            CopyMatTo(center, data, 0);
            float high = Percentile(data, 99.5f);
            return Math.Clamp(high * 0.14f, 0.018f, 0.18f);
        }

        bool TryClosedCurve(float[] center, int h, int w, out float[,] curve)
        {
            curve = new float[0, 2];
            float high = Percentile(center, 99.5f);
            float threshold = Math.Clamp(high * 0.18f, 0.025f, 0.35f);
            using var binary = new Mat(h, w, MatType.CV_8UC1);
            unsafe
            {
                byte* p = (byte*)binary.DataPointer;
                int stepBytes = (int)binary.Step();
                for (int y = 0; y < h; y++)
                {
                    byte* row = p + y * stepBytes;
                    int src = y * w;
                    for (int x = 0; x < w; x++)
                        row[x] = center[src + x] >= threshold ? (byte)255 : (byte)0;
                }
            }
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(9, 9));
            Cv2.MorphologyEx(binary, binary, MorphTypes.Close, kernel, iterations: 2);
            using var dist = new Mat();
            Cv2.DistanceTransform(binary, dist, DistanceTypes.L2, DistanceTransformMasks.Mask5);
            Cv2.MinMaxLoc(dist, out _, out double maxDist);
            float ridgeRadius = Math.Clamp((float)maxDist * 1.25f + 2f, Math.Max(RefineRadius, 8f), 48f);
            Cv2.FindContours(binary, out Point[][] contours, out _, RetrievalModes.List, ContourApproximationModes.ApproxNone);
            if (contours == null || contours.Length == 0)
                return false;

            using var centerMat = FloatMat(center, h, w);
            float imageArea = h * (float)w;
            float diagonal = Hypot(w, h);
            float bestScore = float.NegativeInfinity;
            float[,]? best = null;
            foreach (var contour in contours)
            {
                if (contour.Length < 8)
                    continue;
                float perimeter = (float)Cv2.ArcLength(contour, true);
                float areaRatio = Math.Abs((float)Cv2.ContourArea(contour)) / imageArea;
                if (perimeter < 0.20f * diagonal || areaRatio < 0.025f)
                    continue;
                var pts = new float[contour.Length, 2];
                for (int i = 0; i < contour.Length; i++)
                {
                    pts[i, 0] = contour[i].X;
                    pts[i, 1] = contour[i].Y;
                }
                float[,] closed;
                try
                {
                    closed = CyclicResample(pts, Math.Max(OutputPoints * 2, 400));
                    closed = RefineClosed(closed, centerMat, ridgeRadius);
                    closed = CyclicRandomSample(closed, Math.Max(20, OutputPoints));
                }
                catch (InvalidOperationException)
                {
                    continue;
                }
                var xs = new float[closed.GetLength(0)];
                var ys = new float[closed.GetLength(0)];
                for (int i = 0; i < xs.Length; i++)
                {
                    xs[i] = closed[i, 0];
                    ys[i] = closed[i, 1];
                }
                float[] probability = Sample(centerMat, xs, ys);
                float meanP = probability.Average();
                float lowRatio = probability.Count(v => v < LowProbability) / (float)probability.Length;
                float score = 2.5f * meanP - 0.8f * lowRatio + 0.15f * Math.Min(perimeter / diagonal, 2f);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = closed;
                }
            }
            if (best == null)
                return false;
            int m = best.GetLength(0);
            curve = new float[m + 1, 2];
            Array.Copy(best, curve, best.Length);
            curve[m, 0] = best[0, 0];
            curve[m, 1] = best[0, 1];
            return true;
        }

        float[,] CyclicResample(float[,] points, int count)
        {
            BuildClosedPolyline(points, out var closed, out var dist);
            int outN = Math.Max(8, count);
            var result = new float[outN, 2];
            for (int i = 0; i < outN; i++)
                InterpolateClosed(closed, dist, dist[^1] * i / outN, out result[i, 0], out result[i, 1]);
            int rounds = Math.Max(1, (int)Math.Round(CurveSmoothness));
            var tmp = new float[outN, 2];
            for (int r = 0; r < rounds; r++)
            {
                for (int i = 0; i < outN; i++)
                {
                    int i2 = (i + 2 + outN) % outN;
                    int i1 = (i + 1 + outN) % outN;
                    int im1 = (i - 1 + outN) % outN;
                    int im2 = (i - 2 + outN) % outN;
                    tmp[i, 0] = (result[i2, 0] + 2 * result[i1, 0] + 3 * result[i, 0] + 2 * result[im1, 0] + result[im2, 0]) / 9f;
                    tmp[i, 1] = (result[i2, 1] + 2 * result[i1, 1] + 3 * result[i, 1] + 2 * result[im1, 1] + result[im2, 1]) / 9f;
                }
                Array.Copy(tmp, result, tmp.Length);
            }
            return result;
        }

        static float[,] CyclicRandomSample(float[,] points, int count)
        {
            BuildClosedPolyline(points, out var closed, out var dist);
            int outN = Math.Max(8, count);
            var ts = new double[outN];
            for (int i = 0; i < outN; i++)
                ts[i] = Random.Shared.NextDouble() * dist[^1];
            Array.Sort(ts);
            var result = new float[outN, 2];
            for (int i = 0; i < outN; i++)
                InterpolateClosed(closed, dist, ts[i], out result[i, 0], out result[i, 1]);
            return result;
        }

        static void BuildClosedPolyline(float[,] points, out List<Point2f> closed, out double[] dist)
        {
            int n = points.GetLength(0);
            if (n < 8)
                throw new InvalidOperationException("闭合轮廓点数不足");
            closed = new List<Point2f>(n + 1);
            for (int i = 0; i < n; i++)
                closed.Add(new Point2f(points[i, 0], points[i, 1]));
            closed.Add(closed[0]);
            dist = new double[closed.Count];
            for (int i = 1; i < closed.Count; i++)
                dist[i] = dist[i - 1] + Hypot(closed[i].X - closed[i - 1].X, closed[i].Y - closed[i - 1].Y);
            if (dist[^1] < 10)
                throw new InvalidOperationException("闭合轮廓周长不足");
        }

        static void InterpolateClosed(List<Point2f> closed, double[] dist, double t, out float x, out float y)
        {
            int lo = 0, hi = dist.Length - 1;
            while (lo + 1 < hi)
            {
                int mid = (lo + hi) / 2;
                if (dist[mid] < t) lo = mid;
                else hi = mid;
            }
            double span = dist[hi] - dist[lo];
            double a = span > 1e-12 ? (t - dist[lo]) / span : 0;
            x = (float)(closed[lo].X + a * (closed[hi].X - closed[lo].X));
            y = (float)(closed[lo].Y + a * (closed[hi].Y - closed[lo].Y));
        }

        static float[,] Resample(float[,] points, int count)
        {
            int n = points.GetLength(0);
            var kept = new List<Point2f>(n) { new Point2f(points[0, 0], points[0, 1]) };
            for (int i = 1; i < n; i++)
            {
                float dx = points[i, 0] - points[i - 1, 0];
                float dy = points[i, 1] - points[i - 1, 1];
                if (MathF.Sqrt(dx * dx + dy * dy) > 1e-6f)
                    kept.Add(new Point2f(points[i, 0], points[i, 1]));
            }
            if (kept.Count < 2)
                throw new InvalidOperationException("路径长度不足");

            var dist = new double[kept.Count];
            for (int i = 1; i < kept.Count; i++)
            {
                float dx = kept[i].X - kept[i - 1].X;
                float dy = kept[i].Y - kept[i - 1].Y;
                dist[i] = dist[i - 1] + Math.Sqrt(dx * dx + dy * dy);
            }
            double total = dist[^1];
            int outN = Math.Max(2, count);
            var result = new float[outN, 2];
            for (int i = 0; i < outN; i++)
            {
                double t = total * i / (outN - 1);
                int lo = 0, hi = dist.Length - 1;
                while (lo + 1 < hi)
                {
                    int mid = (lo + hi) / 2;
                    if (dist[mid] < t) lo = mid;
                    else hi = mid;
                }
                double span = dist[hi] - dist[lo];
                double a = span > 1e-12 ? (t - dist[lo]) / span : 0;
                result[i, 0] = (float)(kept[lo].X + a * (kept[hi].X - kept[lo].X));
                result[i, 1] = (float)(kept[lo].Y + a * (kept[hi].Y - kept[lo].Y));
            }
            return result;
        }

        static float[,] Smooth(float[,] points, int count, float strength)
        {
            var basePts = Resample(points, Math.Max(count, Math.Min(1000, points.GetLength(0))));
            int n = basePts.GetLength(0);
            if (strength <= 0 || n < 4)
                return Resample(basePts, count);

            float sigma = Math.Max(0.5f, strength);
            int radius = Math.Max(1, (int)Math.Ceiling(sigma * 3));
            var kernel = new float[radius * 2 + 1];
            float sum = 0;
            float s2 = 2f * sigma * sigma;
            for (int i = -radius; i <= radius; i++)
            {
                float v = MathF.Exp(-i * i / s2);
                kernel[i + radius] = v;
                sum += v;
            }
            for (int i = 0; i < kernel.Length; i++)
                kernel[i] /= sum;

            var sm = new float[n, 2];
            for (int i = 0; i < n; i++)
            {
                float x = 0, y = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    int j = Math.Clamp(i + k, 0, n - 1);
                    float ww = kernel[k + radius];
                    x += basePts[j, 0] * ww;
                    y += basePts[j, 1] * ww;
                }
                sm[i, 0] = x;
                sm[i, 1] = y;
            }
            return Resample(sm, count);
        }

        static float[,] RefineClosed(float[,] points, Mat center, float radius)
        {
            if (radius <= 0)
                return points;
            int n = points.GetLength(0);
            if (n < 3)
                return points;
            var tangent = new float[n, 2];
            for (int i = 0; i < n; i++)
            {
                int i0 = (i - 1 + n) % n;
                int i1 = (i + 1) % n;
                tangent[i, 0] = points[i1, 0] - points[i0, 0];
                tangent[i, 1] = points[i1, 1] - points[i0, 1];
                float len = MathF.Sqrt(tangent[i, 0] * tangent[i, 0] + tangent[i, 1] * tangent[i, 1]);
                if (len < 1e-6f) len = 1e-6f;
                tangent[i, 0] /= len;
                tangent[i, 1] /= len;
            }
            return SlideToRidge(points, tangent, center, radius);
        }

        static float[,] Refine(float[,] points, Mat center, float radius)
        {
            if (radius <= 0)
                return points;
            int n = points.GetLength(0);
            var tangent = new float[n, 2];
            for (int i = 0; i < n; i++)
            {
                int i0 = Math.Max(0, i - 1);
                int i1 = Math.Min(n - 1, i + 1);
                tangent[i, 0] = points[i1, 0] - points[i0, 0];
                tangent[i, 1] = points[i1, 1] - points[i0, 1];
                float len = MathF.Sqrt(tangent[i, 0] * tangent[i, 0] + tangent[i, 1] * tangent[i, 1]);
                if (len < 1e-6f) len = 1e-6f;
                tangent[i, 0] /= len;
                tangent[i, 1] /= len;
            }

            return SlideToRidge(points, tangent, center, radius);
        }

        static float[,] SlideToRidge(float[,] points, float[,] tangent, Mat center, float radius)
        {
            int n = points.GetLength(0);
            var offsets = Arange(-radius, radius + 0.001f, 0.25f);
            var result = (float[,])points.Clone();
            var xs = new float[offsets.Length];
            var ys = new float[offsets.Length];
            for (int i = 0; i < n; i++)
            {
                float nx = -tangent[i, 1];
                float ny = tangent[i, 0];
                for (int k = 0; k < offsets.Length; k++)
                {
                    xs[k] = points[i, 0] + nx * offsets[k];
                    ys[k] = points[i, 1] + ny * offsets[k];
                }
                float[] score = Sample(center, xs, ys);
                int best = 0;
                float bestV = float.NegativeInfinity;
                float invR = 1f / Math.Max(radius, 1e-6f);
                for (int k = 0; k < offsets.Length; k++)
                {
                    float v = score[k] - 0.02f * Math.Abs(offsets[k]) * invR;
                    if (v > bestV)
                    {
                        bestV = v;
                        best = k;
                    }
                }
                result[i, 0] = points[i, 0] + nx * offsets[best];
                result[i, 1] = points[i, 1] + ny * offsets[best];
            }
            return result;
        }

        static float[] Arange(float start, float stop, float step)
        {
            int n = Math.Max(1, (int)Math.Floor((stop - start) / step + 1e-6f) + 1);
            var values = new float[n];
            for (int i = 0; i < n; i++)
                values[i] = start + i * step;
            return values;
        }

        static float[] Linspace(float start, float stop, int count)
        {
            var values = new float[count];
            if (count == 1)
            {
                values[0] = start;
                return values;
            }
            float step = (stop - start) / (count - 1);
            for (int i = 0; i < count; i++)
                values[i] = start + i * step;
            return values;
        }

        static float[] Sample(Mat array, float[] x, float[] y)
        {
            int n = x.Length;
            using var mapX = new Mat(n, 1, MatType.CV_32FC1);
            using var mapY = new Mat(n, 1, MatType.CV_32FC1);
            unsafe
            {
                float* px = (float*)mapX.DataPointer;
                float* py = (float*)mapY.DataPointer;
                for (int i = 0; i < n; i++)
                {
                    px[i] = x[i];
                    py[i] = y[i];
                }
            }
            using var dst = new Mat();
            Cv2.Remap(array, dst, mapX, mapY, InterpolationFlags.Linear, BorderTypes.Replicate);
            var result = new float[n];
            unsafe
            {
                float* p = (float*)dst.DataPointer;
                for (int i = 0; i < n; i++)
                    result[i] = p[i];
            }
            return result;
        }

        static Mat FloatMat(float[] data, int h, int w)
        {
            var mat = new Mat(h, w, MatType.CV_32FC1);
            unsafe
            {
                float* dst = (float*)mat.DataPointer;
                int step = (int)(mat.Step() / sizeof(float));
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                        dst[y * step + x] = data[y * w + x];
                }
            }
            return mat;
        }

        static void CopyMatTo(Mat mat, float[] dst, int offset)
        {
            unsafe
            {
                float* p = (float*)mat.DataPointer;
                int step = (int)(mat.Step() / sizeof(float));
                int h = mat.Rows;
                int w = mat.Cols;
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                        dst[offset + y * w + x] = p[y * step + x];
                }
            }
        }

        static void SplitMaps(float[] maps, int hw, out float[] center, out float[] start, out float[] end)
        {
            center = new float[hw];
            start = new float[hw];
            end = new float[hw];
            Array.Copy(maps, 0, center, 0, hw);
            Array.Copy(maps, hw, start, 0, hw);
            Array.Copy(maps, hw * 2, end, 0, hw);
        }

        static void ClipCurve(float[,] curve, int w, int h)
        {
            int n = curve.GetLength(0);
            for (int i = 0; i < n; i++)
            {
                curve[i, 0] = Math.Clamp(curve[i, 0], 0, w - 1);
                curve[i, 1] = Math.Clamp(curve[i, 1], 0, h - 1);
            }
        }

        static Point2f Unit(float x, float y)
        {
            float len = Hypot(x, y);
            if (len < 1e-6f)
                return new Point2f(1, 0);
            return new Point2f(x / len, y / len);
        }

        static Point2f Unit(Point2f v) => Unit(v.X, v.Y);

        static Point2f Rotate(Point2f vector, float angleDeg)
        {
            float rad = angleDeg * MathF.PI / 180f;
            float c = MathF.Cos(rad);
            float s = MathF.Sin(rad);
            return new Point2f(c * vector.X - s * vector.Y, s * vector.X + c * vector.Y);
        }

        static float Percentile(float[] values, float percentile)
        {
            if (values.Length == 0)
                return 0;
            var copy = (float[])values.Clone();
            Array.Sort(copy);
            float pos = (percentile / 100f) * (copy.Length - 1);
            int lo = (int)Math.Floor(pos);
            int hi = Math.Min(copy.Length - 1, lo + 1);
            float t = pos - lo;
            return copy[lo] * (1 - t) + copy[hi] * t;
        }

        static float Hypot(float x, float y) => MathF.Sqrt(x * x + y * y);

        struct Quality
        {
            public bool Qualified;
            public float Score;
            public float CurveLengthRatio;
            public float StartScore;
            public float EndScore;
            public string Reason;

            public static Quality Failed(string reason = "") => new Quality
            {
                Qualified = false,
                Score = -1e9f,
                Reason = reason ?? ""
            };
        }
    }
}
