using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OnnxLibary.Yolo
{
    public sealed class YoloClassify : IYoloBase, IDisposable
    {
        private static readonly Regex NameEntry = new Regex(
            @"\G(?<id>\d+)\s*:\s*(?<quote>['""])(?<name>(?:\\.|(?!\k<quote>)[^\\])*)\k<quote>\s*(?:,\s*|$)");

        private readonly InferenceSession inferenceSession;
        private readonly string inputName;
        private readonly bool inputUsesFloat16;

        public int tensorH { get; set; }
        public int tensorW { get; set; }
        public string[] labels { get; set; }
        public string version { get; set; }

        public YoloClassify(InferenceSession inferenceSession, string version)
        {
            this.inferenceSession = inferenceSession;
            this.version = version;
            inputName = inferenceSession.InputNames.Single();

            var metadata = inferenceSession.ModelMetadata.CustomMetadataMap;
            labels = ReadClassNames(metadata);

            var input = inferenceSession.InputMetadata[inputName];
            var dimensions = input.Dimensions;
            inputUsesFloat16 = input.ElementType == typeof(Float16);
            if ((!inputUsesFloat16 && input.ElementType != typeof(float)) || dimensions.Length != 4
                || dimensions[0] > 1 || dimensions[1] != 3)
            {
                throw new InvalidDataException("YOLO 分类模型必须使用 NCHW 格式的 RGB Float32 或 Float16 输入，批次大小为 1 或动态批次。");
            }

            tensorH = dimensions[2];
            tensorW = dimensions[3];
            if ((tensorH <= 0 || tensorW <= 0) && metadata.TryGetValue("imgsz", out var imageSize))
            {
                var size = JsonSerializer.Deserialize<int[]>(imageSize);
                if (size is { Length: 2 })
                {
                    if (tensorH <= 0)
                        tensorH = size[0];
                    if (tensorW <= 0)
                        tensorW = size[1];
                }
            }

            if (tensorH <= 0 || tensorW <= 0)
                throw new InvalidDataException("无法确定 YOLO 分类模型的输入图像尺寸。");

            var output = inferenceSession.OutputMetadata[inferenceSession.OutputNames.Single()];
            var outputShape = output.Dimensions;
            if ((output.ElementType != typeof(Float16) && output.ElementType != typeof(float))
                || outputShape.Length < 1 || outputShape.Length > 2
                || (outputShape.Length == 2 && outputShape[0] > 1)
                || (outputShape[^1] > 0 && outputShape[^1] != labels.Length))
            {
                throw new InvalidDataException("YOLO 分类模型的输出必须包含每个类别的得分。");
            }
        }

        public List<OnnxResult> Predict(DenseTensor<float> imageTensor, float[] confidences, float iouThreshold)
        {
            var inputs = new[] { OnnxHelper.CreateInput(inputName, imageTensor, inputUsesFloat16) };
            using var results = inferenceSession.Run(inputs);
            var scores = OnnxHelper.AsFloatTensor(results.Single());
            if (scores.Length != labels.Length)
                throw new InvalidDataException("YOLO 分类模型输出的得分数量与类别数量不一致。");

            int bestClass = 0;
            float bestScore = float.NegativeInfinity;
            int classIndex = 0;
            foreach (float score in scores)
            {
                if (!float.IsFinite(score))
                    throw new InvalidDataException("YOLO 分类模型输出了无效的类别得分。");
                if (score > bestScore)
                {
                    bestClass = classIndex;
                    bestScore = score;
                }
                classIndex++;
            }

            return new List<OnnxResult>
            {
                new OnnxResult { basic = new ResultDataBasic { Label = bestClass, Confidence = bestScore } }
            };
        }

        public void Dispose()
        {
            inferenceSession.Dispose();
        }

        private static string[] ReadClassNames(IReadOnlyDictionary<string, string> metadata)
        {
            if (!metadata.TryGetValue("names", out var names) || names.Length < 2
                || names[0] != '{' || names[^1] != '}')
            {
                throw new InvalidDataException("YOLO 分类模型缺少类别名称（names 元数据）。");
            }

            // Ultralytics 将类别名称保存为 Python 字典字符串，键对应输出得分索引。
            string entries = names[1..^1].Trim();
            var matches = NameEntry.Matches(entries);
            if (matches.Count == 0 || matches[^1].Index + matches[^1].Length != entries.Length)
                throw new InvalidDataException("无法解析 YOLO 分类模型的类别名称。");

            var classNames = new string[matches.Count];
            foreach (Match match in matches)
            {
                if (!int.TryParse(match.Groups["id"].Value, out int index)
                    || index >= classNames.Length || classNames[index] != null)
                {
                    throw new InvalidDataException("YOLO 分类模型的类别索引必须从 0 开始连续排列。");
                }

                classNames[index] = Regex.Unescape(match.Groups["name"].Value);
            }
            return classNames;
        }
    }
}
