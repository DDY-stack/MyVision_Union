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
                WindowControlWPF.HMouseMove += HSmart_HMouseMove;
            }
        }
        [JsonIgnore]
        public List<RoiInfo> DrawingObjList = new List<RoiInfo>();//窗口的drawingobject的集合
        RoiInfo SelectDrawingObj;//当前操作的drawingobject

        public List<RoiInfo> ReduceRoiList = new List<RoiInfo>();

        [JsonIgnore]
        public HObject MyImage = new HObject();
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

        public bool ShowImage(HObject image)
        {
            if(image != null && image.IsInitialized())
            {
                ClearAll();
                MyImage.Dispose();
                HOperatorSet.CopyImage(image, out MyImage);
                HOperatorSet.DispObj(MyImage, WindowControlWPF.HalconWindow);
                HOperatorSet.GetImageSize(MyImage, out MyImageWidth, out MyImageHeight);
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
        public void SaveReduceRegion()
        {
            try
            {
                if (DrawingObjList.Count != 0)
                {
                    ReduceRoiList.Clear();
                    for (int i = 0; i < DrawingObjList.Count; i++)
                    {
                        if (DrawingObjList[i].IsReduce)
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
                            ReduceRoiList.Add(roiInfo);
                        }
                    }
                    MessageBox.Show("屏蔽区域保存成功");
                    ClearAllRoi();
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
        public void ClearSelectRoi()
        {
            try
            {
                int index = DrawingObjList.IndexOf(SelectDrawingObj);
                DrawingObjList[index].DrawingObject.ClearDrawingObject();
                DrawingObjList[index].DrawingObject.Dispose();
                DrawingObjList.RemoveAt(index);
            }
            catch (Exception e)
            {
                MessageBox.Show(e.Message);
            }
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
            AttachRoi(source, true);
        }

        void AttachRoi(RoiInfo source, bool isReduce)
        {
            if (WindowControlWPF?.HalconWindow == null)
                throw new InvalidOperationException("Halcon 窗口未初始化。");
            if (source == null)
                return;
            HDrawingObject drawingObj = source.CreateDrawingObject();
            if (isReduce)
                drawingObj.SetDrawingObjectParams("color", "blue");
            drawingObj.OnSelect(OnSelectCallback);
            RoiInfo roiInfo = new RoiInfo(isReduce, source.RoiType, source.RoiData, drawingObj);
            DrawingObjList.Add(roiInfo);
            WindowControlWPF.HalconWindow.AttachDrawingObjectToWindow(drawingObj);
            SelectDrawingObj = roiInfo;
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
            SelectDrawingObj = DrawingObjList.Find(obj => obj.DrawingObject.ID.Equals(drawid.ID));
        }

        private void HSmart_HMouseMove(object sender, HSmartWindowControlWPF.HMouseEventArgsWPF e)
        {
            mouseCurCol = e.Column;
            mouseCurRow = e.Row;

            ShowRow = mouseCurRow.ToString("F0");
            ShowCol = mouseCurCol.ToString("F0");
            if (MyImage.IsInitialized() && MyImage != null && mouseCurCol >= 0 && mouseCurRow >= 0 && mouseCurCol <= MyImageWidth && mouseCurRow <= MyImageHeight)
            {
                HOperatorSet.CountChannels(MyImage, out HTuple channelNum);
                if ((int)channelNum == 3)
                {
                    HOperatorSet.AccessChannel(MyImage, out HObject redChannel, 1);
                    HOperatorSet.AccessChannel(MyImage, out HObject greenChannel, 2);
                    HOperatorSet.AccessChannel(MyImage, out HObject blueChannel, 3);

                    HOperatorSet.GetGrayval(redChannel, mouseCurRow, mouseCurCol, out HTuple grayValRed);
                    HOperatorSet.GetGrayval(greenChannel, mouseCurRow, mouseCurCol, out HTuple grayValGreen);
                    HOperatorSet.GetGrayval(blueChannel, mouseCurRow, mouseCurCol, out HTuple grayValBlue);

                    ShowR = grayValRed;
                    ShowG = grayValGreen;
                    ShowB = grayValBlue;
                }
                else
                {
                    HOperatorSet.GetGrayval(MyImage, mouseCurRow, mouseCurCol, out HTuple grayVal);
                    ShowR = ShowG = ShowB = grayVal;
                }
            }
        }
    }
}
