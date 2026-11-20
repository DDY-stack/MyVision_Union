using HalconDotNet;
using Models.Structures;
using MyLibrary0;
using MyVision.Models.Camera;
using MyVision.Models.Structures;
using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace MyVision.Models
{
    public class FreeTcpPositioningService : BindableBase, IDisposable
    {
        readonly CameraService cameras;
        readonly SemaphoreSlim requests = new(1, 1);
        LineTcpServer server;
        string endpoint;
        int listenerGeneration;
        RegionInfo calibrationRegion;
        LocalizationCellInfo calibrationCell;
        Guid? calibrationClient;
        string calibrationCameraSn;
        string calibrationModelPath;
        long calibrationModelTicks;
        MatchChannel calibrationChannel;
        int sampleWidth, sampleHeight;
        bool productionRunning;
        bool calibrating;
        public bool IsCalibrating { get => calibrating; private set => SetProperty(ref calibrating, value); }
        string status = "未开始标定";
        public string Status { get => status; private set => SetProperty(ref status, value); }
        string listeningStatus = "未监听";
        public string ListeningStatus { get => listeningStatus; private set => SetProperty(ref listeningStatus, value); }
        public ObservableCollection<CalibrationPoint> Samples { get; } = new();
        public HalconWindowInfo Preview { get; } = new();
        public bool IsListening => server != null;

        public FreeTcpPositioningService(CameraService cameras)
        {
            this.cameras = cameras;
            if (Application.Current != null)
                Application.Current.Dispatcher.ShutdownStarted += (_, _) => Dispose();
        }

        public void StartListening()
        {
            var sys = GlobalData.Instance.sysInfo;
            if (!IPAddress.TryParse(sys.FreeTcpListenIp, out var address) || sys.FreeTcpPort < 1 || sys.FreeTcpPort > 65535
                || sys.FreeTcpPort == 8052)
                throw new InvalidOperationException("请设置有效监听 IP 和端口（1–65535，原 TCP 的 8052 端口不可使用）。");
            string next = $"{address}:{sys.FreeTcpPort}";
            if (server != null && endpoint == next) return;
            if (IsCalibrating || productionRunning)
                throw new InvalidOperationException("请先停止标定/运行，再更改自由协议监听地址。");
            StopListening();
            int generation = listenerGeneration;
            var listener = new LineTcpServer(address, sys.FreeTcpPort, (id, line) => ProcessLineAsync(id, line, generation));
            listener.ErrorOccurred += ex => UiLog.Post("TCP自由协议：" + ex.Message);
            listener.ClientDisconnected += id => OnUi(() =>
            {
                if (calibrationClient == id) calibrationClient = null;
            });
            try { listener.Start(); }
            catch { listener.Dispose(); throw; }
            server = listener;
            endpoint = next;
            ListeningStatus = "正在监听 " + next;
            RaisePropertyChanged(nameof(IsListening));
        }

        public void StopListening()
        {
            listenerGeneration++;
            StopCalibration();
            StopProduction();
            server?.Dispose();
            server = null;
            endpoint = null;
            ListeningStatus = "未监听";
            RaisePropertyChanged(nameof(IsListening));
        }

        public void BeginCalibration(LocalizationCellInfo cell, RegionInfo region)
        {
            if (productionRunning || cameras.IsTriggerGrabMode)
                throw new InvalidOperationException("请先停止运行，再开始自动标定。");
            if (IsCalibrating) throw new InvalidOperationException("已有标定正在进行，请先停止。");
            if (!IsCurrentTarget(cell, region) || !region.TemplateMatchingInfo.IsLocateMode)
                throw new InvalidOperationException("请在当前项目的模板匹配定位区域开始标定。");
            var info = region.TemplateMatchingInfo.AutoCalibration;
            if (string.IsNullOrWhiteSpace(info.Camera.SerialNumber))
                throw new InvalidOperationException("请先选择相机。");
            if (string.IsNullOrWhiteSpace(region.TemplateMatchingInfo.ModelPath))
                throw new InvalidOperationException("请先制作或加载定位模板。");
            if (!double.IsFinite(info.MaxError) || info.MaxError <= 0)
                throw new InvalidOperationException("允许误差必须大于零。");
            EnsureCamera(info.Camera);
            StartListening();
            calibrationCell = cell;
            calibrationRegion = region;
            calibrationClient = null;
            calibrationCameraSn = info.Camera.SerialNumber;
            calibrationModelPath = region.TemplateMatchingInfo.ModelPath;
            calibrationModelTicks = MultiPointCalibrationInfo.ModelWriteTicks(region.TemplateMatchingInfo);
            calibrationChannel = region.TemplateMatchingInfo.MatchChannel;
            Samples.Clear();
            DisplayCalibrationTrajectory(cell);
            sampleWidth = sampleHeight = 0;
            IsCalibrating = true;
            Status = "等待第 1/9 点：C,X,Y + 回车换行";
        }

        public void StopCalibration()
        {
            if (IsCalibrating) Status = "标定已停止，未替换已有标定结果";
            IsCalibrating = false;
            calibrationClient = null;
            calibrationRegion = null;
            calibrationCell = null;
        }

        public void StartProduction()
        {
            if (IsCalibrating) throw new InvalidOperationException("请先停止自动标定。");
            var enabled = GlobalData.Instance.proInfo.LocalizationCellInfos.Where(c => c.IsRun && c.ProcessInfo.IsFreeTcpTrigger).ToList();
            if (enabled.Count == 0) { StopProduction(); return; }
            var target = ResolveProductionTarget();
            string sn = target.Region.TemplateMatchingInfo.AutoCalibration.Camera.SerialNumber;
            if (GlobalData.Instance.proInfo.LocalizationCellInfos.Any(c => c.IsRun && c.ProcessInfo.IsModbusTrigger
                && string.Equals(c.CameraInfo.SerialNumber, sn, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("自由协议与 Modbus 流程不能同时使用同一台相机。");
            if (!target.Region.TemplateMatchingInfo.AutoCalibration.IsValidFor(target.Region.TemplateMatchingInfo))
                throw new InvalidOperationException("自由协议定位尚未完成当前相机的九点标定。");
            EnsureCamera(target.Region.TemplateMatchingInfo.AutoCalibration.Camera);
            StartListening();
            productionRunning = true;
        }

        public void StopProduction()
        {
            productionRunning = false;
        }

        public Task<string> ProcessLineAsync(Guid client, string line) => ProcessLineAsync(client, line, null);

        async Task<string> ProcessLineAsync(Guid client, string line, int? generation)
        {
            await requests.WaitAsync();
            try
            {
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null || dispatcher.CheckAccess()) return ProcessLine(client, line, generation);
                if (dispatcher.HasShutdownStarted) return "NG";
                return await dispatcher.InvokeAsync(() => ProcessLine(client, line, generation));
            }
            finally { requests.Release(); }
        }

        string ProcessLine(Guid client, string line, int? generation)
        {
            if (generation.HasValue && generation != listenerGeneration) return "NG";
            try
            {
                if (!FreeTcpRequest.TryParse(line, out var request))
                    throw new InvalidOperationException("未知命令或坐标格式错误。");
                if (request.Command == FreeTcpCommand.Calibrate)
                    return Calibrate(client, request);
                if (!productionRunning) throw new InvalidOperationException("软件尚未开始运行。");
                var target = ResolveProductionTarget();
                var template = target.Region.TemplateMatchingInfo;
                var calibration = template.AutoCalibration;
                if (!calibration.IsValidFor(template))
                    throw new InvalidOperationException("相机已改变或标定无效，请重新完成九点标定。");
                var result = CaptureMatch(target.Cell, target.Region, calibration.Camera);
                try
                {
                    RequireSingleMatch(result);
                    if (result.SourceWidth != calibration.ImageWidth || result.SourceHeight != calibration.ImageHeight)
                        throw new InvalidOperationException("相机图像尺寸已变化，请重新标定。");
                    string reply;
                    var personalization = target.Region.PersonalizedConfig;
                    bool relative = personalization?.FreeTcpUseRelativeCompensation == true;
                    if (request.Command == FreeTcpCommand.Angle)
                    {
                        double deviation = relative ? -result.OffsetAngleDeg : result.OffsetAngleDeg;
                        double angle = deviation * calibration.AngleCoefficient + calibration.AngleOffset;
                        if (relative && personalization.FreeTcpInvertAngle) angle = -angle;
                        reply = FreeTcpRequest.Number(angle);
                    }
                    else
                    {
                        var (x, y) = calibration.Transform(result.Row, result.Column);
                        if (relative)
                        {
                            x = personalization.FreeTcpStandardX - x + personalization.FreeTcpCompensationX;
                            y = personalization.FreeTcpStandardY - y + personalization.FreeTcpCompensationY;
                            if (personalization.FreeTcpInvertX) x = -x;
                            if (personalization.FreeTcpInvertY) y = -y;
                        }
                        reply = FreeTcpRequest.Number(x) + "," + FreeTcpRequest.Number(y);
                    }
                    UiLog.Post($"TCP自由协议 {line} → {reply}");
                    return reply;
                }
                finally { result?.DisposeDefects(); }
            }
            catch (Exception ex)
            {
                Status = "NG：" + ex.Message;
                UiLog.Post("TCP自由协议 " + Status);
                return "NG";
            }
        }

        string Calibrate(Guid client, FreeTcpRequest request)
        {
            if (!IsCalibrating || !IsCurrentTarget(calibrationCell, calibrationRegion))
                throw new InvalidOperationException("请在自动多点标定弹窗点击开始标定。");
            if (calibrationClient.HasValue && calibrationClient != client)
                throw new InvalidOperationException("另一连接正在标定。");
            calibrationClient = client;
            var template = calibrationRegion.TemplateMatchingInfo;
            var settings = template.AutoCalibration;
            if (settings.Camera.SerialNumber != calibrationCameraSn || template.ModelPath != calibrationModelPath
                || MultiPointCalibrationInfo.ModelWriteTicks(template) != calibrationModelTicks || template.MatchChannel != calibrationChannel)
            {
                StopCalibration();
                throw new InvalidOperationException("标定期间相机或模板发生变化，请重新开始。");
            }
            // StopCalibration clears the target after point nine. Keep the display target
            // so the complete accepted trajectory can still be painted in the finally block.
            var displayCell = calibrationCell;
            var result = CaptureMatch(calibrationCell, calibrationRegion, settings.Camera);
            try
            {
                RequireSingleMatch(result);
                if (Samples.Count > 0 && (result.SourceWidth != sampleWidth || result.SourceHeight != sampleHeight))
                    throw new InvalidOperationException("标定期间图像尺寸发生变化，请重新开始。");
                if (Samples.Any(p => Math.Abs(p.Row - result.Row) < 0.25 && Math.Abs(p.Column - result.Column) < 0.25
                    || Math.Abs(p.MachineX - request.X) < 1e-8 && Math.Abs(p.MachineY - request.Y) < 1e-8))
                    throw new InvalidOperationException("标定位置重复，请移动至新的九宫格位置。");
                var point = new CalibrationPoint { Index = Samples.Count + 1, Row = result.Row, Column = result.Column,
                    MachineX = request.X, MachineY = request.Y };
                if (Samples.Count == 8)
                {
                    var all = Samples.Concat(new[] { point }).ToArray();
                    var fitted = MultiPointCalibrationInfo.Fit(all, settings.MaxError);
                    fitted.Camera = settings.Camera;
                    fitted.MaxError = settings.MaxError;
                    fitted.AngleCoefficient = settings.AngleCoefficient;
                    fitted.AngleOffset = settings.AngleOffset;
                    fitted.Points = new ObservableCollection<CalibrationPoint>(all);
                    fitted.CalibratedCameraSn = settings.Camera.SerialNumber;
                    fitted.CalibratedCameraBrand = settings.Camera.CameraType;
                    fitted.ImageWidth = sampleWidth;
                    fitted.ImageHeight = sampleHeight;
                    fitted.CalibratedModelPath = template.ModelPath;
                    fitted.CalibratedModelWriteTicks = MultiPointCalibrationInfo.ModelWriteTicks(template);
                    fitted.CalibratedChannel = template.MatchChannel;
                    fitted.CompletedAt = DateTime.Now;
                    template.AutoCalibration = fitted;
                    try { SaveProject(); }
                    catch { template.AutoCalibration = settings; throw; }
                    Samples.Add(point);
                    StopCalibration();
                    Status = $"九点标定完成，RMS {fitted.RmsError:F4}，最大误差 {all.Max(p => p.Error):F4}，已保存";
                }
                else
                {
                    sampleWidth = result.SourceWidth;
                    sampleHeight = result.SourceHeight;
                    Samples.Add(point);
                    Status = $"已采集 {Samples.Count}/9 点，等待第 {Samples.Count + 1} 点";
                }
                UiLog.Post("TCP自由协议 " + Status);
                return "OK";
            }
            finally
            {
                DisplayCalibrationTrajectory(displayCell);
                result?.DisposeDefects();
            }
        }

        protected virtual void DisplayCalibrationTrajectory(LocalizationCellInfo cell)
        {
            var points = Samples.ToArray();
            foreach (var target in new[] { Preview, cell?.HalconWindowInfo }.Where(t => t != null).Distinct())
            {
                var window = target.WindowControlWPF?.HalconWindow;
                if (window == null) continue;
                try
                {
                    if (points.Length == 0)
                    {
                        // Starting another calibration removes the previous session's overlays
                        // immediately, without taking a camera frame or altering its pixels.
                        using var image = target.CopyCurrentImage();
                        if (image.IsInitialized()) target.ShowImage(image);
                        else window.ClearWindow();
                    }
                    else CalibrationTrajectoryOverlay.Draw(window, points);
                }
                catch (Exception ex)
                {
                    // Display failure must not reject an already accepted/saved robot point.
                    UiLog.Post("标定轨迹显示失败：" + ex.Message);
                }
            }
        }

        (LocalizationCellInfo Cell, RegionInfo Region) ResolveProductionTarget()
        {
            var cells = GlobalData.Instance.proInfo.LocalizationCellInfos.Where(c => c.IsRun && c.ProcessInfo.IsFreeTcpTrigger).ToList();
            if (cells.Count != 1) throw new InvalidOperationException("无窗口编号的自由协议需要且只能启用一个流程。");
            var cell = cells[0];
            var regions = cell.HalconWindowInfo.Regions.Where(r => r.IsRun && r.ModeIndex == 2
                && r.RegionKey == cell.ProcessInfo.FreeTcpRegionKey && r.TemplateMatchingInfo.IsLocateMode).ToList();
            if (regions.Count != 1) throw new InvalidOperationException("请在流程管理选择一个启用的模板匹配定位区域。");
            return (cell, regions[0]);
        }

        static bool IsCurrentTarget(LocalizationCellInfo cell, RegionInfo region) => cell != null && region != null
            && GlobalData.Instance.proInfo.LocalizationCellInfos.Contains(cell) && cell.HalconWindowInfo.Regions.Contains(region);

        void EnsureCamera(CameraInfo config)
        {
            var camera = cameras.GetCameraBySn(config.SerialNumber);
            if (camera == null) throw new InvalidOperationException("未查询到选定相机，请先查询设备。");
            if (!camera.IsOpen)
            {
                camera.Config = config;
                camera.Connect(config.SerialNumber);
            }
            if (!camera.IsOpen) throw new InvalidOperationException("相机打开失败。");
        }

        protected virtual TemplateMatchResult CaptureMatch(LocalizationCellInfo cell, RegionInfo region, CameraInfo config)
        {
            EnsureCamera(config);
            var camera = cameras.GetCameraBySn(config.SerialNumber);
            using var image = LightService.Capture(cell.LightInfo, () => camera.GrabFresh(config.Timeout));
            if (image == null || !image.IsInitialized()) throw new InvalidOperationException("相机取图超时或图像无效。");
            // Both calibration and production use identical crop/mask settings and full-image coordinates.
            using var crop = region.GetImagePart(image);
            using var search = region.ApplyReduceOnCroppedImage(crop);
            var result = region.TemplateMatchingInfo.Find(search, maximumMatches: 2);
            HOperatorSet.GetImageSize(image, out HTuple width, out HTuple height);
            using (width) using (height) { result.SourceWidth = width.I; result.SourceHeight = height.I; }
            result.ShiftToFullImage(region.Y1, region.X1);
            try
            {
                if (Preview.WindowControlWPF?.HalconWindow != null)
                {
                    Preview.ShowImage(image);
                    region.TemplateMatchingInfo.Display(result, Preview.WindowControlWPF);
                }
                if (cell.HalconWindowInfo.WindowControlWPF?.HalconWindow != null)
                {
                    cell.HalconWindowInfo.ShowImage(image);
                    region.TemplateMatchingInfo.Display(result, cell.HalconWindowInfo.WindowControlWPF);
                }
            }
            catch { result.DisposeDefects(); throw; }
            return result;
        }

        static void RequireSingleMatch(TemplateMatchResult result)
        {
            if (result == null || !result.IsFound || result.Hits.Count != 1 || !double.IsFinite(result.Row)
                || !double.IsFinite(result.Column) || !double.IsFinite(result.OffsetAngleDeg))
                throw new InvalidOperationException("需要且只能匹配到一个产品。" + result?.Message);
        }

        protected virtual void SaveProject()
        {
            var global = GlobalData.Instance;
            if (string.IsNullOrWhiteSpace(global.ProjectSelected))
                throw new InvalidOperationException("请先保存当前项目。");
            // Save the project last. An I/O failure must return NG without a modal dialog
            // or partially overwrite the previous calibration file.
            JsonConfig.SaveAtomic(global.sysInfo, "SysInfo");
            JsonConfig.SaveAtomic(global.proInfo, global.ProjectSelected + "\\ProInfo");
        }
        static void OnUi(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess()) action();
            else if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(action);
        }
        public void Dispose() => StopListening();
    }
}
