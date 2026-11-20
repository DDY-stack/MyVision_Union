using HalconDotNet;
using MyVision.Models;
using MyVision.Views;
using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;
using System.Windows;

namespace Models.Structures
{
    public class TemplateMatchHit
    {
        public double Row { get; set; }
        public double Column { get; set; }
        public double Angle { get; set; }
        public double Scale { get; set; } = 1;
        public double Score { get; set; }
        public double OffsetRow { get; set; }
        public double OffsetCol { get; set; }
        public double OffsetAngleDeg { get; set; }
        public double MissingArea { get; set; }
        public double FatArea { get; set; }
        [JsonIgnore]
        public HObject MissingRegion { get; set; }
        [JsonIgnore]
        public HObject FatRegion { get; set; }
    }

    public class TemplateMatchResult
    {
        public int SourceWidth { get; set; }
        public int SourceHeight { get; set; }
        public bool IsFound { get; set; }
        public bool IsOk { get; set; }
        public double Row { get; set; }
        public double Column { get; set; }
        public double Angle { get; set; }
        public double Scale { get; set; } = 1;
        public double Score { get; set; }
        public double OffsetRow { get; set; }
        public double OffsetCol { get; set; }
        public double OffsetAngleDeg { get; set; }
        public string Message { get; set; } = "";
        public string DefectText { get; set; } = "";
        public bool DefectChecked { get; set; }
        public List<TemplateMatchHit> Hits { get; set; } = new List<TemplateMatchHit>();

        public void ShiftToFullImage(int offsetRow, int offsetCol)
        {
            if (offsetRow != 0 || offsetCol != 0)
            {
                Row += offsetRow;
                Column += offsetCol;
                if (Hits != null)
                {
                    foreach (var hit in Hits)
                    {
                        hit.Row += offsetRow;
                        hit.Column += offsetCol;
                        hit.MissingRegion = MoveRegion(hit.MissingRegion, offsetRow, offsetCol);
                        hit.FatRegion = MoveRegion(hit.FatRegion, offsetRow, offsetCol);
                    }
                }
            }
            if (IsFound)
            {
                Message = FormatCoordMessage(IsOk, Score, Column, Row, Angle);
                if (!string.IsNullOrWhiteSpace(DefectText))
                    Message += "  " + DefectText;
            }
        }

        public void DisposeDefects()
        {
            if (Hits == null)
                return;
            foreach (var hit in Hits)
            {
                hit.MissingRegion?.Dispose();
                hit.MissingRegion = null;
                hit.FatRegion?.Dispose();
                hit.FatRegion = null;
            }
        }

        static HObject MoveRegion(HObject region, int offsetRow, int offsetCol)
        {
            if (region == null || !region.IsInitialized() || (offsetRow == 0 && offsetCol == 0))
                return region;
            HOperatorSet.MoveRegion(region, out HObject moved, offsetRow, offsetCol);
            region.Dispose();
            return moved;
        }

        public static string FormatCoordMessage(bool isOk, double score, double x, double y, double angle,
            string formattedCoordinates = null)
        {
            string coordinates = formattedCoordinates ?? $"X:{x:F1} Y:{y:F1}";
            return $"{(isOk ? "OK" : "NG")}  分数:{score:F3}  {coordinates} A:{angle:F2}°";
        }
    }

    public class TemplateMatchingInfo : BindableBase
    {
        private MyVision.Models.Structures.MultiPointCalibrationInfo autoCalibration = new();
        public MyVision.Models.Structures.MultiPointCalibrationInfo AutoCalibration
        {
            get => autoCalibration;
            set => SetProperty(ref autoCalibration, value ?? new MyVision.Models.Structures.MultiPointCalibrationInfo());
        }
        private string modelPath = "";
        /// <summary>
        /// 模板路径
        /// </summary>
        public string ModelPath
        {
            get { return modelPath; }
            set { SetProperty(ref modelPath, value); }
        }

        private string modelName = "";
        /// <summary>
        /// 模板名称
        /// </summary>
        public string ModelName
        {
            get { return modelName; }
            set { SetProperty(ref modelName, value); }
        }

        private string imagePath = "";
        /// <summary>
        /// 制作模板时保存的原图，方便以后重新编辑
        /// </summary>
        public string ImagePath
        {
            get { return imagePath; }
            set { SetProperty(ref imagePath, value); }
        }

        private string regionPath = "";
        /// <summary>
        /// 制作模板时保存的区域
        /// </summary>
        public string RegionPath
        {
            get { return regionPath; }
            set { SetProperty(ref regionPath, value); }
        }

        private string contourPath = "";
        /// <summary>
        /// 开放轮廓保存路径
        /// </summary>
        public string ContourPath
        {
            get { return contourPath; }
            set { SetProperty(ref contourPath, value); }
        }

        private bool isOpenContour;
        /// <summary>
        /// 用开放轮廓（折线/手绘）建形状模板，而不是封闭区域边界
        /// </summary>
        public bool IsOpenContour
        {
            get { return isOpenContour; }
            set { SetProperty(ref isOpenContour, value); }
        }

        private ModelClass modelClass = ModelClass.shape;
        /// <summary>
        /// 模板类型(shape/ncc)
        /// </summary>
        public ModelClass ModelClass
        {
            get { return modelClass; }
            set { SetProperty(ref modelClass, value); }
        }

        private MatchChannel matchChannel = MatchChannel.Gray;
        /// <summary>
        /// 匹配使用的图像通道
        /// </summary>
        public MatchChannel MatchChannel
        {
            get { return matchChannel; }
            set { SetProperty(ref matchChannel, value); }
        }

        private bool isLocateMode = false;
        /// <summary>
        /// 模板定位
        /// </summary>
        public bool IsLocateMode
        {
            get { return isLocateMode; }
            set
            {
                if (!SetProperty(ref isLocateMode, value))
                    return;
                if (!value)
                    return;
                if (isOffsetMode)
                    IsOffsetMode = false;
                if (isDefectMode)
                    IsDefectMode = false;
            }
        }

        private bool isOffsetMode = true;
        /// <summary>
        /// 偏移检测
        /// </summary>
        public bool IsOffsetMode
        {
            get { return isOffsetMode; }
            set
            {
                if (!SetProperty(ref isOffsetMode, value))
                    return;
                if (!value)
                    return;
                if (isLocateMode)
                    IsLocateMode = false;
                if (isDefectMode)
                    IsDefectMode = false;
            }
        }

        private bool isDefectMode = false;
        /// <summary>
        /// 瑕疵检测：对准后用当前区域和模板区域相减
        /// </summary>
        public bool IsDefectMode
        {
            get { return isDefectMode; }
            set
            {
                if (!SetProperty(ref isDefectMode, value))
                    return;
                if (!value)
                    return;
                if (isLocateMode)
                    IsLocateMode = false;
                if (isOffsetMode)
                    IsOffsetMode = false;
            }
        }

        /// <summary>
        /// 兼容旧配置里的有无检测
        /// </summary>
        public bool IsPresenceMode
        {
            get => IsLocateMode;
            set
            {
                if (value)
                    IsLocateMode = true;
            }
        }

        private string angleCalcMode = "180以内";
        /// <summary>
        /// 角度计算：180以内按原方式折到 ±180；90内再按 180° 周期折到 ±90（镜像对称）
        /// </summary>
        public string AngleCalcMode
        {
            get { return angleCalcMode; }
            set { SetProperty(ref angleCalcMode, value); }
        }

        #region 创建参数
        private double angleStart = -360;
        /// <summary>
        /// 起始角度（度）
        /// </summary>
        public double AngleStart
        {
            get { return angleStart; }
            set { SetProperty(ref angleStart, value); }
        }

