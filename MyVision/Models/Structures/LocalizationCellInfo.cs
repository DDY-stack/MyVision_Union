using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MyVision.Models.Structures
{
    public class LocalizationCellInfo:BindableBase
    {
        private string cellName = "";
        /// <summary>
        /// cell名称（唯一标识符）
        /// </summary>
        public string CellName
        {
            get { return cellName; }
            set { SetProperty(ref cellName, value); }
        }

        private bool isRun = true;
        /// <summary>
        /// 是否运行
        /// </summary>
        public bool IsRun
        {
            get { return isRun; }
            set { SetProperty(ref isRun, value); }
        }

        private CameraInfo _CameraInfo = new CameraInfo();
        /// <summary>
        /// 相机相关参数
        /// </summary>
        public CameraInfo CameraInfo
        {
            get { return _CameraInfo; }
            set { SetProperty(ref _CameraInfo, value); }
        }

        private LightInfo _LightInfo = new LightInfo();
        /// <summary>
        /// 光源相关参数
        /// </summary>
        public LightInfo LightInfo
        {
            get { return _LightInfo; }
            set { SetProperty(ref _LightInfo, value); }
        }

        private HalconWindowInfo _HalconWindowInfo = new HalconWindowInfo();
        /// <summary>
        /// 光源相关参数
        /// </summary>
        public HalconWindowInfo HalconWindowInfo
        {
            get { return _HalconWindowInfo; }
            set { SetProperty(ref _HalconWindowInfo, value); }
        }

        public LocalizationCellInfo() { }
        public LocalizationCellInfo(string name)
        {
            this.CellName = name;
        }
    }
}
