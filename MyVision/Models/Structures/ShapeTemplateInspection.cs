using HalconDotNet;
using Prism.Mvvm;
using System;
using System.Collections.Generic;

namespace MyVision.Models.Structures
{
    // 保留类型和 JSON 属性名，以兼容已经保存的新模式配置。
    public class ShapeInspectionSettings : BindableBase
    {
        private int blackThreshold = 60, blackFrameTolerance = 12;
        public int BlackThreshold { get => blackThreshold; set => SetProperty(ref blackThreshold, Math.Clamp(value, 0, 254)); }
        public int BlackFrameTolerance { get => blackFrameTolerance; set => SetProperty(ref blackFrameTolerance, Math.Clamp(value, 0, 100)); }
    }

    public static class ShapeTemplateInspection
    {
        // 无缓存入口供一次性调用；两种模式仍共用相同的差分和筛选流程。
        public static HObject Run(HObject template, HObject image, int polarity, int grayDiff,
            double minArea, double noiseRadius, ShapeInspectionSettings blackFrame = null)
        {
            using var cache = new TemplateCache();
            return cache.Run(template, image, polarity, grayDiff, minArea, noiseRadius, blackFrame, template);
        }

        /// <summary>
        /// 每个差分区域持有一份缓存。templateIdentity 必须代表不可变的模板原图，
        /// 更换/修改原图时应更换 identity 或调用 Clear。裁剪位置、尺寸、两张图的
        /// 有效域和黑框参数改变时自动重建；灰度差、面积、去噪及极性实时生效。
        /// </summary>
        public sealed class TemplateCache : IDisposable
        {
            readonly object sync = new object();
            PreparedTemplate prepared;
            object identity;
            int row, column;
            bool disposed;

            public HObject Run(HObject template, HObject image, int polarity, int grayDiff,
                double minArea, double noiseRadius, ShapeInspectionSettings blackFrame,
                object templateIdentity, int rowOffset = 0, int columnOffset = 0)
            {
                lock (sync)
                {
                    if (disposed) throw new ObjectDisposedException(nameof(TemplateCache));
                    if (templateIdentity == null) throw new ArgumentNullException(nameof(templateIdentity));
                    int threshold = blackFrame?.BlackThreshold ?? -1;
                    int tolerance = blackFrame?.BlackFrameTolerance ?? 0;
                    HOperatorSet.GetImageSize(template, out HTuple tw, out HTuple th);
                    HOperatorSet.GetImageSize(image, out HTuple iw, out HTuple ih);
                    HObject resized = null, gray = null, domain0 = null, domain1 = null;
                    try
                    {
                        HObject source = image;
                        if (tw.I != iw.I || th.I != ih.I)
                        {
                            HOperatorSet.ZoomImageSize(image, out resized, tw, th, "bilinear");
                            source = resized;
                        }
                        gray = ToGray(source);
                        HOperatorSet.GetDomain(template, out domain0);
                        HOperatorSet.GetDomain(gray, out domain1);
                        if (prepared == null || !ReferenceEquals(identity, templateIdentity)
                            || row != rowOffset || column != columnOffset
                            || !prepared.Matches(tw.I, th.I, domain0, domain1, threshold, tolerance))
                        {
                            // 单项缓存：重建前释放旧大图，避免参数调整时内存翻倍。
                            ClearCore();
                            prepared = new PreparedTemplate(template, domain0, domain1,
                                tw.I, th.I, threshold, tolerance);
                            identity = templateIdentity;
                            row = rowOffset;
                            column = columnOffset;
                        }
                        return Detect(prepared, gray, polarity, grayDiff, minArea, noiseRadius);
                    }
                    finally
                    {
                        domain1?.Dispose();
                        domain0?.Dispose();
                        gray?.Dispose();
                        resized?.Dispose();
                    }
                }
            }

            public void Clear()
            {
                lock (sync) ClearCore();
            }

            void ClearCore()
            {
                prepared?.Dispose();
                prepared = null;
                identity = null;
            }

