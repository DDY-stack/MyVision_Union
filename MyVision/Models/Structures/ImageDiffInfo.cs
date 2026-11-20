using HalconDotNet;
using MyVision.Models;
using MyVision.Views;
using Prism.Mvvm;
using System;
using System.IO;
using System.Text.Json.Serialization;
using System.Windows;

namespace MyVision.Models.Structures
{
    public class ImageDiffInfo : BindableBase
    {
        // 每个差分区域独立持有，避免不同 ROI 之间互相覆盖模板缓存。
        private readonly ShapeTemplateInspection.TemplateCache templateCache = new();

        private int inspectionMode;
        /// <summary>0 原灰度差分；1 原差分 + 黑框单独处理。</summary>
        public int InspectionMode
        {
            get => inspectionMode;
            set
            {
                if (SetProperty(ref inspectionMode, value))
                    ClearCache();
            }
        }

        public ShapeInspectionSettings ShapeSettings { get; set; } = new();

        private int defectPolarityIndex = 2;
        /// <summary>
        /// 瑕疵明暗 0：暗 1：明亮 2：两者都检
        /// </summary>
        public int DefectPolarityIndex
        {
            get { return defectPolarityIndex; }
            set { SetProperty(ref defectPolarityIndex, value); }
        }

        private int grayDiff = 150;
        /// <summary>
        /// 灰度差值。大于 128 时按 HALCON 阈值使用；否则作为相对 128 的偏移。
        /// </summary>
        public int GrayDiff
        {
            get { return grayDiff; }
            set { SetProperty(ref grayDiff, value); }
        }

        private double defectArea = 500;
        /// <summary>
        /// 瑕疵面积阈值
        /// </summary>
        public double DefectArea
        {
            get { return defectArea; }
            set { SetProperty(ref defectArea, value); }
        }

        private double noiceRadius = 10;
        /// <summary>
        /// 开运算半径，用于去噪
        /// </summary>
        public double NoiceRadius
        {
            get { return noiceRadius; }
            set { SetProperty(ref noiceRadius, value); }
        }

        private string templateRelPath = "";
        /// <summary>
        /// 相对项目配置目录的模板路径，如 ImageDiff\窗口1_0_a.jpg
        /// </summary>
        public string TemplateRelPath
        {
            get { return templateRelPath; }
            set { SetProperty(ref templateRelPath, value); }
        }

        private HObject templateImage;
        [JsonIgnore]
        public HObject TemplateImage
        {
            get => templateImage;
            set
            {
                if (ReferenceEquals(templateImage, value)) return;
                ClearCache();
                templateImage = value;
            }
        }

        /// <summary>模板重载、区域删除或项目切换时及时释放缓存中的原生图像。</summary>
        public void ClearCache() => templateCache.Clear();

        public void Init(ProcessInfo processInfo = null)
        {
            if (string.IsNullOrWhiteSpace(TemplateRelPath))
                return;
            string full = ResolveTemplatePath();
            if (!File.Exists(full))
                return;
            DisposeTemplate();
            HOperatorSet.ReadImage(out HObject img, full);
            TemplateImage = img;
            if (processInfo != null && processInfo.IsPosition)
            {
                processInfo.Position(ref img);
                TemplateImage = img;
            }
        }

        public string ResolveTemplatePath()
        {
            if (string.IsNullOrWhiteSpace(TemplateRelPath))
                return "";
            if (Path.IsPathRooted(TemplateRelPath) && File.Exists(TemplateRelPath))
                return TemplateRelPath;
            string project = GlobalData.Instance.ProjectSelected ?? "";
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Config", project, TemplateRelPath);
        }

        public bool CopyAndLoadTemplate(string sourcePath, string cellName, int regionIndex, ProcessInfo processInfo)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                    return false;
                string project = GlobalData.Instance.ProjectSelected ?? "";
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Config", project, "ImageDiff");
                Directory.CreateDirectory(dir);
                string destName = $"{cellName}_{regionIndex}_{Path.GetFileName(sourcePath)}";
                string dest = Path.Combine(dir, destName);
                File.Copy(sourcePath, dest, true);
                TemplateRelPath = Path.Combine("ImageDiff", destName);
                Init(processInfo);
                return TemplateImage != null && TemplateImage.IsInitialized();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 图像差分。image0 为模板裁剪图，image1 为待检裁剪图。
        /// 返回 (OK, 瑕疵区域)，瑕疵区域坐标相对裁剪图。
        /// </summary>
        public (bool, HObject) RunImageDiff(HObject image0, HObject image1,
            HObject templateSource = null, int rowOffset = 0, int columnOffset = 0)
        {
            HOperatorSet.GenEmptyObj(out HObject empty);
            try
            {
                if (image0 == null || !image0.IsInitialized() || image1 == null || !image1.IsInitialized())
                    return (false, empty);
                ShapeInspectionSettings settings = InspectionMode == 1
                    ? ShapeSettings ??= new ShapeInspectionSettings() : null;
                // 每帧生成的裁剪图不是稳定标识；由调用方传入模板原图和裁剪偏移。
                // 一次性调用未提供原图时不缓存，避免不同模板小图错误复用。
                HObject defects = templateSource == null
                    ? ShapeTemplateInspection.Run(image0, image1,
                        DefectPolarityIndex, GrayDiff, DefectArea, NoiceRadius, settings)
                    : templateCache.Run(image0, image1,
                        DefectPolarityIndex, GrayDiff, DefectArea, NoiceRadius, settings,
                        templateSource, rowOffset, columnOffset);
                HOperatorSet.CountObj(defects, out HTuple count);
                empty.Dispose();
                return (count.I == 0, defects);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
                return (false, empty);
            }
        }
        public void DisplayImageDiffResult(HObject red, MyHSmartWindowControlWPF window)
        {
            if (window?.HalconWindow == null || red == null || !red.IsInitialized())
                return;
            HOperatorSet.CountObj(red, out HTuple number);
            if (number.Length == 0 || number.I == 0)
                return;
            HOperatorSet.SetColor(window.HalconWindow, "red");
            HOperatorSet.SetDraw(window.HalconWindow, "margin");
            HOperatorSet.DispObj(red, window.HalconWindow);
        }

        void DisposeTemplate()
        {
            ClearCache();
            if (TemplateImage != null && TemplateImage.IsInitialized())
                TemplateImage.Dispose();
            TemplateImage = null;
        }
    }
}
