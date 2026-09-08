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

        [JsonIgnore]
        public HObject TemplateImage { get; set; }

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
        public (bool, HObject) RunImageDiff(HObject image0, HObject image1)
        {
            HOperatorSet.GenEmptyObj(out HObject empty);
            HObject gray0 = null, gray1 = null;
            HObject mean0 = null, mean1 = null;
            HObject imageSub0 = null, imageSub1 = null, imageSub = null;
            HObject region = null, regionClosing = null, regionOpening = null;
            HObject connectedRegions = null;
            HObject aligned1 = null;
            try
            {
                if (image0 == null || !image0.IsInitialized() || image1 == null || !image1.IsInitialized())
                    return (false, empty);

                HOperatorSet.GetImageSize(image0, out HTuple width0, out HTuple height0);
                HOperatorSet.GetImageSize(image1, out HTuple width1, out HTuple height1);
                HObject src1 = image1;
                if (width0.I != width1.I || height0.I != height1.I)
                {
                    if (width0.I <= 0 || height0.I <= 0)
                        return (false, empty);
                    HOperatorSet.ZoomImageSize(image1, out aligned1, width0, height0, "bilinear");
                    src1 = aligned1;
                }

                HOperatorSet.CountChannels(image0, out HTuple ch0);
                HOperatorSet.CountChannels(src1, out HTuple ch1);
                if (ch0.I == 1)
                    HOperatorSet.CopyImage(image0, out gray0);
                else
                    HOperatorSet.Rgb1ToGray(image0, out gray0);
                if (ch1.I == 1)
                    HOperatorSet.CopyImage(src1, out gray1);
                else
                    HOperatorSet.Rgb1ToGray(src1, out gray1);

                HOperatorSet.MeanImage(gray0, out mean0, 361, 361);
                HOperatorSet.MeanImage(gray1, out mean1, 361, 361);
                HOperatorSet.SubImage(gray0, mean0, out imageSub0, 1, 128);
                HOperatorSet.SubImage(gray1, mean1, out imageSub1, 1, 128);

                double minGray = GrayDiff > 128 ? GrayDiff : 128 + Math.Max(1, GrayDiff);
                const double maxGray = 255;

                if (DefectPolarityIndex == 0)
                    HOperatorSet.SubImage(imageSub0, imageSub1, out imageSub, 1, 128);
                else if (DefectPolarityIndex == 1)
                    HOperatorSet.SubImage(imageSub1, imageSub0, out imageSub, 1, 128);
                else
                    HOperatorSet.AbsDiffImage(imageSub0, imageSub1, out imageSub, 1);

                if (DefectPolarityIndex == 2)
                    HOperatorSet.Threshold(imageSub, out region, Math.Max(1, GrayDiff > 128 ? GrayDiff - 128 : GrayDiff), 255);
                else
                    HOperatorSet.Threshold(imageSub, out region, minGray, maxGray);

                HOperatorSet.ClosingCircle(region, out regionClosing, 2);
                double openR = NoiceRadius > 0 ? NoiceRadius : 10;
                HOperatorSet.OpeningCircle(regionClosing, out regionOpening, openR);
                HOperatorSet.Connection(regionOpening, out connectedRegions);

                HOperatorSet.CountObj(connectedRegions, out HTuple connectedNum);
                if (connectedNum.I == 0)
                    return (true, empty);

                double minArea = DefectArea > 0 ? DefectArea : 1;
                HOperatorSet.SelectShape(connectedRegions, out HObject selectedRegions, "area", "and", minArea, 9999999);
                HOperatorSet.CountObj(selectedRegions, out HTuple number);
                empty.Dispose();
                bool ok = number.Length == 0 || number.I == 0;
                return (ok, selectedRegions);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
                return (false, empty);
            }
            finally
            {
                gray0?.Dispose();
                gray1?.Dispose();
                mean0?.Dispose();
                mean1?.Dispose();
                imageSub0?.Dispose();
                imageSub1?.Dispose();
                imageSub?.Dispose();
                region?.Dispose();
                regionClosing?.Dispose();
                regionOpening?.Dispose();
                connectedRegions?.Dispose();
                aligned1?.Dispose();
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
            if (TemplateImage != null && TemplateImage.IsInitialized())
                TemplateImage.Dispose();
            TemplateImage = null;
        }
    }
}
