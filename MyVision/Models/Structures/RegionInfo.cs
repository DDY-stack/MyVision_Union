using HalconDotNet;
using ImTools;
using Models.Structures;
using MyVision.Models.Personalized;
using MyVision.Views;
using OnnxLibary;
using OnnxLibary.Yolo;
using OpenCvSharp;
using UnsupervisedModel;
using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.DirectoryServices.ActiveDirectory;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows;
using static HalconDotNet.HDrawingObject;

namespace MyVision.Models.Structures
{
    public class RegionInfo:BindableBase
    {
        public string RegionKey { get; set; } = Guid.NewGuid().ToString("N");
        private int index = 0;
        /// <summary>
        /// 区域序号
        /// </summary>
        public int Index
        {
            get { return index; }
            set { SetProperty(ref index, value); }
        }
        private string name = "工作区域";
        /// <summary>
        /// 区域名称
        /// </summary>
        public string Name
        {  
            get { return name; }
            set { SetProperty(ref name, value); }
        }

        private ObservableCollection<RoiInfo> regionRois = new ObservableCollection<RoiInfo>();
        /// <summary>
        /// 组成工作区域的ROI列表
        /// </summary>
        public ObservableCollection<RoiInfo> RegionRois
        {
            get { return regionRois; }
            set { SetProperty(ref regionRois, value); }
        }

        private ObservableCollection<RoiInfo> reduceRois = new ObservableCollection<RoiInfo>();
        /// <summary>
        /// 屏蔽的区域ROI列表（屏蔽区域坐标是相对工作区域的坐标，不对应原图像坐标！！！！！！）
        /// </summary>
        public ObservableCollection<RoiInfo> ReduceRois
        {
            get { return reduceRois; }
            set { SetProperty(ref reduceRois, value); }
        }

        private List<string> imageId = new List<string> { "0" };
        /// <summary>
        /// 作用图片ID
        /// </summary>
        public List<string> ImageId
        {
            get { return imageId; }
            set { SetProperty(ref imageId, value); }
        }

