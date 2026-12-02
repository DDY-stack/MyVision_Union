using HalconDotNet;
using MyVision.Models.Structures;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Services.Dialogs;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;

namespace MyVision.WorkDialogViewModel
{
    public class RegionManagerViewModel : BindableBase
    {
        private readonly IDialogService _dialogService;
        private LocalizationCellInfo localizationCellInfo;
        public LocalizationCellInfo LocalizationCellInfo
        {
            get => localizationCellInfo;
            set => SetCell(value);
        }
        public bool HasCell => localizationCellInfo != null;

        public DelegateCommand GenerateRoisCmd { get; }
        public DelegateCommand SaveRegionsCmd { get; }
        public DelegateCommand<RegionInfo> OpenRegionConfigCmd { get; }
        public DelegateCommand<RegionInfo> DrawRegionCmd { get; }
        public DelegateCommand<RegionInfo> SaveRegionCmd { get; }
        public DelegateCommand<RegionInfo> CopyRegionCmd { get; }
        public DelegateCommand<RegionInfo> CopyRegionParametersCmd { get; }
        public DelegateCommand<RegionInfo> PasteRegionParametersCmd { get; }
        public DelegateCommand ClearCopiedParametersCmd { get; }
        public DelegateCommand<RegionInfo> DelateRegionCmd { get; }
        public DelegateCommand AddFullImageRegionCmd { get; }

        private string copiedParameters;
        private string copiedSourceKey;
        private RegionInfo editingRegion;
        private HashSet<RoiInfo> existingDrawings;
        private readonly List<RoiInfo> panelDrawings = new();
        private RegionInfo selectedRegion;
        public RegionInfo SelectedRegion
        {
            get => selectedRegion;
            set
            {
                if (value == null || Owns(value))
                    SetProperty(ref selectedRegion, value);
            }
        }
        private string copyStatus = "";
        public string CopyStatus
        {
            get => copyStatus;
            private set => SetProperty(ref copyStatus, value);
        }

        public RegionManagerViewModel(IDialogService dialogService)
        {
            _dialogService = dialogService;
            GenerateRoisCmd = new DelegateCommand(GenerateRois, () => HasCell);
            SaveRegionsCmd = new DelegateCommand(SaveRegions, () => HasCell);
            AddFullImageRegionCmd = new DelegateCommand(AddFullImageRegion, () => HasCell);
            OpenRegionConfigCmd = new DelegateCommand<RegionInfo>(OpenRegionConfig, Owns);
            DrawRegionCmd = new DelegateCommand<RegionInfo>(DrawRegion, Owns);
            SaveRegionCmd = new DelegateCommand<RegionInfo>(SaveRegion, Owns);
            CopyRegionCmd = new DelegateCommand<RegionInfo>(CopyRegion, Owns);
            CopyRegionParametersCmd = new DelegateCommand<RegionInfo>(CopyRegionParameters, Owns);
            PasteRegionParametersCmd = new DelegateCommand<RegionInfo>(PasteRegionParameters,
                target => Owns(target) && copiedParameters != null && target.RegionKey != copiedSourceKey);
            ClearCopiedParametersCmd = new DelegateCommand(() => ClearClipboard("已清空复制的参数。"),
                () => copiedParameters != null);
            DelateRegionCmd = new DelegateCommand<RegionInfo>(DeleteRegion, Owns);
        }

        public void SetCell(LocalizationCellInfo cell)
        {
            if (ReferenceEquals(localizationCellInfo, cell))
                return;

            if (localizationCellInfo != null)
            {
                localizationCellInfo.HalconWindowInfo.Regions.CollectionChanged -= OnRegionsChanged;
                DiscardDrawingPreview();
            }
            SelectedRegion = null;
            ClearClipboard("");
            SetProperty(ref localizationCellInfo, cell, nameof(LocalizationCellInfo));
            if (cell != null)
                cell.HalconWindowInfo.Regions.CollectionChanged += OnRegionsChanged;
            RaisePropertyChanged(nameof(HasCell));
            GenerateRoisCmd.RaiseCanExecuteChanged();
            SaveRegionsCmd.RaiseCanExecuteChanged();
            AddFullImageRegionCmd.RaiseCanExecuteChanged();
        }

        bool Owns(RegionInfo region) => region != null
            && localizationCellInfo?.HalconWindowInfo.Regions.Contains(region) == true;

        void ClearClipboard(string message)
        {
            copiedParameters = null;
            copiedSourceKey = null;
            CopyStatus = message;
            PasteRegionParametersCmd.RaiseCanExecuteChanged();
            ClearCopiedParametersCmd.RaiseCanExecuteChanged();
        }

