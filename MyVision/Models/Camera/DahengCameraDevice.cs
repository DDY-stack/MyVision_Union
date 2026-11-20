using GxIAPINET;
using HalconDotNet;
using MyVision.Models.Structures;
using Prism.Mvvm;
using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;

namespace MyVision.Models.Camera
{
    public class DahengCameraDevice : BindableBase, ICameraDevice
    {
        public string Name { get; set; }
        public string DisplayName { get; set; }
        public bool IsSnap { get; set; }
        public bool IsOpen { get; set; }
        public bool Continuous { get; set; }
        public CameraInfo Config { get; set; } = new CameraInfo { CameraType = "Daheng" };

        readonly ICameraObservable observable;
        readonly object sync = new();
        IGXDevice device;
        IGXStream stream;
        IGXFeatureControl features;
        bool callbackRegistered;
        bool softwareTrigger;
        int previewGeneration;
        int previewPending;

        public DahengCameraDevice(ICameraObservable observable)
        {
            this.observable = observable;
        }

        public void Connect(string sn)
        {
            lock (sync)
            {
                if (IsOpen && string.Equals(Name, sn?.Trim(), StringComparison.OrdinalIgnoreCase))
                    return;
                Close();
                try
                {
                    Name = sn?.Trim();
                    Config ??= new CameraInfo();
                    device = DahengSdk.Factory.OpenDeviceBySN(Name, GX_ACCESS_MODE.GX_ACCESS_CONTROL);
                    features = device.GetRemoteFeatureControl();
                    stream = device.OpenStream(0);
                    if (device.GetDeviceInfo().GetDeviceClass() == GX_DEVICE_CLASS_LIST.GX_DEVICE_CLASS_GEV
                        && features.IsImplemented("GevSCPSPacketSize"))
                        features.GetIntFeature("GevSCPSPacketSize").SetValue(stream.GetOptimalPacketSize());

                    var streamFeatures = stream.GetFeatureControl();
                    if (streamFeatures.IsImplemented("StreamBufferHandlingMode")
                        && streamFeatures.IsWritable("StreamBufferHandlingMode"))
                        streamFeatures.GetEnumFeature("StreamBufferHandlingMode").SetValue("OldestFirst");

                    Config.SerialNumber = Name;
                    Config.CameraType = "Daheng";
                    DisplayName = $"{Name}|{device.GetDeviceInfo().GetModelName()}|Daheng";
                    Continuous = Config.RegisterCallback;
                    ConfigureAcquisition();
                    SetParameter(new CameraParameter { Exposure = Config.Exposure, Gain = Config.Gain });
                    IsOpen = true;
                    Start();
                }
                catch (Exception ex)
                {
                    Close();
                    throw new InvalidOperationException($"打开大恒相机 {sn} 失败，请确认 Galaxy SDK 和设备状态：{ex.Message}", ex);
                }
            }
        }

        void ConfigureAcquisition()
        {
            features.GetEnumFeature("AcquisitionMode").SetValue("Continuous");
            // Line-scan cameras keep their configured line/encoder source; trigger a whole frame here.
            if (features.IsImplemented("TriggerSelector"))
            {
                var selector = features.GetEnumFeature("TriggerSelector");
                if (selector.GetEnumEntryList().Contains("FrameStart"))
                    selector.SetValue("FrameStart");
            }
            SetTriggerMode(Continuous ? 1 : 0);
        }

        public void ChangeMode(bool continuous)
        {
            lock (sync)
            {
                if (!IsOpen)
                    return;
                Stop();
                Continuous = continuous;
                ConfigureAcquisition();
                if (continuous)
                    Start();
            }
        }

        public void Start()
        {
            lock (sync)
            {
                if (!IsOpen || stream == null || IsSnap)
                    return;
                try
                {
                    if (Continuous)
                    {
                        stream.RegisterCaptureCallback(this, CaptureCallback);
                        callbackRegistered = true;
                    }
                    stream.StartGrab();
                    features.GetCommandFeature("AcquisitionStart").Execute();
                    IsSnap = true;
                }
                catch
                {
                    Stop();
                    throw;
                }
            }
        }

        public void Stop()
        {
            lock (sync)
            {
                IsSnap = false;
                Interlocked.Increment(ref previewGeneration);
                // Try every cleanup step even when the camera has been disconnected.
                TryCleanup(() => features?.GetCommandFeature("AcquisitionStop").Execute());
                TryCleanup(() => stream?.StopGrab());
                if (callbackRegistered)
                    TryCleanup(() => stream?.UnregisterCaptureCallback());
                callbackRegistered = false;
            }
        }

        public void Close()
        {
            lock (sync)
            {
                Stop();
                TryCleanup(() => stream?.Close());
                TryCleanup(() => device?.Close());
                stream = null;
                features = null;
                device = null;
                IsOpen = false;
                Continuous = false;
            }
        }

