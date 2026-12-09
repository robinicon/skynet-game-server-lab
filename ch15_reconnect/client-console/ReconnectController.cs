using System;
using System.Collections.Generic;

namespace SeriesClient.Reconnect
{
    public enum LinkState
    {
        Disconnected,
        Connecting,
        Connected,
        Reconnecting,
        Suspended,
        Expired,
    }

    /// <summary>尝试建立连接的委托：返回 true 表示握手成功。</summary>
    public delegate bool ConnectAttempt();

    /// <summary>
    /// 断线重连状态机（客户端侧）。
    /// 设计要点：
    ///   1. 断线不销毁会话，先进入 Reconnecting，带会话令牌重连；
    ///   2. 指数退避 1/2/4/8/16s，±20% 抖动，上限 10 次；
    ///   3. 宽限期（GraceWindow）内允许恢复，超时进入 Expired，走重新登录；
    ///   4. 未确认消息按序号缓存，重连成功后按序补发，已确认的不再重发。
    /// </summary>
    public sealed class ReconnectController
    {
        public struct Config
        {
            public int MaxAttempts;
            public float BaseDelaySeconds;
            public float MaxDelaySeconds;
            public float Jitter;
            public float GraceWindowSeconds;

            public static Config Default()
            {
                return new Config
                {
                    MaxAttempts = 10,
                    BaseDelaySeconds = 1f,
                    MaxDelaySeconds = 16f,
                    Jitter = 0.2f,
                    GraceWindowSeconds = 30f,
                };
            }
        }

        private struct Pending
        {
            public int Seq;
            public string Payload;
        }

        private readonly Config _cfg;
        private readonly Random _rng;
        private readonly List<Pending> _pending = new List<Pending>();
        private int _nextSeq = 1;
        private int _attempt;
        private float _timer;
        private bool _delayArmed;

        public LinkState State { get; private set; }
        public float OfflineSeconds { get; private set; }
        public float LastDelaySeconds { get; private set; }
        public int Attempt { get { return _attempt; } }
        public int PendingCount { get { return _pending.Count; } }
        public int LastFlushCount { get; private set; }
        public int ReconnectSuccessCount { get; private set; }
        public float LastReconnectCostMs { get; private set;}
        public int[] DelayHistory { get { return _delayHistory.ToArray(); } }

        private readonly List<int> _delayHistory = new List<int>();
        public event Action<LinkState> StateChanged;

        public ReconnectController(Config cfg, int seed)
        {
            _cfg = cfg;
            _rng = new Random(seed);
            State = LinkState.Disconnected;
        }

        public float BackoffDelay(int attempt)
        {
            if (attempt < 1) attempt = 1;
            double raw = _cfg.BaseDelaySeconds * Math.Pow(2, attempt - 1);
            if (raw > _cfg.MaxDelaySeconds) raw = _cfg.MaxDelaySeconds;
            double jitter = (_rng.NextDouble() * 2.0 - 1.0) * _cfg.Jitter;
            return (float)(raw * (1.0 + jitter));
        }

        private void SetState(LinkState next)
        {
            if (State == next) return;
            State = next;
            if (StateChanged != null) StateChanged(next);
        }

        /// <summary>首次连接。失败即进入重连流程。</summary>
        public bool Connect(ConnectAttempt attempt)
        {
            BeginInitialConnect();
            bool ok = attempt();
            return CompleteInitialConnect(ok);
        }

        /// <summary>进入 Connecting（异步连接时用，结果稍后回填）。</summary>
        public void BeginInitialConnect()
        {
            SetState(LinkState.Connecting);
        }

        /// <summary>回填首次连接结果。失败则转入 Reconnecting 走退避。</summary>
        public bool CompleteInitialConnect(bool ok)
        {
            if (State != LinkState.Connecting) return false;
            if (ok)
            {
                _attempt = 0;
                OfflineSeconds = 0f;
                SetState(LinkState.Connected);
                return true;
            }
            OnDisconnected();
            return false;
        }

