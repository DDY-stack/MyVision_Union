using HalconDotNet;
using HslCommunication.BasicFramework;
using ImTools;
using MyVision.Models;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using Prism.Commands;
using Prism.Regions;
using Prism.Services.Dialogs;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Shapes;
using static HalconDotNet.HDrawingObject;

namespace MyVision.WorkDialogViewModel
{
    public class RegionManagerViewModel:BaseDialogViewModel
    {
        IDialogService _dialogService { get; set; }

        private LocalizationCellInfo localizationCellInfo = new LocalizationCellInfo();
        public LocalizationCellInfo LocalizationCellInfo
        {
            get { return localizationCellInfo; }
            set { SetProperty(ref localizationCellInfo, value); }
        }
        public DelegateCommand GenerateRoisCmd { get; set; }
        public DelegateCommand SaveRegionsCmd { get; set; }
        public DelegateCommand<RegionInfo> OpenRegionConfigCmd { get; set; }
        public DelegateCommand<RegionInfo> DrawRegionCmd { get; set; }
        public DelegateCommand<RegionInfo> SaveRegionCmd { get; set; }
        public DelegateCommand<RegionInfo> CopyRegionCmd { get; set; }
        public DelegateCommand<RegionInfo> CopyRegionParametersCmd { get; }
        public DelegateCommand<RegionInfo> PasteRegionParametersCmd { get; }
        public DelegateCommand ClearCopiedParametersCmd { get; }
        private string copiedParameters;
        private string copiedSourceKey;
        private RegionInfo selectedRegion;
        public RegionInfo SelectedRegion
        {
            get => selectedRegion;
            set => SetProperty(ref selectedRegion, value);
        }
        private string copyStatus = "点击“复制新增”创建副本，或复制参数后在目标行粘贴。";
        public string CopyStatus
        {
            get => copyStatus;
            private set => SetProperty(ref copyStatus, value);
        }
        public DelegateCommand<RegionInfo> DelateRegionCmd { get; set; }
        public DelegateCommand AddFullImageRegionCmd { get; set; }

