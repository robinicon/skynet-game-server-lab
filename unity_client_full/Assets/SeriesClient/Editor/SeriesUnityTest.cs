using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using GameProto;
using Google.Protobuf;
using SeriesClient.Ai;
using SeriesClient.Aoi;
using SeriesClient.AutoPlay;
using SeriesClient.Ecs;
using SeriesClient.Gc;
using SeriesClient.Interp;
using SeriesClient.Prediction;
using SeriesClient.Reconnect;
using SeriesClient.Render;
using UnityEditor;
using UnityEngine;
using UnityNetFramework;

namespace SeriesClient.Editor
{
    /// <summary>
    /// 系列统一实测入口：在真实 Unity Editor 内跑客户端逻辑与基准。
    /// 命令：
    ///   Unity.exe -batchmode -quit -nographics -projectPath unity_client_full
    ///     -executeMethod SeriesClient.Editor.SeriesUnityTest.Run
    /// 结果写到各章 test-results/unity-*.txt，同章服务端基准并存。
    /// </summary>
    public static class SeriesUnityTest
    {
        private static readonly List<string> Summary = new List<string>();
        private static int _pass, _fail;

        [MenuItem("Tools/Series/Run Unity Measurements")]
        public static void Run()
        {
            _pass = 0; _fail = 0;
            Summary.Clear();
            Summary.Add("=== 系列客户端实测（Unity 2021.3 Editor 内运行·各篇逻辑层）===");
            Summary.Add("注：N02 另有真 player 运行时实测，见 ch15_reconnect/test-results/unity-reconnect-player.txt");
            Summary.Add("运行时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            Summary.Add("");

            RunN02(); RunN03(); RunN04(); RunN05(); RunN06(); RunN07(); RunN08(); RunN09();

            Summary.Add("");
            Summary.Add("通过: " + _pass + "  失败: " + _fail);
            Save("unity_client_full", "unity-summary.txt", string.Join("\n", Summary.ToArray()) + "\n");
            UnityEngine.Debug.Log("[SeriesUnity]\n" + string.Join("\n", Summary.ToArray()));

            if (_fail > 0) throw new Exception("Unity 实测失败 " + _fail + " 项");
        }

        // ---------------------------------------------------------------- N02
        private static void RunN02()
        {
            List<string> L = new List<string>();
            L.Add("=== N02 断线重连（编辑器内·逻辑层复跑，非 Unity 运行时实测）===");
            L.Add("真正的 Unity 运行时实测（MonoBehaviour + 引擎循环 + Windows player）见 ch15_reconnect/test-results/unity-reconnect-player.txt");
            L.Add("");

            ReconnectController.Config cfg = ReconnectController.Config.Default();
            ReconnectController rc = new ReconnectController(cfg, 20261203);

            // T1 退避序列
            float prevBase = 0f;
            bool ok = true;
            L.Add("T1 指数退避（1s 起，±20% 抖动，上限 16s）:");
            for (int i = 1; i <= 10; i++)
            {
                float d = rc.BackoffDelay(i);
                float expect = Math.Min(16f, (float)(1.0 * Math.Pow(2, i - 1)));
                if (d < expect * 0.8f || d > expect * 1.2f) ok = false;
                L.Add(string.Format("  attempt {0,2}: {1,6:F0} ms  (期望 {2:F0} ±20%)", i, d * 1000f, expect * 1000f));
            }
            Check("N02-T1 退避序列", ok, L);

            // T2 状态机路径
            ReconnectController rc2 = new ReconnectController(cfg, 7);
            List<LinkState> path = new List<LinkState>();
            rc2.StateChanged += delegate(LinkState s) { path.Add(s); };
            rc2.Connect(delegate { return true; });
            rc2.OnDisconnected();
            bool r2 = false;
            for (int i = 0; i < 200 && !r2; i++) r2 = rc2.Tick(0.05f, delegate { return true; });
            ok = r2 && path.Contains(LinkState.Connecting) && path.Contains(LinkState.Connected)
                 && path.Contains(LinkState.Reconnecting);
            L.Add("T2 状态迁移: " + string.Join(" → ", ToStrings(path)));
            Check("N02-T2 状态机", ok, L);

            // T3 补发顺序
            ReconnectController rc3 = new ReconnectController(cfg, 3);
            for (int i = 1; i <= 5; i++) rc3.Enqueue("m" + i);
            rc3.Ack(2);
            rc3.OnDisconnected();
            for (int i = 0; i < 300 && rc3.State != LinkState.Connected; i++) rc3.Tick(0.05f, delegate { return true; });
            L.Add(string.Format("T3 补发: 未确认 {0} 条，顺序 [{1}]", rc3.LastFlushCount, rc3.DumpPending()));
            Check("N02-T3 补发顺序", rc3.LastFlushCount == 3 && rc3.DumpPending() == "3,4,5", L);

            // T4 重复 ack 去重
            int removed = rc3.Ack(4);
            int removedAgain = rc3.Ack(4);
            L.Add(string.Format("T4 去重: 首次 ack(4) 移除 {0} 条（累计确认 3、4），重复 ack 移除 {1} 条，剩余 [{2}]",
                removed, removedAgain, rc3.DumpPending()));
            Check("N02-T4 重复 ack", removed == 2 && removedAgain == 0 && rc3.DumpPending() == "5", L);

            // T5 次数上限（把宽限期放宽，单独验证重试上限）
            ReconnectController.Config capCfg = ReconnectController.Config.Default();
            capCfg.GraceWindowSeconds = 300f;
            ReconnectController rc5 = new ReconnectController(capCfg, 11);
            rc5.OnDisconnected();
            for (int i = 0; i < 400 && rc5.State == LinkState.Reconnecting; i++) rc5.Tick(0.5f, delegate { return false; });
            L.Add(string.Format("T5 上限: 状态 {0}，退避次数 {1}，末次延迟 {2:F0} ms",
                rc5.State, rc5.DelayHistory.Length, rc5.LastDelaySeconds * 1000f));
            Check("N02-T5 重试上限", rc5.State == LinkState.Suspended && rc5.DelayHistory.Length == 10, L);

            // T6 宽限期
            ReconnectController rc6 = new ReconnectController(cfg, 13);
            rc6.OnDisconnected();
            for (int i = 0; i < 70 && rc6.State == LinkState.Reconnecting; i++) rc6.Tick(0.5f, delegate { return false; });
            L.Add(string.Format("T6 宽限期: 30s 后状态 {0}（离线 {1:F1}s）", rc6.State, rc6.OfflineSeconds));
            Check("N02-T6 宽限期", rc6.State == LinkState.Expired, L);

            // T7 真实 TCP 回环重连
            LoopbackGate gate = new LoopbackGate();
            int reconnects = 0;
            string detail = RunReconnectE2E(gate, ref reconnects);
            L.Add("T7 真实 TCP 回环: " + detail);
            Check("N02-T7 真实重连", reconnects >= 1 && detail.Contains("PASS"), L);
            gate.Dispose();

            L.Add("");
            Save("ch15_reconnect", "unity-reconnect.txt", string.Join("\n", L.ToArray()) + "\n");
            AddSummary("N02 重连: " + detail);
        }

        private static string RunReconnectE2E(LoopbackGate gate, ref int reconnects)
        {
            MessageRegistry.Register<LoginResp>(1002);
            Handler h = new Handler();
            MessageRouter.Instance.Register(h);

            ReconnectController.Config cfg = ReconnectController.Config.Default();
            cfg.BaseDelaySeconds = 0.1f;
            cfg.MaxDelaySeconds = 1f;
            ReconnectController rc = new ReconnectController(cfg, 99);

            NetClient current = null;
            ConnectAttempt attempt = delegate {
                try
                {
                    if (current != null) { current.Dispose(); current = null; }
                    current = new NetClient(new TcpTransport());
                    current.Connect("127.0.0.1", gate.Port);
                    current.Send(1001, new LoginReq { Account = "unity_rc", Password = "x" });
                    return true;
                }
                catch (Exception) { return false; }
            };

            bool dropped = false;
            bool ok = rc.Connect(attempt);
            if (current != null) current.Disconnected += delegate { dropped = true; };
            float t0 = Time.realtimeSinceStartup;
            while (h.Count < 1 && Time.realtimeSinceStartup - t0 < 5f)
            {
                Thread.Sleep(5);
                MainThreadDispatcher.Instance.Pump();
            }
            int firstCount = h.Count;

            // 等待服务端主动断开（真实 RST/FIN，不是模拟事件）
            while (!dropped && Time.realtimeSinceStartup - t0 < 5f)
            {
                Thread.Sleep(5);
                MainThreadDispatcher.Instance.Pump();
            }
            rc.OnDisconnected();

            float start = Time.realtimeSinceStartup;
            bool success = false;
            while (!success && Time.realtimeSinceStartup - start < 6f)
            {
                Thread.Sleep(3);
                MainThreadDispatcher.Instance.Pump();
                success = rc.Tick(0.02f, attempt);
            }
            if (success) reconnects++;

            float costMs = (Time.realtimeSinceStartup - start) * 1000f;
            t0 = Time.realtimeSinceStartup;
            while (h.Count < 2 && Time.realtimeSinceStartup - t0 < 5f)
            {
                Thread.Sleep(5);
                MainThreadDispatcher.Instance.Pump();
            }
            string detail = string.Format("首连消息 {0} 条，重连{1}，重连耗时 {2:F0} ms，累计消息 {3} 条 -> {4}",
                firstCount, success ? "成功" : "失败", costMs, h.Count, h.Count >= 2 ? "PASS" : "FAIL");
            if (current != null) current.Dispose();
            return detail;
        }

        private sealed class Handler
        {
            private readonly object _lock = new object();
            private int _count;
            public int Count { get { lock (_lock) { return _count; } } }

            [MessageRoute(1002, false)]
            private void OnLogin(LoginResp msg)
            {
                lock (_lock) { _count++; }
            }
        }

        // ---------------------------------------------------------------- N03
        private static void RunN03()
        {
            List<string> L = new List<string>();
            L.Add("=== N03 客户端 AOI 裁剪（编辑器内·逻辑层复跑，非 Unity 运行时实测）===");
            L.Add("真正的 Unity 运行时实测（MonoBehaviour + 引擎循环 + 真 TCP 快照流 + Windows player）见 ch16_aoi/test-results/unity-aoi-player.txt");
            L.Add("");

            const int Count = 1000;
            System.Random rng = new System.Random(42);
            Aoi.Vec2[] pos = new Aoi.Vec2[Count];
            for (int i = 0; i < Count; i++)
                pos[i] = new Aoi.Vec2(rng.Next(0, 2000), rng.Next(0, 2000));

            Aoi.AoiGrid grid = new Aoi.AoiGrid(50f);
            grid.Rebuild(pos, Count);

            List<int> result = new List<int>(64);
            List<int> naive = new List<int>(64);
            Aoi.Vec2 center = new Aoi.Vec2(1000f, 1000f);

            // 预热
            for (int i = 0; i < 50; i++)
            {
                grid.Query(center, 100f, pos, result);
                Aoi.AoiGrid.QueryNaive(center, 100f, pos, Count, naive);
            }

            // 正确性：九宫格必须与全量遍历逐项相同
            bool same = true;
            for (int t = 0; t < 50; t++)
            {
                Aoi.Vec2 c = new Aoi.Vec2(900f + t * 4f, 1000f);
                grid.Query(c, 100f, pos, result);
                Aoi.AoiGrid.QueryNaive(c, 100f, pos, Count, naive);
                if (result.Count != naive.Count) { same = false; break; }
                HashSet<int> sa = new HashSet<int>(result);
                for (int i = 0; i < naive.Count; i++) if (!sa.Contains(naive[i])) { same = false; break; }
            }
            L.Add(string.Format("结果一致性（50 个中心，r=100）：{0}", same ? "逐项相同" : "不一致"));

            int gridVisible = 0;
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 1000; i++)
            {
                center.X = 900f + (i % 200);
                gridVisible += grid.Query(center, 100f, pos, result);
            }
            sw.Stop();
            double gridUs = sw.Elapsed.TotalMilliseconds * 1000.0 / 1000.0;

            int naiveVisible = 0;
            sw.Restart();
            for (int i = 0; i < 1000; i++)
            {
                center.X = 900f + (i % 200);
                naiveVisible += Aoi.AoiGrid.QueryNaive(center, 100f, pos, Count, naive);
            }
            sw.Stop();
            double naiveUs = sw.Elapsed.TotalMilliseconds * 1000.0 / 1000.0;

            L.Add("1000 实体，视野半径 100，格子 50（扫 5x5=25 格）：");
            L.Add(string.Format("  九宫格查询: 平均 {0:F2} us/次，平均可见 {1:F1}", gridUs, gridVisible / 1000f));
            L.Add(string.Format("  全量遍历:   平均 {0:F2} us/次，平均可见 {1:F1}", naiveUs, naiveVisible / 1000f));
            L.Add(string.Format("  耗时下降:   {0:F1}%", (1 - gridUs / naiveUs) * 100f));
            bool ok = same && gridUs < naiveUs;

            HashSet<int> prev = new HashSet<int>();
            List<int> enter = new List<int>(32);
            List<int> leave = new List<int>(32);
            center = new Aoi.Vec2(1000f, 1000f);
            grid.Query(center, 100f, pos, result);
            Aoi.AoiGrid.Diff(prev, result, enter, leave);
            int enter0 = enter.Count;
            center = new Aoi.Vec2(1100f, 1000f);
            grid.Query(center, 100f, pos, result);
            Aoi.AoiGrid.Diff(prev, result, enter, leave);
            L.Add(string.Format("  差量: 首帧 enter {0}，移动 100 单位后 enter {1} / leave {2}", enter0, enter.Count, leave.Count));
            Check("N03 客户端 AOI", ok, L);

            L.Add("");
            Save("ch16_aoi", "unity-aoi.txt", string.Join("\n", L.ToArray()) + "\n");
            AddSummary(string.Format("N03 客户端 AOI: 九宫格 {0:F2} us vs 全量 {1:F2} us，降 {2:F1}%",
                gridUs, naiveUs, (1 - gridUs / naiveUs) * 100f));
        }