            public void Dispose()
            {
                lock (sync)
                {
                    ClearCore();
                    disposed = true;
                }
            }
        }

        sealed class PreparedTemplate : IDisposable
        {
            readonly List<HObject> owned = new List<HObject>();
            readonly int width, height;
            readonly HObject templateDomain, imageDomain;
            public readonly int BlackThreshold, Tolerance;
            public HObject Frame { get; private set; }
            public HObject AllowedFrame { get; private set; }
            public HObject FrameZone { get; private set; }
            public HObject NormalizedTemplate { get; private set; }
            public MeanMask ImageMask { get; private set; }

            HObject Keep(HObject obj) { owned.Add(obj); return obj; }

            public PreparedTemplate(HObject template, HObject domain0, HObject domain1,
                int width, int height, int blackThreshold, int tolerance)
            {
                this.width = width;
                this.height = height;
                BlackThreshold = blackThreshold;
                Tolerance = tolerance;
                try
                {
                    HOperatorSet.CopyObj(domain0, out templateDomain, 1, -1); Keep(templateDomain);
                    HOperatorSet.CopyObj(domain1, out imageDomain, 1, -1); Keep(imageDomain);
                    using HObject gray = ToGray(template);
                    if (blackThreshold >= 0)
                    {
                        HOperatorSet.Threshold(gray, out HObject black, 0, blackThreshold);
                        using (black)
                        {
                            HOperatorSet.Connection(black, out HObject components);
                            using (components)
                            {
                                HOperatorSet.SelectShape(components, out HObject frames, "area", "and", 500, 1e15);
                                using (frames)
                                {
                                    HOperatorSet.CountObj(frames, out HTuple count);
                                    if (count.I > 0)
                                    {
                                        HOperatorSet.Union1(frames, out HObject frame);
                                        Frame = Keep(frame);
                                        int zoneRadius = Math.Max(25, tolerance + 2);
                                        HOperatorSet.DilationRectangle1(frame, out HObject expanded,
                                            2 * zoneRadius + 1, 2 * zoneRadius + 1);
                                        using (expanded)
                                        {
                                            HOperatorSet.Intersection(domain0, domain1, out HObject valid);
                                            using (valid)
                                            {
                                                HOperatorSet.Intersection(expanded, valid, out HObject zone);
                                                FrameZone = Keep(zone);
                                            }
                                        }
                                        HOperatorSet.DilationRectangle1(frame, out HObject allowed,
                                            2 * tolerance + 1, 2 * tolerance + 1);
                                        AllowedFrame = Keep(allowed);
                                    }
                                }
                            }
                        }
                    }

                    HObject mean;
                    if (FrameZone == null)
                        HOperatorSet.MeanImage(gray, out mean, 361, 361);
                    else
                    {
                        ImageMask = new MeanMask(gray, domain1, FrameZone);
                        if (EqualRegions(domain0, domain1))
                            mean = MeanWithoutFrame(gray, ImageMask);
                        else
                        {
                            using var templateMask = new MeanMask(gray, domain0, FrameZone);
                            mean = MeanWithoutFrame(gray, templateMask);
                        }
                    }
                    using (mean)
                    {
                        HOperatorSet.SubImage(gray, mean, out HObject normalized, 1, 128);
                        NormalizedTemplate = Keep(normalized);
                    }
                }
                catch { Dispose(); throw; }
            }

            public bool Matches(int w, int h, HObject domain0, HObject domain1, int threshold, int tolerance)
                => width == w && height == h && BlackThreshold == threshold && Tolerance == tolerance
                    && EqualRegions(templateDomain, domain0) && EqualRegions(imageDomain, domain1);

            public void Dispose()
            {
                ImageMask?.Dispose();
                ImageMask = null;
                foreach (HObject obj in owned) obj.Dispose();
                owned.Clear();
            }
        }

