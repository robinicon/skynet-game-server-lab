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
    /// 客户端预测 + 服务器和解（引擎无关）。
    ///
    /// 三个容易写错的地方，这里都显式建模：
    ///   1. 和解基准是「ack 时刻的权威快照」，不是「服务器当前位置」——
    ///      用后者等于把已在途的输入又加一遍，位置持续超前；
    ///   2. 未确认输入必须按 seq 精确出队，不能用「最后确认的输入」整段丢弃；
    ///   3. 纠正要分两层：仿真位置(Position)立刻对齐权威，显示位置(DisplayPosition)
    ///      用指数逼近渐变过去，否则玩家看到角色往回跳。
    /// </summary>
    public sealed class PredictionClient
    {
        public const float Speed = 4.0f;

        private readonly List<MoveInput> _unacked = new List<MoveInput>();
        private int _seq;
        private float _pos;
        private float _display;
        private readonly float _smoothBlend;

        public PredictionClient(float smoothBlend = 0f)
        {
            _smoothBlend = smoothBlend;
        }

        /// <summary>仿真位置：输入立即生效，和解时立刻对齐，允许跳变。</summary>
        public float Position { get { return _pos; } }

        /// <summary>显示位置：渲染用的位置，纠正时平滑逼近，不跳。</summary>
        public float DisplayPosition { get { return _display; } }

        public float SmoothBlend { get { return _smoothBlend; } }
        public int UnackedCount { get { return _unacked.Count; } }
        public int LastSeq { get { return _seq; } }
        public int ReconcileCount { get; private set; }
        public float MaxCorrection { get; private set; }

        public void Reset(float startPos)
        {
            _pos = startPos;
            _display = startPos;
            _seq = 0;
            _unacked.Clear();
            ReconcileCount = 0;
            MaxCorrection = 0f;
        }

        /// <summary>输入立即本地生效，并入未确认队列，返回本次输入的序号。</summary>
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

        /// <summary>
        /// 和解：从 <paramref name="basePos"/>（必须是 ack 时刻的权威快照）出发，
        /// 重放所有 seq &gt; ackSeq 的未确认输入。
        /// </summary>
        public float Reconcile(float basePos, int ackSeq)
        {
            float before = _pos;

            int remove = 0;
            while (remove < _unacked.Count && _unacked[remove].Seq <= ackSeq) remove++;
            if (remove > 0) _unacked.RemoveRange(0, remove);

            float replay = basePos;
            for (int i = 0; i < _unacked.Count; i++)
                replay += _unacked[i].Dir * Speed * _unacked[i].Dt;

            _pos = replay;
            float corr = Math.Abs(_pos - before);
            if (corr > MaxCorrection) MaxCorrection = corr;
            ReconcileCount++;
            return _pos;
        }

        /// <summary>每帧调一次：显示位置向仿真位置平滑逼近（blend=0 时直接跟随，等价硬纠正）。</summary>
        public void StepDisplay(float dt)
        {
            if (_smoothBlend <= 0f)
            {
                _display = _pos;
                return;
            }
            float k = _smoothBlend * dt * 60f;
            if (k > 1f) k = 1f;
            _display += (_pos - _display) * k;
            if (Math.Abs(_pos - _display) < 1e-4f) _display = _pos;
        }

        /// <summary>
        /// 显示位置直接对齐仿真位置。只用于「切后台回前台」：这段时间玩家没在看，
        /// 逐帧补播平滑毫无意义，直接对齐才不会让角色开局先滑一段。
        /// </summary>
        public void SnapDisplay()
        {
            _display = _pos;
        }
    }
}
