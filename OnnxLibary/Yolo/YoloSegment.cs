using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace OnnxLibary.Yolo
{
    public class YoloSegment:IYoloBase
    {
        private InferenceSession inferenceSession;
        private string inputName;
        public string[] labels { get; set; }
        public string version { get; set; }
        public int tensorH { get; set; }//张量第三维，代表图像高度
        public int tensorW { get; set; }//张量第四维，代表图像宽度
        public YoloSegment(InferenceSession inferenceSession,string ver)
        {
            this.inferenceSession = inferenceSession;
            inputName = inferenceSession.InputNames.First();//images
            if (!inferenceSession.ModelMetadata.CustomMetadataMap.ContainsKey("names"))
            {
                throw new Exception("模型缺少类别标签，请检查是否为yolo模型");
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
            var output0 = results.ElementAtOrDefault(0)?.AsTensor<float>() as DenseTensor<float>;
            var output1 = results.ElementAtOrDefault(1)?.AsTensor<float>() as DenseTensor<float>;
            var data = ConfidenceFiltering(output0, confidences);
            var lastdata = OnnxHelper.DoNMS(data, iouThreshold);
            GetMaskData(ref lastdata, output1);
            return lastdata;
        }

        /// <summary>
        /// 置信度过滤
        /// </summary>
        /// <param name="output"></param>
        /// <param name="confidences"></param>
        /// <param name="Version"></param>
        /// <returns></returns>
        List<OnnxResult> ConfidenceFiltering(DenseTensor<float> output0, float[] confidences)
        {
            List<OnnxResult> resultList = new List<OnnxResult>(100);
            if (version == "yolov8|yolov11")
            {
                int anchors = output0.Dimensions[2];
                int numClasses = confidences.Length;
                int maskCount = 32;
                var results = new List<OnnxResult>();

                ReadOnlySpan<float> span = output0.Buffer.Span;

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

                        float[] weights = new float[32];

                        // 核心提取逻辑：利用 Span 的索引访问
                        // 虽然有边界检查，但 JIT 优化后非常快
                        for (int j = 0; j < 32; j++)
                        {
                            // 索引计算：(行索引 * 总列数) + 当前列索引 a
                            weights[j] = span[(4 + numClasses + j) * anchors + a];
                        }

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
                                MaskCoefficient= weights
                            },
                        });
                    }
                }
            }
            else if (version == "yolo26")
            {
                // 假设张量形状为 [1, 300, 6]
                int maxDetections = output0.Dimensions[1]; // 300
                int elementsPerBox = output0.Dimensions[2]; // 6 (坐标4 + 置信度1 + 类别索引1)

                ReadOnlySpan<float> span = output0.Buffer.Span;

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

                    float[] weights = new float[32];

                    // 核心提取逻辑：利用 Span 的索引访问
                    // 虽然有边界检查，但 JIT 优化后非常快
                    for (int j = 0; j < 32; j++)
                    {
                        // 索引计算：(行索引 * 总列数) + 当前列索引 a
                        weights[j] = span[ptr + 6 + j];
                    }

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
                            Label = classId,
                            MaskCoefficient = weights
                        }
                    });
                }
            }
            return resultList;
        }
        public void GetMaskData(ref List<OnnxResult> datas, DenseTensor<float> output1)
        {
            if (datas.Count == 0) return ;

            // 1. 获取 Mask 原型图的维度
            int maskC = (int)output1.Dimensions[1];
            int maskH = (int)output1.Dimensions[2];
            int maskW = (int)output1.Dimensions[3];
            int maskSize = maskH * maskW;

            // 2. 将 output1 转换为 Mat
            // 直接引用 Tensor 内存，避免多余拷贝
            Mat protos = new Mat(maskC, maskSize, MatType.CV_32F, output1.ToArray());

            // 3. 构建系数矩阵 (N * 32)
            float[] allCoeffs = new float[datas.Count * maskC];
            for (int i = 0; i < datas.Count; i++)
            {
                Array.Copy(datas[i].basic.MaskCoefficient, 0, allCoeffs, i * maskC, maskC);
            }
            using Mat coeffsMat = new Mat(datas.Count, maskC, MatType.CV_32F, allCoeffs);

            // 4. 矩阵乘法：这一步一次性计算出所有目标的线性组合结果
            using Mat multMasks = coeffsMat * protos;

            // 计算缩放比例 (从原图到 160x160 空间的映射)
            // 注意：这里的 inputSize 应该是模型输入尺寸(如640)，如果是原图尺寸请根据预处理逻辑调整
            float scaleW = (float)maskW / tensorW;
            float scaleH = (float)maskH / tensorH;

            // 5. 遍历还原每个目标的 Mask
            for (int i = 0; i < datas.Count; i++)
            {
                // 提取第 i 个目标的 Mask 行
                using Mat row = multMasks.Row(i);
                using Mat mask160 = row.Reshape(1, maskH);

                var b = datas[i].basic;
                int x1 = (int)Math.Max(0, b.X1 * scaleW);
                int y1 = (int)Math.Max(0, b.Y1 * scaleH);
                int w = (int)((b.X2 - b.X1) * scaleW);
                int h = (int)((b.Y2 - b.Y1) * scaleH);

                Rect roi = new Rect(x1, y1, w, h).Intersect(new Rect(0, 0, maskW, maskH));
                if (roi.Width <= 0 || roi.Height <= 0) continue;

                // 裁剪、缩放、二值化
                using Mat tailor = new Mat(mask160, roi);
                Mat finalMask = new Mat();

                // 还原到原图 Bbox 大小
                Cv2.Resize(tailor, finalMask, new Size((int)(b.X2 - b.X1), (int)(b.Y2 - b.Y1)));

                // 简化处理：直接对原始乘积结果做阈值判断（0 对应 Sigmoid 的 0.5）
                Cv2.Threshold(finalMask, finalMask, 0.0, 1, ThresholdTypes.Binary);
                finalMask.ConvertTo(finalMask, MatType.CV_8U);

                datas[i].mask = finalMask;
            }
        }
    }
}