        static bool EqualRegions(HObject a, HObject b)
        {
            HOperatorSet.TestEqualRegion(a, b, out HTuple equal);
            return equal.I != 0;
        }

        static HObject ToGray(HObject image)
        {
            HOperatorSet.CountChannels(image, out HTuple channels);
            HObject gray;
            // 本流程所有算子都返回新对象，不修改输入像素，单通道无需深拷贝。
            if (channels.I == 1) HOperatorSet.CopyObj(image, out gray, 1, -1);
            else HOperatorSet.Rgb1ToGray(image, out gray);
            return gray;
        }

        static HObject Detect(PreparedTemplate template, HObject gray, int polarity,
            int grayDiff, double minArea, double noiseRadius)
        {
            var owned = new List<HObject>();
            HObject Keep(HObject obj) { owned.Add(obj); return obj; }
            try
            {
                HObject frameZone = template.FrameZone, frameCandidates = null;
                if (frameZone != null)
                {
                    HOperatorSet.Threshold(gray, out HObject black, 0, template.BlackThreshold); Keep(black);
                    HObject added = null, missing = null, changes;
                    // 暗极性只需要增黑，亮极性只需要缺黑，跳过不使用的几何分支。
                    if (polarity != 1)
                    {
                        HOperatorSet.Difference(black, template.AllowedFrame, out added); Keep(added);
                    }
                    if (polarity != 0)
                    {
                        HOperatorSet.DilationRectangle1(black, out HObject allowed,
                            2 * template.Tolerance + 1, 2 * template.Tolerance + 1); Keep(allowed);
                        HOperatorSet.Difference(template.Frame, allowed, out missing); Keep(missing);
                    }
                    if (polarity == 0) changes = added;
                    else if (polarity == 1) changes = missing;
                    else { HOperatorSet.Union2(added, missing, out changes); Keep(changes); }
                    HOperatorSet.Intersection(changes, frameZone, out frameCandidates); Keep(frameCandidates);
                }

                HObject mean;
                if (template.ImageMask == null) HOperatorSet.MeanImage(gray, out mean, 361, 361);
                else mean = MeanWithoutFrame(gray, template.ImageMask);
                Keep(mean);
                HOperatorSet.SubImage(gray, mean, out HObject sub, 1, 128); Keep(sub);
                HObject diff;
                if (polarity == 0) HOperatorSet.SubImage(template.NormalizedTemplate, sub, out diff, 1, 128);
                else if (polarity == 1) HOperatorSet.SubImage(sub, template.NormalizedTemplate, out diff, 1, 128);
                else HOperatorSet.AbsDiffImage(template.NormalizedTemplate, sub, out diff, 1);
                Keep(diff);
                double threshold = polarity == 2
                    ? Math.Max(1, grayDiff > 128 ? grayDiff - 128 : grayDiff)
                    : grayDiff > 128 ? grayDiff : 128 + Math.Max(1, grayDiff);
                HOperatorSet.Threshold(diff, out HObject candidates, threshold, 255); Keep(candidates);
                if (frameZone != null)
                {
                    HOperatorSet.Difference(candidates, frameZone, out HObject outside); Keep(outside);
                    candidates = outside;
                }
                HObject normal = Keep(Filter(candidates, noiseRadius, minArea, frameZone, false));
                if (frameCandidates == null)
                {
                    HOperatorSet.CopyObj(normal, out HObject result, 1, -1);
                    return result;
                }
                HObject border = Keep(Filter(frameCandidates, noiseRadius, minArea, frameZone, true));
                HOperatorSet.ConcatObj(normal, border, out HObject combined);
                return combined;
            }
            finally { foreach (HObject obj in owned) obj.Dispose(); }
        }

        sealed class MeanMask : IDisposable
        {
            public HObject Weights { get; }
            public HObject Denominator { get; }
            public HObject PatchDomain { get; }

