using HalconDotNet;
using MyVision.Models;
using MyVision.Models.Observers;
using OnnxLibary;
using OpenCvSharp;
using Prism.Mvvm;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows;

namespace MyVision.Models.Structures
{
    public class LocalizationCellInfo : BindableBase
    {

        private string cellName = "";
        /// <summary>
        /// cell名称（唯一标识符）
        /// </summary>
        public string CellName
        {
            get { return cellName; }
            set { SetProperty(ref cellName, value); }
        }

        private string mirrorSourceName = "";
        /// <summary>
        /// 镜像源窗口名称。空表示本窗口是原窗口。
        /// </summary>
        public string MirrorSourceName
        {
            get { return mirrorSourceName; }
            set { SetProperty(ref mirrorSourceName, value); }
        }

        private bool isRun = true;
        /// <summary>
        /// 是否运行
        /// </summary>
        public bool IsRun
        {
            get { return isRun; }
            set { SetProperty(ref isRun, value); }
        }

        private CameraInfo _CameraInfo = new CameraInfo();
        /// <summary>
        /// 相机类
        /// </summary>
        public CameraInfo CameraInfo
        {
            get { return _CameraInfo; }
            set { SetProperty(ref _CameraInfo, value); }
        }

        private LightInfo _LightInfo = new LightInfo();
        /// <summary>
        /// 光源类
        /// </summary>
        public LightInfo LightInfo
        {
            get { return _LightInfo; }
            set { SetProperty(ref _LightInfo, value); }
        }

        private ProcessInfo _ProcessInfo = new ProcessInfo();
        /// <summary>
        /// 流程控制类
        /// </summary>
        public ProcessInfo ProcessInfo
        {
            get { return _ProcessInfo; }
            set { SetProperty(ref _ProcessInfo, value); }
        }

        private HalconWindowInfo _HalconWindowInfo = new HalconWindowInfo();
        /// <summary>
        /// 图形窗口类
        /// </summary>
        public HalconWindowInfo HalconWindowInfo
        {
            get { return _HalconWindowInfo; }
            set { SetProperty(ref _HalconWindowInfo, value); }
        }

        private ObservableCollection<DeepLearningInfo> globalModels = new ObservableCollection<DeepLearningInfo>();
        /// <summary>
        /// 全局模型
        /// </summary>
        public ObservableCollection<DeepLearningInfo> GlobalModels
        {
            get { return globalModels; }
            set { SetProperty(ref globalModels, value); }
        }

        private List<string> imageIndex_Cell = new List<string>();
        /// <summary>
        /// 作用图片索引
        /// </summary>
        public List<string> ImageIndex_Cell
        {
            get { return imageIndex_Cell; }
            set { SetProperty(ref imageIndex_Cell, value); }
        }

        private string imageID = "";
        /// <summary>
        /// 图片id，方便手动加载推理用
        /// </summary>
        public string ImageID
        {
            get { return imageID; }
            set { SetProperty(ref imageID, value); }
        }

        private int queueNum = 0;
        /// <summary>
        /// 队列中图片数量
        /// </summary>
        [JsonIgnore]
        public int QueueNum
        {
            get { return queueNum; }
            set { SetProperty(ref queueNum, value); }
        }

        private string yieldRate = "";
        /// <summary>
        /// 良率
        /// </summary>
        [JsonIgnore]
        public string YieldRate
        {
            get { return yieldRate; }
            set { SetProperty(ref yieldRate, value); }
        }

        private string runningDuration = "";
        /// <summary>
        /// 运行时长
        /// </summary>
        [JsonIgnore]
        public string RunningDuration
        {
            get { return runningDuration; }
            set { SetProperty(ref runningDuration, value); }
        }

