using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace SeriesClient.Prediction
{
    /// <summary>
    /// N04 的 Unity 运行时层：把「预测 + 服务器和解」接进引擎循环。
    ///
    /// 这一层解决的问题，逻辑层和控制台都测不出来：
    ///   1. 固定步累加器：引擎帧时间在抖（30/60/144fps 混跑、卡一帧 40ms），
    ///      预测和重放必须用恒定 dt，否则同一段输入在快慢机器上走出的距离都不一样，
    ///      和解时必然对不上账；
    ///   2. 追不上就丢步，绝不补播：一帧卡了 200ms 不能补跑 12 个输入，
    ///      那等于把玩家瞬移过去，只保留最近 MaxStepsPerFrame 步；
    ///   3. 收包在后台线程，主线程只消费队列，引擎帧里不碰 IO；
    ///   4. 切后台冻结预测（OnApplicationPause），回前台只把 ack 排空、显示位置直接对齐，
    ///      不逐帧补滑——玩家没在看的帧不该算「手感」；
    ///   5. 显示层每帧只向仿真位置逼近一点点，Transform 不跳。
    /// </summary>
    public sealed class PredictionClientBehaviour : MonoBehaviour
    {
        /// <summary>固定步长。60Hz 输入 = 16.67ms，和服务器结算粒度一致。</summary>
        public float FixedDt = 1f / 60f;

        /// <summary>本帧的输入方向（-1/0/+1）。真实工程来自输入采样，测试里直接写。</summary>
        public float Dir;

        /// <summary>一帧最多跑几步。超出的步直接丢，不补播。</summary>
        public int MaxStepsPerFrame = 4;

        /// <summary>关掉自动步进，由测试手动调 StepOnce（用引擎帧但结果可复现）。</summary>
        public bool AutoStep = true;

        private PredictionClient _predictor;
        private PredictionNetClient _net;
        private double _acc;
        private float _prevDisplay;
        private readonly List<double> _samplesUs = new List<double>(1024);

        public bool IsPaused { get; private set; }
        public int FixedTicks { get; private set; }
        public int DroppedSteps { get; private set; }
        public int PausedFrames { get; private set; }
        public int ResumeDrains { get; private set; }
        public double MaxResumeSnap { get; private set; }
        public double LastStepMs { get; private set; }
        public double MaxStepMs { get; private set; }
        public double MaxFrameMove { get; private set; }
        public int StepsLastFrame { get; private set; }

        public PredictionClient Predictor { get { return _predictor; } }
        public PredictionNetClient Net { get { return _net; } }

        /// <summary>显式配置（Awake 之后调用也生效，不写回默认值——N02 踩过的坑）。</summary>
        public void Configure(PredictionClient predictor, PredictionNetClient net)
        {
            _predictor = predictor;
            _net = net;
            _acc = 0;
            _prevDisplay = predictor != null ? predictor.DisplayPosition : 0f;
            FixedTicks = 0;
            DroppedSteps = 0;
            PausedFrames = 0;
            ResumeDrains = 0;
            MaxResumeSnap = 0;
            LastStepMs = 0;
            MaxStepMs = 0;
            MaxFrameMove = 0;
            _samplesUs.Clear();
            ApplyTransform();
        }

        private void Update()
        {
            if (!AutoStep || _predictor == null) return;

            // 后台不累积时间：回前台不补播暂停期间的输入
            if (IsPaused)
            {
                PausedFrames++;
                _acc = 0;
                return;
            }

            _acc += Time.unscaledDeltaTime;
            int steps = 0;
            while (_acc >= FixedDt && steps < MaxStepsPerFrame)
            {
                Step();
                _acc -= FixedDt;
                steps++;
            }
            if (_acc >= FixedDt)
            {
                // 卡顿太久：剩下的步数直接丢，别让角色为过去的卡顿买单
                DroppedSteps += (int)(_acc / FixedDt);
                _acc = 0;
            }
            StepsLastFrame = steps;
            if (steps > 0) ApplyTransform();
        }

        /// <summary>手动跑一步（AutoStep=false 时用）。</summary>
        public void StepOnce()
        {
            if (_predictor == null || IsPaused) return;
            Step();
            StepsLastFrame = 1;
            ApplyTransform();
        }

        /// <summary>
        /// 只收不算：排空已到的 ack 并推进显示，不产生新输入。
        /// 用来验证「停手之后在途输入自己追平」，也用于回前台排空。
        /// </summary>
        public int DrainOnly()
        {
            if (_predictor == null) return 0;
            int n = _net != null ? _net.DrainAcks() : 0;
            if (_net == null) _predictor.StepDisplay(FixedDt);
            ApplyTransform();
            return n;
        }

        private void Step()
        {
            Stopwatch sw = Stopwatch.StartNew();
            if (_net != null)
            {
                _net.Tick(Dir, FixedDt);              // 预测 + 上行 + 消费 ack + 显示推进
            }
            else
            {
                _predictor.ApplyInput(Dir, FixedDt);  // 离线：只做本地预测
                _predictor.StepDisplay(FixedDt);
            }
            sw.Stop();

            LastStepMs = sw.Elapsed.TotalMilliseconds;
            if (LastStepMs > MaxStepMs) MaxStepMs = LastStepMs;
            _samplesUs.Add(LastStepMs * 1000.0);
            FixedTicks++;
        }

        private void ApplyTransform()
        {
            if (_predictor == null) return;
            float d = _predictor.DisplayPosition;
            double move = Math.Abs(d - _prevDisplay);
            if (move > MaxFrameMove) MaxFrameMove = move;
            _prevDisplay = d;
            transform.position = new Vector3(d, 0f, 0f);
        }

        /// <summary>切后台/失焦：冻结预测与显示。</summary>
        public void SetPaused(bool paused)
        {
            if (paused == IsPaused) return;
            IsPaused = paused;
            if (paused) return;

            // 回前台：先把这段时间攒下的 ack 全部消费掉（只对账，不补播输入），
            // 再把显示位置直接对齐，避免开局滑一段。
            int drained = 0;
            if (_net != null)
            {
                int got;
                while (drained < 512 && (got = _net.DrainAcks()) > 0) drained += got;
            }
            float before = _predictor.DisplayPosition;
            _predictor.SnapDisplay();
            double snap = Math.Abs(_predictor.DisplayPosition - before);
            if (snap > MaxResumeSnap) MaxResumeSnap = snap;
            _prevDisplay = _predictor.DisplayPosition;
            ResumeDrains += drained;
            ApplyTransform();
        }

        private void OnApplicationPause(bool paused)
        {
            SetPaused(paused);
        }

        private void OnApplicationFocus(bool focused)
        {
            SetPaused(!focused);
        }

        private void OnDestroy()
        {
            Shutdown();
        }

        /// <summary>主动断开（OnDestroy 之外，测试收尾时显式调用，保证端口立刻释放）。</summary>
        public void Shutdown()
        {
            if (_net != null)
            {
                _net.Dispose();
                _net = null;
            }
        }

        /// <summary>测试钩子：模拟服务器一次性把权威位置纠正到这里（走同一条和解路径）。</summary>
        public void ForceServerCorrection(float authorityPos)
        {
            _predictor.Reconcile(authorityPos, 0);
            ApplyTransform();
        }

        /// <summary>固定步成本分位（微秒）：引擎一帧里预测 + 发 + 和解 + 显示的总开销。</summary>
        public void Percentiles(out double p50, out double p95, out double p99)
        {
            p50 = 0; p95 = 0; p99 = 0;
            if (_samplesUs.Count < 2) return;
            List<double> copy = new List<double>(_samplesUs);
            copy.Sort();
            p50 = copy[(int)(copy.Count * 0.50)];
            p95 = copy[(int)(copy.Count * 0.95)];
            int i99 = (int)(copy.Count * 0.99);
            if (i99 >= copy.Count) i99 = copy.Count - 1;
            p99 = copy[i99];
        }

        /// <summary>超过阈值的步数（用来把「OS 抢占」和「预测本身的开销」分开）。</summary>
        public int StepsOverUs(double us)
        {
            int n = 0;
            for (int i = 0; i < _samplesUs.Count; i++) if (_samplesUs[i] > us) n++;
            return n;
        }

        public double MaxStepUs { get { return MaxStepMs * 1000.0; } }

        public int SampleCount { get { return _samplesUs.Count; } }
    }
}
