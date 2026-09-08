using HalconDotNet;
using MyVision.Models;
using MyVision.Models.Structures;
using MyVision.ViewModels;
using Prism.Regions;
using Prism.Services.Dialogs;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace MyVision.RegionConfigViewModel
{
    public class LabelInfoViewModel: BaseDialogViewModel
    {
        private ObservableCollection<LabelInfo> labelInfoList = new ObservableCollection<LabelInfo>();
        /// <summary>
        /// 标签信息
        /// </summary>
        public ObservableCollection<LabelInfo> LabelInfoList
        {
            get { return labelInfoList; }
            set { SetProperty(ref labelInfoList, value); }
        }

        public LabelInfoViewModel()
        {
            Title = "瑕疵参数";
        }

        public override void OnDialogClosed()
        {
            try
            {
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
                LabelInfoList = parameters.GetValue<ObservableCollection<LabelInfo>>("LabelInfoList");
            }
            catch (Exception ex)
            {
                MessageBox.Show("打开窗口时发生错误: " + ex.Message);
            }
        }
    }
}
