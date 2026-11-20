using HalconDotNet;
using MaterialDesignThemes.Wpf;
using Microsoft.Win32;
using MyVision.Views;
using OnnxLibary.Yolo;
using Prism.Commands;
using Prism.Mvvm;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using static HalconDotNet.HDrawingObject;


namespace MyVision.Models.Structures
{
    public class HalconWindowInfo:BindableBase
    {
        #region 界面参数
        private MyHSmartWindowControlWPF _windowControlWPF;

        [JsonIgnore]
        public MyHSmartWindowControlWPF WindowControlWPF
        {
            get => _windowControlWPF;
            set
            {
                if (_windowControlWPF != null)
                {
                    _windowControlWPF.HMouseMove -= HSmart_HMouseMove; // 先减掉，防止重复
                }
                _windowControlWPF = value;
                if (WindowControlWPF != null)
                    WindowControlWPF.HMouseMove += HSmart_HMouseMove;
            }
        }
        [JsonIgnore]
        public List<RoiInfo> DrawingObjList = new List<RoiInfo>();//窗口的drawingobject的集合
        RoiInfo SelectDrawingObj;//当前操作的drawingobject
        readonly HashSet<RoiInfo> editingReduceSources = new HashSet<RoiInfo>();

        public List<RoiInfo> ReduceRoiList = new List<RoiInfo>();

        [JsonIgnore]
        public HObject MyImage = new HObject();
        private readonly object imageSync = new object();
        private static readonly NLog.Logger PixelReadLogger = NLog.LogManager.GetCurrentClassLogger();
        private long lastPixelReadWarning = -5000;
        [JsonIgnore]
        public HTuple MyImageWidth = new HTuple();
        [JsonIgnore]
        public HTuple MyImageHeight = new HTuple();


        //鼠标当前位置
        [JsonIgnore]
        public double mouseCurRow = 0;
        [JsonIgnore]
        public double mouseCurCol = 0;
        //记录位置
        [JsonIgnore]
        public double FixRow = 0;
        [JsonIgnore]
        public double FixCol = 0;
        //显示位置
        private string showRow = "";
        [JsonIgnore]
        public string ShowRow
        {
            get { return showRow; }
            set { SetProperty(ref showRow, value); }
        }
        private string showCol = "";
        [JsonIgnore]
        public string ShowCol
        {
            get { return showCol; }
            set { SetProperty(ref showCol, value); }
        }
        private int showR = 0;
        [JsonIgnore]
        public int ShowR
        {
            get { return showR; }
            set { SetProperty(ref showR, value); }
        }
        private int showG = 0;
        [JsonIgnore]
        public int ShowG
        {
            get { return showG; }
            set { SetProperty(ref showG, value); }
        }
        private int showB = 0;
        [JsonIgnore]
        public int ShowB
        {
            get { return showB; }
            set { SetProperty(ref showB, value); }
        }

        #endregion
        #region Halcon控件命令
        [JsonIgnore]
        public DelegateCommand PreviewMouseRightButtonDownCmd { get; set; }
        [JsonIgnore]
        public DelegateCommand LoadImageCmd { get; set; }
        [JsonIgnore]
        public DelegateCommand<string> DrawRoiCmd { get; set; }
        [JsonIgnore]
        public DelegateCommand SaveImgCmd { get; set; }
        [JsonIgnore]
        public DelegateCommand SaveWorkRegionCmd { get; set; }
        [JsonIgnore]
        public DelegateCommand DrawReduceRegionCmd { get; set; }
        [JsonIgnore]
        public DelegateCommand SaveReduceRegionCmd { get; set; }
        [JsonIgnore]
        public DelegateCommand SaveShapeModelCmd { get; set; }
        [JsonIgnore]
        public DelegateCommand ClearSelectRoiCmd { get; set; }
        [JsonIgnore]
        public DelegateCommand ClearAllRoiCmd { get; set; }
        [JsonIgnore]
        public DelegateCommand ClearAllCmd { get; set; }

        #endregion

