using HalconDotNet;
using Microsoft.Win32;
using MyVision.Models;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using Prism.Commands;
using Prism.Services.Dialogs;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace MyVision.WorkDialogViewModel
{
    public class CalibrationViewModel : BaseDialogViewModel
    {
        //private string _Title = "标定校验";
        //public string Title
        //{
        //    get { return _Title; }
        //    set { SetProperty(ref _Title, value); }
        //}

        //public CameraService CameraService { get; set; }
        //LocalizationCellInfo localizationCellInfo = new LocalizationCellInfo();
        //public LocalizationCellInfo LocalizationCellInfo
        //{
        //    get { return localizationCellInfo; }
        //    set { SetProperty(ref localizationCellInfo, value); }
        //}

        //private ObservableCollection<Point> points = new ObservableCollection<Point>();
        //public ObservableCollection<Point> Points
        //{
        //    get { return points; }
        //    set { SetProperty(ref points, value); }
        //}

        //private double machineCenterX = 0;
        //public double MachineCenterX
        //{
        //    get { return machineCenterX; }
        //    set { SetProperty(ref machineCenterX, value); }
        //}

        //private double machineCenterY = 0;
        //public double MachineCenterY
        //{
        //    get { return machineCenterY; }
        //    set { SetProperty(ref machineCenterY, value); }
        //}

        //private bool isTwo = true;
        //public bool IsTwo
        //{
        //    get { return isTwo; }
        //    set { SetProperty(ref isTwo, value); }
        //}

        //private string _PLCTrigger = "905";
        //public string PLCTrigger
        //{
        //    get { return _PLCTrigger; }
        //    set { SetProperty(ref _PLCTrigger, value); }
        //}

        //private string _PLCX = "3050";
        //public string PLCX
        //{
        //    get { return _PLCX; }
        //    set { SetProperty(ref _PLCX, value); }
        //}

        //private string _PLCY = "3052";
        //public string PLCY
        //{
        //    get { return _PLCY; }
        //    set { SetProperty(ref _PLCY, value); }
        //}

        //bool IsComplete = false;
        //float[] XArray = new float[9];
        //float[] YArray = new float[9];

        //private HTuple hv_ModelID = new();
        //private HImage Image = new HImage();
        //HWindow ho_Window = new HWindow();
        //HTuple hv_Row = new(), hv_Column = new();
        //HTuple hv_Row1 = new(), hv_Column1 = new();
        //int Index = 0;


        //public DelegateCommand LoadModelCmd { get; set; }
        //public DelegateCommand LoadImageCmd { get; set; }
        //public DelegateCommand<string> GetAffineMatrixCmd { get; set; }
        //public DelegateCommand BeginCalibrationCmd { get; set; }
        //public DelegateCommand StopCalibrationCmd { get; set; }

        //public CalibrationViewModel()
        //{
        //    LoadModelCmd = new DelegateCommand(() =>
        //    {
        //        OpenFileDialog of = new OpenFileDialog
        //        {
        //            Title = "选择模板",
        //            Filter = "shm Files (*.shm)|*.shm",
        //            DefaultExt = ".shm",
        //            Multiselect = false,
        //            InitialDirectory = AppDomain.CurrentDomain.BaseDirectory + "HalconModels"
        //        };
        //        if (of.ShowDialog() == true)
        //        {
        //            HOperatorSet.ClearShapeModel(hv_ModelID);
        //            hv_ModelID.Dispose();
        //            HOperatorSet.ReadShapeModel(of.FileName, out hv_ModelID);
        //        }
        //    });
        //    LoadImageCmd = new DelegateCommand(() =>
        //    {
        //        OpenFileDialog of = new OpenFileDialog
        //        {
        //            InitialDirectory = AppDomain.CurrentDomain.BaseDirectory + "ImagesSave",
        //            Title = "选择图片",
        //            Filter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.gif|所有文件|*.*",
        //            Multiselect = false,
        //            RestoreDirectory = true
        //        };
        //        if (of.ShowDialog() == true)
        //        {
        //            Image.Dispose();
        //            Image = new HImage(of.FileName);
        //            if (hv_ModelID.Type == HTupleType.EMPTY)
        //            {
        //                MessageBox.Show("请先加载模板");
        //                return;
        //            }
        //            HOperatorSet.FindShapeModel(Image, hv_ModelID, (new HTuple(Convert.ToDouble(LocalizationCellInfo.HalconInfo.AngleStart_Find))).TupleRad(),
        //                (new HTuple(Convert.ToDouble(LocalizationCellInfo.HalconInfo.AngleExtent_Find))).TupleRad(), Convert.ToDouble(LocalizationCellInfo.HalconInfo.MinScore_Find),
        //                Convert.ToInt32(9), Convert.ToDouble(LocalizationCellInfo.HalconInfo.MaxOverlap_Find), LocalizationCellInfo.HalconInfo.SubPixel_Find,
        //                Convert.ToInt32(LocalizationCellInfo.HalconInfo.NumLevels_Find), Convert.ToDouble(LocalizationCellInfo.HalconInfo.Greediness_Find),
        //                out hv_Row, out hv_Column, out HTuple hv_Angle, out HTuple hv_Score);
        //            ho_Window.Dispose();
        //            ho_Window = new HWindow();
        //            ho_Window.OpenWindow(100, 100, 640 * 2, 480 * 2, (nint)0, "visible", "");
        //            int width, height;
        //            Image.GetImageSize(out width, out height);
        //            ho_Window.SetPart(0, 0, height - 1, width - 1);
        //            Image.DispImage(ho_Window);
        //            Points.Clear();
        //            for (int i = 0; i < hv_Row.DArr.Count(); i++)
        //            {
        //                // 设置文本位置
        //                ho_Window.SetTposition((int)hv_Row.DArr[i], (int)hv_Column.DArr[i]);
        //                ho_Window.SetColor("red");
        //                ho_Window.SetFont("default-Normal-30");
        //                ho_Window.WriteString(i + 1);
        //                // 画十字
        //                ho_Window.DispCross(hv_Row.DArr[i], hv_Column.DArr[i], 50, 0);
        //                Points.Add(new Point(i + 1));
        //            }
        //        }
        //    });
        //    GetAffineMatrixCmd = new DelegateCommand<string>((index) =>
        //    {
        //        try
        //        {
        //            hv_Row1.Dispose(); hv_Column1.Dispose();
        //            for (int i = 0; i < Points.Count; i++)
        //            {
        //                hv_Row1[i] = Points[i].X;
        //                hv_Column1[i] = Points[i].Y;
        //            }
        //            //默认是行对应X轴，列对应Y轴，如果需要调整可以交换hv_RBrow和hv_RBcolumn的位置
        //            HOperatorSet.VectorToHomMat2d(hv_Row, hv_Column, hv_Row1, hv_Column1, out HTuple hoMat2D);
        //            if (index == "1")
        //            {
        //                LocalizationCellInfo.HalconWindowInfo.AffineMatrix1 = hoMat2D.DArr;
        //            }
        //            else
        //            {
        //                LocalizationCellInfo.HalconInfo.AffineMatrix2 = hoMat2D.DArr;
        //            }
        //            MessageBox.Show("标定成功");
        //        }
        //        catch (Exception ex)
        //        {
        //            MessageBox.Show(ex.Message);
        //        }
        //    });
        //    BeginCalibrationCmd = new DelegateCommand(() =>
        //    {
        //        try
        //        {
        //            IsComplete = true;
        //            ho_Window.Dispose();
        //            ho_Window = new HWindow();
        //            ho_Window.OpenWindow(100, 100, 640 * 2, 480 * 2, (nint)0, "visible", "");
        //            Task.Run(async () =>
        //            {
        //                hv_Row.Dispose(); hv_Column.Dispose();
        //                hv_Row1.Dispose(); hv_Column1.Dispose();
        //                Index = 0; IsComplete = true;
        //                while (IsComplete)
        //                {
        //                    if (Index < 9)
        //                    {
        //                        if (LocalizationCellInfo.CommunicationInfo.ModbusRead(PLCTrigger) == 1)
        //                        {
        //                            CameraService.Snap(LocalizationCellInfo.CameraInfo.CameraSn);
        //                            var Hobj = CameraService.GetHImage(LocalizationCellInfo.CameraInfo.CameraSn, 1000);
        //                            HOperatorSet.FindShapeModel(Hobj, hv_ModelID, (new HTuple(Convert.ToDouble(LocalizationCellInfo.HalconInfo.AngleStart_Find))).TupleRad(), (new HTuple(Convert.ToDouble(LocalizationCellInfo.HalconInfo.AngleExtent_Find))).TupleRad(), Convert.ToDouble(LocalizationCellInfo.HalconInfo.MinScore_Find),
        //                            Convert.ToInt32(LocalizationCellInfo.HalconInfo.NumMatches_Find), Convert.ToDouble(LocalizationCellInfo.HalconInfo.MaxOverlap_Find), LocalizationCellInfo.HalconInfo.SubPixel_Find, Convert.ToInt32(LocalizationCellInfo.HalconInfo.NumLevels_Find), Convert.ToDouble(LocalizationCellInfo.HalconInfo.Greediness_Find),
        //                            out HTuple Row, out HTuple Column, out _, out _);//输出的是中心点坐标和角度，以及匹配的分数
        //                            if (Row.Length == 1)
        //                            {
        //                                hv_Row[Index] = Row.D;
        //                                hv_Column[Index] = Column.D;
        //                                hv_Row1[Index] = (double)LocalizationCellInfo.CommunicationInfo.ModbusReadFloat(PLCX);
        //                                hv_Column1[Index] = (double)LocalizationCellInfo.CommunicationInfo.ModbusReadFloat(PLCY);
        //                                Index++;
        //                                LocalizationCellInfo.CommunicationInfo.ModbusWrite(PLCTrigger, 3);
        //                                ho_Window.ClearWindow();
        //                                int width, height;
        //                                HImage hImage = new HImage(Hobj);
        //                                hImage.GetImageSize(out width, out height);
        //                                ho_Window.SetPart(0, 0, height - 1, width - 1);
        //                                hImage.DispImage(ho_Window);
        //                                for (int i = 0; i < hv_Row.Length; i++)
        //                                {
        //                                    ho_Window.SetColor("red");
        //                                    ho_Window.DispCross(hv_Row.DArr[i], hv_Column.DArr[i], 30, 90);
        //                                }
        //                            }
        //                            else
        //                            {
        //                                MessageBox.Show("匹配数量错误，请重新标定");
        //                                Index = 0;
        //                                IsComplete = false;
        //                            }
        //                        }
        //                        else
        //                        {
        //                            await Task.Delay(100);
        //                        }
        //                    }
        //                    else
        //                    {
        //                        HOperatorSet.VectorToHomMat2d(hv_Row, hv_Column, hv_Row1, hv_Column1, out HTuple hoMat2D);
        //                        LocalizationCellInfo.HalconInfo.AffineMatrix1 = hoMat2D.DArr;
        //                        Index = 0;
        //                        IsComplete = false;
        //                        MessageBox.Show("标定成功");
        //                    }
        //                }
        //            });
        //        }
        //        catch (Exception ex)
        //        {
        //            MessageBox.Show(ex.Message);
        //        }
        //    });
        //    StopCalibrationCmd = new DelegateCommand(() =>
        //    {
        //        try
        //        {
        //            Index = 0;
        //            IsComplete = false;
        //            ho_Window.Dispose();
        //        }
        //        catch (Exception ex)
        //        {
        //            MessageBox.Show(ex.Message);
        //        }
        //    });
        //}

        //public override void OnDialogClosed()
        //{
        //    HOperatorSet.ClearShapeModel(hv_ModelID);
        //    hv_ModelID.Dispose();
        //    Image?.Dispose();
        //    ho_Window.Dispose();
        //    GlobalData.Instance.Save();
        //}

        //public override void OnDialogOpened(IDialogParameters parameters)
        //{
        //    LocalizationCellInfo = parameters.GetValue<LocalizationCellInfo>("LocalizationCellInfo");
        //    CameraService = parameters.GetValue<CameraService>("CameraService");
        //    if (localizationCellInfo.BackNum == 1)
        //    {
        //        IsTwo = false;
        //    }
        //}
    }

    public class Point
    {
        public int Index { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public Point(int index)
        {
            Index = index;
        }
    }
}
