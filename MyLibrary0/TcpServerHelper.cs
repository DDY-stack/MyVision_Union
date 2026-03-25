using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace MyLibrary0
{
    public class TcpServerHelper
    {
        #region 私有字段
        private TcpListener _tcpListener;
        private bool _isRunning;
        private readonly object _clientLock = new object();
        private readonly List<TcpClient> _connectedClients = new List<TcpClient>();
        private CancellationTokenSource _cancellationTokenSource;
        #endregion

        #region 公共属性
        /// <summary>
        /// 监听的IP地址
        /// </summary>
        public IPAddress IpAddress { get; }

        /// <summary>
        /// 监听的端口号
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// 当前连接的客户端数量
        /// </summary>
        public int ConnectedClientCount
        {
            get
            {
                lock (_clientLock)
                {
                    return _connectedClients.Count;
                }
            }
        }

        /// <summary>
        /// 服务是否正在运行
        /// </summary>
        public bool IsRunning => _isRunning;
        #endregion

        #region 事件定义
        /// <summary>
        /// 服务启动事件
        /// </summary>
        public event Action ServerStarted;

        /// <summary>
        /// 服务停止事件
        /// </summary>
        public event Action ServerStopped;

        /// <summary>
        /// 客户端连接事件
        /// </summary>
        public event Action<TcpClient> ClientConnected;

        /// <summary>
        /// 客户端断开连接事件
        /// </summary>
        public event Action<TcpClient> ClientDisconnected;

        /// <summary>
        /// 收到数据事件
        /// </summary>
        public event Action<TcpClient, string> DataReceived;

        /// <summary>
        /// 错误发生事件
        /// </summary>
        public event Action<Exception> ErrorOccurred;
        #endregion

        #region 构造函数
        /// <summary>
        /// 初始化TCP服务端工具类
        /// </summary>
        /// <param name="ipAddress">监听的IP地址</param>
        /// <param name="port">监听的端口号</param>
        public TcpServerHelper(IPAddress ipAddress, int port)
        {
            IpAddress = ipAddress ?? throw new ArgumentNullException(nameof(ipAddress));
            if (port < 1 || port > 65535)
                throw new ArgumentOutOfRangeException(nameof(port), "端口号必须在1-65535之间");

            Port = port;
        }

        /// <summary>
        /// 初始化TCP服务端工具类，监听所有网络接口
        /// </summary>
        /// <param name="port">监听的端口号</param>
        public TcpServerHelper(int port) : this(IPAddress.Any, port) { }
        #endregion

        #region 公共方法
        /// <summary>
        /// 启动TCP服务
        /// </summary>
        public void Start()
        {
            if (_isRunning)
                throw new InvalidOperationException("服务已经在运行中");

            try
            {
                _isRunning = true;
                _cancellationTokenSource = new CancellationTokenSource();
                _tcpListener = new TcpListener(IpAddress, Port);
                _tcpListener.Start();

                // 启动接受客户端连接的任务
                Task.Run(AcceptClientsAsync, _cancellationTokenSource.Token);

                ServerStarted?.Invoke();
            }
            catch (Exception ex)
            {
                _isRunning = false;
                ErrorOccurred?.Invoke(ex);
                throw;
            }
        }

        /// <summary>
        /// 停止TCP服务
        /// </summary>
        public void Stop()
        {
            if (!_isRunning)
                return;

            try
            {
                _isRunning = false;
                _cancellationTokenSource?.Cancel();
                _tcpListener?.Stop();

                // 关闭所有客户端连接
                CloseAllClients();

                ServerStopped?.Invoke();
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(ex);
            }
            finally
            {
                _cancellationTokenSource?.Dispose();
                _tcpListener = null;
            }
        }

        /// <summary>
        /// 向指定客户端发送数据
        /// </summary>
        /// <param name="client">目标客户端</param>
        /// <param name="data">要发送的数据</param>
        public void SendData(TcpClient client, string data)
        {
            if (client == null)
                throw new ArgumentNullException(nameof(client));
            if (string.IsNullOrEmpty(data))
                throw new ArgumentException("发送的数据不能为空", nameof(data));
            if (!client.Connected)
                throw new InvalidOperationException("客户端未连接");

            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(data);
                NetworkStream stream = client.GetStream();
                stream.Write(bytes, 0, bytes.Length);
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(ex);
                throw;
            }
        }

        /// <summary>
        /// 向所有连接的客户端发送数据
        /// </summary>
        /// <param name="data">要发送的数据</param>
        public void SendToAllClients(string data)
        {
            if (string.IsNullOrEmpty(data))
                throw new ArgumentException("发送的数据不能为空", nameof(data));

            List<TcpClient> clientsCopy;
            lock (_clientLock)
            {
                clientsCopy = new List<TcpClient>(_connectedClients);
            }

            foreach (var client in clientsCopy)
            {
                try
                {
                    if (client.Connected)
                    {
                        SendData(client, data);
                    }
                }
                catch (Exception ex)
                {
                    ErrorOccurred?.Invoke(ex);
                }
            }
        }

        /// <summary>
        /// 关闭指定客户端连接
        /// </summary>
        /// <param name="client">要关闭的客户端</param>
        public void CloseClient(TcpClient client)
        {
            if (client == null)
                return;

            try
            {
                client.Close();
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(ex);
            }
            finally
            {
                RemoveClient(client);
            }
        }

        /// <summary>
        /// 关闭所有客户端连接
        /// </summary>
        public void CloseAllClients()
        {
            List<TcpClient> clientsCopy;
            lock (_clientLock)
            {
                clientsCopy = new List<TcpClient>(_connectedClients);
                _connectedClients.Clear();
            }

            foreach (var client in clientsCopy)
            {
                try
                {
                    client?.Dispose();
                    ClientDisconnected?.Invoke(client);
                }
                catch (Exception ex)
                {
                    ErrorOccurred?.Invoke(ex);
                }
            }
        }
        #endregion

        #region 私有方法
        /// <summary>
        /// 异步接受客户端连接
        /// </summary>
        private async Task AcceptClientsAsync()
        {
            try
            {
                while (_isRunning && !_cancellationTokenSource.Token.IsCancellationRequested)
                {
                    // 等待客户端连接
                    TcpClient client = await _tcpListener.AcceptTcpClientAsync();

                    // 添加客户端到连接列表
                    AddClient(client);

                    // 触发客户端连接事件
                    ClientConnected?.Invoke(client);

                    // 启动处理客户端通信的任务
                    _ = HandleClientCommunicationAsync(client, _cancellationTokenSource.Token);
                }
            }
            catch (OperationCanceledException)
            {
                // 预期的取消操作，不视为错误
            }
            catch (Exception ex)
            {
                if (_isRunning) // 如果服务仍在运行，则报告错误
                {
                    ErrorOccurred?.Invoke(ex);
                }
            }
        }

        /// <summary>
        /// 处理客户端通信
        /// </summary>
        private async Task HandleClientCommunicationAsync(TcpClient client, CancellationToken cancellationToken)
        {
            NetworkStream stream = null;
            try
            {
                stream = client.GetStream();
                byte[] buffer = new byte[1024];
                int bytesRead;

                while (_isRunning && !cancellationToken.IsCancellationRequested && client.Connected)
                {
                    // 异步读取数据
                    bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
                    if (bytesRead == 0)
                        break; // 客户端断开连接

                    // 转换为字符串并触发数据接收事件
                    string data = Encoding.UTF8.GetString(buffer, 0, bytesRead);
                    DataReceived?.Invoke(client, data);
                }
            }
            catch (OperationCanceledException)
            {
                // 预期的取消操作，不视为错误
            }
            catch (Exception ex)
            {
                if (_isRunning) // 如果服务仍在运行，则报告错误
                {
                    ErrorOccurred?.Invoke(ex);
                }
            }
            finally
            {
                stream?.Dispose();
                CloseClient(client);
            }
        }

        /// <summary>
        /// 添加客户端到连接列表
        /// </summary>
        private void AddClient(TcpClient client)
        {
            lock (_clientLock)
            {
                _connectedClients.Add(client);
            }
        }

        /// <summary>
        /// 从连接列表移除客户端
        /// </summary>
        private void RemoveClient(TcpClient client)
        {
            lock (_clientLock)
            {
                if (_connectedClients.Remove(client))
                {
                    ClientDisconnected?.Invoke(client);
                }
            }
        }
        #endregion

        #region 释放资源
        /// <summary>
        /// 释放资源
        /// </summary>
        public void Dispose()
        {
            Stop();
        }
        #endregion
    }
}