        private double angleEnd = 360;
        /// <summary>
        /// 结束角度（度）
        /// </summary>
        public double AngleEnd
        {
            get { return angleEnd; }
            set { SetProperty(ref angleEnd, value); }
        }

        private double angleStep = 0;
        /// <summary>
        /// 角度步长（度），0 表示 auto
        /// </summary>
        public double AngleStep
        {
            get { return angleStep; }
            set { SetProperty(ref angleStep, value); }
        }

        private double minScale = 0.9;
        /// <summary>
        /// 缩放最小范围
        /// </summary>
        public double MinScale
        {
            get { return minScale; }
            set { SetProperty(ref minScale, value); }
        }

        private double maxScale = 1.1;
        /// <summary>
        /// 缩放最大范围
        /// </summary>
        public double MaxScale
        {
            get { return maxScale; }
            set { SetProperty(ref maxScale, value); }
        }

        private int contrast = 20;
        /// <summary>
        /// 对比度（0 表示 auto）
        /// </summary>
        public int Contrast
        {
            get { return contrast; }
            set { SetProperty(ref contrast, value); }
        }

        private string metric = "ignore_local_polarity";
        /// <summary>
        /// 模板极性
        /// </summary>
        public string Metric
        {
            get { return metric; }
            set { SetProperty(ref metric, value); }
        }
        #endregion

        #region 匹配参数
        private double minScore = 0.5;
        /// <summary>
        /// 最低分数
        /// </summary>
        public double MinScore
        {
            get { return minScore; }
            set { SetProperty(ref minScore, value); }
        }

        private int numMatches = 1;
        /// <summary>
        /// 匹配个数
        /// </summary>
        public int NumMatches
        {
            get { return numMatches; }
            set { SetProperty(ref numMatches, Math.Max(1, value)); }
        }

        private int numLevels = 0;
        /// <summary>
        /// 金字塔级数，0 表示 auto
        /// </summary>
        public int NumLevels
        {
            get { return numLevels; }
            set { SetProperty(ref numLevels, value); }
        }

        private string subPixel = "least_squares";
        /// <summary>
        /// 查询精度
        /// </summary>
        public string SubPixel
        {
            get { return subPixel; }
            set { SetProperty(ref subPixel, value); }
        }

        private double maxOverlap = 0.5;
        /// <summary>
        /// 最大重叠
        /// </summary>
        public double MaxOverlap
        {
            get { return Math.Round(maxOverlap, 1); }
            set { SetProperty(ref maxOverlap, value); }
        }

        private double greediness = 0.9;
        /// <summary>
        /// 贪婪度
        /// </summary>
        public double Greediness
        {
            get { return Math.Round(greediness, 1); }
            set { SetProperty(ref greediness, value); }
        }
        #endregion

        #region 偏移检测
        private double originRow = 0;
        /// <summary>
        /// 制作模板时的参考行坐标
        /// </summary>
        public double OriginRow
        {
            get { return originRow; }
            set { SetProperty(ref originRow, value); }
        }

        private double originCol = 0;
        /// <summary>
        /// 制作模板时的参考列坐标
        /// </summary>
        public double OriginCol
        {
            get { return originCol; }
            set { SetProperty(ref originCol, value); }
        }

        private double originAngle = 0;
        /// <summary>
        /// 制作模板时的参考角度（度）
        /// </summary>
        public double OriginAngle
        {
            get { return originAngle; }
            set { SetProperty(ref originAngle, value); }
        }

        private double maxOffsetRow = 99999;
        /// <summary>
        /// 允许的最大行偏移（像素）
        /// </summary>
        public double MaxOffsetRow
        {
            get { return maxOffsetRow; }
            set { SetProperty(ref maxOffsetRow, value); }
        }

        private double maxOffsetCol = 99999;
        /// <summary>
        /// 允许的最大列偏移（像素）
        /// </summary>
        public double MaxOffsetCol
        {
            get { return maxOffsetCol; }
            set { SetProperty(ref maxOffsetCol, value); }
        }

        private double maxOffsetAngle = 360;
        /// <summary>
        /// 允许的最大角度偏移（度），按绝对值判断
        /// </summary>
        public double MaxOffsetAngle
        {
            get { return maxOffsetAngle; }
            set { SetProperty(ref maxOffsetAngle, value); }
        }
        #endregion

        #region 瑕疵检测
        private bool defectDetectMissing = true;
        /// <summary>
        /// 是否检测缺失。默认启用，以兼容没有此开关的旧配置
        /// </summary>
        public bool DefectDetectMissing
        {
            get { return defectDetectMissing; }
            set { SetProperty(ref defectDetectMissing, value); }
        }

        private bool defectDetectExtra = true;
        /// <summary>
        /// 是否检测多出。默认启用，以兼容没有此开关的旧配置
        /// </summary>
        public bool DefectDetectExtra
        {
            get { return defectDetectExtra; }
            set { SetProperty(ref defectDetectExtra, value); }
        }

        private double defectMissingArea = 20;
        /// <summary>
        /// 缺失面积阈值（像素）。模板有、当前没有的块，小于该值忽略
        /// </summary>
        public double DefectMissingArea
        {
            get { return defectMissingArea; }
            set { SetProperty(ref defectMissingArea, value < 0 ? 0 : value); }
        }

        private double defectFatArea = 20;
        /// <summary>
        /// 肥大面积阈值（像素）。当前有、模板没有的块，小于该值忽略
        /// </summary>
        public double DefectFatArea
        {
            get { return defectFatArea; }
            set { SetProperty(ref defectFatArea, value < 0 ? 0 : value); }
        }

        private int defectMeanSize = 15;
        /// <summary>
        /// 提取当前区域的均值窗口
        /// </summary>
        public int DefectMeanSize
        {
            get { return defectMeanSize; }
            set { SetProperty(ref defectMeanSize, Math.Clamp(value, 1, 501)); }
        }

        private double defectOffset = 30;
        /// <summary>
        /// 动态阈值偏差：实际像素与局部均值之间的最小明暗差
        /// </summary>
        public double DefectOffset
        {
            get { return defectOffset; }
            set { SetProperty(ref defectOffset, Math.Clamp(value, 1, 255)); }
        }

        private double defectSearchMargin = 10;
        /// <summary>
        /// 当前区域提取范围：对齐模板的凸包向外扩展的半径（像素）
        /// </summary>
        public double DefectSearchMargin
        {
            get { return defectSearchMargin; }
            set { SetProperty(ref defectSearchMargin, Math.Clamp(value, 0, 500)); }
        }

        private bool defectAutoPatch = true;
        /// <summary>
        /// 根据当前模板区已检出笔画的灰度直方图自动补全宽笔画
        /// </summary>
        public bool DefectAutoPatch
        {
            get { return defectAutoPatch; }
            set { SetProperty(ref defectAutoPatch, value); }
        }

        private double defectPatchRatio = 0.75;
        /// <summary>
        /// 自动补全系数：亮产品用众数乘该值，暗产品用众数除以该值
        /// </summary>
        public double DefectPatchRatio
        {
            get { return defectPatchRatio; }
            set { SetProperty(ref defectPatchRatio, Math.Clamp(value, 0.01, 1)); }
        }

        private string defectPolarity = "dark";
        /// <summary>
        /// 当前字符明暗：dark 暗，light 亮
        /// </summary>
        public string DefectPolarity
        {
            get { return defectPolarity; }
            set { SetProperty(ref defectPolarity, value == "light" ? "light" : "dark"); }
        }

