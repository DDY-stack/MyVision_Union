using HalconDotNet;
using System;
using System.Collections.Generic;

namespace MyVision.Models.Structures
{
    // Frozen pre-cache implementation: correctness and timing reference only.
    public static class PreCacheInspection
    {
        // 两种模式共用老差分流程；仅新模式传入黑框设置。
        public static HObject Run(HObject template, HObject image, int polarity, int grayDiff,
            double minArea, double noiseRadius, ShapeInspectionSettings blackFrame = null)
        {
            var owned = new List<HObject>();
            HObject Keep(HObject obj) { owned.Add(obj); return obj; }
            try
            {
                HOperatorSet.GetImageSize(template, out HTuple tw, out HTuple th);
                HOperatorSet.GetImageSize(image, out HTuple iw, out HTuple ih);
                HObject source = image;
                if (tw.I != iw.I || th.I != ih.I)
                {
                    HOperatorSet.ZoomImageSize(image, out source, tw, th, "bilinear"); Keep(source);
                }
                HOperatorSet.CountChannels(template, out HTuple tc);
                HOperatorSet.CountChannels(source, out HTuple ic);
                HObject gray0, gray1;
                if (tc.I == 1) HOperatorSet.CopyImage(template, out gray0);
                else HOperatorSet.Rgb1ToGray(template, out gray0);
                Keep(gray0);
                if (ic.I == 1) HOperatorSet.CopyImage(source, out gray1);
                else HOperatorSet.Rgb1ToGray(source, out gray1);
                Keep(gray1);

                HObject frameZone = null, frameCandidates = null;
                HObject sharedDomain = null;
                if (blackFrame != null)
                {
                    HOperatorSet.GetDomain(gray0, out HObject domain0); Keep(domain0);
                    HOperatorSet.GetDomain(gray1, out HObject domain1); Keep(domain1);
                    HOperatorSet.Intersection(domain0, domain1, out HObject valid); Keep(valid);
                    // 模板与待检图通常来自相同大小的矩形裁剪，域完全相同时可以共用
                    // 黑框权重图。域不同时仍走原来的独立计算，避免改变检测结果。
                    HOperatorSet.TestEqualRegion(domain0, domain1, out HTuple domainsEqual);
                    if (domainsEqual.I != 0)
                        sharedDomain = domain0;
                    HOperatorSet.Threshold(gray0, out HObject black0, 0, blackFrame.BlackThreshold); Keep(black0);
                    HOperatorSet.Connection(black0, out HObject components); Keep(components);
                    HOperatorSet.SelectShape(components, out HObject frames, "area", "and", 500, 1e15); Keep(frames);
                    HOperatorSet.CountObj(frames, out HTuple frameCount);
                    if (frameCount.I > 0)
                    {
                        HOperatorSet.Union1(frames, out HObject frame); Keep(frame);
                        int tolerance = blackFrame.BlackFrameTolerance;
                        // 黑框附近统一交给几何通道，防止粗细变化再次被灰度差分报出。
                        int zoneRadius = Math.Max(25, tolerance + 2);
                        HOperatorSet.DilationRectangle1(frame, out HObject expanded, 2 * zoneRadius + 1, 2 * zoneRadius + 1); Keep(expanded);
                        HOperatorSet.Intersection(expanded, valid, out frameZone); Keep(frameZone);
                        HOperatorSet.Threshold(gray1, out HObject black1, 0, blackFrame.BlackThreshold); Keep(black1);
                        HOperatorSet.DilationRectangle1(frame, out HObject allowed0, 2 * tolerance + 1, 2 * tolerance + 1); Keep(allowed0);
                        HOperatorSet.DilationRectangle1(black1, out HObject allowed1, 2 * tolerance + 1, 2 * tolerance + 1); Keep(allowed1);
                        HOperatorSet.Difference(black1, allowed0, out HObject added); Keep(added);
                        HOperatorSet.Difference(frame, allowed1, out HObject missing); Keep(missing);
                        HObject changes;
                        if (polarity == 0) HOperatorSet.CopyObj(added, out changes, 1, -1);
                        else if (polarity == 1) HOperatorSet.CopyObj(missing, out changes, 1, -1);
                        else HOperatorSet.Union2(added, missing, out changes);
                        Keep(changes);
                        HOperatorSet.Intersection(changes, frameZone, out frameCandidates); Keep(frameCandidates);
                    }
                }

                HObject mean0, mean1;
                if (frameZone == null)
                {
                    HOperatorSet.MeanImage(gray0, out mean0, 361, 361); Keep(mean0);
                    HOperatorSet.MeanImage(gray1, out mean1, 361, 361); Keep(mean1);
                }
                else
                {
                    // 用同一个黑框掩膜计算背景，避免黑框粗细变化影响周围材料的均值。
                    if (sharedDomain != null)
                    {
                        using MeanMask mask = new MeanMask(gray0, sharedDomain, frameZone);
                        mean0 = Keep(MeanWithoutFrame(gray0, mask));
                        mean1 = Keep(MeanWithoutFrame(gray1, mask));
                    }
                    else
                    {
                        mean0 = Keep(MeanWithoutFrame(gray0, frameZone));
                        mean1 = Keep(MeanWithoutFrame(gray1, frameZone));
                    }
                }
                HOperatorSet.SubImage(gray0, mean0, out HObject sub0, 1, 128); Keep(sub0);
                HOperatorSet.SubImage(gray1, mean1, out HObject sub1, 1, 128); Keep(sub1);
                HObject diff;
                if (polarity == 0) HOperatorSet.SubImage(sub0, sub1, out diff, 1, 128);
                else if (polarity == 1) HOperatorSet.SubImage(sub1, sub0, out diff, 1, 128);
                else HOperatorSet.AbsDiffImage(sub0, sub1, out diff, 1);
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
                // 仍然使用老模式的闭运算、去噪和面积参数，两个区域分别过滤后合并。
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

        static HObject MeanWithoutFrame(HObject gray, HObject frameZone)
        {
            HOperatorSet.GetDomain(gray, out HObject domain);
            using (domain)
            using (MeanMask mask = new MeanMask(gray, domain, frameZone))
                return MeanWithoutFrame(gray, mask);
        }

        // 权重、权重均值及修补区域只依赖图像域和黑框区域。模板图与待检图
        // 的域相同时复用这一组结果，避免每帧重复创建多张全尺寸 real 图、重复
        // 一次 361x361 均值以及一次大矩形膨胀。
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
            var owned = new List<HObject>();
            HObject Keep(HObject obj) { owned.Add(obj); return obj; }
            try
            {
                HOperatorSet.ConvertImageType(gray, out HObject real, "real"); Keep(real);
                HOperatorSet.FullDomain(real, out HObject full); Keep(full);
                HOperatorSet.MultImage(full, mask.Weights, out HObject weighted, 1, 0); Keep(weighted);
                HOperatorSet.MeanImage(weighted, out HObject meanSum, 361, 361); Keep(meanSum);
                HOperatorSet.DivImage(meanSum, mask.Denominator, out HObject background, 1, 0); Keep(background);
                HOperatorSet.ConvertImageType(background, out HObject corrected, "byte"); Keep(corrected);
                // 只替换均值窗口会碰到黑框的部分，远处保留老算子的逐像素结果。
                HOperatorSet.MeanImage(gray, out HObject original, 361, 361); Keep(original);
                HOperatorSet.ReduceDomain(corrected, mask.PatchDomain, out HObject patch); Keep(patch);
                HOperatorSet.PaintGray(patch, original, out HObject result);
                return result;
            }
            finally { foreach (HObject obj in owned) obj.Dispose(); }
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
                else HOperatorSet.Difference(opened, zone, out clipped);
                HOperatorSet.Connection(clipped, out connected);
                HOperatorSet.SelectShape(connected, out HObject selected, "area", "and", minArea > 0 ? minArea : 1, 9999999);
                return selected;
            }
            finally { closed?.Dispose(); opened?.Dispose(); clipped?.Dispose(); connected?.Dispose(); }
        }
    }
}