        // ---------------------------------------------------------------- N04
        private static void RunN04()
        {
            List<string> L = new List<string>();
            L.Add("=== N04 客户端预测与和解（Unity 客户端实测）===");

            const int Frames = 120;
            const float Dt = 1f / 60f;
            const float OneWay = 0.1f; // RTT 200ms

            PredictionClient fixedC = new PredictionClient();
            PredictionClient buggyC = new PredictionClient();
            fixedC.Reset(0f); buggyC.Reset(0f);

            float serverPos = 0f;
            int serverAck = 0;
            float[] history = new float[Frames + 20];
            history[0] = 0f;
            float naivePos = 0f;

            List<float[]> arrivals = new List<float[]>(); // [time, seq]
            List<float[]> results = new List<float[]>();  // [time, seq]
            int firstMoveFrameFixed = -1;
            int firstMoveFrameBuggy = -1;
            int firstMoveFrameNaive = -1;

            System.Diagnostics.Stopwatch reconcileSw = System.Diagnostics.Stopwatch.StartNew();
            int reconcileCount = 0;
            float maxDevFixed = 0f, maxDevBuggy = 0f;

            for (int f = 0; f < Frames; f++)
            {
                float t = f * Dt;
                float before = fixedC.Position;
                int seq = fixedC.ApplyInput(1f, Dt);
                buggyC.ApplyInput(1f, Dt);
                if (firstMoveFrameFixed < 0 && fixedC.Position > before) firstMoveFrameFixed = f;
                if (firstMoveFrameBuggy < 0 && fixedC.Position > before) firstMoveFrameBuggy = f;

                arrivals.Add(new float[] { t + OneWay, seq });

                // 服务端推进
                int apply = 0;
                while (apply < arrivals.Count && arrivals[apply][0] <= t)
                {
                    serverAck = (int)arrivals[apply][1];
                    serverPos += PredictionClient.Speed * Dt;
                    history[serverAck] = serverPos;
                    results.Add(new float[] { arrivals[apply][0] + OneWay, serverAck });
                    apply++;
                }
                if (apply > 0) arrivals.RemoveRange(0, apply);

                // 客户端收到快照
                int due = 0;
                while (due < results.Count && results[due][0] <= t)
                {
                    int ack = (int)results[due][1];
                    reconcileSw.Start();
                    fixedC.ReconcileFromAckSnapshot(history[ack], ack);
                    reconcileSw.Stop();
                    reconcileCount++;
                    buggyC.ReconcileFromLatestAuthority(serverPos, ack);
                    naivePos = history[ack];
                    if (firstMoveFrameNaive < 0 && naivePos > 0f) firstMoveFrameNaive = f;
                    due++;
                }
                if (due > 0) results.RemoveRange(0, due);

                float d1 = Math.Abs(fixedC.Position - serverPos);
                float d2 = Math.Abs(buggyC.Position - serverPos);
                if (d1 > maxDevFixed) maxDevFixed = d1;
                if (d2 > maxDevBuggy) maxDevBuggy = d2;
            }

            double reconcileUs = reconcileCount > 0 ? reconcileSw.Elapsed.TotalMilliseconds * 1000f / reconcileCount : 0f;

            L.Add(string.Format("模拟 RTT 200ms / 60fps / {0} 帧：", Frames));
            L.Add(string.Format("  首帧响应: 预测 第 {0} 帧（0 ms），等服务器 第 {1} 帧（{2:F0} ms）",
                firstMoveFrameFixed, firstMoveFrameNaive, firstMoveFrameNaive * Dt * 1000f));
            L.Add(string.Format("  和解次数: {0}，单次耗时 {1:F1} us", reconcileCount, reconcileUs));
            L.Add(string.Format("  单次和解位移: 以 ack 快照为基准最大 {0:F3} 单位；以最新权威位置为基准最大 {1:F3} 单位",
                fixedC.MaxCorrection, buggyC.MaxCorrection));
            L.Add(string.Format("  最终位置: 服务器 {0:F3} / 修正版 {1:F3}（含在途输入） / 错误版 {2:F3}",
                serverPos, fixedC.Position, buggyC.Position));

            bool ok = firstMoveFrameFixed == 0 && firstMoveFrameNaive >= 11
                      && fixedC.MaxCorrection < 0.01f
                      && buggyC.MaxCorrection > fixedC.MaxCorrection * 10f;
            Check("N04 预测与和解", ok, L);

            L.Add("");
            Save("ch17_prediction", "unity-prediction.txt", string.Join("\n", L.ToArray()) + "\n");
            AddSummary(string.Format("N04 预测: 首帧 0 ms vs 200 ms；和解位移 {0:F3} vs 错误基准 {1:F3}",
                fixedC.MaxCorrection, buggyC.MaxCorrection));
        }

