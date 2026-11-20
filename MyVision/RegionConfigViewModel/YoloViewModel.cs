using HalconDotNet;
using Microsoft.Win32;
using MyVision.Models.Structures;
using OnnxLibary.Yolo;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Regions;
using Prism.Services.Dialogs;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using static HalconDotNet.HDrawingObject;

namespace MyVision.RegionConfigViewModel
{
    public class YoloViewModel : BindableBase, INavigationAware
    {
        private readonly IDialogService _dialogService;

        private RegionInfo regionInfo = new RegionInfo();
        public RegionInfo RegionInfo
        {
            get { return regionInfo; }
            set { SetProperty(ref regionInfo, value); }
        }

        private HalconWindowInfo halconWindowInfo;
        public HalconWindowInfo HalconWindowInfo
        {
            get { return halconWindowInfo; }
            set { SetProperty(ref halconWindowInfo, value); }
        }

        public IEnumerable<ModelTask> ModelTasks => Enum.GetValues(typeof(ModelTask)).Cast<ModelTask>();

        public DelegateCommand LoadModelCmd { get; set; }
        public DelegateCommand SetLabelConfigCmd { get; set; }
        public DelegateCommand ClearExpectedClassCmd { get; }
        public DelegateCommand SaveAllInferRoisCmd { get; }
        public DelegateCommand ShowInferRoisCmd { get; }
        public DelegateCommand ClearInferRoisCmd { get; }
        public DelegateCommand GenerateInferRoisCmd { get; }
        public DelegateCommand<YoloInferRoi> EditInferRoiCmd { get; }
        public DelegateCommand<YoloInferRoi> SaveInferRoiCmd { get; }
        public DelegateCommand<YoloInferRoi> RemoveInferRoiCmd { get; }

