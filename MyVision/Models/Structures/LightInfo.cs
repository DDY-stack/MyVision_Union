using Prism.Mvvm;
using RJCP.IO.Ports;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace MyVision.Models.Structures
{
    public class LightInfo:BindableBase
    {
        #region 光源参数
        private bool _IsLight = false;
        /// <summary>
        /// 是否开启光源
        /// </summary>
        public bool IsLight
        {
            get { return _IsLight; }
            set { SetProperty(ref _IsLight, value); }
        }

        private string _lightPort = "";
        /// <summary>
        /// 串口
        /// </summary>
        public string LightPort
        {
            get { return _lightPort; }
            set { SetProperty(ref _lightPort, value); }
        }

        private string _baud = "19200";
        /// <summary>
        /// 波特率
        /// </summary>
        public string Baud
        {
            get { return _baud; }
            set { SetProperty(ref _baud, value); }
        }

        private int _data = 8;
        /// <summary>
        /// 数据位
        /// </summary>
        public int Data
        {
            get { return _data; }
            set { SetProperty(ref _data, value); }
        }

        private string _parity = "None";
        /// <summary>
        /// 奇偶位
        /// </summary>
        public string Parity
        {
            get { return _parity; }
            set { SetProperty(ref _parity, value); }
        }

        private string _stopBits = "One";
        /// <summary>
        /// 停止位
        /// </summary>
        public string StopBits
        {
            get { return _stopBits; }
            set { SetProperty(ref _stopBits, value); }
        }

        private int _typeIndex = 0;
        /// <summary>
        /// 灯板类型 0：4路灯光
        /// </summary>
        public int TypeIndex
        {
            get { return _typeIndex; }
            set { SetProperty(ref _typeIndex, value); }
        }

        private int _brightness1 = 0;
        /// <summary>
        /// 通道一值
        /// </summary>
        public int Brightness1
        {
            get { return _brightness1; }
            set { SetProperty(ref _brightness1, value); }
        }

        private int _brightness2 = 0;
        /// <summary>
        /// 通道二值
        /// </summary>
        public int Brightness2
        {
            get { return _brightness2; }
            set { SetProperty(ref _brightness2, value); }
        }

        private int _brightness3 = 0;
        /// <summary>
        /// 通道三值
        /// </summary>
        public int Brightness3
        {
            get { return _brightness3; }
            set { SetProperty(ref _brightness3, value); }
        }

        private int _brightness4 = 0;
        /// <summary>
        /// 通道四值
        /// </summary>
        public int Brightness4
        {
            get { return _brightness4; }
            set { SetProperty(ref _brightness4, value); }
        }

        #endregion

        private ObservableCollection<string> lightPorts = new();
        /// <summary>
        /// 串口列表
        /// </summary>
        [JsonIgnore]
        public ObservableCollection<string> LightPorts
        {
            get { return lightPorts; }
            set { SetProperty(ref lightPorts, value); }
        }

        SerialPortStream SerialPortStream = new SerialPortStream();


        public LightInfo()
        {

        }
        public void init()
        {
            try
            {
                var PortNames = SerialPortStream.GetPortNames();
                LightPorts.AddRange(PortNames);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"获取串口列表失败: {ex.Message}");
            }
        }
        public void Send()
        {
            try
            {
                Enum.TryParse(Parity, true, out Parity ParityStr);
                Enum.TryParse(StopBits, true, out StopBits StopBitsStr);
                var sp = new SerialPortStream(LightPort, int.Parse(Baud), Data, ParityStr, StopBitsStr);
                List<byte> bytes = new List<byte>();
                if (TypeIndex == 0)
                {
                    byte[] data = { 0x42, (byte)Brightness1, (byte)Brightness2, (byte)Brightness3, (byte)Brightness4, 0x45, 0x2A };
                    bytes.AddRange(data);
                }
                else if (TypeIndex == 1)
                {
                    byte[] data = { 0x53, (byte)Brightness1, (byte)Brightness2, (byte)Brightness3, (byte)Brightness4 };
                    bytes.AddRange(new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
                    bytes.Add(0x43);
                    bytes.Add(0x23);
                }
                sp.Open();
                sp.Write(bytes.ToArray(), 0, bytes.Count);
                var n = sp.BytesToRead;
                byte[] buf = new byte[n];
                sp.Read(buf, 0, n);
                sp.Close();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"发送数据失败: {ex.Message}");
            }
        }
    }
}