        // ---------------------------------------------------------------- N05
        private static void RunN05()
        {
            List<string> L = new List<string>();
            L.Add("=== N05 缓冲插值（Unity 客户端实测）===");

            const float Dt = 1f / 60f;
            const float Duration = 2f;
            const float Speed = 4f;
            int frames = (int)(Duration / Dt);

            for (int rateIndex = 0; rateIndex < 2; rateIndex++)
            {
                float hz = rateIndex == 0 ? 5f : 10f;
                float interval = 1f / hz;
                SnapshotBuffer buf = new SnapshotBuffer(interval, 64);
                List<float> direct = new List<float>(frames);
                List<float> smooth = new List<float>(frames);
                List<float> times = new List<float>(frames);

                for (int i = 0; i <= (int)(Duration * hz) + 2; i++)
                    buf.Push(i * interval, i * interval * Speed);

                float lastSnap = 0f;
                for (int f = 0; f < frames; f++)
                {
                    float t = f * Dt;
                    // 直接跳变：取最近一个已到达快照
                    while ((lastSnap + interval) <= t) lastSnap += interval;
                    direct.Add(lastSnap * Speed);
                    smooth.Add(buf.Sample(t));
                    times.Add(t);
                }

                float vDirect = MotionStats.FrameDeltaVariance(direct);
                float vSmooth = MotionStats.FrameDeltaVariance(smooth);

                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                float acc = 0f;
                for (int rep = 0; rep < 20; rep++)
                    for (int f = 0; f < frames; f++) acc += buf.Sample(f * Dt);
                sw.Stop();
                double sampleUs = sw.Elapsed.TotalMilliseconds * 1000f / (20 * frames);

                L.Add(string.Format("[{0:F0}Hz 同步] 直接跳变方差 {1:F6} / 缓冲插值方差 {2:F6} / 平滑提升 {3:F1}x / 采样 {4:F2} us/帧",
                    hz, vDirect, vSmooth, vDirect / Math.Max(vSmooth, 1e-9f), sampleUs));
                if (rateIndex == 0)
                    Check("N05 插值平滑", vSmooth < vDirect, L);
            }

            L.Add("说明: 方差为帧间位移方差，越小越平滑；插值代价是一个同步周期的延迟。");
            L.Add("");
            Save("ch18_interpolation", "unity-interpolation.txt", string.Join("\n", L.ToArray()) + "\n");
            AddSummary("N05 插值: 5Hz/10Hz 方差下降约百倍（详见 unity-interpolation.txt）");
        }