        private int modeIndex = 0;
        /// <summary>
        /// 运行模式索引 0：图片采集 1：模型推理 2：模板匹配 3：脚本函数 4：图像差分 5：AI抓边
        /// </summary>
        public int ModeIndex
        {
            get { return modeIndex; }
            set
            {
                if (SetProperty(ref modeIndex, value) && value != 4)
                    ImageDiffInfo?.ClearCache();
            }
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

        private PersonalizedConfig personalizedConfig = new PersonalizedConfig();
        /// <summary>
        /// 个性化配置
        /// </summary>
        public PersonalizedConfig PersonalizedConfig
        {
            get { return personalizedConfig; }
            set { SetProperty(ref personalizedConfig, value); }
        }

        #region 采图模式参数
        private string saveFilePath = $"{AppDomain.CurrentDomain.BaseDirectory}SaveImages";
        /// <summary>
        /// 图片保存文件夹
        /// </summary>
        public string SaveFilePath
        {
            get { return saveFilePath; }
            set { SetProperty(ref saveFilePath, value); }
        }

        private bool isBMP = true;
        /// <summary>
        /// 是否保存为BMP格式
        /// </summary>
        public bool IsBMP
        {
            get { return isBMP; }
            set { SetProperty(ref isBMP, value); }
        }

        private bool isPNG = false;
        /// <summary>
        /// 是否保存为PNG格式
        /// </summary>
        public bool IsPNG
        {
            get { return isPNG; }
            set { SetProperty(ref isPNG, value); }
        }

        private bool isJPG = false;
        /// <summary>
        /// 是否保存为JPG格式
        /// </summary>
        public bool IsJPG
        {
            get { return isJPG; }
            set { SetProperty(ref isJPG, value); }
        }

        private bool isJPG100 = false;
        /// <summary>
        /// 是否保存为无损JPG格式
        /// </summary>
        public bool IsJPG100
        {
            get { return isJPG100; }
            set { SetProperty(ref isJPG100, value); }
        }
        #endregion

        private DeepLearningInfo deepLearningInfo = new();
        /// <summary>
        /// 深度学习模式类
        /// </summary>
        public DeepLearningInfo DeepLearningInfo
        {
            get { return deepLearningInfo; }
            set { SetProperty(ref deepLearningInfo, value); }
        }

        private TemplateMatchingInfo templateMatchingInfo = new();
        /// <summary>
        /// 模板匹配模式类
        /// </summary>
        public TemplateMatchingInfo TemplateMatchingInfo
        {
            get { return templateMatchingInfo; }
            set { SetProperty(ref templateMatchingInfo, value); }
        }

        private HdevProcedureInfo hdevProcedureInfo = new();
        /// <summary>
        /// 模板匹配模式类
        /// </summary>
        public HdevProcedureInfo HdevProcedureInfo
        {
            get { return hdevProcedureInfo; }
            set { SetProperty(ref hdevProcedureInfo, value); }
        }

        private ImageDiffInfo imageDiffInfo = new();
        /// <summary>
        /// 图像差分
        /// </summary>
        public ImageDiffInfo ImageDiffInfo
        {
            get { return imageDiffInfo; }
            set
            {
                if (!ReferenceEquals(imageDiffInfo, value))
                    imageDiffInfo?.ClearCache();
                SetProperty(ref imageDiffInfo, value);
            }
        }


        [JsonIgnore]
        public HObject Region=new HObject();

        [JsonIgnore]
        public int X1 = 0;
        [JsonIgnore]
        public int Y1 = 0;
        [JsonIgnore]
        public int X2 = 0;
        [JsonIgnore]
        public int Y2 = 0;

        [JsonIgnore]
        public HObject ReduceRegion = new HObject();

        [JsonIgnore]
        public HObject FinalRegion = new HObject();

        static readonly object SaveImagePartLock = new object();

        /// <summary>
        /// 旧工程把 ViTPose 放在模型推理(AlgorithmIndex=3)下，打开时迁到抓边工具。
        /// </summary>
        public void NormalizeMode()
        {
            if (ModeIndex == 1 && DeepLearningInfo.AlgorithmIndex == 3)
                ModeIndex = 5;
            if (ModeIndex == 5 && !DeepLearningInfo.IsGrabEdgeAlgorithm)
                DeepLearningInfo.AlgorithmIndex = 3;
        }

        public bool IsGrabEdge => ModeIndex == 5
            || (ModeIndex == 1 && DeepLearningInfo != null && DeepLearningInfo.IsGrabEdgeAlgorithm);

        public void Init(ProcessInfo processInfo = null, bool throwOnError = false)
        {
            NormalizeMode();
            if (ModeIndex == 0)
            {

            }
            else if (ModeIndex == 1 || ModeIndex == 5)
            {
                DeepLearningInfo.Init();
            }
            else if(ModeIndex == 2)
            {
                TemplateMatchingInfo.Init(throwOnError);
            }
            else if(ModeIndex == 3)
            {

            }
            else if (ModeIndex == 4)
            {
                ImageDiffInfo.Init(processInfo);
            }
        }

        /// <summary>
        /// 参数预览只裁切工作区域，不应用屏蔽区，也不修改运行时区域和坐标。
        /// 当前图像没有有效交集时返回未初始化对象，参数窗口仍可打开。
        /// </summary>
        public HObject GetConfigurationImage(HObject sourceImage) => GetConfigurationImage(sourceImage, out _);

        internal HObject GetConfigurationImage(HObject sourceImage,
            out (int Row, int Column, int Width, int Height) previewSource)
        {
            previewSource = default;
            if (sourceImage == null || !sourceImage.IsInitialized()
                || RegionRois == null || RegionRois.Count == 0)
                return new HObject();

            HOperatorSet.CountObj(sourceImage, out HTuple imageCount);
            using (imageCount)
            {
                if (imageCount.I != 1)
                    return new HObject();
            }

            using var workRegion = UnionRegion(RegionRois.ToList());
            HOperatorSet.GetDomain(sourceImage, out HObject domain);
            using (domain)
            {
                HOperatorSet.Intersection(workRegion, domain, out HObject workInImage);
                using (workInImage)
                {
                    HOperatorSet.AreaCenter(workInImage, out HTuple area, out HTuple row, out HTuple col);
                    using (area)
                    using (row)
                    using (col)
                    {
                        // IsInitialized 不代表区域有像素；空交集不能传给 CropDomain。
                        if (area.Length == 0)
                            return new HObject();
                        using HTuple totalArea = area.TupleSum();
                        if (totalArea.D <= 0)
                            return new HObject();
                    }

                    // The preview origin is the top-left of the domain actually passed to CropDomain.
                    HOperatorSet.SmallestRectangle1(workInImage, out HTuple firstRow, out HTuple firstCol,
                        out HTuple lastRow, out HTuple lastCol);
                    using (firstRow) using (firstCol) using (lastRow) using (lastCol)
                    {
                        HOperatorSet.GetImageSize(sourceImage, out HTuple width, out HTuple height);
                        using (width) using (height)
                            previewSource = (firstRow.I, firstCol.I, width.I, height.I);
                    }

                    HOperatorSet.ReduceDomain(sourceImage, workInImage, out HObject reducedImage);
                    using (reducedImage)
                    {
                        HOperatorSet.CropDomain(reducedImage, out HObject preview);
                        return preview;
                    }
                }
            }
        }

        //裁剪区域内图像，同时生成region
        public HObject GetImagePart(HObject Image)
        {
            Region.Dispose();
            ReduceRegion.Dispose();
            Region = UnionRegion(RegionRois.ToList());
            ReduceRegion = UnionRegion(ReduceRois.ToList());

            HOperatorSet.GetDomain(Image, out HObject domain);
            HOperatorSet.Intersection(Region, domain, out HObject regionInImage);
            Region.Dispose();
            Region = regionInImage;
            domain.Dispose();

            HOperatorSet.SmallestRectangle1(Region, out HTuple row1, out HTuple col1, out HTuple row2, out HTuple col2);
            Y1 = row1.I;
            X1 = col1.I;
            Y2 = row2.I;
            X2 = col2.I;

            int width = X2 - X1 + 1;
            int height = Y2 - Y1 + 1;
            if (width <= 0 || height <= 0)
            {
                HOperatorSet.GenEmptyObj(out HObject empty);
                return empty;
            }

            HOperatorSet.MoveRegion(ReduceRegion, out HObject regionMoved, row1, col1);
            FinalRegion.Dispose();
            HOperatorSet.Difference(Region, regionMoved, out FinalRegion);
            regionMoved.Dispose();

            HOperatorSet.CropPart(Image, out HObject cropped, row1, col1, width, height);
            HOperatorSet.MoveRegion(FinalRegion, out HObject maskInCrop, -row1, -col1);
            HOperatorSet.GenRectangle1(out HObject cropRect, 0, 0, height - 1, width - 1);
            HOperatorSet.Difference(cropRect, maskInCrop, out HObject invalid);
            cropRect.Dispose();
            HOperatorSet.AreaCenter(invalid, out HTuple invalidArea, out _, out _);
            if (invalidArea.Length > 0 && invalidArea.D > 0)
            {
                PaintFill(cropped, invalid, out HObject painted);
                cropped.Dispose();
                cropped = painted;
            }
            invalid.Dispose();
            HOperatorSet.ReduceDomain(cropped, maskInCrop, out HObject imagePart);
            cropped.Dispose();
            maskInCrop.Dispose();
            return imagePart;
        }

        /// <summary>
        /// 从本次运行的原图裁切 NG 小图；灰色填充仅作用于保存图，不改变检测图或区域状态。
        /// </summary>
        public HObject GetNgImagePart(HObject sourceImage, bool fillMaskGray)
        {
            if (sourceImage == null || !sourceImage.IsInitialized())
                throw new InvalidOperationException("NG裁剪图的原图无效。");

            using var workRegion = UnionRegion(RegionRois.ToList());
            HOperatorSet.GetDomain(sourceImage, out HObject domain);
            using (domain)
            {
                HOperatorSet.Intersection(workRegion, domain, out HObject workInImage);
                using (workInImage)
                {
                    HOperatorSet.SmallestRectangle1(workInImage, out HTuple row1, out HTuple col1, out HTuple row2, out HTuple col2);
                    using (row1)
                    using (col1)
                    using (row2)
                    using (col2)
                    {
                        if (row1.Length == 0 || col1.Length == 0 || row2.Length == 0 || col2.Length == 0)
                            throw new InvalidOperationException("NG工作区域不在图像内。");

                        int width = col2.I - col1.I + 1;
                        int height = row2.I - row1.I + 1;
                        if (width <= 0 || height <= 0)
                            throw new InvalidOperationException("NG工作区域尺寸无效。");

                        HOperatorSet.CropPart(sourceImage, out HObject cropped, row1, col1, width, height);
                        if (!fillMaskGray || ReduceRois == null || ReduceRois.Count == 0)
                            return cropped;

                        try
                        {
                            // 屏蔽坐标本来就在工作区域裁切图内，保存时无需平移。
                            using var reduce = UnionRegion(ReduceRois.ToList());
                            PaintFill(cropped, reduce, out HObject painted);
                            return painted;
                        }
                        finally
                        {
                            cropped.Dispose();
                        }
                    }
                }
            }
        }

        /// <summary>
        /// 区域参数窗口里的图已经是工作区域裁切图，把屏蔽区涂掉后再给工具用。
        /// </summary>
        public HObject ApplyReduceOnCroppedImage(HObject crop)
        {
            if (crop == null || !crop.IsInitialized())
            {
                HOperatorSet.GenEmptyObj(out HObject empty);
                return empty;
            }
            HOperatorSet.CopyImage(crop, out HObject copy);
            if (ReduceRois == null || ReduceRois.Count == 0)
                return copy;

            HObject reduce = UnionRegion(ReduceRois.ToList());
            HOperatorSet.AreaCenter(reduce, out HTuple area, out _, out _);
            if (area.Length == 0 || area.D < 1)
            {
                reduce.Dispose();
                return copy;
            }

            PaintFill(copy, reduce, out HObject painted);
            copy.Dispose();
            reduce.Dispose();
            HOperatorSet.FullDomain(painted, out HObject search);
            painted.Dispose();
            return search;
        }

        static void PaintFill(HObject image, HObject region, out HObject painted)
        {
            HOperatorSet.CountChannels(image, out HTuple channels);
            using (channels)
            using (var gray = new HTuple(Enumerable.Repeat(114, Math.Max(1, channels.I)).ToArray()))
                HOperatorSet.PaintRegion(region, image, out painted, gray, "fill");
        }

        //保存图片，命名格式：{SaveFilePath}/{yyyyMMdd}/{imageID}/{imageID}_{序号}.{ext}
        public void SaveImagePart(HObject imagePart, string imageID)
        {
            if (string.IsNullOrWhiteSpace(imageID) || imagePart == null || !imagePart.IsInitialized())
                return;

            var (format, extension) = GetSaveImageFormat();

            lock (SaveImagePartLock)
            {
                Directory.CreateDirectory(SaveFilePath);
                string dateDir = Path.Combine(SaveFilePath, DateTime.Now.ToString("yyyyMMdd"));
                Directory.CreateDirectory(dateDir);

                string folderName = SanitizeImageIdFolderName(imageID);
                string saveDir = Path.Combine(dateDir, folderName);
                Directory.CreateDirectory(saveDir);

                string prefix = $"{imageID}_";
                int maxNumber = 0;

                var files = Directory.GetFiles(saveDir, "*.*", SearchOption.TopDirectoryOnly)
                    .Where(s => s.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                             || s.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                             || s.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                             || s.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase));

                foreach (var file in files)
                {
                    string fileName = Path.GetFileNameWithoutExtension(file);
                    if (!fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string suffix = fileName.Substring(prefix.Length);
                    if (int.TryParse(suffix, out int currentNumber) && currentNumber > maxNumber)
                        maxNumber = currentNumber;
                }

                int nextNumber = maxNumber + 1;
                string savePath = Path.Combine(saveDir, $"{imageID}_{nextNumber}.{extension}");
                HOperatorSet.WriteImage(imagePart, format, 114, savePath);
            }
        }

        /// <summary>
        /// 根据采图格式选项返回 Halcon WriteImage 参数（format, 扩展名, quality）
        /// </summary>
        (string format, string extension) GetSaveImageFormat()
        {
            if (IsJPG100)
                return ("jpeg 100", "jpg");
            if (IsJPG)
                return ("jpeg", "jpg");
            if (IsPNG)
                return ("png", "png");
            return ("bmp", "bmp");
        }

        static string SanitizeImageIdFolderName(string imageId)
        {
            if (string.IsNullOrWhiteSpace(imageId))
                return "_";

            var invalid = Path.GetInvalidFileNameChars();
            var sanitized = new string(imageId.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray());
            return string.IsNullOrWhiteSpace(sanitized) ? "_" : sanitized;
        }

        public HObject UnionRegion(List<RoiInfo> rois)
        {
            HObject[] regions = new HObject[rois.Count];
            HObject regUnion = null;
            try
            {
                if(rois.Count == 0)
                {
                    HOperatorSet.GenEmptyObj(out HObject emptyRegion);
                    return emptyRegion;
                }
                for (int i=0;i<rois.Count;i++)
                {
                    if (rois[i].HasPaintedRegion)
                    {
                        regions[i] = rois[i].CreatePaintedRegion();
                        continue;
                    }
                    switch (rois[i].RoiType)
                    {
                        case HDrawingObjectType.RECTANGLE1:
                            HOperatorSet.GenRectangle1(out regions[i], rois[i].RoiData[0], rois[i].RoiData[1], rois[i].RoiData[2], rois[i].RoiData[3]);
                            break;

                        case HDrawingObjectType.RECTANGLE2:
                            HOperatorSet.GenRectangle2(out regions[i], rois[i].RoiData[0], rois[i].RoiData[1], rois[i].RoiData[2], rois[i].RoiData[3], rois[i].RoiData[4]);
                            break;

                        case HDrawingObjectType.CIRCLE:
                            HOperatorSet.GenCircle(out regions[i], rois[i].RoiData[0], rois[i].RoiData[1], rois[i].RoiData[2]);
                            break;

                        case HDrawingObjectType.ELLIPSE:
                            HOperatorSet.GenEllipse(out regions[i], rois[i].RoiData[0], rois[i].RoiData[1], rois[i].RoiData[2], rois[i].RoiData[3], rois[i].RoiData[4]);
                            break;

                        case HDrawingObjectType.XLD_CONTOUR:
                            HOperatorSet.GenRegionPolygonFilled(out regions[i], rois[i].RoiData.Take(rois[i].RoiData.Count/2).ToArray(), rois[i].RoiData.Skip(rois[i].RoiData.Count / 2).ToArray());
                            break;
                    }
                }
                regUnion = regions[0];
                regions[0] = null;
                for (int i = 1; i < regions.Length; i++)
                {
                    HOperatorSet.Union2(regUnion, regions[i], out HObject combined);
                    regUnion.Dispose();
                    regUnion = combined;
                    regions[i].Dispose();
                    regions[i] = null;
                }
                HObject result = regUnion;
                regUnion = null;
                return result;
            }
            catch (Exception ex)
            {
                throw new Exception(ex.Message);
            }
            finally
            {
                regUnion?.Dispose();
                foreach (HObject region in regions)
                    region?.Dispose();
            }
        }

        //还原工作区域内计算的结果（信箱缩放逆变换：张量坐标 → 裁剪区 → 整图）
        public void Restore(ref List<OnnxResult> datas)
        {
            if (datas.Count == 0)
                return;

            int cropW = X2 - X1 + 1;
            int cropH = Y2 - Y1 + 1;
            var (scale, _, _) = DeepLearningInfo.GetLetterboxParams(
                cropW, cropH, DeepLearningInfo.yolo.tensorW, DeepLearningInfo.yolo.tensorH);

            for (int i = 0; i < datas.Count; i++)
            {
                var temp = datas[i].basic;
                temp.X1 = (float)(temp.X1 / scale + X1);
                temp.Y1 = (float)(temp.Y1 / scale + Y1);
                temp.X2 = (float)(temp.X2 / scale + X1);
                temp.Y2 = (float)(temp.Y2 / scale + Y1);
                datas[i].basic = temp;

                if (DeepLearningInfo.ModelTask == ModelTask.segment)
                    RestoreMaskToBboxSize(datas[i]);
            }
        }

        /// <summary>
        /// 无监督结果已在裁切图像素坐标上，只需平移到整图；Yolo 等仍走 letterbox 逆变换。
        /// </summary>
        public void Restore1(ref List<OnnxResult> datas)
        {
            if (datas.Count == 0)
                return;

            bool unsupervised = DeepLearningInfo.AlgorithmIndex == 1
                || DeepLearningInfo.AlgorithmIndex == 2
                || DeepLearningInfo.IsGrabEdgeAlgorithm;

            if (unsupervised)
            {
                for (int i = 0; i < datas.Count; i++)
                {
                    var temp = datas[i].basic;
                    temp.X1 += X1;
                    temp.Y1 += Y1;
                    temp.X2 += X1;
                    temp.Y2 += Y1;
                    datas[i].basic = temp;
                    if (datas[i].pose != null)
                    {
                        for (int p = 0; p < datas[i].pose.Length; p++)
                        {
                            datas[i].pose[p].X += X1;
                            datas[i].pose[p].Y += Y1;
                        }
                    }
                    RestoreMaskToBboxSize(datas[i]);
                }
                return;
            }

            int cropW = X2 - X1 + 1;
            int cropH = Y2 - Y1 + 1;
            var (scale, _, _) = DeepLearningInfo.GetLetterboxParams(
                cropW, cropH, DeepLearningInfo.OnnxModel.tensorW, DeepLearningInfo.OnnxModel.tensorH);

            for (int i = 0; i < datas.Count; i++)
            {
                var temp = datas[i].basic;
                temp.X1 = (float)(temp.X1 / scale + X1);
                temp.Y1 = (float)(temp.Y1 / scale + Y1);
                temp.X2 = (float)(temp.X2 / scale + X1);
                temp.Y2 = (float)(temp.Y2 / scale + Y1);
                datas[i].basic = temp;
                RestoreMaskToBboxSize(datas[i]);
            }
        }

        static void RestoreMaskToBboxSize(OnnxResult result)
        {
            if (result.mask == null || result.mask.Empty())
                return;

            int maskW = Math.Max(1, (int)Math.Round(result.basic.X2 - result.basic.X1));
            int maskH = Math.Max(1, (int)Math.Round(result.basic.Y2 - result.basic.Y1));
            if (result.mask.Width == maskW && result.mask.Height == maskH)
                return;

            Cv2.Resize(result.mask, result.mask, new OpenCvSharp.Size(maskW, maskH));
        }

        public List<OnnxResult> RunDeepLearning(HObject imagePart, double pixelResolution = 1)
        {
            if (DeepLearningInfo.AlgorithmIndex == 0)
            {
                if (DeepLearningInfo.IsClassification)
                {
                    var input = DeepLearningInfo.HObjectToDenseTensor(imagePart);
                    var classifications = DeepLearningInfo.yolo.Predict(input, Array.Empty<float>());
                    foreach (var classification in classifications)
                    {
                        var result = classification.basic;
                        result.X1 = X1;
                        result.Y1 = Y1;
                        result.X2 = X2;
                        result.Y2 = Y2;
                        classification.basic = result;
                    }
                    return classifications;
                }

                var rois = DeepLearningInfo.InferRois?.Where(r => r.IsValid()).OrderBy(r => r.Index).ToList();
                if (rois != null && rois.Count > 0)
                    return RunYoloInferRois(imagePart, pixelResolution);

                var tensor = DeepLearningInfo.HObjectToDenseTensor(imagePart);
                var datas = DeepLearningInfo.yolo.Predict(
                    tensor, DeepLearningInfo.LabelInfoList.Select(l => l.Confidence).ToArray(), DeepLearningInfo.IOU);
                Restore(ref datas);
                DeepLearningInfo.PostprocessYolo(imagePart, ref datas, pixelResolution, X1, Y1);
                return datas;
            }
            else
            {
                var tensor = DeepLearningInfo.HObjectToDenseTensor(imagePart);
                HOperatorSet.GetImageSize(imagePart, out HTuple partW, out HTuple partH);
                if (DeepLearningInfo.OnnxModel is PatchCore patchCore)
                {
                    patchCore.SourceW = partW.I;
                    patchCore.SourceH = partH.I;
                }
                else if (DeepLearningInfo.OnnxModel is EfficientAD efficientAD)
                {
                    efficientAD.SourceW = partW.I;
                    efficientAD.SourceH = partH.I;
                }

                var datas = DeepLearningInfo.OnnxModel.Predict(tensor,DeepLearningInfo.Processor,DeepLearningInfo.IntraOpNumThreads);
                Restore1(ref datas);
                if (!DeepLearningInfo.IsGrabEdgeAlgorithm)
                    DeepLearningInfo.Filtering(ref datas, pixelResolution);
                return datas;
            }
        }

        List<OnnxResult> RunYoloInferRois(HObject imagePart, double pixelResolution)
        {
            var rois = DeepLearningInfo.InferRois?.Where(r => r.IsValid()).OrderBy(r => r.Index).ToList();
            var all = new List<OnnxResult>();
            if (rois == null)
                return all;
            foreach (var roi in rois)
            {
                if (!TryGetInferSubImage(imagePart, roi, out HObject subPart, out int sx, out int sy, out int sw, out int sh))
                    continue;
                try
                {
                    var tensor = DeepLearningInfo.HObjectToDenseTensor(subPart);
                    var datas = DeepLearningInfo.yolo.Predict(
                        tensor, DeepLearningInfo.LabelInfoList.Select(l => l.Confidence).ToArray(), DeepLearningInfo.IOU);
                    RestoreSub(ref datas, sx, sy, sw, sh);
                    all.AddRange(datas);
                }
                finally
                {
                    subPart?.Dispose();
                }
            }
            DeepLearningInfo.PostprocessYolo(imagePart, ref all, pixelResolution, X1, Y1);
            return all;
        }

        bool TryGetInferSubImage(HObject imagePart, YoloInferRoi inferRoi, out HObject subPart, out int sx, out int sy, out int sw, out int sh)
        {
            subPart = null;
            sx = sy = sw = sh = 0;
            HObject inferReg = null;
            try
            {
                inferReg = UnionRegion(new List<RoiInfo> { inferRoi.ToRoiInfo() });
                HOperatorSet.SmallestRectangle1(inferReg, out HTuple row1, out HTuple col1, out HTuple row2, out HTuple col2);
                sx = col1.I;
                sy = row1.I;
                sw = col2.I - col1.I + 1;
                sh = row2.I - row1.I + 1;
                if (sw <= 0 || sh <= 0)
                    return false;

                HOperatorSet.CropPart(imagePart, out subPart, row1, col1, sw, sh);
                HOperatorSet.MoveRegion(inferReg, out HObject inferInCrop, -row1, -col1);
                HObject reduce = UnionRegion(ReduceRois.ToList());
                HOperatorSet.Difference(inferInCrop, reduce, out HObject valid);
                inferInCrop.Dispose();
                reduce.Dispose();
                HOperatorSet.AreaCenter(valid, out HTuple area, out _, out _);
                if (area.Length == 0 || area.D < 1)
                {
                    valid.Dispose();
                    subPart.Dispose();
                    subPart = null;
                    return false;
                }

                HOperatorSet.GetDomain(subPart, out HObject domain);
                HOperatorSet.Difference(domain, valid, out HObject invalid);
                domain.Dispose();
                valid.Dispose();
                HOperatorSet.AreaCenter(invalid, out HTuple invalidArea, out _, out _);
                if (invalidArea.Length > 0 && invalidArea.D > 0)
                {
                    HOperatorSet.CountChannels(subPart, out HTuple channels);
                    HTuple gray = new HTuple();
                    int n = Math.Max(1, channels.I);
                    for (int c = 0; c < n; c++)
                        gray = gray.TupleConcat(114);
                    HOperatorSet.PaintRegion(invalid, subPart, out HObject painted, gray, "fill");
                    subPart.Dispose();
                    subPart = painted;
                }
                invalid.Dispose();
                return true;
            }
            catch
            {
                subPart?.Dispose();
                subPart = null;
                return false;
            }
            finally
            {
                inferReg?.Dispose();
            }
        }

        void RestoreSub(ref List<OnnxResult> datas, int subX, int subY, int subW, int subH)
        {
            if (datas.Count == 0)
                return;
            var (scale, _, _) = DeepLearningInfo.GetLetterboxParams(
                subW, subH, DeepLearningInfo.yolo.tensorW, DeepLearningInfo.yolo.tensorH);
            for (int i = 0; i < datas.Count; i++)
            {
                var temp = datas[i].basic;
                temp.X1 = (float)(temp.X1 / scale + subX + X1);
                temp.Y1 = (float)(temp.Y1 / scale + subY + Y1);
                temp.X2 = (float)(temp.X2 / scale + subX + X1);
                temp.Y2 = (float)(temp.Y2 / scale + subY + Y1);
                datas[i].basic = temp;
                if (DeepLearningInfo.ModelTask == ModelTask.segment)
                    RestoreMaskToBboxSize(datas[i]);
            }
        }
        public TemplateMatchResult RunTemplateMatching(HObject image)
        {
            if (image == null || !image.IsInitialized())
                return TemplateMatchingInfo.Find(image);

            // 屏蔽区已涂掉；补全 domain，避免带洞的搜索区导致形状匹配找不到。
            HOperatorSet.FullDomain(image, out HObject search);
            try
            {
                return TemplateMatchingInfo.Find(search);
            }
            finally
            {
                search.Dispose();
            }
        }

        public (bool, HObject, HObject, HObject) RunHdevProcedure(HObject imagePart)
        {
            var (result, green, red, blue) = HdevProcedureInfo.RunHDevProcedure(imagePart);
            HOperatorSet.MoveRegion(green, out green, Y1, X1);
            HOperatorSet.MoveRegion(red, out red, Y1, X1);
            HOperatorSet.MoveRegion(blue, out blue, Y1, X1);
            return (result, green, red, blue);
        }

        public (bool, HObject) RunImageDiff(HObject imagePart)
        {
            HObject templatePart = null;
            try
            {
                HOperatorSet.GenEmptyObj(out HObject empty);
                HObject templateSource = ImageDiffInfo.TemplateImage;
                if (templateSource == null || !templateSource.IsInitialized())
                    return (false, empty);

                templatePart = GetImagePart(templateSource);
                var (result, red) = ImageDiffInfo.RunImageDiff(templatePart, imagePart, templateSource, Y1, X1);
                if (red != null && red.IsInitialized())
                {
                    HOperatorSet.CountObj(red, out HTuple number);
                    if (number.I > 0)
                    {
                        HOperatorSet.MoveRegion(red, out HObject redMoved, Y1, X1);
                        red.Dispose();
                        empty.Dispose();
                        return (result, redMoved);
                    }
                }
                red?.Dispose();
                return (result, empty);
            }
            finally
            {
                templatePart?.Dispose();
            }
        }
    }
    public class RoiInfo : BindableBase
    {
        private bool isReduce = false;
        /// <summary>
        /// 是否是屏蔽的ROI
        /// </summary>
        public bool IsReduce
        {
            get { return isReduce; }
            set { SetProperty(ref isReduce, value); }
        }

