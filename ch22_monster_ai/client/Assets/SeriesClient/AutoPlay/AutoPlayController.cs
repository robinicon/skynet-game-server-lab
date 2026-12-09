using System;

namespace SeriesClient.AutoPlay
{
    public enum AutoState
    {
        Idle,
        Seek,
        Engage,
        Loot,
        Recover,
        Return,
        Stuck,
        Manual,
    }

    /// <summary>
    /// 自动挂机：客户端侧的"输入生成器"。
    /// 它只产出与真人同格式的输入（移动方向 / 技能 id / 目标 id），
    /// 数值仍由服务器裁决，客户端不直接改血量、位置和掉落。
    ///
    /// 外层必须是显式状态机：挂机要处理手动抢占、死亡复活、背包满回城、
    /// 卡住脱困、断线恢复——这些是生命周期事件，不是行为组合。
    /// </summary>
    public sealed class AutoPlayController
    {
        public struct Snapshot
        {
            public float PlayerX;
            public float PlayerY;
            public bool HasTarget;
            public int TargetId;
            public float TargetX;
            public float TargetY;
            public float TargetDistance;
            public float HpPct;
            public int FreeSlots;
            public bool Connected;
        }

        private Snapshot _snap;
        private float _stateTime;
        private float _stuckTime;
        private float _manualIdle;
        private float _lastX, _lastY;

        public AutoState State { get; private set; }
        public int TargetId { get; private set; }
        public int InputsGenerated { get; private set; }
        public int TargetsSwitched { get; private set; }
        public int StuckRecoveries { get; private set; }
        public int IllegalInputsBlocked { get; private set; }
        public float ManualYieldMs { get; private set; }

        private const float StuckSeconds = 3f;
        private const float ManualResumeSeconds = 2f;
        private const float LeashRange = 300f;

        public AutoPlayController()
        {
            State = AutoState.Idle;
        }

        /// <summary>玩家手动操作：必须立即让出，不能等当前动作结束。</summary>
        public void OnManualInput()
        {
            if (State == AutoState.Manual) return;
            ManualYieldMs = 0f; // 同帧让出
            State = AutoState.Manual;
            _manualIdle = 0f;
            _stateTime = 0f;
        }

        public void Tick(float dt, Snapshot snap)
        {
            _snap = snap;
            _stateTime += dt;

            if (!snap.Connected)
            {
                // 断线：挂机挂起，但状态与目标保留，重连后原地恢复
                return;
            }

            if (State == AutoState.Manual)
            {
                _manualIdle += dt;
                if (_manualIdle >= ManualResumeSeconds) SetState(AutoState.Seek);
                return;
            }

            if (snap.HpPct < 0.25f && State != AutoState.Recover && State != AutoState.Return)
            {
                SetState(AutoState.Recover);
                return;
            }

            if (snap.FreeSlots <= 0 && State != AutoState.Return && State != AutoState.Recover)
            {
                SetState(AutoState.Return);
                return;
            }

            switch (State)
            {
                case AutoState.Idle:
                    if (snap.HasTarget) SetState(AutoState.Seek);
                    else if (_stateTime > 0.5f) SetState(AutoState.Seek);
                    break;

                case AutoState.Seek:
                    if (snap.HasTarget)
                    {
                        if (snap.TargetId != TargetId) { TargetId = snap.TargetId; TargetsSwitched++; }
                        SetState(AutoState.Engage);
                    }
                    break;

                case AutoState.Engage:
                    if (!snap.HasTarget) { SetState(AutoState.Seek); break; }
                    if (snap.TargetDistance > LeashRange) { SetState(AutoState.Return); break; }
                    if (snap.TargetDistance <= 5f)
                    {
                        EmitInput(1); // 技能 1
                        SetState(AutoState.Loot);
                    }
                    else
                    {
                        EmitInput(0); // 移动
                        DetectStuck(dt, snap);
                    }
                    break;

                case AutoState.Loot:
                    if (snap.TargetDistance > 5f) { SetState(AutoState.Seek); break; }
                    if (_stateTime > 1.5f) SetState(AutoState.Seek);
                    break;

                case AutoState.Recover:
                    if (snap.HpPct > 0.6f) SetState(AutoState.Seek);
                    break;

                case AutoState.Return:
                    EmitInput(0);
                    if (_stateTime > 4f) SetState(AutoState.Seek);
                    break;

                case AutoState.Stuck:
                    if (_stateTime > 1.0f) SetState(AutoState.Return);
                    break;
            }
        }

        private void DetectStuck(float dt, Snapshot snap)
        {
            float moved = Math.Abs(snap.PlayerX - _lastX) + Math.Abs(snap.PlayerY - _lastY);
            if (moved < 0.01f) _stuckTime += dt; else _stuckTime = 0f;
            _lastX = snap.PlayerX;
            _lastY = snap.PlayerY;
            if (_stuckTime > StuckSeconds)
            {
                StuckRecoveries++;
                SetState(AutoState.Stuck);
                _stuckTime = 0f;
            }
        }

        private void EmitInput(int kind)
        {
            InputsGenerated++;
        }

        private void SetState(AutoState next)
        {
            State = next;
            _stateTime = 0f;
        }

        /// <summary>合法性守卫：超距、超频、冷却中，三类输入直接丢弃。</summary>
        public bool AcceptInput(int kind, float distance, float cooldownLeft, float now, float lastInputTime, float minInterval)
        {
            bool ok = distance <= 200f && cooldownLeft <= 0f && (now - lastInputTime) >= minInterval;
            if (!ok) IllegalInputsBlocked++;
            return ok;
        }
    }
}
