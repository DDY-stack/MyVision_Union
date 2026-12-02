using HalconDotNet;
using Prism.Mvvm;
using System;

namespace MyVision.Models.Structures
{
    public class ProcessInfo: BindableBase
    {

        private bool isTcpTrigger = true;
        /// <summary>旧配方未指定时启用 TCP 图片触发。</summary>
        public bool IsTcpTrigger
        {
            get => isTcpTrigger;
            set => SetProperty(ref isTcpTrigger, value);
        }

        #region 图像定位裁剪参数
        private bool isPosition = false;
        /// <summary>
        /// 是否图像定位裁剪
        /// </summary>
        public bool IsPosition
        {
            get { return isPosition; }
            set { SetProperty(ref isPosition, value); }
        }
        private int positionFunction = -1;
        /// <summary>
        /// 图像定位函数索引
        /// </summary
        public int PositionFunction
        {
            get { return positionFunction; }
            set { SetProperty(ref positionFunction, value); }
        }
        private int imageHeight = 100;
        /// <summary>
        /// 图像高度
        /// </summary
        public int ImageHeight
        {
            get { return imageHeight; }
            set { SetProperty(ref imageHeight, value); }
        }
        private int imageWidth = 100;
        /// <summary>
        /// 图像宽度
        /// </summary
        public int ImageWidth
        {
            get { return imageWidth; }
            set { SetProperty(ref imageWidth, value); }
        }
        private int rowOffset = 0;
        /// <summary>
        /// 行偏移量
        /// </summary>
        public int RowOffset
        {
            get { return rowOffset; }
            set { SetProperty(ref rowOffset, value); }
        }
        private int colOffset = 0;
        /// <summary>
        /// 列偏移量
        /// </summary>
        public int ColOffset
        {
            get { return colOffset; }
            set { SetProperty(ref colOffset, value); }
        }

        private bool isCheckPositionSize;
        /// <summary>
        /// 裁剪图与设定长宽差距过大时直接 NG
        /// </summary>
        public bool IsCheckPositionSize
        {
            get { return isCheckPositionSize; }
            set { SetProperty(ref isCheckPositionSize, value); }
        }

        private int positionSizeTolerance = 20;
        /// <summary>
        /// 允许的宽/高偏差（像素）
        /// </summary>
        public int PositionSizeTolerance
        {
            get { return positionSizeTolerance; }
            set { SetProperty(ref positionSizeTolerance, value < 0 ? 0 : value); }
        }
        #endregion

        #region 图像保存参数
        private string imageSavePath = AppDomain.CurrentDomain.BaseDirectory + "SaveImages";
        /// <summary>
        /// 原图保存路径
        /// </summary
        public string ImageSavePath
        {
            get { return imageSavePath; }
            set { SetProperty(ref imageSavePath, value); }
        }
        private bool isSaveOKImage = false;
        /// <summary>
        /// 是否保存OK图片
        /// </summary>
        public bool IsSaveOKImage
        {
            get { return isSaveOKImage; }
            set { SetProperty(ref isSaveOKImage, value); }
        }
        private bool isSaveNGImage = false;
        /// <summary>
        /// 是否保存NG图片
        /// </summary>
        public bool IsSaveNGImage
        {
            get { return isSaveNGImage; }
            set { SetProperty(ref isSaveNGImage, value); }
        }

        private int saveRawFormatIndex = 0;
        /// <summary>
        /// 原图保存格式 0:BMP 1:PNG 2:JPG
        /// </summary>
        public int SaveRawFormatIndex
        {
            get { return saveRawFormatIndex; }
            set { SetProperty(ref saveRawFormatIndex, value < 0 || value > 2 ? 0 : value); }
        }

        public (string Format, string Extension, int Fill) GetRawSaveFormat()
        {
            return SaveRawFormatIndex switch
            {
                1 => ("png", "png", 0),
                2 => ("jpeg", "jpg", 90),
                _ => ("bmp", "bmp", 0),
            };
        }

        private bool isSaveNgImagePart = false;
        /// <summary>
        /// 保存结果为 NG 的工作区域裁剪图
        /// </summary>
        public bool IsSaveNgImagePart
        {
            get { return isSaveNgImagePart; }
            set { SetProperty(ref isSaveNgImagePart, value); }
        }

