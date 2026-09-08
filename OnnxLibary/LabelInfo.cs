using System;
using System.Collections.Generic;
using System.Text;

namespace OnnxLibary
{

    public class LabelInfo
    {
        /// <summary>
        /// 名称
        /// </summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// 映射名称
        /// </summary>
        public string LabelName { get; set; } = "";

        /// <summary>
        /// 是否标注在界面上
        /// </summary>
        public bool IsDraw { get; set; } = false;

        /// <summary>
        /// 置信度or得分
        /// </summary>
        public float Confidence { get; set; } = 0;

        /// <summary>
        /// 长度阈值
        /// </summary>
        public double LengthThreshold { get; set; } = 0;

        /// <summary>
        /// 启用长度阈值
        /// </summary>
        public bool IsLengthThreshold { get; set; } = false;

        /// <summary>
        /// 面积阈值
        /// </summary>
        public double AreaThreshold { get; set; } = 0;

        /// <summary>
        /// 启用面积阈值
        /// </summary>
        public bool IsAreaThreshold { get; set; } = false;

        /// <summary>
        /// 分割面积阈值
        /// </summary>
        public double SegAreaThreshold { get; set; } = 0;

        /// <summary>
        /// 启用分割面积阈值
        /// </summary>
        public bool IsSegAreaThreshold { get; set; } = false;

        public LabelInfo() { }
        public LabelInfo(string name)
        {
            Name = name;
            LabelName = name;
        }
    }
}
