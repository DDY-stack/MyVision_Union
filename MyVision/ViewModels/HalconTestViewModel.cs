using MyVision.Models.Structures;
using Prism.Commands;
using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;

namespace MyVision.ViewModels
{
    public class HalconTestViewModel:BindableBase
    {
        #region 脚本参数声明
        private string positionScriptPath = "";
        /// <summary>
        /// 图像脚本路径
        /// </summary
        public string PositionScriptPath
        {
            get { return positionScriptPath; }
            set { SetProperty(ref positionScriptPath, value); }
        }

        private ObservableCollection<string> procedureNames = new ObservableCollection<string>();
        /// <summary>
        /// 脚本中函数名称集合
        /// </summary>
        public ObservableCollection<string> ProcedureNames
        {
            get { return procedureNames; }
            set { SetProperty(ref procedureNames, value); }
        }
        #endregion
        #region 其他参数声明
        private HalconWindowInfo halconWindowInfo = new HalconWindowInfo();
        public HalconWindowInfo HalconWindowInfo
        {
            get { return halconWindowInfo; }
            set { SetProperty(ref halconWindowInfo, value); }
        }
        #endregion
        #region Cmd声明
        public DelegateCommand SelectScriptCmd { get; set; }
        #endregion

        public HalconTestViewModel()
        {
            SelectScriptCmd=new DelegateCommand(SelectScript);
        }
        public void SelectScript()
        {

        }
    }

    class HdevProcedure
    {
        public string Name { get; set; }
        public string Description { get; set; }
    }
}