        private ObservableCollection<RegionInfo> regions = new ObservableCollection<RegionInfo>();
        /// <summary>
        /// 工作区域列表
        /// </summary>
        public ObservableCollection<RegionInfo> Regions
        {
            get { return regions; }
            set { SetProperty(ref regions, value); }
        }

        private bool isSaveImage = false;
        /// <summary>
        /// 是否保存图片
        /// </summary>
        public bool IsSaveImage
        {
            get { return isSaveImage; }
            set { SetProperty(ref isSaveImage, value); }
        }

        public HalconWindowInfo()
        {
            PreviewMouseRightButtonDownCmd = new DelegateCommand(() =>
            {
                FixRow = mouseCurRow;
                FixCol = mouseCurCol;
            });
            LoadImageCmd = new DelegateCommand(LoadImage);
            DrawRoiCmd = new DelegateCommand<string>(DrawRoi);
            SaveImgCmd = new DelegateCommand(SaveImg);
            SaveWorkRegionCmd = new DelegateCommand(SaveWorkRegion);
            DrawReduceRegionCmd = new DelegateCommand(DrawReduceRegion);
            SaveReduceRegionCmd = new DelegateCommand(SaveReduceRegion);
            ClearSelectRoiCmd = new DelegateCommand(ClearSelectRoi);
            ClearAllRoiCmd = new DelegateCommand(ClearAllRoi);
            ClearAllCmd = new DelegateCommand(ClearAll);
        }

        public void LoadImage()
        {
            try
            {
                OpenFileDialog of = new OpenFileDialog
                {
                    //InitialDirectory = AppDomain.CurrentDomain.BaseDirectory + "SaveImages",
                    Title = "选择图片",
                    Filter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.gif|所有文件|*.*",
                    Multiselect = false,
                    RestoreDirectory = true
                };
                if (of.ShowDialog() == true)
                {
                    HOperatorSet.ReadImage(out HObject _Image, of.FileName);
                    ShowImage(_Image);
                    _Image.Dispose();
                }
            }
            catch (Exception e)
            {
                MessageBox.Show(e.Message);
            }
        }

        /// <summary>
        /// 独立持有当前图像，避免后台换帧释放正在打开参数窗口的图像。
        /// </summary>
        public HObject CopyCurrentImage()
        {
            lock (imageSync)
            {
                if (MyImage == null || !MyImage.IsInitialized())
                    return new HObject();
                HOperatorSet.CountObj(MyImage, out HTuple count);
                using (count)
                {
                    if (count.I != 1)
                        return new HObject();
                }
                HOperatorSet.CopyObj(MyImage, out HObject snapshot, 1, 1);
                return snapshot;
            }
        }

        public bool ShowImage(HObject image)
        {
            if(image != null && image.IsInitialized())
            {
                ClearAll();
                lock (imageSync)
                {
                    HOperatorSet.CopyImage(image, out HObject nextImage);
                    MyImage?.Dispose();
                    MyImage = nextImage;
                    HOperatorSet.DispObj(MyImage, WindowControlWPF.HalconWindow);
                    HOperatorSet.GetImageSize(MyImage, out MyImageWidth, out MyImageHeight);
                }
                return true;
            }
            else
            {
                MessageBox.Show("图像数据异常");
                return false;
            }
        }

