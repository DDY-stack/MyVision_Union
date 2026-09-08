using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace MyLibrary0
{

    /// <summary>
    /// 高并发稳定 TCP 服务端
    /// </summary>
    public class TcpServerHelper : IDisposable
    {
        private readonly TcpListener _tcpListener;
        public readonly ConcurrentDictionary<TcpClientSession, byte> _activeSessions = new();
        private CancellationTokenSource _cts;
        private Task _acceptTask;
        private readonly Channel<TcpRequestContext> _requestChannel = Channel.CreateUnbounded<TcpRequestContext>();

        /// <summary>
        /// IP地址
        /// </summary>
        public IPAddress IpAddress { get; }
        /// <summary>
        /// 端口号
        /// </summary>
        public int Port { get; }
        /// <summary>
        /// 运行状态
        /// </summary>
        public bool IsRunning { get; private set; }

        public event Action ServerStarted;
        public event Action ServerStopped;
        public event Action<Exception> ErrorOccurred;
        public event EventHandler<TcpRequestContext> OnNewRequestReceived;

        public TcpServerHelper(int port) : this(IPAddress.Any, port) { }
        public TcpServerHelper(IPAddress ipAddress, int port)
        {
            IpAddress = ipAddress;
            Port = port;
            _tcpListener = new TcpListener(IpAddress, Port);
        }

        public void Start()
        {
            if (IsRunning) return;

            _cts = new CancellationTokenSource();
            _tcpListener.Start();
            IsRunning = true;

            _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
            Task.Run(() => ProcessRequestsAsync(_cts.Token));

            ServerStarted?.Invoke();
        }

        public void Stop()
        {
            if (!IsRunning) return;

            IsRunning = false;
            _cts.Cancel();

            try { _tcpListener.Stop(); } catch { }

            foreach (var session in _activeSessions.Keys)
            {
                session.Close();
            }
            _activeSessions.Clear();

            ServerStopped?.Invoke();
        }

        internal void ReportError(Exception ex) => ErrorOccurred?.Invoke(ex);

        private async Task AcceptLoopAsync(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var client = await _tcpListener.AcceptTcpClientAsync(token);
                    var session = new TcpClientSession(this, client);
                    _activeSessions.TryAdd(session, 0);
                    _ = HandleSessionAsync(session, token);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (IsRunning) ReportError(ex);
            }
        }

        private async Task HandleSessionAsync(TcpClientSession session, CancellationToken token)
        {
            using (session)
            {
                var stream = session.Client.GetStream();
                byte[] headerBuffer = new byte[6];

                try
                {
                    while (session.Client.Connected && !token.IsCancellationRequested)
                    {
                        // 等下一包头不超时：短连接由 SendResponseAsync(closeAfterSend:true) 回完后关连接；
                        // 长连接保持读循环。回退长连接时把 header 超时改回 30000 即可回到「空闲 30 秒断」。
                        bool readHeader = await ReadExactlyAsync(stream, headerBuffer, 6, Timeout.Infinite, token);
                        if (!readHeader) break;

                        int bodyLength = BitConverter.ToInt32(headerBuffer, 2);
                        if (bodyLength <= 0 || bodyLength > 1024 * 1024 * 10) break;

                        byte[] bodyBuffer = new byte[bodyLength];
                        bool readBody = await ReadExactlyAsync(stream, bodyBuffer, bodyLength, 30000, token);
                        if (!readBody) break;

                        string message = Encoding.UTF8.GetString(bodyBuffer);
                        var context = new TcpRequestContext(session, message);

                        // 放入队列，由专门处理线程处理
                        await _requestChannel.Writer.WriteAsync(context, token);
                    }
                }
                catch (Exception ex)
                {
                    if (!IsExpectedDisconnect(ex))
                        ReportError(ex);
                }
                finally
                {
                    _activeSessions.TryRemove(session, out _);
                }
            }
        }

        private async Task ProcessRequestsAsync(CancellationToken token)
        {
            await foreach (var context in _requestChannel.Reader.ReadAllAsync(token))
            {
                try
                {
                    OnNewRequestReceived?.Invoke(this, context);
                }
                catch (Exception ex)
                {
                    ReportError(ex);
                }
            }
        }

        private async Task<bool> ReadExactlyAsync(NetworkStream stream, byte[] buffer, int count, int timeoutMs, CancellationToken token)
        {
            int totalRead = 0;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (timeoutMs > 0)
                cts.CancelAfter(timeoutMs);

            try
            {
                while (totalRead < count)
                {
                    int read = await stream.ReadAsync(buffer, totalRead, count - totalRead, cts.Token);
                    if (read == 0) return false;
                    totalRead += read;
                }
                return true;
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception) { throw; }
        }

        internal static bool IsExpectedDisconnect(Exception ex)
        {
            if (ex is ObjectDisposedException) return true;
            if (ex is IOException ioEx && ioEx.InnerException is SocketException se)
            {
                return se.SocketErrorCode == SocketError.ConnectionReset ||
                       se.SocketErrorCode == SocketError.ConnectionAborted ||
                       se.SocketErrorCode == SocketError.OperationAborted;
            }
            if (ex is SocketException socketEx)
            {
                return socketEx.SocketErrorCode == SocketError.ConnectionReset ||
                       socketEx.SocketErrorCode == SocketError.ConnectionAborted ||
                       socketEx.SocketErrorCode == SocketError.OperationAborted;
            }
            return false;
        }

        public void Dispose()
        {
            Stop();
            _cts?.Dispose();
        }
    }

    public class TcpClientSession : IDisposable
    {
        private readonly TcpServerHelper _server;
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private int _isClosed;

        public TcpClient Client { get; }

        public TcpClientSession(TcpServerHelper server, TcpClient client)
        {
            _server = server;
            Client = client;
        }

        public async Task SendAsync(string data)
        {
            if (_isClosed == 1 || !Client.Connected) return;

            await _sendLock.WaitAsync();
            try
            {
                if (_isClosed == 1 || !Client.Connected) return;

                byte[] payload = Encoding.UTF8.GetBytes(data);
                byte[] header1 = BitConverter.GetBytes((ushort)1);
                byte[] header2 = BitConverter.GetBytes(payload.Length);
                byte[] packet = new byte[header1.Length + header2.Length + payload.Length];

                Array.Copy(header1, 0, packet, 0, header1.Length);
                Array.Copy(header2, 0, packet, header1.Length, header2.Length);
                Array.Copy(payload, 0, packet, header1.Length + header2.Length, payload.Length);

                var stream = Client.GetStream();
                await stream.WriteAsync(packet, 0, packet.Length);
            }
            catch (Exception ex)
            {
                if (!TcpServerHelper.IsExpectedDisconnect(ex))
                    _server.ReportError(ex);
            }
            finally
            {
                _sendLock.Release();
            }
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _isClosed, 1) == 0)
            {
                try { Client.Close(); } catch { }
                _sendLock.Dispose();
            }
        }

        public void Dispose() => Close();
    }

    public class TcpRequestContext
    {
        private readonly TcpClientSession _session;
        public string RequestMessage { get; }
        public DateTime RequestTime { get; }
        public string RequestId { get; }
        public TcpClient Client => _session.Client;

        public TcpRequestContext(TcpClientSession session, string message)
        {
            _session = session;
            RequestMessage = message;
            RequestTime = DateTime.Now;
            RequestId = Guid.NewGuid().ToString("N");
        }

        public async Task SendResponseAsync(string responseData, bool closeAfterSend = false)
        {
            await _session.SendAsync(responseData);
            // 短连接：回完即关。长连接：closeAfterSend=false，会话保持。回退长连接时调用处不要传 true 以外的逻辑即可。
            if (closeAfterSend) _session.Close();
        }
    }
}
