using HalconDotNet;
using System;

namespace Models.Structures
{
    /// <summary>
    /// 对齐模板附近动态提取实际产品，再通过区域相减检测缺失和多出。
    /// </summary>
    public static class TemplateDefectInspection
    {
        public static HObject ExtractActualRegion(HObject image, HObject alignedTemplate,
            string polarity, int meanSize, double offset, double searchMargin,
            bool autoPatch, double patchRatio)
        {
            HObject hull = null, expanded = null, domain = null, search = null;
            HObject reduced = null, mean = null, actual = null, samples = null, patch = null;
            try
            {
                HOperatorSet.ShapeTrans(alignedTemplate, out hull, "convex");
                if (searchMargin >= 0.5)
                    HOperatorSet.DilationCircle(hull, out expanded, searchMargin);
                else
                    HOperatorSet.CopyObj(hull, out expanded, 1, -1);
                HOperatorSet.GetDomain(image, out domain);
                HOperatorSet.Intersection(expanded, domain, out search);
                if (RegionArea(search) <= 0)
                {
                    HOperatorSet.GenEmptyRegion(out HObject empty);
                    return empty;
                }

                HOperatorSet.ReduceDomain(image, search, out reduced);
                int size = Math.Clamp(meanSize, 1, 501);
                HOperatorSet.MeanImage(reduced, out mean, size, size);
                string mode = polarity == "light" ? "light" : "dark";
                HOperatorSet.DynThreshold(reduced, mean, out actual, Math.Clamp(offset, 1, 255), mode);

                // 沿用原算法的众数比例补全，但仅采样已检出的笔画。
                // 字符完全或大面积消失时，不能把模板区内的背景补成产品。
                // 固定 Missing/Extra 灰度及旧的手动 PatchGray 不参与检测。
                if (autoPatch)
                {
                    HOperatorSet.Intersection(alignedTemplate, actual, out samples);
                    if (RegionArea(samples) > 0)
                    {
                        HOperatorSet.GrayHistoAbs(samples, image, 1, out HTuple histogram);
                        using (histogram)
                        {
                            double maximum = 0;
                            int center = 0;
                            for (int i = 0; i < histogram.Length; i++)
                            {
                                double count = histogram[i].D;
                                // 并列众数时，暗产品取较小值，亮产品取较大值。
                                if (count > maximum || (mode == "light" && count == maximum && count > 0))
                                {
                                    maximum = count;
                                    center = i;
                                }
                            }
                            if (maximum > 0)
                            {
                                double ratio = Math.Clamp(patchRatio, 0.01, 1);
                                double threshold = mode == "light" ? center * ratio : center / ratio;
                                threshold = Math.Clamp(threshold, 0, 255);
                                if (mode == "light")
                                    HOperatorSet.Threshold(reduced, out patch, threshold, 255);
                                else
                                    HOperatorSet.Threshold(reduced, out patch, 0, threshold);
                                HOperatorSet.Union2(actual, patch, out HObject combined);
                                actual.Dispose();
                                actual = combined;
                            }
                        }
                    }
                }

                HObject result = actual;
                actual = null;
                return result;
            }
            finally
            {
                patch?.Dispose();
                samples?.Dispose();
                actual?.Dispose();
                mean?.Dispose();
                reduced?.Dispose();
                search?.Dispose();
                domain?.Dispose();
                expanded?.Dispose();
                hull?.Dispose();
            }
        }

        public static void Inspect(HObject image, HObject alignedTemplate, string polarity,
            int meanSize, double offset, double searchMargin, bool autoPatch, double patchRatio,
            double edge, double minMissingArea, double minExtraArea,
            out HObject missing, out HObject extra, bool detectMissing = true, bool detectExtra = true)
        {
            missing = null;
            extra = null;
            HObject core = null, allowed = null, missingRaw = null, extraRaw = null;
            HObject filteredMissing = null, filteredExtra = null;
            HObject actual = null;
            try
            {
                if (detectMissing || detectExtra)
                    actual = ExtractActualRegion(image, alignedTemplate, polarity,
                        meanSize, offset, searchMargin, autoPatch, patchRatio);

                if (detectMissing)
                {
                    if (edge >= 0.5)
                        HOperatorSet.ErosionCircle(alignedTemplate, out core, edge);
                    else
                        HOperatorSet.CopyObj(alignedTemplate, out core, 1, -1);
                    HOperatorSet.Difference(core, actual, out missingRaw);
                    filteredMissing = FilterDefectArea(missingRaw, minMissingArea);
                }
                else
                    HOperatorSet.GenEmptyRegion(out filteredMissing);

                if (detectExtra)
                {
                    if (edge >= 0.5)
                        HOperatorSet.DilationCircle(alignedTemplate, out allowed, edge);
                    else
                        HOperatorSet.CopyObj(alignedTemplate, out allowed, 1, -1);
                    HOperatorSet.Difference(actual, allowed, out extraRaw);
                    filteredExtra = FilterDefectArea(extraRaw, minExtraArea);
                }
                else
                    HOperatorSet.GenEmptyRegion(out filteredExtra);

                missing = filteredMissing;
                extra = filteredExtra;
                filteredMissing = null;
                filteredExtra = null;
            }
            finally
            {
                filteredExtra?.Dispose();
                filteredMissing?.Dispose();
                extraRaw?.Dispose();
                missingRaw?.Dispose();
                allowed?.Dispose();
                core?.Dispose();
                actual?.Dispose();
            }
        }

        static HObject FilterDefectArea(HObject region, double minArea)
        {
            if (RegionArea(region) <= 0)
            {
                HOperatorSet.GenEmptyRegion(out HObject empty);
                return empty;
            }

            HObject connected = null, kept = null;
            try
            {
                HOperatorSet.Connection(region, out connected);
                HOperatorSet.SelectShape(connected, out kept, "area", "and", Math.Max(1, minArea), 1e15);
                HOperatorSet.CountObj(kept, out HTuple count);
                using (count)
                {
                    if (count.I == 0)
                    {
                        HOperatorSet.GenEmptyRegion(out HObject empty);
                        return empty;
                    }
                }
                HOperatorSet.Union1(kept, out HObject result);
                return result;
            }
            finally
            {
                kept?.Dispose();
                connected?.Dispose();
            }
        }

        static double RegionArea(HObject region)
        {
            HOperatorSet.AreaCenter(region, out HTuple area, out HTuple row, out HTuple column);
            using (area) using (row) using (column)
            {
                if (area.Length == 0) return 0;
                using HTuple sum = area.TupleSum();
                return sum.D;
            }
        }
    }
}
