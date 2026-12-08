using System;
using System.Net;
using System.Net.Sockets;

namespace UnityNetFramework
{
    /// <summary>
    /// TCP 传输实现。接收缓冲区来自 ArrayPool，回调结束后立即归还，
    /// 上层必须在回调内把数据拷进自己的 RingBuffer。
    /// </summary>
    public sealed class TcpTransport : ITransport
    {
        public event Action<byte[], int> DataReceived;
        public event Action<string> Disconnected;

        private Socket _socket;
        private bool _disposed;

        public bool IsConnected { get { return _socket != null && _socket.Connected; } }
        public bool NeedsNetpackPrefix { get { return true; } }

        public void Connect(string host, int port, string path = "/ws")
        {
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            _socket.Connect(host, port);
            BeginReceive();
        }

        private void BeginReceive()
        {
            if (!IsConnected) return;
            byte[] buf = ByteBufferPool.Rent(16 * 1024);
            try
            {
                _socket.BeginReceive(buf, 0, buf.Length, SocketFlags.None, delegate(IAsyncResult ar)
                {
                    try
                    {
                        int n = _socket.EndReceive(ar);
                        if (n == 0)
                        {
                            RaiseDisconnected("服务端关闭连接");
                            return;
                        }
                        if (DataReceived != null) DataReceived(buf, n);
                        BeginReceive();
                    }
                    catch (Exception e)
                    {
                        RaiseDisconnected(e.Message);
                    }
                    finally
                    {
                        ByteBufferPool.Return(buf);
                    }
                }, null);
            }
            catch
            {
                ByteBufferPool.Return(buf);
                throw;
            }
        }

        public void Send(byte[] data, int offset, int length)
        {
            if (!IsConnected) throw new InvalidOperationException("TCP 未连接");
            // 同步发送：返回时内核已拷走数据，调用方可以立即把缓冲归还池。
            // 若改成 BeginSend，必须把归还动作移到 EndSend 回调，否则会出现 Use-After-Return。
            _socket.Send(data, offset, length, SocketFlags.None);
        }

        private void RaiseDisconnected(string reason)
        {
            if (Disconnected != null) Disconnected(reason);
        }

        public void Close()
        {
            if (_socket == null) return;
            try { _socket.Shutdown(SocketShutdown.Both); }
            catch { }
            try { _socket.Close(); }
            catch { }
            _socket = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Close();
        }
    }
}