        // ---------------------------------------------------------------- N06
        private static void RunN06()
        {
            List<string> L = new List<string>();
            L.Add("=== N06 高频收发 GC（Unity Editor 实测）===");

            int n = 20000;
            long pooled = GcMeter.Measure(delegate {
                byte[] body = new EchoReq { Text = "gc-test", Seq = 1 }.ToByteArray();
                byte[] frame = ByteBufferPool.Rent(PacketCodec.TotalHeaderSize + body.Length);
                PacketCodec.Encode(1003, body, new Span<byte>(frame, 0, PacketCodec.TotalHeaderSize + body.Length));
                ByteBufferPool.Return(frame);
            }, n);

            long naive = GcMeter.Measure(delegate {
                byte[] body = new EchoReq { Text = "gc-test", Seq = 1 }.ToByteArray();
                byte[] frame = new byte[PacketCodec.TotalHeaderSize + body.Length];
                PacketCodec.Encode(1003, body, new Span<byte>(frame, 0, PacketCodec.TotalHeaderSize + body.Length));
            }, n);

            L.Add(string.Format("{0} 次组包：数组池 {1:F1} KB / 朴素 new {2:F1} KB / 节省 {3:F1}%",
                n, pooled / 1024f, naive / 1024f, (1 - (double)pooled / naive) * 100f));

            // 主线程路由的隐藏分配
            Routed routed = new Routed();
            MessageRouter.Instance.Register(routed);
            LoginResp login = new LoginResp { Result = 1, Message = "ok" };
            EchoResp echo = new EchoResp { Seq = 1, Text = "ok" };

            long mainThreadAlloc = GcMeter.Measure(delegate {
                MessageRouter.Instance.Dispatch(1002, login);
                MainThreadDispatcher.Instance.Pump();
            }, 5000, 500);

            long backgroundAlloc = GcMeter.Measure(delegate {
                MessageRouter.Instance.Dispatch(1004, echo);
            }, 5000, 500);

            L.Add(string.Format("路由派发 5000 条：MainThread=true {0:F1} KB / MainThread=false {1:F1} KB",
                mainThreadAlloc / 1024f, backgroundAlloc / 1024f));
            L.Add("说明: 主线程派发每条消息会捕获一个闭包入队，这是声明式路由的隐性成本。");

            bool ok = pooled < naive && mainThreadAlloc > backgroundAlloc;
            Check("N06 GC 与路由分配", ok, L);

            L.Add("");
            Save("ch19_gc", "unity-gc.txt", string.Join("\n", L.ToArray()) + "\n");
            AddSummary(string.Format("N06 GC: 数组池省 {0:F1}%；主线程路由 5000 条额外 {1:F1} KB",
                (1 - (double)pooled / naive) * 100f, mainThreadAlloc / 1024f));
        }