        #region 生成多roi相关
        private int startX = 0;
        /// <summary>
        /// 初始x
        /// </summary>
        public int StartX
        {
            get { return startX; }
            set { SetProperty(ref startX, value); }
        }
        private int startY = 0;
        /// <summary>
        /// 初始y
        /// </summary>
        public int StartY
        {
            get { return startY; }
            set { SetProperty(ref startY, value); }
        }
        private int regionWidth = 0;
        /// <summary>
        /// 区域宽度
        /// </summary>
        public int RegionWidth
        {
            get { return regionWidth; }
            set { SetProperty(ref regionWidth, value); }
        }
        private int regionHeight = 0;
        /// <summary>
        /// 区域长度
        /// </summary>
        public int RegionHeight
        {
            get { return regionHeight; }
            set { SetProperty(ref regionHeight, value); }
        }
        private int overLapWidth = 0;
        /// <summary>
        /// 重叠宽度
        /// </summary>
        public int OverLapWidth
        {
            get { return overLapWidth; }
            set { SetProperty(ref overLapWidth, value); }
        }
        private int overLapHeight = 0;
        /// <summary>
        /// 重叠长度
        /// </summary>
        public int OverLapHeight
        {
            get { return overLapHeight; }
            set { SetProperty(ref overLapHeight, value); }
        }
        private int rowNum = 0;
        /// <summary>
        /// 行数
        /// </summary>
        public int RowNum
        {
            get { return rowNum; }
            set { SetProperty(ref rowNum, value); }
        }
        private int colNum = 0;
        /// <summary>
        /// 列数
        /// </summary>
        public int ColNum
        {
            get { return colNum; }
            set { SetProperty(ref colNum, value); }
        }
        private bool isShrink = false;
        /// <summary>
        /// 最后一行/列向内收缩回图像范围
        /// </summary>
        public bool IsShrink
        {
            get { return isShrink; }
            set { SetProperty(ref isShrink, value); }
        }
        private bool isDelate = false;
        /// <summary>
        /// 删除超过图像范围的行列
        /// </summary>
        public bool IsDelate
        {
            get { return isDelate; }
            set { SetProperty(ref isDelate, value); }
        }
        #endregion


        [JsonIgnore]
        public BlockingCollection<ImageInfo> imageQueue = new BlockingCollection<ImageInfo>();

        public LocalizationCellInfo() { }
        public LocalizationCellInfo(string name)
        {
            this.CellName = name;
        }

        public void Init()
        {
            foreach (var model in GlobalModels)
            {
                model.Init();
            }
            foreach (var region in HalconWindowInfo.Regions)
            {
                region.Init(ProcessInfo);
            }
        }

        public bool Run(ImageInfo imageInfo)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            HObject RunImage=new HObject();
            HOperatorSet.CopyImage(imageInfo.Image, out RunImage);
            //定位裁剪
            if (ProcessInfo.IsPosition)
            {
                ProcessInfo.Position(ref RunImage);
            }
            //界面显示
            if (!HalconWindowInfo.ShowImage(RunImage)) { return false; }

            var halconWindow = new object();
            var halconImageLock = new object();
            var regionResults = new ConcurrentDictionary<RegionInfo, bool>();
            var drawResults = new ConcurrentBag<(DeepLearningInfo DeepLearning, List<OnnxResult> Datas)>();

            bool ShouldRunForImage(RegionInfo r)
            {
                if (!r.IsRun)
                    return false;
                return r.ImageId != null && r.ImageId.Contains(imageInfo.key);
            }

