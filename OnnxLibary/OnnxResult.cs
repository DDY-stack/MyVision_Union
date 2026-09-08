using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Text;

namespace OnnxLibary
{
    public class OnnxResult
    {
        /// <summary>
        /// 用于存放7个基本数据:左上角x,左上角y,右下角x,右下角y,置信度,标签索引外加分割模型才有的掩膜系数；如果是分类模型,则只会返回2个数据
        /// </summary>
        public ResultDataBasic basic { get; set; }
        public Pose[] pose { get; set; }

        /// <summary>
        /// 存储还原后的掩膜数据。它是由0到1直接小数组成的矩阵，1代表掩膜部分
        /// </summary>
        public Mat mask { get; set; }
    }
    public unsafe struct ResultDataBasic
    {
        // 这里直接使用左上角和右下角坐标,而不是中心点坐标和宽高,以适配更多的后续处理方式
        public float X1;
        public float Y1;
        public float X2;
        public float Y2;
        public float Confidence;
        public int Label;
        public float[] MaskCoefficient;
        /// <summary>
        /// 面积（mm²）
        /// </summary>
        public float DisplayNum;
        /// <summary>
        /// 长度（mm）
        /// </summary>
        public float DisplayLength;
    }
    public class Pose
    {
        /// <summary>
        /// pose点的x坐标
        /// </summary>
        public float X { get; set; }
        /// <summary>
        /// post点的y坐标
        /// </summary>
        public float Y { get; set; }
        /// <summary>
        /// pose点的可信度,当该值较低时,实际大概率是在框外面,一般以0.5为阈值
        /// </summary>
        public float V { get; set; }
    }
}
