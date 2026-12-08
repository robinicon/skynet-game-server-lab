using System;
using System.IO;
using Google.Protobuf;

namespace UnityNetFramework
{
    /// <summary>
    /// 协议客户端：传输层无关。TCP / WebSocket 共用同一套拆包与路由逻辑。
    /// 实测过的帧格式：
    ///   [netpack 2B 大端长度][msgId 2B 小端][bodyLen 4B 小端][body]
    /// </summary>
    public sealed class NetClient : IDisposable
    {
        private readonly ITransport _transport;
        private readonly RingBuffer _recv = new RingBuffer(64 * 1024);
        private readonly int _maxPayload;
        private bool _disposed;

        public event Action Connected;
        public event Action<string> Disconnected;

        public long BytesReceived;
        public long BytesSent;
        public int PacketsReceived;
        public int PacketsSent;

        public NetClient(ITransport transport, int maxPayload = 1024 * 1024)
        {
            _transport = transport;
            _maxPayload = maxPayload;
            _transport.DataReceived += OnData;
            _transport.Disconnected += delegate(string reason) {
                if (Disconnected != null) Disconnected(reason);
            };
        }

        public bool IsConnected { get { return _transport.IsConnected; } }

        public void Connect(string host, int port, string path = "/ws")
        {
            _transport.Connect(host, port, path);
            if (Connected != null) Connected();
        }

        /// <summary>传输层回调：把数据拷进环形缓冲区并循环拆帧</summary>
        private void OnData(byte[] data, int length)
        {
            BytesReceived += length;
            _recv.Write(data, 0, length);
            if (_transport.NeedsNetpackPrefix) ParseTcpFrames();
            else ParsePayloadFrames();
        }

        /// <summary>WebSocket：每条已经是完整消息，无 netpack 前缀，直接按 [msgId][len][body] 拆</summary>
        private void ParsePayloadFrames()
        {
            while (_recv.Count >= PacketCodec.FrameHeaderSize)
            {
                ReadOnlySpan<byte> head = _recv.Peek(PacketCodec.FrameHeaderSize);
                ushort msgId = PacketCodec.ReadMsgId(head);
                int bodyLen = PacketCodec.ReadBodyLength(head);
                if (bodyLen < 0 || bodyLen > _maxPayload)
                    throw new InvalidDataException(string.Format("非法消息长度 {0}", bodyLen));

                int frameLen = PacketCodec.FrameHeaderSize + bodyLen;
                if (_recv.Count < frameLen) break;

                byte[] body = ByteBufferPool.Rent(Math.Max(bodyLen, 1));
                _recv.Skip(PacketCodec.FrameHeaderSize);
                _recv.Read(body, 0, bodyLen);
                PacketsReceived++;
                OnMessage(msgId, body, bodyLen);
                ByteBufferPool.Return(body);
            }
        }

        private void ParseTcpFrames()
        {
            while (_recv.Count >= PacketCodec.NetpackHeaderSize)
            {
                ReadOnlySpan<byte> head = _recv.Peek(PacketCodec.NetpackHeaderSize);
                ushort payloadLen = PacketCodec.ReadNetpackLength(head);
                if (!PacketCodec.Validate(payloadLen, _maxPayload))
                    throw new InvalidDataException(string.Format("非法帧长度 {0}", payloadLen));

                int frameLen = PacketCodec.NetpackHeaderSize + payloadLen;
                if (_recv.Count < frameLen) break; // 半包：数据留在缓冲区等下次

                byte[] payload = ByteBufferPool.Rent(payloadLen);
                _recv.Skip(PacketCodec.NetpackHeaderSize);
                _recv.Read(payload, 0, payloadLen);

                ushort msgId = PacketCodec.ReadMsgId(payload);
                int bodyLen = PacketCodec.ReadBodyLength(payload);
                byte[] body = ByteBufferPool.Rent(Math.Max(bodyLen, 1));
                Buffer.BlockCopy(payload, PacketCodec.FrameHeaderSize, body, 0, bodyLen);
                ByteBufferPool.Return(payload);

                PacketsReceived++;
                OnMessage(msgId, body, bodyLen);
                ByteBufferPool.Return(body);
            }
        }

        private void OnMessage(ushort msgId, byte[] body, int len)
        {
            Func<IMessage> factory;
            if (!MessageRegistry.TryGet(msgId, out factory)) return;
            IMessage msg = factory();
            using (var stream = new CodedInputStream(body, 0, len))
                msg.MergeFrom(stream);
            MessageRouter.Instance.Dispatch(msgId, msg);
        }

        /// <summary>发送一条 Protobuf 消息</summary>
        public void Send<T>(ushort msgId, T message) where T : IMessage<T>
        {
            byte[] body = message.ToByteArray();
            byte[] frame = ByteBufferPool.Rent(PacketCodec.TotalHeaderSize + body.Length);
            int n = PacketCodec.Encode(msgId, body, frame);
            // TCP 需要 netpack 外层长度；WebSocket 自带消息边界，直接发 payload
            int offset = _transport.NeedsNetpackPrefix ? 0 : PacketCodec.NetpackHeaderSize;
            int length = n - offset;
            BytesSent += length;
            PacketsSent++;
            try
            {
                _transport.Send(frame, offset, length);
            }
            finally
            {
                // 传输层 Send 为同步语义（返回时数据已被内核/协议栈取走），此处可安全归还。
                ByteBufferPool.Return(frame);
            }
        }

        /// <summary>发送原始字节，用于粘包/半包测试</summary>
        public void SendRaw(byte[] data, int offset, int length)
        {
            BytesSent += length;
            _transport.Send(data, offset, length);
        }

        public void Close()
        {
            _transport.Close();
            _recv.Clear();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _transport.DataReceived -= OnData;
            _transport.Dispose();
            Close();
        }
    }

    /// <summary>协议号注册表：协议号 → 消息工厂</summary>
    public static class MessageRegistry
    {
        private static readonly System.Collections.Generic.Dictionary<ushort, Func<IMessage>> Entries =
            new System.Collections.Generic.Dictionary<ushort, Func<IMessage>>();

        public static void Register<T>(ushort msgId) where T : class, IMessage<T>, new()
        {
            Entries[msgId] = delegate { return new T(); };
        }

        public static bool TryGet(ushort msgId, out Func<IMessage> create)
        {
            return Entries.TryGetValue(msgId, out create);
        }
    }
}