            Parallel.ForEach(
                HalconWindowInfo.Regions.Where(ShouldRunForImage),
                regionInfo =>
                {
                    HObject imagePart = null;
                    try
                    {
                        lock (halconImageLock)
                        {
                            imagePart = regionInfo.GetImagePart(RunImage);
                        }
                        if (regionInfo.ModeIndex == 0)//采集图片
                        {
                            lock (regionInfo)
                            {
                                regionInfo.SaveImagePart(imagePart, imageInfo.key);
                            }
                            regionResults[regionInfo] = true;
                        }
                        else if (regionInfo.ModeIndex == 1 || regionInfo.ModeIndex == 5)//模型推理 / AI抓边
                        {
                            var datas = regionInfo.RunDeepLearning(imagePart, ProcessInfo.PixelResolution);
                            if (regionInfo.PersonalizedConfig.CYsteel.IsCY && !regionInfo.IsGrabEdge)
                            {
                                lock (halconImageLock)
                                {
                                    regionInfo.PersonalizedConfig.CYsteel.Filtering_CYsteel(
                                        ref datas, RunImage, regionInfo.ImageId.IndexOf(imageInfo.key));
                                }
                            }
                            lock (halconWindow)
                            {
                                regionInfo.DeepLearningInfo.DisplayYoloResult(
                                    datas,
                                    HalconWindowInfo.WindowControlWPF,
                                    RunImage,
                                    regionInfo.X1,
                                    regionInfo.Y1);
                            }
                            if (regionInfo.PersonalizedConfig.CYsteel.IsCY && !regionInfo.IsGrabEdge)
                            {
                                bool cyresult = true;
                                var pointList = new List<int>
                                {
                                    regionInfo.PersonalizedConfig.CYsteel.OKIndex,
                                    regionInfo.PersonalizedConfig.CYsteel.BlueIndex,
                                    regionInfo.PersonalizedConfig.CYsteel.BlackIndex,
                                    regionInfo.PersonalizedConfig.CYsteel.SolderIndex,
                                    regionInfo.PersonalizedConfig.CYsteel.UnplumpIndex
                                };
                                int count = datas.Count(d => pointList.Contains((int)d.basic.Label + 1));
                                if (datas.Count == count)
                                {
                                    if (regionInfo.PersonalizedConfig.CYsteel.PointNums[regionInfo.ImageId.IndexOf(imageInfo.key)] <= count)
                                    {
                                        cyresult = true;
                                    }
                                    else
                                    {
                                        cyresult = false;
                                    }
                                    if (cyresult)
                                    {
                                        cyresult = regionInfo.PersonalizedConfig.CYsteel.CheckYOLOGroups(datas);
                                    }
                                }
                                else
                                {
                                    cyresult = false;
                                }
                                regionResults[regionInfo] = cyresult;
                            }
                            else if (regionInfo.IsGrabEdge || regionInfo.DeepLearningInfo.AlgorithmIndex == 3)
                            {
                                regionResults[regionInfo] = true;
                            }
                            else
                            {
                                regionResults[regionInfo] = datas.Count == 0;
                            }
                            drawResults.Add((regionInfo.DeepLearningInfo, datas));
                        }
                        else if (regionInfo.ModeIndex == 2)//模板匹配
                        {
                            HObject searchImage = null;
                            try
                            {
                                lock (halconImageLock)
                                {
                                    if (regionInfo.FinalRegion != null && regionInfo.FinalRegion.IsInitialized())
                                        HOperatorSet.ReduceDomain(RunImage, regionInfo.FinalRegion, out searchImage);
                                    else
                                        HOperatorSet.CopyImage(RunImage, out searchImage);
                                }
                                var matchResult = regionInfo.RunTemplateMatching(searchImage);
                                lock (halconWindow)
                                {
                                    regionInfo.TemplateMatchingInfo.Display(matchResult, HalconWindowInfo.WindowControlWPF);
                                }
                                regionResults[regionInfo] = matchResult.IsOk;
                            }
                            finally
                            {
                                searchImage?.Dispose();
                            }
                        }
                        else if (regionInfo.ModeIndex == 3)//脚本函数
                        {
                            var (result, green, red, blue) = regionInfo.RunHdevProcedure(imagePart);
                            regionResults[regionInfo] = result;
                            regionInfo.HdevProcedureInfo.DisplayHDevProcedureResult(green, red, blue, HalconWindowInfo.WindowControlWPF);
                        }
                        else if (regionInfo.ModeIndex == 4)//图像差分
                        {
                            if (regionInfo.ImageDiffInfo.TemplateImage == null
                                || !regionInfo.ImageDiffInfo.TemplateImage.IsInitialized())
                            {
                                regionInfo.ImageDiffInfo.Init(ProcessInfo);
                            }
                            var (result, red) = regionInfo.RunImageDiff(imagePart);
                            regionResults[regionInfo] = result;
                            lock (halconWindow)
                            {
                                regionInfo.ImageDiffInfo.DisplayImageDiffResult(red, HalconWindowInfo.WindowControlWPF);
                            }
                            red?.Dispose();
                        }

                        if (ProcessInfo.IsSaveNgImagePart
                            && regionResults.TryGetValue(regionInfo, out bool regionOk)
                            && !regionOk)
                        {
                            SaveNgImagePart(imagePart, regionInfo, imageInfo.key);
                        }
                    }
                    finally
                    {
                        imagePart?.Dispose();
                    }
                });
            FlushGrabEdgeTimingLogs(ShouldRunForImage);
            List<bool> result = new List<bool>();
            foreach (var regionInfo in HalconWindowInfo.Regions)
            {
                if (ShouldRunForImage(regionInfo))
                {
                    result.Add(regionResults[regionInfo]);
                }
            }

