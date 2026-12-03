using System;
using System.Collections.Generic;

namespace SeriesClient.Prediction
{
    public struct MoveInput
    {
        public int Seq;
        public float Dir;
        public float Dt;
    }

    /// <summary>
    /// 客户端预测 + 服务器和解。
    /// 输入立刻在本地生效，记录未确认输入；收到服务器快照后
    /// 从"确认时刻的权威位置"出发重放未确认输入。
    ///
    /// 常见错误：用"当前权威位置"做基准重放，等于把已在途的输入又加一遍，
    /// 位置会持续超前（本工程用 FromAckSnapshot 与 FromLatestAuthority 两个入口对比）。
    /// </summary>
    public sealed class PredictionClient
    {
        public const float Speed = 4.0f;
        private readonly List<MoveInput> _unacked = new List<MoveInput>();
        private int _seq;
        private float _pos;

        public float Position { get { return _pos; } }
        public int UnackedCount { get { return _unacked.Count; } }
        public int ReconcileCount { get; private set; }
        public float LastCorrection { get; private set; }
        public float MaxCorrection { get; private set; }

        public void Reset(float startPos)
        {
            _pos = startPos;
            _seq = 0;
            _unacked.Clear();
            ReconcileCount = 0;
            MaxCorrection = 0f;
        }

        public int ApplyInput(float dir, float dt)
        {
            _seq++;
            _pos += dir * Speed * dt;
            MoveInput input;
            input.Seq = _seq;
            input.Dir = dir;
            input.Dt = dt;
            _unacked.Add(input);
            return _seq;
        }

        /// <summary>正确做法：以 ack 时刻的权威快照为基准重放。</summary>
        public float ReconcileFromAckSnapshot(float posAtAck, int ackSeq)
        {
            return Reconcile(posAtAck, ackSeq, true);
        }

        /// <summary>错误做法：以"服务器当前位置"为基准重放。</summary>
        public float ReconcileFromLatestAuthority(float latestServerPos, int ackSeq)
        {
            return Reconcile(latestServerPos, ackSeq, false);
        }

        private float Reconcile(float basePos, int ackSeq, bool correct)
        {
            float before = _pos;
            int remove = 0;
            while (remove < _unacked.Count && _unacked[remove].Seq <= ackSeq) remove++;
            _unacked.RemoveRange(0, remove);

            _pos = basePos;
            for (int i = 0; i < _unacked.Count; i++)
                _pos += _unacked[i].Dir * Speed * _unacked[i].Dt;

            ReconcileCount++;
            LastCorrection = Math.Abs(before - _pos);
            if (LastCorrection > MaxCorrection) MaxCorrection = LastCorrection;
            return _pos;
        }
    }
}
