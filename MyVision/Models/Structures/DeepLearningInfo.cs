using HalconDotNet;
using HslCommunication.Profinet.OpenProtocol;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using MyVision.Models.Tools;
using MyVision.Views;
using OnnxLibary;
using OnnxLibary.Yolo;
using OpenCvSharp;
using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using UnsupervisedModel;
using static System.Runtime.InteropServices.Marshalling.IIUnknownCacheStrategy;

namespace MyVision.Models.Structures
{
    public class DeepLearningInfo:BindableBase
    {
        private static readonly float[] ImageNetMean = { 0.485f, 0.456f, 0.406f };
        private static readonly float[] ImageNetStd = { 0.229f, 0.224f, 0.225f };

        private string modelPath = "";
        /// <summary>
        /// 模型路径
        /// </summary>
        public string ModelPath
        {
            get { return modelPath; }
            set { SetProperty(ref modelPath, value); }
        }

        private bool isEncryptedModel;
        /// <summary>HRNet 抓边模型是否使用加密格式。</summary>
        public bool IsEncryptedModel
        {
            get => isEncryptedModel;
            set => SetProperty(ref isEncryptedModel, value);
        }

        private string modelName = "";
        /// <summary>
        /// 模型名称
        /// </summary>
        public string ModelName
        {
            get { return modelName; }
            set { SetProperty(ref modelName, value); }
        }

        private ModelTask modelTask = ModelTask.detect;
        /// <summary>
        /// 模型类型(detect/segment/classify)
        /// </summary>
        public ModelTask ModelTask
        {
            get { return modelTask; }
            set { SetProperty(ref modelTask, value); }
        }

        private string version = "yolov8|yolov11";
        /// <summary>
        /// 模型版本 yolov8|yolov11  yolo26
        /// </summary>
        public string Version
        {
            get { return version; }
            set { SetProperty(ref version, value); }
        }

        private int processor = 0;
        /// <summary>
        /// 处理器。0=CPU，其余为 DirectML 设备号 + 1（与 DXGI 枚举一致）。
        /// </summary>
        public int Processor
        {
            get { return processor; }
            set { SetProperty(ref processor, value); }
        }

        private bool isTensorRT = false;
        /// <summary> 
        /// 是否启用TensorRT加速
        /// </summary>
        public bool IsTensorRT
        {
            get { return isTensorRT; }
            set { SetProperty(ref isTensorRT, value); }
        }

        private int intraOpNumThreads = 4;
        /// <summary>
        /// 当前模型会话占用cpu线程数量
        /// </summary>
        public int IntraOpNumThreads
        {
            get { return intraOpNumThreads; }
            set { SetProperty(ref intraOpNumThreads, value); }
        }

        private int interpolation = 0;
        /// <summary>
        /// 图片插值方式 0:最近邻插值 1:双线性插值 2:双三次插值 3:抗锯齿插值
        /// </summary>
        public int Interpolation
        {
            get { return interpolation; }
            set { SetProperty(ref interpolation, value); }
        }

        private int algorithmIndex = 0;
        /// <summary>
        /// 模型算法 0:Yolo 1:PatchCore 2:EfficientAD 3:ViTPose（AI抓边） 4:HRNet曲线热图（AI抓边）
        /// </summary>
        public int AlgorithmIndex
        {
            get { return algorithmIndex; }
            set { SetProperty(ref algorithmIndex, value, () => RaisePropertyChanged(nameof(IsClassification))); }
        }

        public bool IsGrabEdgeAlgorithm => AlgorithmIndex == 3 || AlgorithmIndex == 4;
        #region Yolo
        private float iou = 0.3f;
        /// <summary>
        /// 交并比
        /// </summary>
        public float IOU
        {
            get { return iou; }
            set { SetProperty(ref iou, value); }
        }

        private string expectedClassName;
        /// <summary>分类模型期望输出的类别。为空时只显示分类结果。</summary>
        public string ExpectedClassName
        {
            get => expectedClassName;
            set => SetProperty(ref expectedClassName, value);
        }

        [JsonIgnore]
        public bool IsClassification => AlgorithmIndex == 0 && yolo is YoloClassify;

        private bool isBeautyNeedlePatch;
        /// <summary>启用美容针贴的断针长度后处理；旧配置默认关闭。</summary>
        public bool IsBeautyNeedlePatch
        {
            get => isBeautyNeedlePatch;
            set => SetProperty(ref isBeautyNeedlePatch, value);
        }