            if (imageInfo.Style == 100)
            {
                imageInfo.PosePoints = new List<PosePointDto>();
                HOperatorSet.GetImageSize(RunImage, out _, out HTuple runH);
                float imageH = runH.I;
                foreach (var regionInfo in HalconWindowInfo.Regions.Where(ShouldRunForImage).OrderBy(r => r.Index))
                {
                    var match = drawResults.FirstOrDefault(t => ReferenceEquals(t.DeepLearning, regionInfo.DeepLearningInfo));
                    if (match.Datas == null)
                        continue;
                    foreach (var data in match.Datas)
                    {
                        if (data.pose == null)
                            continue;
                        IEnumerable<(int Index, Pose Point)> points;
                        if (regionInfo.DeepLearningInfo.OnnxModel is VitPose vit)
                            points = vit.SelectPoints(data.pose);
                        else
                            points = data.pose.Select((p, i) => (Index: i + 1, Point: p));
                        foreach (var (_, p) in points)
                        {
                            imageInfo.PosePoints.Add(new PosePointDto
                            {
                                x = p.X,
                                y = imageH - 1 - p.Y
                            });
                        }
                    }
                }
            }

            stopwatch.Stop();
            RunningDuration = $"{stopwatch.ElapsedMilliseconds}ms";
            bool allOk = result.All(b => b);
            lock (halconWindow)
            {
                if (allOk)
                {
                    HalconWindowInfo.WindowControlWPF.HalconWindow.SetFont($"Arial-{GlobalData.Instance.sysInfo.WindowResultSize}");
                    HalconWindowInfo.WindowControlWPF.HalconWindow.DispText("OK", "window", 10f, 10, new HTuple("#FFFFFF"), new HTuple("box_color", "shadow"), new HTuple("#00FF00", "false"));
                }
                else
                {
                    HalconWindowInfo.WindowControlWPF.HalconWindow.SetFont($"Arial-{GlobalData.Instance.sysInfo.WindowResultSize}");
                    HalconWindowInfo.WindowControlWPF.HalconWindow.DispText("NG", "window", 10f, 10, new HTuple("#FFFFFF"), new HTuple("box_color", "shadow"), new HTuple("#FF0000", "false"));
                }
            }
            SaveRunImages(RunImage, imageInfo, allOk, drawResults);
            RunImage.Dispose();
            return allOk;
        }

        void FlushGrabEdgeTimingLogs(Func<RegionInfo, bool> shouldRun)
        {
            foreach (var regionInfo in HalconWindowInfo.Regions.Where(shouldRun))
            {
                IEnumerable<string>? lines = null;
                if (regionInfo.DeepLearningInfo.OnnxModel is HrnetCurveHeatmap hrnet)
                    lines = hrnet.LastTimingLogs;
                else if (regionInfo.DeepLearningInfo.OnnxModel is VitPose vit)
                    lines = vit.LastTimingLogs;
                if (lines == null || !lines.Any())
                    continue;
                UiLog.Post($"{regionInfo.Name} {string.Join(" | ", lines)}");
            }
        }

