using HalconDotNet;
using MyVision.Models;
using MyVision.Models.Structures;
using MyVision.Views;
using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json.Serialization;

namespace Models.Structures
{
    public class HdevProcedureInfo:BindableBase
    {
        private int procedureIndex = -1;
        /// <summary>
        /// 函数索引
        /// </summary
        public int ProcedureIndex
        {
            get { return procedureIndex; }
            set { SetProperty(ref procedureIndex, value); }
        }

        private ObservableCollection<HdevProcedureParamInfo> hdevProcedureParamInfos = new ObservableCollection<HdevProcedureParamInfo>();
        /// <summary>
        /// 函数参数集合
        /// </summary>
        public ObservableCollection<HdevProcedureParamInfo> HdevProcedureParamInfos
        {
            get { return hdevProcedureParamInfos; }
            set { SetProperty(ref hdevProcedureParamInfos, value); }
        }

        [JsonIgnore]
        public HDevProcedure procedure;
        
        public (bool,HObject,HObject,HObject) RunHDevProcedure(HObject Image)
        {
            try
            {
                if (procedure == null)
                {
                    procedure = new HDevProcedure();
                }
                if (!procedure.IsLoaded())
                {
                    procedure.Dispose();
                    procedure = new(GlobalData.Instance.proInfo.HDevProgramInfo.Program, GlobalData.Instance.proInfo.HDevProgramInfo.ProcedureNames[ProcedureIndex]);
                }
                HDevProcedureCall _call = new(procedure);
                _call.SetInputIconicParamObject("Image", Image);
                for (int i = 0;i< HdevProcedureParamInfos.Count; i++)
                {
                    _call.SetInputCtrlParamTuple(HdevProcedureParamInfos[i].ParamName, HdevProcedureParamInfos[i].ParamValue);
                }
                _call.Execute();

                bool Result = _call.GetOutputCtrlParamTuple("Result") == 0 ?  false :  true;
                var GreenRegion = _call.GetOutputIconicParamObject("GreenRegion");
                var RedRegion = _call.GetOutputIconicParamObject("RedRegion");
                var BlueRegion = _call.GetOutputIconicParamObject("BlueRegion");
                _call.Dispose();
                return (Result, GreenRegion, RedRegion, BlueRegion);
            }
            catch (Exception ex)
            {
                return (false,new HObject(), new HObject(), new HObject());
            }
        }

        public void DisplayHDevProcedureResult(HObject green, HObject red, HObject blue,MyHSmartWindowControlWPF window)
        {
            HOperatorSet.SetColor(window.HalconWindow, "green");
            HOperatorSet.DispObj(green, window.HalconWindow);
            HOperatorSet.SetColor(window.HalconWindow, "red");
            HOperatorSet.DispObj(red, window.HalconWindow);
            HOperatorSet.SetColor(window.HalconWindow, "blue");
            HOperatorSet.DispObj(blue, window.HalconWindow);
        }
    }

    public class HdevProcedureParamInfo:BindableBase
    {
        private string paramName = "";
        /// <summary>
        /// 参数名称
        /// </summary
        public string ParamName
        {
            get { return paramName; }
            set { SetProperty(ref paramName, value); }
        }

        private double paramValue = 0;
        /// <summary>
        /// 参数值
        /// </summary
        public double ParamValue
        {
            get { return paramValue; }
            set { SetProperty(ref paramValue, value); }
        }
    }
}
