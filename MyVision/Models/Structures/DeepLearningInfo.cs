using HalconDotNet;
using HslCommunication.Profinet.OpenProtocol;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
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

        private bool isSelected = false;
        /// <summary>
        /// 是否选中（全局模型用）
        /// </summary>
        public bool IsSelected
        {
            get { return isSelected; }
            set { SetProperty(ref isSelected, value); }
        }

        private string timestamp = "";
        /// <summary>
        /// 唯一标识符（时间戳，全局模型用）
        /// </summary>
        public string Timestamp
        {
            get { return timestamp; }
            set { SetProperty(ref timestamp, value); }
        }

        private string modelPath = "";
        /// <summary>
        /// 模型路径
        /// </summary>
        public string ModelPath
        {
            get { return modelPath; }
            set { SetProperty(ref modelPath, value); }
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
        /// 模型类型(detect/segment)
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
            set { SetProperty(ref algorithmIndex, value); }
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
            if (inference.ModelMetadata.CustomMetadataMap.ContainsKey("task"))
            {
                ModelTask = (ModelTask)Enum.Parse(typeof(ModelTask), inference.ModelMetadata.CustomMetadataMap["task"], true);
            }
            if (inference.ModelMetadata.CustomMetadataMap.ContainsKey("version"))
            {
                var match = Regex.Match(inference.ModelMetadata.CustomMetadataMap["description"], @"YOLO(\d+)", RegexOptions.IgnoreCase);
                var ver = inference.ModelMetadata.CustomMetadataMap["description"].Substring(16, 2);
                if(ver == "v8" || ver == "11")
                    Version = "yolov8|yolov11";
                else if (match.Groups[1].Value == "26")
                    if(inference.ModelMetadata.CustomMetadataMap["end2end"] == "True")
                        Version = "yolo26";
                    else
                        Version = "yolov8|yolov11";
            }
            switch (ModelTask)
            {
                case ModelTask.detect:
                    yolo = new YoloDetect(inference, Version);
                    break;
                case ModelTask.segment:
                    yolo = new YoloSegment(inference, Version);
                    break;
                default:
                    return false;
            }
            ModelPath = modelPath;
            ModelName = Path.GetFileName(modelPath);
            if (yolo.labels.Count() == LabelInfoList.Count())
            {
                for (int i = 0; i < yolo.labels.Count(); i++)
                {
                    if (LabelInfoList[i].Name != yolo.labels[i])
                    {
                        LabelInfoList[i] = new LabelInfo(yolo.labels[i]);
                    }
                }
                if (LabelInfoList.Count == 0)
                {
                    for (int i = 0; i < yolo.labels.Count(); i++)
                    {
                        LabelInfoList.Add(new LabelInfo(yolo.labels[i]));
                    }
                }
            }
            else
            {
                LabelInfoList.Clear();
                for (int i = 0; i < yolo.labels.Count(); i++)
                {
                    LabelInfoList.Add(new LabelInfo(yolo.labels[i]));
                }
            }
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
                    SetDisplayMetrics(data[i], LabelInfoList[label], pixelResolution);
                    bool IsNG = true;
                    if (LabelInfoList[label].IsLengthThreshold)
                    {
                        if (data[i].basic.DisplayLength < LabelInfoList[label].LengthThreshold)
                            IsNG = false;
                    }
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
            bool needLength = label.IsLengthThreshold;
            bool needArea = label.IsAreaThreshold || label.IsSegAreaThreshold;
            var copy = item.basic;
            copy.DisplayLength = 0;
            copy.DisplayNum = 0;
            bool useMask = (ModelTask == ModelTask.segment || AlgorithmIndex == 1 || AlgorithmIndex == 2)
                && item.mask != null && !item.mask.Empty();
            if (useMask)
            {
                if (needLength)
                    copy.DisplayLength = (float)ComputeSegLength(item, pixelResolution);
                if (needArea)
                    copy.DisplayNum = (float)(Cv2.CountNonZero(item.mask) * pixelResolution * pixelResolution);
            }
            else
            {
                double w = item.basic.X2 - item.basic.X1;
                double h = item.basic.Y2 - item.basic.Y1;
                if (needLength)
                    copy.DisplayLength = (float)(Math.Sqrt(w * w + h * h) * pixelResolution);
                if (needArea)
                    copy.DisplayNum = (float)(w * h * pixelResolution * pixelResolution);
            }
            item.basic = copy;
        }

        double ComputeSegLength(OnnxResult item, double pixelResolution)
        {
            using var binary = new Mat();
            Cv2.Threshold(item.mask, binary, 0, 255, ThresholdTypes.Binary);
            Cv2.FindContours(binary, out OpenCvSharp.Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            if (contours == null || contours.Length == 0)
            {
                double w = item.basic.X2 - item.basic.X1;
                double h = item.basic.Y2 - item.basic.Y1;
                return Math.Sqrt(w * w + h * h) * pixelResolution;
            }
            double maxLen = 0;
            foreach (var contour in contours)
            {
                if (contour.Length < 2)
                    continue;
                if (contour.Length >= 5)
                {
                    var rect = Cv2.MinAreaRect(contour);
                    maxLen = Math.Max(maxLen, Math.Max(rect.Size.Width, rect.Size.Height));
                }
                else
                {
                    var box = Cv2.BoundingRect(contour);
                    maxLen = Math.Max(maxLen, Math.Sqrt(box.Width * box.Width + box.Height * box.Height));
                }
            }
            return maxLen * pixelResolution;
        }

        public string BuildResultLabelMessage(OnnxResult data)
        {
            var label = LabelInfoList[data.basic.Label];
            var parts = new List<string> { label.LabelName };
            if (label.IsLengthThreshold)
                parts.Add($"{data.basic.DisplayLength:0.0000}mm");
            if (label.IsAreaThreshold || label.IsSegAreaThreshold)
                parts.Add($"{data.basic.DisplayNum:0.0000}mm*mm");
            parts.Add($"{data.basic.Confidence:0.00}");
            return string.Join("_", parts);
        }

        public void DisplayYoloResult(List<OnnxResult> results, MyHSmartWindowControlWPF window,
            HObject originalImage = null, int cropX = 0, int cropY = 0)
        {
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
        public void ConvertMasksToRegions(HSmartWindowControlWPF window, List<OnnxResult> dataList)
        {
            foreach (var data in dataList)
            {
                if (LabelInfoList[(int)data.basic.Label].IsDraw)
                {
                    Mat mask = data.mask; // 0/1 二值 mask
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
                return grayView.Clone().CvtColor(ColorConversionCodes.GRAY2BGR);
            }

            HOperatorSet.GetImagePointer3(image, out HTuple ptrR, out HTuple ptrG, out HTuple ptrB, out _, out _, out _);
            using var rView = new Mat(height, width, MatType.CV_8UC1, (IntPtr)ptrR.IP);
            using var gView = new Mat(height, width, MatType.CV_8UC1, (IntPtr)ptrG.IP);
            using var bView = new Mat(height, width, MatType.CV_8UC1, (IntPtr)ptrB.IP);
            var bgr = new Mat();
            Cv2.Merge(new Mat[] { bView.Clone(), gView.Clone(), rView.Clone() }, bgr);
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

        void DisplayVitPoseKeypoints(List<OnnxResult> results, MyHSmartWindowControlWPF window)
        {
            if (window?.HalconWindow == null || results == null)
                return;
            var vit = onnxModel as VitPose;
            double radius = 2;
            foreach (var data in results)
            {
                if (data.pose == null || data.pose.Length == 0)
                    continue;
                var selected = vit != null
                    ? vit.SelectPoints(data.pose)
                    : data.pose.Select((p, i) => (Index: i + 1, Point: p))
                        .Where(t => IsFinitePoint(t.Point)).ToList();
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
