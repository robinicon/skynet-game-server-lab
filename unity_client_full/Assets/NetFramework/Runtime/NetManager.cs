using System;

namespace UnityNetFramework
{
    /// <summary>
    /// Unity 侧统一入口：一行切换 TCP / WS / WSS，业务代码不变。
    /// 在 MonoBehaviour.Update 里调用 PumpOrUpdate()，把网络线程回调切回主线程。
    /// </summary>
    public sealed class NetManager
    {
        public static readonly NetManager Instance = new NetManager();

        private NetClient _client;
        private TransportType _type;
        private string _host = "127.0.0.1";
        private int _port = 9000;
        private string _path = "/ws";

        private NetManager() { }

        public NetClient Client { get { return _client; } }

        public void Configure(TransportType type, string host, int port, string path = "/ws")
        {
            _type = type;
            _host = host;
            _port = port;
            _path = path;
        }

        public void Connect()
        {
            if (_client != null) _client.Dispose();
            _client = new NetClient(TransportFactory.Create(_type));
            _client.Connect(_host, _port, _path);
        }

        public void Send<T>(ushort msgId, T message) where T : Google.Protobuf.IMessage<T>
        {
            if (_client == null) throw new InvalidOperationException("请先 Connect");
            _client.Send(msgId, message);
        }

        /// <summary>由 MonoBehaviour.Update 每帧调用</summary>
        public void PumpOrUpdate()
        {
            MainThreadDispatcher.Instance.Pump();
        }

        public void RegisterRoutes(object target)
        {
            MessageRouter.Instance.Register(target);
        }

        public void Close()
        {
            if (_client == null) return;
            _client.Dispose();
            _client = null;
        }
    }
}
