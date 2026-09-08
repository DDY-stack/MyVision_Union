using HalconDotNet;
using MyVision.Models;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using Prism.Regions;
using Prism.Services.Dialogs;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows;

namespace MyVision.RegionConfigViewModel
{
    class PersonalizationViewModel: BaseDialogViewModel
    {
        private RegionInfo regionInfo = new RegionInfo();
        public RegionInfo RegionInfo
        {
            get { return regionInfo; }
            set { SetProperty(ref regionInfo, value); }
        }

        private string pointNum = "0";
        public string PointNum
        {
            get { return pointNum; }
            set { SetProperty(ref pointNum, value); }
        }

        private string pointArea = "0";
        public string PointArea
        {
            get { return pointArea; }
            set { SetProperty(ref pointArea, value); }
        }

        public PersonalizationViewModel()
        {
            Title = "个性化配置";
        }

        public override void OnDialogClosed()
        {
            try
            {
                RegionInfo.PersonalizedConfig.CYsteel.PointNums = PointNum.Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries)
                                            .Select(item => int.Parse(item.Trim()))
                                            .ToList();
                RegionInfo.PersonalizedConfig.CYsteel.PointAreas = PointArea.Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries)
                                            .Select(item => int.Parse(item.Trim()))
                                            .ToList();
                GlobalData.Instance.Save();
            }
            catch (Exception ex)
            {
                MessageBox.Show("关闭窗口时发生错误: " + ex.Message);
            }
        }
        public override void OnDialogOpened(IDialogParameters parameters)
        {
            try
            {
                RegionInfo = parameters.GetValue<RegionInfo>("RegionInfo");
                PointNum = string.Join("，", RegionInfo.PersonalizedConfig.CYsteel.PointNums);
                PointArea = string.Join("，", RegionInfo.PersonalizedConfig.CYsteel.PointAreas);
            }
            catch (Exception ex)
            {
                MessageBox.Show("打开窗口时发生错误: " + ex.Message);
            }
        }
    }
}