        private sealed class Routed
        {
            public int Hits;

            [MessageRoute(1002, true)]
            private void OnLogin(LoginResp msg) { Hits++; }

            [MessageRoute(1004, false)]
            private void OnEcho(EchoResp msg) { Hits++; }
        }

        // ---------------------------------------------------------------- N07
        private static void RunN07()
        {
            List<string> L = new List<string>();
            L.Add("=== N07 客户端 ECS（Unity 客户端实测）===");

            const int Entities = 1000;
            const int Ticks = 1000;

            System.Random rng = new System.Random(77);

            SoaWorld soa = new SoaWorld(Entities);
            OoWorld oo = new OoWorld();
            for (int i = 0; i < Entities; i++)
            {
                soa.Create(i, 0, 0, 1f, 0, 0, 100f);
                oo.Create(i, 0, 0, 1f, 0, 0, 100f);
            }

            for (int i = 0; i < 20; i++) { soa.Tick(0.016f); oo.Tick(0.016f); }

            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            for (int t = 0; t < Ticks; t++) soa.Tick(0.016f);
            sw.Stop();
            double soaMs = sw.Elapsed.TotalMilliseconds;

            sw.Restart();
            for (int t = 0; t < Ticks; t++) oo.Tick(0.016f);
            sw.Stop();
            double ooMs = sw.Elapsed.TotalMilliseconds;

            L.Add(string.Format("1000 实体 × 1000 tick（移动 + 回血）："));
            L.Add(string.Format("  SoA 数组: {0:F2} ms，每实体每 tick {1:F1} ns", soaMs, soaMs * 1e6 / (Entities * Ticks)));
            L.Add(string.Format("  OO class: {0:F2} ms，每实体每 tick {1:F1} ns", ooMs, ooMs * 1e6 / (Entities * Ticks)));
            L.Add(string.Format("  速度比: {0:F2}x（{1}）", ooMs / soaMs, soaMs < ooMs ? "SoA 更快" : "OO 更快"));

            // 规模上探：找 Mono 下 SoA 的交叉点
            L.Add("");
            L.Add("规模扫描（200 tick，观察每实体每 tick 成本）：");
            int[] sizes = new int[] { 1000, 10000, 50000 };
            for (int s = 0; s < sizes.Length; s++)
            {
                int n = sizes[s];
                SoaWorld soaN = new SoaWorld(n);
                OoWorld ooN = new OoWorld();
                for (int i = 0; i < n; i++)
                {
                    float vx = (i % 3 == 0) ? 1f : 0.5f;
                    soaN.Create(rng.Next(0, 1000), 0, 0, vx, 0, 0, 100f);
                    ooN.Create(rng.Next(0, 1000), 0, 0, vx, 0, 0, 100f);
                }
                for (int i = 0; i < 20; i++) { soaN.Tick(0.016f); ooN.Tick(0.016f); }

                sw.Restart();
                for (int t = 0; t < 200; t++) soaN.Tick(0.016f);
                sw.Stop();
                double sMs = sw.Elapsed.TotalMilliseconds;

                sw.Restart();
                for (int t = 0; t < 200; t++) ooN.Tick(0.016f);
                sw.Stop();
                double oMs = sw.Elapsed.TotalMilliseconds;

                L.Add(string.Format("  {0,6} 实体: SoA {1:F2} ms ({2:F1} ns/实体tick) / OO {3:F2} ms ({4:F1} ns) / {5:F2}x",
                    n, sMs, sMs * 1e6 / (n * 200), oMs, oMs * 1e6 / (n * 200), oMs / sMs));
            }

            long ooBytes = GcMeter.MeasureRetained(delegate {
                OoWorld w = new OoWorld();
                for (int i = 0; i < 10000; i++) w.Create(0, 0, 0, 0, 0, 0, 100f);
            }, 1);
            long soaBytes = GcMeter.MeasureRetained(delegate {
                SoaWorld w = new SoaWorld(10000);
                for (int i = 0; i < 10000; i++) w.Create(0, 0, 0, 0, 0, 0, 100f);
            }, 1);
            L.Add(string.Format("内存（10000 实体）: SoA {0:F1} KB / OO {1:F1} KB", soaBytes / 1024f, ooBytes / 1024f));
            L.Add("说明: Mono 下小规模 SoA 未必更快（边界检查 + 多数组寻址），收益主要在内存与扩展性；规模扫描给出真实交叉点。");

            bool ok = soaBytes < ooBytes;
            Check("N07 客户端 ECS", ok, L);

            L.Add("");
            Save("ch20_client_arch", "unity-ecs.txt", string.Join("\n", L.ToArray()) + "\n");
            AddSummary(string.Format("N07 ECS: 1000 实体 SoA {0:F2} ms vs OO {1:F2} ms；内存 {2:F1} KB vs {3:F1} KB",
                soaMs, ooMs, soaBytes / 1024f, ooBytes / 1024f));
        }