        public YoloViewModel(IDialogService dialogService)
        {
            _dialogService = dialogService;
            ClearExpectedClassCmd = new DelegateCommand(() => RegionInfo.DeepLearningInfo.ExpectedClassName = null);
            LoadModelCmd = new DelegateCommand(() =>
            {
                try
                {
                    OpenFileDialog of = new OpenFileDialog
                    {
                        Title = "选择模型",
                        Filter = "onnx Files (*.onnx)|*.onnx",
                        DefaultExt = ".onnx",
                        Multiselect = false,
                        RestoreDirectory = true
                    };
                    if (of.ShowDialog() == true)
                    {
                        if (RegionInfo.DeepLearningInfo.LoadModel(of.FileName))
                            MessageBox.Show("模型加载成功");
                        else
                            MessageBox.Show("模型加载失败");
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            });
            SetLabelConfigCmd = new DelegateCommand(() =>
            {
                try
                {
                    if (RegionInfo.DeepLearningInfo.yolo == null)
                    {
                        MessageBox.Show("请先加载模型");
                        return;
                    }
                    DialogParameters dialogParameters = new DialogParameters();
                    dialogParameters.Add("LabelInfoList", RegionInfo.DeepLearningInfo.LabelInfoList);
                    _dialogService.ShowDialog("LabelInfoView", dialogParameters, callback => { });
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            });

            SaveAllInferRoisCmd = new DelegateCommand(SaveAllInferRois);
            ShowInferRoisCmd = new DelegateCommand(ShowAllInferRois);
            ClearInferRoisCmd = new DelegateCommand(() =>
            {
                RegionInfo.DeepLearningInfo.InferRois.Clear();
                HalconWindowInfo?.ClearAllRoi();
            });
            GenerateInferRoisCmd = new DelegateCommand(GenerateInferRois);
            EditInferRoiCmd = new DelegateCommand<YoloInferRoi>(EditInferRoi);
            SaveInferRoiCmd = new DelegateCommand<YoloInferRoi>(SaveOneInferRoi);
            RemoveInferRoiCmd = new DelegateCommand<YoloInferRoi>(roi =>
            {
                if (roi == null) return;
                RegionInfo.DeepLearningInfo.InferRois.Remove(roi);
                RenumberInferRois();
            });
        }

        void EnsureInferRois()
        {
            RegionInfo.DeepLearningInfo.InferRois ??= new System.Collections.ObjectModel.ObservableCollection<YoloInferRoi>();
            RegionInfo.DeepLearningInfo.InferGrid ??= new YoloInferGridConfig();
        }

        bool TryGetWindowImageSize(out int imgW, out int imgH)
        {
            imgW = imgH = 0;
            if (HalconWindowInfo.MyImage != null && HalconWindowInfo.MyImage.IsInitialized())
            {
                HOperatorSet.GetImageSize(HalconWindowInfo.MyImage, out HTuple w, out HTuple h);
                HalconWindowInfo.MyImageWidth = w;
                HalconWindowInfo.MyImageHeight = h;
            }
            if (HalconWindowInfo.MyImageWidth == null || HalconWindowInfo.MyImageWidth.Length == 0
                || HalconWindowInfo.MyImageHeight == null || HalconWindowInfo.MyImageHeight.Length == 0)
                return false;
            imgW = HalconWindowInfo.MyImageWidth;
            imgH = HalconWindowInfo.MyImageHeight;
            return imgW > 0 && imgH > 0;
        }

        void RenumberInferRois()
        {
            int n = 1;
            foreach (var roi in RegionInfo.DeepLearningInfo.InferRois)
                roi.Index = n++;
        }

        void SaveAllInferRois()
        {
            try
            {
                if (HalconWindowInfo == null)
                {
                    MessageBox.Show("未绑定 Halcon 窗口，请在区域参数界面中操作。");
                    return;
                }
                EnsureInferRois();
                var list = new List<YoloInferRoi>();
                foreach (var drawing in HalconWindowInfo.DrawingObjList)
                {
                    if (drawing.IsReduce || drawing.DrawingObject == null)
                        continue;
                    if (!RoiInfo.TryFromDrawingObject(drawing.DrawingObject, out RoiInfo roiInfo))
                        continue;
                    list.Add(new YoloInferRoi
                    {
                        HasRegion = true,
                        RoiType = roiInfo.RoiType,
                        RoiData = roiInfo.RoiData
                    });
                }
                RegionInfo.DeepLearningInfo.InferRois.Clear();
                foreach (var roi in list)
                    RegionInfo.DeepLearningInfo.InferRois.Add(roi);
                RenumberInferRois();
                MessageBox.Show(list.Count == 0 ? "当前没有可保存的普通ROI" : $"已保存 {list.Count} 个小区域");
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void ShowAllInferRois()
        {
            try
            {
                if (HalconWindowInfo == null)
                {
                    MessageBox.Show("未绑定 Halcon 窗口，请在区域参数界面中操作。");
                    return;
                }
                EnsureInferRois();
                HalconWindowInfo.ClearAllRoi();
                foreach (var roi in RegionInfo.DeepLearningInfo.InferRois.Where(r => r.IsValid()))
                    HalconWindowInfo.AttachNonReduceRoi(roi.ToRoiInfo());
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void EditInferRoi(YoloInferRoi roi)
        {
            try
            {
                if (roi == null || !roi.IsValid())
                {
                    MessageBox.Show("该小区域尚未保存。");
                    return;
                }
                if (HalconWindowInfo == null)
                {
                    MessageBox.Show("未绑定 Halcon 窗口，请在区域参数界面中操作。");
                    return;
                }
                HalconWindowInfo.ClearAllRoi();
                HalconWindowInfo.AttachNonReduceRoi(roi.ToRoiInfo());
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void SaveOneInferRoi(YoloInferRoi roi)
        {
            try
            {
                if (roi == null) return;
                if (HalconWindowInfo == null)
                {
                    MessageBox.Show("未绑定 Halcon 窗口，请在区域参数界面中操作。");
                    return;
                }
                var target = HalconWindowInfo.DrawingObjList.FirstOrDefault(r =>
                    !r.IsReduce && r.DrawingObject != null);
                if (target == null || !RoiInfo.TryFromDrawingObject(target.DrawingObject, out RoiInfo roiInfo))
                {
                    MessageBox.Show("请先在左侧窗口绘制或修改 ROI。");
                    return;
                }
                roi.RoiType = roiInfo.RoiType;
                roi.RoiData = roiInfo.RoiData;
                roi.HasRegion = true;
                HalconWindowInfo.ClearAllRoi();
                MessageBox.Show("小区域保存成功");
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void GenerateInferRois()
        {
            try
            {
                if (HalconWindowInfo == null)
                {
                    MessageBox.Show("未绑定 Halcon 窗口，请在区域参数界面中操作。");
                    return;
                }
                EnsureInferRois();
                var g = RegionInfo.DeepLearningInfo.InferGrid;
                if (g.RegionWidth <= 1 || g.RegionHeight <= 1 || g.RowNum <= 0 || g.ColNum <= 0)
                {
                    MessageBox.Show("行数、列数、ROI宽高必须大于 0。");
                    return;
                }
                if (!TryGetWindowImageSize(out int imgW, out int imgH))
                {
                    MessageBox.Show("当前窗口没有图像，无法按边界生成。");
                    return;
                }
                HalconWindowInfo.ClearAllRoi();
                double stepX = g.RegionWidth - g.OverLapWidth;
                double stepY = g.RegionHeight - g.OverLapHeight;
                for (int r = 0; r < g.RowNum; r++)
                {
                    for (int c = 0; c < g.ColNum; c++)
                    {
                        double y1 = g.StartY + r * stepY;
                        double x1 = g.StartX + c * stepX;
                        double y2 = y1 + g.RegionHeight - 1;
                        double x2 = x1 + g.RegionWidth - 1;
                        if (g.IsDelate)
                        {
                            if (x1 < 0 || y1 < 0 || x2 >= imgW || y2 >= imgH)
                                continue;
                        }
                        if (g.IsShrink)
                        {
                            if (x2 >= imgW) { x2 = imgW - 1; x1 = x2 - g.RegionWidth + 1; }
                            else if (x1 < 0) { x1 = 0; x2 = g.RegionWidth - 1; }
                            if (y2 >= imgH) { y2 = imgH - 1; y1 = y2 - g.RegionHeight + 1; }
                            else if (y1 < 0) { y1 = 0; y2 = g.RegionHeight - 1; }
                            if (x1 < 0 || y1 < 0 || x2 >= imgW || y2 >= imgH || x2 < x1 || y2 < y1)
                                continue;
                        }
                        if (x2 < x1 || y2 < y1)
                            continue;
                        var drawingObj = HDrawingObject.CreateDrawingObject(HDrawingObjectType.RECTANGLE1, y1, x1, y2, x2);
                        drawingObj.OnSelect(HalconWindowInfo.OnSelectCallback);
                        var roiInfo = new RoiInfo(false, drawingObj);
                        HalconWindowInfo.DrawingObjList.Add(roiInfo);
                        HalconWindowInfo.WindowControlWPF.HalconWindow.AttachDrawingObjectToWindow(drawingObj);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            try
            {
                RegionInfo = navigationContext.Parameters.GetValue<RegionInfo>("RegionInfo");
                if (navigationContext.Parameters.ContainsKey("HalconWindowInfo"))
                    HalconWindowInfo = navigationContext.Parameters.GetValue<HalconWindowInfo>("HalconWindowInfo");
                EnsureInferRois();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;
        public void OnNavigatedFrom(NavigationContext navigationContext) { }
    }
}