        public void Snap()
        {
            if (!IsOpen || Continuous)
                return;
            using var image = GetHImage(Config.Timeout);
            if (image != null)
                observable?.Notify(new CameraFrame { SerialNumber = Name, Image = image });
        }

        public HObject GetHImage(uint nTimeout)
        {
            lock (sync)
            {
                if (!IsOpen || stream == null || Continuous)
                    return null;
                Start();
                IImageData frame = null;
                try
                {
                    // Flush before triggering so each production request receives a fresh frame.
                    stream.FlushQueue();
                    if (softwareTrigger)
                        features.GetCommandFeature("TriggerSoftware").Execute();
                    frame = stream.GetImage(nTimeout == 0 ? Config.Timeout : nTimeout);
                    return DahengImageConverter.ToHObject(frame);
                }
                catch (CGalaxyException ex) when (ex.GetErrorCode() == (int)GX_STATUS_LIST.GX_STATUS_TIMEOUT)
                {
                    return null;
                }
                finally
                {
                    if (frame != null)
                    {
                        frame.Destroy();
                        // Galaxy 1.0.2408 leaves its conversion handle set after Destroy;
                        // its finalizer would destroy that same native handle again.
                        GC.SuppressFinalize(frame);
                    }
                }
            }
        }

        public HObject GrabFresh(uint timeout)
        {
            if (!IsOpen) return null;
            if (Continuous || !softwareTrigger)
                ChangeMode(false);
            return GetHImage(timeout);
        }

        public void SetParameter(CameraParameter parameter)
        {
            if (parameter == null)
                return;
            lock (sync)
            {
                if (features == null)
                    return;
                if (features.IsImplemented("ExposureAuto"))
                    features.GetEnumFeature("ExposureAuto").SetValue("Off");
                if (features.IsImplemented("GainAuto"))
                    features.GetEnumFeature("GainAuto").SetValue("Off");
                Config.Exposure = SetFloat("ExposureTime", parameter.Exposure);
                Config.Gain = SetFloat("Gain", parameter.Gain);
            }
        }

        double SetFloat(string name, double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                throw new ArgumentOutOfRangeException(name, "相机参数必须为有限数值。");
            var feature = features.GetFloatFeature(name);
            value = Math.Clamp(value, feature.GetMin(), feature.GetMax());
            feature.SetValue(value);
            return feature.GetValue();
        }

        public void SetTriggerMode(int mode)
        {
            lock (sync)
            {
                if (features == null)
                    return;
                if (mode != 0 && mode != 1)
                    throw new ArgumentOutOfRangeException(nameof(mode));
                features.GetEnumFeature("TriggerMode").SetValue(mode == 1 ? "Off" : "On");
                if (mode == 0)
                    features.GetEnumFeature("TriggerSource").SetValue("Software");
                softwareTrigger = mode == 0;
            }
        }

        void CaptureCallback(object user, IFrameData frame)
        {
            HObject image = null;
            bool ownsPreview = false;
            bool queued = false;
            try
            {
                int generation = Volatile.Read(ref previewGeneration);
                if (!Continuous || !IsSnap)
                    return;
                if (Interlocked.CompareExchange(ref previewPending, 1, 0) != 0)
                    return;
                ownsPreview = true;
                image = DahengImageConverter.ToHObject(frame);
                if (image == null)
                    return;
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null)
                {
                    observable?.Notify(new CameraFrame { SerialNumber = Name, Image = image });
                    return;
                }
                if (dispatcher.HasShutdownStarted)
                    return;
                HObject pending = image;
                // Never wait for the UI inside an SDK callback: StopGrab may run on the UI thread.
                dispatcher.BeginInvoke(new Action(() =>
                {
                    using (pending)
                    {
                        try
                        {
                            if (generation == Volatile.Read(ref previewGeneration) && Continuous && IsOpen && IsSnap)
                                observable?.Notify(new CameraFrame { SerialNumber = Name, Image = pending });
                        }
                        catch (Exception ex) { Trace.TraceError("大恒相机预览显示失败：" + ex); }
                        finally { Interlocked.Exchange(ref previewPending, 0); }
                    }
                }));
                queued = true;
                image = null;
            }
            catch (Exception ex)
            {
                Trace.TraceError("大恒相机预览失败：" + ex);
            }
            finally
            {
                image?.Dispose();
                if (ownsPreview && !queued)
                    Interlocked.Exchange(ref previewPending, 0);
            }
        }

        static void TryCleanup(Action cleanup)
        {
            try { cleanup(); }
            catch (Exception ex) { Trace.TraceWarning("大恒相机清理：" + ex.Message); }
        }
    }
}