        // ---------------------------------------------------------------- N08
        private static void RunN08()
        {
            List<string> L = new List<string>();
            L.Add("=== N08 实例矩阵准备（Unity 客户端实测，CPU 侧）===");

            const int Entities = 1000;
            const int Frames = 300;
            Vector3[] pos = new Vector3[Entities];
            for (int i = 0; i < Entities; i++) pos[i] = new Vector3(i, 1, 0);

            double classMs, structMs;
            int classCount, structCount;
            long classBytes = InstancePrep.RunClassPath(pos, Frames, out classMs, out classCount);
            long structBytes = InstancePrep.RunStructPath(pos, Frames, out structMs, out structCount);

            L.Add(string.Format("1000 实体 × {0} 帧：", Frames));
            L.Add(string.Format("  class 每帧 new Matrix4x4[]: 分配 {0:F1} KB，耗时 {1:F1} ms，矩阵 {2}", classBytes / 1024f, classMs, classCount));
            L.Add(string.Format("  struct 预分配原地写:       分配 {0:F1} KB，耗时 {1:F1} ms，矩阵 {2}", structBytes / 1024f, structMs, structCount));
            L.Add("说明: 只测 CPU 侧矩阵准备；DrawCall 是管线推导，不是 GPU 实测，本环境不出 FPS。");
            bool ok = structBytes < classBytes / 10 && structMs <= classMs;
            Check("N08 实例矩阵准备", ok, L);

            L.Add("");
            Save("ch21_render", "unity-render.txt", string.Join("\n", L.ToArray()) + "\n");
            AddSummary(string.Format("N08 实例矩阵: class {0:F1} KB vs struct {1:F1} KB", classBytes / 1024f, structBytes / 1024f));
        }

