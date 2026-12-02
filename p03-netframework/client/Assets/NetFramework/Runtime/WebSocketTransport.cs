using System;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace UnityNetFramework
{
    /// <summary>
    /// WebSocket 传输实现，支持 ws 与 wss。
    /// 与 TCP 共用同一套帧格式，业务层完全无感知。
    /// 小游戏平台（WebGL）通常用浏览器原生 WebSocket，此处是原生客户端路径。
    /// </summary>
    public sealed class WebSocketTransport : ITransport
    {
        public event Action<byte[], int> DataReceived;
        public event Action<string> Disconnected;

        private readonly bool _secure;
        private ClientWebSocket _ws;
        private CancellationTokenSource _cts;
        private Task _receiveTask;
        private bool _disposed;

        public WebSocketTransport(bool secure) { _secure = secure; }

        public bool IsConnected
        {
            get { return _ws != null && _ws.State == WebSocketState.Open; }
        }

        public bool NeedsNetpackPrefix { get { return false; } }

        public void Connect(string host, int port, string path = "/ws")
        {
            string scheme = _secure ? "wss" : "ws";
            var uri = new Uri(string.Format("{0}://{1}:{2}{3}", scheme, host, port, path));
            _cts = new CancellationTokenSource();
            _ws = new ClientWebSocket();
            _ws.ConnectAsync(uri, _cts.Token).GetAwaiter().GetResult();
            _receiveTask = Task.Run(ReceiveLoop);
        }

        private void ReceiveLoop()
        {
            while (IsConnected && !_cts.IsCancellationRequested)
            {
                byte[] buf = ByteBufferPool.Rent(16 * 1024);
                try
                {
                    var result = _ws.ReceiveAsync(new ArraySegment<byte>(buf), _cts.Token)
                                    .GetAwaiter().GetResult();
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        RaiseDisconnected("服务端关闭 WebSocket");
                        return;
                    }
                    if (DataReceived != null) DataReceived(buf, result.Count);
                }
                catch (Exception e)
                {
                    if (!_cts.IsCancellationRequested) RaiseDisconnected(e.Message);
                    return;
                }
                finally
                {
                    ByteBufferPool.Return(buf);
                }
            }
        }

        public void Send(byte[] data, int offset, int length)
        {
            if (!IsConnected) throw new InvalidOperationException("WebSocket 未连接");
            _ws.SendAsync(new ArraySegment<byte>(data, offset, length),
                WebSocketMessageType.Binary, true, _cts.Token).GetAwaiter().GetResult();
        }

        private void RaiseDisconnected(string reason)
        {
            if (Disconnected != null) Disconnected(reason);
        }

        public void Close()
        {
            if (_ws == null) return;
            try { _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "client close", CancellationToken.None); }
            catch { }
            if (_cts != null) _cts.Cancel();
            try { _ws.Dispose(); }
            catch { }
            _ws = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Close();
            if (_cts != null) { _cts.Dispose(); _cts = null; }
        }
    }
}
