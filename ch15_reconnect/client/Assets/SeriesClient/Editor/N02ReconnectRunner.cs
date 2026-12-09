using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using SeriesClient.Reconnect;
using UnityEditor;
using UnityEngine;

namespace SeriesClient.Editor
{
    /// <summary>
    /// N02（断线重连）在 Unity 里的实测入口。
    /// 命令：Unity -batchmode -quit -nographics -projectPath client \
    ///        -executeMethod SeriesClient.Editor.N02ReconnectRunner.RunBatch -results test-results/unity-reconnect.txt
    /// T1–T6 是纯状态机；T7 真起 TcpListener，第一条连接读完 login 就关（FIN），
    /// 客户端由 EOF 判到断线后走完整退避重建连接——全程不打桩、不模拟 Disconnected 事件。
    /// </summary>
    public static class N02ReconnectRunner
    {
        private static readonly List<string> Lines = new List<string>();
        private static int _pass;
        private static int _fail;

        public static void RunBatch()
        {
            Lines.Clear();
            _pass = 0;
            _fail = 0;
            Lines.Add("=== N02 断线重连（Unity 编辑器内实测）===");
            Lines.Add("");

            ReconnectController.Config cfg = ReconnectController.Config.Default();

            // ---------------- T1 指数退避 ----------------
            ReconnectController rc = new ReconnectController(cfg, 20261203);
            bool okT1 = true;
            Lines.Add("T1 指数退避（1s 起，±20% 抖动，上限 16s）:");
            for (int i = 1; i <= 10; i++)
            {
                float d = rc.BackoffDelay(i);
                float expect = Math.Min(16f, (float)(1.0 * Math.Pow(2, i - 1)));
                if (d < expect * 0.8f || d > expect * 1.2f) okT1 = false;
                Lines.Add(string.Format("  attempt {0,2}: {1,6:F0} ms  (期望 {2:F0} ±20%)", i, d * 1000f, expect * 1000f));
            }
            Check("N02-T1 退避序列", okT1);

            // ---------------- T2 状态迁移 ----------------
            ReconnectController rc2 = new ReconnectController(cfg, 7);
            List<LinkState> path = new List<LinkState>();
            rc2.StateChanged += delegate (LinkState s) { path.Add(s); };
            rc2.Connect(delegate { return true; });
            rc2.OnDisconnected();
            bool r2 = false;
            for (int i = 0; i < 200 && !r2; i++) r2 = rc2.Tick(0.05f, delegate { return true; });
            Lines.Add("T2 状态迁移: " + Join(path));
            Check("N02-T2 状态机", r2 && path.Contains(LinkState.Connecting) && path.Contains(LinkState.Connected)
                 && path.Contains(LinkState.Reconnecting));

            // ---------------- T3 补发顺序 ----------------
            ReconnectController rc3 = new ReconnectController(cfg, 3);
            for (int i = 1; i <= 5; i++) rc3.Enqueue("m" + i);
            rc3.Ack(2);
            rc3.OnDisconnected();
            for (int i = 0; i < 300 && rc3.State != LinkState.Connected; i++) rc3.Tick(0.05f, delegate { return true; });
            Lines.Add(string.Format("T3 补发: 未确认 {0} 条，顺序 [{1}]", rc3.LastFlushCount, rc3.DumpPending()));
            Check("N02-T3 补发顺序", rc3.LastFlushCount == 3 && rc3.DumpPending() == "3,4,5");

            // ---------------- T4 重复 ack ----------------
            int removed = rc3.Ack(4);
            int removedAgain = rc3.Ack(4);
            Lines.Add(string.Format("T4 去重: 首次 ack(4) 移除 {0} 条（累计确认 3、4），重复 ack 移除 {1} 条，剩余 [{2}]",
                removed, removedAgain, rc3.DumpPending()));
            Check("N02-T4 重复 ack", removed == 2 && removedAgain == 0 && rc3.DumpPending() == "5");

            // ---------------- T5 重试上限 ----------------
            // 宽限期放宽到 300s，把"次数上限"和"宽限期"两条路径分开验证，否则 30s 宽限期会先触发 Expired。
            ReconnectController.Config capCfg = ReconnectController.Config.Default();
            capCfg.GraceWindowSeconds = 300f;
            ReconnectController rc5 = new ReconnectController(capCfg, 11);
            rc5.OnDisconnected();
            for (int i = 0; i < 400 && rc5.State == LinkState.Reconnecting; i++) rc5.Tick(0.5f, delegate { return false; });
            Lines.Add(string.Format("T5 上限: 状态 {0}，退避次数 {1}，末次延迟 {2:F0} ms",
                rc5.State, rc5.DelayHistory.Length, rc5.LastDelaySeconds * 1000f));
            Check("N02-T5 重试上限", rc5.State == LinkState.Suspended && rc5.DelayHistory.Length == 10);

            // ---------------- T6 宽限期 ----------------
            ReconnectController rc6 = new ReconnectController(cfg, 13);
            rc6.OnDisconnected();
            for (int i = 0; i < 70 && rc6.State == LinkState.Reconnecting; i++) rc6.Tick(0.5f, delegate { return false; });
            Lines.Add(string.Format("T6 宽限期: 30s 后状态 {0}（离线 {1:F1}s）", rc6.State, rc6.OfflineSeconds));
            Check("N02-T6 宽限期", rc6.State == LinkState.Expired);

            // ---------------- T7 真实 TCP 回环 ----------------
            string detail;
            bool t7 = RunE2E(out detail);
            Lines.Add("T7 真实 TCP 回环: " + detail);
            Check("N02-T7 真实重连", t7);

            Lines.Add("");
            Lines.Add(string.Format("汇总: {0} PASS / {1} FAIL", _pass, _fail));
            string text = string.Join("\n", Lines.ToArray()) + "\n";
            string outPath = ResolveOutPath();
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            File.WriteAllText(outPath, text, new UTF8Encoding(false));
            UnityEngine.Debug.Log("[N02ReconnectRunner]\n" + text);

            if (_fail > 0)
                throw new Exception(string.Format("N02 实测失败 {0} 项，详见 {1}", _fail, outPath));
        }

