using Microsoft.ML.OnnxRuntime.Tensors;
using System.Collections.Generic;

namespace OnnxLibary.Yolo
{
    public interface IYoloBase
    {
        public string[] labels { get; set; }//标签
        public string version { get; set; }
        public int tensorH { get; set; }//张量第三维，代表图像高度
        public int tensorW { get; set; }//张量第四维，代表图像宽度

        /// <summary>
        /// 推理图片
        /// </summary>
        /// <param name="ImageTensor">图像张量</param>
        /// <param name="credibility">置信度数组</param>
        /// <param name="iouThreshold">iou阈值</param>
        /// <returns></returns>
        List<OnnxResult> Predict(DenseTensor<float> ImageTensor, float[] confidences, float iouThreshold = 0.3f);
    }

    /// <summary>
    /// 深度学习模型任务
    /// </summary>
    public enum ModelTask
    {
        detect,//检测模型
        segment,//分割模型
        classify,//分类模型
    }
}