        private HDrawingObjectType roiType = 0;
        /// <summary>
        /// ROI类型
        /// </summary>
        public HDrawingObjectType RoiType
        {
            get { return roiType; }
            set { SetProperty(ref roiType, value); }
        }

        private List<double> roiData = new List<double>();
        /// <summary>
        /// ROI信息
        /// </summary>
        public List<double> RoiData
        {
            get { return roiData; }
            set { SetProperty(ref roiData, value); }
        }

        private RegionRunInfo paintedRegion;
        /// <summary>
        /// 涂抹屏蔽区的像素游程，使用工作区域裁切图内的坐标；保留孔洞和断开的区域。
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public RegionRunInfo PaintedRegion
        {
            get { return paintedRegion; }
            set
            {
                if (SetProperty(ref paintedRegion, value))
                    RaisePropertyChanged(nameof(HasPaintedRegion));
            }
        }

        [JsonIgnore]
        public bool HasPaintedRegion => PaintedRegion != null;

        [JsonIgnore]
        public HDrawingObject DrawingObject = null;
        public RoiInfo() { }
        public RoiInfo(bool isReduce, HDrawingObject hDrawingObject)
        {
            IsReduce = isReduce;
            DrawingObject = hDrawingObject;
        }
        public RoiInfo(bool isReduce, HDrawingObjectType roiType, List<double> roiData, HDrawingObject hDrawingObject)
        {
            IsReduce = isReduce;
            RoiType = roiType;
            RoiData = roiData;
            DrawingObject=hDrawingObject;
        }

