using System;
using System.Buffers.Binary;

namespace UnityNetFramework
{
    /// <summary>
    /// 包编解码器。
    /// 线上帧格式（与 skynet gateserver / netpack 对齐）：
    ///   [ netpack 2字节长度(大端) ][ 协议号 2字节(小端) ][ body长度 4字节(小端) ][ body ]
    /// 只有 netpack 外层长度用大端（skynet 标准），内层字段全是小端——混用是这篇文章要讲的坑。
    /// 其中 netpack 长度 = 协议号2 + body长度4 + body实际长度，不含自身2字节。
    /// 全程使用 Span + BinaryPrimitives，零分配。
    /// </summary>
    public static class PacketCodec
    {
        public const int NetpackHeaderSize = 2;
        public const int FrameHeaderSize = 6; // 协议号2 + 长度4
        public const int TotalHeaderSize = NetpackHeaderSize + FrameHeaderSize; // 8

        /// <summary>把一条消息编码成完整线上帧，返回写入字节数</summary>
        public static int Encode(ushort msgId, ReadOnlySpan<byte> body, Span<byte> dest)
        {
            int payloadLen = FrameHeaderSize + body.Length;
            int totalLen = NetpackHeaderSize + payloadLen;
            if (dest.Length < totalLen)
                throw new ArgumentException("目标缓冲区不足", nameof(dest));

            // skynet netpack 外层长度用大端（skynet 标准），payload 内部字段用小端
            BinaryPrimitives.WriteUInt16BigEndian(dest.Slice(0, 2), (ushort)payloadLen);
            BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(2, 2), msgId);
            BinaryPrimitives.WriteInt32LittleEndian(dest.Slice(4, 4), body.Length);
            body.CopyTo(dest.Slice(8));
            return totalLen;
        }

        public static ushort ReadNetpackLength(ReadOnlySpan<byte> frame)
            => BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(0, 2));

        public static ushort ReadMsgId(ReadOnlySpan<byte> payload)
            => BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(0, 2));

        public static int ReadBodyLength(ReadOnlySpan<byte> payload)
            => BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(2, 4));

        public static bool Validate(ushort netpackLen, int maxPayload)
            => netpackLen >= FrameHeaderSize && netpackLen <= maxPayload;
    }
}
