using HalconDotNet;
using Models.Structures;
using MyVision.Models;
using MyVision.Models.Observers;
using OnnxLibary;
using OpenCvSharp;
using Prism.Mvvm;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows;
using Drawing = System.Drawing;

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
                if (ProcessInfo.IsCheckPositionSize && !ProcessInfo.IsPositionSizeOk(RunImage, out string sizeMsg))
                {
                    if (!HalconWindowInfo.ShowImage(RunImage))
                    {
                        RunImage.Dispose();
                        return false;
                    }
                    try
                    {
                        HalconWindowInfo.WindowControlWPF.HalconWindow.SetFont($"Arial-{GlobalData.Instance.sysInfo.WindowResultSize}");
                        HalconWindowInfo.WindowControlWPF.HalconWindow.DispText("NG", "window", 10f, 10, new HTuple("#FFFFFF"), new HTuple("box_color", "shadow"), new HTuple("#FF0000", "false"));
                    }
                    catch { }
                    UiLog.Post($"{CellName} 定位裁剪尺寸超差 {sizeMsg}");
                    SaveRunImages(RunImage, imageInfo, false, Array.Empty<(DeepLearningInfo, List<OnnxResult>)>(), Array.Empty<(TemplateMatchingInfo, TemplateMatchResult)>());
                    RunImage.Dispose();
                    return false;
                }
            }
            //界面显示
            if (!HalconWindowInfo.ShowImage(RunImage)) { return false; }

            var halconWindow = new object();
            var halconImageLock = new object();
            var regionResults = new ConcurrentDictionary<RegionInfo, bool>();
            var drawResults = new ConcurrentBag<(DeepLearningInfo DeepLearning, List<OnnxResult> Datas)>();
            var matchDraws = new ConcurrentBag<(TemplateMatchingInfo Info, TemplateMatchResult Result)>();

            bool ShouldRunForImage(RegionInfo r)
            {
                if (r == null || !r.IsRun)
                    return false;
                if (imageInfo?.BnCycle != null)
                    return r.ModeIndex == 2 && imageInfo.BnCycle.ContainsRegion(r.RegionKey);
                return r.ImageId != null && imageInfo?.key != null && r.ImageId.Contains(imageInfo.key);
            }

            var runRegions = HalconWindowInfo?.Regions?.Where(ShouldRunForImage).ToList()
                ?? new List<RegionInfo>();
            Parallel.ForEach(
                runRegions,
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
                            var deepLearning = regionInfo.DeepLearningInfo;
                            var datas = regionInfo.RunDeepLearning(imagePart, ProcessInfo.PixelResolution);
                            lock (halconWindow)
                            {
                                deepLearning.DisplayYoloResult(
                                    datas,
                                    HalconWindowInfo.WindowControlWPF,
                                    RunImage,
                                    regionInfo.X1,
                                    regionInfo.Y1);
                            }
                            if (deepLearning.IsClassification)
                            {
                                regionResults[regionInfo] = datas.Count > 0 && deepLearning.IsClassificationOk(datas[0]);
                            }
                            else if (regionInfo.IsGrabEdge || deepLearning.AlgorithmIndex == 3)
                            {
                                regionResults[regionInfo] = true;
                            }
                            else
                            {
                                regionResults[regionInfo] = datas.Count == 0;
                            }
                            drawResults.Add((deepLearning, datas));
                        }
                        else if (regionInfo.ModeIndex == 2)//模板匹配
                        {
                            TemplateMatchResult matchResult = null;
                            bool queued = false;
                            try
                            {
                                lock (halconImageLock)
                                {
                                    matchResult = regionInfo.RunTemplateMatching(imagePart);
                                }
                                matchResult.ShiftToFullImage(regionInfo.Y1, regionInfo.X1);
                                lock (halconWindow)
                                {
                                    regionInfo.TemplateMatchingInfo.Display(
                                        matchResult,
                                        HalconWindowInfo.WindowControlWPF);
                                }
                                regionResults[regionInfo] = matchResult.IsOk;
                                matchDraws.Add((regionInfo.TemplateMatchingInfo, matchResult));
                                queued = true;
                                string writeLog = imageInfo.BnCycle == null
                                    ? regionInfo.TemplateMatchingInfo.WriteMatchResultToModbus(matchResult) : "";
                                if (!string.IsNullOrWhiteSpace(writeLog))
                                    UiLog.Post($"{regionInfo.Name} {writeLog}");
                            }
                            catch
                            {
                                if (!queued)
                                    matchResult?.DisposeDefects();
                                regionResults[regionInfo] = false;
                                string ngLog = imageInfo.BnCycle == null
                                    ? regionInfo.TemplateMatchingInfo.WriteMatchResultToModbus(matchResult, error: true) : "";
                                if (!string.IsNullOrWhiteSpace(ngLog))
                                    UiLog.Post($"{regionInfo.Name} {ngLog}");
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
                            SaveNgImagePart(RunImage, regionInfo, imageInfo.key);
                        }
                    }
                    catch
                    {
                        regionResults[regionInfo] = false;
                    }
                    finally
                    {
                        try { imagePart?.Dispose(); }
                        finally
                        {
                            if (imageInfo.BnCycle != null)
                                imageInfo.BnCycle.ReportResult(regionInfo.RegionKey,
                                    regionResults.TryGetValue(regionInfo, out bool ok) && ok);
                        }
                    }
                });
            if (runRegions.Any(r => r.IsGrabEdge))
                FlushGrabEdgeTimingLogs(ShouldRunForImage);
            List<bool> result = new List<bool>();
            foreach (var regionInfo in runRegions)
            {
                if (ShouldRunForImage(regionInfo))
                {
                    if (!regionResults.TryGetValue(regionInfo, out bool ok))
                        ok = false;
                    result.Add(ok);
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
            try
            {
                SaveRunImages(RunImage, imageInfo, allOk, drawResults, matchDraws);
            }
            finally
            {
                foreach (var item in matchDraws)
                    item.Result?.DisposeDefects();
                RunImage.Dispose();
            }
            return allOk;
        }

        void FlushGrabEdgeTimingLogs(Func<RegionInfo, bool> shouldRun)
        {
            var regions = HalconWindowInfo?.Regions;
            if (regions == null || shouldRun == null)
                return;
            foreach (var regionInfo in regions)
            {
                if (regionInfo == null || !regionInfo.IsGrabEdge || regionInfo.DeepLearningInfo?.OnnxModel == null)
                    continue;
                try
                {
                    if (!shouldRun(regionInfo))
                        continue;
                }
                catch
                {
                    continue;
                }
                IEnumerable<string> lines = null;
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
            IEnumerable<(DeepLearningInfo DeepLearning, List<OnnxResult> Datas)> drawResults,
            IEnumerable<(TemplateMatchingInfo Info, TemplateMatchResult Result)> matchDraws = null)
        {
            bool saveRaw = allOk ? ProcessInfo.IsSaveOKImage : ProcessInfo.IsSaveNGImage;
            bool saveResult = allOk ? ProcessInfo.IsSaveOKResult : ProcessInfo.IsSaveNGResult;
            if (!saveRaw && !saveResult)
                return;

            try
            {
                string baseName = imageInfo.key;
                string okng = allOk ? "OK" : "NG";
                bool saveByQr = ProcessInfo.IsSaveByQrCode && !string.IsNullOrWhiteSpace(imageInfo.Code);

                lock (SaveImageLock)
                {
                    if (saveRaw && string.IsNullOrWhiteSpace(ProcessInfo.ImageSavePath))
                        throw new ArgumentException("目标保存目录不能为空。", nameof(ProcessInfo.ImageSavePath));
                    if (saveResult && string.IsNullOrWhiteSpace(ProcessInfo.ResultSavePath))
                        throw new ArgumentException("结果保存目录不能为空。", nameof(ProcessInfo.ResultSavePath));

                    string rawDir = null;
                    string resultDir = null;
                    if (saveByQr)
                    {
                        if (saveRaw)
                            rawDir = ResolveQrSaveDirectory(ProcessInfo.ImageSavePath, imageInfo.Code, baseName);
                        if (saveResult)
                            resultDir = ResolveQrSaveDirectory(ProcessInfo.ResultSavePath, imageInfo.Code, baseName);
                    }

                    if (saveRaw)
                    {
                        Directory.CreateDirectory(ProcessInfo.ImageSavePath);
                        var (format, extension, fill) = ProcessInfo.GetRawSaveFormat();
                        string saveDir;
                        string fileName;
                        if (saveByQr)
                        {
                            saveDir = rawDir;
                            Directory.CreateDirectory(saveDir);
                            fileName = $"{SanitizeFolderName(baseName)}_{SanitizeFolderName(imageInfo.Code)}.{extension}";
                        }
                        else
                        {
                            saveDir = CheckAndCreateDateFolder(ProcessInfo.ImageSavePath, imageInfo.key);
                            int nextNumber = Directory.Exists(saveDir) ? Directory.GetFiles(saveDir).Length + 1 : 1;
                            fileName = $"{baseName}_{nextNumber}_{okng}.{extension}";
                        }
                        string filePath = Path.Combine(saveDir, fileName);
                        HOperatorSet.WriteImage(imageInfo.Image, format, fill, filePath);
                    }

                    if (saveResult)
                    {
                        Directory.CreateDirectory(ProcessInfo.ResultSavePath);
                        string saveDir;
                        string fileName;
                        if (saveByQr)
                        {
                            saveDir = resultDir;
                            Directory.CreateDirectory(saveDir);
                            fileName = $"{SanitizeFolderName(baseName)}_{SanitizeFolderName(imageInfo.Code)}.jpg";
                        }
                        else
                        {
                            saveDir = CheckAndCreateDateFolder(ProcessInfo.ResultSavePath, imageInfo.key);
                            int nextNumber = Directory.Exists(saveDir) ? Directory.GetFiles(saveDir).Length + 1 : 1;
                            fileName = $"{baseName}_{nextNumber}_{okng}.jpg";
                        }
                        string filePath = Path.Combine(saveDir, fileName);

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

                        var sys = GlobalData.Instance.sysInfo;
                        var boxColor = BgrFromHex(sys.BackgroundColor, new Scalar(196, 196, 196));
                        var textColor = BgrFromHex(sys.ForegroundColor, new Scalar(26, 26, 26));
                        var maskColor = new Scalar(0, 165, 255);
                        var grabEdgeColor = new Scalar(0, 165, 255);
                        double labelScale = Math.Max(0.4, sys.LabelsSize / 22.0);
                        int labelThickness = sys.LabelsSize >= 24 ? 2 : 1;
                        const int resultInset = 10;
                        double resultScale = Math.Max(0.8, sys.WindowResultSize / 28.0);
                        foreach (var (deepLearning, datas) in drawResults)
                        {
                            foreach (var data in datas)
                            {
                                if (deepLearning.IsClassification)
                                {
                                    string message = deepLearning.BuildClassificationMessage(data);
                                    int labelLeft = (int)data.basic.X1;
                                    int labelTop = (int)(sys.LabelsPosition == 1 ? data.basic.Y2 : data.basic.Y1);
                                    var resultSize = Cv2.GetTextSize(okng, HersheyFonts.HersheySimplex, resultScale, 2, out int baseline);
                                    int resultBottom = resultInset + resultSize.Height + baseline + 6;
                                    if (labelLeft < resultInset + resultSize.Width + 6 && labelTop < resultBottom)
                                        labelTop = resultBottom + 2;
                                    var statusColor = deepLearning.IsClassificationOk(data)
                                        ? new Scalar(0, 128, 0) : new Scalar(0, 0, 255);
                                    DrawBoxedText(canvas, message, labelLeft, labelTop,
                                        new Scalar(255, 255, 255), statusColor, labelScale, labelThickness, allowUnicode: true);
                                    continue;
                                }
                                if (deepLearning.IsGrabEdgeAlgorithm)
                                {
                                    foreach (var (index, point) in deepLearning.SelectGrabEdgePoints(data.pose))
                                    {
                                        if (point.X < 0 || point.X >= width || point.Y < 0 || point.Y >= height)
                                            continue;
                                        int x = (int)Math.Round(point.X);
                                        int y = (int)Math.Round(point.Y);
                                        if (x >= 0 && x < width && y >= 0 && y < height)
                                            Cv2.Circle(canvas, new OpenCvSharp.Point(x, y), 2, grabEdgeColor, -1);
                                        DrawBoxedText(canvas, index.ToString(), x + 2, y - 4, textColor, boxColor, labelScale, labelThickness);
                                    }
                                    continue;
                                }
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
                                BeautyNeedleInspector.DrawMeasurement(canvas, data.NeedleMeasurement);
                                string label = deepLearning.BuildResultLabelMessage(data, asciiMeasurement: true);
                                int textTop = sys.LabelsPosition == 1 ? y2 : y1;
                                DrawBoxedText(canvas, label, x1, textTop, textColor, boxColor, labelScale, labelThickness);
                            }
                        }
                        if (matchDraws != null)
                        {
                            var matchText = new Scalar(255, 255, 255);
                            foreach (var (_, match) in matchDraws)
                            {
                                if (!match.IsFound || match.Hits == null)
                                    continue;
                                var matchBox = match.IsOk ? new Scalar(0, 200, 0) : new Scalar(0, 0, 255);
                                var crossColor = new Scalar(255, 255, 0);
                                var missingColor = new Scalar(255, 0, 0);
                                var fatColor = new Scalar(0, 165, 255);
                                foreach (var hit in match.Hits)
                                {
                                    DrawRegionOutline(canvas, hit.MissingRegion, missingColor);
                                    DrawRegionOutline(canvas, hit.FatRegion, fatColor);
                                    int mx = Math.Clamp((int)Math.Round(hit.Column), 0, width - 1);
                                    int my = Math.Clamp((int)Math.Round(hit.Row), 0, height - 1);
                                    Cv2.DrawMarker(canvas, new OpenCvSharp.Point(mx, my), crossColor, MarkerTypes.Cross, 60, 2);
                                    string matchLabel = $"X:{hit.Column:F1}  Y:{hit.Row:F1}  A:{hit.Angle:F2}  S:{hit.Score:F3}";
                                    if (match.DefectChecked)
                                        matchLabel += $"  Missing:{hit.MissingArea:F0}  Extra:{hit.FatArea:F0}";
                                    DrawBoxedText(canvas, matchLabel, mx + 8, my + 8, matchText, matchBox, 16 / 22.0, 1);
                                }
                            }
                        }
                        var resultBox = allOk ? new Scalar(0, 255, 0) : new Scalar(0, 0, 255);
                        DrawBoxedText(canvas, okng, resultInset, resultInset, new Scalar(255, 255, 255), resultBox, resultScale, 2);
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

        void SaveNgImagePart(HObject sourceImage, RegionInfo regionInfo, string imageKey)
        {
            if (!ProcessInfo.IsSaveNgImagePart || sourceImage == null || !sourceImage.IsInitialized())
                return;
            try
            {
                if (string.IsNullOrWhiteSpace(ProcessInfo.NgImagePartSavePath))
                    throw new ArgumentException("NG区域保存目录不能为空。", nameof(ProcessInfo.NgImagePartSavePath));
                using var imagePart = regionInfo.GetNgImagePart(sourceImage, ProcessInfo.IsFillNgImagePartMaskGray);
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
        /// 按二维码选文件夹。同一图片 id 已在该二维码目录里时，改用 二维码_1、二维码_2。
        /// 原图和结果图在写入前各自解析，同一次测量会落在同一级目录。
        /// </summary>
        static string ResolveQrSaveDirectory(string rootPath, string code, string imageId)
        {
            string safeCode = SanitizeFolderName(code);
            string safeId = SanitizeFolderName(imageId);
            string dayDir = Path.Combine(rootPath, DateTime.Now.ToString("yyyy.MM.dd"));
            Directory.CreateDirectory(dayDir);
            string prefix = $"{safeId}_{safeCode}.";

            string baseFolder = Path.Combine(dayDir, safeCode);
            if (!QrFolderHasImage(baseFolder, prefix))
                return baseFolder;

            for (int i = 1; ; i++)
            {
                string folder = Path.Combine(dayDir, $"{safeCode}_{i}");
                if (!QrFolderHasImage(folder, prefix))
                    return folder;
            }
        }

        static bool QrFolderHasImage(string folder, string filePrefix)
        {
            if (!Directory.Exists(folder))
                return false;
            return Directory.EnumerateFiles(folder).Any(path =>
                Path.GetFileName(path).StartsWith(filePrefix, StringComparison.OrdinalIgnoreCase));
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

        static void DrawRegionOutline(Mat canvas, HObject region, Scalar color)
        {
            if (canvas == null || canvas.Empty() || region == null || !region.IsInitialized())
                return;
            HObject contours = null;
            try
            {
                HOperatorSet.AreaCenter(region, out HTuple area, out _, out _);
                if (area == null || area.Length == 0 || area.TupleSum().D <= 0)
                    return;
                HOperatorSet.GenContourRegionXld(region, out contours, "border");
                HOperatorSet.CountObj(contours, out HTuple count);
                int width = canvas.Width;
                int height = canvas.Height;
                for (int i = 1; i <= count.I; i++)
                {
                    HOperatorSet.SelectObj(contours, out HObject one, i);
                    try
                    {
                        HOperatorSet.GetContourXld(one, out HTuple rows, out HTuple cols);
                        if (rows.Length < 2)
                            continue;
                        var points = new OpenCvSharp.Point[rows.Length];
                        for (int k = 0; k < rows.Length; k++)
                        {
                            int x = Math.Clamp((int)Math.Round(cols[k].D), 0, width - 1);
                            int y = Math.Clamp((int)Math.Round(rows[k].D), 0, height - 1);
                            points[k] = new OpenCvSharp.Point(x, y);
                        }
                        Cv2.Polylines(canvas, new[] { points }, true, color, 2, LineTypes.AntiAlias);
                    }
                    finally
                    {
                        one.Dispose();
                    }
                }
            }
            catch
            {
            }
            finally
            {
                contours?.Dispose();
            }
        }

        static void DrawBoxedText(Mat image, string text, int left, int top, Scalar textColor, Scalar boxColor,
            double scale, int thickness, bool allowUnicode = false)
        {
            if (image == null || image.Empty() || string.IsNullOrEmpty(text))
                return;
            if (allowUnicode && text.Any(character => character > 127))
            {
                DrawUnicodeBoxedText(image, text, left, top, textColor, boxColor, scale, thickness);
                return;
            }
            var size = Cv2.GetTextSize(text, HersheyFonts.HersheySimplex, scale, thickness, out int baseline);
            int pad = 3;
            int boxW = size.Width + pad * 2;
            int boxH = size.Height + baseline + pad * 2;
            if (boxW <= 1 || boxH <= 1 || image.Cols <= 1 || image.Rows <= 1)
                return;
            int x = Math.Clamp(left, 0, image.Cols - 1);
            int y = Math.Clamp(top, 0, image.Rows - 1);
            if (x + boxW > image.Cols)
                x = Math.Max(0, image.Cols - boxW);
            if (y + boxH > image.Rows)
                y = Math.Max(0, image.Rows - boxH);
            boxW = Math.Min(boxW, image.Cols - x);
            boxH = Math.Min(boxH, image.Rows - y);
            if (boxW <= 1 || boxH <= 1)
                return;
            Cv2.Rectangle(image, new OpenCvSharp.Rect(x, y, boxW, boxH), boxColor, -1);
            Cv2.PutText(image, text, new OpenCvSharp.Point(x + pad, y + pad + size.Height),
                HersheyFonts.HersheySimplex, scale, textColor, thickness, LineTypes.AntiAlias);
        }

        static void DrawUnicodeBoxedText(Mat image, string text, int left, int top, Scalar textColor, Scalar boxColor,
            double scale, int thickness)
        {
            const int padding = 3;
            const Drawing.Imaging.PixelFormat format = Drawing.Imaging.PixelFormat.Format24bppRgb;
            using var font = new Drawing.Font(Drawing.SystemFonts.MessageBoxFont.FontFamily, (float)(scale * 28),
                thickness > 1 ? Drawing.FontStyle.Bold : Drawing.FontStyle.Regular, Drawing.GraphicsUnit.Pixel);
            using var measurement = new Drawing.Bitmap(1, 1, format);
            using var measurementGraphics = Drawing.Graphics.FromImage(measurement);
            var textSize = measurementGraphics.MeasureString(text, font);
            int width = Math.Min((int)Math.Ceiling(textSize.Width) + padding * 2, image.Cols);
            int height = Math.Min((int)Math.Ceiling(textSize.Height) + padding * 2, image.Rows);
            int x = Math.Clamp(left, 0, image.Cols - width);
            int y = Math.Clamp(top, 0, image.Rows - height);

            using var label = new Drawing.Bitmap(width, height, format);
            using (var graphics = Drawing.Graphics.FromImage(label))
            using (var brush = new Drawing.SolidBrush(ToDrawingColor(textColor)))
            {
                graphics.Clear(ToDrawingColor(boxColor));
                graphics.TextRenderingHint = Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                graphics.DrawString(text, font, brush, padding, padding);
            }

            var pixels = label.LockBits(new Drawing.Rectangle(0, 0, width, height),
                Drawing.Imaging.ImageLockMode.ReadOnly, format);
            try
            {
                using var labelView = new Mat(height, width, MatType.CV_8UC3, pixels.Scan0, pixels.Stride);
                using var destination = image[new OpenCvSharp.Rect(x, y, width, height)];
                labelView.CopyTo(destination);
            }
            finally
            {
                label.UnlockBits(pixels);
            }

            static Drawing.Color ToDrawingColor(Scalar bgr) => Drawing.Color.FromArgb((int)bgr.Val2, (int)bgr.Val1, (int)bgr.Val0);
        }

        static Scalar BgrFromHex(string hex, Scalar fallback)
        {
            if (string.IsNullOrWhiteSpace(hex))
                return fallback;
            string s = hex.Trim();
            if (s.StartsWith("#"))
                s = s.Substring(1);
            if (s.Length != 6)
                return fallback;
            if (!byte.TryParse(s.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r)
                || !byte.TryParse(s.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g)
                || !byte.TryParse(s.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
                return fallback;
            return new Scalar(b, g, r);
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
