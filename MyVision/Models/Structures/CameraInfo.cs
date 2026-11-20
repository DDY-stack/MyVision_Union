using Prism.Mvvm;

namespace MyVision.Models.Structures
{
    public enum CameraScanType
    {
        线阵 = 0,
        面阵 = 1
    }

    public class CameraInfo : BindableBase
    {
        private string serialNumber = "";
        /// <summary>
        /// 相机序列号
        /// </summary>
        public string SerialNumber
        {
            get => serialNumber;
            set => SetProperty(ref serialNumber, value ?? "");
        }

        private string cameraType = "HikVision";
        /// <summary>
        /// 相机品牌 HikVision / Daheng ...
        /// </summary>
        public string CameraType
        {
            get => cameraType;
            set => SetProperty(ref cameraType, string.IsNullOrWhiteSpace(value) ? "HikVision" : value);
        }

        private CameraScanType scanType = CameraScanType.面阵;
        /// <summary>
        /// 线阵 / 面阵
        /// </summary>
        public CameraScanType ScanType
        {
            get => scanType;
            set => SetProperty(ref scanType, value);
        }

        private bool registerCallback;
        /// <summary>
        /// 回调连续预览；生产取图用轮询
        /// </summary>
        public bool RegisterCallback
        {
            get => registerCallback;
            set => SetProperty(ref registerCallback, value);
        }

        private uint timeout = 3000;
        /// <summary>
        /// 取图超时（毫秒）
        /// </summary>
        public uint Timeout
        {
            get => timeout;
            set => SetProperty(ref timeout, value == 0 ? 3000 : value);
        }

        private double exposure = 5000;
        public double Exposure
        {
            get => exposure;
            set => SetProperty(ref exposure, value);
        }

        private double gain = 0;
        public double Gain
        {
            get => gain;
            set => SetProperty(ref gain, value);
        }
    }
}
