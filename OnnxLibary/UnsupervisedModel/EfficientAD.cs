using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OnnxLibary;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace UnsupervisedModel
{
    public class EfficientAD : IOnnxBase, IDisposable
    {
        [JsonIgnore]
        private InferenceSession? inferenceSession;
        [JsonIgnore]
        private string? inputName;
        public int tensorH { get; set; }
        public int tensorW { get; set; }
        public bool Standardization { get; set; }
        public float AnomalyScore { get; set; }
        public float AnomalyArea { get; set; }

        public ObservableCollection<AnomalyThresholdRoi> ScoreRois { get; set; } = new();

        [JsonIgnore]
        public int SourceW { get; set; }

        [JsonIgnore]
        public int SourceH { get; set; }

        [JsonIgnore]
        public DenseTensor<float>? LastHeatmap { get; set; }

        public bool LoadModel(string modelPath, int Processor, int IntraOpNumThreads)
        {
            using SessionOptions options = OnnxSessionOptions.Create(Processor, IntraOpNumThreads);
            inferenceSession = new InferenceSession(modelPath, options);
            inputName = inferenceSession.InputNames.First();
            tensorH = inferenceSession.InputMetadata[inputName].Dimensions[2];
            tensorW = inferenceSession.InputMetadata[inputName].Dimensions[3];
            // 与 Python configs/efficient_ad.yaml 一致：动态维时外面 stretch 到 256
            if (tensorH <= 0) tensorH = 256;
            if (tensorW <= 0) tensorW = 256;
            // 导出 ONNX 常已含 ImageNet 归一化；默认只 /255
            Standardization = false;
            return true;
        }

        public void Dispose()
        {
            inferenceSession?.Dispose();
            inferenceSession = null;
        }

        public List<OnnxResult> Predict(DenseTensor<float> ImageTensor, int Processor, int IntraOpNumThreads)
        {
            if (inferenceSession == null)
                return new List<OnnxResult>();

            IReadOnlyCollection<NamedOnnxValue> container = new List<NamedOnnxValue>
            {
                NamedOnnxValue.CreateFromTensor(inputName, ImageTensor)
            };
            using var runResults = inferenceSession.Run(container);
            var heatmap = OnnxHelper.ExtractAnomalyMap(runResults);
            if (heatmap == null)
                return new List<OnnxResult>();

            // 保留网络输出分辨率（Python 为 256），显示时再 INTER_LINEAR 拉到原图
            LastHeatmap = OnnxHelper.CloneHeatmap(heatmap);
            heatmap = LastHeatmap;

            int sw = SourceW > 0 ? SourceW : (ImageTensor.Dimensions.Length >= 4 ? ImageTensor.Dimensions[3] : 0);
            int sh = SourceH > 0 ? SourceH : (ImageTensor.Dimensions.Length >= 4 ? ImageTensor.Dimensions[2] : 0);

            ScoreRois ??= new ObservableCollection<AnomalyThresholdRoi>();
            bool hasValidRoi = ScoreRois.Any(r => r.HasRegion);
            // 与 vis.binary_mask 一致：无阈值时先 normalize 再线性放大后 Otsu
            DenseTensor<float> mapForSeg;
            if (!hasValidRoi && AnomalyScore <= 0f)
                mapForSeg = OnnxHelper.MapStretchHeatmapToSource(
                    OnnxHelper.NormalizeHeatmapPython(heatmap), sw, sh);
            else
                mapForSeg = OnnxHelper.MapStretchHeatmapToSource(heatmap, sw, sh);

            if (!hasValidRoi)
                return OnnxHelper.BuildAnomalySegmentResult(mapForSeg, AnomalyScore);

            return OnnxHelper.BuildAnomalySegmentResult(mapForSeg, AnomalyScore, ScoreRois);
        }
    }
}