        void OnRegionsChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (SelectedRegion != null && !Owns(SelectedRegion))
                SelectedRegion = null;
            if (editingRegion != null && !Owns(editingRegion))
                DiscardDrawingPreview();
            UpdateImageIds(localizationCellInfo);
        }

        // Hand-drawn objects belong to the station even when its panel is no longer open.
        public void DiscardDrawingPreview()
        {
            var window = localizationCellInfo?.HalconWindowInfo;
            if (window != null)
                RemoveDrawings(window, panelDrawings);
            if (existingDrawings != null)
                CopyStatus = "";
            panelDrawings.Clear();
            existingDrawings = null;
            editingRegion = null;
        }

        void BeginDrawing(HalconWindowInfo window)
        {
            DiscardDrawingPreview();
            existingDrawings = window.DrawingObjList.ToHashSet();
        }

        static void RemoveDrawings(HalconWindowInfo window, IEnumerable<RoiInfo> drawings)
        {
            foreach (var drawing in drawings)
            {
                try
                {
                    window.RemoveDrawing(drawing);
                }
                catch (HalconException ex)
                {
                    NLog.LogManager.GetCurrentClassLogger().Warn(ex, "清理工作区域预览失败。");
                }
            }
        }

        static void UpdateImageIds(LocalizationCellInfo cell)
        {
            var ids = cell.HalconWindowInfo.Regions.Where(r => r?.ImageId != null)
                .SelectMany(r => r.ImageId).Distinct().ToList();
            if (cell.ImageIndex_Cell == null || !cell.ImageIndex_Cell.SequenceEqual(ids))
                cell.ImageIndex_Cell = ids;
        }

