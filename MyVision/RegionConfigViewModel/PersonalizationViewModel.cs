using MyVision.Models;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using MyVision.Views;
using HalconDotNet;
using OnnxLibary;
using OpenCvSharp;
using Prism.Commands;
using Prism.Services.Dialogs;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;

namespace MyVision.RegionConfigViewModel
{
    public class PersonalizationViewModel: BaseDialogViewModel
    {
        private RegionInfo regionInfo = new RegionInfo();
        public RegionInfo RegionInfo
        {
            get { return regionInfo; }
            set { SetProperty(ref regionInfo, value); }
        }

        private LocalizationCellInfo localizationCellInfo;
        public LocalizationCellInfo LocalizationCellInfo
        {
            get => localizationCellInfo;
            private set { SetProperty(ref localizationCellInfo, value); RaisePropertyChanged(nameof(HasFlow)); }
        }
        private int selectedTabIndex;
        public int SelectedTabIndex
        {
            get => selectedTabIndex;
            set
            {
                if (SetProperty(ref selectedTabIndex, value) && value != 2 && angleImage != null)
                    ClearAngleMeasurement();
            }
        }

        public bool HasFlow => LocalizationCellInfo != null;
        public bool IsTemplateRegion => RegionInfo?.ModeIndex == 2;

        private HalconWindowInfo imageWindowInfo;
        private MyHSmartWindowControlWPF angleWindow;
        private HObject angleImage;
        private HObject sourceImage;
        private int imageWidth, imageHeight;
        private bool originalMoveContent;
        private bool eventsHooked;
        private bool moveDisabled;
        private readonly List<Point2d> anglePoints = new();
        private readonly List<HDrawingObject> detachedRois = new();
        private NeedleAngleMeasurement measuredAngles;

        private bool isMeasuringAngles;
        public bool IsMeasuringAngles
        {
            get => isMeasuringAngles;
            private set
            {
                SetProperty(ref isMeasuringAngles, value);
                ApplyMeasuredAnglesCmd.RaiseCanExecuteChanged();
                ClearAngleMeasurementCmd.RaiseCanExecuteChanged();
            }
        }

        private string angleMeasurementMessage = "先放大正常针，再点击“图上量角”，在每条针体直边上各点两点。";
        public string AngleMeasurementMessage
        {
            get => angleMeasurementMessage;
            private set => SetProperty(ref angleMeasurementMessage, value);
        }

        public DelegateCommand MeasureAnglesCmd { get; }
        public DelegateCommand ApplyMeasuredAnglesCmd { get; }
        public DelegateCommand ClearAngleMeasurementCmd { get; }

        public PersonalizationViewModel()
        {
            Title = "个性化配置";
            MeasureAnglesCmd = new DelegateCommand(StartAngleMeasurement);
            ApplyMeasuredAnglesCmd = new DelegateCommand(ApplyMeasuredAngles,
                () => !IsMeasuringAngles && measuredAngles?.Success == true);
            ClearAngleMeasurementCmd = new DelegateCommand(ClearAngleMeasurement,
                () => angleImage != null);
        }

