using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace SeriesClient.Aoi
{
    /// <summary>
    /// N03 的 Unity 侧实测：在真实 player 里跑真 MonoBehaviour + 真 TCP 快照流。
    ///
    /// 只测 Unity 里才存在的东西：
    ///   - 单帧 AOI 成本落在引擎帧内（P50/P99，占 16.67ms 预算多少）；
    ///   - 网络帧积压时只应用最新帧（丢旧帧），不补播历史；
    ///   - 切后台期间不应用快照（OnApplicationPause），回前台立刻吃最新帧；
    ///   - enter/leave 驱动真实 GameObject 池（SetActive 复用，不 Instantiate/Destroy）。
    /// 逻辑正确性（与全量遍历逐项相同）在控制台层与编辑器套件里测，这里顺带用
    /// QueryNaive 交叉校验一次，确保引擎里跑的还是同一份 AoiGrid。
    /// </summary>
    public sealed class N03AoiSelfTest : MonoBehaviour
    {
        private readonly List<string> _lines = new List<string>();
        private int _pass;
        private int _fail;
        private double _deadline;
        private string _outPath;
        private SnapshotServer _server;
        private AoiClientBehaviour _client;
        private AoiSnapshotReceiver _receiver;
        private int _frameId;

        private const float Cell = 50f;
        private const float Radius = 100f;

        private void Awake()
        {
            _outPath = ResolveOutPath();
            _deadline = Time.unscaledTimeAsDouble + 60.0;
        }

        private static string ResolveOutPath()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "-results") return args[i + 1];
            }
            return Path.Combine(Application.persistentDataPath, "n03-aoi-player.txt");
        }

        private void Check(string name, bool ok, string detail)
        {
            if (ok) _pass++; else _fail++;
            string line = (ok ? "[PASS] " : "[FAIL] ") + name + (string.IsNullOrEmpty(detail) ? "" : "  " + detail);
            _lines.Add(line);
            Debug.Log("[N03] " + line);
        }

        private bool _finished;

        private void Update()
        {
            if (!_finished && Time.unscaledTimeAsDouble > _deadline)
            {
                _lines.Add("TIMEOUT: 未在 60s 内跑完，已跑到第 " + Time.frameCount + " 帧");
                _fail++;
                Finish();
            }
        }

        private void SendFrame(Vec2[] pos, int count)
        {
            StringBuilder sb = new StringBuilder(64 + count * 16);
            sb.Append('F').Append(',').Append(++_frameId).Append(',').Append(count);
            for (int i = 0; i < count; i++)
            {
                sb.Append(',').Append(pos[i].X.ToString("F0", CultureInfo.InvariantCulture));
                sb.Append(',').Append(pos[i].Y.ToString("F0", CultureInfo.InvariantCulture));
            }
            sb.Append('\n');
            _server.Send(sb.ToString());
        }

        private IEnumerator Start()
        {
            Application.targetFrameRate = 60;

            _lines.Add("=== N03 客户端 AOI · Unity player 实测（" + Application.unityVersion + " / " + Application.platform + "）===");
            _lines.Add("参数：cell=50 viewRadius=100 快照=全量位置（服务端已裁剪） 客户端按半径算格范围");

            int port = FreePort();
            _server = new SnapshotServer();
            _server.Start(port);

            GameObject go = new GameObject("AoiClient");
            _client = go.AddComponent<AoiClientBehaviour>();
            _client.Configure(Cell, Radius);
            _client.SelfPos = new Vec2(1000f, 1000f);

            _receiver = new AoiSnapshotReceiver();
            if (!_receiver.Connect("127.0.0.1", port, 500))
            {
                Check("T0 连接快照服务器", false, "connect 失败：" + _receiver.LastError);
                Finish();
                yield break;
            }
            _receiver.Attach(_client);
            yield return null;

            // ---------- T1 首帧：九宫格结果与全量遍历一致 ----------
            const int SmallCount = 30;
            Vec2[] small = new Vec2[SmallCount];
            System.Random rng = new System.Random(7);
            for (int i = 0; i < SmallCount; i++)
                small[i] = new Vec2(1000 + rng.Next(-120, 120), 1000 + rng.Next(-120, 120));

            List<int> naive = new List<int>(64);
            AoiGrid.QueryNaive(new Vec2(1000f, 1000f), Radius, small, SmallCount, naive);
            SendFrame(small, SmallCount);
            for (int i = 0; i < 10 && _client.AppliedFrames == 0; i++) yield return null;

            bool t1 = _client.AppliedFrames > 0 && _client.VisibleCount == naive.Count && _client.LastCellsScanned == 25;
            Check("T1 首帧快照：引擎内 AOI 结果与全量遍历一致", t1,
                string.Format("可见 {0}（全量算 {1}），扫 {2} 格（半径 100 / 格 50 → 5×5）",
                    _client.VisibleCount, naive.Count, _client.LastCellsScanned));

            // ---------- T2 玩家移动后的 enter/leave ----------
            int enterBefore = _client.EnterTotal, leaveBefore = _client.LeaveTotal;
            HashSet<int> prev = new HashSet<int>(naive);
            _client.SelfPos = new Vec2(1100f, 1000f);   // 玩家右移 100（服务端照发同一份全量快照）

            List<int> nowView = new List<int>(64);
            List<int> eExp = new List<int>(64), lExp = new List<int>(64);
            AoiGrid.QueryNaive(_client.SelfPos, Radius, small, SmallCount, nowView);
            AoiGrid.Diff(prev, nowView, eExp, lExp);

            SendFrame(small, SmallCount);
            for (int i = 0; i < 10 && _client.LastFrameId != _frameId; i++) yield return null;

            int dEnter = _client.EnterTotal - enterBefore;
            int dLeave = _client.LeaveTotal - leaveBefore;
            Check("T2 视野变化只传差量（enter/leave 与集合差一致）", dEnter == eExp.Count && dLeave == lExp.Count,
                string.Format("客户端 enter {0} / leave {1}，本地算 enter {2} / leave {3}，可见 {4}",
                    dEnter, dLeave, eExp.Count, lExp.Count, _client.VisibleCount));

            // ---------- T3 1000 实体 × 60 帧：单帧成本落在引擎帧内 ----------
            const int BigCount = 1000;
            Vec2[] big = new Vec2[BigCount];
            System.Random rng2 = new System.Random(42);
            for (int i = 0; i < BigCount; i++)
                big[i] = new Vec2(rng2.Next(0, 2000), rng2.Next(0, 2000));

            _client.ResetStats();
            for (int f = 0; f < 60; f++)
            {
                for (int i = 0; i < BigCount; i++) big[i].X += 1f;
                SendFrame(big, BigCount);
                yield return null;
            }
            for (int i = 0; i < 30 && _client.AppliedFrames < 60; i++) yield return null;

            double p50, p99;
            _client.Percentiles(out p50, out p99);
            int applied = _client.AppliedFrames;
            Check("T3 1000 实体单帧 AOI 成本", applied >= 55 && p99 < 5000.0,
                string.Format("应用 {0}/60 帧（丢 {1}），P50 {2:F0} us / P99 {3:F0} us，占 60fps 预算 {4:F1}%（P99）",
                    applied, _client.DroppedFrames, p50, p99, p99 / 16670.0 * 100.0));

            // ---------- T4 帧积压：只应用最新帧，不补播历史 ----------
            _client.ResetStats();
            int backlogStart = _frameId;
            for (int f = 0; f < 10; f++)
            {
                for (int i = 0; i < BigCount; i++) big[i].Y += 0.5f;
                SendFrame(big, BigCount);   // 一次全塞进去，制造积压
            }
            int lastSent = _frameId;
            yield return new WaitForSecondsRealtime(0.4f);

            bool t4 = _client.ReceivedFrames >= 8 && _client.AppliedFrames <= 3 && _client.DroppedFrames >= 5
                      && _client.LastFrameId == lastSent;
            Check("T4 积压时丢旧帧、只应用最新帧", t4,
                string.Format("收到 {0} 帧，应用 {1} 帧，丢弃 {2} 帧，最后应用帧号 {3}（最新 {4}）",
                    _client.ReceivedFrames, _client.AppliedFrames, _client.DroppedFrames, _client.LastFrameId, lastSent));

            // ---------- T5 切后台不应用，回前台吃最新帧 ----------
            int appliedAtPause = _client.AppliedFrames;
            _client.gameObject.SendMessage("OnApplicationPause", true, SendMessageOptions.DontRequireReceiver);
            for (int f = 0; f < 5; f++)
            {
                for (int i = 0; i < BigCount; i++) big[i].X += 1f;
                SendFrame(big, BigCount);
                yield return new WaitForSecondsRealtime(0.03f);
            }
            int pauseSent = _frameId;
            yield return new WaitForSecondsRealtime(0.2f);
            bool frozen = _client.AppliedFrames == appliedAtPause && _client.IsPaused;

            int resumeFrame = Time.frameCount;
            _client.gameObject.SendMessage("OnApplicationPause", false, SendMessageOptions.DontRequireReceiver);
            for (int i = 0; i < 10 && _client.LastFrameId != pauseSent; i++) yield return null;
            bool resumed = !_client.IsPaused && _client.LastFrameId == pauseSent;
            Check("T5 切后台冻结果、回前台立即应用最新帧", frozen && resumed,
                string.Format("暂停期间应用帧数 {0} 未变（发来 {1} 帧）；回前台第 {2} 帧追上帧号 {3}",
                    appliedAtPause, pauseSent - backlogStart - 10, Time.frameCount - resumeFrame, _client.LastFrameId));

            // ---------- T6 对象池复用 ----------
            int poolActive = _client.Pool.Active;
            int poolPeak = _client.Pool.Peak;
            int created = _client.Pool.Created;
            bool t6 = poolActive == _client.VisibleCount && poolPeak > 0 && created <= poolPeak;
            Check("T6 enter/leave 驱动真实对象池（SetActive 复用）", t6,
                string.Format("池内活跃 {0}（可见 {1}），峰值 {2}，累计新建 GameObject {3}（复用后新建数 ≤ 峰值）",
                    poolActive, _client.VisibleCount, poolPeak, created));

            _lines.Add(string.Format("接收器：解析错误 {0}，最后错误 [{1}]", _receiver.ParseErrors, _receiver.LastError));
            Finish();
        }

        private void Finish()
        {
            if (_finished) return;
            _finished = true;

            _lines.Add(string.Empty);
            _lines.Add(string.Format("汇总: {0} PASS / {1} FAIL（Unity {2}，{3}）", _pass, _fail, Application.unityVersion, Application.platform));
            _lines.Add("说明：AOI 单帧成本含「每帧重建 1000 实体索引 + 查询 + 差量 + 池切换」；逻辑层逐项一致性与耗时见 ch16_aoi/test-results/aoi-client.txt");

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_outPath));
                File.WriteAllText(_outPath, string.Join("\n", _lines.ToArray()) + "\n", new UTF8Encoding(false));
                Debug.Log("[N03] 结果写入 " + _outPath);
            }
            catch (Exception ex)
            {
                Debug.LogError("[N03] 写结果失败: " + ex);
            }

            try { if (_receiver != null) _receiver.Dispose(); } catch (Exception) { }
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

    /// <summary>测试用的快照发送端：单连接回环，按行发全量位置帧。</summary>
    internal sealed class SnapshotServer : IDisposable
    {
        private TcpListener _listener;
        private Thread _accept;
        private volatile bool _running;
        private Socket _socket;
        private readonly object _gate = new object();

        public void Start(int port)
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _listener.Start();
            _running = true;
            _accept = new Thread(AcceptLoop);
            _accept.IsBackground = true;
            _accept.Start();
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    Socket s = _listener.AcceptSocket();
                    s.NoDelay = true;
                    lock (_gate) { _socket = s; }
                }
                catch (Exception)
                {
                    return;
                }
            }
        }

        public void Send(string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            lock (_gate)
            {
                if (_socket == null) return;
                try { _socket.Send(bytes); } catch (Exception) { }
            }
        }

        public void Dispose()
        {
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch (Exception) { }
            lock (_gate)
            {
                try { if (_socket != null) _socket.Close(); } catch (Exception) { }
                _socket = null;
            }
        }
    }
}