        public void DrawRoi(string Shape)
        {
            try
            {
                RoiInfo roiInfo = new RoiInfo();
                HDrawingObject drawingObj = new HDrawingObject();
                switch (Shape)
                {
                    case "r1":
                        drawingObj = HDrawingObject.CreateDrawingObject(HDrawingObject.HDrawingObjectType.RECTANGLE1, FixRow, FixCol, FixRow + 100, FixCol + 100);
                        roiInfo = new RoiInfo(false, drawingObj);
                        break;

                    case "r2":
                        drawingObj = HDrawingObject.CreateDrawingObject(HDrawingObject.HDrawingObjectType.RECTANGLE2, FixRow, FixCol, 0, 100, 100);
                        roiInfo = new RoiInfo(false, drawingObj);
                        break;

                    case "c":
                        drawingObj = HDrawingObject.CreateDrawingObject(HDrawingObject.HDrawingObjectType.CIRCLE, FixRow, FixCol, 80);
                        roiInfo = new RoiInfo(false, drawingObj);
                        break;

                    case "e":
                        drawingObj = HDrawingObject.CreateDrawingObject(HDrawingObject.HDrawingObjectType.ELLIPSE, FixRow, FixCol, 0, 100, 80);
                        roiInfo = new RoiInfo(false, drawingObj);
                        break;

                    case "x":
                        drawingObj = HDrawingObject.CreateDrawingObject(HDrawingObject.HDrawingObjectType.XLD_CONTOUR, new double[] { FixRow, FixRow }, new double[] { FixCol, FixCol });
                        roiInfo = new RoiInfo(false, drawingObj);
                        break;

                    case "_r1":
                        drawingObj = HDrawingObject.CreateDrawingObject(HDrawingObject.HDrawingObjectType.RECTANGLE1, FixRow, FixCol, FixRow + 100, FixCol + 100);
                        drawingObj.SetDrawingObjectParams("color", "blue");
                        roiInfo = new RoiInfo(true, drawingObj);
                        break;

                    case "_r2":
                        drawingObj = HDrawingObject.CreateDrawingObject(HDrawingObject.HDrawingObjectType.RECTANGLE2, FixRow, FixCol, 0, 100, 100);
                        drawingObj.SetDrawingObjectParams("color", "blue");
                        roiInfo = new RoiInfo(true, drawingObj);
                        break;

                    case "_c":
                        drawingObj = HDrawingObject.CreateDrawingObject(HDrawingObject.HDrawingObjectType.CIRCLE, FixRow, FixCol, 80);
                        drawingObj.SetDrawingObjectParams("color", "blue");
                        roiInfo = new RoiInfo(true, drawingObj);
                        break;

                    case "_e":
                        drawingObj = HDrawingObject.CreateDrawingObject(HDrawingObject.HDrawingObjectType.ELLIPSE, FixRow, FixCol, 0, 100, 80);
                        drawingObj.SetDrawingObjectParams("color", "blue");
                        roiInfo = new RoiInfo(true, drawingObj);
                        break;

                    case "_x":
                        drawingObj = HDrawingObject.CreateDrawingObject(HDrawingObject.HDrawingObjectType.XLD_CONTOUR, new double[] { FixRow, FixRow }, new double[] { FixCol, FixCol });
                        drawingObj.SetDrawingObjectParams("color", "blue");
                        roiInfo = new RoiInfo(true, drawingObj);
                        break;
                }
                drawingObj.OnSelect(OnSelectCallback);
                DrawingObjList.Add(roiInfo);
                WindowControlWPF.HalconWindow.AttachDrawingObjectToWindow(roiInfo.DrawingObject);
                SelectDrawingObj = roiInfo;
                
            }
            catch (Exception e)
            {
                MessageBox.Show(e.Message);
            }
        }
        public void SaveImg()
        {
            try
            {
                var dlg = new SaveFileDialog
                {
                    Title = "保存图片",
                    InitialDirectory = AppDomain.CurrentDomain.BaseDirectory + "ImagesSave",
                    RestoreDirectory = true,
                };
                if (dlg.ShowDialog() == true)
                {
                    string filePath = dlg.FileName;
                    HOperatorSet.WriteImage(MyImage, "jpg", 255, filePath);
                }
            }
            catch (Exception e)
            {
                MessageBox.Show(e.Message);
            }
        }
        public void SaveWorkRegion()
        {
            try
            {
                if (DrawingObjList.Count != 0)
                {
                    RegionInfo regionInfo = new RegionInfo();
                    for (int i = 0; i < DrawingObjList.Count; i++)
                    {
                        if(!DrawingObjList[i].IsReduce)
                        {
                            var type = DrawingObjList[i].DrawingObject.GetDrawingObjectParams("type");
                            RoiInfo roiInfo = new RoiInfo() { };
                            switch (type.S)
                            {
                                case "rectangle1":
                                    roiInfo.RoiData.Add(DrawingObjList[i].DrawingObject.GetDrawingObjectParams("row1"));
                                    roiInfo.RoiData.Add(DrawingObjList[i].DrawingObject.GetDrawingObjectParams("column1"));
                                    roiInfo.RoiData.Add(DrawingObjList[i].DrawingObject.GetDrawingObjectParams("row2"));
                                    roiInfo.RoiData.Add(DrawingObjList[i].DrawingObject.GetDrawingObjectParams("column2"));
                                    roiInfo.RoiType = HDrawingObjectType.RECTANGLE1;
                                    break;

                                case "rectangle2":
                                    roiInfo.RoiData.Add(DrawingObjList[i].DrawingObject.GetDrawingObjectParams("row"));
                                    roiInfo.RoiData.Add(DrawingObjList[i].DrawingObject.GetDrawingObjectParams("column"));
                                    roiInfo.RoiData.Add(DrawingObjList[i].DrawingObject.GetDrawingObjectParams("phi"));
                                    roiInfo.RoiData.Add(DrawingObjList[i].DrawingObject.GetDrawingObjectParams("length1"));
                                    roiInfo.RoiData.Add(DrawingObjList[i].DrawingObject.GetDrawingObjectParams("length2"));
                                    roiInfo.RoiType = HDrawingObjectType.RECTANGLE2;
                                    break;

                                case "circle":
                                    roiInfo.RoiData.Add(DrawingObjList[i].DrawingObject.GetDrawingObjectParams("row"));
                                    roiInfo.RoiData.Add(DrawingObjList[i].DrawingObject.GetDrawingObjectParams("column"));
                                    roiInfo.RoiData.Add(DrawingObjList[i].DrawingObject.GetDrawingObjectParams("radius"));
                                    roiInfo.RoiType = HDrawingObjectType.CIRCLE;
                                    break;

                                case "ellipse":
                                    roiInfo.RoiData.Add(DrawingObjList[i].DrawingObject.GetDrawingObjectParams("row"));
                                    roiInfo.RoiData.Add(DrawingObjList[i].DrawingObject.GetDrawingObjectParams("column"));
                                    roiInfo.RoiData.Add(DrawingObjList[i].DrawingObject.GetDrawingObjectParams("phi"));
                                    roiInfo.RoiData.Add(DrawingObjList[i].DrawingObject.GetDrawingObjectParams("radius1"));
                                    roiInfo.RoiData.Add(DrawingObjList[i].DrawingObject.GetDrawingObjectParams("radius2"));
                                    roiInfo.RoiType = HDrawingObjectType.ELLIPSE;
                                    break;

                                case "xld":
                                    roiInfo.RoiData.AddRange(DrawingObjList[i].DrawingObject.GetDrawingObjectParams("row").DArr);
                                    roiInfo.RoiData.AddRange(DrawingObjList[i].DrawingObject.GetDrawingObjectParams("column").DArr);
                                    roiInfo.RoiType = HDrawingObjectType.XLD_CONTOUR;
                                    break;
                            }
                            regionInfo.RegionRois.Add(roiInfo);
                        }
                    }
                    Regions.Add(regionInfo);
                    for (int i = 0; i < Regions.Count; i++)
                    {
                        Regions[i].Index = i + 1;
                    }
                    MessageBox.Show("工作区域保存成功");
                    ClearAllRoi();
                }
                else
                {
                    MessageBox.Show("请先绘制工作区域");
                }
            }
            catch (Exception e)
            {
                MessageBox.Show(e.Message);
            }
        }
        public void DrawReduceRegion()
        {
            try
            {
                if (ReduceRoiList == null || ReduceRoiList.Count == 0)
                {
                    MessageBox.Show("当前无屏蔽区域");
                    return;
                }
                // 几何区域交给 DrawingObject 显示，避免拖动后留下旧位置的静态轮廓。
                DisplayReduceRegions(paintedOnly: true);
                foreach (var roi in ReduceRoiList.Where(roi => !roi.HasPaintedRegion))
                    AttachReduceRoi(roi);
            }
            catch (Exception e)
            {
                MessageBox.Show(e.Message);
            }
        }

