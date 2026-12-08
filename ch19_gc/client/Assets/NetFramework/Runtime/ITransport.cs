using System;

namespace UnityNetFramework
{
    /// <summary>传输类型：TCP 与 WebSocket(ws/wss) 共用一套业务代码</summary>
    public enum TransportType
    {
        Tcp,
        WebSocket,
        WebSocketSecure,
    }

    /// <summary>
    /// 传输层抽象。上层只认字节流，不关心底层是 TCP 还是 WebSocket。
    /// 三端同步（iOS / Android / 小游戏）时，只要替换实现即可复用同一套协议与路由。
    /// </summary>
    public interface ITransport : IDisposable
    {
        event Action<byte[], int> DataReceived;
        event Action<string> Disconnected;
        bool IsConnected { get; }
        /// <summary>TCP 是字节流，需要 netpack 2 字节长度前缀；WebSocket 自带消息边界，不需要</summary>
        bool NeedsNetpackPrefix { get; }
        void Connect(string host, int port, string path = "/ws");
        void Send(byte[] data, int offset, int length);
        void Close();
    }
}
