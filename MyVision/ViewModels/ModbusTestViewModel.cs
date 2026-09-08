using HslCommunication.ModBus;
using Prism.Commands;
using Prism.Mvvm;
using Prism.Services.Dialogs;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace MyVision.ViewModels
{
    public class ModbusTestViewModel : BaseDialogViewModel
    {
        private string state = "开始监听";
        public string State
        {
            get => state;
            set => SetProperty(ref state, value);
        }

        private string ipAddress = "127.0.0.1";
        public string IPAddress
        {
            get => ipAddress;
            set => SetProperty(ref ipAddress, value);
        }

        private int ipPort = 502;
        public int IPPort
        {
            get => ipPort;
            set => SetProperty(ref ipPort, value);
        }

        private bool isEditing = true;
        public bool IsEditing
        {
            get => isEditing;
            set => SetProperty(ref isEditing, value);
        }

        private ObservableCollection<PlaceInfo> placeInfos = new();
        public ObservableCollection<PlaceInfo> PlaceInfos
        {
            get => placeInfos;
            set => SetProperty(ref placeInfos, value);
        }

        public string[] DataTypeOptions { get; } =
        {
            "Bool", "Int16", "UInt16", "Int32", "UInt32", "Float", "Double"
        };

        public string[] ByteOrderOptions { get; } =
        {
            "ABCD", "CDAB", "BADC", "DCBA"
        };

        CancellationTokenSource? cts;
        ModbusTcpNet? modbusClient;
        readonly object clientLock = new();

        public DelegateCommand SSCmd { get; }
        public DelegateCommand AddPlaceCmd { get; }
        public DelegateCommand<PlaceInfo> WriteCmd { get; }
        public DelegateCommand<PlaceInfo> DelatePlaceCmd { get; }

        public ModbusTestViewModel()
        {
            Title = "Modbus测试";
            SSCmd = new DelegateCommand(StartOrStop);
            AddPlaceCmd = new DelegateCommand(AddPlace);
            WriteCmd = new DelegateCommand<PlaceInfo>(WritePlace);
            DelatePlaceCmd = new DelegateCommand<PlaceInfo>(info =>
            {
                if (info != null)
                    PlaceInfos.Remove(info);
            });
        }

        public override void OnDialogOpened(IDialogParameters parameters)
        {
            if (State == "开始监听")
                StartListen();
        }

        public override void OnDialogClosed()
        {
            StopListen();
            base.OnDialogClosed();
        }

        void AddPlace()
        {
            int next = 0;
            if (PlaceInfos.Count > 0)
            {
                var last = PlaceInfos[^1];
                if (int.TryParse(last.Place, out int addr))
                    next = addr + last.RegisterCount;
            }

            PlaceInfos.Add(new PlaceInfo { Place = next.ToString() });
        }

        void StartOrStop()
        {
            try
            {
                if (State == "开始监听")
                    StartListen();
                else
                    StopListen();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }

        void StartListen()
        {
            if (State == "停止监听")
                return;

            cts = new CancellationTokenSource();
            IsEditing = false;
            State = "停止监听";

            Task.Run(async () =>
            {
                while (!cts.Token.IsCancellationRequested)
                {
                    try
                    {
                        EnsureClient();
                        foreach (var info in PlaceInfos.ToList())
                            ReadPlace(info);
                        await Task.Delay(50, cts.Token);
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception e)
                    {
                        lock (clientLock)
                        {
                            try { modbusClient?.ConnectClose(); } catch { }
                            modbusClient = null;
                        }
                        Application.Current.Dispatcher.Invoke(() => MessageBox.Show(e.Message));
                        try { await Task.Delay(1000, cts.Token); } catch { }
                    }
                }
            }, cts.Token);
        }

        void StopListen()
        {
            cts?.Cancel();
            lock (clientLock)
            {
                try { modbusClient?.ConnectClose(); } catch { }
                modbusClient = null;
            }
            State = "开始监听";
            IsEditing = true;
        }

        void EnsureClient()
        {
            lock (clientLock)
            {
                if (modbusClient != null)
                    return;

                modbusClient = new ModbusTcpNet(IPAddress, IPPort);
                if (!modbusClient.ConnectServer().IsSuccess)
                {
                    modbusClient.ConnectClose();
                    modbusClient = null;
                    throw new Exception("PLC连接失败，请检查地址是否正确");
                }
            }
        }

        void ApplyByteOrder(ModbusTcpNet client, PlaceInfo info)
        {
            if (!info.NeedsByteOrder)
                return;

            client.DataFormat = info.ByteOrderIndex switch
            {
                1 => HslCommunication.Core.DataFormat.CDAB,
                2 => HslCommunication.Core.DataFormat.BADC,
                3 => HslCommunication.Core.DataFormat.DCBA,
                _ => HslCommunication.Core.DataFormat.ABCD,
            };
        }

        void ReadPlace(PlaceInfo info)
        {
            ModbusTcpNet? client;
            lock (clientLock) client = modbusClient;
            if (client == null) return;

            ApplyByteOrder(client, info);
            switch (info.DataTypeIndex)
            {
                case 0:
                    info.Value = client.ReadBool(info.Place).Content ? 1 : 0;
                    break;
                case 1:
                    info.Value = client.ReadInt16(info.Place).Content;
                    break;
                case 2:
                    info.Value = client.ReadUInt16(info.Place).Content;
                    break;
                case 3:
                    info.Value = client.ReadInt32(info.Place).Content;
                    break;
                case 4:
                    info.Value = client.ReadUInt32(info.Place).Content;
                    break;
                case 5:
                    info.Value = client.ReadFloat(info.Place).Content;
                    break;
                case 6:
                    info.Value = client.ReadDouble(info.Place).Content;
                    break;
            }
        }

        void WritePlace(PlaceInfo info)
        {
            if (info == null) return;
            try
            {
                var client = new ModbusTcpNet(IPAddress, IPPort);
                if (!client.ConnectServer().IsSuccess)
                {
                    MessageBox.Show("PLC连接失败，请检查地址是否正确");
                    client.ConnectClose();
                    return;
                }

                ApplyByteOrder(client, info);
                switch (info.DataTypeIndex)
                {
                    case 0:
                        client.Write(info.Place, info.WriteValue != 0);
                        break;
                    case 1:
                        client.Write(info.Place, (short)info.WriteValue);
                        break;
                    case 2:
                        client.Write(info.Place, (ushort)info.WriteValue);
                        break;
                    case 3:
                        client.Write(info.Place, (int)info.WriteValue);
                        break;
                    case 4:
                        client.Write(info.Place, (uint)info.WriteValue);
                        break;
                    case 5:
                        client.Write(info.Place, (float)info.WriteValue);
                        break;
                    case 6:
                        client.Write(info.Place, info.WriteValue);
                        break;
                }
                info.WriteValue = 0;
                client.ConnectClose();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
            }
        }
    }

    public class PlaceInfo : BindableBase
    {
        private string place = "0";
        public string Place
        {
            get => place;
            set => SetProperty(ref place, value);
        }

        private double _value;
        public double Value
        {
            get => _value;
            set => SetProperty(ref _value, value);
        }

        private int dataTypeIndex = 1;
        /// <summary>0 Bool, 1 Int16, 2 UInt16, 3 Int32, 4 UInt32, 5 Float, 6 Double</summary>
        public int DataTypeIndex
        {
            get => dataTypeIndex;
            set
            {
                if (SetProperty(ref dataTypeIndex, value))
                {
                    RaisePropertyChanged(nameof(RegisterCount));
                    RaisePropertyChanged(nameof(NeedsByteOrder));
                }
            }
        }

        private int byteOrderIndex;
        /// <summary>0 ABCD, 1 CDAB, 2 BADC, 3 DCBA</summary>
        public int ByteOrderIndex
        {
            get => byteOrderIndex;
            set => SetProperty(ref byteOrderIndex, value);
        }

        private double writeValue;
        public double WriteValue
        {
            get => writeValue;
            set => SetProperty(ref writeValue, value);
        }

        public bool NeedsByteOrder => DataTypeIndex >= 3;

        public int RegisterCount => DataTypeIndex switch
        {
            0 or 1 or 2 => 1,
            3 or 4 or 5 => 2,
            6 => 4,
            _ => 1,
        };
    }
}
