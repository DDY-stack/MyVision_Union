using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace MyVision.Models.Structures
{
    /// <summary>通过工程配置深拷贝参数，运行时图像、绘图对象和模型句柄均重新建立。</summary>
    public static class RegionCopyService
    {
        public static string Capture(RegionInfo source)
        {
            ArgumentNullException.ThrowIfNull(source);
            return JsonSerializer.Serialize(source);
        }

        public static RegionInfo Append(ObservableCollection<RegionInfo> regions, RegionInfo source, ProcessInfo processInfo)
        {
            if (!regions.Contains(source))
                throw new InvalidOperationException("源工作区域已不存在。");
            var copy = Restore(Capture(source));
            copy.RegionKey = Guid.NewGuid().ToString("N");
            string baseName = source.Name + "_副本";
            copy.Name = baseName;
            for (int suffix = 2; regions.Any(r => r.Name == copy.Name); suffix++)
                copy.Name = baseName + suffix;
            Initialize(copy, processInfo);
            regions.Add(copy);
            Renumber(regions);
            return copy;
        }

        public static RegionInfo Paste(ObservableCollection<RegionInfo> regions, string snapshot, RegionInfo target, ProcessInfo processInfo)
        {
            int position = regions.IndexOf(target);
            if (position < 0)
                throw new InvalidOperationException("目标工作区域已不存在。");
            var copy = Restore(snapshot);
            copy.RegionKey = target.RegionKey;
            copy.Index = target.Index;
            copy.Name = target.Name;
            // 仅保留目标的整图工作范围；屏蔽区和推理小区域使用源参数中的区域内坐标。
            copy.RegionRois = JsonSerializer.Deserialize<ObservableCollection<RoiInfo>>(JsonSerializer.Serialize(target.RegionRois));
            Initialize(copy, processInfo); // 成功后才替换，加载失败不影响目标。
            regions[position] = copy;
            ReleaseRuntime(target);
            Renumber(regions);
            return copy;
        }

        static RegionInfo Restore(string snapshot) => JsonSerializer.Deserialize<RegionInfo>(snapshot)
            ?? throw new InvalidOperationException("工作区域参数为空。");

        static void Initialize(RegionInfo copy, ProcessInfo processInfo)
        {
            try
            {
                copy.Init(processInfo, throwOnError: true);
                if (copy.ModeIndex == 2 && !string.IsNullOrWhiteSpace(copy.TemplateMatchingInfo.ModelPath)
                    && (copy.TemplateMatchingInfo.ModelID == null || copy.TemplateMatchingInfo.ModelID.Length == 0))
                    throw new InvalidOperationException("复制区域的模板模型未能加载，请检查模板文件。");
                if (copy.ModeIndex == 4 && !string.IsNullOrWhiteSpace(copy.ImageDiffInfo.TemplateRelPath)
                    && (copy.ImageDiffInfo.TemplateImage == null || !copy.ImageDiffInfo.TemplateImage.IsInitialized()))
                    throw new FileNotFoundException("复制区域的差分模板未能加载，请检查模板文件。");
            }
            catch
            {
                ReleaseRuntime(copy);
                throw;
            }
        }

        static void Renumber(ObservableCollection<RegionInfo> regions)
        {
            for (int i = 0; i < regions.Count; i++)
                regions[i].Index = i + 1;
        }

        static void ReleaseRuntime(RegionInfo region)
        {
            // 清理旧对象不能把已经提交成功的复制误报为失败，且一个资源异常不妨碍其余清理。
            foreach (Action release in new Action[]
            {
                () => region.ImageDiffInfo?.ClearCache(),
                () => region.ImageDiffInfo?.TemplateImage?.Dispose(),
                () => region.TemplateMatchingInfo?.ClearModel(),
                () => region.TemplateMatchingInfo?.TemplateRegion?.Dispose(),
                () => region.TemplateMatchingInfo?.TemplateContours?.Dispose(),
                () => region.HdevProcedureInfo?.procedure?.Dispose(),
                () => region.Region?.Dispose(),
                () => region.ReduceRegion?.Dispose(),
                () => region.FinalRegion?.Dispose(),
                () => (region.DeepLearningInfo?.yolo as IDisposable)?.Dispose(),
                () => (region.DeepLearningInfo?.OnnxModel as IDisposable)?.Dispose()
            })
            {
                try { release(); }
                catch (Exception ex) { NLog.LogManager.GetCurrentClassLogger().Warn(ex, "释放复制工作区域的旧资源失败。"); }
            }
        }
    }
}
