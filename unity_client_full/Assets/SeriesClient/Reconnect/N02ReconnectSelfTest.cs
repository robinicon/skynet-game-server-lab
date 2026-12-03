using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace SeriesClient.Reconnect
{
    /// <summary>
    /// N02 的 Unity 侧实测：在真实 player 里跑真 MonoBehaviour + 真 TCP。
    /// 由 N02PlayerBuilder 打进 StandaloneWindows64，命令行 -results 指定输出路径，
    /// 跑完 Application.Quit(0/1)，退出码即结论。
    ///
    /// 与服务端/控制台的差别（这些只有 Unity 里测得到）：
    ///   - 状态机由引擎的 Update 驱动，时间是 Time.unscaledTimeAsDouble；
    ///   - 断线检测来自后台 I/O 线程的 EOF，经队列投递到主线程当帧处理；
    ///   - OnApplicationPause（切后台）期间必须冻结重连计时；
    ///   - timeScale=0（暂停菜单）时重连必须照常推进。
    /// </summary>
    public sealed class N02ReconnectSelfTest : MonoBehaviour
    {
        private readonly List<string> _lines = new List<string>();
        private int _pass;
        private int _fail;
        private double _deadline;
        private string _outPath;
        private LoopbackServer _server;
        private ReconnectClientBehaviour _client;

        private void Awake()
        {
            _outPath = ResolveOutPath();
            _deadline = Time.unscaledTimeAsDouble + 45.0;
        }

        private static string ResolveOutPath()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "-results") return args[i + 1];
            }
            return Path.Combine(Application.persistentDataPath, "n02-unity-player.txt");
        }

        private void Check(string name, bool ok, string detail)
        {
            if (ok) _pass++; else _fail++;
            string line = (ok ? "[PASS] " : "[FAIL] ") + name + (string.IsNullOrEmpty(detail) ? "" : "  " + detail);
            _lines.Add(line);
            Debug.Log("[N02] " + line);
        }

        private void Update()
        {
            if (!_finished && Time.unscaledTimeAsDouble > _deadline)
            {
                _lines.Add("TIMEOUT: 未在 45s 内跑完，已跑到第 " + Time.frameCount + " 帧");
                _fail++;
                Finish();
            }
        }

        private bool _finished;

        private System.Collections.IEnumerator Start()
        {
            Application.targetFrameRate = 60;

            int port = FreePort();
            _server = new LoopbackServer();
            _server.Start(port);

            GameObject go = new GameObject("ReconnectClient");
            _client = go.AddComponent<ReconnectClientBehaviour>();
            // 参数压缩：base 50ms、上限 400ms，验证的是曲线形状与封顶，不是真等 16 秒
            _client.Configure("127.0.0.1", port, 0.05f, 0.4f, 0.2f, 10, 30f, 20261203, 150);

            _lines.Add("=== N02 断线重连 · Unity player 实测（" + Application.unityVersion + " / " + Application.platform + "）===");
            _lines.Add("参数：base=0.05s max=0.4s jitter=±20% attempts=10 grace=30s connectTimeout=150ms");

            // ---------- T1 首连 ----------
            double t0 = Time.unscaledTimeAsDouble;
            _client.StartClient();
            while (Time.unscaledTimeAsDouble - t0 < 3.0 && _client.State != LinkState.Connected) yield return null;
            Check("T1 首连（异步 connect + 引擎帧驱动）", _client.State == LinkState.Connected,
                string.Format("耗时 {0:F0} ms，第 {1} 帧", (Time.unscaledTimeAsDouble - t0) * 1000.0, Time.frameCount));
            if (_client.State != LinkState.Connected) { Finish(); yield break; }

            // ---------- T2 真断线检测 ----------
            double tKill = Time.unscaledTimeAsDouble;
            _server.DropAll();
            while (Time.unscaledTimeAsDouble - tKill < 2.0 && _client.State != LinkState.Reconnecting) yield return null;
            double detectMs = (Time.unscaledTimeAsDouble - tKill) * 1000.0;
            Check("T2 真 FIN 断线检测（I/O 线程 EOF → 主线程队列）", _client.State == LinkState.Reconnecting,
                string.Format("检测延迟 {0:F1} ms", detectMs));

            // ---------- T3 退避形状（拒绝连接期间） ----------
            // 注意：真实尝试本身就是耗时操作（连不上要等 connectTimeout），
            // 所以「两次尝试的间隔」= 退避延迟 + 连接耗时。这里两个都记：
            // 调度延迟取自控制器 DelayHistory（纯退避值），间隔取观测墙钟。
            _server.StopListening();
            double tEnter = Time.unscaledTimeAsDouble;
            int startAttempts = _client.AttemptsStarted;
            List<double> attemptAt = new List<double>();
            int seen = _client.AttemptsStarted;
            double tBackoff = Time.unscaledTimeAsDouble;
            while (Time.unscaledTimeAsDouble - tBackoff < 6.0 && _client.AttemptsStarted - startAttempts < 5)
            {
                if (_client.AttemptsStarted != seen)
                {
                    seen = _client.AttemptsStarted;
                    attemptAt.Add(Time.unscaledTimeAsDouble);
                }
                yield return null;
            }

            int[] delays = _client.Controller.DelayHistory;
            int[] expect = new int[] { 50, 100, 200, 400, 400 };
            bool shapeOk = delays.Length >= 5;
            string delayText = "";
            for (int i = 0; i < delays.Length; i++)
            {
                delayText += (i > 0 ? " / " : "") + delays[i];
                if (i < expect.Length && (delays[i] < expect[i] * 0.8 - 2 || delays[i] > expect[i] * 1.2 + 2)) shapeOk = false;
            }

            Check("T3 退避递增与封顶（真实失败尝试）", shapeOk,
                "调度延迟 " + delayText + " ms（期望 50/100/200/400/400，±20%，同 seed 逐项可复现）；" +
                attemptAt.Count + " 次真实失败尝试，每次另含连接耗时（超时 150 ms）");

            // ---------- T4 恢复监听后自动重连 ----------
            _server.Start(port);   // 恢复监听，让下面的重连能成
            double tWait = Time.unscaledTimeAsDouble;
            while (Time.unscaledTimeAsDouble - tWait < 5.0 && _client.State != LinkState.Connected) yield return null;
            Check("T4 恢复监听后自动重连成功", _client.State == LinkState.Connected,
                string.Format("恢复监听后 {0:F0} ms 回到 Connected（未人工干预）", (Time.unscaledTimeAsDouble - tWait) * 1000.0));

            int beforePause = _client.AttemptsStarted;
            _client.gameObject.SendMessage("OnApplicationPause", true, SendMessageOptions.DontRequireReceiver);
            _server.DropAll();
            yield return new WaitForSecondsRealtime(0.6f);
            bool frozen = _client.AttemptsStarted == beforePause && _client.IsPaused;
            Check("T5 切后台（OnApplicationPause）期间不重连", frozen,
                string.Format("暂停 0.6s，尝试次数 {0} → {1}，状态 {2}", beforePause, _client.AttemptsStarted, _client.State));

            int resumeFrame = Time.frameCount;
            _client.gameObject.SendMessage("OnApplicationPause", false, SendMessageOptions.DontRequireReceiver);
            double tResume = Time.unscaledTimeAsDouble;
            while (Time.unscaledTimeAsDouble - tResume < 3.0 && _client.State != LinkState.Connected) yield return null;
            int frameLag = _client.LastAttemptFrame - resumeFrame;
            Check("T6 回前台立即重试（ForceRetryNow，不等退避）", _client.State == LinkState.Connected && frameLag <= 3,
                string.Format("恢复后第 {0} 帧发起尝试，{1:F0} ms 内重连成功", frameLag, (Time.unscaledTimeAsDouble - tResume) * 1000.0));

            // ---------- T7 timeScale=0 仍推进 ----------
            Time.timeScale = 0f;
            double tPaused = Time.unscaledTimeAsDouble;
            int attemptsAtPause = _client.AttemptsStarted;
            _server.DropAll();
            while (Time.unscaledTimeAsDouble - tPaused < 3.0 && _client.State != LinkState.Reconnecting)
            {
                yield return new WaitForSecondsRealtime(0.01f);
            }
            bool sawZeroDelta = false;
            while (Time.unscaledTimeAsDouble - tPaused < 5.0 && _client.State != LinkState.Connected)
            {
                if (Time.deltaTime == 0f) sawZeroDelta = true;
                yield return new WaitForSecondsRealtime(0.01f);
            }
            if (Time.deltaTime == 0f) sawZeroDelta = true;
            bool tsOk = _client.State == LinkState.Connected && sawZeroDelta && _client.AttemptsStarted > attemptsAtPause;
            Time.timeScale = 1f;
            Check("T7 timeScale=0（暂停菜单）下重连仍推进", tsOk,
                string.Format("timeScale=0 期间 deltaTime 观测为 0：{0}，尝试 {1}→{2}，{3:F0} ms 内重连成功",
                    sawZeroDelta, attemptsAtPause, _client.AttemptsStarted, (Time.unscaledTimeAsDouble - tPaused) * 1000.0));

            // ---------- T8 离线消息补发顺序 ----------
            _server.DropAll();
            double tQ = Time.unscaledTimeAsDouble;
            while (Time.unscaledTimeAsDouble - tQ < 2.0 && _client.State != LinkState.Reconnecting) yield return null;
            _client.EnqueueOutbound("m1");
            _client.EnqueueOutbound("m2");
            _client.EnqueueOutbound("m3");
            double tF = Time.unscaledTimeAsDouble;
            while (Time.unscaledTimeAsDouble - tF < 3.0 && _client.State != LinkState.Connected) yield return null;
            yield return new WaitForSecondsRealtime(0.25f);
            List<string> got = _server.Snapshot();
            string gotText = string.Join(",", got.ToArray());
            Check("T8 重连成功后离线消息按序补发", gotText == "m1,m2,m3", "服务端收到 [" + gotText + "]");

            Finish();
        }

        private void Finish()
        {
            if (_finished) { return; }
            _finished = true;

            _lines.Add(string.Empty);
            _lines.Add(string.Format("汇总: {0} PASS / {1} FAIL（Unity {2}，{3}）", _pass, _fail, Application.unityVersion, Application.platform));
            _lines.Add("说明：退避参数压缩为 50ms 起、上限 400ms，测的是曲线形状与封顶；真实 1s→16s 序列见 ch15_reconnect/test-results/reconnect-client.txt");

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_outPath));
                File.WriteAllText(_outPath, string.Join("\n", _lines.ToArray()) + "\n", new UTF8Encoding(false));
                Debug.Log("[N02] 结果写入 " + _outPath);
            }
            catch (Exception ex)
            {
                Debug.LogError("[N02] 写结果失败: " + ex);
            }

            try { if (_server != null) _server.Dispose(); } catch (Exception) { }

            Application.Quit(_fail == 0 ? 0 : 1);
        }

        private static int FreePort()
        {
            TcpListener l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }
    }

    /// <summary>测试用的回环网关：接受连接、记录收到的行、可以整批掐断、可以临时停监听。</summary>
    internal sealed class LoopbackServer : IDisposable
    {
        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _running;
        private readonly List<Socket> _clients = new List<Socket>();
        private readonly List<string> _lines = new List<string>();
        private readonly object _gate = new object();
        private int _port;

        public void Start(int port)
        {
            _port = port;
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _listener.Start();
            _running = true;
            _acceptThread = new Thread(AcceptLoop);
            _acceptThread.IsBackground = true;
            _acceptThread.Start();
        }

        public void StopListening()
        {
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch (Exception) { }
            _listener = null;
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    Socket c = _listener.AcceptSocket();
                    lock (_gate) { _clients.Add(c); }
                    ThreadPool.QueueUserWorkItem(delegate { ReadLoop(c); });
                }
                catch (Exception)
                {
                    return;
                }
            }
        }

        private void ReadLoop(Socket c)
        {
            byte[] buf = new byte[4096];
            StringBuilder sb = new StringBuilder();
            try
            {
                while (true)
                {
                    int n = c.Receive(buf);
                    if (n <= 0) break;
                    sb.Append(Encoding.ASCII.GetString(buf, 0, n));
                    string all = sb.ToString();
                    int idx;
                    while ((idx = all.IndexOf('\n')) >= 0)
                    {
                        string line = all.Substring(0, idx).Trim();
                        all = all.Substring(idx + 1);
                        if (line.Length > 0) { lock (_gate) { _lines.Add(line); } }
                    }
                    sb.Length = 0;
                    sb.Append(all);
                }
            }
            catch (Exception) { }
            finally
            {
                lock (_gate) { _clients.Remove(c); }
                try { c.Close(); } catch (Exception) { }
            }
        }

        public void DropAll()
        {
            lock (_gate)
            {
                foreach (Socket c in _clients)
                {
                    try { c.Close(); } catch (Exception) { }
                }
                _clients.Clear();
            }
        }

        public List<string> Snapshot()
        {
            lock (_gate) { return new List<string>(_lines); }
        }

        public void Dispose()
        {
            StopListening();
            DropAll();
        }

        public int Port { get { return _port; } }
    }
}