        void SaveRunImages(HObject runImage, ImageInfo imageInfo, bool allOk,
            IEnumerable<(DeepLearningInfo DeepLearning, List<OnnxResult> Datas)> drawResults)
        {
            bool saveRaw = allOk ? ProcessInfo.IsSaveOKImage : ProcessInfo.IsSaveNGImage;
            bool saveResult = allOk ? ProcessInfo.IsSaveOKResult : ProcessInfo.IsSaveNGResult;
            if (!saveRaw && !saveResult)
                return;

            try
            {
                string baseName = imageInfo.key;
                if (GlobalData.Instance.sysInfo.IsCy)
                {
                    var index = int.Parse(imageInfo.key.Substring(0, 1));
                    var imgindex = int.Parse(imageInfo.key.Substring(2));
                    baseName = GlobalData.Instance.globalCYsteel.HandleNewImg(index, imgindex) + imageInfo.key.Substring(1);
                }
                string okng = allOk ? "OK" : "NG";

                lock (SaveImageLock)
                {
                    if (saveRaw)
                    {
                        if (string.IsNullOrWhiteSpace(ProcessInfo.ImageSavePath))
                            throw new ArgumentException("目标保存目录不能为空。", nameof(ProcessInfo.ImageSavePath));
                        Directory.CreateDirectory(ProcessInfo.ImageSavePath);
                        var saveDir = CheckAndCreateDateFolder(ProcessInfo.ImageSavePath, imageInfo.key);
                        int nextNumber = Directory.Exists(saveDir) ? Directory.GetFiles(saveDir).Length + 1 : 1;
                        var (format, extension, fill) = ProcessInfo.GetRawSaveFormat();
                        string filePath = Path.Combine(saveDir, $"{baseName}_{nextNumber}_{okng}.{extension}");
                        HOperatorSet.WriteImage(imageInfo.Image, format, fill, filePath);
                    }

                    if (saveResult)
                    {
                        if (string.IsNullOrWhiteSpace(ProcessInfo.ResultSavePath))
                            throw new ArgumentException("结果保存目录不能为空。", nameof(ProcessInfo.ResultSavePath));
                        Directory.CreateDirectory(ProcessInfo.ResultSavePath);
                        var saveDir = CheckAndCreateDateFolder(ProcessInfo.ResultSavePath, imageInfo.key);
                        int nextNumber = Directory.Exists(saveDir) ? Directory.GetFiles(saveDir).Length + 1 : 1;
                        string filePath = Path.Combine(saveDir, $"{baseName}_{nextNumber}_{okng}.jpg");

                        HOperatorSet.GetImageSize(runImage, out HTuple imgW, out HTuple imgH);
                        int width = imgW.I, height = imgH.I;
                        HOperatorSet.CountChannels(runImage, out HTuple channels);
                        Mat canvas;
                        if (channels.I == 1)
                        {
                            HOperatorSet.GetImagePointer1(runImage, out HTuple ptr, out HTuple _, out _, out _);
                            using var grayView = new Mat(height, width, MatType.CV_8UC1, (IntPtr)ptr.IP);
                            canvas = grayView.Clone().CvtColor(ColorConversionCodes.GRAY2BGR);
                        }
                        else
                        {
                            HOperatorSet.GetImagePointer3(runImage, out HTuple ptrR, out HTuple ptrG, out HTuple ptrB, out _, out _, out _);
                            using var rView = new Mat(height, width, MatType.CV_8UC1, (IntPtr)ptrR.IP);
                            using var gView = new Mat(height, width, MatType.CV_8UC1, (IntPtr)ptrG.IP);
                            using var bView = new Mat(height, width, MatType.CV_8UC1, (IntPtr)ptrB.IP);
                            canvas = new Mat();
                            Cv2.Merge(new Mat[] { bView.Clone(), gView.Clone(), rView.Clone() }, canvas);
                        }

                        var boxColor = new Scalar(0, 0, 255);
                        var maskColor = new Scalar(0, 165, 255);
                        foreach (var (deepLearning, datas) in drawResults)
                        {
                            foreach (var data in datas)
                            {
                                if (data.basic.Label < 0 || data.basic.Label >= deepLearning.LabelInfoList.Count)
                                    continue;
                                if (!deepLearning.LabelInfoList[data.basic.Label].IsDraw)
                                    continue;

                                int x1 = Math.Clamp((int)Math.Round(data.basic.X1), 0, width - 1);
                                int y1 = Math.Clamp((int)Math.Round(data.basic.Y1), 0, height - 1);
                                int x2 = Math.Clamp((int)Math.Round(data.basic.X2), 0, width - 1);
                                int y2 = Math.Clamp((int)Math.Round(data.basic.Y2), 0, height - 1);
                                int roiW = Math.Max(1, x2 - x1);
                                int roiH = Math.Max(1, y2 - y1);

                                if (data.mask != null && !data.mask.Empty())
                                {
                                    using Mat maskByte = new Mat();
                                    data.mask.ConvertTo(maskByte, MatType.CV_8UC1, 255.0);
                                    if (maskByte.Width != roiW || maskByte.Height != roiH)
                                        Cv2.Resize(maskByte, maskByte, new OpenCvSharp.Size(roiW, roiH));

                                    var roiRect = new OpenCvSharp.Rect(x1, y1, roiW, roiH);
                                    if (roiRect.X + roiRect.Width <= width && roiRect.Y + roiRect.Height <= height)
                                    {
                                        using Mat roi = canvas[roiRect];
                                        using Mat colorLayer = new Mat(roi.Size(), MatType.CV_8UC3, maskColor);
                                        using Mat blended = new Mat();
                                        Cv2.AddWeighted(roi, 0.55, colorLayer, 0.45, 0, blended);
                                        blended.CopyTo(roi, maskByte);
                                    }
                                }
                                Cv2.Rectangle(canvas, new OpenCvSharp.Point(x1, y1), new OpenCvSharp.Point(x2, y2), boxColor, 2);
                                string label = deepLearning.BuildResultLabelMessage(data);
                                int textY = Math.Max(y1 - 6, 12);
                                Cv2.PutText(canvas, label, new OpenCvSharp.Point(x1, textY), HersheyFonts.HersheySimplex, 0.6, boxColor, 2);
                            }
                        }
                        Cv2.PutText(canvas, okng, new OpenCvSharp.Point(10, 40), HersheyFonts.HersheySimplex, 1.5,
                            allOk ? new Scalar(0, 200, 0) : new Scalar(0, 0, 255), 3);
                        Cv2.ImWrite(filePath, canvas);
                        canvas.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        static readonly ConcurrentDictionary<string, int> receiveCounts = new();

        static bool HasImageId(LocalizationCellInfo cell, string id)
        {
            return cell?.HalconWindowInfo?.Regions != null
                && cell.HalconWindowInfo.Regions.Any(region => region.ImageId != null && region.ImageId.Contains(id));
        }

        public static LocalizationCellInfo Find(string id)
        {
            var cells = GlobalData.Instance.proInfo.LocalizationCellInfos;
            var matches = cells.Where(cell => HasImageId(cell, id)).ToList();
            if (matches.Count == 0)
                return null;

            var original = matches.FirstOrDefault(c => string.IsNullOrWhiteSpace(c.MirrorSourceName)) ?? matches[0];
            string rootName = string.IsNullOrWhiteSpace(original.MirrorSourceName)
                ? original.CellName
                : original.MirrorSourceName;
            var mirrors = cells.Where(c => c.MirrorSourceName == rootName && HasImageId(c, id)).ToList();
            if (mirrors.Count == 0)
                return original;

            var chain = new List<LocalizationCellInfo> { original };
            chain.AddRange(mirrors.OrderBy(c => cells.IndexOf(c)));
            int n = receiveCounts.AddOrUpdate(id, 0, (_, old) => old + 1);
            return chain[n % chain.Count];
        }

        public static void SyncMirrorRegionImageIds(RegionInfo sourceRegion)
        {
            if (sourceRegion == null)
                return;
            var cells = GlobalData.Instance.proInfo.LocalizationCellInfos;
            var owner = cells.FirstOrDefault(c => c.HalconWindowInfo?.Regions != null
                && c.HalconWindowInfo.Regions.Contains(sourceRegion));
            if (owner == null || !string.IsNullOrWhiteSpace(owner.MirrorSourceName))
                return;

            var ids = sourceRegion.ImageId?.ToList() ?? new List<string>();
            foreach (var mirror in cells.Where(c => c.MirrorSourceName == owner.CellName))
            {
                var regions = mirror.HalconWindowInfo?.Regions;
                if (regions == null)
                    continue;
                var target = regions.FirstOrDefault(r => r.Index == sourceRegion.Index)
                    ?? regions.FirstOrDefault(r => r.Name == sourceRegion.Name);
                if (target == null)
                    continue;
                target.ImageId = ids.ToList();
            }
        }

        static readonly object SaveImageLock = new object();
        static readonly object SaveNgImagePartLock = new object();

        void SaveNgImagePart(HObject imagePart, RegionInfo regionInfo, string imageKey)
        {
            if (imagePart == null || !imagePart.IsInitialized())
                return;
            try
            {
                if (string.IsNullOrWhiteSpace(ProcessInfo.NgImagePartSavePath))
                    throw new ArgumentException("NG区域保存目录不能为空。", nameof(ProcessInfo.NgImagePartSavePath));
                var (format, extension, fill) = ProcessInfo.GetRawSaveFormat();
                string regionName = SanitizeFolderName(
                    string.IsNullOrWhiteSpace(regionInfo.Name) ? $"region{regionInfo.Index}" : regionInfo.Name);
                string saveDir = CheckAndCreateDateFolder(ProcessInfo.NgImagePartSavePath, imageKey);
                lock (SaveNgImagePartLock)
                {
                    int nextNumber = Directory.Exists(saveDir) ? Directory.GetFiles(saveDir).Length + 1 : 1;
                    string filePath = Path.Combine(saveDir, $"{imageKey}_{regionName}_{nextNumber}_NG.{extension}");
                    HOperatorSet.WriteImage(imagePart, format, fill, filePath);
                }
            }
            catch (Exception ex)
            {
                UiLog.Post($"{CellName} {regionInfo.Name} 保存NG裁剪图失败 {ex.Message}");
            }
        }

        /// <summary>
        /// 检查并创建今日日期文件夹，可选再按 imageId 创建子文件夹
        /// </summary>
        /// <param name="rootPath">根目录路径</param>
        /// <param name="imageId">图片 ID，非空时在日期文件夹下再建子目录</param>
        /// <returns>最终文件夹完整路径</returns>
        public static string CheckAndCreateDateFolder(string rootPath, string imageId = null)
        {
            string todayFolder = DateTime.Now.ToString("yyyy.MM.dd");
            string fullFolderPath = Path.Combine(rootPath, todayFolder);

            try
            {
                if (!Directory.Exists(fullFolderPath))
                    Directory.CreateDirectory(fullFolderPath);

                if (!string.IsNullOrWhiteSpace(imageId))
                {
                    fullFolderPath = Path.Combine(fullFolderPath, SanitizeFolderName(imageId));
                    if (!Directory.Exists(fullFolderPath))
                        Directory.CreateDirectory(fullFolderPath);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"操作失败：{ex.Message}");
            }

            return fullFolderPath;
        }

        static string SanitizeFolderName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "_";

            var invalid = Path.GetInvalidFileNameChars();
            var sanitized = new string(name.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray());
            return string.IsNullOrWhiteSpace(sanitized) ? "_" : sanitized;
        }
    }
}
