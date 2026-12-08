namespace UnityNetFramework
{
    /// <summary>按配置创建传输实现；新增传输方式只需在这里加一个分支</summary>
    public static class TransportFactory
    {
        public static ITransport Create(TransportType type)
        {
            switch (type)
            {
                case TransportType.Tcp:
                    return new TcpTransport();
                case TransportType.WebSocket:
                    return new WebSocketTransport(secure: false);
                case TransportType.WebSocketSecure:
                    return new WebSocketTransport(secure: true);
                default:
                    return new TcpTransport();
            }
        }
    }
}