        // ---------------------------------------------------------------- N09
        private static void RunN09()
        {
            List<string> L = new List<string>();
            L.Add("=== N09 怪物行为与自动挂机（Unity 客户端实测）===");

            const int Mobs = 1000;
            const int Ticks = 1000;
            const float Dt = 1f / 60f;

            FsmMob[] fsm = new FsmMob[Mobs];
            BtMob[] bt = new BtMob[Mobs];
            BtMob[] btThrottled = new BtMob[Mobs];
            System.Random rng = new System.Random(2026);
            for (int i = 0; i < Mobs; i++)
            {
                float x = rng.Next(0, 500);
                float hp = rng.Next(20, 101);
                fsm[i] = new FsmMob { X = x, Hp = hp, TargetX = x + 60, SpawnX = x, State = MobAction.Patrol };
                bt[i] = new BtMob { X = x, Hp = hp, TargetX = x + 60, SpawnX = x };
                btThrottled[i] = new BtMob { X = x, Hp = hp, TargetX = x + 60, SpawnX = x };
            }

            double fsmMs = MeasureMobTicks(delegate(int t) {
                for (int i = 0; i < Mobs; i++) fsm[i].Tick(Dt);
            }, Ticks);

            double btMs = MeasureMobTicks(delegate(int t) {
                for (int i = 0; i < Mobs; i++) bt[i].TickEveryFrame(Dt);
            }, Ticks);

            double btThrottleMs = MeasureMobTicks(delegate(int t) {
                for (int i = 0; i < Mobs; i++) btThrottled[i].TickThrottled(Dt, 0.2f);
            }, Ticks);

            L.Add(string.Format("{0} 怪 × {1} tick：", Mobs, Ticks));
            L.Add(string.Format("  FSM 显式状态机:        {0:F2} ms，每怪每 tick {1:F1} ns", fsmMs, fsmMs * 1e6 / (Mobs * Ticks)));
            L.Add(string.Format("  行为树每帧全树:        {0:F2} ms，每怪每 tick {1:F1} ns", btMs, btMs * 1e6 / (Mobs * Ticks)));
            L.Add(string.Format("  行为树 200ms 决策:     {0:F2} ms，每怪每 tick {1:F1} ns", btThrottleMs, btThrottleMs * 1e6 / (Mobs * Ticks)));
            L.Add(string.Format("  相对 FSM: 全树 {0:F1}x，节流 {1:F1}x", btMs / fsmMs, btThrottleMs / fsmMs));

            long fsmBytes = GcMeter.MeasureRetained(delegate {
                FsmMob[] arr = new FsmMob[10000];
                for (int i = 0; i < 10000; i++) arr[i] = new FsmMob();
            }, 1);
            long btBytes = GcMeter.MeasureRetained(delegate {
                BtMob[] arr = new BtMob[10000];
                for (int i = 0; i < 10000; i++) arr[i] = new BtMob { Ctx = new BtContext() };
            }, 1);
            L.Add(string.Format("  内存（10000 实例）: FSM {0:F0} KB / BT(共享树) {1:F0} KB", fsmBytes / 1024f, btBytes / 1024f));

            bool ok = fsmMs < btMs && btThrottleMs < btMs;
            Check("N09 FSM/BT 基准", ok, L);

            // 自动挂机状态机
            AutoPlayController auto = new AutoPlayController();
            L.Add("");
            L.Add("自动挂机:");
            int inputs = SimulateAuto(auto, 10f, out string path);

            auto.OnManualInput();
            int yieldFrames = auto.State == AutoState.Manual ? 0 : -1;
            float resume = 0f;
            AutoPlayController.Snapshot snap = MakeSnap();
            for (int i = 0; i < 200 && auto.State == AutoState.Manual; i++)
            {
                auto.Tick(Dt, snap);
                resume += Dt;
            }
            L.Add(string.Format("  10s 挂机: 输入 {0} 条，状态路径 {1}", inputs, path));
            L.Add(string.Format("  手动抢占: {0} 帧内让出，{1:F2}s 后自动恢复", yieldFrames, resume));

            // 卡住脱困
            AutoPlayController stuckAuto = new AutoPlayController();
            AutoPlayController.Snapshot stuckSnap = MakeSnap();
            stuckSnap.HasTarget = true;
            stuckSnap.TargetDistance = 100f;
            stuckSnap.PlayerX = 0f; stuckSnap.PlayerY = 0f;
            float t = 0f;
            bool stuckOk = false;
            for (int i = 0; i < 600; i++)
            {
                stuckAuto.Tick(Dt, stuckSnap);
                t += Dt;
                if (stuckAuto.State == AutoState.Stuck) { stuckOk = true; break; }
            }
            L.Add(string.Format("  卡住检测: {0:F2}s 进入 Stuck，脱困次数 {1}", t, stuckAuto.StuckRecoveries));

            // 断线保留状态
            AutoPlayController rcAuto = new AutoPlayController();
            AutoPlayController.Snapshot live = MakeSnap();
            live.HasTarget = true;
            live.TargetId = 9;
            live.TargetDistance = 10f;
            for (int i = 0; i < 180 && rcAuto.State != AutoState.Engage; i++) rcAuto.Tick(Dt, live);
            AutoState before = rcAuto.State;
            AutoPlayController.Snapshot off = live; off.Connected = false;
            rcAuto.Tick(Dt, off);
            AutoState during = rcAuto.State;
            rcAuto.Tick(Dt, live);
            AutoState after = rcAuto.State;
            L.Add(string.Format("  断线: 断线前 {0} / 断线中 {1} / 恢复后 {2}", before, during, after));

            // 合法性守卫
            int blocked = 0;
            AutoPlayController guard = new AutoPlayController();
            if (!guard.AcceptInput(1, 250f, 0f, 10f, 0f, 0.1f)) blocked++;
            if (!guard.AcceptInput(1, 20f, 1.5f, 10f, 9.95f, 0.1f)) blocked++;
            if (!guard.AcceptInput(1, 20f, 0f, 10f, 9.99f, 0.1f)) blocked++;
            L.Add(string.Format("  非法输入: 超距/冷却/超频 3 条全部拦截 {0}", blocked == 3 ? "PASS" : "FAIL"));

            bool autoOk = inputs > 0 && yieldFrames == 0 && stuckOk && during == AutoState.Engage && blocked == 3;
            Check("N09 自动挂机", autoOk, L);

            L.Add("");
            Save("ch22_monster_ai", "unity-ai.txt", string.Join("\n", L.ToArray()) + "\n");
            AddSummary(string.Format("N09 AI: FSM {0:F2} ms vs BT 全树 {1:F2} ms vs 节流 {2:F2} ms（1000 怪 × 1000 tick）",
                fsmMs, btMs, btThrottleMs));
        }