        void StartAngleMeasurement()
        {
            ClearAngleMeasurement();
            try
            {
                angleWindow = imageWindowInfo?.WindowControlWPF;
                if (angleWindow?.HalconWindow == null)
                    throw new InvalidOperationException("请在区域参数窗口打开个性化，并先加载图像。");
                angleImage = imageWindowInfo.CopyCurrentImage();
                if (!angleImage.IsInitialized())
                    throw new InvalidOperationException("左侧没有可量角的图像，请先加载工作区域图像。");
                sourceImage = imageWindowInfo.MyImage;
                HOperatorSet.GetImageSize(angleImage, out HTuple width, out HTuple height);
                using (width) using (height) { imageWidth = width.I; imageHeight = height.I; }
                originalMoveContent = angleWindow.HMoveContent;
                angleWindow.HMoveContent = false;
                moveDisabled = true;
                // 暂时分离交互ROI，避免点选测量点时误拖动已有区域；结束后原样附回。
                foreach (var roi in imageWindowInfo.DrawingObjList.Where(r => r.DrawingObject != null))
                {
                    angleWindow.HalconWindow.DetachDrawingObjectFromWindow(roi.DrawingObject);
                    detachedRois.Add(roi.DrawingObject);
                }
                eventsHooked = true;
                angleWindow.HMouseDown += OnAngleMouseDown;
                angleWindow.HMouseMove += OnAngleMouseMove;
                angleWindow.PreviewMouseRightButtonDown += OnAngleRightButton;
                angleWindow.Unloaded += OnAngleWindowUnloaded;
                IsMeasuringAngles = true;
                AngleMeasurementMessage = "在左侧图像点第1条直边的起点（1/4）；滚轮可缩放，右键可取消。";
                RedrawAngleOverlay();
            }
            catch (Exception ex)
            {
                ClearAngleMeasurement();
                AngleMeasurementMessage = ex.Message;
            }
        }

        void OnAngleMouseDown(object sender, HSmartWindowControlWPF.HMouseEventArgsWPF e)
        {
            if (!IsMeasuringAngles || !IsAngleLeftButton(e)) return;
            if (!IsCurrentAngleImage()) { ClearAngleMeasurement(); AngleMeasurementMessage = "图像已切换，请重新量角。"; return; }
            if (!double.IsFinite(e.Row) || !double.IsFinite(e.Column) || e.Row < 0 || e.Column < 0
                || e.Row >= imageHeight || e.Column >= imageWidth) return;
            var point = new Point2d(e.Column, e.Row);
            if (anglePoints.Count % 2 == 1)
            {
                var first = anglePoints[^1];
                if (Math.Sqrt(Math.Pow(point.X - first.X, 2) + Math.Pow(point.Y - first.Y, 2)) < 5)
                {
                    AngleMeasurementMessage = "同一条边的两点太近，请点选更远的直边位置。";
                    return;
                }
            }
            anglePoints.Add(point);
            if (anglePoints.Count == 4)
            {
                measuredAngles = NeedleAngleMeasurement.Measure(anglePoints[0], anglePoints[1], anglePoints[2], anglePoints[3]);
                StopAngleInteraction();
                IsMeasuringAngles = false;
                AngleMeasurementMessage = measuredAngles.Success
                    ? $"夹角：{measuredAngles.OpeningDegrees:F2}°\n中心线方向：{measuredAngles.DirectionDegrees:F2}°\n第1边：{measuredAngles.FirstEdgeDegrees:F2}°；第2边：{measuredAngles.SecondEdgeDegrees:F2}°\n核对标线后，可点击“采用测量角度”。"
                    : measuredAngles.FailureReason;
                ApplyMeasuredAnglesCmd.RaiseCanExecuteChanged();
            }
            else
                AngleMeasurementMessage = anglePoints.Count switch
                {
                    1 => "点第1条直边的终点（2/4）。",
                    2 => "点第2条直边的起点（3/4），请避开圆形底座。",
                    _ => "点第2条直边的终点（4/4）。"
                };
            try { RedrawAngleOverlay(); }
            catch (Exception ex) { ClearAngleMeasurement(); AngleMeasurementMessage = "量角显示失败：" + ex.Message; }
        }

        void OnAngleMouseMove(object sender, HSmartWindowControlWPF.HMouseEventArgsWPF e)
        {
            if (!IsMeasuringAngles || anglePoints.Count % 2 == 0) return;
            if (!IsCurrentAngleImage()) { ClearAngleMeasurement(); AngleMeasurementMessage = "图像已切换，请重新量角。"; return; }
            if (!double.IsFinite(e.Row) || !double.IsFinite(e.Column) || e.Row < 0 || e.Column < 0
                || e.Row >= imageHeight || e.Column >= imageWidth) return;
            try { RedrawAngleOverlay(new Point2d(e.Column, e.Row)); }
            catch (Exception ex) { ClearAngleMeasurement(); AngleMeasurementMessage = "量角显示失败：" + ex.Message; }
        }

