using MyVision.Models.Structures;
using System.Collections.Generic;

namespace MyVision.Models.Camera
{
    public interface ICameraManager
    {
        List<string> DisplayNameList { get; set; }
        List<string> SnList { get; set; }
        List<ICameraDevice> GetCameraList(bool showEmptyMessage = true);
        ICameraDevice GetCameraByConfig(CameraInfo config);
        void CloseAllDevice();
    }
}