        private int beautyNeedleLabelIndex;
        /// <summary>需要测量的模型类别序号，从0开始。</summary>
        public int BeautyNeedleLabelIndex
        {
            get => beautyNeedleLabelIndex;
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(value), "美容针瑕疵序号不能小于0。");
                SetProperty(ref beautyNeedleLabelIndex, value);
            }
        }

        private double beautyNeedleLengthThreshold;
        /// <summary>轴向断针长度NG阈值（mm），大于等于此值判NG。</summary>
        public double BeautyNeedleLengthThreshold
        {
            get => beautyNeedleLengthThreshold;
            set
            {
                if (!double.IsFinite(value) || value < 0)
                    throw new ArgumentOutOfRangeException(nameof(value), "断针长度阈值必须是大于等于0的有限数值。");
                SetProperty(ref beautyNeedleLengthThreshold, value);
            }
        }

        private double beautyNeedleDirectionAngle = NeedleGeometryConstraints.DefaultDirectionDegrees;
        /// <summary>固定针尖方向角：图像向右0°、向下90°、向上为负。</summary>
        public double BeautyNeedleDirectionAngle
        {
            get => beautyNeedleDirectionAngle;
            set
            {
                ValidateNeedleAngle(value, -180, 180, "固定方向角");
                SetProperty(ref beautyNeedleDirectionAngle, value);
            }
        }

        private double beautyNeedleAxisTolerance = NeedleGeometryConstraints.DefaultAxisToleranceDegrees;
        public double BeautyNeedleAxisTolerance
        {
            get => beautyNeedleAxisTolerance;
            set
            {
                ValidateNeedleAngle(value, 0, 45, "中心线角度容差");
                SetProperty(ref beautyNeedleAxisTolerance, value);
            }
        }

        private double beautyNeedleTipAngle = NeedleGeometryConstraints.DefaultTipAngleDegrees;
        public double BeautyNeedleTipAngle
        {
            get => beautyNeedleTipAngle;
            set
            {
                ValidateNeedleAngle(value, 10, 150, "针尖夹角");
                SetProperty(ref beautyNeedleTipAngle, value);
            }
        }

        private double beautyNeedleTipAngleTolerance = NeedleGeometryConstraints.DefaultTipAngleToleranceDegrees;
        public double BeautyNeedleTipAngleTolerance
        {
            get => beautyNeedleTipAngleTolerance;
            set
            {
                ValidateNeedleAngle(value, 0, 45, "夹角容差");
                SetProperty(ref beautyNeedleTipAngleTolerance, value);
            }
        }

        static void ValidateNeedleAngle(double value, double minimum, double maximum, string name)
        {
            if (!double.IsFinite(value) || value < minimum || value > maximum)
                throw new ArgumentOutOfRangeException(nameof(value), $"{name}必须在{minimum}°至{maximum}°之间。");
        }
        private ObservableCollection<LabelInfo> labelInfoList = new ObservableCollection<LabelInfo>();
        /// <summary>
        /// 标签信息
        /// </summary>
        public ObservableCollection<LabelInfo> LabelInfoList
        {
            get { return labelInfoList; }
            set { SetProperty(ref labelInfoList, value); }
        }

        private ObservableCollection<YoloInferRoi> inferRois = new();
        /// <summary>
        /// 工作区内的推理小区域。坐标相对工作区域裁切图。
        /// </summary>
        public ObservableCollection<YoloInferRoi> InferRois
        {
            get { return inferRois; }
            set { SetProperty(ref inferRois, value); }
        }

        private YoloInferGridConfig inferGrid = new();
        /// <summary>
        /// 工作区内小区域阵列生成参数（坐标相对工作区域裁切图）。
        /// </summary>
        public YoloInferGridConfig InferGrid
        {
            get { return inferGrid; }
            set { SetProperty(ref inferGrid, value); }
        }
        #endregion

        [JsonIgnore]
        public IYoloBase? yolo;

        private IOnnxBase? onnxModel;
        public IOnnxBase? OnnxModel
        {
            get { return onnxModel; }
            set { SetProperty(ref onnxModel, value); }
        }
        public void Init()
        {
            if (AlgorithmIndex == 0)
            {
                if (!string.IsNullOrWhiteSpace(ModelPath)&& yolo == null)
                    LoadModel(ModelPath);
            }
            else
            {
                if (AlgorithmIndex == 3 && onnxModel is not VitPose)
                    OnnxModel = new VitPose();
                else if (AlgorithmIndex == 4 && onnxModel is not HrnetCurveHeatmap)
                    OnnxModel = new HrnetCurveHeatmap();
                if (onnxModel is HrnetCurveHeatmap hrnet)
                    hrnet.IsEncryptedModel = IsEncryptedModel;
                if (onnxModel != null && !string.IsNullOrWhiteSpace(ModelPath))
                    onnxModel.LoadModel(ModelPath, Processor, IntraOpNumThreads);
                if (LabelInfoList.Count == 0)
                {
                    LabelInfoList.Add(new LabelInfo(IsGrabEdgeAlgorithm ? "pose" : "NG"));
                    LabelInfoList[0].IsDraw = true;
                    if (!IsGrabEdgeAlgorithm)
                        LabelInfoList[0].IsSegAreaThreshold = true;
                }
            }
        }
        public bool LoadModel(string modelPath)
        {
            using SessionOptions options = OnnxSessionOptions.Create(Processor, IntraOpNumThreads, IsTensorRT);
            var inference = new InferenceSession(modelPath, options);
            var loadedTask = ModelTask;
            var loadedVersion = Version;
            IYoloBase loadedModel;
            try
            {
                var metadata = inference.ModelMetadata.CustomMetadataMap;
                if (metadata.TryGetValue("task", out var task))
                    loadedTask = Enum.Parse<ModelTask>(task, ignoreCase: true);

                if (loadedTask != ModelTask.classify && metadata.ContainsKey("version")
                    && metadata.TryGetValue("description", out var description))
                {
                    var match = Regex.Match(description, @"YOLO(?:v)?(\d+)", RegexOptions.IgnoreCase);
                    if (match.Groups[1].Value is "8" or "11" or "26")
                    {
                        bool endToEndYolo26 = match.Groups[1].Value == "26"
                            && metadata.TryGetValue("end2end", out var endToEnd)
                            && bool.TryParse(endToEnd, out bool enabled) && enabled;
                        loadedVersion = endToEndYolo26 ? "yolo26" : "yolov8|yolov11";
                    }
                }

                loadedModel = loadedTask switch
                {
                    ModelTask.detect => new YoloDetect(inference, loadedVersion),
                    ModelTask.segment => new YoloSegment(inference, loadedVersion),
                    ModelTask.classify => new YoloClassify(inference, loadedVersion),
                    _ => throw new InvalidDataException("不支持的 YOLO 模型任务。")
                };
            }
            catch
            {
                inference.Dispose();
                throw;
            }

            string previousExpectedClass = ExpectedClassName;
            yolo = loadedModel;
            ModelTask = loadedTask;
            Version = loadedVersion;
            ModelPath = modelPath;
            ModelName = Path.GetFileName(modelPath);
            LabelInfoList ??= new ObservableCollection<LabelInfo>();
            var names = loadedModel.labels;
            if (names.Length == LabelInfoList.Count)
            {
                for (int i = 0; i < names.Length; i++)
                {
                    if (LabelInfoList[i].Name != names[i])
                        LabelInfoList[i] = new LabelInfo(names[i]);
                }
            }
            else
            {
                LabelInfoList.Clear();
                foreach (string name in names)
                    LabelInfoList.Add(new LabelInfo(name));
            }

            if (loadedTask == ModelTask.classify)
                ExpectedClassName = Array.IndexOf(names, previousExpectedClass) >= 0 ? previousExpectedClass : null;
            RaisePropertyChanged(nameof(IsClassification));
            return true;
        }

        /// <summary>
        /// 与 HObjectToDenseTensor 信箱缩放一致：等比缩放后贴左上角，余下区域 114 填充。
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
        /// 与 Python EfficientAD.preprocess 对齐：BGR→RGB，INTER_AREA 拉伸到 tensorH×tensorW，/255，NCHW。
        /// </summary>
        static DenseTensor<float> EfficientAdToDenseTensor(HObject hImage, int tensorW, int tensorH)
        {
            if (tensorW <= 0) tensorW = 256;
            if (tensorH <= 0) tensorH = 256;

            using Mat bgr = HObjectToBgrMat(hImage);
            int hw = tensorW * tensorH;
            var tensor = new float[3 * hw];
            if (bgr.Empty())
                return new DenseTensor<float>(tensor, new[] { 1, 3, tensorH, tensorW });

            using Mat rgb = new Mat();
            Cv2.CvtColor(bgr, rgb, ColorConversionCodes.BGR2RGB);

            using Mat resized = new Mat();
            Cv2.Resize(rgb, resized, new OpenCvSharp.Size(tensorW, tensorH), 0, 0, InterpolationFlags.Area);

            Mat src = resized.IsContinuous() ? resized : resized.Clone();
            try
            {
                unsafe
                {
                    byte* p = (byte*)src.DataPointer;
                    for (int i = 0; i < hw; i++)
                    {
                        int px = i * 3;
                        tensor[i] = p[px] / 255f;
                        tensor[hw + i] = p[px + 1] / 255f;
                        tensor[2 * hw + i] = p[px + 2] / 255f;
                    }
                }
            }
            finally
            {
                if (!ReferenceEquals(src, resized))
                    src.Dispose();
            }

            return new DenseTensor<float>(tensor, new[] { 1, 3, tensorH, tensorW });
        }

        /// <summary>
        /// 将 Halcon HObject 缩放并转换为 ONNX DenseTensor
        /// </summary>
        /// <param name="hImage">输入的 Halcon 图像</param>
        /// <returns>返回 NCHW 格式的 DenseTensor</returns>
        public DenseTensor<float> HObjectToDenseTensor(HObject hImage)
        {
            if (AlgorithmIndex == 0 && yolo is YoloClassify classifier)
                return ClassificationImageToTensor(hImage, classifier.tensorW, classifier.tensorH);

            if (onnxModel is VitPose vitPose)
            {
                using var bgr = HObjectToBgrMat(hImage);
                return vitPose.BuildInput(bgr);
            }
            if (onnxModel is HrnetCurveHeatmap hrnet)
            {
                using var bgr = HObjectToBgrMat(hImage);
                return hrnet.BuildInput(bgr);
            }

            if (onnxModel is EfficientAD efficientAd)
            {
                int tw = efficientAd.tensorW > 0 ? efficientAd.tensorW : 256;
                int th = efficientAd.tensorH > 0 ? efficientAd.tensorH : 256;
                return EfficientAdToDenseTensor(hImage, tw, th);
            }

            // 图像缩放（插值）
            HOperatorSet.GetImageSize(hImage, out HTuple width1, out HTuple height1);
            int tensorW;
            int tensorH;
            if (AlgorithmIndex == 0)
            {
                tensorW = yolo.tensorW;
                tensorH = yolo.tensorH;
            }
            else
            {
                if (onnxModel.tensorW <= 0 || onnxModel.tensorH <= 0)
                {
                    onnxModel.tensorW = width1.I;
                    onnxModel.tensorH = height1.I;
                }
                tensorW = onnxModel.tensorW;
                tensorH = onnxModel.tensorH;
            }

            bool skipLetterbox = false;
            int zoomW;
            int zoomH;
            if (skipLetterbox)
            {
                zoomW = tensorW;
                zoomH = tensorH;
            }
            else
            {
                var (_, scaledW, scaledH) = GetLetterboxParams(width1.I, height1.I, tensorW, tensorH);
                zoomW = scaledW;
                zoomH = scaledH;
            }

            HObject resizedImage = new HObject();
            if (zoomW == width1.I && zoomH == height1.I)
            {
                HOperatorSet.CopyImage(hImage, out resizedImage);
            }
            else
            {
                if (Interpolation == 0)
                    HOperatorSet.ZoomImageSize(hImage, out resizedImage, zoomW, zoomH, "nearest_neighbor");
                else if (Interpolation == 1)
                    HOperatorSet.ZoomImageSize(hImage, out resizedImage, zoomW, zoomH, "bilinear");
                else if (Interpolation == 2)
                    HOperatorSet.ZoomImageSize(hImage, out resizedImage, zoomW, zoomH, "bicubic");
                else if (Interpolation == 3)
                    HOperatorSet.ZoomImageSize(hImage, out resizedImage, zoomW, zoomH, "constant");
                else
                    HOperatorSet.ZoomImageSize(hImage, out resizedImage, zoomW, zoomH, "weighted");
            }
            HOperatorSet.CountChannels(resizedImage, out HTuple channels);
            HObject resizedImage1 = resizedImage;
            if (channels.I == 1)
            {
                HOperatorSet.Compose3(resizedImage, resizedImage, resizedImage, out resizedImage1);
                resizedImage.Dispose();
            }

            HObject imageForTensor;
            if (skipLetterbox)
            {
                imageForTensor = resizedImage1;
            }
            else
            {
                HObject imageConst = new HObject();
                HOperatorSet.GenImageConst(out imageConst, "byte", tensorW, tensorH);
                HOperatorSet.GenImageProto(imageConst, out HObject imageGray, 114);
                HOperatorSet.Compose3(imageGray, imageGray, imageGray, out HObject imageBackground);
                HOperatorSet.PaintGray(resizedImage1, imageBackground, out imageForTensor);
                imageConst.Dispose();
                imageGray.Dispose();
                imageBackground.Dispose();
                resizedImage1.Dispose();
            }

            int hw = tensorW * tensorH;
            bool applyStandardization = AlgorithmIndex != 0 && onnxModel != null && onnxModel.Standardization;
            var tensor = new float[3 * hw];
            for (int c = 0; c < 3; c++)
            {
                HOperatorSet.AccessChannel(imageForTensor, out HObject channelImage, c + 1);
                HOperatorSet.GetImagePointer1(channelImage, out HTuple pointer, out HTuple type, out HTuple width, out HTuple height);
                int offset = c * hw;
                float mean = ImageNetMean[c];
                float std = ImageNetStd[c];
                if (type.S == "byte")
                {
                    unsafe
                    {
                        byte* pByte = (byte*)pointer.IP;
                        if (applyStandardization)
                        {
                            float scale = 1f / (255f * std);
                            float bias = -mean / std;
                            for (int i = 0; i < hw; i++)
                                tensor[offset + i] = pByte[i] * scale + bias;
                        }
                        else
                        {
                            for (int i = 0; i < hw; i++)
                                tensor[offset + i] = pByte[i] / 255.0f;
                        }
                    }
                }
                else if (type.S == "real")
                {
                    unsafe
                    {
                        float* p = (float*)pointer.IP;
                        if (applyStandardization)
                        {
                            for (int i = 0; i < hw; i++)
                                tensor[offset + i] = (p[i] - mean) / std;
                        }
                        else
                        {
                            for (int i = 0; i < hw; i++)
                                tensor[offset + i] = p[i];
                        }
                    }
                }
                channelImage.Dispose();
            }

            imageForTensor.Dispose();
            if (AlgorithmIndex == 0)
            {
                return new DenseTensor<float>(tensor, new int[] { 1, 3, tensorH, tensorW });
            }
            else
            {
                return new DenseTensor<float>(tensor, new int[] { 1, 3, tensorH, tensorW });
            }
        }

        private static DenseTensor<float> ClassificationImageToTensor(HObject image, int tensorW, int tensorH)
        {
            HOperatorSet.GetImageSize(image, out HTuple width, out HTuple height);
            using var imageWidth = width;
            using var imageHeight = height;
            HOperatorSet.CountChannels(image, out HTuple channelCount);
            using var channels = channelCount;
            if (channels.I is not (1 or 3))
                throw new InvalidDataException("YOLO 分类模型需要灰度或 RGB 图像。");

            HOperatorSet.GetImageType(image, out HTuple pixelType);
            using var type = pixelType;
            if (type.S is not ("byte" or "real"))
                throw new InvalidDataException("YOLO 分类模型需要 byte 或 real 类型的图像。");

            int sourceW = imageWidth.I;
            int sourceH = imageHeight.I;
            int scaledW = tensorW;
            int scaledH = tensorH;
            // 方形输入按短边等比缩放并居中裁剪，矩形输入缩放到模型尺寸。
            if (tensorW == tensorH)
            {
                int shortEdge = Math.Min(sourceW, sourceH);
                scaledW = checked((int)((long)sourceW * tensorW / shortEdge));
                scaledH = checked((int)((long)sourceH * tensorH / shortEdge));
            }

            using HObject filledImage = FillClassificationDomain(image, sourceW, sourceH, channels.I, type.S);
            HObject modelImage = filledImage ?? image;
            HObject resized = null;
            HObject cropped = null;
            try
            {
                if (scaledW != sourceW || scaledH != sourceH)
                {
                    if (type.S == "byte")
                    {
                        var resampler = new ClassificationImageResampler(sourceW, sourceH, scaledW, scaledH, tensorW, tensorH);
                        return ReadClassificationTensor(modelImage, tensorW, tensorH, channels.I, type.S, resampler);
                    }

                    string interpolation = scaledW < sourceW || scaledH < sourceH ? "weighted" : "bilinear";
                    HOperatorSet.ZoomImageSize(modelImage, out resized, scaledW, scaledH, interpolation);
                    modelImage = resized;
                }

                if (scaledW != tensorW || scaledH != tensorH)
                {
                    int top = (int)Math.Round((scaledH - tensorH) / 2.0);
                    int left = (int)Math.Round((scaledW - tensorW) / 2.0);
                    HOperatorSet.CropPart(modelImage, out cropped, top, left, tensorW, tensorH);
                    modelImage = cropped;
                }

                return ReadClassificationTensor(modelImage, tensorW, tensorH, channels.I, type.S);
            }
            finally
            {
                cropped?.Dispose();
                resized?.Dispose();
            }
        }

        private static HObject FillClassificationDomain(HObject image, int width, int height, int channels, string type)
        {
            HOperatorSet.GetDomain(image, out HObject imageDomain);
            using var domain = imageDomain;
            HOperatorSet.AreaCenter(domain, out HTuple area, out HTuple row, out HTuple column);
            using var domainArea = area;
            using var centerRow = row;
            using var centerColumn = column;
            if (domainArea.Length == 1 && domainArea.D == (long)width * height)
                return null;

            // 缩放会读取整个图像矩阵，将 ROI 外和屏蔽区填成中性灰。
            HOperatorSet.AccessChannel(image, out HObject firstChannel, 1);
            using var channel = firstChannel;
            HOperatorSet.GenImageProto(channel, out HObject grayBackground, type == "real" ? 114.0 / 255.0 : 114.0);
            using var gray = grayBackground;
            if (channels == 1)
            {
                HOperatorSet.PaintGray(image, gray, out HObject filledGray);
                return filledGray;
            }

            HOperatorSet.Compose3(gray, gray, gray, out HObject rgbBackground);
            using var rgb = rgbBackground;
            HOperatorSet.PaintGray(image, rgb, out HObject filledRgb);
            return filledRgb;
        }

        private static unsafe DenseTensor<float> ReadClassificationTensor(HObject image, int tensorW, int tensorH,
            int channels, string pixelType, ClassificationImageResampler resampler = null)
        {
            int planeSize = checked(tensorW * tensorH);
            var tensor = new float[checked(3 * planeSize)];
            for (int c = 0; c < channels; c++)
            {
                HOperatorSet.AccessChannel(image, out HObject channelImage, c + 1);
                using var channel = channelImage;
                HOperatorSet.GetImagePointer1(channel, out HTuple pointer, out HTuple type, out HTuple width, out HTuple height);
                using var pixelPointer = pointer;
                using var channelType = type;
                using var channelWidth = width;
                using var channelHeight = height;
                if (channelType.S != pixelType)
                    throw new InvalidDataException("YOLO 分类模型需要图像的各通道使用相同像素类型。");

                var destination = tensor.AsSpan(c * planeSize, planeSize);
                if (resampler != null)
                {
                    var source = new ReadOnlySpan<byte>((void*)pixelPointer.IP, checked(channelWidth.I * channelHeight.I));
                    resampler.ResizeChannel(source, destination);
                }
                else if (pixelType == "byte")
                {
                    var source = new ReadOnlySpan<byte>((void*)pixelPointer.IP, planeSize);
                    for (int i = 0; i < planeSize; i++)
                        destination[i] = source[i] / 255f;
                }
                else
                {
                    var source = new ReadOnlySpan<float>((void*)pixelPointer.IP, planeSize);
                    source.CopyTo(destination);
                }
            }

            if (channels == 1)
            {
                Array.Copy(tensor, 0, tensor, planeSize, planeSize);
                Array.Copy(tensor, 0, tensor, 2 * planeSize, planeSize);
            }
            return new DenseTensor<float>(tensor, new[] { 1, 3, tensorH, tensorW });
        }

        /// <summary>
        /// 数据过滤
        /// </summary>
        /// <param name="data"></param>
        /// <returns></returns>
        /// <exception cref="Exception"></exception>
        public void Filtering(ref List<OnnxResult> data, double pixelResolution = 1)
        {
            try
            {
                if (pixelResolution <= 0)
                    pixelResolution = 1;
                for (int i = data.Count-1; i >=0; i--)
                {
                    int label = (int)data[i].basic.Label;
                    if (label < 0 || label >= LabelInfoList.Count)
                    {
                        data.RemoveAt(i);
                        continue;
                    }
                    if (IsBeautyNeedlePatch && AlgorithmIndex == 0 && label == BeautyNeedleLabelIndex)
                    {
                        // 指定类别以实际断针长度判定，不能再用检测框的对角线/面积过滤。
                        var measured = data[i].NeedleMeasurement ??= NeedleMeasurement.Failed("未执行断针测量");
                        var metrics = data[i].basic;
                        double lengthMm = measured?.Success == true ? measured.MissingLengthPixels * pixelResolution : 0;
                        metrics.DisplayLength = measured?.Success == true
                            ? (float)lengthMm : 0;
                        metrics.DisplayNum = 0;
                        data[i].basic = metrics;
                        if (measured?.Success == true && lengthMm < BeautyNeedleLengthThreshold)
                            data.RemoveAt(i);
                        continue; // 测量失败仍保留NG，标签明确显示失败。
                    }
                    SetDisplayMetrics(data[i], LabelInfoList[label], pixelResolution);
                    double widthMm = Math.Abs(data[i].basic.X2 - data[i].basic.X1) * pixelResolution;
                    double heightMm = Math.Abs(data[i].basic.Y2 - data[i].basic.Y1) * pixelResolution;
                    var lengthSettings = LabelInfoList[label];
                    bool skeletonEnabled = lengthSettings.IsSegLengthThreshold
                        && (ModelTask == ModelTask.segment || AlgorithmIndex == 1 || AlgorithmIndex == 2);
                    bool hasLengthFilter = lengthSettings.IsWidthThreshold || lengthSettings.IsHeightThreshold || lengthSettings.IsDiagonalThreshold || skeletonEnabled;
                    // 已启用的长度条件按“或”组合：任意一项严格超过阈值才保留为 NG。
                    bool IsNG = !hasLengthFilter
                        || lengthSettings.IsWidthThreshold && widthMm > lengthSettings.WidthThreshold
                        || lengthSettings.IsHeightThreshold && heightMm > lengthSettings.HeightThreshold
                        || lengthSettings.IsDiagonalThreshold && Math.Sqrt(widthMm * widthMm + heightMm * heightMm) > lengthSettings.DiagonalThreshold
                        || skeletonEnabled && data[i].basic.DisplaySkeletonLength > lengthSettings.SegLengthThreshold;
                    if (LabelInfoList[label].IsAreaThreshold)
                    {
                        if (data[i].basic.DisplayNum < LabelInfoList[label].AreaThreshold)
                            IsNG = false;
                    }
                    if (LabelInfoList[label].IsSegAreaThreshold)
                    {
                        if(ModelTask == ModelTask.segment|AlgorithmIndex==1|AlgorithmIndex==2)
                        {
                            if (data[i].mask == null || data[i].mask.Empty())
                            {
                                data.RemoveAt(i);
                                continue;
                            }
                            if (data[i].basic.DisplayNum < LabelInfoList[label].SegAreaThreshold)
                                IsNG = false;
                        }
                    }
                    if (!IsNG)
                    {
                        data.RemoveAt(i);
                    }
                }
            }
            catch (Exception ex)
            {
                throw new Exception("过滤失败！！", ex);
            }
        }

        void SetDisplayMetrics(OnnxResult item, LabelInfo label, double pixelResolution)
        {
            bool needLength = label.IsDiagonalThreshold || label.IsWidthThreshold || label.IsHeightThreshold;
            bool needArea = label.IsAreaThreshold || label.IsSegAreaThreshold;
            var copy = item.basic;
            copy.DisplayLength = 0;
            copy.DisplaySkeletonLength = 0;
            copy.DisplayNum = 0;
            double w = Math.Abs(item.basic.X2 - item.basic.X1);
            double h = Math.Abs(item.basic.Y2 - item.basic.Y1);
            copy.DisplayWidth = w * pixelResolution;
            copy.DisplayHeight = h * pixelResolution;
            copy.DisplayDiagonal = Math.Sqrt(copy.DisplayWidth * copy.DisplayWidth + copy.DisplayHeight * copy.DisplayHeight);
            bool useMask = (ModelTask == ModelTask.segment || AlgorithmIndex == 1 || AlgorithmIndex == 2)
                && item.mask != null && !item.mask.Empty();
            if (needLength)
                copy.DisplayLength = (float)(BoxLength(w, h, label.IsDiagonalThreshold ? 0 : label.IsWidthThreshold ? 1 : 2) * pixelResolution);
            if (useMask && label.IsSegLengthThreshold)
            {
                copy.DisplaySkeletonLength = SegmentationSkeletonLength.MeasurePixels(item.mask) * pixelResolution;
                if (!needLength) copy.DisplayLength = (float)copy.DisplaySkeletonLength;
            }
            if (needArea)
            {
                copy.DisplayNum = useMask
                    ? (float)(Cv2.CountNonZero(item.mask) * pixelResolution * pixelResolution)
                    : (float)(w * h * pixelResolution * pixelResolution);
            }
            item.basic = copy;
        }

        static double BoxLength(double width, double height, int measure)
        {
            if (measure == 1)
                return width;
            if (measure == 2)
                return height;
            return Math.Sqrt(width * width + height * height);
        }

        public string BuildResultLabelMessage(OnnxResult data, bool asciiMeasurement = false)
        {
            var label = LabelInfoList[data.basic.Label];
            var parts = new List<string> { label.LabelName };
            if (data.NeedleMeasurement != null)
                parts.Add(data.NeedleMeasurement.Success
                    ? $"{(asciiMeasurement ? "break=" : "断针")}{data.basic.DisplayLength:0.0000}mm"
                    : (asciiMeasurement ? "break=FAILED" : "断针测量失败"));
            else
            {
                // 同时启用时逐项显示，避免把宽、高误认为同一个长度。
                if (label.IsDiagonalThreshold)
                    parts.Add($"{(asciiMeasurement ? "diag=" : "对角线")}{data.basic.DisplayDiagonal:0.0000}mm");
                if (label.IsWidthThreshold)
                    parts.Add($"{(asciiMeasurement ? "w=" : "宽")}{data.basic.DisplayWidth:0.0000}mm");
                if (label.IsHeightThreshold)
                    parts.Add($"{(asciiMeasurement ? "h=" : "高")}{data.basic.DisplayHeight:0.0000}mm");
                if (label.IsSegLengthThreshold && (ModelTask == ModelTask.segment || AlgorithmIndex == 1 || AlgorithmIndex == 2))
                    parts.Add($"{(asciiMeasurement ? "skeleton=" : "骨架")}{data.basic.DisplaySkeletonLength:0.0000}mm");
            }
            if (data.NeedleMeasurement == null && (label.IsAreaThreshold || label.IsSegAreaThreshold))
                parts.Add($"{data.basic.DisplayNum:0.0000}mm*mm");
            parts.Add($"{data.basic.Confidence:0.00}");
            return string.Join("_", parts);
        }

        /// <summary>结果已恢复为整图坐标；测量仍在未缩放的工作区裁切图内进行。</summary>
        public void PostprocessYolo(HObject imagePart, ref List<OnnxResult> results,
            double pixelResolution, int cropX, int cropY)
        {
            if (IsBeautyNeedlePatch)
            {
                if (BeautyNeedleLabelIndex < 0 || BeautyNeedleLabelIndex >= LabelInfoList.Count)
                    throw new InvalidOperationException("美容针瑕疵序号超出模型类别范围（序号从0开始）。");
                if (!double.IsFinite(pixelResolution) || pixelResolution <= 0)
                    throw new InvalidOperationException("美容针断针测量需要有效的像素分辨率（mm/px）。");
                var geometry = new NeedleGeometryConstraints
                {
                    DirectionDegrees = BeautyNeedleDirectionAngle,
                    AxisToleranceDegrees = BeautyNeedleAxisTolerance,
                    TipAngleDegrees = BeautyNeedleTipAngle,
                    TipAngleToleranceDegrees = BeautyNeedleTipAngleTolerance
                };
                if (!geometry.IsValid)
                    throw new InvalidOperationException("美容针角度配置无效：夹角减容差必须大于0°，夹角加容差必须小于180°。");
                HOperatorSet.GetImageSize(imagePart, out HTuple width, out HTuple height);
                using (width) using (height)
                {
                    foreach (var item in results.Where(r => r.basic.Label == BeautyNeedleLabelIndex))
                    {
                        var box = item.basic;
                        double bx = box.X1 - cropX, by = box.Y1 - cropY;
                        double bw = box.X2 - box.X1, bh = box.Y2 - box.Y1;
                        if (!double.IsFinite(bx) || !double.IsFinite(by) || !double.IsFinite(bw) || !double.IsFinite(bh)
                            || bw < 12 || bh < 12 || bx < 2 || by < 2 || bx + bw > width.I - 2 || by + bh > height.I - 2)
                        {
                            item.NeedleMeasurement = NeedleMeasurement.Failed("针体区域过小或被工作区边界截断");
                            continue;
                        }
                        int padding = (int)Math.Ceiling(Math.Max(bw, bh) * .3) + 4;
                        int left = Math.Max(0, (int)Math.Floor(bx) - padding);
                        int top = Math.Max(0, (int)Math.Floor(by) - padding);
                        int right = Math.Min(width.I, (int)Math.Ceiling(bx + bw) + padding);
                        int bottom = Math.Min(height.I, (int)Math.Ceiling(by + bh) + padding);
                        // 只转换目标附近的小图，避免每个检测框都复制整张大图。
                        HOperatorSet.CropPart(imagePart, out HObject patch, top, left, right - left, bottom - top);
                        using (patch)
                        {
                            HOperatorSet.GetImageType(patch, out HTuple imageType);
                            using (imageType)
                            {
                                if (imageType.S != "byte")
                                {
                                    item.NeedleMeasurement = NeedleMeasurement.Failed("断针测量需要8位图像");
                                    continue;
                                }
                            }
                            using Mat bgr = HObjectToBgrMat(patch);
                            item.NeedleMeasurement = BeautyNeedleInspector.Measure(bgr,
                                new Rect2d(bx - left, by - top, bw, bh), geometry).Offset(left + cropX, top + cropY);
                        }
                    }
                }
            }
            Filtering(ref results, pixelResolution);
        }

        internal bool IsClassificationOk(OnnxResult result) => string.IsNullOrEmpty(ExpectedClassName)
            || string.Equals(yolo.labels[result.basic.Label], ExpectedClassName, StringComparison.Ordinal);

        internal string BuildClassificationMessage(OnnxResult result) =>
            $"{yolo.labels[result.basic.Label]} {result.basic.Confidence:0.00}";

        public void DisplayYoloResult(List<OnnxResult> results, MyHSmartWindowControlWPF window,
            HObject originalImage = null, int cropX = 0, int cropY = 0)
        {
            if (IsClassification)
            {
                if (results.Count > 0)
                {
                    var result = results[0];
                    var halconWindow = window.HalconWindow;
                    var settings = GlobalData.Instance.sysInfo;
                    halconWindow.ConvertCoordinatesImageToWindow(result.basic.Y1, result.basic.X1,
                        out double row, out double column);
                    halconWindow.SetFont($"Arial-{settings.WindowResultSize}");
                    halconWindow.GetStringExtents("NG", out _, out int statusWidth, out int statusHeight);
                    halconWindow.SetFont($"Arial-{settings.LabelsSize}");
                    string message = BuildClassificationMessage(result);
                    halconWindow.GetStringExtents(message, out _, out int labelWidth, out int labelHeight);
                    const int statusOrigin = 10;
                    if (row < statusOrigin + statusHeight && row + labelHeight > statusOrigin
                        && column < statusOrigin + statusWidth && column + labelWidth > statusOrigin)
                        row = statusOrigin + statusHeight + 3;

                    using var parameters = new HTuple("box_color", "shadow");
                    using var values = new HTuple(IsClassificationOk(result) ? "green" : "red", "false");
                    halconWindow.DispText(message, "window", row, column, "white", parameters, values);
                }
                return;
            }

            if (AlgorithmIndex == 3 || AlgorithmIndex == 4)
            {
                DisplayVitPoseKeypoints(results, window);
                return;
            }

            if (AlgorithmIndex == 1 || AlgorithmIndex == 2)
                TryDisplayHeatmapBesideOriginal(originalImage, cropX, cropY, window);

            if (ModelTask == ModelTask.segment|AlgorithmIndex==1|AlgorithmIndex==2)
            {
                ConvertMasksToRegions(window, results);
            }
            HOperatorSet.SetColor(window.HalconWindow, GlobalData.Instance.sysInfo.BackgroundColor);
            HOperatorSet.SetDraw(window.HalconWindow, "margin");
            foreach (var data in results)
            {
                if (LabelInfoList[(int)data.basic.Label].IsDraw)
                {
                    HOperatorSet.GenRectangle1(out HObject rectangle, data.basic.Y1, data.basic.X1, data.basic.Y2, data.basic.X2);
                    window.HalconWindow.DispObj(rectangle);
                    rectangle.Dispose();
                    DisplayNeedleMeasurement(data, window.HalconWindow);
                }
            }
            foreach (var data in results)
            {
                if (LabelInfoList[(int)data.basic.Label].IsDraw)
                {
                    string message = BuildResultLabelMessage(data);
                    window.HalconWindow.SetFont($"Arial-{GlobalData.Instance.sysInfo.LabelsSize}");
                    if(GlobalData.Instance.sysInfo.LabelsPosition == 0)
                        window.HalconWindow.DispText(message, "image", data.basic.Y1, data.basic.X1,
                            new HTuple(GlobalData.Instance.sysInfo.ForegroundColor),
                            new HTuple("box_color", "shadow"),
                            new HTuple(GlobalData.Instance.sysInfo.BackgroundColor, "false"));
                    else if (GlobalData.Instance.sysInfo.LabelsPosition == 1)
                        window.HalconWindow.DispText(message, "image", data.basic.Y2, data.basic.X1,
                            new HTuple(GlobalData.Instance.sysInfo.ForegroundColor),
                            new HTuple("box_color", "shadow"),
                            new HTuple(GlobalData.Instance.sysInfo.BackgroundColor, "false"));
                }
            }
        }
        public static void DisplayNeedleMeasurement(OnnxResult data, HWindow window)
        {
            var measurement = data.NeedleMeasurement;
            if (measurement?.Success != true) return;
            window.SetColor("cyan");
            window.DispLine(measurement.UpperStart.Y, measurement.UpperStart.X,
                measurement.ExpectedTip.Y, measurement.ExpectedTip.X);
            window.DispLine(measurement.LowerStart.Y, measurement.LowerStart.X,
                measurement.ExpectedTip.Y, measurement.ExpectedTip.X);
            window.SetColor("yellow");
            window.DispLine(measurement.ActualTip.Y, measurement.ActualTip.X,
                measurement.ExpectedTip.Y, measurement.ExpectedTip.X);
            window.DispCross(measurement.ExpectedTip.Y, measurement.ExpectedTip.X, 5, 0);
            window.DispCross(measurement.ActualTip.Y, measurement.ActualTip.X, 4, 0);
            window.SetColor(GlobalData.Instance.sysInfo.BackgroundColor);
        }
        public void ConvertMasksToRegions(HSmartWindowControlWPF window, List<OnnxResult> dataList)
        {
            foreach (var data in dataList)
            {
                if (LabelInfoList[(int)data.basic.Label].IsDraw)
                {
                    Mat mask = data.mask; // 0/1 二值 mask。框太细时原型图上没有有效区域，掩膜为空。
                    if (mask == null || mask.Empty())
                        continue;
                    int maskW = mask.Cols;
                    int maskH = mask.Rows;


                    double x1 = data.basic.X1;
                    double y1 = data.basic.Y1;
                    double x2 = data.basic.X2;
                    double y2 = data.basic.Y2;

                    // --------------------------
                    // 1) 绘制红色外框
                    // --------------------------
                    HOperatorSet.GenRectangle1(out HObject rect, y1, x1, y2, x2);
                    HOperatorSet.SetDraw(window.HalconWindow, "margin");
                    HOperatorSet.SetColor(window.HalconWindow, "red");
                    HOperatorSet.DispObj(rect, window.HalconWindow);
                    rect.Dispose();

                    // --------------------------
                    // 2) Mask 转 Halcon
                    // --------------------------
                    Mat maskByte = new Mat();
                    mask.ConvertTo(maskByte, MatType.CV_8UC1, 255.0); // 0/1 -> 0/255

                    if (!maskByte.IsContinuous())
                        maskByte = maskByte.Clone();

                    IntPtr ptr = maskByte.Data;
                    HOperatorSet.GenImage1(out HObject hMask, "byte", maskW, maskH, ptr);

                    // 2.1 阈值：1~255，保证 mask=1 全部被取出
                    HOperatorSet.Threshold(hMask, out HObject region, 1, 255);

                    // 2.2 移动到整图坐标
                    HOperatorSet.MoveRegion(region, out HObject regionPlaced, y1, x1);

                    // 2.3 显示 Mask（橙色填充）
                    HOperatorSet.SetDraw(window.HalconWindow, "margin");
                    HOperatorSet.SetColor(window.HalconWindow, "orange");
                    HOperatorSet.DispObj(regionPlaced, window.HalconWindow);

                    // --------------------------
                    // 清理资源
                    // --------------------------
                    hMask.Dispose();
                    region.Dispose();
                    regionPlaced.Dispose();
                    maskByte.Dispose();
                }
            }
        }

        DenseTensor<float>? GetLastAnomalyHeatmap()
        {
            if (onnxModel is EfficientAD efficientAd)
                return efficientAd.LastHeatmap;
            if (onnxModel is PatchCore patchCore)
                return patchCore.LastHeatmap;
            return null;
        }

        void TryDisplayHeatmapBesideOriginal(HObject originalImage, int cropX, int cropY, MyHSmartWindowControlWPF window)
        {
            var heatmap = GetLastAnomalyHeatmap();
            if (heatmap == null || originalImage == null || !originalImage.IsInitialized())
                return;

            using Mat originalBgr = HObjectToBgrMat(originalImage);
            if (originalBgr.Empty())
                return;

            bool pythonJet = onnxModel is EfficientAD;
            int destW = 0, destH = 0;
            if (onnxModel is EfficientAD efficientAd)
            {
                destW = efficientAd.SourceW;
                destH = efficientAd.SourceH;
            }
            using Mat jet = OnnxHelper.HeatmapToJetBgr(heatmap, pythonJet, destW, destH);
            if (jet.Empty())
                return;

            using Mat right = originalBgr.Clone();
            right.SetTo(Scalar.All(0));
            int x = Math.Clamp(cropX, 0, Math.Max(0, right.Cols - 1));
            int y = Math.Clamp(cropY, 0, Math.Max(0, right.Rows - 1));
            int rw = Math.Min(jet.Cols, right.Cols - x);
            int rh = Math.Min(jet.Rows, right.Rows - y);
            if (rw > 0 && rh > 0)
            {
                using Mat srcRoi = jet[new OpenCvSharp.Rect(0, 0, rw, rh)];
                using Mat dstRoi = right[new OpenCvSharp.Rect(x, y, rw, rh)];
                srcRoi.CopyTo(dstRoi);
            }

            using Mat panel = new Mat();
            Cv2.HConcat(originalBgr, right, panel);
            using HObject concat = BgrMatToHObject(panel);
            if (concat == null || !concat.IsInitialized())
                return;

            HOperatorSet.DispObj(concat, window.HalconWindow);
            HOperatorSet.GetImageSize(concat, out HTuple w, out HTuple h);
            window.HalconWindow.SetPart(0, 0, h.I - 1, w.I - 1);
        }

        static Mat HObjectToBgrMat(HObject image)
        {
            HOperatorSet.GetImageSize(image, out HTuple imgW, out HTuple imgH);
            int width = imgW.I, height = imgH.I;
            HOperatorSet.CountChannels(image, out HTuple channels);
            if (channels.I == 1)
            {
                HOperatorSet.GetImagePointer1(image, out HTuple ptr, out HTuple _, out _, out _);
                using var grayView = new Mat(height, width, MatType.CV_8UC1, (IntPtr)ptr.IP);
                return grayView.CvtColor(ColorConversionCodes.GRAY2BGR);
            }

            HOperatorSet.GetImagePointer3(image, out HTuple ptrR, out HTuple ptrG, out HTuple ptrB, out _, out _, out _);
            using var rView = new Mat(height, width, MatType.CV_8UC1, (IntPtr)ptrR.IP);
            using var gView = new Mat(height, width, MatType.CV_8UC1, (IntPtr)ptrG.IP);
            using var bView = new Mat(height, width, MatType.CV_8UC1, (IntPtr)ptrB.IP);
            var bgr = new Mat();
            Cv2.Merge(new Mat[] { bView, gView, rView }, bgr);
            return bgr;
        }

        static HObject BgrMatToHObject(Mat bgr)
        {
            if (bgr.Empty())
                return new HObject();
            Mat src = bgr.IsContinuous() ? bgr : bgr.Clone();
            Cv2.Split(src, out Mat[] ch);
            try
            {
                Mat b = ch[0].IsContinuous() ? ch[0] : ch[0].Clone();
                Mat g = ch[1].IsContinuous() ? ch[1] : ch[1].Clone();
                Mat r = ch[2].IsContinuous() ? ch[2] : ch[2].Clone();
                HOperatorSet.GenImage3(out HObject rgb, "byte", src.Cols, src.Rows, r.Data, g.Data, b.Data);
                if (!ReferenceEquals(b, ch[0])) b.Dispose();
                if (!ReferenceEquals(g, ch[1])) g.Dispose();
                if (!ReferenceEquals(r, ch[2])) r.Dispose();
                if (!ReferenceEquals(src, bgr)) src.Dispose();
                return rgb;
            }
            finally
            {
                foreach (var c in ch)
                    c.Dispose();
            }
        }

        static bool IsFinitePoint(Pose p) =>
            !float.IsNaN(p.X) && !float.IsInfinity(p.X)
            && !float.IsNaN(p.Y) && !float.IsInfinity(p.Y);

        /// <summary>与窗口显示共用抓边点筛选，供结果图保存使用。</summary>
        public List<(int Index, Pose Point)> SelectGrabEdgePoints(Pose[] pose)
        {
            if (pose == null || pose.Length == 0)
                return new List<(int Index, Pose Point)>();
            if (onnxModel is VitPose vit)
                return vit.SelectPoints(pose);
            return pose.Select((p, i) => (Index: i + 1, Point: p))
                .Where(t => IsFinitePoint(t.Point)).ToList();
        }

        void DisplayVitPoseKeypoints(List<OnnxResult> results, MyHSmartWindowControlWPF window)
        {
            if (window?.HalconWindow == null || results == null)
                return;
            double radius = 2;
            foreach (var data in results)
            {
                if (data.pose == null || data.pose.Length == 0)
                    continue;
                var selected = SelectGrabEdgePoints(data.pose);
                HOperatorSet.SetColor(window.HalconWindow, "orange");
                HOperatorSet.SetDraw(window.HalconWindow, "fill");
                foreach (var (index, p) in selected)
                {
                    HOperatorSet.GenCircle(out HObject circle, p.Y, p.X, radius);
                    window.HalconWindow.DispObj(circle);
                    circle.Dispose();
                    window.HalconWindow.SetFont($"Arial-{GlobalData.Instance.sysInfo.LabelsSize}");
                    window.HalconWindow.DispText(
                        $"{index}",
                        "image",
                        p.Y - radius * 2,
                        p.X + radius,
                        new HTuple(GlobalData.Instance.sysInfo.ForegroundColor),
                        new HTuple("box_color", "shadow"),
                        new HTuple(GlobalData.Instance.sysInfo.BackgroundColor, "false"));
                }
            }
        }

        }
    public class LabelInfo : BindableBase
    {
        private string name = "名称";
        /// <summary>
        /// 名称
        /// </summary>
        public string Name
        {
            get { return name; }
            set { SetProperty(ref name, value); }
        }

        private string labelName = "映射名称";
        /// <summary>
        /// 映射名称
        /// </summary>
        public string LabelName
        {
            get { return labelName; }
            set { SetProperty(ref labelName, value); }
        }

        private bool isDraw = true;
        /// <summary>
        /// 是否标注在界面上
        /// </summary>
        public bool IsDraw
        {
            get { return isDraw; }
            set { SetProperty(ref isDraw, value); }
        }

        private float confidence = 0.5f;
        /// <summary>
        /// 置信度
        /// </summary>
        public float Confidence
        {
            get { return confidence; }
            set { SetProperty(ref confidence, value); }
        }

        private int lengthMeasure = 0;
        /// <summary>
        /// 长度计算：0 方框对角线，1 宽，2 高
        /// </summary>
        public int LengthMeasure
        {
            get { return lengthMeasure; }
            set { SetProperty(ref lengthMeasure, value < 0 || value > 2 ? 0 : value); }
        }

        private double lengthThreshold = 0;
        /// <summary>
        /// 长度阈值
        /// </summary>
        public double LengthThreshold
        {
            get { return lengthThreshold; }
            set { SetProperty(ref lengthThreshold, value); }
        }

        private bool isLengthThreshold = false;
        /// <summary>
        /// 启用长度阈值
        /// </summary>
        public bool IsLengthThreshold
        {
            get { return isLengthThreshold; }
            set { SetProperty(ref isLengthThreshold, value); }
        }

        // 新字段未保存过时，按旧版三选一配置取值；显式关闭后不再回退。
        // 保留旧字段供历史项目读取，新字段各自持久化，且不依赖 JSON 属性顺序。
        private bool? isDiagonalThreshold;
        public bool IsDiagonalThreshold
        {
            get => isDiagonalThreshold ?? (IsLengthThreshold && LengthMeasure == 0);
            set { SetProperty(ref isDiagonalThreshold, (bool?)value); }
        }

        private double? diagonalThreshold;
        public double DiagonalThreshold
        {
            get => diagonalThreshold ?? (LengthMeasure == 0 ? LengthThreshold : 0);
            set { SetProperty(ref diagonalThreshold, (double?)value); }
        }

        private bool? isWidthThreshold;
        public bool IsWidthThreshold
        {
            get => isWidthThreshold ?? (IsLengthThreshold && LengthMeasure == 1);
            set { SetProperty(ref isWidthThreshold, (bool?)value); }
        }

        private double? widthThreshold;
        public double WidthThreshold
        {
            get => widthThreshold ?? (LengthMeasure == 1 ? LengthThreshold : 0);
            set { SetProperty(ref widthThreshold, (double?)value); }
        }

        private bool? isHeightThreshold;
        public bool IsHeightThreshold
        {
            get => isHeightThreshold ?? (IsLengthThreshold && LengthMeasure == 2);
            set { SetProperty(ref isHeightThreshold, (bool?)value); }
        }

        private double? heightThreshold;
        public double HeightThreshold
        {
            get => heightThreshold ?? (LengthMeasure == 2 ? LengthThreshold : 0);
            set { SetProperty(ref heightThreshold, (double?)value); }
        }

        private double areaThreshold = 0;
        /// <summary>
        /// 面积阈值
        /// </summary>
        public double AreaThreshold
        {
            get { return areaThreshold; }
            set { SetProperty(ref areaThreshold, value); }
        }

        private bool isAreaThreshold = false;
        /// <summary>
        /// 启用面积阈值
        /// </summary>
        public bool IsAreaThreshold
        {
            get { return isAreaThreshold; }
            set { SetProperty(ref isAreaThreshold, value); }
        }

        private double segLengthThreshold;
        /// <summary>分割骨架长度阈值（mm），与标注框长宽对角线按“或”组合。</summary>
        public double SegLengthThreshold
        {
            get => segLengthThreshold;
            set => SetProperty(ref segLengthThreshold, value);
        }

        private bool isSegLengthThreshold;
        public bool IsSegLengthThreshold
        {
            get => isSegLengthThreshold;
            set => SetProperty(ref isSegLengthThreshold, value);
        }

        private double segAreaThreshold = 0;
        /// <summary>
        /// 分割面积阈值
        /// </summary>
        public double SegAreaThreshold
        {
            get { return segAreaThreshold; }
            set { SetProperty(ref segAreaThreshold, value); }
        }

        private bool isSegAreaThreshold = false;
        /// <summary>
        /// 启用面积阈值
        /// </summary>
        public bool IsSegAreaThreshold
        {
            get { return isSegAreaThreshold; }
            set { SetProperty(ref isSegAreaThreshold, value); }
        }

        private double grayThresholdL = 0;
        /// <summary>
        /// 灰度阈值下限
        /// </summary>
        public double GrayThresholdL
        {
            get { return grayThresholdL; }
            set { SetProperty(ref grayThresholdL, value); }
        }

        public LabelInfo() { }
        public LabelInfo(string name)
        {
            Name = name;
            LabelName = name;
        }
    }

    /// <summary>
    /// YOLO 工作区内的推理小区域。坐标相对工作区域裁切图。
    /// </summary>
    public class YoloInferRoi : BindableBase
    {
        private int index = 1;
        public int Index
        {
            get { return index; }
            set { SetProperty(ref index, value); }
        }

        private bool hasRegion;
        public bool HasRegion
        {
            get { return hasRegion; }
            set { SetProperty(ref hasRegion, value); }
        }

        private HDrawingObject.HDrawingObjectType roiType;
        public HDrawingObject.HDrawingObjectType RoiType
        {
            get { return roiType; }
            set { SetProperty(ref roiType, value); }
        }

        private List<double> roiData = new();
        public List<double> RoiData
        {
            get { return roiData; }
            set { SetProperty(ref roiData, value); }
        }

        public bool IsValid()
        {
            if (!HasRegion || RoiData == null || RoiData.Count == 0)
                return false;
            if (RoiType == HDrawingObject.HDrawingObjectType.RECTANGLE1 && RoiData.Count >= 4)
                return Math.Abs(RoiData[2] - RoiData[0]) > 0.5 && Math.Abs(RoiData[3] - RoiData[1]) > 0.5;
            return RoiData.Count >= 3;
        }

        public RoiInfo ToRoiInfo() => new RoiInfo(false, RoiType, RoiData, null);
    }

    /// <summary>
    /// 工作区内小区域阵列生成参数，坐标相对工作区域裁切图。
    /// </summary>
    public class YoloInferGridConfig : BindableBase
    {
        private double startX;
        public double StartX { get => startX; set => SetProperty(ref startX, value); }
        private double startY;
        public double StartY { get => startY; set => SetProperty(ref startY, value); }
        private double regionWidth = 100;
        public double RegionWidth { get => regionWidth; set => SetProperty(ref regionWidth, value); }
        private double regionHeight = 100;
        public double RegionHeight { get => regionHeight; set => SetProperty(ref regionHeight, value); }
        private double overLapWidth;
        public double OverLapWidth { get => overLapWidth; set => SetProperty(ref overLapWidth, value); }
        private double overLapHeight;
        public double OverLapHeight { get => overLapHeight; set => SetProperty(ref overLapHeight, value); }
        private int rowNum = 1;
        public int RowNum { get => rowNum; set => SetProperty(ref rowNum, value); }
        private int colNum = 1;
        public int ColNum { get => colNum; set => SetProperty(ref colNum, value); }
        private bool isDelate;
        public bool IsDelate { get => isDelate; set => SetProperty(ref isDelate, value); }
        private bool isShrink;
        public bool IsShrink { get => isShrink; set => SetProperty(ref isShrink, value); }
    }
}