        bool IsCurrentAngleImage() => angleWindow == imageWindowInfo?.WindowControlWPF
            && ReferenceEquals(sourceImage, imageWindowInfo.MyImage) && sourceImage?.IsInitialized() == true;

        static bool IsAngleLeftButton(HSmartWindowControlWPF.HMouseEventArgsWPF e)
        {
            var button = e.GetType().GetProperty("Button")?.GetValue(e);
            return button is MouseButton mouse ? mouse == MouseButton.Left
                : button is int native ? native == 1 : Mouse.LeftButton == MouseButtonState.Pressed;
        }

        void OnAngleRightButton(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            ClearAngleMeasurement();
            AngleMeasurementMessage = "已取消量角，参数未改变。";
        }

        void OnAngleWindowUnloaded(object sender, RoutedEventArgs e) => ClearAngleMeasurement();

        void RedrawAngleOverlay(Point2d? preview = null)
        {
            if (angleWindow?.HalconWindow == null || angleImage?.IsInitialized() != true || !IsCurrentAngleImage()) return;
            imageWindowInfo.DisplayReduceRegions();
            var window = angleWindow.HalconWindow;
            for (int i = 0; i < anglePoints.Count; i++)
            {
                var point = anglePoints[i];
                window.SetColor(i < 2 ? "cyan" : "orange");
                window.DispCross(point.Y, point.X, 4, 0);
                window.DispText((i + 1).ToString(), "image", point.Y, point.X, "yellow", "box", "false");
                if (i % 2 == 1)
                {
                    var start = anglePoints[i - 1];
                    window.DispLine(start.Y, start.X, point.Y, point.X);
                }
            }
            if (preview.HasValue && anglePoints.Count % 2 == 1)
            {
                var start = anglePoints[^1];
                window.SetColor(anglePoints.Count < 2 ? "cyan" : "orange");
                window.DispLine(start.Y, start.X, preview.Value.Y, preview.Value.X);
            }
            if (measuredAngles?.Success == true)
            {
                var tip = measuredAngles.Intersection;
                // 交点可能远在图外，此时仍显示数值，但不绘制极长的外推线。
                if (tip.X >= -imageWidth && tip.X <= imageWidth * 2 && tip.Y >= -imageHeight && tip.Y <= imageHeight * 2)
                {
                    foreach (int index in new[] { 0, 2 })
                    {
                        var point = anglePoints[index];
                        window.SetColor(index == 0 ? "cyan" : "orange");
                        window.DispLine(point.Y, point.X, tip.Y, tip.X);
                    }
                    double radians = measuredAngles.DirectionDegrees * Math.PI / 180;
                    double length = Math.Max(20, Math.Min(imageWidth, imageHeight) * .08);
                    window.SetColor("yellow");
                    window.DispCross(tip.Y, tip.X, 6, 0);
                    window.DispLine(tip.Y, tip.X, tip.Y - Math.Sin(radians) * length, tip.X - Math.Cos(radians) * length);
                    window.DispText($"Angle {measuredAngles.OpeningDegrees:F2} deg / Axis {measuredAngles.DirectionDegrees:F2} deg",
                        "window", 10, 10, "yellow", "box", "false");
                }
            }
        }

