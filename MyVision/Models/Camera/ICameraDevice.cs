using HalconDotNet;
using MyVision.Models.Structures;

namespace MyVision.Models.Camera
{
    public class CameraParameter
    {
        public double Exposure { get; set; }
        public double Gain { get; set; }
    }

    public interface ICameraDevice
    {
        string Name { get; set; }
        string DisplayName { get; set; }
        bool IsSnap { get; set; }
        bool IsOpen { get; set; }
        bool Continuous { get; set; }
        CameraInfo Config { get; set; }

        void Connect(string sn);
        void Start();
        void Stop();
        void Snap();
        HObject GetHImage(uint nTimeout);
        /// <summary>软件触发一张新图，供机器人标定/定位使用。</summary>
        HObject GrabFresh(uint timeout) => GetHImage(timeout);
        void ChangeMode(bool continuous);
        void Close();
        void SetParameter(CameraParameter parameter);
        /// <summary>1 关闭触发，0 打开触发</summary>
        void SetTriggerMode(int mode);
    }
}
