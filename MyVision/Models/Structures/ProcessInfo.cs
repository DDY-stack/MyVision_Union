using HalconDotNet;
using MyVision.Models.Tools;
using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace MyVision.Models.Structures
{
    public class ProcessInfo: BindableBase
    {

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

        [JsonIgnore]
        public HDevProcedure procedure;

        public void Position(ref HObject Image)
        {
            if (procedure == null)
            {
                procedure=new HDevProcedure();
            }
            if (!procedure.IsLoaded())
            {
                procedure.Dispose();
                procedure = new(GlobalData.Instance.proInfo.HDevProgramInfo.Program, GlobalData.Instance.proInfo.HDevProgramInfo.ProcedureNames[PositionFunction]);
            }
            HDevProcedureCall _call = new(procedure);
            _call.SetInputIconicParamObject("Image", Image);
            _call.SetInputCtrlParamTuple("RowOffset", RowOffset);
            _call.SetInputCtrlParamTuple("ColOffset", ColOffset);
            _call.SetInputCtrlParamTuple("Height", ImageHeight);
            _call.SetInputCtrlParamTuple("Width", ImageWidth);

            _call.Execute();

            Image.Dispose();
            Image = _call.GetOutputIconicParamObject("ImageBack");
            _call.Dispose();
        }
    }
}
