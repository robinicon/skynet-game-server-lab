using System;

namespace UnityNetFramework
{
    /// <summary>
    /// 零 GC 环形缓冲区：替代 List&lt;byte&gt;，写入读取 O(1) 且无持续分配。
    /// </summary>
    public sealed class RingBuffer
    {
        private byte[] _buf;
        private int _head, _tail, _count;

        public RingBuffer(int capacity) { _buf = new byte[capacity]; }

        public int Count => _count;

        public void Write(byte[] data, int offset, int length)
        {
            Ensure(length);
            int first = Math.Min(length, _buf.Length - _tail);
            Buffer.BlockCopy(data, offset, _buf, _tail, first);
            if (first < length)
                Buffer.BlockCopy(data, offset + first, _buf, 0, length - first);
            _tail = (_tail + length) % _buf.Length;
            _count += length;
        }

        /// <summary>返回连续可读区间（未回绕时零分配 Span）</summary>
        public ReadOnlySpan<byte> Peek(int count)
        {
            if (count > _count) count = _count;
            if (count == 0) return ReadOnlySpan<byte>.Empty;
            if (_head + count <= _buf.Length)
                return new ReadOnlySpan<byte>(_buf, _head, count);
            // 回绕：分配一次（低频路径）
            byte[] tmp = new byte[count];
            int first = _buf.Length - _head;
            Buffer.BlockCopy(_buf, _head, tmp, 0, first);
            Buffer.BlockCopy(_buf, 0, tmp, first, count - first);
            return tmp;
        }

        public void Skip(int count)
        {
            if (count > _count) throw new ArgumentOutOfRangeException(nameof(count));
            _head = (_head + count) % _buf.Length;
            _count -= count;
        }

        public void Read(byte[] dest, int destOffset, int count)
        {
            if (count > _count) throw new ArgumentOutOfRangeException(nameof(count));
            int first = Math.Min(count, _buf.Length - _head);
            Buffer.BlockCopy(_buf, _head, dest, destOffset, first);
            if (first < count)
                Buffer.BlockCopy(_buf, 0, dest, destOffset + first, count - first);
            _head = (_head + count) % _buf.Length;
            _count -= count;
        }

        public void Clear() { _head = _tail = _count = 0; }

        private void Ensure(int additional)
        {
            if (_count + additional <= _buf.Length) return;
            int size = _buf.Length;
            while (size < _count + additional) size *= 2;
            byte[] next = new byte[size];
            Read(next, 0, _count);
            _buf = next;
            _head = 0;
            _tail = _count;
        }
    }
}