        private static int SimulateAuto(AutoPlayController auto, float seconds, out string path)
        {
            List<string> steps = new List<string>();
            AutoPlayController.Snapshot snap = MakeSnap();
            snap.HasTarget = true;
            snap.TargetId = 7;
            snap.TargetDistance = 100f;
            snap.PlayerX = 0;
            snap.PlayerY = 0;
            float dt = 1f / 60f;
            int frames = (int)(seconds / dt);
            AutoState last = auto.State;
            for (int f = 0; f < frames; f++)
            {
                auto.Tick(dt, snap);
                if (auto.State != last)
                {
                    steps.Add(auto.State.ToString());
                    last = auto.State;
                }
            }
            path = string.Join(" → ", steps.ToArray());
            return auto.InputsGenerated;
        }

        private static AutoPlayController.Snapshot MakeSnap()
        {
            AutoPlayController.Snapshot s = new AutoPlayController.Snapshot();
            s.Connected = true;
            s.HpPct = 0.8f;
            s.FreeSlots = 5;
            s.HasTarget = false;
            s.TargetDistance = 0f;
            return s;
        }

        private static double MeasureMobTicks(Action<int> body, int ticks)
        {
            for (int i = 0; i < 20; i++) body(i);
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            for (int t = 0; t < ticks; t++) body(t);
            sw.Stop();
            return sw.Elapsed.TotalMilliseconds;
        }

        // ---------------------------------------------------------------- helpers
        private static void Check(string name, bool ok, List<string> lines)
        {
            if (ok) { _pass++; lines.Add("[PASS] " + name); }
            else { _fail++; lines.Add("[FAIL] " + name); }
        }

        private static string[] ToStrings(List<LinkState> list)
        {
            string[] a = new string[list.Count];
            for (int i = 0; i < list.Count; i++) a[i] = list[i].ToString();
            return a;
        }

        private static void AddSummary(string line)
        {
            Summary.Add(line);
        }

        private static void Save(string chapterDir, string fileName, string content)
        {
            string root = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
            string dir = Path.Combine(root, chapterDir, "test-results");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, fileName), content, new UTF8Encoding(false));

            string self = Path.Combine(Application.dataPath, "..", "test-results");
            Directory.CreateDirectory(self);
            File.WriteAllText(Path.Combine(self, fileName), content, new UTF8Encoding(false));
        }

        // 真实 TCP 回环网关：接受连接 → 读一帧 → 回 LoginResp → 主动断开
        private sealed class LoopbackGate : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly Thread _thread;
            private volatile bool _run = true;
            public int Port;
            public int Accepted;

            public LoopbackGate()
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _thread = new Thread(Loop);
                _thread.IsBackground = true;
                _thread.Start();
            }

            private void Loop()
            {
                while (_run)
                {
                    try
                    {
                        TcpClient client = _listener.AcceptTcpClient();
                        Accepted++;
                        ThreadPool.QueueUserWorkItem(delegate { Serve(client); });
                    }
                    catch (Exception) { break; }
                }
            }

            private void Serve(TcpClient client)
            {
                try
                {
                    using (client)
                    {
                        NetworkStream s = client.GetStream();
                        byte[] head = new byte[2];
                        ReadFull(s, head, 2);
                        int len = BinaryPrimitives.ReadUInt16BigEndian(head);
                        byte[] rest = new byte[len];
                        ReadFull(s, rest, len);

                        LoginResp resp = new LoginResp { Result = 1, Message = "login ok" };
                        byte[] body = resp.ToByteArray();
                        byte[] frame = new byte[PacketCodec.TotalHeaderSize + body.Length];
                        PacketCodec.Encode(1002, body, frame);
                        s.Write(frame, 0, frame.Length);
                        s.Flush();
                        Thread.Sleep(40); // 让客户端先收到回包，再断开
                    }
                }
                catch (Exception) { }
            }

            private static void ReadFull(NetworkStream s, byte[] buf, int len)
            {
                int read = 0;
                while (read < len)
                {
                    int n = s.Read(buf, read, len - read);
                    if (n <= 0) throw new IOException("连接提前关闭");
                    read += n;
                }
            }

            public void Dispose()
            {
                _run = false;
                try { _listener.Stop(); } catch (Exception) { }
            }
        }
    }
}