        public RegionManagerViewModel(IDialogService dialogService)
        {
            Title = "区域管理";
            _dialogService = dialogService;
            GenerateRoisCmd = new DelegateCommand(GenerateRois);
            SaveRegionsCmd = new DelegateCommand(SaveRegions);
            OpenRegionConfigCmd = new DelegateCommand<RegionInfo>((regioninfo) =>
            {
                try
                {
                    DialogParameters dialogParameters = new DialogParameters();
                    dialogParameters.Add("RegionInfo", regioninfo);
                    using HObject sourceImage = LocalizationCellInfo.HalconWindowInfo.CopyCurrentImage();
                    using HObject preview = regioninfo.GetConfigurationImage(sourceImage, out var previewSource);
                    dialogParameters.Add("PreviewSource", previewSource);
                    dialogParameters.Add("Image", preview);
                    dialogParameters.Add("PreviewStatus", preview.IsInitialized() ? ""
                        : "当前没有可用的区域预览，仍可修改参数。如需预览，请在区域管理中加载与工作区域匹配的图像。");
                    _dialogService.ShowDialog("RegionConfigView", dialogParameters, callback =>
                    {
                        //regioninfo.Init();
                    });
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            });
            DrawRegionCmd = new DelegateCommand<RegionInfo>(DrawRegion);
            SaveRegionCmd=new DelegateCommand<RegionInfo>(SaveRegion);
            CopyRegionCmd=new DelegateCommand<RegionInfo>(CopyRegion);
            CopyRegionParametersCmd = new DelegateCommand<RegionInfo>(CopyRegionParameters);
            PasteRegionParametersCmd = new DelegateCommand<RegionInfo>(PasteRegionParameters,
                target => copiedParameters != null && target != null && target.RegionKey != copiedSourceKey);
            ClearCopiedParametersCmd = new DelegateCommand(() =>
            {
                copiedParameters = null;
                copiedSourceKey = null;
                CopyStatus = "复制参数已清空，可重新选择来源区域。";
                PasteRegionParametersCmd.RaiseCanExecuteChanged();
            });
            DelateRegionCmd = new DelegateCommand<RegionInfo>((regioninfo) =>
            {
                try
                {
                    if (LocalizationCellInfo.HalconWindowInfo.Regions.Contains(regioninfo))
                    {
                        LocalizationCellInfo.HalconWindowInfo.Regions.Remove(regioninfo);
                        regioninfo.ImageDiffInfo?.ClearCache();
                    }
                    for (int i = 0; i < LocalizationCellInfo.HalconWindowInfo.Regions.Count; i++)
                    {
                        LocalizationCellInfo.HalconWindowInfo.Regions[i].Index = i + 1;
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            });
            AddFullImageRegionCmd = new DelegateCommand(() =>
            {
                try
                {
                    if(LocalizationCellInfo.HalconWindowInfo.MyImage!=null&& LocalizationCellInfo.HalconWindowInfo.MyImage.IsInitialized())
                    {
                        RegionInfo regionInfo = new RegionInfo();
                        RoiInfo roiInfo = new RoiInfo() { };
                        HOperatorSet.GetImageSize(LocalizationCellInfo.HalconWindowInfo.MyImage, out HTuple width, out HTuple height);
                        roiInfo.RoiData.Add(0);
                        roiInfo.RoiData.Add(0);
                        roiInfo.RoiData.Add(height);
                        roiInfo.RoiData.Add(width);
                        roiInfo.RoiType = HDrawingObjectType.RECTANGLE1;
                        regionInfo.RegionRois.Add(roiInfo);
                        LocalizationCellInfo.HalconWindowInfo.Regions.Add(regionInfo);
                    }
                    else
                    {
                        MessageBox.Show("未加载图片");
                    }
                }
                catch(Exception  ex)
                {
                    MessageBox.Show(ex.Message);
                }
            });
        }

        public void GenerateRois()
        {
            try
            {
                LocalizationCellInfo.HalconWindowInfo.ClearAllRoi();
                // 1. 基础参数提取
                double startX = LocalizationCellInfo.StartX;
                double startY = LocalizationCellInfo.StartY;
                double width = LocalizationCellInfo.RegionWidth;
                double height = LocalizationCellInfo.RegionHeight;
                double overlapW = LocalizationCellInfo.OverLapWidth;
                double overlapH = LocalizationCellInfo.OverLapHeight;
                int rowNum = LocalizationCellInfo.RowNum;
                int colNum = LocalizationCellInfo.ColNum;

                // 图像边界
                int imgW = LocalizationCellInfo.HalconWindowInfo.MyImageWidth;
                int imgH = LocalizationCellInfo.HalconWindowInfo.MyImageHeight;

                // 步进距离
                double stepX = width - overlapW;
                double stepY = height - overlapH;

                for (int r = 0; r < rowNum; r++)
                {
                    for (int c = 0; c < colNum; c++)
                    {
                        // 计算理论左上角坐标
                        double y1 = startY + (r * stepY);
                        double x1 = startX + (c * stepX);

                        // Halcon rectangle1 两端坐标均包含像素，实际宽 = col2 - col1 + 1
                        double y2 = y1 + height - 1;
                        double x2 = x1 + width - 1;

                        // --- 逻辑判断 A: 删除超过范围的 ROI ---
                        if (LocalizationCellInfo.IsDelate)
                        {
                            // 如果左上角已经在图像外，或者右下角超出图像，则跳过
                            if (x1 < 0 || y1 < 0 || x2 >= imgW || y2 >= imgH)
                            {
                                continue;
                            }
                        }

                        // --- 逻辑判断 B: 超出边界时平移回图像内（保持 ROI 尺寸，与前一格重叠）---
                        if (LocalizationCellInfo.IsShrink)
                        {
                            if (x2 >= imgW)
                            {
                                x2 = imgW - 1;
                                x1 = x2 - width + 1;
                            }
                            else if (x1 < 0)
                            {
                                x1 = 0;
                                x2 = width - 1;
                            }

                            if (y2 >= imgH)
                            {
                                y2 = imgH - 1;
                                y1 = y2 - height + 1;
                            }
                            else if (y1 < 0)
                            {
                                y1 = 0;
                                y2 = height - 1;
                            }

                            if (x1 < 0 || y1 < 0 || x2 >= imgW || y2 >= imgH || x2 < x1 || y2 < y1)
                                continue;
                        }

                        // 创建并显示
                        HDrawingObject rect = HDrawingObject.CreateDrawingObject(HDrawingObject.HDrawingObjectType.RECTANGLE1, y1, x1, y2, x2);
                        rect.OnSelect(LocalizationCellInfo.HalconWindowInfo.OnSelectCallback);

                        RoiInfo info = new RoiInfo(false, rect);
                        LocalizationCellInfo.HalconWindowInfo.DrawingObjList.Add(info);
                        LocalizationCellInfo.HalconWindowInfo.WindowControlWPF.HalconWindow.AttachDrawingObjectToWindow(rect);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("生成阵列ROI出错: " + ex.Message);
            }
        }

        public void SaveRegions()
        {
            try
            {
                if (LocalizationCellInfo.HalconWindowInfo.DrawingObjList.Count != 0)
                {
                    for(int i = 0; i < LocalizationCellInfo.HalconWindowInfo.DrawingObjList.Count; i++)
                    {
                        var type = LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("type");
                        RegionInfo regionInfo = new RegionInfo();
                        RoiInfo roiInfo = new RoiInfo() { };
                        switch (type.S)
                        {
                            case "rectangle1":
                                roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("row1"));
                                roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("column1"));
                                roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("row2"));
                                roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("column2"));
                                roiInfo.RoiType = HDrawingObjectType.RECTANGLE1;
                                break;

                            case "rectangle2":
                                roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("row"));
                                roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("column"));
                                roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("phi"));
                                roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("length1"));
                                roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("length2"));
                                roiInfo.RoiType = HDrawingObjectType.RECTANGLE2;
                                break;

                            case "circle":
                                roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("row"));
                                roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("column"));
                                roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("radius"));
                                roiInfo.RoiType = HDrawingObjectType.CIRCLE;
                                break;

                            case "ellipse":
                                roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("row"));
                                roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("column"));
                                roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("phi"));
                                roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("radius1"));
                                roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("radius2"));
                                roiInfo.RoiType = HDrawingObjectType.ELLIPSE;
                                break;

                            case "xld":
                                var rows = LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("row");
                                var cols = LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("column");
                                roiInfo.RoiData.AddRange(rows.DArr);
                                roiInfo.RoiData.AddRange(cols.DArr);
                                roiInfo.RoiType = HDrawingObjectType.XLD_CONTOUR;
                                break;
                        }
                        regionInfo.RegionRois.Add(roiInfo);
                        LocalizationCellInfo.HalconWindowInfo.Regions.Add(regionInfo);
                    }
                    for (int i = 0; i < LocalizationCellInfo.HalconWindowInfo.Regions.Count; i++)
                    {
                        LocalizationCellInfo.HalconWindowInfo.Regions[i].Index = i + 1;
                    }
                    MessageBox.Show("工作区域保存成功");
                    LocalizationCellInfo.HalconWindowInfo.ClearAllRoi();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        public void CopyRegion(RegionInfo regioninfo)
        {
            try
            {
                SelectedRegion = RegionCopyService.Append(LocalizationCellInfo.HalconWindowInfo.Regions,
                    regioninfo, LocalizationCellInfo.ProcessInfo);
                CopyStatus = $"已新增“{SelectedRegion.Name}”并重新初始化。点击“修改”调整范围后保存。";
            }
            catch (Exception ex)
            {
                MessageBox.Show("复制工作区域失败：" + ex.Message);
            }
        }

        public void CopyRegionParameters(RegionInfo source)
        {
            try
            {
                copiedParameters = RegionCopyService.Capture(source);
                copiedSourceKey = source.RegionKey;
                SelectedRegion = source;
                CopyStatus = $"已复制“{source.Name}”参数，请在目标行点击“粘贴参数”。目标名称和范围保留。";
                PasteRegionParametersCmd.RaiseCanExecuteChanged();
            }
            catch (Exception ex)
            {
                MessageBox.Show("复制参数失败：" + ex.Message);
            }
        }

        public void PasteRegionParameters(RegionInfo target)
        {
            if (!PasteRegionParametersCmd.CanExecute(target)) return;
            try
            {
                SelectedRegion = RegionCopyService.Paste(LocalizationCellInfo.HalconWindowInfo.Regions,
                    copiedParameters, target, LocalizationCellInfo.ProcessInfo);
                CopyStatus = $"已更新“{SelectedRegion.Name}”并重新初始化，目标范围保留。可继续粘贴。";
                PasteRegionParametersCmd.RaiseCanExecuteChanged();
            }
            catch (Exception ex)
            {
                MessageBox.Show("粘贴参数失败，原区域未替换：" + ex.Message);
            }
        }
        public void DrawRegion(RegionInfo regioninfo)
        {
            try
            {
                var window = LocalizationCellInfo.HalconWindowInfo;
                window.ClearAllRoi();
                for (int i = 0; i < regioninfo.RegionRois.Count; i++)
                    window.AttachNonReduceRoi(regioninfo.RegionRois[i]);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        public void SaveRegion(RegionInfo regioninfo)
        {
            try
            {
                if (LocalizationCellInfo.HalconWindowInfo.DrawingObjList.Count != 0)
                {
                    regioninfo.RegionRois.Clear();
                    for (int i = 0; i < LocalizationCellInfo.HalconWindowInfo.DrawingObjList.Count; i++)
                    {
                        if (!LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].IsReduce)
                        {
                            var type = LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("type");
                            RoiInfo roiInfo = new RoiInfo() { };
                            switch (type.S)
                            {
                                case "rectangle1":
                                    roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("row1"));
                                    roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("column1"));
                                    roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("row2"));
                                    roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("column2"));
                                    roiInfo.RoiType = HDrawingObjectType.RECTANGLE1;
                                    break;

                                case "rectangle2":
                                    roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("row"));
                                    roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("column"));
                                    roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("phi"));
                                    roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("length1"));
                                    roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("length2"));
                                    roiInfo.RoiType = HDrawingObjectType.RECTANGLE2;
                                    break;

                                case "circle":
                                    roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("row"));
                                    roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("column"));
                                    roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("radius"));
                                    roiInfo.RoiType = HDrawingObjectType.CIRCLE;
                                    break;

                                case "ellipse":
                                    roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("row"));
                                    roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("column"));
                                    roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("phi"));
                                    roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("radius1"));
                                    roiInfo.RoiData.Add(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("radius2"));
                                    roiInfo.RoiType = HDrawingObjectType.ELLIPSE;
                                    break;

                                case "xld":
                                    roiInfo.RoiData.AddRange(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("row").DArr);
                                    roiInfo.RoiData.AddRange(LocalizationCellInfo.HalconWindowInfo.DrawingObjList[i].DrawingObject.GetDrawingObjectParams("column").DArr);
                                    roiInfo.RoiType = HDrawingObjectType.XLD_CONTOUR;
                                    break;
                            }
                            regioninfo.RegionRois.Add(roiInfo);
                        }
                    }
                    LocalizationCellInfo.HalconWindowInfo.ClearAllRoi();
                    regioninfo.Init(LocalizationCellInfo.ProcessInfo);
                    MessageBox.Show("工作区域保存成功");
                }
                else
                {
                    MessageBox.Show("请先绘制工作区域");
                }
            }
            catch(Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        public override void OnDialogClosed()
        {
            LocalizationCellInfo.ImageIndex_Cell= LocalizationCellInfo.HalconWindowInfo.Regions
                                                  .SelectMany(region=>region.ImageId)
                                                  .ToList()
                                                  .Distinct()
                                                  .ToList();
            GlobalData.Instance.Save();
        }

        public override void OnDialogOpened(IDialogParameters parameters)
        {
            try
            {
                LocalizationCellInfo = parameters.GetValue<LocalizationCellInfo>("LocalizationCellInfo");
            }
            catch(Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

    }
}
