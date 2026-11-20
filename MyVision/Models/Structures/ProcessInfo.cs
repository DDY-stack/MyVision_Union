using HalconDotNet;
using MyVision.Models.Tools;
using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace MyVision.Models.Structures
{
    public class ProcessInfo: BindableBase
    {

        #region 触发方式
        private bool isFreeTcpTrigger;
        /// <summary>独立的 CRLF 纯文本相机定位协议，与原 TCP 本地图触发分开。</summary>
        public bool IsFreeTcpTrigger
        {
            get => isFreeTcpTrigger;
            set
            {
                if (!SetProperty(ref isFreeTcpTrigger, value) || !value) return;
                IsTcpTrigger = false;
                IsModbusTrigger = false;
            }
        }
        private string freeTcpRegionKey = "";
        public string FreeTcpRegionKey
        {
            get => freeTcpRegionKey;
            set => SetProperty(ref freeTcpRegionKey, value ?? "");
        }
        private bool? isTcpTrigger;
        /// <summary>
        /// 启用 TCP 触发，未配置时默认开启
        /// </summary>
        public bool IsTcpTrigger
        {
            get { return isTcpTrigger ?? true; }
            set { SetProperty(ref isTcpTrigger, value); if (value) IsFreeTcpTrigger = false; }
        }

        private bool isModbusTrigger = false;
        /// <summary>
        /// 启用 Modbus 触发
        /// </summary>
        public bool IsModbusTrigger
        {
            get { return isModbusTrigger; }
            set { SetProperty(ref isModbusTrigger, value); if (value) IsFreeTcpTrigger = false; }
        }

        private bool isColorMachineLocateMode = false;
        /// <summary>
        /// 颜色机定位模式：谁改谁清。PC 读到触发后不清除；运行完写完成信号；等 PLC 把触发归零后，再由 PC 把完成信号清零。
        /// </summary>
        public bool IsColorMachineLocateMode
        {
            get { return isColorMachineLocateMode; }
            set
            {
                if (SetProperty(ref isColorMachineLocateMode, value) && value)
                    IsBnLocateMode = false;
            }
        }

        private bool isBnLocateMode;
        /// <summary>BN 定位：单次采图运行全部启用模板区域，分别输出结果后写总完成信号。</summary>
        public bool IsBnLocateMode
        {
            get => isBnLocateMode;
            set
            {
                if (!SetProperty(ref isBnLocateMode, value) || !value) return;
                IsColorMachineLocateMode = false;
            }
        }

        private string bnTriggerAddress = "500";
        public string BnTriggerAddress
        {
            get => bnTriggerAddress;
            set => SetProperty(ref bnTriggerAddress, value?.Trim() ?? "");
        }

        private int bnTriggerValue = 1;
        public int BnTriggerValue
        {
            get => bnTriggerValue;
            set => SetProperty(ref bnTriggerValue, value);
        }

        private string bnDoneAddress = "501";
        public string BnDoneAddress
        {
            get => bnDoneAddress;
            set => SetProperty(ref bnDoneAddress, value?.Trim() ?? "");
        }

        private int bnDoneValue = 1;
        public int BnDoneValue
        {
            get => bnDoneValue;
            set => SetProperty(ref bnDoneValue, value);
        }

        private string modbusIp = "127.0.0.1";
        /// <summary>
        /// Modbus PLC IP
        /// </summary>
        public string ModbusIp
        {
            get { return modbusIp; }
            set { SetProperty(ref modbusIp, value ?? ""); }
        }

        private int modbusPort = 502;
        /// <summary>
        /// Modbus 端口
        /// </summary>
        public int ModbusPort
        {
            get { return modbusPort; }
            set { SetProperty(ref modbusPort, value <= 0 ? 502 : value); }
        }

        private string modbusAddress = "0";
        /// <summary>
        /// Modbus 存储地址
        /// </summary>
        public string ModbusAddress
        {
            get { return modbusAddress; }
            set { SetProperty(ref modbusAddress, string.IsNullOrWhiteSpace(value) ? "0" : value.Trim()); }
        }

        private int modbusTriggerValue = 1;
        /// <summary>
        /// 触发数字，读到该值后触发并把地址归零（旧字段，新配置用 ModbusTriggers）
        /// </summary>
        public int ModbusTriggerValue
        {
            get { return modbusTriggerValue; }
            set { SetProperty(ref modbusTriggerValue, value); }
        }

        private ObservableCollection<ModbusTriggerItem> modbusTriggers = new();
        /// <summary>
        /// Modbus 触发列表：地址、信号、图片 ID
        /// </summary>
        public ObservableCollection<ModbusTriggerItem> ModbusTriggers
        {
            get { return modbusTriggers ??= new ObservableCollection<ModbusTriggerItem>(); }
            set { SetProperty(ref modbusTriggers, value ?? new ObservableCollection<ModbusTriggerItem>()); }
        }

        public void EnsureModbusTriggers(string fallbackId = "")
        {
            if (ModbusTriggers.Count > 0)
                return;
            ModbusTriggers.Add(new ModbusTriggerItem
            {
                Address = string.IsNullOrWhiteSpace(ModbusAddress) ? "0" : ModbusAddress,
                Signal = ModbusTriggerValue,
                Id = fallbackId ?? ""
            });
        }

        private bool isIoTrigger = false;
        /// <summary>
        /// 启用 IO 触发
        /// </summary>
        public bool IsIoTrigger
        {
            get { return isIoTrigger; }
            set { SetProperty(ref isIoTrigger, value); }
        }
        #endregion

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