        private static bool RunE2E(out string detail)
        {
            LoopbackGate gate = new LoopbackGate();
            try
            {
                ReconnectController.Config e2eCfg = ReconnectController.Config.Default();
                e2eCfg.BaseDelaySeconds = 0.1f;   // 不用等 1s 起步
                e2eCfg.MaxDelaySeconds = 1f;
                ReconnectController rc7 = new ReconnectController(e2eCfg, 99);

                TcpClient sock = null;
                NetworkStream ns = null;
                int received = 0;

                ConnectAttempt attempt = delegate
                {
                    try
                    {
                        if (sock != null) { try { sock.Close(); } catch { } sock = null; }
                        sock = new TcpClient();
                        sock.Connect(IPAddress.Loopback, gate.Port);
                        ns = sock.GetStream();
                        byte[] b = Encoding.UTF8.GetBytes("login\n");
                        ns.Write(b, 0, b.Length);
                        return true;
                    }
                    catch (Exception) { return false; }
                };

                bool firstOk = rc7.Connect(attempt);
                if (Io.ReadLine(ns, 2000) != null) received++;
                Io.ReadLine(ns, 3000);                       // 服务端关闭 → EOF，返回 null
                rc7.OnDisconnected();

                Stopwatch sw = Stopwatch.StartNew();
                bool success = false;
                while (!success && sw.Elapsed.TotalSeconds < 6)
                {
                    Thread.Sleep(3);
                    success = rc7.Tick(0.02f, attempt);
                }
                double costMs = sw.Elapsed.TotalMilliseconds;
                if (success && Io.ReadLine(ns, 3000) != null) received++;

                detail = string.Format("首连 {0}，重连{1}，重连耗时 {2:F0} ms，累计消息 {3} 条 -> {4}",
                    firstOk ? "成功" : "失败", success ? "成功" : "失败", costMs, received,
                    (success && received >= 2) ? "PASS" : "FAIL");
                try { if (sock != null) sock.Close(); } catch { }
                return success && received >= 2;
            }
            finally
            {
                gate.Dispose();
            }
        }

        private static string Join(List<LinkState> path)
        {
            string[] parts = new string[path.Count];
            for (int i = 0; i < path.Count; i++) parts[i] = path[i].ToString();
            return string.Join(" → ", parts);
        }

        private static void Check(string name, bool ok)
        {
            if (ok) { _pass++; Lines.Add("[PASS] " + name); }
            else { _fail++; Lines.Add("[FAIL] " + name); }
        }

        private static string ResolveOutPath()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "-results") return args[i + 1];

            return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "test-results", "unity-reconnect.txt"));
        }

        /// <summary>按行读；EOF、超时、连接重置都返回 null。</summary>
        private static class Io
        {
            public static string ReadLine(NetworkStream s, int timeoutMs)
            {
                if (s == null) return null;
                StringBuilder sb = new StringBuilder();
                byte[] one = new byte[1];
                try
                {
                    s.ReadTimeout = timeoutMs;
                    while (true)
                    {
                        int n = s.Read(one, 0, 1);
                        if (n <= 0) return null;
                        if (one[0] == (byte)'\n') return sb.ToString();
                        sb.Append((char)one[0]);
                    }
                }
                catch (Exception) { return null; }
            }
        }

        /// <summary>回环网关：第一条连接读完 login 就关掉（模拟服务端踢线），之后正常回包。</summary>
        private sealed class LoopbackGate : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly Thread _accept;
            private volatile bool _stop;
            private int _accepted;

            public int Port { get; private set; }

            public LoopbackGate()
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _accept = new Thread(AcceptLoop);
                _accept.IsBackground = true;
                _accept.Start();
            }

            private void AcceptLoop()
            {
                while (!_stop)
                {
                    TcpClient c;
                    try { c = _listener.AcceptTcpClient(); } catch (Exception) { return; }
                    int n = Interlocked.Increment(ref _accepted);
                    Thread t = new Thread(delegate () { Serve(c, n); });
                    t.IsBackground = true;
                    t.Start();
                }
            }

            private void Serve(TcpClient c, int index)
            {
                try
                {
                    using (c)
                    {
                        NetworkStream s = c.GetStream();
                        Io.ReadLine(s, 3000);                                  // 收 login
                        byte[] b = Encoding.UTF8.GetBytes("loginresp\n");
                        s.Write(b, 0, b.Length);
                        Thread.Sleep(index == 1 ? 60 : 2000);                  // 首连立刻踢，重连保持
                    }
                }
                catch (Exception) { }
            }

            public void Dispose()
            {
                _stop = true;
                try { _listener.Stop(); } catch { }
            }
        }
    }
}