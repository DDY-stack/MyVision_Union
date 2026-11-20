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

        private int modeIndex;
        /// <summary>0 常亮；1 拍照前亮、拍照后灭。</summary>
        public int ModeIndex { get => modeIndex; set => SetProperty(ref modeIndex, value); }

        private int settleMilliseconds = 50;
        public int SettleMilliseconds { get => settleMilliseconds; set => SetProperty(ref settleMilliseconds, value); }

        public void init()
        {
            LightPorts.Clear();
            using var serial = new SerialPortStream();
            foreach (var port in serial.GetPortNames()) LightPorts.Add(port);
        }

        public void Validate()
        {
            if (string.IsNullOrWhiteSpace(LightPort)) throw new ArgumentException("请选择光源串口。");
            if (!int.TryParse(Baud, out int baud) || baud <= 0) throw new ArgumentException("波特率无效。");
            if (Data < 5 || Data > 8) throw new ArgumentException("数据位必须为 5～8。");
            if (!Enum.TryParse<RJCP.IO.Ports.Parity>(Parity, true, out var parity) || !Enum.IsDefined(parity))
                throw new ArgumentException("校验位无效。");
            if (!Enum.TryParse<RJCP.IO.Ports.StopBits>(StopBits, true, out var stop) || !Enum.IsDefined(stop))
                throw new ArgumentException("停止位无效。");
            if (TypeIndex < 0 || TypeIndex > 1 || ModeIndex < 0 || ModeIndex > 1) throw new ArgumentException("灯板类型或工作模式无效。");
            if (new[] { Brightness1, Brightness2, Brightness3, Brightness4 }.Any(v => v < 0 || v > 255))
                throw new ArgumentException("亮度必须为 0～255。");
            if (SettleMilliseconds < 0 || SettleMilliseconds > 10000) throw new ArgumentException("亮灯等待时间必须为 0～10000 毫秒。");
        }

        public byte[] BuildCommand(bool on)
        {
            var bytes = new byte[TypeIndex == 1 ? 43 : 7];
            bytes[0] = TypeIndex == 1 ? (byte)0x53 : (byte)0x42;
            if (on)
            {
                bytes[1] = checked((byte)Brightness1);
                bytes[2] = checked((byte)Brightness2);
                bytes[3] = checked((byte)Brightness3);
                bytes[4] = checked((byte)Brightness4);
            }
            bytes[^2] = TypeIndex == 1 ? (byte)0x43 : (byte)0x45;
            bytes[^1] = TypeIndex == 1 ? (byte)0x23 : (byte)0x2A;
            return bytes;
        }

        public void Send() => Send(true);
        public void Send(bool on)
        {
            Validate();
            using var port = new SerialPortStream(LightPort, int.Parse(Baud), Data,
                Enum.Parse<RJCP.IO.Ports.Parity>(Parity, true), Enum.Parse<RJCP.IO.Ports.StopBits>(StopBits, true));
            port.WriteTimeout = 1000;
            port.Open();
            byte[] command = BuildCommand(on);
            port.Write(command, 0, command.Length);
            port.Flush();
        }

        public LightInfo Copy() => new LightInfo
        {
            IsLight = IsLight, LightPort = LightPort, Baud = Baud, Data = Data, Parity = Parity,
            StopBits = StopBits, TypeIndex = TypeIndex, ModeIndex = ModeIndex,
            Brightness1 = Brightness1, Brightness2 = Brightness2, Brightness3 = Brightness3,
            Brightness4 = Brightness4, SettleMilliseconds = SettleMilliseconds
        };
    }
}
