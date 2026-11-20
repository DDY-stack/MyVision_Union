using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OnnxLibary;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace UnsupervisedModel
{
    public class PatchCore : IOnnxBase, IDisposable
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
            Standardization = true;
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

            // 热力图 → 模型入口 → 裁 letterbox → 输入图 → 异常分数二值化 → 连通域
            int sw = SourceW > 0 ? SourceW : tensorW;
            int sh = SourceH > 0 ? SourceH : tensorH;
            heatmap = OnnxHelper.MapLetterboxHeatmapToSource(heatmap, sw, sh, tensorW, tensorH);
            LastHeatmap = OnnxHelper.CloneHeatmap(heatmap);

            ScoreRois ??= new ObservableCollection<AnomalyThresholdRoi>();
            bool hasValidRoi = ScoreRois.Any(r => r.HasRegion);
            if (!hasValidRoi)
                return OnnxHelper.BuildAnomalySegmentResult(heatmap, AnomalyScore);

            return OnnxHelper.BuildAnomalySegmentResult(heatmap, AnomalyScore, ScoreRois);
        }
    }
}