        public static RoiInfo FromPaintedRegion(HObject region)
        {
            var roiInfo = new RoiInfo { IsReduce = true, PaintedRegion = new RegionRunInfo() };
            if (region == null || !region.IsInitialized())
                return roiInfo;

            HOperatorSet.CountObj(region, out HTuple count);
            using (count)
            {
                if (count.I == 0)
                    return roiInfo;
            }

            HOperatorSet.Union1(region, out HObject normalized);
            using (normalized)
            {
                HOperatorSet.GetRegionRuns(normalized, out HTuple rows, out HTuple columnBegin, out HTuple columnEnd);
                using (rows)
                using (columnBegin)
                using (columnEnd)
                {
                    roiInfo.PaintedRegion = new RegionRunInfo
                    {
                        Rows = rows.ToLArr().Select(value => checked((int)value)).ToArray(),
                        ColumnBegin = columnBegin.ToLArr().Select(value => checked((int)value)).ToArray(),
                        ColumnEnd = columnEnd.ToLArr().Select(value => checked((int)value)).ToArray()
                    };
                }
            }
            return roiInfo;
        }

        public HObject CreatePaintedRegion()
        {
            if (!HasPaintedRegion)
                throw new InvalidOperationException("ROI 不包含涂抹屏蔽区。");
            var runs = PaintedRegion;
            if (runs.Rows == null || runs.ColumnBegin == null || runs.ColumnEnd == null
                || runs.Rows.Length != runs.ColumnBegin.Length || runs.Rows.Length != runs.ColumnEnd.Length)
                throw new InvalidOperationException("涂抹屏蔽区的像素游程数据不完整。");

            for (int i = 0; i < runs.Rows.Length; i++)
            {
                if (runs.ColumnBegin[i] > runs.ColumnEnd[i])
                    throw new InvalidOperationException("涂抹屏蔽区的像素游程范围无效。");
            }
            if (runs.Rows.Length == 0)
            {
                HOperatorSet.GenEmptyRegion(out HObject empty);
                return empty;
            }

            using HTuple rows = new HTuple(runs.Rows);
            using HTuple columnBegin = new HTuple(runs.ColumnBegin);
            using HTuple columnEnd = new HTuple(runs.ColumnEnd);
            HOperatorSet.GenRegionRuns(out HObject region, rows, columnBegin, columnEnd);
            return region;
        }