        void OpenRegionConfig(RegionInfo region)
        {
            if (!Owns(region)) return;
            var owner = localizationCellInfo;
            SelectedRegion = region;
            // The modal editor updates ImageId before it saves the project.
            void OnRegionChanged(object sender, PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(RegionInfo.ImageId))
                    UpdateImageIds(owner);
            }
            try
            {
                using HObject source = owner.HalconWindowInfo.CopyCurrentImage();
                using HObject preview = region.GetConfigurationImage(source, out var previewSource);
                var parameters = new DialogParameters
                {
                    { "RegionInfo", region },
                    { "PreviewSource", previewSource },
                    { "Image", preview },
                    { "PreviewStatus", preview.IsInitialized() ? ""
                        : "当前没有可用的区域预览。可直接编辑参数，或在工位窗口加载与工作区域匹配的图像。" }
                };
                region.PropertyChanged += OnRegionChanged;
                _dialogService.ShowDialog("RegionConfigView", parameters, _ => { });
            }
            catch (Exception ex) { MessageBox.Show(ex.Message); }
            finally { region.PropertyChanged -= OnRegionChanged; }
        }

        void DeleteRegion(RegionInfo region)
        {
            if (!Owns(region)) return;
            var regions = localizationCellInfo.HalconWindowInfo.Regions;
            regions.Remove(region);
            region.DisposeInspectionModels();
            for (int i = 0; i < regions.Count; i++)
                regions[i].Index = i + 1;
        }

        void AddFullImageRegion()
        {
            if (!HasCell) return;
            try
            {
                var window = localizationCellInfo.HalconWindowInfo;
                using HObject image = window.CopyCurrentImage();
                if (!image.IsInitialized())
                {
                    CopyStatus = "请先在工位窗口加载图片。";
                    return;
                }
                HOperatorSet.GetImageSize(image, out HTuple width, out HTuple height);
                using (width) using (height)
                {
                    var region = new RegionInfo { Index = window.Regions.Count + 1 };
                    region.RegionRois.Add(new RoiInfo(false, HDrawingObject.HDrawingObjectType.RECTANGLE1,
                        new List<double> { 0, 0, height.I, width.I }, null));
                    window.Regions.Add(region);
                    SelectedRegion = region;
                }
            }
            catch (Exception ex) { MessageBox.Show(ex.Message); }
        }

        public void GenerateRois()
        {
            var window = LocalizationCellInfo?.HalconWindowInfo;
            if (window?.WindowControlWPF?.HalconWindow == null || window.MyImage == null || !window.MyImage.IsInitialized())
            {
                CopyStatus = "请先在工位窗口加载图片。";
                return;
            }
            try
            {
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

                if (width <= 0 || height <= 0 || rowNum <= 0 || colNum <= 0)
                {
                    CopyStatus = "区域尺寸和阵列行列数必须大于零。";
                    return;
                }
                BeginDrawing(window);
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
                        window.DrawingObjList.Add(info);
                        panelDrawings.Add(info);
                        window.WindowControlWPF.HalconWindow.AttachDrawingObjectToWindow(rect);
                    }
                }
                CopyStatus = $"已生成 {panelDrawings.Count} 个区域预览。";
            }
            catch (Exception ex)
            {
                DiscardDrawingPreview();
                MessageBox.Show("生成阵列ROI出错: " + ex.Message);
            }
        }

        List<RoiInfo> ReadDrawingRois(HalconWindowInfo window, out List<RoiInfo> drawings)
        {
            drawings = window.DrawingObjList.Where(roi => !roi.IsReduce && existingDrawings?.Contains(roi) != true).ToList();
            var rois = new List<RoiInfo>();
            foreach (var drawing in drawings)
            {
                if (!RoiInfo.TryFromDrawingObject(drawing.DrawingObject, out var roi))
                    throw new InvalidOperationException("无法读取绘制的工作区域。");
                roi.DrawingObject = null;
                rois.Add(roi);
            }
            return rois;
        }

        public void SaveRegions()
        {
            if (!HasCell) return;
            try
            {
                var window = localizationCellInfo.HalconWindowInfo;
                var rois = ReadDrawingRois(window, out var drawings);
                if (rois.Count == 0)
                {
                    CopyStatus = "请先在工位窗口绘制区域或生成阵列。";
                    return;
                }
                foreach (var roi in rois)
                {
                    var region = new RegionInfo { Index = window.Regions.Count + 1 };
                    region.RegionRois.Add(roi);
                    window.Regions.Add(region);
                    SelectedRegion = region;
                }
                RemoveDrawings(window, drawings);
                DiscardDrawingPreview();
                CopyStatus = $"已新增 {rois.Count} 个工作区域。";
            }
            catch (Exception ex) { MessageBox.Show(ex.Message); }
        }

        public void CopyRegion(RegionInfo regioninfo)
        {
            if (!Owns(regioninfo)) return;
            try
            {
                SelectedRegion = RegionCopyService.Append(LocalizationCellInfo.HalconWindowInfo.Regions,
                    regioninfo, LocalizationCellInfo.ProcessInfo);
                CopyStatus = $"已新增“{SelectedRegion.Name}”。可在该行菜单中修改范围。";
            }
            catch (Exception ex)
            {
                MessageBox.Show("复制工作区域失败：" + ex.Message);
            }
        }

        public void CopyRegionParameters(RegionInfo source)
        {
            if (!Owns(source)) return;
            try
            {
                copiedParameters = RegionCopyService.Capture(source);
                copiedSourceKey = source.RegionKey;
                SelectedRegion = source;
                CopyStatus = $"已复制“{source.Name}”的参数。右键目标区域可粘贴。";
                PasteRegionParametersCmd.RaiseCanExecuteChanged();
                ClearCopiedParametersCmd.RaiseCanExecuteChanged();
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
        public void DrawRegion(RegionInfo region)
        {
            if (!Owns(region)) return;
            var window = localizationCellInfo.HalconWindowInfo;
            try
            {
                BeginDrawing(window);
                editingRegion = region;
                SelectedRegion = region;
                try
                {
                    foreach (var roi in region.RegionRois)
                        window.AttachNonReduceRoi(roi);
                }
                finally
                {
                    panelDrawings.AddRange(window.DrawingObjList.Where(roi => !existingDrawings.Contains(roi)));
                }
                CopyStatus = $"请在工位窗口调整“{region.Name}”，然后保存范围。";
            }
            catch (Exception ex)
            {
                DiscardDrawingPreview();
                MessageBox.Show(ex.Message);
            }
        }

        public void SaveRegion(RegionInfo region)
        {
            if (!Owns(region)) return;
            if (editingRegion != null && !ReferenceEquals(editingRegion, region))
            {
                CopyStatus = $"当前图形属于“{editingRegion.Name}”，请选择该区域保存。";
                return;
            }
            try
            {
                var window = localizationCellInfo.HalconWindowInfo;
                var rois = ReadDrawingRois(window, out var drawings);
                if (rois.Count == 0)
                {
                    CopyStatus = "请先修改范围或在工位窗口绘制工作区域。";
                    return;
                }
                region.RegionRois = new System.Collections.ObjectModel.ObservableCollection<RoiInfo>(rois);
                RemoveDrawings(window, drawings);
                DiscardDrawingPreview();
                region.Init();
                CopyStatus = $"已保存“{region.Name}”的工作范围。";
            }
            catch (Exception ex) { MessageBox.Show(ex.Message); }
        }

    }
}
