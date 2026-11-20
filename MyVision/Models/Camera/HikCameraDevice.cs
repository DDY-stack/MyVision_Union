using HalconDotNet;
using MvCameraControl;
using MyVision.Models.Structures;
using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace MyVision.Models.Camera
{
    public class HikCameraDevice : BindableBase, ICameraDevice
    {
        public IDevice Device { get; set; }
        public bool IsColor { get; set; }


        public string Name { get; set; }
        public string DisplayName { get; set; }
        public bool IsSnap { get; set; }
        public bool IsOpen { get; set; }
        public bool Continuous { get; set; }
        public CameraInfo Config { get; set; } = new CameraInfo();

        readonly ICameraObservable observable;

        public HikCameraDevice(ICameraObservable observable)
        {
            HikSdk.EnsureReady();
            this.observable = observable;
        }

        public void Connect(string sn)
        {
            int result = HikSdk.EnumDevices(out List<IDeviceInfo> deviceInfos);
            if (result != MvError.MV_OK)
            {
                MessageBox.Show($"未发现设备，错误码 0x{result:X8}");
                return;
            }

            try
            {
                var deviceInfo = deviceInfos.FirstOrDefault(t =>
                    string.Equals(t.SerialNumber, sn, StringComparison.OrdinalIgnoreCase));
                if (deviceInfo == null)
                {
                    MessageBox.Show($"未发现序列号为 {sn} 的设备");
                    return;
                }

                Device = DeviceFactory.CreateDevice(deviceInfo);
                result = Device.Open();
                if (result != MvError.MV_OK)
                {
                    Device.Dispose();
                    Device = null;
                    ShowErrorMsg("打开设备失败", result);
                    return;
                }

                Name = sn;
                DisplayName = $"{deviceInfo.SerialNumber}|{deviceInfo.ModelName}|{deviceInfo.ManufacturerName}";

                if (Config.RegisterCallback)
                {
                    Device.StreamGrabber.SetImageNodeNum(5);
                    SetTriggerMode(1);
                    Device.StreamGrabber.FrameGrabedEvent += CaptureCallbackPro;
                }
                else if (Config.ScanType == CameraScanType.线阵)
                {
                    SetTriggerMode(0);
                }
                else
                {
                    SetTriggerMode(1);
                }

                if (Config.Exposure > 0 || Config.Gain > 0)
                    SetParameter(new CameraParameter { Exposure = Config.Exposure, Gain = Config.Gain });
            }
            catch (Exception ex)
            {
                MessageBox.Show("打开设备失败: " + ex.Message);
                return;
            }

            IsOpen = true;
            Start();
        }

        public void ChangeMode(bool continuous)
        {
            if (Device == null)
                return;
            try
            {
                if (continuous)
                {
                    Stop();
                    SetTriggerMode(1);
                    Device.StreamGrabber.FrameGrabedEvent += CaptureCallbackPro;
                    Continuous = true;
                    Start();
                }
                else
                {
                    SetTriggerMode(Config.ScanType == CameraScanType.线阵 ? 0 : 1);
                    Continuous = false;
                    Stop();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        public void Close()
        {
            if (IsSnap)
                Stop();
            if (Device != null)
            {
                int result = Device.Close();
                if (result != MvError.MV_OK)
                    ShowErrorMsg("关闭设备失败", result);
                Device.Dispose();
                Device = null;
            }
            IsOpen = false;
        }

        public void Start()
        {
            if (Device == null || !IsOpen || IsSnap)
                return;
            int result = Device.StreamGrabber.StartGrabbing();
            if (result != MvError.MV_OK)
            {
                IsSnap = false;
                ShowErrorMsg("开始采集失败", result);
                return;
            }
            IsSnap = true;
        }

        public void Stop()
        {
            if (Device == null || !IsSnap)
                return;
            Device.StreamGrabber.FrameGrabedEvent -= CaptureCallbackPro;
            int result = Device.StreamGrabber.StopGrabbing();
            if (result != MvError.MV_OK)
                ShowErrorMsg("停止采集失败", result);
            IsSnap = false;
        }

        public void Snap()
        {
            if (Device == null)
                return;
            int result = Config.ScanType == CameraScanType.线阵
                ? Device.Parameters.SetCommandValue("FrameTriggerSoftware")
                : Device.Parameters.SetCommandValue("TriggerSoftware");
            if (result != MvError.MV_OK)
                ShowErrorMsg("软触发失败", result);
        }

        public HObject GetHImage(uint nTimeout)
        {
            if (!IsSnap || Device == null)
                return null;

            IFrameOut frameOut = null;
            IImage outImage = null;
            try
            {
                int result = Device.StreamGrabber.GetImageBuffer(nTimeout, out frameOut);
                if (result != MvError.MV_OK)
                    return null;
                if (!PixelTypeConverter(frameOut, out outImage))
                    return null;
                return ToHObject(frameOut, outImage);
            }
            finally
            {
                outImage?.Dispose();
                if (frameOut != null)
                    Device.StreamGrabber.FreeImageBuffer(frameOut);
            }
        }

        public HObject GrabFresh(uint timeout)
        {
            if (!IsOpen || Device == null)
                return null;
            Stop();
            Continuous = false;
            SetTriggerMode(0);
            if (Config.ScanType != CameraScanType.线阵)
            {
                int mode = Device.Parameters.SetEnumValueByString("TriggerMode", "On");
                if (mode != MvError.MV_OK)
                    throw new InvalidOperationException($"海康相机打开触发模式失败：0x{mode:X8}");
                int source = Device.Parameters.SetEnumValueByString("TriggerSource", "Software");
                if (source != MvError.MV_OK)
                    throw new InvalidOperationException($"海康相机设置软件触发失败：0x{source:X8}");
            }
            Start();
            if (!IsSnap)
                return null;
            int cleared = Device.StreamGrabber.ClearImageBuffer();
            if (cleared != MvError.MV_OK)
                throw new InvalidOperationException($"海康相机清空旧帧失败：0x{cleared:X8}");
            int trigger = Device.Parameters.SetCommandValue(Config.ScanType == CameraScanType.线阵
                ? "FrameTriggerSoftware" : "TriggerSoftware");
            if (trigger != MvError.MV_OK)
                throw new InvalidOperationException($"海康相机软件触发失败：0x{trigger:X8}");
            return GetHImage(timeout);
        }

        public void SetParameter(CameraParameter parameter)
        {
            if (Device == null)
                return;
            Device.Parameters.SetFloatValue("ExposureTime", (float)parameter.Exposure);
            Device.Parameters.SetFloatValue("Gain", (float)parameter.Gain);
            Config.Exposure = parameter.Exposure;
            Config.Gain = parameter.Gain;
        }

        public void SetTriggerMode(int mode)
        {
            if (Device == null)
                return;
            if (mode == 1)
            {
                if (Config.ScanType == CameraScanType.线阵)
                {
                    Device.Parameters.SetBoolValue("FrameTriggerMode", false);
                    Device.Parameters.SetBoolValue("LineTriggerMode", false);
                }
                else
                {
                    Device.Parameters.SetEnumValueByString("TriggerMode", "Off");
                }
            }
            else if (Config.ScanType == CameraScanType.线阵)
            {
                Device.Parameters.SetBoolValue("FrameTriggerMode", true);
                Device.Parameters.SetEnumValueByString("FrameTriggerSource", "Software");
                Device.Parameters.SetBoolValue("LineTriggerMode", true);
                Device.Parameters.SetEnumValueByString("LineTriggerSource", "FrequencyConverter");
            }
            else
            {
                Device.Parameters.SetEnumValueByString("TriggerMode", "On");
            }
        }

        void CaptureCallbackPro(object sender, FrameGrabbedEventArgs e)
        {
            IFrameOut frameOut = e.FrameOut;
            IImage outImage = null;
            try
            {
                if (!PixelTypeConverter(frameOut, out outImage))
                    return;
                var image = ToHObject(frameOut, outImage);
                observable?.Notify(new CameraFrame { SerialNumber = Name, Image = image });
                image?.Dispose();
            }
            finally
            {
                outImage?.Dispose();
                Device.StreamGrabber.FreeImageBuffer(frameOut);
            }
        }

        HObject ToHObject(IFrameOut frameOut, IImage image)
        {
            HObject raw;
            if (IsColor)
                HOperatorSet.GenImageInterleaved(out raw, (HTuple)image.PixelDataPtr, (HTuple)"rgb",
                    frameOut.Image.Width, frameOut.Image.Height, -1, "byte", 0, 0, 0, 0, -1, 0);
            else
                HOperatorSet.GenImage1Extern(out raw, "byte", frameOut.Image.Width, frameOut.Image.Height,
                    image.PixelDataPtr, IntPtr.Zero);
            HOperatorSet.CopyImage(raw, out HObject copy);
            raw.Dispose();
            return copy;
        }

        bool PixelTypeConverter(IFrameOut frameOut, out IImage outImage)
        {
            outImage = null;
            var inputImage = frameOut.Image;
            MvGvspPixelType dst = MvGvspPixelType.PixelType_Gvsp_Undefined;
            if (IsColorPixelFormat(frameOut.Image.PixelType))
                dst = MvGvspPixelType.PixelType_Gvsp_RGB8_Packed;
            else if (IsMonoPixelFormat(frameOut.Image.PixelType))
                dst = frameOut.Image.PixelType;

            if (dst == MvGvspPixelType.PixelType_Gvsp_Undefined)
                return false;
            if (frameOut.Image.PixelType == MvGvspPixelType.PixelType_Gvsp_Mono8)
            {
                outImage = inputImage;
                return true;
            }
            int result = Device.PixelTypeConverter.ConvertPixelType(inputImage, out outImage, dst);
            return result == MvError.MV_OK;
        }

        static bool IsMonoPixelFormat(MvGvspPixelType type)
        {
            return type is MvGvspPixelType.PixelType_Gvsp_Mono8
                or MvGvspPixelType.PixelType_Gvsp_Mono10
                or MvGvspPixelType.PixelType_Gvsp_Mono10_Packed
                or MvGvspPixelType.PixelType_Gvsp_Mono12
                or MvGvspPixelType.PixelType_Gvsp_Mono12_Packed;
        }

        bool IsColorPixelFormat(MvGvspPixelType type)
        {
            switch (type)
            {
                case MvGvspPixelType.PixelType_Gvsp_RGB8_Packed:
                case MvGvspPixelType.PixelType_Gvsp_BGR8_Packed:
                case MvGvspPixelType.PixelType_Gvsp_RGBA8_Packed:
                case MvGvspPixelType.PixelType_Gvsp_BGRA8_Packed:
                case MvGvspPixelType.PixelType_Gvsp_YUV422_Packed:
                case MvGvspPixelType.PixelType_Gvsp_YUV422_YUYV_Packed:
                case MvGvspPixelType.PixelType_Gvsp_BayerGR8:
                case MvGvspPixelType.PixelType_Gvsp_BayerRG8:
                case MvGvspPixelType.PixelType_Gvsp_BayerGB8:
                case MvGvspPixelType.PixelType_Gvsp_BayerBG8:
                case MvGvspPixelType.PixelType_Gvsp_BayerGB10:
                case MvGvspPixelType.PixelType_Gvsp_BayerGB10_Packed:
                case MvGvspPixelType.PixelType_Gvsp_BayerBG10:
                case MvGvspPixelType.PixelType_Gvsp_BayerBG10_Packed:
                case MvGvspPixelType.PixelType_Gvsp_BayerRG10:
                case MvGvspPixelType.PixelType_Gvsp_BayerRG10_Packed:
                case MvGvspPixelType.PixelType_Gvsp_BayerGR10:
                case MvGvspPixelType.PixelType_Gvsp_BayerGR10_Packed:
                case MvGvspPixelType.PixelType_Gvsp_BayerGB12:
                case MvGvspPixelType.PixelType_Gvsp_BayerGB12_Packed:
                case MvGvspPixelType.PixelType_Gvsp_BayerBG12:
                case MvGvspPixelType.PixelType_Gvsp_BayerBG12_Packed:
                case MvGvspPixelType.PixelType_Gvsp_BayerRG12:
                case MvGvspPixelType.PixelType_Gvsp_BayerRG12_Packed:
                case MvGvspPixelType.PixelType_Gvsp_BayerGR12:
                case MvGvspPixelType.PixelType_Gvsp_BayerGR12_Packed:
                    IsColor = true;
                    return true;
                default:
                    IsColor = false;
                    return false;
            }
        }

        static void ShowErrorMsg(string message, int errorCode)
        {
            string errorMsg = errorCode == 0 ? message : $"{message}: Error={errorCode:X}";
            MessageBox.Show(errorMsg, "相机");
        }
    }
}
