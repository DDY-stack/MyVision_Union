using HalconDotNet;
using MyVision.Views;
using Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;


namespace MyVision.Models.Structures
{
    public class HalconWindowInfo:BindableBase
    {
        #region 界面参数
        private MyHSmartWindowControlWPF _windowControlWPF;
        [JsonIgnore]
        public MyHSmartWindowControlWPF WindowControlWPF
        {
            get => _windowControlWPF;
            set
            {
                if (_windowControlWPF != null)
                {
                    _windowControlWPF.HMouseMove -= HSmart_HMouseMove; // 先减掉，防止重复
                }
                _windowControlWPF = value;
                WindowControlWPF.HMouseMove += HSmart_HMouseMove;
            }
        }
        [JsonIgnore]
        public List<HDrawingObject> DrawingObjList = new List<HDrawingObject>();//窗口的drawingobject的集合
        public List<HDrawingObject> DrawingObjReduceList = new List<HDrawingObject>();//窗口的drawingobject的集合
        List<bool> IsReduce = new List<bool>();

        [JsonIgnore]
        public HObject MyImage = new HObject();
        public HTuple MyImageWidth = new HTuple();
        [JsonIgnore]
        public HTuple MyImageHeight = new HTuple();


        //鼠标当前位置
        [JsonIgnore]
        public double mouseCurRow = 0;
        [JsonIgnore]
        public double mouseCurCol = 0;
        //记录位置
        [JsonIgnore]
        public double FixRow = 0;
        [JsonIgnore]
        public double FixCol = 0;
        //显示位置
        private string showRow = "";
        [JsonIgnore]
        public string ShowRow
        {
            get { return showRow; }
            set { SetProperty(ref showRow, value); }
        }
        private string showCol = "";
        [JsonIgnore]
        public string ShowCol
        {
            get { return showCol; }
            set { SetProperty(ref showCol, value); }
        }
        private int showR = 0;
        [JsonIgnore]
        public int ShowR
        {
            get { return showR; }
            set { SetProperty(ref showR, value); }
        }
        private int showG = 0;
        [JsonIgnore]
        public int ShowG
        {
            get { return showG; }
            set { SetProperty(ref showG, value); }
        }
        private int showB = 0;
        [JsonIgnore]
        public int ShowB
        {
            get { return showB; }
            set { SetProperty(ref showB, value); }
        }

        #endregion





        private void HSmart_HMouseMove(object sender, HSmartWindowControlWPF.HMouseEventArgsWPF e)
        {
            mouseCurCol = e.Column;
            mouseCurRow = e.Row;

            ShowRow = mouseCurRow.ToString("F0");
            ShowCol = mouseCurCol.ToString("F0");
            if (MyImage.IsInitialized() && MyImage != null && mouseCurCol >= 0 && mouseCurRow >= 0 && mouseCurCol <= MyImageWidth && mouseCurRow <= MyImageHeight)
            {
                HOperatorSet.CountChannels(MyImage, out HTuple channelNum);
                if ((int)channelNum == 3)
                {
                    HOperatorSet.AccessChannel(MyImage, out HObject redChannel, 1);
                    HOperatorSet.AccessChannel(MyImage, out HObject greenChannel, 2);
                    HOperatorSet.AccessChannel(MyImage, out HObject blueChannel, 3);

                    HOperatorSet.GetGrayval(redChannel, mouseCurRow, mouseCurCol, out HTuple grayValRed);
                    HOperatorSet.GetGrayval(greenChannel, mouseCurRow, mouseCurCol, out HTuple grayValGreen);
                    HOperatorSet.GetGrayval(blueChannel, mouseCurRow, mouseCurCol, out HTuple grayValBlue);

                    ShowR = grayValRed;
                    ShowG = grayValGreen;
                    ShowB = grayValBlue;
                }
                else
                {
                    HOperatorSet.GetGrayval(MyImage, mouseCurRow, mouseCurCol, out HTuple grayVal);
                    ShowR = ShowG = ShowB = grayVal;
                }
            }
        }
    }
}
