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
    }

    public class TemplateMatchResult
    {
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
        public List<TemplateMatchHit> Hits { get; set; } = new List<TemplateMatchHit>();
    }

    public class TemplateMatchingInfo : BindableBase
    {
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

        private bool isPresenceMode = true;
        /// <summary>
        /// 有无检测
        /// </summary>
        public bool IsPresenceMode
        {
            get { return isPresenceMode; }
            set
            {
                if (SetProperty(ref isPresenceMode, value) && value)
                    IsOffsetMode = false;
            }
        }

        private bool isOffsetMode = false;
        /// <summary>
        /// 偏移检测
        /// </summary>
        public bool IsOffsetMode
        {
            get { return isOffsetMode; }
            set
            {
                if (SetProperty(ref isOffsetMode, value) && value)
                    IsPresenceMode = false;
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
            set { SetProperty(ref numMatches, value); }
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

        [JsonIgnore]
        public HTuple ModelID = new HTuple();

        [JsonIgnore]
        public HObject TemplateRegion = new HObject();

        public void Init()
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(ModelPath) && File.Exists(ToFullPath(ModelPath)))
                    LoadModel(ToFullPath(ModelPath));

                if (!string.IsNullOrWhiteSpace(RegionPath) && File.Exists(ToFullPath(RegionPath)))
                {
                    TemplateRegion.Dispose();
                    HOperatorSet.ReadRegion(out TemplateRegion, ToFullPath(RegionPath));
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("加载模板失败：" + ex.Message);
            }
        }

        public bool LoadModel(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return false;

            ClearModel();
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
                    TemplateRegion.Dispose();
                    HOperatorSet.ReadRegion(out TemplateRegion, region);
                    RegionPath = ToRelativePath(region);
                }
            }

            return IsModelReady();
        }

        public bool CreateModel(HObject image, HObject region, out string error, bool useXld = false)
        {
            error = "";
            HObject gray = null;
            HObject reduced = null;
            HObject contours = null;
            try
            {
                if (image == null || !image.IsInitialized())
                {
                    error = "未加载图片";
                    return false;
                }
                if (region == null || !region.IsInitialized())
                {
                    error = "模板区域无效";
                    return false;
                }

                HOperatorSet.AreaCenter(region, out HTuple area, out _, out _);
                if (area.Length == 0 || area.D <= 0)
                {
                    error = "模板区域为空，请先画出区域";
                    return false;
                }

                gray = ExtractMatchImage(image);
                HOperatorSet.ReduceDomain(gray, region, out reduced);
                ClearModel();

                GetAngleTuples(out HTuple start, out HTuple extent, out HTuple step);
                HTuple levels = NumLevels == 0 ? new HTuple("auto") : new HTuple(NumLevels);
                HTuple contrastParam = Contrast <= 0 ? new HTuple("auto") : new HTuple(Contrast);

                if (ModelClass == ModelClass.ncc)
                {
                    string nccMetric = Metric == "use_polarity" ? "use_polarity" : "ignore_global_polarity";
                    HOperatorSet.CreateNccModel(reduced, levels, start, extent, step, nccMetric, out ModelID);
                }
                else
                {
                    double scaleMin = Math.Min(MinScale, MaxScale);
                    double scaleMax = Math.Max(MinScale, MaxScale);
                    if (scaleMin <= 0) scaleMin = 1;
                    if (scaleMax <= 0) scaleMax = 1;

                    if (useXld)
                    {
                        HOperatorSet.GenContourRegionXld(region, out contours, "border_holes");
                        HOperatorSet.AreaCenter(region, out _, out HTuple centerRow, out HTuple centerCol);
                        HOperatorSet.VectorAngleToRigid(centerRow, centerCol, 0, 0, 0, 0, out HTuple homToOrigin);
                        HOperatorSet.AffineTransContourXld(contours, out HObject contoursAtOrigin, homToOrigin);
                        contours.Dispose();
                        contours = contoursAtOrigin;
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
                    }

                    if (Metric == "use_polarity")
                    {
                        TrySetShapeModelMetric(gray, start, extent);
                    }
                }

                TemplateRegion.Dispose();
                HOperatorSet.CopyObj(region, out TemplateRegion, 1, -1);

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

        public void EnsureRegionLoaded()
        {
            try
            {
                if (TemplateRegion != null && TemplateRegion.IsInitialized())
                {
                    HOperatorSet.AreaCenter(TemplateRegion, out HTuple area, out _, out _);
                    if (area.Length > 0 && area.D > 0)
                        return;
                }

                if (string.IsNullOrWhiteSpace(RegionPath) || !File.Exists(ToFullPath(RegionPath)))
                    return;

                TemplateRegion.Dispose();
                HOperatorSet.ReadRegion(out TemplateRegion, ToFullPath(RegionPath));
            }
            catch
            {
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
            ModelPath = "";
            ModelName = "";
            ImagePath = "";
            RegionPath = "";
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
            foreach (var ext in new[] { ".shm", ".ncm", ".mb", ".png", ".hobj" })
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

        public TemplateMatchResult Find(HObject image)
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
                int matches = Math.Max(1, NumMatches);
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

                if (IsOffsetMode)
                {
                    result.IsOk = Math.Abs(result.OffsetRow) <= MaxOffsetRow
                               && Math.Abs(result.OffsetCol) <= MaxOffsetCol
                               && Math.Abs(result.OffsetAngleDeg) <= MaxOffsetAngle;
                    result.Message = result.IsOk
                        ? $"OK  分数:{result.Score:F3}  偏移 ΔR:{result.OffsetRow:F2} ΔC:{result.OffsetCol:F2} ΔA:{result.OffsetAngleDeg:F2}°"
                        : $"NG  分数:{result.Score:F3}  偏移超限 ΔR:{result.OffsetRow:F2} ΔC:{result.OffsetCol:F2} ΔA:{result.OffsetAngleDeg:F2}°";
                }
                else
                {
                    result.IsOk = true;
                    result.Message = $"OK  分数:{result.Score:F3}  偏移 ΔR:{result.OffsetRow:F1} ΔC:{result.OffsetCol:F1} ΔA:{result.OffsetAngleDeg:F1}°";
                }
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

        public void Display(TemplateMatchResult result, MyHSmartWindowControlWPF window, int offsetRow = 0, int offsetCol = 0)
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

                string color = result.IsOk ? "green" : "red";
                window.HalconWindow.SetColor(color);
                window.HalconWindow.SetDraw("margin");
                window.HalconWindow.SetLineWidth(2);

                foreach (var hit in hits)
                {
                    double r = hit.Row + offsetRow;
                    double c = hit.Column + offsetCol;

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

                    string coord = $"ΔR:{hit.OffsetRow:F1}  ΔC:{hit.OffsetCol:F1}  ΔA:{hit.OffsetAngleDeg:F1}°  S:{hit.Score:F3}";
                    window.HalconWindow.SetFont("Arial-16");
                    window.HalconWindow.DispText(
                        coord,
                        "image", r + 8, c + 8,
                        new HTuple("#FFFFFF"),
                        new HTuple("box_color", "shadow"),
                        new HTuple("#00C8FF", "false"));
                }

                window.HalconWindow.SetFont("Arial-16");
                window.HalconWindow.DispText(
                    result.Message,
                    "window", 10f, 10,
                    new HTuple("#FFFFFF"),
                    new HTuple("box_color", "shadow"),
                    new HTuple(result.IsOk ? "#00FF00" : "#FF0000", "false"));
                window.HalconWindow.SetLineWidth(1);
            }
            catch
            {
            }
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