        public static bool TryFromDrawingObject(HDrawingObject drawingObject, out RoiInfo roiInfo)
        {
            roiInfo = null;
            if (drawingObject == null)
                return false;
            var type = drawingObject.GetDrawingObjectParams("type");
            var data = new List<double>();
            HDrawingObjectType roiType;
            switch (type.S)
            {
                case "rectangle1":
                    roiType = HDrawingObjectType.RECTANGLE1;
                    data.Add(drawingObject.GetDrawingObjectParams("row1"));
                    data.Add(drawingObject.GetDrawingObjectParams("column1"));
                    data.Add(drawingObject.GetDrawingObjectParams("row2"));
                    data.Add(drawingObject.GetDrawingObjectParams("column2"));
                    break;
                case "rectangle2":
                    roiType = HDrawingObjectType.RECTANGLE2;
                    data.Add(drawingObject.GetDrawingObjectParams("row"));
                    data.Add(drawingObject.GetDrawingObjectParams("column"));
                    data.Add(drawingObject.GetDrawingObjectParams("phi"));
                    data.Add(drawingObject.GetDrawingObjectParams("length1"));
                    data.Add(drawingObject.GetDrawingObjectParams("length2"));
                    break;
                case "circle":
                    roiType = HDrawingObjectType.CIRCLE;
                    data.Add(drawingObject.GetDrawingObjectParams("row"));
                    data.Add(drawingObject.GetDrawingObjectParams("column"));
                    data.Add(drawingObject.GetDrawingObjectParams("radius"));
                    break;
                case "ellipse":
                    roiType = HDrawingObjectType.ELLIPSE;
                    data.Add(drawingObject.GetDrawingObjectParams("row"));
                    data.Add(drawingObject.GetDrawingObjectParams("column"));
                    data.Add(drawingObject.GetDrawingObjectParams("phi"));
                    data.Add(drawingObject.GetDrawingObjectParams("radius1"));
                    data.Add(drawingObject.GetDrawingObjectParams("radius2"));
                    break;
                case "xld":
                case "xld_contour":
                    roiType = HDrawingObjectType.XLD_CONTOUR;
                    data.AddRange(drawingObject.GetDrawingObjectParams("row").DArr);
                    data.AddRange(drawingObject.GetDrawingObjectParams("column").DArr);
                    break;
                default:
                    return false;
            }
            roiInfo = new RoiInfo(false, roiType, data, drawingObject);
            return true;
        }

