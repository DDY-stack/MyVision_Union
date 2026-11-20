using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ConstrainedExecution;
using System.Text;
using System.Threading.Tasks;
using static System.Formats.Asn1.AsnWriter;

namespace OnnxLibary.Yolo
{
    public class YoloDetect : IYoloBase, IDisposable
    {
        private InferenceSession inferenceSession;
        private string inputName;
        public int tensorH { get; set; }//张量第三维，代表图像高度
        public int tensorW { get; set; }//张量第四维，代表图像宽度

        public string[] labels { get; set; }
        public string version { get; set; }

        public YoloDetect(InferenceSession inferenceSession, string ver)
        {
            this.inferenceSession = inferenceSession;
            inputName = inferenceSession.InputNames.First();//images
            if (!inferenceSession.ModelMetadata.CustomMetadataMap.ContainsKey("names"))
            {
                throw new Exception("模型缺少标签，请检查是否为yolo模型");
            }
            labels = OnnxHelper.SplitLabels(inferenceSession.ModelMetadata.CustomMetadataMap["names"]);
            tensorH = inferenceSession.InputMetadata[inputName].Dimensions[2];
            tensorW = inferenceSession.InputMetadata[inputName].Dimensions[3];
            version = ver;
        }

        public void Dispose()
        {
            inferenceSession?.Dispose();
            inferenceSession = null;
        }

        public List<OnnxResult> Predict(DenseTensor<float> ImageTensor, float[] confidences, float iouThreshold)
        {
            IReadOnlyCollection<NamedOnnxValue> container = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(inputName, ImageTensor) };
            var results = inferenceSession.Run(container).ToArray();
            var output0 = results.First().AsTensor<float>() as DenseTensor<float>;
            var data = ConfidenceFiltering(output0, confidences);
            var nmsdata = OnnxHelper.DoNMS(data, iouThreshold);
            return nmsdata;
        }

        /// <summary>
        /// 置信度过滤
        /// </summary>
        /// <param name="output"></param>
        /// <param name="confidences"></param>
        /// <param name="Version"></param>
        /// <returns></returns>
        List<OnnxResult> ConfidenceFiltering(DenseTensor<float> output, float[] confidences)
        {
            List<OnnxResult> resultList = new List<OnnxResult>(100);
            if (version == "yolov8|yolov11")
            {
                // 获取维度信息
                int numClasses = confidences.Length;
                int anchors = output.Dimensions[2]; // 例如 8400

                // 【核心优化】直接获取底层连续内存，避免多维索引开销
                ReadOnlySpan<float> span = output.Buffer.Span;

                // 遍历所有的锚框 (Anchors)
                for (int a = 0; a < anchors; a++)
                {
                    float maxConf = 0f;
                    int maxLabel = -1;

                    // 1. 找出当前框中，得分最高的类别
                    for (int c = 0; c < numClasses; c++)
                    {
                        // 内存偏移公式：(4个坐标 + 当前类别索引) * 总锚框数 + 当前锚框索引
                        int classPtr = (4 + c) * anchors + a;
                        float conf = span[classPtr];

                        if (conf > maxConf)
                        {
                            maxConf = conf;
                            maxLabel = c;
                        }
                    }

                    // 2. 将最高得分与你传入的特定类别阈值进行对比
                    if (maxLabel != -1 && maxConf > confidences[maxLabel])
                    {
                        // 3. 提取坐标 (按内存步长读取)
                        float cx = span[0 * anchors + a];
                        float cy = span[1 * anchors + a];
                        float w = span[2 * anchors + a];
                        float h = span[3 * anchors + a];

                        // 4. 封装并存入列表
                        resultList.Add(new OnnxResult
                        {
                            basic = new ResultDataBasic
                            {
                                X1 = cx - w / 2,
                                Y1 = cy - h / 2,
                                X2 = cx + w / 2,
                                Y2 = cy + h / 2,
                                Label = maxLabel,
                                Confidence = maxConf,
                            },
                        });
                    }
                }
            }
            else if (version == "yolo26")
            {
                // 假设张量形状为 [1, 300, 6]
                int maxDetections = output.Dimensions[1]; // 300
                int elementsPerBox = output.Dimensions[2]; // 6 (坐标4 + 置信度1 + 类别索引1)

                ReadOnlySpan<float> span = output.Buffer.Span;

                // 直接遍历这 300 个框
                for (int i = 0; i < maxDetections; i++)
                {
                    // 计算当前框在内存中的基础偏移量 (步长为 6)
                    int ptr = i * elementsPerBox;

                    // 提取置信度 (索引 4)
                    float conf = span[ptr + 4];

                    // 提取类别索引 (索引 5)
                    // 注意：模型输出的通常是 float，强制转换为 int 即可
                    int classId = (int)span[ptr + 5];

                    if (conf < confidences[classId])
                    {
                        continue; // 低于阈值直接跳过，不用读坐标和类别了
                    }

                    // 提取坐标 (索引 0~3)
                    // 假设模型输出的是左上角、右下角坐标 (x1, y1, x2, y2)
                    float x1 = span[ptr + 0];
                    float y1 = span[ptr + 1];
                    float x2 = span[ptr + 2];
                    float y2 = span[ptr + 3];


                    // 封装结果
                    resultList.Add(new OnnxResult
                    {
                        basic = new ResultDataBasic
                        {
                            X1 = x1,
                            Y1 = y1,
                            X2 = x2,
                            Y2 = y2,
                            Confidence = conf,
                            Label = classId
                        }
                    });
                }
            }
            return resultList;
        }

    }
}
