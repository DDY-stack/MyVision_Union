using HalconDotNet;
using Models.Structures;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using Prism.Commands;
using Prism.Services.Dialogs;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace MyVision.RegionConfigViewModel
{
    public partial class MakeTemplateViewModel : BaseDialogViewModel
    {
        public HalconWindowInfo HalconWindowInfo { get; } = new HalconWindowInfo();

        private TemplateMatchingInfo info = new TemplateMatchingInfo();
        public TemplateMatchingInfo Info
        {
            get { return info; }
            set { SetProperty(ref info, value); }
        }

        private bool drawModel;
        public bool DrawModel
        {
            get { return drawModel; }
            set
            {
                if (SetProperty(ref drawModel, value))
                {
                    RaisePropertyChanged(nameof(CanEdit));
                }
            }
        }

        public bool CanEdit => !DrawModel && windowReady && !initializing && !isClosed;

        private bool isReduceRegion;
        public bool IsReduceRegion
        {
            get { return isReduceRegion; }
            private set
            {
                if (SetProperty(ref isReduceRegion, value))
                {
                    RaisePropertyChanged(nameof(IsTemplateMode));
                    RaisePropertyChanged(nameof(ConfirmButtonText));
                    RaisePropertyChanged(nameof(ResetButtonText));
                }
            }
        }

        public bool IsTemplateMode => !IsReduceRegion;
        public string ConfirmButtonText => IsReduceRegion ? "保存屏蔽区域" : "确定";
        public string ResetButtonText => IsReduceRegion ? "清空屏蔽" : "恢复";

        public bool IsShapeTemplate
        {
            get { return Info == null || Info.ModelClass != ModelClass.ncc; }
            set
            {
                if (!value || Info == null)
                    return;
                Info.ModelClass = ModelClass.shape;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsNccTemplate));
            }
        }

        public bool IsNccTemplate
        {
            get { return Info != null && Info.ModelClass == ModelClass.ncc; }
            set
            {
                if (!value || Info == null)
                    return;
                Info.ModelClass = ModelClass.ncc;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(IsShapeTemplate));
            }
        }

        private bool isEditMode;
        public bool IsEditMode
        {
            get { return isEditMode; }
            set { SetProperty(ref isEditMode, value); }
        }

        private int brushSize = 20;
        public int BrushSize
        {
            get { return brushSize; }
            set { SetProperty(ref brushSize, Math.Max(1, value)); }
        }

        private bool isCircleBrush = true;
        public bool IsCircleBrush
        {
            get { return isCircleBrush; }
            set
            {
                if (SetProperty(ref isCircleBrush, value) && value)
                    IsRectBrush = false;
            }
        }

        private bool isRectBrush;
        public bool IsRectBrush
        {
            get { return isRectBrush; }
            set
            {
                if (SetProperty(ref isRectBrush, value) && value)
                    IsCircleBrush = false;
            }
        }

        private int thresholdValue = 128;
        public int ThresholdValue
        {
            get { return thresholdValue; }
            set { SetProperty(ref thresholdValue, Math.Max(0, Math.Min(255, value))); }
        }

        private bool isBrightThreshold = true;
        public bool IsBrightThreshold
        {
            get { return isBrightThreshold; }
            set
            {
                if (SetProperty(ref isBrightThreshold, value) && value)
                    IsDarkThreshold = false;
            }
        }

        private bool isDarkThreshold;
        public bool IsDarkThreshold
        {
            get { return isDarkThreshold; }
            set
            {
                if (SetProperty(ref isDarkThreshold, value) && value)
                    IsBrightThreshold = false;
            }
        }

        private string paintAction = "draw";

        HObject brushRegion = new HObject();
        HObject finalRegion = new HObject();
        HObject imageBk = new HObject();
        HObject previewImage = new HObject();
        HObject imageDomain = new HObject();
        bool windowReady;
        bool eventsHooked;
        bool initializing;
        bool isClosed;
        int dialogVersion;

        public IEnumerable<MatchChannel> MatchChannels => Enum.GetValues(typeof(MatchChannel)).Cast<MatchChannel>();

        public DelegateCommand<string> DrawAndWipeCmd { get; }
        public DelegateCommand ThresholdRegionCmd { get; }
        public DelegateCommand OpeningRegionCmd { get; }
        public DelegateCommand ClosingRegionCmd { get; }
        public DelegateCommand FillRegionCmd { get; }
        public DelegateCommand EndDrawCmd { get; }
        public DelegateCommand ConfirmCmd { get; }

        public MakeTemplateViewModel()
        {
            Title = "制作模板";
            DrawAndWipeCmd = new DelegateCommand<string>(StartDrawAndWipe);
            ThresholdRegionCmd = new DelegateCommand(ThresholdRegion);
            OpeningRegionCmd = new DelegateCommand(OpeningRegion);
            ClosingRegionCmd = new DelegateCommand(ClosingRegion);
            FillRegionCmd = new DelegateCommand(FillRegion);
            EndDrawCmd = new DelegateCommand(EndDraw);
            ConfirmCmd = new DelegateCommand(Confirm);
            InitializeContourEditor();
        }

        public override async void OnDialogOpened(IDialogParameters parameters)
        {
            int version = ++dialogVersion;
            isClosed = false;
            initializing = true;
            RaisePropertyChanged(nameof(CanEdit));
            try
            {
                IsReduceRegion = parameters.ContainsKey("IsReduceRegion") && parameters.GetValue<bool>("IsReduceRegion");
                if (!IsReduceRegion)
                {
                    Info = parameters.GetValue<TemplateMatchingInfo>("TemplateMatchingInfo") ?? new TemplateMatchingInfo();
                    Info.PropertyChanged += OnInfoPropertyChanged;
                    RaisePropertyChanged(nameof(IsShapeTemplate));
                    RaisePropertyChanged(nameof(IsNccTemplate));
                }
                IsEditMode = !IsReduceRegion && parameters.ContainsKey("IsEdit") && parameters.GetValue<bool>("IsEdit");
                Title = IsReduceRegion ? "涂抹屏蔽区域" : (IsEditMode ? "修改模板" : "制作模板");
                var img = parameters.GetValue<HObject>("Image");
                if (img != null && img.IsInitialized())
                {
                    imageBk.Dispose();
                    HOperatorSet.CopyImage(img, out imageBk);
                    imageDomain.Dispose();
                    HOperatorSet.GetDomain(imageBk, out imageDomain);
                }

                ResetPaintRegion();
                if (IsReduceRegion)
                {
                    var existing = parameters.GetValue<HObject>("ReduceRegion");
                    if (existing != null && existing.IsInitialized())
                    {
                        finalRegion.Dispose();
                        HOperatorSet.CopyObj(existing, out finalRegion, 1, -1);
                        ClipPaintRegion();
                    }
                }

                await WaitWindowReady(version);
                if (isClosed || version != dialogVersion)
                    return;
                if (!windowReady)
                    throw new InvalidOperationException("图像窗口未初始化，请关闭后重新打开。");
                HookWindowEvents();
                ApplyChannelPreview();
                if (IsEditMode)
                    LoadExistingRegion();
                initializing = false;
                RaisePropertyChanged(nameof(CanEdit));
                NotifyContourEditor();
                QueueRedraw();
            }
            catch (Exception ex)
            {
                if (!isClosed && version == dialogVersion)
                    MessageBox.Show(ex.Message);
            }
            finally
            {
                if (!isClosed && version == dialogVersion)
                {
                    initializing = false;
                    RaisePropertyChanged(nameof(CanEdit));
                }
            }
        }

        public override void OnDialogClosed()
        {
            isClosed = true;
            dialogVersion++;
            EndDraw();
            UnhookWindowEvents();
            try
            {
                HalconWindowInfo.WindowControlWPF?.HalconWindow?.DetachBackgroundFromWindow();
            }
            catch
            {
            }
            brushRegion.Dispose();
            brushRegion = new HObject();
            finalRegion.Dispose();
            finalRegion = new HObject();
            previewImage.Dispose();
            previewImage = new HObject();
            imageBk.Dispose();
            imageBk = new HObject();
            imageDomain.Dispose();
            imageDomain = new HObject();
            DisposeContourEditor();
            HalconWindowInfo.MyImage?.Dispose();
            HalconWindowInfo.MyImage = new HObject();
            HalconWindowInfo.MyImageWidth?.Dispose();
            HalconWindowInfo.MyImageWidth = new HTuple();
            HalconWindowInfo.MyImageHeight?.Dispose();
            HalconWindowInfo.MyImageHeight = new HTuple();
            if (!IsReduceRegion && Info != null)
                Info.PropertyChanged -= OnInfoPropertyChanged;
            windowReady = false;
            initializing = false;
            RaisePropertyChanged(nameof(CanEdit));
        }

        async Task WaitWindowReady(int version)
        {
            for (int i = 0; i < 100 && !windowReady && !isClosed && version == dialogVersion; i++)
            {
                var hSmart = HalconWindowInfo.WindowControlWPF;
                if (hSmart?.HalconWindow != null)
                {
                    hSmart.HMoveContent = false;
                    hSmart.ContextMenu = null;
                    try
                    {
                        hSmart.HalconWindow.SetWindowParam("graphics_stack_max_element_num", 2000);
                    }
                    catch
                    {
                    }
                    var dispatcher = hSmart.Dispatcher ?? Application.Current?.Dispatcher;
                    if (dispatcher != null)
                    {
                        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                    }
                    if (isClosed || version != dialogVersion)
                        return;
                    windowReady = true;
                    break;
                }
                await Task.Delay(50);
            }
        }

        void HookWindowEvents()
        {
            var hSmart = HalconWindowInfo.WindowControlWPF;
            if (hSmart == null || eventsHooked)
                return;
            hSmart.HMouseMove += OnHMouseMove;
            hSmart.HMouseDown += OnHMouseDown;
            hSmart.HMouseUp += OnHMouseUp;
            hSmart.MouseLeave += OnContourMouseLeave;
            hSmart.PreviewMouseRightButtonDown += OnPreviewMouseRightButtonDown;
            hSmart.MouseRightButtonUp += OnMouseRightButtonUp;
            eventsHooked = true;
        }

        void UnhookWindowEvents()
        {
            var hSmart = HalconWindowInfo.WindowControlWPF;
            if (hSmart == null || !eventsHooked)
                return;
            hSmart.HMouseMove -= OnHMouseMove;
            hSmart.HMouseDown -= OnHMouseDown;
            hSmart.HMouseUp -= OnHMouseUp;
            hSmart.MouseLeave -= OnContourMouseLeave;
            hSmart.PreviewMouseRightButtonDown -= OnPreviewMouseRightButtonDown;
            hSmart.MouseRightButtonUp -= OnMouseRightButtonUp;
            eventsHooked = false;
        }

        void OnInfoPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (isClosed || IsReduceRegion || initializing || DrawModel)
                return;
            if (e.PropertyName == nameof(TemplateMatchingInfo.MatchChannel))
                ApplyChannelPreview();
            else if (e.PropertyName == nameof(TemplateMatchingInfo.ModelClass))
            {
                RaisePropertyChanged(nameof(IsShapeTemplate));
                RaisePropertyChanged(nameof(IsNccTemplate));
                RaisePropertyChanged(nameof(CanUseContourEditor));
            }
        }

        void QueueRedraw()
        {
            if (isClosed)
                return;
            int version = dialogVersion;
            var dispatcher = HalconWindowInfo.WindowControlWPF?.Dispatcher ?? Application.Current?.Dispatcher;
            if (dispatcher == null)
            {
                Redraw(false);
                return;
            }
            Action redraw = () =>
            {
                if (!isClosed && version == dialogVersion)
                    Redraw(false);
            };
            dispatcher.BeginInvoke(redraw, DispatcherPriority.Loaded);
            dispatcher.BeginInvoke(redraw, DispatcherPriority.ContextIdle);
        }

        void ApplyChannelPreview()
        {
            var window = HalconWindowInfo.WindowControlWPF?.HalconWindow;
            if (isClosed || window == null || !imageBk.IsInitialized())
                return;
            try
            {
                window.DetachBackgroundFromWindow();
            }
            catch
            {
            }

            HObject extracted;
            if (IsReduceRegion)
                HOperatorSet.CopyImage(imageBk, out extracted);
            else
                extracted = TemplateMatchingInfo.ExtractMatchImage(imageBk, Info.MatchChannel);
            previewImage.Dispose();
            previewImage = extracted;
            if (HalconWindowInfo.MyImage != null && HalconWindowInfo.MyImage.IsInitialized())
                HalconWindowInfo.MyImage.Dispose();
            HOperatorSet.CopyImage(previewImage, out HalconWindowInfo.MyImage);
            HalconWindowInfo.MyImageWidth?.Dispose();
            HalconWindowInfo.MyImageHeight?.Dispose();
            HOperatorSet.GetImageSize(previewImage, out HalconWindowInfo.MyImageWidth, out HalconWindowInfo.MyImageHeight);
            HOperatorSet.AttachBackgroundToWindow(previewImage, window);
            HalconWindowInfo.WindowControlWPF.SetFullImagePart();
            Redraw(false);
            QueueRedraw();
        }

        void ResetPaintRegion()
        {
            finalRegion.Dispose();
            finalRegion = new HObject();
        }

        void ClipPaintRegion()
        {
            if (!IsReduceRegion || !IsRegionValid(finalRegion) || !imageDomain.IsInitialized())
                return;
            HOperatorSet.Union1(finalRegion, out HObject combined);
            try
            {
                HOperatorSet.Intersection(combined, imageDomain, out HObject clipped);
                finalRegion.Dispose();
                finalRegion = clipped;
            }
            finally
            {
                combined.Dispose();
            }
        }

        void LoadExistingRegion()
        {
            Info.EnsureRegionLoaded(forceReload: true);
            if (IsRegionValid(Info.TemplateRegion))
            {
                finalRegion.Dispose();
                HOperatorSet.CopyObj(Info.TemplateRegion, out finalRegion, 1, -1);
                Redraw(false);
                QueueRedraw();
            }
            LoadExistingContours();
        }

        void BuildBrush()
        {
            int size = Math.Max(1, BrushSize);
            brushRegion.Dispose();
            if (IsRectBrush)
                HOperatorSet.GenRectangle1(out brushRegion, 0, 0, size, size);
            else
                HOperatorSet.GenCircle(out brushRegion, size, size, size);
        }

        void StartDrawAndWipe(string actionType)
        {
            if (!CanEdit || IsContourEditing)
                return;
            try
            {
                if (!imageBk.IsInitialized())
                {
                    MessageBox.Show("未加载图片");
                    return;
                }
                if (actionType == "recover")
                {
                    finalRegion.Dispose();
                    finalRegion = new HObject();
                    Redraw(false);
                    return;
                }
                if (actionType == "wipe" && !IsRegionValid(finalRegion))
                {
                    MessageBox.Show("请先画出区域，再使用擦区域");
                    return;
                }

                BuildBrush();
                paintAction = actionType;
                DrawModel = true;
                Redraw(true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void ThresholdRegion()
        {
            if (!CanEdit || IsContourEditing)
                return;
            HObject src = null;
            HObject region = null;
            bool ownSrc = false;
            try
            {
                if (!imageBk.IsInitialized())
                {
                    MessageBox.Show("未加载图片");
                    return;
                }

                if (IsReduceRegion)
                {
                    HOperatorSet.CountChannels(imageBk, out HTuple channels);
                    using (channels)
                    {
                        if (channels.I == 3)
                            HOperatorSet.Rgb1ToGray(imageBk, out src);
                        else
                            HOperatorSet.AccessChannel(imageBk, out src, 1);
                    }
                    ownSrc = true;
                }
                else if (previewImage != null && previewImage.IsInitialized())
                {
                    src = previewImage;
                }
                else
                {
                    src = TemplateMatchingInfo.ExtractMatchImage(imageBk, Info.MatchChannel);
                    ownSrc = true;
                }

                int th = Math.Max(0, Math.Min(255, ThresholdValue));
                double minGray = IsDarkThreshold ? 0 : th;
                double maxGray = IsDarkThreshold ? th : 255;
                HOperatorSet.Threshold(src, out region, minGray, maxGray);
                if (!IsRegionValid(region))
                {
                    MessageBox.Show("当前阈值没有分割出区域");
                    return;
                }

                finalRegion.Dispose();
                HOperatorSet.CopyObj(region, out finalRegion, 1, -1);
                ClipPaintRegion();
                Redraw(false);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
            finally
            {
                region?.Dispose();
                if (ownSrc)
                    src?.Dispose();
            }
        }

        void OpeningRegion()
        {
            if (!CanEdit || IsContourEditing)
                return;
            try
            {
                if (!IsRegionValid(finalRegion))
                {
                    MessageBox.Show("请先画出区域");
                    return;
                }
                double radius = Math.Max(0.5, BrushSize);
                HOperatorSet.OpeningCircle(finalRegion, out HObject opened, radius);
                finalRegion.Dispose();
                finalRegion = opened;
                ClipPaintRegion();
                Redraw(false);
                if (!IsRegionValid(finalRegion))
                {
                    MessageBox.Show("开运算后区域为空，请减小画笔大小后再试");
                    return;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void ClosingRegion()
        {
            if (!CanEdit || IsContourEditing)
                return;
            try
            {
                if (!IsRegionValid(finalRegion))
                {
                    MessageBox.Show("请先画出区域");
                    return;
                }
                double radius = Math.Max(0.5, BrushSize);
                HOperatorSet.ClosingCircle(finalRegion, out HObject closed, radius);
                finalRegion.Dispose();
                finalRegion = closed;
                ClipPaintRegion();
                Redraw(false);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void FillRegion()
        {
            if (!CanEdit || IsContourEditing)
                return;
            try
            {
                if (!IsRegionValid(finalRegion))
                {
                    MessageBox.Show("请先画出区域");
                    return;
                }
                HOperatorSet.FillUp(finalRegion, out HObject filled);
                finalRegion.Dispose();
                finalRegion = filled;
                ClipPaintRegion();
                Redraw(false);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void EndDraw()
        {
            if (!DrawModel)
                return;
            FinishContourInteraction();
            DrawModel = false;
            Redraw(false);
        }

        void OnHMouseMove(object sender, HSmartWindowControlWPF.HMouseEventArgsWPF e)
        {
            if (!DrawModel)
                return;

            if (RunContourMouseAction(() => HandleContourMouseMove(e)))
                return;

            bool painting = Mouse.LeftButton == MouseButtonState.Pressed || IsLeftButton(e);
            if (painting)
                ApplyBrush(e.Row, e.Column);
            Redraw(true, e.Row, e.Column);
        }

        void OnHMouseDown(object sender, HSmartWindowControlWPF.HMouseEventArgsWPF e)
        {
            if (!DrawModel)
                return;
            if (!IsLeftButton(e) && Mouse.LeftButton != MouseButtonState.Pressed)
                return;
            if (RunContourMouseAction(() => HandleContourMouseDown(e)))
                return;
            ApplyBrush(e.Row, e.Column);
            Redraw(true, e.Row, e.Column);
        }

        void OnPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!DrawModel)
                return;
            e.Handled = true;
            EndDraw();
        }

        void OnMouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (DrawModel)
                EndDraw();
        }

        void ApplyBrush(double row, double col)
        {
            if (!IsPointInside(row, col))
                return;
            if (!IsRegionValid(brushRegion))
                BuildBrush();
            HObject brushAffine = CreatePositionedBrush(row, col);
            try
            {
                if (paintAction == "draw")
                {
                    if (IsRegionValid(finalRegion))
                    {
                        HOperatorSet.Union2(finalRegion, brushAffine, out HObject merged);
                        finalRegion.Dispose();
                        finalRegion = merged;
                    }
                    else
                    {
                        finalRegion.Dispose();
                        HOperatorSet.CopyObj(brushAffine, out finalRegion, 1, -1);
                    }
                }
                else if (IsRegionValid(finalRegion))
                {
                    HOperatorSet.Difference(finalRegion, brushAffine, out HObject remain);
                    finalRegion.Dispose();
                    finalRegion = remain;
                }
                ClipPaintRegion();
            }
            finally
            {
                brushAffine.Dispose();
            }
        }

        void Redraw(bool showBrush, double? row = null, double? col = null)
        {
            if (isClosed)
                return;
            var window = HalconWindowInfo.WindowControlWPF?.HalconWindow;
            if (window == null)
                return;

            window.ClearWindow();
            window.SetDraw("fill");
            if (!IsContourEditing && IsRegionValid(finalRegion))
            {
                window.SetColor(IsReduceRegion ? "blue" : "red");
                window.DispObj(finalRegion);
            }
            DrawContourEditor(window);

            if (!showBrush || !DrawModel)
                return;

            double r = row ?? HalconWindowInfo.mouseCurRow;
            double c = col ?? HalconWindowInfo.mouseCurCol;
            if (!IsPointInside(r, c) || !IsRegionValid(brushRegion))
                return;

            using (HObject brushAffine = CreatePositionedBrush(r, c))
            {
                if (IsContourEditing) window.SetDraw("margin");
                window.SetColor(IsReduceRegion ? (paintAction == "draw" ? "blue" : "yellow")
                    : (paintAction == "draw" ? "red" : "blue"));
                window.DispObj(brushAffine);
                window.SetDraw("fill");
            }
        }

        HObject CreatePositionedBrush(double row, double col)
        {
            HOperatorSet.AreaCenter(brushRegion, out HTuple area, out HTuple rowBrush, out HTuple colBrush);
            using (area)
            using (rowBrush)
            using (colBrush)
            {
                HOperatorSet.VectorAngleToRigid(rowBrush, colBrush, 0, row, col, 0, out HTuple hom);
                using (hom)
                {
                    HOperatorSet.AffineTransRegion(brushRegion, out HObject positioned, hom, "nearest_neighbor");
                    return positioned;
                }
            }
        }

        void Confirm()
        {
            if (!CanEdit)
                return;
            try
            {
                if (IsReduceRegion)
                {
                    if (!imageBk.IsInitialized())
                    {
                        MessageBox.Show("未加载图片");
                        return;
                    }
                    ClipPaintRegion();
                    RoiInfo roi = IsRegionValid(finalRegion) ? RoiInfo.FromPaintedRegion(finalRegion) : null;
                    Save(new DialogParameters { { "ReduceRoi", roi } });
                    return;
                }
                if (IsContourEditing ? contourPaths.Count == 0 : !IsRegionValid(finalRegion))
                {
                    MessageBox.Show(IsContourEditing ? "轮廓为空，请重新执行「区域转轮廓」" : "请先画出合适区域");
                    return;
                }
                if (string.IsNullOrWhiteSpace(Info.ModelName))
                {
                    MessageBox.Show("请输入模板名称");
                    return;
                }

                if (!Info.CreateModel(imageBk, finalRegion, out string error, useXld: true,
                    modelContours: IsContourEditing ? editedContours : null))
                {
                    MessageBox.Show(string.IsNullOrWhiteSpace(error) ? "创建模板失败" : error);
                    return;
                }
                if (!Info.SaveModel(imageBk, out string saveError, overwriteExisting: IsEditMode))
                {
                    if (!string.IsNullOrWhiteSpace(saveError) && saveError != "已取消保存")
                        MessageBox.Show(saveError);
                    return;
                }

                MessageBox.Show(string.IsNullOrWhiteSpace(error)
                    ? (IsEditMode ? "模板已修改并保存" : "模板制作并保存成功")
                    : "模板已保存。" + error);
                Save();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        bool IsPointInside(double row, double col)
        {
            if (isClosed || !imageDomain.IsInitialized())
                return false;
            HOperatorSet.TestRegionPoint(imageDomain, row, col, out HTuple isInside);
            using (isInside)
                return isInside.Length > 0 && isInside.I != 0;
        }

        static bool IsRegionValid(HObject region)
        {
            if (region == null || !region.IsInitialized())
                return false;
            HOperatorSet.AreaCenter(region, out HTuple area, out HTuple row, out HTuple col);
            using (area)
            using (row)
            using (col)
            {
                if (area.Length == 0)
                    return false;
                using (HTuple total = area.TupleSum())
                    return total.D > 0;
            }
        }

        static bool IsLeftButton(HSmartWindowControlWPF.HMouseEventArgsWPF e)
        {
            try
            {
                var prop = e.GetType().GetProperty("Button");
                if (prop == null)
                    return false;
                var value = prop.GetValue(e);
                if (value is MouseButton button)
                    return button == MouseButton.Left;
                if (value is int n)
                    return n == 1;
            }
            catch
            {
            }
            return false;
        }
    }
}