        private int defectPatchGray = 0;
        /// <summary>
        /// 仅兼容旧配置。当前区域使用动态阈值和自动补全，不使用此固定灰度
        /// </summary>
        public int DefectPatchGray
        {
            get { return defectPatchGray; }
            set { SetProperty(ref defectPatchGray, Math.Clamp(value, 0, 254)); }
        }

        private int defectMissingGray = 80;
        /// <summary>
        /// 仅兼容旧配置。当前 Missing 按模板区域减实际区域计算
        /// </summary>
        public int DefectMissingGray
        {
            get { return defectMissingGray; }
            set { SetProperty(ref defectMissingGray, Math.Clamp(value, 0, 255)); }
        }

        private int defectExtraGray = 180;
        /// <summary>
        /// 仅兼容旧配置。当前 Extra 按实际区域减模板区域计算
        /// </summary>
        public int DefectExtraGray
        {
            get { return defectExtraGray; }
            set { SetProperty(ref defectExtraGray, Math.Clamp(value, 0, 255)); }
        }

        private double defectEdge = 2;
        /// <summary>
        /// 相减前的边缘容差（像素），避免轮廓错位被当成瑕疵
        /// </summary>
        public double DefectEdge
        {
            get { return defectEdge; }
            set { SetProperty(ref defectEdge, value < 0 ? 0 : value); }
        }
        #endregion

        #region BN 定位结果输出
        private string bnResultAddress = "";
        /// <summary>BN 模式下本区域结果的 Int16 寄存器地址，使用流程的 Modbus 连接。</summary>
        public string BnResultAddress
        {
            get => bnResultAddress;
            set => SetProperty(ref bnResultAddress, value?.Trim() ?? "");
        }

        private int bnOkValue = 1;
        public int BnOkValue
        {
            get => bnOkValue;
            set => SetProperty(ref bnOkValue, value);
        }

        private int bnNgValue = 2;
        public int BnNgValue
        {
            get => bnNgValue;
            set => SetProperty(ref bnNgValue, value);
        }
        #endregion

        #region 结果输出
        private string outputModbusIp = "";
        public string OutputModbusIp
        {
            get => outputModbusIp;
            set => SetProperty(ref outputModbusIp, value ?? "");
        }

        private int outputModbusPort = 502;
        public int OutputModbusPort
        {
            get => outputModbusPort;
            set => SetProperty(ref outputModbusPort, value <= 0 ? 502 : value);
        }

        private double outputXStandard;
        public double OutputXStandard
        {
            get => outputXStandard;
            set => SetProperty(ref outputXStandard, value);
        }

        private double outputYStandard;
        public double OutputYStandard
        {
            get => outputYStandard;
            set => SetProperty(ref outputYStandard, value);
        }

        private double outputAlphaStandard;
        public double OutputAlphaStandard
        {
            get => outputAlphaStandard;
            set => SetProperty(ref outputAlphaStandard, value);
        }

        private double outputXCoeff = 1;
        public double OutputXCoeff
        {
            get => outputXCoeff;
            set => SetProperty(ref outputXCoeff, value);
        }

        private double outputYCoeff = 1;
        public double OutputYCoeff
        {
            get => outputYCoeff;
            set => SetProperty(ref outputYCoeff, value);
        }

        private double outputAlphaCoeff = 1;
        public double OutputAlphaCoeff
        {
            get => outputAlphaCoeff;
            set => SetProperty(ref outputAlphaCoeff, value);
        }

        private double outputXShift;
        public double OutputXShift
        {
            get => outputXShift;
            set => SetProperty(ref outputXShift, value);
        }

        private double outputYShift;
        public double OutputYShift
        {
            get => outputYShift;
            set => SetProperty(ref outputYShift, value);
        }

        private double outputAlphaShift;
        public double OutputAlphaShift
        {
            get => outputAlphaShift;
            set => SetProperty(ref outputAlphaShift, value);
        }

        private string outputXAddress = "0";
        public string OutputXAddress
        {
            get => outputXAddress;
            set => SetProperty(ref outputXAddress, string.IsNullOrWhiteSpace(value) ? "0" : value.Trim());
        }

        private string outputYAddress = "0";
        public string OutputYAddress
        {
            get => outputYAddress;
            set => SetProperty(ref outputYAddress, string.IsNullOrWhiteSpace(value) ? "0" : value.Trim());
        }

        private string outputAlphaAddress = "0";
        public string OutputAlphaAddress
        {
            get => outputAlphaAddress;
            set => SetProperty(ref outputAlphaAddress, string.IsNullOrWhiteSpace(value) ? "0" : value.Trim());
        }

        private string outputDoneAddress = "0";
        public string OutputDoneAddress
        {
            get => outputDoneAddress;
            set => SetProperty(ref outputDoneAddress, string.IsNullOrWhiteSpace(value) ? "0" : value.Trim());
        }

        private int outputDoneValue = 1;
        /// <summary>
        /// OK 完成信号写入值
        /// </summary>
        public int OutputDoneValue
        {
            get => outputDoneValue;
            set => SetProperty(ref outputDoneValue, value);
        }

        private int outputNgValue = 2;
        /// <summary>
        /// NG 完成信号写入值
        /// </summary>
        public int OutputNgValue
        {
            get => outputNgValue;
            set => SetProperty(ref outputNgValue, value);
        }
        #endregion

        [JsonIgnore]
        public HTuple ModelID = new HTuple();

        [JsonIgnore]
        public HObject TemplateRegion = new HObject();

        [JsonIgnore]
        public HObject TemplateContours = new HObject();

        public void Init(bool throwOnError = false)
        {
            try
            {
                // Some saved projects use companion paths outside the model directory.
                var savedRegionPath = RegionPath;
                var savedImagePath = ImagePath;
                if (!string.IsNullOrWhiteSpace(ModelPath) && File.Exists(ToFullPath(ModelPath)))
                    LoadModel(ToFullPath(ModelPath));
                if (string.IsNullOrWhiteSpace(ImagePath))
                    ImagePath = savedImagePath;
                if (string.IsNullOrWhiteSpace(RegionPath))
                    RegionPath = savedRegionPath;
                if (!TemplateRegion.IsInitialized() && !string.IsNullOrWhiteSpace(RegionPath) && File.Exists(ToFullPath(RegionPath)))
                    ReadRegionUnclipped(ToFullPath(RegionPath));

                if (ModelClass == ModelClass.shape)
                    EnsureContoursLoaded();
            }
            catch (Exception ex)
            {
                if (throwOnError) throw;
                MessageBox.Show("加载模板失败：" + ex.Message);
            }
        }

        public bool LoadModel(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return false;

            ClearModel();
            ClearContours();
            IsOpenContour = false;
            ContourPath = "";
            RegionPath = "";
            ImagePath = "";
            TemplateRegion?.Dispose();
            TemplateRegion = new HObject();
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".ncm")
            {
                ModelClass = ModelClass.ncc;
                HOperatorSet.ReadNccModel(filePath, out ModelID);
            }
            else
            {
                ModelClass = ModelClass.shape;
                HOperatorSet.ReadShapeModel(filePath, out ModelID);
            }