        void StopAngleInteraction()
        {
            if (angleWindow == null) return;
            if (eventsHooked)
            {
                angleWindow.HMouseDown -= OnAngleMouseDown;
                angleWindow.HMouseMove -= OnAngleMouseMove;
                angleWindow.PreviewMouseRightButtonDown -= OnAngleRightButton;
                eventsHooked = false;
            }
            if (moveDisabled)
            {
                angleWindow.HMoveContent = originalMoveContent;
                moveDisabled = false;
            }
            foreach (var roi in detachedRois)
            {
                if (angleWindow.HalconWindow == null || imageWindowInfo == null ||
                    !imageWindowInfo.DrawingObjList.Any(r => ReferenceEquals(r.DrawingObject, roi))) continue;
                try { angleWindow.HalconWindow.AttachDrawingObjectToWindow(roi); }
                catch (HalconException) { /* 原区域窗口可能已经关闭或清空。 */ }
            }
            detachedRois.Clear();
        }

        void ClearAngleMeasurement()
        {
            StopAngleInteraction();
            if (angleWindow != null)
            {
                angleWindow.Unloaded -= OnAngleWindowUnloaded;
                if (angleImage != null && IsCurrentAngleImage())
                {
                    try { imageWindowInfo.DisplayReduceRegions(); }
                    catch (HalconException) { /* 关闭区域窗口时无需恢复显示。 */ }
                }
            }
            angleImage?.Dispose(); angleImage = null;
            sourceImage = null; angleWindow = null;
            anglePoints.Clear(); measuredAngles = null;
            IsMeasuringAngles = false;
            AngleMeasurementMessage = "先放大正常针，再点击“图上量角”，在每条针体直边上各点两点。";
        }

        void ApplyMeasuredAngles()
        {
            if (measuredAngles?.Success != true || IsMeasuringAngles) return;
            var info = RegionInfo.DeepLearningInfo;
            double direction = Math.Round(measuredAngles.DirectionDegrees, 2);
            double opening = Math.Round(measuredAngles.OpeningDegrees, 2);
            var geometry = new NeedleGeometryConstraints
            {
                DirectionDegrees = direction,
                AxisToleranceDegrees = info.BeautyNeedleAxisTolerance,
                TipAngleDegrees = opening,
                TipAngleToleranceDegrees = info.BeautyNeedleTipAngleTolerance
            };
            if (!geometry.IsValid)
            {
                AngleMeasurementMessage = "测得的夹角不在10°至150°范围内，或与当前夹角容差不兼容，请核对两条针体侧边。";
                return;
            }
            info.BeautyNeedleDirectionAngle = direction;
            info.BeautyNeedleTipAngle = opening;
            AngleMeasurementMessage = $"已采用：方向 {measuredAngles.DirectionDegrees:F2}°，夹角 {measuredAngles.OpeningDegrees:F2}°。容差未改变。";
        }

        public override void OnDialogClosed()
        {
            try
            {
                ClearAngleMeasurement();
                GlobalData.Instance.Save();
            }
            catch (Exception ex)
            {
                MessageBox.Show("关闭窗口时发生错误: " + ex.Message);
            }
        }
        public override void OnDialogOpened(IDialogParameters parameters)
        {
            try
            {
                RegionInfo = parameters.GetValue<RegionInfo>("RegionInfo");
                var owner = parameters.ContainsKey("LocalizationCellInfo")
                    ? parameters.GetValue<LocalizationCellInfo>("LocalizationCellInfo") : null;
                LocalizationCellInfo = owner?.HalconWindowInfo?.Regions.Contains(RegionInfo) == true ? owner
                    : GlobalData.Instance.proInfo.LocalizationCellInfos.FirstOrDefault(c => c.HalconWindowInfo.Regions.Contains(RegionInfo));
                RaisePropertyChanged(nameof(IsTemplateRegion));
                SelectedTabIndex = RegionInfo.ModeIndex == 1 ? 2 : LocalizationCellInfo?.ProcessInfo.IsFreeTcpTrigger == true ? 1 : 0;
                imageWindowInfo = parameters.ContainsKey("HalconWindowInfo")
                    ? parameters.GetValue<HalconWindowInfo>("HalconWindowInfo") : null;
            }
            catch (Exception ex)
            {
                MessageBox.Show("打开窗口时发生错误: " + ex.Message);
            }
        }
    }
}