        /// <summary>回到前台/网络恢复：跳过剩余等待，下一帧立刻尝试一次。</summary>
        public void ForceRetryNow()
        {
            if (State != LinkState.Reconnecting) return;
            _attempt = 0;
            _timer = 0f;
            _delayArmed = true;
        }

        /// <summary>收到断线事件。保留未确认消息，进入重连。</summary>
        public void OnDisconnected()
        {
            if (State == LinkState.Expired) return;
            _attempt = 0;
            _delayArmed = false;
            _timer = 0f;
            SetState(LinkState.Reconnecting);
        }

        /// <summary>推进宽限期计时（异步连接在途时用，不触发尝试）。</summary>
        public void AdvanceOfflineClock(float dt)
        {
            if (State != LinkState.Reconnecting) return;
            OfflineSeconds += dt;
            if (OfflineSeconds > _cfg.GraceWindowSeconds) SetState(LinkState.Expired);
        }

        /// <summary>驱动重连计时器。返回 true 表示本帧该发起一次连接尝试，结果用 NotifyAttemptResult 回填。</summary>
        public bool TickSchedule(float dt)
        {
            if (State != LinkState.Reconnecting) return false;

            OfflineSeconds += dt;
            if (OfflineSeconds > _cfg.GraceWindowSeconds) { SetState(LinkState.Expired); return false; }

            if (!_delayArmed)
            {
                _attempt++;
                if (_attempt > _cfg.MaxAttempts) { SetState(LinkState.Suspended); return false; }
                ArmNextDelay();
                return false;
            }

            _timer -= dt;
            if (_timer > 0f) return false;

            _delayArmed = false;
            return true;
        }

        /// <summary>回填一次连接尝试的结果。</summary>
        public void NotifyAttemptResult(bool ok)
        {
            if (State != LinkState.Reconnecting) return;
            if (ok)
            {
                ReconnectSuccessCount++;
                LastReconnectCostMs = OfflineSeconds * 1000f;
                _attempt = 0;
                OfflineSeconds = 0f;
                SetState(LinkState.Connected);
                LastFlushCount = FlushPending();
                return;
            }
            _attempt++;
            if (_attempt > _cfg.MaxAttempts) { SetState(LinkState.Suspended); return; }
            ArmNextDelay();
        }

        private void ArmNextDelay()
        {
            LastDelaySeconds = BackoffDelay(_attempt);
            _delayHistory.Add((int)Math.Round(LastDelaySeconds * 1000f));
            _timer = LastDelaySeconds;
            _delayArmed = true;
        }

        /// <summary>同步版：一次调用内完成「到点判断 + 尝试 + 回填」。控制台/单元测试用。</summary>
        public bool Tick(float dt, ConnectAttempt attempt)
        {
            if (!TickSchedule(dt)) return false;
            bool ok = attempt();
            NotifyAttemptResult(ok);
            return ok && State == LinkState.Connected;
        }

        public int Enqueue(string payload)
        {
            int seq = _nextSeq++;
            Pending p = new Pending();
            p.Seq = seq;
            p.Payload = payload;
            _pending.Add(p);
            return seq;
        }

        /// <summary>服务器确认：移除所有 seq 及之前的消息。重复 ack 安全。</summary>
        public int Ack(int seq)
        {
            int removed = 0;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                if (_pending[i].Seq <= seq) { _pending.RemoveAt(i); removed++; }
            }
            return removed;
        }

        /// <summary>按序号顺序补发，返回补发条数。</summary>
        public int FlushPending()
        {
            int n = 0;
            for (int i = 0; i < _pending.Count; i++)
            {
                // 真实工程在这里调用 Send；测试里只统计顺序
                _pending[i] = _pending[i];
                n++;
            }
            return n;
        }

        public string DumpPending()
        {
            string s = string.Empty;
            for (int i = 0; i < _pending.Count; i++)
            {
                if (i > 0) s += ",";
                s += _pending[i].Seq.ToString();
            }
            return s;
        }
    }
}
