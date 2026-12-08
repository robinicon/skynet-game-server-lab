using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace SeriesClient.Prediction
{
    /// <summary>
    /// N04 的 Unity 侧实测：在真 player（MonoBehaviour + Update + 真 TCP 回环）里跑预测和解。
    ///
    /// 只测引擎里才存在的东西：
    ///   - 帧时间抖动下固定步累加器是否还守得住（位移只由步数决定，卡顿只丢步不补播）；
    ///   - 真 TCP 下首帧响应到底落在第几帧、多少毫秒（不是常量除法，是时间戳数出来的）；
    ///   - 停手后在途输入自己 ack 回来、位置收敛到服务器（无强制赋值）；
    ///   - 切后台冻结、回前台只排空 ack 不补播；
    ///   - 一次 0.8 单位的纠正，Transform 每帧只动多少（硬纠正 vs 指数逼近）。
    /// </summary>
    public sealed class N04PredictionSelfTest : MonoBehaviour
    {
        private readonly List<string> _lines = new List<string>();
        private int _pass;
        private int _fail;
        private double _deadline;
        private string _outPath;

        private const float Dt = 1f / 60f;

        private void Awake()
        {
            _outPath = ResolveOutPath();
            _deadline = Time.unscaledTimeAsDouble + 90.0;
        }

        private static string ResolveOutPath()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "-results") return args[i + 1];
            }
            return Path.Combine(Application.persistentDataPath, "n04-prediction-player.txt");
        }

        private void Check(string name, bool ok, string detail)
        {
            if (ok) _pass++; else _fail++;
            string line = (ok ? "[PASS] " : "[FAIL] ") + name + (string.IsNullOrEmpty(detail) ? "" : "  " + detail);
            _lines.Add(line);
            Debug.Log("[N04] " + line);
        }

        private bool _finished;

        private void Update()
        {
            if (!_finished && Time.unscaledTimeAsDouble > _deadline)
            {
                _lines.Add("TIMEOUT: 未在 90s 内跑完，已跑到第 " + Time.frameCount + " 帧");
                _fail++;
                Finish();
            }
        }

        private PredictionClientBehaviour NewBehaviour(string name, PredictionClient client, PredictionNetClient net, bool autoStep)
        {
            GameObject go = new GameObject(name);
            PredictionClientBehaviour b = go.AddComponent<PredictionClientBehaviour>();
            b.AutoStep = autoStep;
            b.FixedDt = Dt;
            b.Configure(client, net);
            return b;
        }

        private IEnumerator Start()
        {
            Application.targetFrameRate = 60;

            _lines.Add("=== N04 客户端预测与和解 · Unity player 实测（" + Application.unityVersion + " / " + Application.platform + "）===");
            _lines.Add("参数：RTT 200ms（服务端各延迟 100ms 结算/回包）、60fps 固定步、速度 " + PredictionClient.Speed + " 单位/秒、第 60 个输入按 50% 结算");

            // ---------- T1 帧抖动下的固定步累加器 ----------
            {
                PredictionClient c = new PredictionClient(0f);
                c.Reset(0f);
                PredictionClientBehaviour b = NewBehaviour("JitterClient", c, null, true);
                b.Dir = 1f;
                yield return null;

                double startT = Time.unscaledTimeAsDouble;
                int frames = 0;
                int hitches = 0;
                double maxDelta = 0;
                int maxStepsInFrame = 0;
                while (Time.unscaledTimeAsDouble - startT < 1.5)
                {
                    frames++;
                    double d = Time.unscaledDeltaTime;
                    if (d > maxDelta) maxDelta = d;
                    if (b.StepsLastFrame > maxStepsInFrame) maxStepsInFrame = b.StepsLastFrame;
                    // 每 20 帧故意卡一下主线程：模拟加载/GC 造成的 40ms 长帧
                    if (frames % 20 == 0 && hitches < 5)
                    {
                        hitches++;
                        System.Threading.Thread.Sleep(120);   // 卡 120ms ≈ 7 步，超出单帧 4 步上限，必须丢
                    }
                    yield return null;
                }

                double elapsed = Time.unscaledTimeAsDouble - startT;
                double idealTicks = elapsed / Dt;
                double expectPos = b.FixedTicks * PredictionClient.Speed * Dt;
                double posErr = Math.Abs(c.Position - expectPos);
                bool ok = posErr < 1e-3 && b.FixedTicks >= idealTicks * 0.85 && b.FixedTicks <= idealTicks * 1.15
                          && maxStepsInFrame <= b.MaxStepsPerFrame && hitches >= 2 && b.DroppedSteps > 0;
                Check("T1 帧抖动下固定步位移仍严格可复现（卡顿只丢步、不补播）", ok,
                    string.Format("跑 {0} 帧 / {1:F2}s、卡 {2} 次：估算 {3:F0} 步，实跑 {4} 步，丢 {5} 步；最大单帧 {6:F1}ms、单帧最多 {7} 步（上限 {8}）；位移 {9:F4} = 步数×步长，误差 {10:F5}",
                        frames, elapsed, hitches, idealTicks, b.FixedTicks, b.DroppedSteps, maxDelta * 1000.0, maxStepsInFrame,
                        b.MaxStepsPerFrame, c.Position, posErr));

                UnityEngine.Object.Destroy(b.gameObject);
                yield return null;
            }

            // ---------- 真 TCP 回环：T2 首帧 / T3 收敛 / T6 成本 ----------
            int port;
            PredictionLoopbackServer server = new PredictionLoopbackServer();
            server.OneWayMs = 100;
            server.BlockedSeq = 60;
            server.Start(out port);

            PredictionClient netClient = new PredictionClient(0.25f);
            netClient.Reset(0f);
            PredictionNetClient net = new PredictionNetClient(netClient);
            if (!net.Connect("127.0.0.1", port, 2000))
            {
                Check("T2 连接回环服务器", false, "connect 失败");
                server.Dispose();
                Finish();
                yield break;
            }
            net.Start();
            server.WaitConnected(2000);

            PredictionClientBehaviour netB = NewBehaviour("PredictionClient", netClient, net, true);
            netB.Dir = 1f;

            // ---------- T2 首帧响应：实测时间戳，不是常量 ----------
            {
                double t0 = Time.unscaledTimeAsDouble;
                int startFrame = Time.frameCount;
                int localFrame = -1, remoteFrame = -1;
                double localMs = -1, remoteMs = -1;
                for (int i = 0; i < 40; i++)
                {
                    if (localFrame < 0 && netClient.Position > 0f)
                    {
                        localFrame = Time.frameCount - startFrame;
                        localMs = (Time.unscaledTimeAsDouble - t0) * 1000.0;
                    }
                    if (remoteFrame < 0 && net.LastServerPos > 0f)
                    {
                        remoteFrame = Time.frameCount - startFrame;
                        remoteMs = (Time.unscaledTimeAsDouble - t0) * 1000.0;
                    }
                    if (localFrame >= 0 && remoteFrame >= 0 && i > 20) break;
                    yield return null;
                }
                bool ok = localFrame >= 0 && remoteFrame > localFrame && remoteMs > 150.0;
                Check("T2 真 TCP 200ms RTT：本地第 1 帧就动，服务器权威要等一个 RTT", ok,
                    string.Format("本地第 {0} 帧（{1:F0} ms）位置 {2:F3}；服务器权威第 {3} 帧（{4:F0} ms）；差 {5:F0} ms",
                        localFrame, localMs, netClient.Position, remoteFrame, remoteMs, remoteMs - localMs));
            }

            // 继续跑满 120 步（含第 60 个输入被挡的那次纠正）
            while (netB.FixedTicks < 120) yield return null;

            // ---------- T3 停手收敛 ----------
            {
                // 停手：不再产生新输入，只把已到的 ack 排空
                netB.AutoStep = false;
                netB.Dir = 0f;
                double stopAt = Time.unscaledTimeAsDouble;
                while (Time.unscaledTimeAsDouble - stopAt < 1.0)
                {
                    netB.DrainOnly();
                    yield return null;
                }

                double p50, p95, p99;
                netB.Percentiles(out p50, out p95, out p99);
                double residual = Math.Abs(netClient.Position - net.LastServerPos);
                bool ok = residual < 0.01 && netClient.UnackedCount == 0 && net.ReceivedAcks >= 100 && net.ParseErrors == 0;
                Check("T3 停手后在途输入自己 ack 回来、位置收敛（无强制赋值）", ok,
                    string.Format("上行 {0} 帧、ack {1} 条、和解 {2} 次；残余偏差 {3:F4}，未确认 {4}，解析错误 {5}；单次和解 {6:F2} us，最大单次纠正 {7:F3}",
                        netB.FixedTicks, net.ReceivedAcks, net.ReconcileCalls, residual, netClient.UnackedCount, net.ParseErrors,
                        net.ReconcileCalls > 0 ? net.TotalReconcileMs * 1000.0 / net.ReconcileCalls : 0.0,
                        netClient.MaxCorrection));

                // ---------- T6 引擎帧内成本 ----------
                // P99 会被主线程被 OS 抢占的那一两次拉爆，所以把「预测本身」和「抢占」分开报
                int over2ms = netB.StepsOverUs(2000.0);
                bool okCost = p50 < 500.0 && p95 < 2000.0 && over2ms <= 2;
                Check("T6 单步（预测+发+和解+显示）落在引擎帧内", okCost,
                    string.Format("样本 {0} 步：P50 {1:F1} us / P95 {2:F0} us / P99 {3:F0} us、最大 {4:F0} us；超 2ms 的步 {5} 步（主线程被抢占，不是预测开销）；P50 占 60fps 预算 {6:F2}%",
                        netB.SampleCount, p50, p95, p99, netB.MaxStepUs, over2ms, p50 / 16670.0 * 100.0));
            }

            // ---------- T4 切后台冻结、回前台只排空不补播 ----------
            {
                netB.AutoStep = true;
                netB.Dir = 1f;
                for (int i = 0; i < 10; i++) yield return null;
                int ticksBefore = netB.FixedTicks;

                netB.gameObject.SendMessage("OnApplicationPause", true, SendMessageOptions.DontRequireReceiver);
                yield return new WaitForSecondsRealtime(0.35f);
                int ticksDuring = netB.FixedTicks;
                bool frozen = netB.IsPaused && ticksDuring == ticksBefore && netB.PausedFrames > 0;

                double beforeResume = netClient.DisplayPosition;
                netB.gameObject.SendMessage("OnApplicationPause", false, SendMessageOptions.DontRequireReceiver);
                int ticksAtResume = netB.FixedTicks;
                double snap = Math.Abs(netClient.DisplayPosition - beforeResume);
                int drains = netB.ResumeDrains;
                yield return null;
                int ticksAfterOneFrame = netB.FixedTicks;
                bool resumed = !netB.IsPaused && ticksAtResume == ticksDuring && drains > 0
                               && ticksAfterOneFrame - ticksDuring == 1;   // 只走正常的那一步，不补播
                bool ok = frozen && resumed && snap < 0.5;
                Check("T4 切后台冻结预测、回前台排空 ack 不补播", ok,
                    string.Format("暂停 {0} 帧内步数 {1}→{2}（未推进）；回前台排空 ack {3} 条、显示位置对齐跳变 {4:F4}；回前台第 1 帧只走 1 步（{5}→{6}，未补播 {7} 步）",
                        netB.PausedFrames, ticksBefore, ticksDuring, drains, snap, ticksDuring, ticksAfterOneFrame, netB.PausedFrames));
            }

            // ---------- T5 显示层平滑 vs 硬纠正（Transform 实测）----------
            {
                PredictionClient hardC = new PredictionClient(0f);
                hardC.Reset(0f);
                PredictionClientBehaviour hardB = NewBehaviour("HardClient", hardC, null, false);

                PredictionClient softC = new PredictionClient(0.25f);
                softC.Reset(0f);
                PredictionClientBehaviour softB = NewBehaviour("SoftClient", softC, null, false);

                yield return null;
                hardB.ForceServerCorrection(0.8f);
                softB.ForceServerCorrection(0.8f);
                yield return null;

                float prevHard = 0f, prevSoft = 0f;
                double hardJump = 0, softJump = 0;
                int softFrames = 0;
                for (int i = 0; i < 90; i++)
                {
                    hardB.StepOnce();
                    softB.StepOnce();
                    double dh = Math.Abs(hardB.transform.position.x - prevHard);
                    double ds = Math.Abs(softB.transform.position.x - prevSoft);
                    if (i == 0) hardJump = dh;
                    if (ds > softJump) softJump = ds;
                    prevHard = hardB.transform.position.x;
                    prevSoft = softB.transform.position.x;
                    softFrames++;
                    if (i > 0 && Math.Abs(softB.transform.position.x - 0.8f) < 1e-4) break;
                    yield return null;
                }

                bool ok = hardJump > 0.7 && softJump < hardJump / 3.0 && softFrames < 60
                          && Math.Abs(softB.transform.position.x - 0.8f) < 1e-3;
                Check("T5 0.8 单位纠正：Transform 单帧跳变被压到 1/3 以下且仍收敛", ok,
                    string.Format("硬纠正单帧 {0:F3}；平滑单帧最大 {1:F3}（压到 {2:F0}%），{3} 帧收敛到 {4:F3}",
                        hardJump, softJump, softJump / hardJump * 100.0, softFrames, softB.transform.position.x));

                UnityEngine.Object.Destroy(hardB.gameObject);
                UnityEngine.Object.Destroy(softB.gameObject);
            }

            _lines.Add(string.Format("网络：上行 {0} 帧、ack {1} 条、和解 {2} 次、解析错误 {3}", netB.FixedTicks, net.ReceivedAcks, net.ReconcileCalls, net.ParseErrors));
            netB.Shutdown();
            server.Dispose();
            Finish();
        }

        private void Finish()
        {
            if (_finished) return;
            _finished = true;

            _lines.Add(string.Empty);
            _lines.Add(string.Format("汇总: {0} PASS / {1} FAIL（Unity {2} / {3}）", _pass, _fail, Application.unityVersion, Application.platform));
            _lines.Add("说明：本文件是 player 内实测；纯逻辑层同一批数字见 ch17_prediction/test-results/prediction-client.txt，两份共用同一份 PredictionClient.cs");

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_outPath));
                File.WriteAllText(_outPath, string.Join("\n", _lines.ToArray()) + "\n", new UTF8Encoding(false));
                Debug.Log("[N04] 结果写入 " + _outPath);
            }
            catch (Exception ex)
            {
                Debug.LogError("[N04] 写结果失败: " + ex);
            }

            Application.Quit(_fail == 0 ? 0 : 1);
        }
    }
}