        public void SaveReduceRegion()
        {
            try
            {
                if (DrawingObjList.Any(roi => roi.IsReduce) || editingReduceSources.Count > 0)
                {
                    // 几何 ROI 保存时保留已涂抹的像素区域。
                    var updated = GetReduceRoisForEditing();
                    ReduceRoiList.Clear();
                    ReduceRoiList.AddRange(updated);
                    MessageBox.Show("屏蔽区域保存成功");
                    ClearReduceDrawingObjects();
                    DisplayReduceRegions();
                }
                else if (ReduceRoiList.Any(roi => roi.HasPaintedRegion))
                {
                    // 涂抹窗口确定后已保存，不能因没有 DrawingObject 而删除它。
                    MessageBox.Show("涂抹屏蔽区域已保存");
                }
                else
                {
                    var result = MessageBox.Show("当前没有屏蔽区域，是否要删除屏蔽区域", "确认提示", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (result == MessageBoxResult.Yes)
                    {
                        ReduceRoiList.Clear();
                    }
                }
            }
            catch (Exception e)
            {
                MessageBox.Show(e.Message);
            }
        }

        public List<RoiInfo> GetReduceRoisForEditing()
        {
            var drawingRois = DrawingObjList.Where(roi => roi.IsReduce).ToList();
            // 尚未挂到窗口修改的旧区域仍需保留；已挂载的区域由当前 DrawingObject 替代。
            var result = ReduceRoiList.Where(roi => !editingReduceSources.Contains(roi)).ToList();
            foreach (var drawingRoi in drawingRois)
            {
                if (!RoiInfo.TryFromDrawingObject(drawingRoi.DrawingObject, out var roi))
                    throw new InvalidOperationException("不支持的屏蔽 ROI 类型。");
                roi.IsReduce = true;
                result.Add(roi);
            }
            return result;
        }

        public void ClearReduceDrawingObjects()
        {
            foreach (var roi in DrawingObjList.Where(roi => roi.IsReduce).ToList())
            {
                roi.DrawingObject?.ClearDrawingObject();
                roi.DrawingObject?.Dispose();
                DrawingObjList.Remove(roi);
                if (ReferenceEquals(SelectDrawingObj, roi))
                    SelectDrawingObj = null;
            }
            editingReduceSources.Clear();
        }

        public void DisplayReduceRegions(bool paintedOnly = false)
        {
            var window = WindowControlWPF?.HalconWindow;
            if (window == null || MyImage == null || !MyImage.IsInitialized())
                return;
            window.ClearWindow();
            window.DispObj(MyImage);
            var rois = paintedOnly ? ReduceRoiList.Where(roi => roi.HasPaintedRegion).ToList() : ReduceRoiList;
            if (rois.Count == 0)
                return;
            using var region = new RegionInfo().UnionRegion(rois);
            window.SetColor("blue");
            window.SetDraw("margin");
            window.DispObj(region);
        }
        public void ClearSelectRoi()
        {
            try
            {
                var target = ResolveCurrentRoi();
                if (target == null)
                {
                    MessageBox.Show("请先选中要删除的ROI");
                    return;
                }
                DrawingObjList.Remove(target);
                SelectDrawingObj = null;
                if (target.DrawingObject != null)
                {
                    target.DrawingObject.ClearDrawingObject();
                    target.DrawingObject.Dispose();
                }
            }
            catch (Exception e)
            {
                MessageBox.Show(e.Message);
            }
        }

        RoiInfo ResolveCurrentRoi()
        {
            if (SelectDrawingObj != null && DrawingObjList.Contains(SelectDrawingObj))
                return SelectDrawingObj;
            if (SelectDrawingObj?.DrawingObject != null)
            {
                var byId = FindRoi(SelectDrawingObj.DrawingObject);
                if (byId != null)
                    return byId;
            }
            if (DrawingObjList.Count == 1)
                return DrawingObjList[0];
            return null;
        }

        /// <summary>
        /// 将轴对齐矩形显示为可编辑 DrawingObject（参考工作区域「修改」）。
        /// </summary>
        public void ShowRectangle1AsRoi(double row1, double col1, double row2, double col2, bool clearExisting = true)
        {
            if (WindowControlWPF?.HalconWindow == null)
                throw new InvalidOperationException("Halcon 窗口未初始化。");

            if (clearExisting)
                ClearAllRoi();

            HDrawingObject drawingObj = HDrawingObject.CreateDrawingObject(
                HDrawingObject.HDrawingObjectType.RECTANGLE1, row1, col1, row2, col2);
            drawingObj.OnSelect(OnSelectCallback);
            RoiInfo roiInfo = new RoiInfo(false, drawingObj);
            DrawingObjList.Add(roiInfo);
            WindowControlWPF.HalconWindow.AttachDrawingObjectToWindow(drawingObj);
            SelectDrawingObj = roiInfo;
        }

        /// <summary>
        /// 将已保存的 ROI 挂到窗口（非屏蔽）。
        /// </summary>
        public void AttachNonReduceRoi(RoiInfo source)
        {
            AttachRoi(source, false);
        }

        /// <summary>
        /// 将已保存的屏蔽 ROI 挂到窗口，可拖动修改。
        /// </summary>
        public void AttachReduceRoi(RoiInfo source)
        {
            if (WindowControlWPF?.HalconWindow == null)
                throw new InvalidOperationException("Halcon 窗口未初始化。");
            if (source?.HasPaintedRegion == true)
            {
                using var region = source.CreatePaintedRegion();
                WindowControlWPF.HalconWindow.SetColor("blue");
                WindowControlWPF.HalconWindow.SetDraw("margin");
                WindowControlWPF.HalconWindow.DispObj(region);
                return;
            }
            AttachRoi(source, true);
        }

        void AttachRoi(RoiInfo source, bool isReduce)
        {
            if (WindowControlWPF?.HalconWindow == null)
                throw new InvalidOperationException("Halcon 窗口未初始化。");
            if (source == null)
                return;
            if (isReduce && editingReduceSources.Contains(source))
                return;
            HDrawingObject drawingObj = source.CreateDrawingObject();
            if (isReduce)
                drawingObj.SetDrawingObjectParams("color", "blue");
            drawingObj.OnSelect(OnSelectCallback);
            RoiInfo roiInfo = new RoiInfo(isReduce, source.RoiType, source.RoiData, drawingObj);
            DrawingObjList.Add(roiInfo);
            WindowControlWPF.HalconWindow.AttachDrawingObjectToWindow(drawingObj);
            SelectDrawingObj = roiInfo;
            if (isReduce)
                editingReduceSources.Add(source);
        }

        /// <summary>
        /// 读取当前窗口中的轴对齐矩形 DrawingObject（优先选中项，否则取第一个非屏蔽矩形）。
        /// 坐标与 RegionConfig 裁切图一致，相对工作区域。
        /// </summary>
        public bool TryReadNonReduceRectangle1(out double row1, out double col1, out double row2, out double col2)
        {
            row1 = col1 = row2 = col2 = 0;
            try
            {
                RoiInfo? target = null;
                if (SelectDrawingObj != null
                    && !SelectDrawingObj.IsReduce
                    && SelectDrawingObj.DrawingObject != null
                    && SelectDrawingObj.DrawingObject.GetDrawingObjectParams("type").S == "rectangle1")
                {
                    target = SelectDrawingObj;
                }
                else
                {
                    target = DrawingObjList.FirstOrDefault(r =>
                        !r.IsReduce
                        && r.DrawingObject != null
                        && r.DrawingObject.GetDrawingObjectParams("type").S == "rectangle1");
                }

                if (target == null)
                    return false;

                row1 = target.DrawingObject.GetDrawingObjectParams("row1");
                col1 = target.DrawingObject.GetDrawingObjectParams("column1");
                row2 = target.DrawingObject.GetDrawingObjectParams("row2");
                col2 = target.DrawingObject.GetDrawingObjectParams("column2");
                return true;
            }
            catch
            {
                return false;
            }
        }
        public void ClearAllRoi()
        {
            try
            {
                for (int i = 0; i < DrawingObjList.Count; i++)
                {
                    DrawingObjList[i].DrawingObject.ClearDrawingObject();
                    DrawingObjList[i].DrawingObject.Dispose();
                }
                DrawingObjList.Clear();
                editingReduceSources.Clear();
                SelectDrawingObj = null;
            }
            catch (Exception e)
            {
                MessageBox.Show(e.Message);
            }
        }
        public void ClearAll()
        {
            try
            {
                for (int i = 0; i < DrawingObjList.Count; i++)
                {
                    DrawingObjList[i].DrawingObject.ClearDrawingObject();
                    DrawingObjList[i].DrawingObject.Dispose();
                }
                DrawingObjList.Clear();
                editingReduceSources.Clear();
                SelectDrawingObj = null;
                WindowControlWPF.HalconWindow.DetachBackgroundFromWindow();
                WindowControlWPF.HalconWindow.ClearWindow();
            }
            catch (Exception e)
            {
                MessageBox.Show(e.Message);
            }
        }





        public void OnSelectCallback(HDrawingObject drawid, HWindow window, string type)
        {
            SelectDrawingObj = FindRoi(drawid);
        }

        RoiInfo FindRoi(HDrawingObject drawing)
        {
            if (drawing == null)
                return null;
            foreach (var obj in DrawingObjList)
            {
                if (obj?.DrawingObject == null)
                    continue;
                if (ReferenceEquals(obj.DrawingObject, drawing) || SameDrawingId(obj.DrawingObject, drawing))
                    return obj;
            }
            return null;
        }

        static bool SameDrawingId(HDrawingObject a, HDrawingObject b)
        {
            try
            {
                return a != null && b != null && a.ID == b.ID;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 鼠标像素读取使用同一帧的独立引用和尺寸，后台换帧不会释放读取中的图像。
        /// 无有效像素时跳过显示更新，HALCON 异常只在此显示边界记录和处理。
        /// </summary>
        public bool TryReadPixelColor(double row, double column, out int red, out int green, out int blue)
        {
            red = green = blue = 0;
            if (!double.IsFinite(row) || !double.IsFinite(column) || row < 0 || column < 0)
                return false;
            try
            {
                using HObject image = CopyCurrentImage();
                if (!image.IsInitialized())
                    return false;

                HOperatorSet.GetImageSize(image, out HTuple width, out HTuple height);
                using (width)
                using (height)
                {
                    if (width.Length != 1 || height.Length != 1 || row >= height.I || column >= width.I)
                        return false;
                }

                double pixelRow = Math.Floor(row);
                double pixelCol = Math.Floor(column);
                HOperatorSet.GetDomain(image, out HObject domain);
                using (domain)
                {
                    HOperatorSet.TestRegionPoint(domain, pixelRow, pixelCol, out HTuple inside);
                    using (inside)
                    {
                        if (inside.Length == 0 || inside.I == 0)
                            return false;
                    }
                }
                HOperatorSet.CountChannels(image, out HTuple channelNum);
                using (channelNum)
                {
                    HOperatorSet.GetGrayval(image, pixelRow, pixelCol, out HTuple grayVal);
                    using (grayVal)
                    {
                        if (grayVal.Length == 0 || (channelNum.I == 3 && grayVal.Length != 3))
                            return false;
                        int r = grayVal[0].I;
                        int g = channelNum.I == 3 ? grayVal[1].I : r;
                        int b = channelNum.I == 3 ? grayVal[2].I : r;
                        red = r;
                        green = g;
                        blue = b;
                        return true;
                    }
                }
            }
            catch (HalconException ex)
            {
                long now = Environment.TickCount64;
                long previous = Interlocked.Read(ref lastPixelReadWarning);
                if (now - previous >= 5000
                    && Interlocked.CompareExchange(ref lastPixelReadWarning, now, previous) == previous)
                    PixelReadLogger.Warn(ex, "读取窗口像素失败，已跳过本次鼠标显示更新。");
                return false;
            }
        }

        private void HSmart_HMouseMove(object sender, HSmartWindowControlWPF.HMouseEventArgsWPF e)
        {
            mouseCurCol = e.Column;
            mouseCurRow = e.Row;
            ShowRow = mouseCurRow.ToString("F0");
            ShowCol = mouseCurCol.ToString("F0");

            if (TryReadPixelColor(mouseCurRow, mouseCurCol, out int red, out int green, out int blue))
            {
                ShowR = red;
                ShowG = green;
                ShowB = blue;
            }
        }
    }
}
