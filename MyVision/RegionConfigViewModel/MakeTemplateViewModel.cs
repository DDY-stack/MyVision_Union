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
    public class MakeTemplateViewModel : BaseDialogViewModel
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
                    RaisePropertyChanged(nameof(CanEdit));
            }
        }

        public bool CanEdit => !DrawModel;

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
        bool windowReady;
        bool eventsHooked;
        bool initializing;

        public IEnumerable<MatchChannel> MatchChannels => Enum.GetValues(typeof(MatchChannel)).Cast<MatchChannel>();

        public DelegateCommand<string> DrawAndWipeCmd { get; }
        public DelegateCommand ThresholdRegionCmd { get; }
        public DelegateCommand OpeningRegionCmd { get; }
        public DelegateCommand FillRegionCmd { get; }
        public DelegateCommand EndDrawCmd { get; }
        public DelegateCommand ConfirmCmd { get; }

        public MakeTemplateViewModel()
        {
            Title = "制作模板";
            DrawAndWipeCmd = new DelegateCommand<string>(StartDrawAndWipe);
            ThresholdRegionCmd = new DelegateCommand(ThresholdRegion);
            OpeningRegionCmd = new DelegateCommand(OpeningRegion);
            FillRegionCmd = new DelegateCommand(FillRegion);
            EndDrawCmd = new DelegateCommand(EndDraw);
            ConfirmCmd = new DelegateCommand(Confirm);
        }

        public override async void OnDialogOpened(IDialogParameters parameters)
        {
            try
            {
                Info = parameters.GetValue<TemplateMatchingInfo>("TemplateMatchingInfo") ?? new TemplateMatchingInfo();
                Info.PropertyChanged += OnInfoPropertyChanged;
                IsEditMode = parameters.ContainsKey("IsEdit") && parameters.GetValue<bool>("IsEdit");
                Title = IsEditMode ? "修改模板" : "制作模板";
                var img = parameters.GetValue<HObject>("Image");
                if (img != null && img.IsInitialized())
                    HOperatorSet.CopyImage(img, out imageBk);

                initializing = true;
                await WaitWindowReady();
                HookWindowEvents();
                if (IsEditMode)
                    LoadExistingRegion();
                else
                    ResetPaintRegion();
                ApplyChannelPreview();
                initializing = false;
                QueueRedraw();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        public override void OnDialogClosed()
        {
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
            if (Info != null)
                Info.PropertyChanged -= OnInfoPropertyChanged;
            windowReady = false;
            initializing = false;
        }

        async Task WaitWindowReady()
        {
            for (int i = 0; i < 100 && !windowReady; i++)
            {
                var hSmart = HalconWindowInfo.WindowControlWPF;
                if (hSmart?.HalconWindow != null)
                {
                    hSmart.HMoveContent = false;
                    hSmart.ContextMenu = null;
                    try
                    {
                        hSmart.HalconWindow.SetWindowParam("graphics_stack_max_element_num", 1000);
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
            hSmart.PreviewMouseRightButtonDown -= OnPreviewMouseRightButtonDown;
            hSmart.MouseRightButtonUp -= OnMouseRightButtonUp;
            eventsHooked = false;
        }

        void OnInfoPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (initializing || DrawModel)
                return;
            if (e.PropertyName == nameof(TemplateMatchingInfo.MatchChannel))
                ApplyChannelPreview();
        }

        void QueueRedraw()
        {
            var dispatcher = HalconWindowInfo.WindowControlWPF?.Dispatcher ?? Application.Current?.Dispatcher;
            if (dispatcher == null)
            {
                Redraw(false);
                return;
            }
            dispatcher.BeginInvoke(() => Redraw(false), DispatcherPriority.Loaded);
            dispatcher.BeginInvoke(() => Redraw(false), DispatcherPriority.ContextIdle);
        }

        void ApplyChannelPreview()
        {
            var window = HalconWindowInfo.WindowControlWPF?.HalconWindow;
            if (window == null || !imageBk.IsInitialized())
                return;
            try
            {
                window.DetachBackgroundFromWindow();
            }
            catch
            {
            }

            var extracted = TemplateMatchingInfo.ExtractMatchImage(imageBk, Info.MatchChannel);
            previewImage.Dispose();
            previewImage = extracted;
            if (HalconWindowInfo.MyImage != null && HalconWindowInfo.MyImage.IsInitialized())
                HalconWindowInfo.MyImage.Dispose();
            HOperatorSet.CopyImage(previewImage, out HalconWindowInfo.MyImage);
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

        void LoadExistingRegion()
        {
            if (Info.TemplateRegion != null && Info.TemplateRegion.IsInitialized())
            {
                HOperatorSet.AreaCenter(Info.TemplateRegion, out HTuple area, out _, out _);
                if (area.Length > 0 && area.D > 0)
                {
                    finalRegion.Dispose();
                    HOperatorSet.CopyObj(Info.TemplateRegion, out finalRegion, 1, -1);
                    Redraw(false);
                    QueueRedraw();
                }
            }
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

                if (previewImage != null && previewImage.IsInitialized())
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
                if (!IsRegionValid(finalRegion))
                {
                    MessageBox.Show("开运算后区域为空，请减小画笔大小后再试");
                    return;
                }
                Redraw(false);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void FillRegion()
        {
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
            DrawModel = false;
            Redraw(false);
        }

        void OnHMouseMove(object sender, HSmartWindowControlWPF.HMouseEventArgsWPF e)
        {
            if (!DrawModel)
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
            HOperatorSet.AreaCenter(brushRegion, out _, out HTuple rowBrush, out HTuple colBrush);
            HOperatorSet.VectorAngleToRigid(rowBrush, colBrush, 0, row, col, 0, out HTuple hom);
            HOperatorSet.AffineTransRegion(brushRegion, out HObject brushAffine, hom, "nearest_neighbor");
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
            }
            finally
            {
                brushAffine.Dispose();
            }
        }

        void Redraw(bool showBrush, double? row = null, double? col = null)
        {
            var window = HalconWindowInfo.WindowControlWPF?.HalconWindow;
            if (window == null)
                return;

            window.ClearWindow();
            window.SetDraw("fill");
            if (IsRegionValid(finalRegion))
            {
                window.SetColor("red");
                window.DispObj(finalRegion);
            }

            if (!showBrush || !DrawModel)
                return;

            double r = row ?? HalconWindowInfo.mouseCurRow;
            double c = col ?? HalconWindowInfo.mouseCurCol;
            if (!IsPointInside(r, c) || !IsRegionValid(brushRegion))
                return;

            HOperatorSet.AreaCenter(brushRegion, out _, out HTuple rowBrush, out HTuple colBrush);
            HOperatorSet.VectorAngleToRigid(rowBrush, colBrush, 0, r, c, 0, out HTuple hom);
            HOperatorSet.AffineTransRegion(brushRegion, out HObject brushAffine, hom, "nearest_neighbor");
            window.SetColor(paintAction == "draw" ? "red" : "blue");
            window.DispObj(brushAffine);
            brushAffine.Dispose();
        }

        void Confirm()
        {
            try
            {
                if (!IsRegionValid(finalRegion))
                {
                    MessageBox.Show("请先画出合适区域");
                    return;
                }
                if (string.IsNullOrWhiteSpace(Info.ModelName))
                {
                    MessageBox.Show("请输入模板名称");
                    return;
                }

                if (!Info.CreateModel(imageBk, finalRegion, out string error, useXld: true))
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
            if (!imageBk.IsInitialized())
                return false;
            HOperatorSet.GetDomain(imageBk, out HObject domain);
            HOperatorSet.TestRegionPoint(domain, row, col, out HTuple isInside);
            domain.Dispose();
            return isInside.I != 0;
        }

        static bool IsRegionValid(HObject region)
        {
            if (region == null || !region.IsInitialized())
                return false;
            HOperatorSet.AreaCenter(region, out HTuple area, out _, out _);
            return area.Length > 0 && area.D > 0;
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