            ModelPath = ToRelativePath(filePath);
            ModelName = Path.GetFileNameWithoutExtension(filePath);

            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir) && !string.IsNullOrWhiteSpace(ModelName))
            {
                var img = Path.Combine(dir, ModelName + ".png");
                if (File.Exists(img))
                    ImagePath = ToRelativePath(img);

                var region = Path.Combine(dir, ModelName + ".hobj");
                if (File.Exists(region))
                {
                    ReadRegionUnclipped(region);
                    RegionPath = ToRelativePath(region);
                }

                var xld = Path.Combine(dir, ModelName + ".xld.hobj");
                if (!File.Exists(xld))
                    xld = Path.Combine(dir, ModelName + ".xld");
                if (ModelClass == ModelClass.shape && File.Exists(xld))
                {
                    ReadContours(xld);
                    IsOpenContour = IsXldValid(TemplateContours);
                    if (IsOpenContour)
                        ContourPath = ToRelativePath(xld);
                }
            }

            return IsModelReady();
        }

        public bool CreateModel(HObject image, HObject region, out string error, bool useXld = false, HObject modelContours = null)
        {
            error = "";
            HObject gray = null;
            HObject reduced = null;
            HObject contours = null;
            HObject sourceContours = null;
            try
            {
                if (image == null || !image.IsInitialized())
                {
                    error = "未加载图片";
                    return false;
                }

                bool hasOpenContours = IsXldValid(modelContours);
                bool hasRegion = region != null && region.IsInitialized();
                if (hasRegion)
                {
                    HOperatorSet.AreaCenter(region, out HTuple area, out _, out _);
                    using (area)
                        hasRegion = area.Length > 0 && area.TupleSum().D > 0;
                }

                if (hasOpenContours)
                    ModelClass = ModelClass.shape;
                else if (!hasRegion)
                {
                    error = "模板区域为空，请先画出区域";
                    return false;
                }

                gray = ExtractMatchImage(image);
                if (hasRegion)
                    HOperatorSet.ReduceDomain(gray, region, out reduced);
                else
                    HOperatorSet.CopyImage(gray, out reduced);
                ClearModel();

                GetAngleTuples(out HTuple start, out HTuple extent, out HTuple step);
                HTuple levels = NumLevels == 0 ? new HTuple("auto") : new HTuple(NumLevels);
                HTuple contrastParam = Contrast <= 0 ? new HTuple("auto") : new HTuple(Contrast);

                if (ModelClass == ModelClass.ncc)
                {
                    string nccMetric = Metric == "use_polarity" ? "use_polarity" : "ignore_global_polarity";
                    HOperatorSet.CreateNccModel(reduced, levels, start, extent, step, nccMetric, out ModelID);
                    IsOpenContour = false;
                    ClearContours();
                }
                else
                {
                    double scaleMin = Math.Min(MinScale, MaxScale);
                    double scaleMax = Math.Max(MinScale, MaxScale);
                    if (scaleMin <= 0) scaleMin = 1;
                    if (scaleMax <= 0) scaleMax = 1;

                    if (useXld || hasOpenContours)
                    {
                        if (hasOpenContours)
                            HOperatorSet.CopyObj(modelContours, out sourceContours, 1, -1);
                        else
                            HOperatorSet.GenContourRegionXld(region, out sourceContours, "border_holes");

                        GetContoursReference(sourceContours, out double centerRow, out double centerCol);
                        HOperatorSet.VectorAngleToRigid(centerRow, centerCol, 0, 0, 0, 0, out HTuple homToOrigin);
                        using (homToOrigin)
                        {
                            HOperatorSet.AffineTransContourXld(sourceContours, out contours, homToOrigin);
                        }
                        HOperatorSet.CreateScaledShapeModelXld(
                            contours,
                            levels,
                            start,
                            extent,
                            step,
                            scaleMin,
                            scaleMax,
                            "auto",
                            "auto",
                            "ignore_local_polarity",
                            contrastParam,
                            out ModelID);
                        IsOpenContour = hasOpenContours;
                    }
                    else
                    {
                        HOperatorSet.CreateScaledShapeModel(
                            reduced,
                            levels,
                            start,
                            extent,
                            step,
                            scaleMin,
                            scaleMax,
                            "auto",
                            "auto",
                            "ignore_local_polarity",
                            contrastParam,
                            "auto",
                            out ModelID);
                        IsOpenContour = false;
                        ClearContours();
                    }

                    if (Metric == "use_polarity")
                    {
                        TrySetShapeModelMetric(gray, start, extent);
                    }
                }

                TemplateRegion.Dispose();
                if (hasOpenContours)
                {
                    HOperatorSet.GenRegionContourXld(sourceContours, out HObject margin, "margin");
                    try
                    {
                        HOperatorSet.DilationCircle(margin, out TemplateRegion, 1.5);
                    }
                    finally
                    {
                        margin.Dispose();
                    }
                    ReplaceContours(sourceContours);
                }
                else
                {
                    HOperatorSet.CopyObj(region, out TemplateRegion, 1, -1);
                    if (!IsOpenContour)
                        ClearContours();
                }

                var findResult = Find(gray);
                if (findResult.IsFound)
                {
                    OriginRow = findResult.Row;
                    OriginCol = findResult.Column;
                    OriginAngle = findResult.Angle;
                }
                else
                {
                    error = "模板已创建，但在当前图中未匹配到，请检查匹配参数后测试";
                }

                return IsModelReady();
            }
            catch (Exception ex)
            {
                error = "创建模板失败：" + ex.Message;
                return false;
            }
            finally
            {
                gray?.Dispose();
                reduced?.Dispose();
                contours?.Dispose();
                sourceContours?.Dispose();
            }
        }

        public bool SaveModel(HObject image, out string error, bool overwriteExisting = false)
        {
            error = "";
            try
            {
                if (!IsModelReady())
                {
                    error = "当前没有可保存的模板";
                    return false;
                }
                if (string.IsNullOrWhiteSpace(ModelName))
                {
                    error = "请输入模板名称";
                    return false;
                }

                var dir = GetModelsDirectory();
                Directory.CreateDirectory(dir);

                string ext = ModelClass == ModelClass.ncc ? ".ncm" : ".shm";
                string fullModel = Path.Combine(dir, ModelName + ext);
                string fullImg = Path.Combine(dir, ModelName + ".png");
                string fullRegion = Path.Combine(dir, ModelName + ".hobj");
                // WriteObject appends .hobj for unrecognized extensions such as .xld.
                // Store the actual filename so saved templates can be reopened reliably.
                string fullContour = Path.Combine(dir, ModelName + ".xld.hobj");

                if (!overwriteExisting && File.Exists(fullModel))
                {
                    var confirm = MessageBox.Show($"已存在文件 {ModelName}{ext}，确定覆盖吗?", "确认",
                        MessageBoxButton.OKCancel, MessageBoxImage.Information);
                    if (confirm != MessageBoxResult.OK)
                    {
                        error = "已取消保存";
                        return false;
                    }
                }

                if (ModelClass == ModelClass.ncc)
                    HOperatorSet.WriteNccModel(ModelID, fullModel);
                else
                    HOperatorSet.WriteShapeModel(ModelID, fullModel);

                if (image != null && image.IsInitialized())
                    HOperatorSet.WriteImage(image, "png", 0, fullImg);
                if (TemplateRegion != null && TemplateRegion.IsInitialized())
                    HOperatorSet.WriteRegion(TemplateRegion, fullRegion);

                if (IsOpenContour && IsXldValid(TemplateContours))
                {
                    HOperatorSet.WriteObject(TemplateContours, fullContour);
                    ContourPath = ToRelativePath(fullContour);
                }
                else
                {
                    if (File.Exists(fullContour))
                        File.Delete(fullContour);
                    string legacyContour = Path.Combine(dir, ModelName + ".xld");
                    if (File.Exists(legacyContour))
                        File.Delete(legacyContour);
                    ContourPath = "";
                }

                ModelPath = ToRelativePath(fullModel);
                ImagePath = File.Exists(fullImg) ? ToRelativePath(fullImg) : "";
                RegionPath = ToRelativePath(fullRegion);
                return true;
            }
            catch (Exception ex)
            {
                error = "保存模板失败：" + ex.Message;
                return false;
            }
        }

        public void EnsureRegionLoaded(bool forceReload = false)
        {
            try
            {
                if (!forceReload && TemplateRegion != null && TemplateRegion.IsInitialized())
                {
                    HOperatorSet.AreaCenter(TemplateRegion, out HTuple area, out _, out _);
                    if (area.Length > 0 && area.TupleSum().D > 0)
                        return;
                }

                var path = ResolveRegionFile();
                if (string.IsNullOrWhiteSpace(path))
                    return;
                ReadRegionUnclipped(path);
            }
            catch
            {
            }
        }

        void ReadRegionUnclipped(string path)
        {
            HTuple previous = new HTuple("true");
            try
            {
                HOperatorSet.GetSystem("clip_region", out previous);
            }
            catch
            {
            }
            try
            {
                HOperatorSet.SetSystem("clip_region", "false");
                TemplateRegion.Dispose();
                HOperatorSet.ReadRegion(out TemplateRegion, path);
                HOperatorSet.CountObj(TemplateRegion, out HTuple count);
                if (count.I > 1)
                {
                    HOperatorSet.Union1(TemplateRegion, out HObject united);
                    TemplateRegion.Dispose();
                    TemplateRegion = united;
                }
            }
            finally
            {
                try
                {
                    HOperatorSet.SetSystem("clip_region", previous);
                }
                catch
                {
                }
            }
        }

        string ResolveRegionFile()
        {
            if (!string.IsNullOrWhiteSpace(RegionPath) && File.Exists(ToFullPath(RegionPath)))
                return ToFullPath(RegionPath);
            if (!string.IsNullOrWhiteSpace(ModelName))
            {
                var hobj = Path.Combine(GetModelsDirectory(), ModelName + ".hobj");
                if (File.Exists(hobj))
                    return hobj;
            }
            return "";
        }

        public void EnsureContoursLoaded(bool forceReload = false)
        {
            try
            {
                if (!forceReload && IsXldValid(TemplateContours))
                    return;

                var path = ResolveContourFile();
                if (string.IsNullOrWhiteSpace(path))
                    return;
                ReadContours(path);
            }
            catch
            {
            }
        }

        void ReadContours(string path)
        {
            HOperatorSet.ReadObject(out HObject loaded, path);
            ReplaceContours(loaded);
            loaded.Dispose();
        }

        void ReplaceContours(HObject contours)
        {
            ClearContours();
            if (IsXldValid(contours))
                HOperatorSet.CopyObj(contours, out TemplateContours, 1, -1);
        }

        void ClearContours()
        {
            try
            {
                TemplateContours?.Dispose();
            }
            catch
            {
            }
            TemplateContours = new HObject();
        }

        string ResolveContourFile()
        {
            if (!string.IsNullOrWhiteSpace(ContourPath) && File.Exists(ToFullPath(ContourPath)))
                return ToFullPath(ContourPath);
            if (!string.IsNullOrWhiteSpace(ContourPath) && File.Exists(ToFullPath(ContourPath) + ".hobj"))
                return ToFullPath(ContourPath) + ".hobj";
            if (!string.IsNullOrWhiteSpace(ModelName))
            {
                var xld = Path.Combine(GetModelsDirectory(), ModelName + ".xld.hobj");
                if (!File.Exists(xld))
                    xld = Path.Combine(GetModelsDirectory(), ModelName + ".xld");
                if (File.Exists(xld))
                    return xld;
            }
            return "";
        }

        public static bool IsXldValid(HObject xld)
        {
            if (xld == null || !xld.IsInitialized())
                return false;
            HOperatorSet.CountObj(xld, out HTuple count);
            using (count)
                return count.I > 0;
        }

        static void GetContoursReference(HObject contours, out double row, out double col)
        {
            row = 0;
            col = 0;
            if (!IsXldValid(contours))
                return;

            HOperatorSet.CountObj(contours, out HTuple count);
            double sumRow = 0;
            double sumCol = 0;
            int points = 0;
            try
            {
                for (int i = 1; i <= count.I; i++)
                {
                    HOperatorSet.SelectObj(contours, out HObject one, i);
                    try
                    {
                        HOperatorSet.GetContourXld(one, out HTuple rows, out HTuple cols);
                        using (rows)
                        using (cols)
                        {
                            for (int k = 0; k < rows.Length; k++)
                            {
                                sumRow += rows[k].D;
                                sumCol += cols[k].D;
                                points++;
                            }
                        }
                    }
                    finally
                    {
                        one.Dispose();
                    }
                }
            }
            finally
            {
                count.Dispose();
            }

            if (points > 0)
            {
                row = sumRow / points;
                col = sumCol / points;
            }
        }

        public void ResetLoadedTemplate()
        {
            ClearModel();
            try
            {
                TemplateRegion.Dispose();
            }
            catch
            {
            }
            TemplateRegion = new HObject();
            ClearContours();
            ModelPath = "";
            ModelName = "";
            ImagePath = "";
            RegionPath = "";
            ContourPath = "";
            IsOpenContour = false;
        }

        public static bool DeleteProjectTemplate(string modelName, out string error)
        {
            error = "";
            if (string.IsNullOrWhiteSpace(modelName))
            {
                error = "模板名称为空";
                return false;
            }

            var dir = GetModelsDirectory();
            if (!Directory.Exists(dir))
            {
                error = "模板目录不存在";
                return false;
            }

            bool deleted = false;
            foreach (var ext in new[] { ".shm", ".ncm", ".mb", ".png", ".hobj", ".xld", ".xld.hobj" })
            {
                var path = Path.Combine(dir, modelName + ext);
                if (!File.Exists(path))
                    continue;
                File.Delete(path);
                deleted = true;
            }
            return deleted;
        }

        public static string GetModelsDirectory()
        {
            var project = string.IsNullOrWhiteSpace(GlobalData.Instance.ProjectSelected)
                ? "Default"
                : GlobalData.Instance.ProjectSelected;
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Config", project, "Models");
        }

        public static List<string> ListProjectTemplateNames()
        {
            var names = new List<string>();
            var dir = GetModelsDirectory();
            if (!Directory.Exists(dir))
                return names;

            foreach (var file in Directory.EnumerateFiles(dir))
            {
                var ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext != ".shm" && ext != ".ncm" && ext != ".mb")
                    continue;
                var name = Path.GetFileNameWithoutExtension(file);
                if (!names.Exists(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
                    names.Add(name);
            }

            names.Sort(StringComparer.CurrentCultureIgnoreCase);
            return names;
        }

        public static string FindModelFile(string modelName)
        {
            if (string.IsNullOrWhiteSpace(modelName))
                return "";

            var dir = GetModelsDirectory();
            foreach (var ext in new[] { ".shm", ".ncm", ".mb" })
            {
                var path = Path.Combine(dir, modelName + ext);
                if (File.Exists(path))
                    return path;
            }
            return "";
        }

        public string GetSavedImageFullPath()
        {
            if (!string.IsNullOrWhiteSpace(ImagePath) && File.Exists(ToFullPath(ImagePath)))
                return ToFullPath(ImagePath);

            if (!string.IsNullOrWhiteSpace(ModelName))
            {
                var png = Path.Combine(GetModelsDirectory(), ModelName + ".png");
                if (File.Exists(png))
                    return png;
            }
            return "";
        }

        public TemplateMatchResult Find(HObject image, int? maximumMatches = null)
        {
            var result = new TemplateMatchResult();
            HObject gray = null;
            try
            {
                if (!IsModelReady())
                {
                    result.Message = "请先制作或加载模板";
                    return result;
                }
                if (image == null || !image.IsInitialized())
                {
                    result.Message = "图像无效";
                    return result;
                }

                gray = ExtractMatchImage(image);
                GetAngleTuples(out HTuple start, out HTuple extent, out _);
                HTuple levels = NumLevels == 0 ? new HTuple(0) : new HTuple(NumLevels);
                int matches = Math.Max(1, maximumMatches ?? NumMatches);
                double searchScore = GetSearchMinScore();

                HTuple row, column, angle, score, scale = new HTuple(1);
                if (ModelClass == ModelClass.ncc)
                {
                    HTuple nccSubPixel = SubPixel == "none" ? new HTuple("false") : new HTuple("true");
                    HOperatorSet.FindNccModel(gray, ModelID, start, extent, searchScore, matches,
                        MaxOverlap, nccSubPixel, levels, out row, out column, out angle, out score);
                }
                else
                {
                    double scaleMin = Math.Min(MinScale, MaxScale);
                    double scaleMax = Math.Max(MinScale, MaxScale);
                    if (scaleMin <= 0) scaleMin = 1;
                    if (scaleMax <= 0) scaleMax = 1;
                    HOperatorSet.FindScaledShapeModel(gray, ModelID, start, extent, scaleMin, scaleMax,
                        searchScore, matches, MaxOverlap, SubPixel, levels, Greediness,
                        out row, out column, out angle, out scale, out score);
                }

                for (int i = 0; i < row.Length; i++)
                {
                    double itemScore = score[i].D;
                    if (itemScore + 1e-6 < MinScore)
                        continue;
                    double itemAngle = RadToDeg(angle[i].D);
                    result.Hits.Add(new TemplateMatchHit
                    {
                        Row = row[i].D,
                        Column = column[i].D,
                        Angle = itemAngle,
                        Scale = scale.Length > i ? scale[i].D : 1,
                        Score = itemScore,
                        OffsetRow = row[i].D - OriginRow,
                        OffsetCol = column[i].D - OriginCol,
                        OffsetAngleDeg = NormalizeOffsetAngle(itemAngle - OriginAngle)
                    });
                }

                if (result.Hits.Count == 0)
                {
                    result.Message = row.Length == 0
                        ? "未匹配到模板"
                        : "未达到最低分数";
                    return result;
                }

                var best = result.Hits[0];
                result.IsFound = true;
                result.Row = best.Row;
                result.Column = best.Column;
                result.Angle = best.Angle;
                result.Scale = best.Scale;
                result.Score = best.Score;
                result.OffsetRow = best.OffsetRow;
                result.OffsetCol = best.OffsetCol;
                result.OffsetAngleDeg = best.OffsetAngleDeg;

                if (IsDefectMode)
                {
                    try
                    {
                        InspectDefects(gray, result);
                    }
                    catch (Exception ex)
                    {
                        result.DisposeDefects();
                        result.IsOk = false;
                        result.DefectChecked = false;
                        result.DefectText = "瑕疵检测失败:" + ex.Message;
                    }
                }
                else
                    result.IsOk = IsWithinOffset(result.OffsetRow, result.OffsetCol, result.OffsetAngleDeg);
                result.Message = TemplateMatchResult.FormatCoordMessage(result.IsOk, result.Score, result.Column, result.Row, result.Angle);
                if (!string.IsNullOrWhiteSpace(result.DefectText))
                    result.Message += "  " + result.DefectText;
                return result;
            }
            catch (Exception ex)
            {
                result.Message = "匹配失败：" + ex.Message;
                return result;
            }
            finally
            {
                gray?.Dispose();
            }
        }

        /// <summary>
        /// 写入值 = (结果 - 标准值) * 系数 + 偏移量，float32
        /// </summary>
        public static float ComputeOutputValue(double result, double standard, double coeff, double shift)
        {
            double value = (result - standard) * coeff + shift;
            if (double.IsNaN(value) || double.IsInfinity(value))
                return 0;
            return (float)value;
        }

        /// <summary>
        /// 模板定位模式下输出结果：先写 X/Y/α（float32），成功后再写 OK；没匹配到、写入失败或异常写 NG。
        /// </summary>
        public string WriteMatchResultToModbus(TemplateMatchResult result, bool error = false)
        {
            if (!IsLocateMode || string.IsNullOrWhiteSpace(OutputModbusIp))
                return "";

            var logs = new List<string>();
            try
            {
                bool found = result != null && result.IsFound;
                bool coordsWritten = true;
                if (found)
                {
                    coordsWritten &= TryWriteFloat(OutputXAddress, ComputeOutputValue(result.Column, OutputXStandard, OutputXCoeff, OutputXShift), "X", logs);
                    coordsWritten &= TryWriteFloat(OutputYAddress, ComputeOutputValue(result.Row, OutputYStandard, OutputYCoeff, OutputYShift), "Y", logs);
                    coordsWritten &= TryWriteFloat(OutputAlphaAddress, ComputeOutputValue(result.Angle, OutputAlphaStandard, OutputAlphaCoeff, OutputAlphaShift), "α", logs);
                }

                if (found && coordsWritten && !error)
                    TryWriteInt16(OutputDoneAddress, ToInt16(OutputDoneValue), "OK", logs);
                else
                    TryWriteInt16(OutputDoneAddress, ToInt16(OutputNgValue), "NG", logs);
            }
            catch (Exception ex)
            {
                logs.Add($"输出异常: {ex.Message}");
                UiLog.Post($"模板匹配输出异常: {ex.Message}");
                TryWriteInt16(OutputDoneAddress, ToInt16(OutputNgValue), "NG", logs);
            }
            return logs.Count == 0 ? "" : string.Join("；", logs);
        }

        static short ToInt16(int value)
        {
            if (value > short.MaxValue)
                return short.MaxValue;
            if (value < short.MinValue)
                return short.MinValue;
            return (short)value;
        }

        bool TryWriteFloat(string address, float value, string name, List<string> logs)
        {
            if (string.IsNullOrWhiteSpace(address))
                return true;
            var write = ModbusTcpPool.WriteFloat32(OutputModbusIp, OutputModbusPort, address.Trim(), value);
            if (write.IsSuccess)
            {
                logs.Add($"{name}:{value}->{address}");
                return true;
            }
            string message = $"{name}写入失败 {address}: {write.Message}";
            logs.Add(message);
            UiLog.Post($"模板匹配 {message}");
            return false;
        }

        bool TryWriteInt16(string address, short value, string name, List<string> logs)
        {
            if (string.IsNullOrWhiteSpace(address))
                return true;
            var write = ModbusTcpPool.WriteInt16(OutputModbusIp, OutputModbusPort, address.Trim(), value);
            if (write.IsSuccess)
            {
                logs.Add($"{name}:{value}->{address}");
                return true;
            }
            string message = $"{name}写入失败 {address}: {write.Message}";
            logs.Add(message);
            UiLog.Post($"模板匹配 {message}");
            return false;
        }

        /// <summary>
        /// 轮廓匹配对齐模板，局部动态阈值加自动补全提取实际产品区域。
        /// 缺失 = 模板区域减实际区域；肥大 = 实际区域减模板区域。
        /// </summary>
        void InspectDefects(HObject gray, TemplateMatchResult result)
        {
            result.DisposeDefects();
            foreach (var hit in result.Hits)
            {
                hit.MissingArea = 0;
                hit.FatArea = 0;
            }
            if (!DefectDetectMissing && !DefectDetectExtra)
            {
                result.DefectChecked = true;
                result.IsOk = true;
                result.DefectText = FormatDefectText(0, 0);
                return;
            }

            EnsureRegionLoaded();
            if (!HasTemplateRegion())
            {
                result.IsOk = false;
                result.DefectChecked = false;
                result.DefectText = "无模板区域";
                return;
            }

            double edge = Math.Max(0, DefectEdge);
            foreach (var hit in result.Hits)
                InspectHit(gray, hit, edge);

            double missing = 0;
            double fat = 0;
            foreach (var hit in result.Hits)
            {
                missing += hit.MissingArea;
                fat += hit.FatArea;
            }
            result.DefectChecked = true;
            result.IsOk = missing <= 0 && fat <= 0;
            result.DefectText = FormatDefectText(missing, fat);
        }

        string FormatDefectText(double missing, double extra)
            => $"Missing:{(DefectDetectMissing ? missing.ToString("F0") : "关闭")} Extra:{(DefectDetectExtra ? extra.ToString("F0") : "关闭")}";

        void InspectHit(HObject gray, TemplateMatchHit hit, double edge)
        {
            HObject aligned = null;
            try
            {
                HOperatorSet.CopyObj(TemplateRegion, out HObject copy, 1, -1);
                aligned = TransformOverlayToMatch(copy, false, hit.Row, hit.Column, DegToRad(hit.Angle), hit.Scale);
                TemplateDefectInspection.Inspect(gray, aligned, DefectPolarity,
                    DefectMeanSize, DefectOffset, DefectSearchMargin, DefectAutoPatch, DefectPatchRatio,
                    edge, DefectMissingArea, DefectFatArea, out HObject missing, out HObject extra,
                    DefectDetectMissing, DefectDetectExtra);
                hit.MissingRegion = missing;
                hit.FatRegion = extra;
                hit.MissingArea = RegionArea(hit.MissingRegion);
                hit.FatArea = RegionArea(hit.FatRegion);
            }
            finally
            {
                aligned?.Dispose();
            }
        }

        bool HasTemplateRegion()
        {
            if (TemplateRegion == null || !TemplateRegion.IsInitialized())
                return false;
            return RegionArea(TemplateRegion) > 0;
        }

        static double RegionArea(HObject region)
        {
            if (region == null || !region.IsInitialized())
                return 0;
            HOperatorSet.AreaCenter(region, out HTuple area, out _, out _);
            if (area == null || area.Length == 0)
                return 0;
            return area.TupleSum().D;
        }

        public void Display(TemplateMatchResult result, MyHSmartWindowControlWPF window, int offsetRow = 0, int offsetCol = 0,
            Func<double, double, string> formatCoordinates = null)
        {
            if (window?.HalconWindow == null || result == null || !result.IsFound)
                return;

            try
            {
                var hits = result.Hits != null && result.Hits.Count > 0
                    ? result.Hits
                    : new List<TemplateMatchHit>
                    {
                        new TemplateMatchHit
                        {
                            Row = result.Row,
                            Column = result.Column,
                            Angle = result.Angle,
                            Scale = result.Scale,
                            Score = result.Score,
                            OffsetRow = result.OffsetRow,
                            OffsetCol = result.OffsetCol,
                            OffsetAngleDeg = result.OffsetAngleDeg
                        }
                    };

                window.HalconWindow.SetDraw("margin");
                window.HalconWindow.SetLineWidth(2);

                foreach (var hit in hits)
                {
                    bool hitOk = IsDefectMode
                        ? result.DefectChecked && (!DefectDetectMissing || hit.MissingArea <= 0)
                            && (!DefectDetectExtra || hit.FatArea <= 0)
                        : IsWithinOffset(hit.OffsetRow, hit.OffsetCol, hit.OffsetAngleDeg);
                    string color = hitOk ? "green" : "red";
                    double r = hit.Row + offsetRow;
                    double c = hit.Column + offsetCol;

                    if (IsDefectMode)
                    {
                        window.HalconWindow.SetDraw("margin");
                        window.HalconWindow.SetLineWidth(2);
                        if (DefectDetectMissing && hit.MissingRegion != null && hit.MissingRegion.IsInitialized() && hit.MissingArea > 0)
                        {
                            window.HalconWindow.SetColor("blue");
                            window.HalconWindow.DispObj(hit.MissingRegion);
                        }
                        if (DefectDetectExtra && hit.FatRegion != null && hit.FatRegion.IsInitialized() && hit.FatArea > 0)
                        {
                            window.HalconWindow.SetColor("orange");
                            window.HalconWindow.DispObj(hit.FatRegion);
                        }
                    }

                    HObject overlay = null;
                    try
                    {
                        if (ModelClass == ModelClass.shape && IsModelReady())
                        {
                            HOperatorSet.GetShapeModelContours(out overlay, ModelID, 1);
                            overlay = TransformOverlayToMatch(overlay, isXld: true, hit.Row, hit.Column, DegToRad(hit.Angle), hit.Scale);
                            overlay = TranslateOverlay(overlay, isXld: true, offsetRow, offsetCol);
                        }
                        else if (TemplateRegion != null && TemplateRegion.IsInitialized())
                        {
                            HOperatorSet.CopyObj(TemplateRegion, out overlay, 1, -1);
                            overlay = TransformOverlayToMatch(overlay, isXld: false, r, c, DegToRad(hit.Angle), hit.Scale);
                        }
                        if (overlay != null && overlay.IsInitialized())
                        {
                            window.HalconWindow.SetColor(color);
                            window.HalconWindow.SetDraw("margin");
                            window.HalconWindow.DispObj(overlay);
                        }
                    }
                    finally
                    {
                        overlay?.Dispose();
                    }

                    HOperatorSet.GenCrossContourXld(out HObject cross, r, c, 60, 0);
                    window.HalconWindow.SetColor("cyan");
                    window.HalconWindow.DispObj(cross);
                    cross.Dispose();

                    string coord = (formatCoordinates?.Invoke(r, c) ?? $"X:{c:F1}  Y:{r:F1}")
                        + $"  A:{hit.Angle:F2}°  S:{hit.Score:F3}";
                    if (IsDefectMode && result.DefectChecked)
                        coord += "  " + FormatDefectText(hit.MissingArea, hit.FatArea);
                    window.HalconWindow.SetFont("Arial-16");
                    window.HalconWindow.DispText(
                        coord,
                        "image", r + 8, c + 8,
                        new HTuple("#FFFFFF"),
                        new HTuple("box_color", "shadow"),
                        new HTuple(hitOk ? "#00C800" : "#FF0000", "false"));
                }
                window.HalconWindow.SetLineWidth(1);
            }
            catch
            {
            }
        }

        bool IsWithinOffset(double offsetRow, double offsetCol, double offsetAngleDeg)
        {
            return Math.Abs(offsetRow) <= MaxOffsetRow
                && Math.Abs(offsetCol) <= MaxOffsetCol
                && Math.Abs(offsetAngleDeg) <= MaxOffsetAngle;
        }

        public void ClearModel()
        {
            try
            {
                if (IsModelReady())
                {
                    if (ModelClass == ModelClass.ncc)
                        HOperatorSet.ClearNccModel(ModelID);
                    else
                        HOperatorSet.ClearShapeModel(ModelID);
                }
            }
            catch
            {
            }
            ModelID = new HTuple();
        }

        /// <summary>
        /// 形状模板轮廓用 Halcon 标准矩阵：vector_angle_to_rigid + hom_mat2d_scale。
        /// 涂抹区域从制作时的参考位姿变到当前匹配位姿。
        /// </summary>
        HObject TransformOverlayToMatch(HObject overlay, bool isXld, double destRow, double destCol, double angle, double scale)
        {
            if (overlay == null || !overlay.IsInitialized())
                return overlay;

            double refRow = 0;
            double refCol = 0;
            double refAngle = 0;
            if (!isXld)
            {
                if (Math.Abs(OriginRow) > 1e-6 || Math.Abs(OriginCol) > 1e-6)
                {
                    refRow = OriginRow;
                    refCol = OriginCol;
                    refAngle = DegToRad(OriginAngle);
                }
                else
                {
                    HOperatorSet.AreaCenter(overlay, out _, out HTuple rr, out HTuple cc);
                    if (rr.Length > 0)
                    {
                        refRow = rr.D;
                        refCol = cc.D;
                    }
                }
            }

            HOperatorSet.VectorAngleToRigid(refRow, refCol, refAngle, destRow, destCol, angle, out HTuple hom);
            if (scale > 0 && Math.Abs(scale - 1.0) > 1e-6)
            {
                // find_scaled_shape_model 官方示例：Px=Row, Py=Column，输出必须用新的 HTuple
                HOperatorSet.HomMat2dScale(hom, scale, scale, destRow, destCol, out HTuple homScale);
                hom = homScale;
            }

            if (isXld)
            {
                HOperatorSet.AffineTransContourXld(overlay, out HObject trans, hom);
                overlay.Dispose();
                return trans;
            }

            HOperatorSet.AffineTransRegion(overlay, out HObject transRegion, hom, "nearest_neighbor");
            overlay.Dispose();
            return transRegion;
        }

        static HObject TranslateOverlay(HObject overlay, bool isXld, int offsetRow, int offsetCol)
        {
            if (overlay == null || !overlay.IsInitialized() || (offsetRow == 0 && offsetCol == 0))
                return overlay;

            HOperatorSet.VectorAngleToRigid(0, 0, 0, offsetRow, offsetCol, 0, out HTuple hom);
            if (isXld)
            {
                HOperatorSet.AffineTransContourXld(overlay, out HObject trans, hom);
                overlay.Dispose();
                return trans;
            }

            HOperatorSet.MoveRegion(overlay, out HObject moved, offsetRow, offsetCol);
            overlay.Dispose();
            return moved;
        }

        bool IsModelReady()
        {
            return ModelID != null && ModelID.Length > 0;
        }

        /// <summary>
        /// Halcon 在金字塔粗层用 MinScore 剪枝，粗层分数通常低于最终分数，
        /// 因此搜索用更低阈值，再用用户设定的最低分过滤结果。
        /// </summary>
        double GetSearchMinScore()
        {
            double user = MinScore;
            if (double.IsNaN(user) || user < 0) user = 0;
            if (user > 1) user = 1;
            return Math.Min(user, 0.05);
        }

        void TrySetShapeModelMetric(HObject gray, HTuple start, HTuple extent)
        {
            try
            {
                double scaleMin = Math.Min(MinScale, MaxScale);
                double scaleMax = Math.Max(MinScale, MaxScale);
                HOperatorSet.FindScaledShapeModel(gray, ModelID, start, extent, scaleMin, scaleMax,
                    GetSearchMinScore(), 1, MaxOverlap, SubPixel, NumLevels, Greediness,
                    out HTuple row, out HTuple column, out HTuple angle, out _, out _);
                if (row.Length == 0)
                    return;
                HOperatorSet.VectorAngleToRigid(0, 0, 0, row[0], column[0], angle[0], out HTuple hom);
                HOperatorSet.SetShapeModelMetric(gray, ModelID, hom, "use_polarity");
            }
            catch
            {
            }
        }

        void GetAngleTuples(out HTuple start, out HTuple extent, out HTuple step)
        {
            double range = AngleEnd - AngleStart;
            if (range < 0) range += 360;
            HOperatorSet.TupleRad(AngleStart, out start);
            HOperatorSet.TupleRad(range, out extent);
            if (AngleStep == 0)
                step = "auto";
            else
                HOperatorSet.TupleRad(AngleStep, out step);
        }

        public HObject ExtractMatchImage(HObject image)
        {
            return ExtractMatchImage(image, MatchChannel);
        }

        public static HObject ExtractMatchImage(HObject image, MatchChannel channel)
        {
            if (image == null || !image.IsInitialized())
            {
                HOperatorSet.GenEmptyObj(out HObject empty);
                return empty;
            }

            HOperatorSet.CountChannels(image, out HTuple channels);
            int n = channels.I;
            if (n <= 1)
            {
                HOperatorSet.CopyImage(image, out HObject copy);
                return copy;
            }

            if (channel == MatchChannel.Gray)
            {
                HOperatorSet.Rgb1ToGray(image, out HObject gray);
                return gray;
            }

            HObject r = null, g = null, b = null;
            HObject h = null, s = null, v = null;
            try
            {
                if (n == 3)
                {
                    HOperatorSet.Decompose3(image, out r, out g, out b);
                }
                else
                {
                    HOperatorSet.AccessChannel(image, out r, 1);
                    HOperatorSet.AccessChannel(image, out g, 2);
                    HOperatorSet.AccessChannel(image, out b, 3);
                }

                if (channel == MatchChannel.R)
                {
                    var keep = r;
                    r = null;
                    return keep;
                }
                if (channel == MatchChannel.G)
                {
                    var keep = g;
                    g = null;
                    return keep;
                }
                if (channel == MatchChannel.B)
                {
                    var keep = b;
                    b = null;
                    return keep;
                }

                HOperatorSet.TransFromRgb(r, g, b, out h, out s, out v, "hsv");
                if (channel == MatchChannel.H)
                {
                    var keep = h;
                    h = null;
                    return keep;
                }
                if (channel == MatchChannel.S)
                {
                    var keep = s;
                    s = null;
                    return keep;
                }

                var keepV = v;
                v = null;
                return keepV;
            }
            catch
            {
                HOperatorSet.Rgb1ToGray(image, out HObject fallback);
                return fallback;
            }
            finally
            {
                r?.Dispose();
                g?.Dispose();
                b?.Dispose();
                h?.Dispose();
                s?.Dispose();
                v?.Dispose();
            }
        }

        static double RadToDeg(double rad) => rad * 180.0 / Math.PI;

        static double DegToRad(double deg) => deg * Math.PI / 180.0;

        double NormalizeOffsetAngle(double angle)
        {
            angle = NormalizeAngleDeg(angle);
            if (AngleCalcMode == "90内")
            {
                while (angle > 90) angle -= 180;
                while (angle < -90) angle += 180;
            }
            return angle;
        }

        static double NormalizeAngleDeg(double angle)
        {
            while (angle > 180) angle -= 360;
            while (angle < -180) angle += 360;
            return angle;
        }

        public static string ToFullPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return path;
            return Path.GetFullPath(path, AppDomain.CurrentDomain.BaseDirectory);
        }

        public static string ToRelativePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return path;
            var full = Path.GetFullPath(path);
            var baseDir = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
            if (full.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase))
                return Path.GetRelativePath(baseDir, full);
            return full;
        }
    }

    /// <summary>
    /// 模板匹配模板类型
    /// </summary>
    public enum ModelClass
    {
        shape,//轮廓模型
        ncc,//灰度模板
    }

    /// <summary>
    /// 模板匹配使用的图像通道
    /// </summary>
    public enum MatchChannel
    {
        Gray,
        R,
        G,
        B,
        H,
        S,
        V
    }
}
