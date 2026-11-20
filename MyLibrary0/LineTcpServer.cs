using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MyLibrary0
{
    /// <summary>CRLF text transport. Does not use the legacy TCP binary header.</summary>
    public sealed class LineTcpServer : IDisposable
    {
        readonly TcpListener listener;
        readonly Func<Guid, string, Task<string>> handler;
        readonly ConcurrentDictionary<TcpClient, byte> clients = new();
        readonly CancellationTokenSource stop = new();
        public event Action<Exception> ErrorOccurred;
        public event Action<Guid> ClientDisconnected;
        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        public LineTcpServer(IPAddress address, int port, Func<Guid, string, Task<string>> handler)
        {
            listener = new TcpListener(address, port);
            this.handler = handler;
        }

        public void Start()
        {
            listener.Start();
            _ = AcceptAsync();
        }

        async Task AcceptAsync()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var client = await listener.AcceptTcpClientAsync(stop.Token);
                    clients.TryAdd(client, 0);
                    _ = ServeAsync(client);
                }
            }
            catch (Exception ex) when (stop.IsCancellationRequested || ex is OperationCanceledException) { }
            catch (Exception ex) { ErrorOccurred?.Invoke(ex); }
        }

        async Task ServeAsync(TcpClient client)
        {
            Guid session = Guid.NewGuid();
            try
            {
                using (client)
                using (var stream = client.GetStream())
                {
                    byte[] buffer = new byte[1024];
                    var line = new StringBuilder();
                    bool cr = false;
                    while (!stop.IsCancellationRequested)
                    {
                        int count = await stream.ReadAsync(buffer, stop.Token);
                        if (count == 0) break;
                        for (int i = 0; i < count; i++)
                        {
                            byte b = buffer[i];
                            if (cr && b == '\n')
                            {
                                string request = line.ToString();
                                line.Clear();
                                cr = false;
                                // Await the reply before reading the next command from this connection.
                                string reply = await handler(session, request);
                                if (stop.IsCancellationRequested) return;
                                byte[] bytes = Encoding.ASCII.GetBytes((reply ?? "NG").TrimEnd('\r', '\n') + "\r\n");
                                await stream.WriteAsync(bytes, stop.Token);
                                continue;
                            }
                            if (cr || b == '\n' || b > 127 || line.Length >= 1024)
                                throw new IOException("自由协议报文无效或过长，需要 ASCII 文本及 CRLF 结束符。");
                            if (b == '\r') cr = true;
                            else line.Append((char)b);
                        }
                    }
                }
            }
            catch (Exception ex) when (stop.IsCancellationRequested || TcpServerHelper.IsExpectedDisconnect(ex)) { }
            catch (Exception ex) { ErrorOccurred?.Invoke(ex); }
            finally
            {
                clients.TryRemove(client, out _);
                ClientDisconnected?.Invoke(session);
            }
        }

        public void Dispose()
        {
            stop.Cancel();
            listener.Stop();
            foreach (var client in clients.Keys) client.Dispose();
            clients.Clear();
        }
    }
}
