using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace MyLibrary0
{
    public class TcpClientHelper
    {
        #region 私有字段
        private TcpClient _tcpClient;
        private NetworkStream _networkStream;
        private bool _isConnected;
        private CancellationTokenSource _cancellationTokenSource;
        private readonly object _lock = new object();
        #endregion

        #region 公共属性
        /// <summary>
        /// 服务器IP地址
        /// </summary>
        public IPAddress ServerIp { get; }

        /// <summary>
        /// 服务器端口号
        /// </summary>
        public int ServerPort { get; }

        /// <summary>
        /// 是否已连接到服务器
        /// </summary>
        public bool IsConnected
        {
            get => _isConnected;
            private set => _isConnected = value;
        }

        /// <summary>
        /// 本地端点信息
        /// </summary>
        public IPEndPoint LocalEndPoint => _tcpClient?.Client?.LocalEndPoint as IPEndPoint;

        /// <summary>
        /// 远程服务器端点信息
        /// </summary>
        public IPEndPoint RemoteEndPoint => _tcpClient?.Client?.RemoteEndPoint as IPEndPoint;
        #endregion

        #region 事件定义
        /// <summary>
        /// 连接成功事件
        /// </summary>
        public event Action Connected;

        /// <summary>
        /// 断开连接事件
        /// </summary>
        public event Action Disconnected;

        /// <summary>
        /// 收到数据事件
        /// </summary>
        public event Action<string> DataReceived;

        /// <summary>
        /// 数据发送事件
        /// </summary>
        public event Action<string> DataSent;

        /// <summary>
        /// 错误发生事件
        /// </summary>
        public event Action<Exception> ErrorOccurred;
        #endregion

        #region 构造函数
        /// <summary>
        /// 初始化TCP客户端工具类
        /// </summary>
        /// <param name="serverIp">服务器IP地址</param>
        /// <param name="serverPort">服务器端口号</param>
        public TcpClientHelper(IPAddress serverIp, int serverPort)
        {
            ServerIp = serverIp ?? throw new ArgumentNullException(nameof(serverIp));
            if (serverPort < 1 || serverPort > 65535)
                throw new ArgumentOutOfRangeException(nameof(serverPort), "端口号必须在1-65535之间");

            ServerPort = serverPort;
            _tcpClient = new TcpClient();
        }

        /// <summary>
        /// 初始化TCP客户端工具类
        /// </summary>
        /// <param name="serverIp">服务器IP地址字符串</param>
        /// <param name="serverPort">服务器端口号</param>
        public TcpClientHelper(string serverIp, int serverPort)
            : this(IPAddress.Parse(serverIp), serverPort) { }
        #endregion

        #region 公共方法
        /// <summary>
        /// 异步连接到服务器
        /// </summary>
        public async Task ConnectAsync()
        {
            if (IsConnected)
                throw new InvalidOperationException("已经连接到服务器");

            try
            {
                // 重置TcpClient实例
                if (_tcpClient?.Client?.Connected == true)
                    _tcpClient.Close();

                _tcpClient = new TcpClient();

                // 连接服务器
                await _tcpClient.ConnectAsync(ServerIp, ServerPort);
                _networkStream = _tcpClient.GetStream();
                IsConnected = true;

                // 启动接收数据的任务
                _cancellationTokenSource = new CancellationTokenSource();
                _ = ReceiveDataAsync(_cancellationTokenSource.Token);

                // 触发连接成功事件
                Connected?.Invoke();
            }
            catch (Exception ex)
            {
                IsConnected = false;
                ErrorOccurred?.Invoke(ex);
                throw;
            }
        }

        /// <summary>
        /// 断开与服务器的连接
        /// </summary>
        public void Disconnect()
        {
            if (!IsConnected)
                return;

            try
            {
                // 取消接收数据的任务
                _cancellationTokenSource?.Cancel();

                // 关闭网络流和客户端
                _networkStream?.Dispose();
                _tcpClient?.Close();

                IsConnected = false;

                // 触发断开连接事件
                Disconnected?.Invoke();
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(ex);
            }
            finally
            {
                _cancellationTokenSource?.Dispose();
            }
        }

        /// <summary>
        /// 向服务器发送数据
        /// </summary>
        /// <param name="data">要发送的数据</param>
        public async Task SendDataAsync(string data)
        {
            if (!IsConnected)
                throw new InvalidOperationException("未连接到服务器");

            if (string.IsNullOrEmpty(data))
                throw new ArgumentException("发送的数据不能为空", nameof(data));

            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(data);

                lock (_lock)
                {
                    if (!IsConnected) return;
                    _networkStream.Write(bytes, 0, bytes.Length);
                }

                // 触发数据发送事件
                DataSent?.Invoke(data);
                await Task.CompletedTask;
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke(ex);
                // 发送失败时断开连接
                Disconnect();
                throw;
            }
        }

        /// <summary>
        /// 向服务器发送数据（同步方法）
        /// </summary>
        /// <param name="data">要发送的数据</param>
        public void SendData(string data)
        {
            // 调用异步方法并等待完成
            SendDataAsync(data).GetAwaiter().GetResult();
        }
        #endregion

        #region 私有方法
        /// <summary>
        /// 异步接收服务器发送的数据
        /// </summary>
        private async Task ReceiveDataAsync(CancellationToken cancellationToken)
        {
            try
            {
                byte[] buffer = new byte[1024];
                int bytesRead;

                while (IsConnected && !cancellationToken.IsCancellationRequested)
                {
                    // 异步读取数据
                    bytesRead = await _networkStream.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
                    if (bytesRead == 0)
                    {
                        // 服务器关闭了连接
                        break;
                    }

                    // 转换为字符串并触发数据接收事件
                    string data = Encoding.UTF8.GetString(buffer, 0, bytesRead);
                    DataReceived?.Invoke(data);
                }
            }
            catch (OperationCanceledException)
            {
                // 预期的取消操作，不视为错误
            }
            catch (Exception ex)
            {
                if (IsConnected) // 如果仍处于连接状态，则报告错误
                {
                    ErrorOccurred?.Invoke(ex);
                }
            }
            finally
            {
                // 如果不是主动取消，自动断开连接
                if (!cancellationToken.IsCancellationRequested)
                {
                    Disconnect();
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
            Disconnect();
            _tcpClient?.Dispose();
        }
        #endregion
    }
}