            public MeanMask(HObject referenceImage, HObject domain, HObject frameZone)
            {
                var built = new List<HObject>();
                try
                {
                    HOperatorSet.GetImageSize(referenceImage, out HTuple width, out HTuple height);
                    HOperatorSet.Difference(domain, frameZone, out HObject samples); built.Add(samples);
                    HOperatorSet.GenImageConst(out HObject zero, "real", width, height); built.Add(zero);
                    HOperatorSet.PaintRegion(samples, zero, out HObject weights, 1, "fill"); built.Add(weights);
                    HOperatorSet.MeanImage(weights, out HObject meanWeight, 361, 361); built.Add(meanWeight);
                    HOperatorSet.ScaleImage(meanWeight, out HObject denominator, 1, 1e-6); built.Add(denominator);
                    HOperatorSet.DilationRectangle1(frameZone, out HObject influence, 361, 361); built.Add(influence);
                    HOperatorSet.Intersection(influence, domain, out HObject patchDomain); built.Add(patchDomain);
                    Weights = weights;
                    Denominator = denominator;
                    PatchDomain = patchDomain;
                    built.Remove(weights);
                    built.Remove(denominator);
                    built.Remove(patchDomain);
                }
                finally { foreach (HObject obj in built) obj.Dispose(); }
            }

            public void Dispose()
            {
                Weights?.Dispose();
                Denominator?.Dispose();
                PatchDomain?.Dispose();
            }
        }

        static HObject MeanWithoutFrame(HObject gray, MeanMask mask)
        {
            HOperatorSet.ConvertImageType(gray, out HObject real, "real");
            HObject weighted;
            using (real)
            {
                HOperatorSet.FullDomain(real, out HObject full);
                using (full) HOperatorSet.MultImage(full, mask.Weights, out weighted, 1, 0);
            }
            HObject meanSum;
            using (weighted) HOperatorSet.MeanImage(weighted, out meanSum, 361, 361);
            HObject background;
            using (meanSum)
            {
                // 只有黑框影响区会被写回背景图，区外无需做浮点除法及类型转换。
                // 在均值计算之后缩小域，保持原窗口的完整邻域及数值结果。
                HOperatorSet.ReduceDomain(meanSum, mask.PatchDomain, out HObject patchMean);
                using (patchMean) HOperatorSet.DivImage(patchMean, mask.Denominator, out background, 1, 0);
            }
            HObject corrected;
            using (background) HOperatorSet.ConvertImageType(background, out corrected, "byte");
            using (corrected)
            {
                // 保留远处原均值算子的逐像素结果，避免改变阈值附近的判定。
                HOperatorSet.MeanImage(gray, out HObject original, 361, 361);
                using (original)
                {
                    HOperatorSet.ReduceDomain(corrected, mask.PatchDomain, out HObject patch);
                    using (patch)
                    {
                        HOperatorSet.PaintGray(patch, original, out HObject result);
                        return result;
                    }
                }
            }
        }

        static HObject Filter(HObject candidates, double noiseRadius, double minArea, HObject zone, bool inZone)
        {
            HObject closed = null, opened = null, clipped = null, connected = null;
            try
            {
                HOperatorSet.ClosingCircle(candidates, out closed, 2);
                if (noiseRadius > 0) HOperatorSet.OpeningCircle(closed, out opened, noiseRadius);
                else HOperatorSet.CopyObj(closed, out opened, 1, -1);
                if (zone == null) HOperatorSet.CopyObj(opened, out clipped, 1, -1);
                else if (inZone) HOperatorSet.Intersection(opened, zone, out clipped);
                // 形态学操作可能重新跨过边界，因此此处裁剪不能因前面裁剪过而省略。
                else HOperatorSet.Difference(opened, zone, out clipped);
                HOperatorSet.Connection(clipped, out connected);
                HOperatorSet.SelectShape(connected, out HObject selected, "area", "and", minArea > 0 ? minArea : 1, 9999999);
                return selected;
            }
            finally { closed?.Dispose(); opened?.Dispose(); clipped?.Dispose(); connected?.Dispose(); }
        }
    }
}
