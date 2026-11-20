using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OnnxLibary
{
    public static class OnnxHelper
    {
        /// <summary>
        /// 从模型的自定义元数据中提取类别标签。
        /// 将标签字符串解析为数组，例如["person", "car", "cat"]。
        /// </summary>
        /// <param name="labels"></param>
        /// <returns></returns>
        public static string[] SplitLabels(string labels)
        {
            string temp1 = labels.Replace("{", "").Replace("}", "");
            string[] tempArray = temp1.Split(',');
            string[] reArray = new string[tempArray.Length];
            for (int i = 0; i < tempArray.Length; i++)
            {
                int SpStart = tempArray[i].IndexOf(':') + 3;
                int SpEnd = tempArray[i].Length - 1;
                reArray[i] = tempArray[i].Substring(SpStart, SpEnd - SpStart);
            }
            return reArray;
        }

        /// <summary>
        /// 非极大值抑制 (NMS)
        /// </summary>
        /// <param name="items">初筛后的目标列表</param>
        /// <param name="iouThreshold">交并比阈值，通常设为 0.45 - 0.65</param>
        /// <returns>去重后的目标列表</returns>
        public static List<OnnxResult> DoNMS(List<OnnxResult> items, float iouThreshold, float iofThreshold = 0.8f)
        {
            if (items.Count == 0) return items;

            int[] indices = new int[items.Count];
            for (int i = 0; i < items.Count; i++) indices[i] = i;

            Array.Sort(indices, (a, b) => items[b].basic.Confidence.CompareTo(items[a].basic.Confidence));

            List<OnnxResult> result = new List<OnnxResult>();
            bool[] isSuppressed = new bool[items.Count];

            for (int i = 0; i < indices.Length; i++)
            {
                int idxA = indices[i];
                if (isSuppressed[idxA]) continue;

                OnnxResult boxA = items[idxA];
                result.Add(boxA);

                for (int j = i + 1; j < indices.Length; j++)
                {
                    int idxB = indices[j];
                    if (isSuppressed[idxB]) continue;

                    if (boxA.basic.Label != items[idxB].basic.Label) continue;

                    // --- 修改部分：同时考虑 IoU 和 IoF ---

                    // 1. 获取交集面积
                    float interArea = GetIntersectionArea(boxA, items[idxB]);
                    if (interArea <= 0) continue;

                    // 2. 计算 IoU
                    float iou = CalculateIoUWithInter(boxA, items[idxB], interArea);

                    // 3. 计算 IoF (交集占小框面积的比例)
                    float iof = CalculateIoF(boxA, items[idxB], interArea);

                    // 只要满足 IoU 阈值 OR IoF 阈值，就进行抑制
                    // 工业逻辑：如果小框被大框包围(IoF高)，即使IoU低也要剔除
                    if (iou > iouThreshold || iof > iofThreshold)
                    {
                        isSuppressed[idxB] = true;
                    }
                }
            }
            return result;
        }

        private static float GetIntersectionArea(OnnxResult a, OnnxResult b)
        {
            float x1 = Math.Max(a.basic.X1, b.basic.X1);
            float y1 = Math.Max(a.basic.Y1, b.basic.Y1);
            float x2 = Math.Min(a.basic.X2, b.basic.X2);
            float y2 = Math.Min(a.basic.Y2, b.basic.Y2);

            float w = Math.Max(0, x2 - x1);
            float h = Math.Max(0, y2 - y1);
            return w * h;
        }

        private static float CalculateIoUWithInter(OnnxResult a, OnnxResult b, float interArea)
        {
            float areaA = (a.basic.X2 - a.basic.X1) * (a.basic.Y2 - a.basic.Y1);
            float areaB = (b.basic.X2 - b.basic.X1) * (b.basic.Y2 - b.basic.Y1);
            float unionArea = areaA + areaB - interArea;
            return interArea / unionArea;
        }

        private static float CalculateIoF(OnnxResult a, OnnxResult b, float interArea)
        {
            float areaA = (a.basic.X2 - a.basic.X1) * (a.basic.Y2 - a.basic.Y1);
            float areaB = (b.basic.X2 - b.basic.X1) * (b.basic.Y2 - b.basic.Y1);

            // IoF 的分母是两个框中较小的那个面积
            float minArea = Math.Min(areaA, areaB);
            return interArea / minArea;
        }

        /// <summary>
        /// 与输入 letterbox 一致：等比缩放后贴左上角。
        /// </summary>
        public static (double scale, int scaledW, int scaledH) GetLetterboxParams(
            int srcW, int srcH, int tensorW, int tensorH)
        {
            if (srcW <= 0 || srcH <= 0 || tensorW <= 0 || tensorH <= 0)
                return (1.0, Math.Max(srcW, 1), Math.Max(srcH, 1));

            if (tensorW == srcW && tensorH == srcH)
                return (1.0, srcW, srcH);

            int scaledW = tensorW;
            int scaledH = tensorH;

            if ((double)srcW / tensorW > (double)srcH / tensorH)
                scaledH = (int)(srcH * (double)tensorW / srcW);
            else
                scaledW = (int)(srcW * (double)tensorH / srcH);

            double scale = (double)scaledW / srcW;
            return (scale, scaledW, scaledH);
        }

        /// <summary>
        /// 从推理结果中取异常热力图：只认 anomaly_map；排除 pred_mask/pred_label/pred_score。
        /// 若误拿到接近 0/1 的二值图，会再尝试其它连续热力图（避免阈值 0.99 出整图大块、1 全 OK）。
        /// </summary>
        public static DenseTensor<float>? ExtractAnomalyMap(IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results)
        {
            DenseTensor<float>? byName = null;
            DenseTensor<float>? bestContinuous = null;
            DenseTensor<float>? bestAny = null;
            double bestContVar = -1;
            int bestAnyArea = -1;

            foreach (var result in results)
            {
                var tensor = result.AsTensor<float>();
                if (tensor == null)
                    continue;
                if (tensor.Dimensions.Length != 4 && tensor.Dimensions.Length != 3)
                    continue;

                var name = result.Name ?? "";
                if (name.Contains("mask", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("label", StringComparison.OrdinalIgnoreCase)
                    || (name.Contains("score", StringComparison.OrdinalIgnoreCase)
                        && !name.Contains("map", StringComparison.OrdinalIgnoreCase)))
                    continue;

                var dense = ToDenseTensor(tensor);
                if (!TryGetHeatmapSize(dense, out int h, out int w, out ReadOnlySpan<float> scores))
                    continue;

                int area = h * w;
                if (area < 4)
                    continue;

                if (name.Contains("anomaly_map", StringComparison.OrdinalIgnoreCase))
                {
                    byName = dense;
                    // 名字命中仍可能被导出成近二值，继续扫一遍找更连续的，但不 break
                }

                double mean = 0;
                for (int i = 0; i < area; i++)
                    mean += scores[i];
                mean /= area;

                double var = 0;
                int midCount = 0;
                for (int i = 0; i < area; i++)
                {
                    float v = scores[i];
                    double d = v - mean;
                    var += d * d;
                    if (v > 0.05f && v < 0.95f)
                        midCount++;
                }
                var /= area;
                bool nearlyBinary = midCount < Math.Max(1, area / 100);

                if (area >= bestAnyArea)
                {
                    bestAnyArea = area;
                    bestAny = dense;
                }

                if (!nearlyBinary && var >= bestContVar)
                {
                    bestContVar = var;
                    bestContinuous = dense;
                }
            }

            // 优先：名字是 anomaly_map。不要因为接近 0/1 就丢掉，否则会误用别的特征图。
            if (byName != null)
                return byName;
            if (bestContinuous != null)
                return bestContinuous;
            return bestAny;
        }

        static bool IsNearlyBinaryMap(DenseTensor<float> heatmap)
        {
            if (!TryGetHeatmapSize(heatmap, out int h, out int w, out ReadOnlySpan<float> scores))
                return false;
            int area = h * w;
            int mid = 0;
            for (int i = 0; i < area; i++)
            {
                float v = scores[i];
                if (v > 0.05f && v < 0.95f)
                    mid++;
            }
            return mid < Math.Max(1, area / 100);
        }

        /// <summary>
        /// 将热力图对齐到模型输入尺寸。
        /// </summary>
        public static DenseTensor<float> AlignHeatmapToTensorSize(
            DenseTensor<float> heatmap,
            int tensorW,
            int tensorH)
        {
            if (tensorW <= 0 || tensorH <= 0)
                return heatmap;
            if (!TryGetHeatmapSize(heatmap, out int h, out int w, out ReadOnlySpan<float> scores))
                return heatmap;
            if (h == tensorH && w == tensorW)
                return heatmap;

            using var src = new Mat(h, w, MatType.CV_32FC1);
            unsafe
            {
                float* dst = (float*)src.DataPointer;
                for (int i = 0; i < h * w; i++)
                    dst[i] = scores[i];
            }

            using var resized = new Mat();
            Cv2.Resize(src, resized, new Size(tensorW, tensorH), 0, 0, InterpolationFlags.Linear);

            var buffer = new float[tensorW * tensorH];
            unsafe
            {
                float* p = (float*)resized.DataPointer;
                for (int i = 0; i < buffer.Length; i++)
                    buffer[i] = p[i];
            }

            return new DenseTensor<float>(buffer, new[] { 1, 1, tensorH, tensorW });
        }

        /// <summary>
        /// 热力图还原到输入图尺寸（与 HObjectToDenseTensor 的 letterbox 互逆）：
        /// 1) 采样到模型入口 tensorW×tensorH
        /// 2) 裁掉左上角有效区外的灰边 padding（否则整块正方形 padding 会被当成异常）
        /// 3) 再采样到输入图 sourceW×sourceH
        /// 二值化在采样完成后由 BuildAnomalySegmentResult 完成。
        /// </summary>
        public static DenseTensor<float> MapLetterboxHeatmapToSource(
            DenseTensor<float> heatmap,
            int sourceW,
            int sourceH,
            int tensorW,
            int tensorH)
        {
            if (sourceW <= 0 || sourceH <= 0)
                return heatmap;

            int tw = tensorW > 0 ? tensorW : sourceW;
            int th = tensorH > 0 ? tensorH : sourceH;

            // 1) 采样回模型入口大小
            var atTensor = AlignHeatmapToTensorSize(heatmap, tw, th);
            if (!TryGetHeatmapSize(atTensor, out int h, out int w, out ReadOnlySpan<float> scores))
                return heatmap;

            // 2) 裁掉 letterbox padding，只保留与原图对应的有效区
            var (_, scaledW, scaledH) = GetLetterboxParams(sourceW, sourceH, tw, th);
            scaledW = Math.Clamp(scaledW, 1, w);
            scaledH = Math.Clamp(scaledH, 1, h);

            using var src = new Mat(h, w, MatType.CV_32FC1);
            unsafe
            {
                float* p = (float*)src.DataPointer;
                for (int i = 0; i < h * w; i++)
                    p[i] = scores[i];
            }

            using var valid = new Mat(src, new Rect(0, 0, scaledW, scaledH));

            // 3) 再采样回输入图片大小
            using var resized = new Mat();
            if (scaledW == sourceW && scaledH == sourceH)
                valid.CopyTo(resized);
            else
                Cv2.Resize(valid, resized, new Size(sourceW, sourceH), 0, 0, InterpolationFlags.Linear);

            var buffer = new float[sourceW * sourceH];
            unsafe
            {
                float* p = (float*)resized.DataPointer;
                for (int i = 0; i < buffer.Length; i++)
                    buffer[i] = p[i];
            }

            return new DenseTensor<float>(buffer, new[] { 1, 1, sourceH, sourceW });
        }

        /// <summary>
        /// 图内若已把热力图 Resize 回输入尺寸则原样返回；仅当 H/W 不一致时线性采样。
        /// 不要做 letterbox 裁边，否则会把已经对齐的 map 再裁错。
        /// </summary>
        public static DenseTensor<float> MapHeatmapToSourceIfNeeded(
            DenseTensor<float> heatmap,
            int sourceW,
            int sourceH)
        {
            return MapStretchHeatmapToSource(heatmap, sourceW, sourceH);
        }

        /// <summary>
        /// 与直接拉伸预处理互逆：把热力图线性缩放到原图尺寸（对齐 Python cv2.resize）。
        /// </summary>
        public static DenseTensor<float> MapStretchHeatmapToSource(
            DenseTensor<float> heatmap,
            int sourceW,
            int sourceH)
        {
            if (sourceW <= 0 || sourceH <= 0)
                return heatmap;
            if (!TryGetHeatmapSize(heatmap, out int h, out int w, out ReadOnlySpan<float> scores))
                return heatmap;
            if (h == sourceH && w == sourceW)
                return heatmap;

            using var src = new Mat(h, w, MatType.CV_32FC1);
            unsafe
            {
                float* p = (float*)src.DataPointer;
                for (int i = 0; i < h * w; i++)
                    p[i] = scores[i];
            }

            using var resized = new Mat();
            Cv2.Resize(src, resized, new Size(sourceW, sourceH), 0, 0, InterpolationFlags.Linear);

            var buffer = new float[sourceW * sourceH];
            unsafe
            {
                float* p = (float*)resized.DataPointer;
                for (int i = 0; i < buffer.Length; i++)
                    buffer[i] = p[i];
            }

            return new DenseTensor<float>(buffer, new[] { 1, 1, sourceH, sourceW });
        }

        /// <summary>
        /// 热力图已在目标图尺寸上：阈值分割 → 8 连通域 → 每个异常区域一条 seg 风格结果（bbox+mask）。
        /// scoreRois 坐标与热力图同坐标系（工作区域裁切图）。
        /// </summary>
        public static List<OnnxResult> BuildAnomalySegmentResult(
            DenseTensor<float> heatmap,
            float scoreThreshold,
            int label = 0)
        {
            return BuildAnomalySegmentResult(heatmap, scoreThreshold, null, label);
        }

        public static List<OnnxResult> BuildAnomalySegmentResult(
            DenseTensor<float> heatmap,
            float scoreThreshold,
            IReadOnlyList<AnomalyThresholdRoi>? scoreRois,
            int label = 0)
        {
            if (!TryGetHeatmapSize(heatmap, out int h, out int w, out ReadOnlySpan<float> scores))
                return new List<OnnxResult>();

            var rois = BuildSourceRoiRects(scoreRois, w, h);

            int hw = h * w;
            using Mat binary = new Mat(h, w, MatType.CV_8UC1);
            // 阈值未设（默认 0）时与 Python 可视化一致：Otsu，避免整图被标成 NG
            if (rois.Count == 0 && scoreThreshold <= 0f)
            {
                FillOtsuMask(binary, scores, h, w);
            }
            else unsafe
            {
                byte* maskPtr = (byte*)binary.DataPointer;
                if (rois.Count == 0)
                {
                    for (int i = 0; i < hw; i++)
                        maskPtr[i] = scores[i] > scoreThreshold ? (byte)255 : (byte)0;
                }
                else
                {
                    for (int y = 0; y < h; y++)
                    {
                        int row = y * w;
                        for (int x = 0; x < w; x++)
                        {
                            float thr = scoreThreshold;
                            for (int r = 0; r < rois.Count; r++)
                            {
                                var roi = rois[r];
                                if (x >= roi.X1 && x <= roi.X2 && y >= roi.Y1 && y <= roi.Y2)
                                {
                                    thr = roi.Score;
                                    break;
                                }
                            }
                            maskPtr[row + x] = scores[row + x] > thr ? (byte)255 : (byte)0;
                        }
                    }
                }
            }

            using Mat labels = new Mat();
            using Mat stats = new Mat();
            using Mat centroids = new Mat();
            int componentCount = Cv2.ConnectedComponentsWithStats(
                binary, labels, stats, centroids, PixelConnectivity.Connectivity8);

            var results = new List<OnnxResult>();
            for (int i = 1; i < componentCount; i++)
            {
                int left = stats.At<int>(i, (int)ConnectedComponentsTypes.Left);
                int top = stats.At<int>(i, (int)ConnectedComponentsTypes.Top);
                int width = stats.At<int>(i, (int)ConnectedComponentsTypes.Width);
                int height = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
                if (width <= 0 || height <= 0)
                    continue;

                var regionMask = new Mat(height, width, MatType.CV_8UC1, Scalar.All(0));
                float maxScore = 0f;
                for (int y = top; y < top + height; y++)
                {
                    for (int x = left; x < left + width; x++)
                    {
                        if (labels.At<int>(y, x) != i)
                            continue;

                        float score = scores[y * w + x];
                        regionMask.Set(y - top, x - left, (byte)255);
                        if (score > maxScore)
                            maxScore = score;
                    }
                }

                results.Add(new OnnxResult
                {
                    basic = new ResultDataBasic
                    {
                        X1 = left,
                        Y1 = top,
                        X2 = left + width,
                        Y2 = top + height,
                        Confidence = maxScore,
                        Label = label,
                    },
                    mask = regionMask,
                });
            }

            results.Sort((a, b) => b.basic.Confidence.CompareTo(a.basic.Confidence));
            return results;
        }

        /// <summary>
        /// 与 Python vis.normalize_map 相同：值在约 [-0.1, 1.5] 时只 clip 到 0~1，否则 min-max。
        /// </summary>
        public static DenseTensor<float> NormalizeHeatmapPython(DenseTensor<float> heatmap)
        {
            if (!TryGetHeatmapSize(heatmap, out int h, out int w, out ReadOnlySpan<float> scores))
                return heatmap;
            int hw = h * w;
            var dst = new float[hw];
            NormalizeAnomalyMapPython(scores, dst);
            return new DenseTensor<float>(dst, new[] { 1, 1, h, w });
        }

        public static void NormalizeAnomalyMapPython(ReadOnlySpan<float> src, Span<float> dst)
        {
            int n = src.Length;
            if (n == 0)
                return;
            float vmin = src[0];
            float vmax = src[0];
            for (int i = 1; i < n; i++)
            {
                float v = src[i];
                if (v < vmin) vmin = v;
                if (v > vmax) vmax = v;
            }
            if (vmax - vmin < 1e-8f)
            {
                dst.Slice(0, n).Clear();
                return;
            }
            if (vmax <= 1.5f && vmin >= -0.1f)
            {
                for (int i = 0; i < n; i++)
                    dst[i] = Math.Clamp(src[i], 0f, 1f);
                return;
            }
            float span = vmax - vmin;
            for (int i = 0; i < n; i++)
                dst[i] = (src[i] - vmin) / span;
        }

        /// <summary>
        /// 将 anomaly_map 转成 JET 伪彩 BGR。
        /// pythonNormalize 时对齐 vis.make_heatmap：先 normalize，再 INTER_LINEAR 到 dest，再 *255 截断。
        /// 必须先拷贝到托管数组：ORT 输出在 InferenceSession.Run 结束后会释放。
        /// </summary>
        public static Mat HeatmapToJetBgr(
            DenseTensor<float> heatmap,
            bool pythonNormalize = false,
            int destW = 0,
            int destH = 0)
        {
            if (heatmap == null)
                return new Mat();
            if (!TryGetHeatmapSize(heatmap, out int h, out int w, out _))
                return new Mat();
            if (h <= 0 || w <= 0)
                return new Mat();

            float[] data = heatmap.ToArray();
            int hw = h * w;
            if (data == null || data.Length < hw)
                return new Mat();

            var norm = new float[hw];
            if (pythonNormalize)
            {
                NormalizeAnomalyMapPython(data, norm);
            }
            else
            {
                float vmin = data[0];
                float vmax = data[0];
                for (int i = 1; i < hw; i++)
                {
                    float v = data[i];
                    if (v < vmin) vmin = v;
                    if (v > vmax) vmax = v;
                }
                float span = vmax - vmin;
                if (span < 1e-8f)
                    Array.Clear(norm, 0, hw);
                else
                {
                    for (int i = 0; i < hw; i++)
                        norm[i] = (data[i] - vmin) / span;
                }
            }

            int outH = h;
            int outW = w;
            float[] jetSrc = norm;
            if (destW > 0 && destH > 0 && (destW != w || destH != h))
            {
                using var src = new Mat(h, w, MatType.CV_32FC1);
                unsafe
                {
                    float* p = (float*)src.DataPointer;
                    for (int i = 0; i < hw; i++)
                        p[i] = norm[i];
                }
                using var resized = new Mat();
                Cv2.Resize(src, resized, new Size(destW, destH), 0, 0, InterpolationFlags.Linear);
                jetSrc = new float[destW * destH];
                unsafe
                {
                    float* p = (float*)resized.DataPointer;
                    for (int i = 0; i < jetSrc.Length; i++)
                        jetSrc[i] = p[i];
                }
                outH = destH;
                outW = destW;
            }

            int outHw = outH * outW;
            var pixels = new byte[outHw];
            for (int i = 0; i < outHw; i++)
            {
                float t = jetSrc[i];
                if (t < 0f) t = 0f;
                else if (t > 1f) t = 1f;
                // 对齐 numpy astype(uint8)：截断而不是四舍五入
                pixels[i] = (byte)(t * 255f);
            }

            using var u8 = new Mat(outH, outW, MatType.CV_8UC1);
            u8.SetArray(pixels);
            var jet = new Mat();
            Cv2.ApplyColorMap(u8, jet, ColormapTypes.Jet);
            return jet;
        }

        static List<(int X1, int Y1, int X2, int Y2, float Score)> BuildSourceRoiRects(
            IReadOnlyList<AnomalyThresholdRoi>? scoreRois,
            int mapW,
            int mapH)
        {
            var result = new List<(int X1, int Y1, int X2, int Y2, float Score)>();
            if (scoreRois == null || scoreRois.Count == 0 || mapW <= 0 || mapH <= 0)
                return result;

            foreach (var roi in scoreRois)
            {
                if (!roi.HasRegion || roi.Row1 == roi.Row2 || roi.Col1 == roi.Col2)
                    continue;

                int x1 = (int)Math.Floor(Math.Min(roi.Col1, roi.Col2));
                int y1 = (int)Math.Floor(Math.Min(roi.Row1, roi.Row2));
                int x2 = (int)Math.Ceiling(Math.Max(roi.Col1, roi.Col2));
                int y2 = (int)Math.Ceiling(Math.Max(roi.Row1, roi.Row2));

                x1 = Math.Clamp(x1, 0, mapW - 1);
                y1 = Math.Clamp(y1, 0, mapH - 1);
                x2 = Math.Clamp(x2, 0, mapW - 1);
                y2 = Math.Clamp(y2, 0, mapH - 1);
                if (x2 < x1 || y2 < y1)
                    continue;

                result.Add((x1, y1, x2, y2, roi.AnomalyScore));
            }

            return result;
        }

        static void FillOtsuMask(Mat binary, ReadOnlySpan<float> scores, int h, int w)
        {
            int hw = h * w;
            using var u8 = new Mat(h, w, MatType.CV_8UC1);
            unsafe
            {
                byte* dst = (byte*)u8.DataPointer;
                if (hw <= 0)
                    return;

                float vmin = scores[0];
                float vmax = scores[0];
                for (int i = 1; i < hw; i++)
                {
                    float v = scores[i];
                    if (v < vmin) vmin = v;
                    if (v > vmax) vmax = v;
                }

                if (vmax - vmin < 1e-8f)
                {
                    binary.SetTo(Scalar.All(0));
                    return;
                }

                bool alreadyUnit = vmax <= 1.5f && vmin >= -0.1f;
                for (int i = 0; i < hw; i++)
                {
                    float v = alreadyUnit ? Math.Clamp(scores[i], 0f, 1f) : (scores[i] - vmin) / (vmax - vmin);
                    dst[i] = (byte)Math.Clamp((int)(v * 255f), 0, 255);
                }
            }

            Cv2.Threshold(u8, binary, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
        }

        static bool TryGetHeatmapSize(
            DenseTensor<float> heatmap,
            out int h,
            out int w,
            out ReadOnlySpan<float> scores)
        {
            h = w = 0;
            scores = default;
            var dims = heatmap.Dimensions;
            if (dims.Length == 4)
            {
                h = dims[2];
                w = dims[3];
            }
            else if (dims.Length == 3)
            {
                h = dims[1];
                w = dims[2];
            }
            else
            {
                return false;
            }

            scores = heatmap.Buffer.Span;
            int hw = h * w;
            // NCHW：只用第 0 通道；长度不足时取末尾一块兜底
            if (scores.Length > hw)
                scores = scores.Slice(0, hw);
            else if (scores.Length < hw)
                scores = scores.Slice(Math.Max(0, scores.Length - hw), Math.Min(hw, scores.Length));
            return true;
        }


        /// <summary>
        /// 模型输入是 float16 时，把 float32 张量转成 Float16 再送入。
        /// </summary>
        public static NamedOnnxValue CreateInput(string name, DenseTensor<float> tensor, bool asFloat16)
        {
            if (!asFloat16)
                return NamedOnnxValue.CreateFromTensor(name, tensor);

            var src = tensor.Buffer.Span;
            var data = new Float16[src.Length];
            for (int i = 0; i < src.Length; i++)
                data[i] = (Float16)src[i];
            var f16 = new DenseTensor<Float16>(data, tensor.Dimensions.ToArray());
            return NamedOnnxValue.CreateFromTensor(name, f16);
        }

        /// <summary>
        /// ORT 结果可能是 float32 或 float16。AsTensor&lt;float&gt; 对 FP16 会返回 null。
        /// </summary>
        public static Tensor<float> AsFloatTensor(DisposableNamedOnnxValue value)
        {
            var f32 = value.AsTensor<float>();
            if (f32 != null)
                return f32;

            var f16 = value.AsTensor<Float16>();
            if (f16 != null)
                return ConvertToFloat32(f16, v => (float)v);

            throw new InvalidOperationException($"输出 {value.Name} 不是 float/float16 张量");
        }

        static DenseTensor<float> ConvertToFloat32<T>(Tensor<T> src, Func<T, float> convert)
        {
            var dims = src.Dimensions.ToArray();
            int len = 1;
            foreach (int d in dims)
                len *= d;
            var data = new float[len];
            if (src is DenseTensor<T> dense)
            {
                var span = dense.Buffer.Span;
                for (int i = 0; i < span.Length; i++)
                    data[i] = convert(span[i]);
            }
            else
            {
                int i = 0;
                foreach (var v in src)
                    data[i++] = convert(v);
            }
            return new DenseTensor<float>(data, dims);
        }

        public static DenseTensor<float> ToDenseTensor(Tensor<float> tensor)
        {
            var dims = tensor.Dimensions.ToArray();
            return new DenseTensor<float>(tensor.ToArray(), dims);
        }

        public static DenseTensor<float> CloneHeatmap(DenseTensor<float> heatmap)
        {
            var dims = heatmap.Dimensions.ToArray();
            return new DenseTensor<float>(heatmap.ToArray(), dims);
        }
    }
}
