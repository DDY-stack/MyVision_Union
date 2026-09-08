using Models.Structures;
using MyVision.Models;
using MyVision.Models.Structures;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Regions;
using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;

namespace MyVision.RegionConfigViewModel
{
    public class HDevProcedureModeViewModel:BindableBase, INavigationAware
    {
        private RegionInfo regionInfo = new RegionInfo();
        public RegionInfo RegionInfo
        {
            get { return regionInfo; }
            set { SetProperty(ref regionInfo, value); }
        }

        public DelegateCommand ProcedureChangedCmd {  get; set; }

        public HDevProcedureModeViewModel()
        {
            ProcedureChangedCmd = new DelegateCommand(() =>
            {
                try
                {
                    RegionInfo.HdevProcedureInfo.HdevProcedureParamInfos.Clear();
                    RegionInfo.HdevProcedureInfo.procedure?.Dispose();
                    RegionInfo.HdevProcedureInfo.procedure = new(GlobalData.Instance.proInfo.HDevProgramInfo.Program, 
                    GlobalData.Instance.proInfo.HDevProgramInfo.ProcedureNames[RegionInfo.HdevProcedureInfo.ProcedureIndex]);
                    var paramNum = RegionInfo.HdevProcedureInfo.procedure.GetInputCtrlParamCount();
                    for (int i = 1; i <= paramNum; i++)
                    {
                        HdevProcedureParamInfo param = new();
                        param.ParamName = RegionInfo.HdevProcedureInfo.procedure.GetInputCtrlParamName(i);
                        RegionInfo.HdevProcedureInfo.HdevProcedureParamInfos.Add(param);
                    }
                }
                catch(Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            });
        }

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            try
            {
                RegionInfo = navigationContext.Parameters.GetValue<RegionInfo>("RegionInfo");
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        public bool IsNavigationTarget(NavigationContext navigationContext) => true;
        public void OnNavigatedFrom(NavigationContext navigationContext) { }
    }
}
