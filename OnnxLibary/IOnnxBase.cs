using Microsoft.ML.OnnxRuntime.Tensors;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using UnsupervisedModel;

namespace OnnxLibary
{
    [JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
    [JsonDerivedType(typeof(PatchCore), typeDiscriminator: "PatchCore")]
    [JsonDerivedType(typeof(EfficientAD), typeDiscriminator: "EfficientAD")]
    [JsonDerivedType(typeof(VitPose), typeDiscriminator: "VitPose")]
    [JsonDerivedType(typeof(HrnetCurveHeatmap), typeDiscriminator: "HrnetCurveHeatmap")]
    public interface IOnnxBase
    {
        public int tensorH { get; set; }//张量第三维，代表图像高度
        public int tensorW { get; set; }//张量第四维，代表图像宽度
        public bool Standardization { get; set; } //是否进行标准化处理

        /// <summary>
        /// 加载模型
        /// </summary>
        /// <param name="modelPath">模型路径</param>
        /// <returns></returns>
        public bool LoadModel(string modelPath, int Processor, int IntraOpNumThreads);

        /// <summary>
        /// 模型推理
        /// </summary>
        /// <param name="ImageTensor">输入图像张量</param>
        /// <param name="Processor">处理器索引 0：CPU</param>
        /// <param name="IntraOpNumThreads">投入的线程数</param>
        /// <returns></returns>
        List<OnnxResult> Predict(DenseTensor<float> ImageTensor, int Processor, int IntraOpNumThreads);
    }
}
