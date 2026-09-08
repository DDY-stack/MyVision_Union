using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace OnnxLibary
{
    /// <summary>
    /// 无监督热力图分区阈值 ROI。
    /// 坐标相对工作区域裁切图（与 ReduceRois 一致），推理时按 letterbox 映射到热力图。
    /// </summary>
    public class AnomalyThresholdRoi : INotifyPropertyChanged
    {
        string name = "阈值ROI";
        double row1;
        double col1;
        double row2;
        double col2;
        float anomalyScore = 0.5f;
        bool hasRegion;

        public string Name
        {
            get => name;
            set { if (name != value) { name = value; OnPropertyChanged(); } }
        }

        public double Row1
        {
            get => row1;
            set { if (row1 != value) { row1 = value; OnPropertyChanged(); } }
        }

        public double Col1
        {
            get => col1;
            set { if (col1 != value) { col1 = value; OnPropertyChanged(); } }
        }

        public double Row2
        {
            get => row2;
            set { if (row2 != value) { row2 = value; OnPropertyChanged(); } }
        }

        public double Col2
        {
            get => col2;
            set { if (col2 != value) { col2 = value; OnPropertyChanged(); } }
        }

        public float AnomalyScore
        {
            get => anomalyScore;
            set { if (anomalyScore != value) { anomalyScore = value; OnPropertyChanged(); } }
        }

        /// <summary>
        /// 是否已通过 DrawingObject 保存过几何范围。未保存的条目不参与阈值分割。
        /// </summary>
        public bool HasRegion
        {
            get => hasRegion;
            set { if (hasRegion != value) { hasRegion = value; OnPropertyChanged(); } }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