        private bool isFillNgImagePartMaskGray = false;
        /// <summary>
        /// 保存 NG 工作区域裁剪图时，将屏蔽区域填充为灰色
        /// </summary>
        public bool IsFillNgImagePartMaskGray
        {
            get { return isFillNgImagePartMaskGray; }
            set { SetProperty(ref isFillNgImagePartMaskGray, value); }
        }

        private string ngImagePartSavePath = AppDomain.CurrentDomain.BaseDirectory + "SaveImages";
        /// <summary>
        /// NG 工作区域裁剪图保存路径
        /// </summary>
        public string NgImagePartSavePath
        {
            get { return ngImagePartSavePath; }
            set { SetProperty(ref ngImagePartSavePath, value); }
        }
        private string resultSavePath = AppDomain.CurrentDomain.BaseDirectory + "SaveImages";
        /// <summary>
        /// 结果图保存路径
        /// </summary
        public string ResultSavePath
        {
            get { return resultSavePath; }
            set { SetProperty(ref resultSavePath, value); }
        }
        private bool isSaveOKResult = false;
        /// <summary>
        /// 是否保存OK结果图
        /// </summary>
        public bool IsSaveOKResult
        {
            get { return isSaveOKResult; }
            set { SetProperty(ref isSaveOKResult, value); }
        }
        private bool isSaveNGResult = false;
        /// <summary>
        /// 是否保存NG结果图
        /// </summary>
        public bool IsSaveNGResult
        {
            get { return isSaveNGResult; }
            set { SetProperty(ref isSaveNGResult, value); }
        }

        private bool isSaveByQrCode = false;
        /// <summary>
        /// 按 TCP 报文 code 分文件夹保存原图和结果图。同一二维码再次测到同一图片 id 时使用 二维码_1、二维码_2。
        /// </summary>
        public bool IsSaveByQrCode
        {
            get { return isSaveByQrCode; }
            set { SetProperty(ref isSaveByQrCode, value); }
        }
        #endregion

        private double pixelResolution = 1;
        /// <summary>
        /// 像素精度（mm/px），用于瑕疵长度和面积换算
        /// </summary>
        public double PixelResolution
        {
            get { return pixelResolution; }
            set { SetProperty(ref pixelResolution, value <= 0 ? 1 : value); }
        }

        private readonly object positionLock = new();
        private HDevProgram cachedProgram;
        private string cachedProcedureName;
        private HDevProcedure procedure;

        public void Position(ref HObject Image)
        {
            lock (positionLock)
            {
                var script = GlobalData.Instance.proInfo.HDevProgramInfo;
                var program = script.Program;
                int index = PositionFunction;
                if (program == null || index < 0 || index >= script.ProcedureNames.Count)
                    throw new InvalidOperationException("请先加载项目脚本并选择定位函数。");
                string name = script.ProcedureNames[index];
                if (!ReferenceEquals(program, cachedProgram) || name != cachedProcedureName)
                {
                    var selectedProcedure = new HDevProcedure(program, name);
                    procedure?.Dispose();
                    procedure = selectedProcedure;
                    cachedProgram = program;
                    cachedProcedureName = name;
                }
                using var call = new HDevProcedureCall(procedure);
                call.SetInputIconicParamObject("Image", Image);
                call.SetInputCtrlParamTuple("RowOffset", RowOffset);
                call.SetInputCtrlParamTuple("ColOffset", ColOffset);
                call.SetInputCtrlParamTuple("Height", ImageHeight);
                call.SetInputCtrlParamTuple("Width", ImageWidth);
                call.Execute();
                var result = call.GetOutputIconicParamObject("ImageBack");
                Image.Dispose();
                Image = result;
            }
        }

        public bool IsPositionSizeOk(HObject image, out string message)
        {
            message = "";
            try
            {
                if (image == null || !image.IsInitialized())
                {
                    message = "裁剪图无效";
                    return false;
                }
                HOperatorSet.GetImageSize(image, out HTuple width, out HTuple height);
                int actualW = width.I;
                int actualH = height.I;
                int tol = PositionSizeTolerance;
                int dw = Math.Abs(actualW - ImageWidth);
                int dh = Math.Abs(actualH - ImageHeight);
                message = $"实际 {actualW}x{actualH} 设定 {ImageWidth}x{ImageHeight} 偏差 {dw}/{dh}";
                return dw <= tol && dh <= tol;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return false;
            }
        }
    }
}
