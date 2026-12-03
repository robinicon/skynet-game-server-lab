using System;
using System.Buffers;

namespace UnityNetFramework
{
    /// <summary>
    /// 字节数组池：基于 ArrayPool，避免高频收发时 new byte[]。
    /// 这是高频网络收发里最确定、最显著的 GC 优化点：
    /// 每条消息的序列化缓冲、拆包缓冲、发送帧都走池，稳态零分配。
    /// </summary>
    public static class ByteBufferPool
    {
        public static byte[] Rent(int min) => ArrayPool<byte>.Shared.Rent(min);
        public static void Return(byte[] b) { if (b != null) ArrayPool<byte>.Shared.Return(b, false); }
    }
}