        public HDrawingObject CreateDrawingObject()
        {
            if (HasPaintedRegion)
                throw new InvalidOperationException("涂抹屏蔽区请通过涂抹编辑器修改。");
            if (RoiData == null || RoiData.Count == 0)
                throw new InvalidOperationException("ROI 数据为空。");
            switch (RoiType)
            {
                case HDrawingObjectType.RECTANGLE1:
                    return HDrawingObject.CreateDrawingObject(HDrawingObjectType.RECTANGLE1, RoiData[0], RoiData[1], RoiData[2], RoiData[3]);
                case HDrawingObjectType.RECTANGLE2:
                    return HDrawingObject.CreateDrawingObject(HDrawingObjectType.RECTANGLE2, RoiData[0], RoiData[1], RoiData[2], RoiData[3], RoiData[4]);
                case HDrawingObjectType.CIRCLE:
                    return HDrawingObject.CreateDrawingObject(HDrawingObjectType.CIRCLE, RoiData[0], RoiData[1], RoiData[2]);
                case HDrawingObjectType.ELLIPSE:
                    return HDrawingObject.CreateDrawingObject(HDrawingObjectType.ELLIPSE, RoiData[0], RoiData[1], RoiData[2], RoiData[3], RoiData[4]);
                case HDrawingObjectType.XLD_CONTOUR:
                    return HDrawingObject.CreateDrawingObject(
                        HDrawingObjectType.XLD_CONTOUR,
                        RoiData.Take(RoiData.Count / 2).ToArray(),
                        RoiData.Skip(RoiData.Count / 2).ToArray());
                default:
                    throw new InvalidOperationException("不支持的 ROI 类型。");
            }
        }
    }

    public class RegionRunInfo
    {
        public int[] Rows { get; set; } = Array.Empty<int>();
        public int[] ColumnBegin { get; set; } = Array.Empty<int>();
        public int[] ColumnEnd { get; set; } = Array.Empty<int>();
    }
}
