using HslCommunication;
using HslCommunication.Core;
using HslCommunication.ModBus;
using System;
using System.Collections.Generic;

namespace MyVision.Models
{
    /// <summary>
    /// 共享 Modbus TCP 连接，触发读取和结果写入走同一条链路。
    /// </summary>
    public static class ModbusTcpPool
    {
        sealed class ClientSlot
        {
            public ModbusTcpNet Client { get; }
            public object Gate { get; } = new();
            public ClientSlot(ModbusTcpNet client) => Client = client;
        }

        static readonly object mapLock = new();
        static readonly Dictionary<string, ClientSlot> clients = new(StringComparer.OrdinalIgnoreCase);

        static string Key(string ip, int port) => $"{ip}:{port}";

        static bool TryGet(string ip, int port, out ClientSlot slot, out string error)
        {
            slot = null;
            error = null;
            if (string.IsNullOrWhiteSpace(ip))
            {
                error = "IP为空";
                return false;
            }
            if (port <= 0)
                port = 502;
            ip = ip.Trim();
            string key = Key(ip, port);
            lock (mapLock)
            {
                if (clients.TryGetValue(key, out slot))
                    return true;

                var client = new ModbusTcpNet(ip, port)
                {
                    DataFormat = DataFormat.CDAB
                };
                var connect = client.ConnectServer();
                if (!connect.IsSuccess)
                {
                    try { client.ConnectClose(); } catch { }
                    error = connect.Message;
                    return false;
                }
                slot = new ClientSlot(client);
                clients[key] = slot;
                return true;
            }
        }

        public static OperateResult<short> ReadInt16(string ip, int port, string address)
        {
            if (string.IsNullOrWhiteSpace(address))
                return new OperateResult<short>("地址为空");
            if (!TryGet(ip, port, out var slot, out string error))
                return new OperateResult<short>(error ?? "连接失败");
            lock (slot.Gate)
                return slot.Client.ReadInt16(address);
        }

        public static OperateResult WriteInt16(string ip, int port, string address, short value)
        {
            if (string.IsNullOrWhiteSpace(address))
                return new OperateResult("地址为空");
            if (!TryGet(ip, port, out var slot, out string error))
                return new OperateResult(error ?? "连接失败");
            lock (slot.Gate)
            {
                slot.Client.DataFormat = DataFormat.CDAB;
                return slot.Client.Write(address, value);
            }
        }

        /// <summary>
        /// 写入 float32（CDAB），占用连续 2 个寄存器。
        /// </summary>
        public static OperateResult WriteFloat32(string ip, int port, string address, float value)
        {
            if (string.IsNullOrWhiteSpace(address))
                return new OperateResult("地址为空");
            if (!TryGet(ip, port, out var slot, out string error))
                return new OperateResult(error ?? "连接失败");
            lock (slot.Gate)
            {
                slot.Client.DataFormat = DataFormat.CDAB;
                return slot.Client.Write(address, value);
            }
        }

        public static void Drop(string ip, int port)
        {
            if (string.IsNullOrWhiteSpace(ip))
                return;
            if (port <= 0)
                port = 502;
            string key = Key(ip.Trim(), port);
            lock (mapLock)
            {
                if (!clients.Remove(key, out var slot))
                    return;
                try { slot.Client.ConnectClose(); } catch { }
            }
        }

        public static void CloseAll()
        {
            lock (mapLock)
            {
                foreach (var slot in clients.Values)
                {
                    try { slot.Client.ConnectClose(); } catch { }
                }
                clients.Clear();
            }
        }
    }
}
