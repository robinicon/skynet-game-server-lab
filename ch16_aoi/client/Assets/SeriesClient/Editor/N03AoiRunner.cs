using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using SeriesClient.Aoi;
using UnityEditor;
using UnityEngine;

namespace SeriesClient.Editor
{
    /// <summary>
    /// N03（客户端 AOI 裁剪）在 Unity 里的实测入口。
    /// 命令：Unity -batchmode -quit -nographics -projectPath client \
    ///        -executeMethod SeriesClient.Editor.N03AoiRunner.RunBatch -results test-results/unity-aoi.txt
    /// T1–T6 是逻辑层与网格性能；T7/T8 真起 TcpListener 推 60 帧全量位置，
    /// 客户端按行解析、逐帧对账，再验证积压时只应用最新帧。
    /// </summary>
    public static class N03AoiRunner
    {
        private const int Count = 1000;
        private const float Cell = 50f;

        private static readonly List<string> Lines = new List<string>();
        private static int _pass;
        private static int _fail;

        public static void RunBatch()
        {
            Lines.Clear();
            _pass = 0;
            _fail = 0;

            Line("=== N03 客户端 AOI 裁剪（Unity 编辑器内实测）===");
            Line(string.Format("实体 {0}，格 {1}，位置种子 42，地图 2000x2000", Count, Cell));
            Line("耗时口径：每次 2000 次查询为一遍，跑 3 遍取最好（本机后台有负载，单遍绝对值会漂）");
            Line("");

            Vec2[] pos = MakePositions(42, Count);
            AoiGrid grid = new AoiGrid(Cell);
            List<int> gridOut = new List<int>(128);
            List<int> naiveOut = new List<int>(128);

            // ---------------- T1 结果一致性：只快不对就是崩
            {
                bool allSame = true;
                int mismatches = 0;
                grid.Rebuild(pos, Count);
                System.Random rng = new System.Random(7);
                for (int t = 0; t < 200; t++)
                {
                    Vec2 c = new Vec2(rng.Next(-100, 2100), rng.Next(-100, 2100));
                    grid.Query(c, 100f, pos, gridOut);
                    AoiGrid.QueryNaive(c, 100f, pos, Count, naiveOut);
                    if (!SameSet(gridOut, naiveOut)) { allSame = false; mismatches++; }
                }
                Check("T1 与全量遍历结果逐项相同（200 个随机中心，r=100）", allSame,
                    "不一致次数 " + mismatches + "/200");
            }

            // ---------------- T2 检测量：候选实体数 vs 1000
            int cand100 = 0, cells100 = 0, vis100 = 0;
            int cand50 = 0, cells50 = 0, vis50 = 0;
            {
                grid.Rebuild(pos, Count);
                System.Random rng = new System.Random(11);
                int n = 100;
                for (int t = 0; t < n; t++)
                {
                    Vec2 c = new Vec2(rng.Next(0, 2000), rng.Next(0, 2000));
                    vis100 += grid.Query(c, 100f, pos, gridOut);
                    cand100 += grid.LastCandidates;
                    cells100 += grid.LastCellsScanned;
                    vis50 += grid.Query(c, 50f, pos, gridOut);
                    cand50 += grid.LastCandidates;
                    cells50 += grid.LastCellsScanned;
                }
                cand100 /= n; cells100 /= n; vis100 /= n;
                cand50 /= n; cells50 /= n; vis50 /= n;
                Line(string.Format("  r=100 → 扫 {0} 格，候选 {1} 人/次，命中 {2} 人/次，候选下降 {3:F1}%",
                    cells100, cand100, vis100, (1 - cand100 / (float)Count) * 100f));
                Line(string.Format("  r=50  → 扫 {0} 格，候选 {1} 人/次，命中 {2} 人/次，候选下降 {3:F1}%",
                    cells50, cand50, vis50, (1 - cand50 / (float)Count) * 100f));
                Check("T2 候选实体数远低于全量", cand100 < Count / 4 && cand50 < Count / 4,
                    "r=100 候选 " + cand100 + "，r=50 候选 " + cand50);
            }

            // ---------------- T3 耗时：grid vs naive
            {
                Vec2 c = new Vec2(1000f, 1000f);
                for (int i = 0; i < 200; i++)
                {
                    grid.Query(c, 100f, pos, gridOut);
                    AoiGrid.QueryNaive(c, 100f, pos, Count, naiveOut);
                }

                const int Iter = 2000;
                // 本机后台常年高负载，单遍耗时能差好几倍：跑 3 轮取最好，口径与 N05/N07/N08 一致。
                const int Rounds = 3;
                double g100 = double.MaxValue, n100 = double.MaxValue;
                double g50 = double.MaxValue, n50 = double.MaxValue;

                for (int round = 0; round < Rounds; round++)
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    for (int i = 0; i < Iter; i++)
                    {
                        c.X = 900f + (i % 200);
                        grid.Query(c, 100f, pos, gridOut);
                    }
                    sw.Stop();
                    g100 = Math.Min(g100, sw.Elapsed.TotalMilliseconds * 1000.0 / Iter);

                    sw.Restart();
                    for (int i = 0; i < Iter; i++)
                    {
                        c.X = 900f + (i % 200);
                        AoiGrid.QueryNaive(c, 100f, pos, Count, naiveOut);
                    }
                    sw.Stop();
                    n100 = Math.Min(n100, sw.Elapsed.TotalMilliseconds * 1000.0 / Iter);

                    sw.Restart();
                    for (int i = 0; i < Iter; i++)
                    {
                        c.X = 900f + (i % 200);
                        grid.Query(c, 50f, pos, gridOut);
                    }
                    sw.Stop();
                    g50 = Math.Min(g50, sw.Elapsed.TotalMilliseconds * 1000.0 / Iter);

                    sw.Restart();
                    for (int i = 0; i < Iter; i++)
                    {
                        c.X = 900f + (i % 200);
                        AoiGrid.QueryNaive(c, 50f, pos, Count, naiveOut);
                    }
                    sw.Stop();
                    n50 = Math.Min(n50, sw.Elapsed.TotalMilliseconds * 1000.0 / Iter);
                }

                Line(string.Format("  r=100: 九宫格 {0:F3} us/次，全量 {1:F3} us/次，快 {2:F1}x（降 {3:F1}%）",
                    g100, n100, n100 / g100, (1 - g100 / n100) * 100f));
                Line(string.Format("  r=50 : 九宫格 {0:F3} us/次，全量 {1:F3} us/次，快 {2:F1}x（降 {3:F1}%）",
                    g50, n50, n50 / g50, (1 - g50 / n50) * 100f));
                Check("T3 九宫格快于全量遍历（两种半径）", g100 < n100 && g50 < n50, "");
            }

            // ---------------- T4 差量：60 帧沿路径移动，enter/leave 与集合差一致
            {
                HashSet<int> prev = new HashSet<int>();
                List<int> enter = new List<int>(64);
                List<int> leave = new List<int>(64);
                int enterSum = 0, leaveSum = 0, maxVisible = 0;
                int firstEnter = 0, firstVis = 0, lastVis = 0;
                Vec2 c = new Vec2(1000f, 1000f);
                for (int f = 0; f < 60; f++)
                {
                    c.X = 1000f + f * 2f;
                    grid.Query(c, 100f, pos, gridOut);
                    lastVis = gridOut.Count;
                    if (f == 0) firstVis = lastVis;
                    AoiGrid.Diff(prev, gridOut, enter, leave);
                    if (f == 0) firstEnter = enter.Count;
                    if (f > 0) { enterSum += enter.Count; leaveSum += leave.Count; }
                    if (prev.Count > maxVisible) maxVisible = prev.Count;
                }
                Line(string.Format("  60 帧移动：首帧 enter {0}，之后 enter {1} / leave {2}，可见 {3}→{4}",
                    firstEnter, enterSum, leaveSum, firstVis, lastVis));
                Check("T4 差量自洽（enter-leave 等于可见数变化）", firstEnter > 0 && leaveSum > 0
                    && enterSum - leaveSum == lastVis - firstVis,
                    "enter " + enterSum + " - leave " + leaveSum + " = " + (lastVis - firstVis));
            }

            // ---------------- T5 负坐标与跨界
            {
                Vec2[] neg = new Vec2[4];
                neg[0] = new Vec2(-30f, -30f);
                neg[1] = new Vec2(-10f, 5f);
                neg[2] = new Vec2(30f, 30f);
                neg[3] = new Vec2(-500f, -500f);
                AoiGrid g2 = new AoiGrid(Cell);
                g2.Rebuild(neg, neg.Length);
                int hit = g2.Query(new Vec2(0f, 0f), 60f, neg, gridOut);
                int naiveHit = AoiGrid.QueryNaive(new Vec2(0f, 0f), 60f, neg, neg.Length, naiveOut);
                Check("T5 跨 0 轴的负坐标格索引正确", hit == 3 && naiveHit == 3 && SameSet(gridOut, naiveOut),
                    "命中 " + hit + " / 全量 " + naiveHit);
            }

            // ---------------- T6 单帧全量重建成本（客户端每帧都要做）
            {
                const int Frames = 200;
                double perFrame = double.MaxValue;
                for (int round = 0; round < 3; round++)
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    for (int f = 0; f < Frames; f++)
                    {
                        for (int i = 0; i < Count; i++) pos[i].X += 0.5f;
                        grid.Rebuild(pos, Count);
                        grid.Query(new Vec2(1000f, 1000f), 100f, pos, gridOut);
                    }
                    sw.Stop();
                    perFrame = Math.Min(perFrame, sw.Elapsed.TotalMilliseconds / Frames);
                }
                Line(string.Format("  单帧（重建 1000 实体 + 查询）{0:F3} ms，占 60fps 预算 {1:F2}%",
                    perFrame, perFrame / 16.67 * 100.0));
                Check("T6 单帧成本远低于 16.67 ms", perFrame < 2.0, perFrame.ToString("F3") + " ms");
            }

            // ---------------- T7 真 TCP 端到端：服务端推 60 帧，客户端逐帧对账
            {
                int port;
                LoopbackSnapshotServer srv = new LoopbackSnapshotServer();
                srv.Start(out port);

                AoiSnapshotClient cli = new AoiSnapshotClient(new AoiGrid(Cell), 100f);
                cli.Self = new Vec2(1000f, 1000f);
                bool connected = cli.Connect("127.0.0.1", port, 2000);
                if (connected) { cli.Start(); srv.WaitConnected(2000); }

                int mismatch = 0;
                const int Frames = 60;
                double tickSum = 0;
                int tickN = 0;
                Vec2[] live = MakePositions(42, Count);

                if (connected)
                {
                    for (int f = 0; f < Frames; f++)
                    {
                        for (int i = 0; i < Count; i++) live[i].X += 1f;
                        srv.SendFrame(f + 1, live, Count);

                        Stopwatch wait = Stopwatch.StartNew();
                        while (cli.LastFrameId < f + 1 && wait.ElapsedMilliseconds < 3000)
                        {
                            if (cli.Tick()) { tickSum += cli.LastTickMs; tickN++; }
                            else Thread.Sleep(1);
                        }

                        AoiGrid.QueryNaive(cli.Self, 100f, live, Count, naiveOut);
                        if (!SameSet(cli.Visible, naiveOut)) mismatch++;
                    }
                }

                double avgTick = tickN > 0 ? tickSum / tickN : 0;
                Line(string.Format("  T7 TCP 60 帧：应用 {0} 帧，与全量遍历不一致 {1} 帧，平均单帧 {2:F3} ms",
                    cli.AppliedFrames, mismatch, avgTick));
                Check("T7 真 TCP 快照流：每帧可见集合与全量遍历逐项相同",
                    connected && cli.AppliedFrames >= 55 && mismatch == 0,
                    "连接=" + connected + "，应用 " + cli.AppliedFrames + "/" + Frames + "，不一致 " + mismatch);

                // ---------------- T8 积压：连发 10 帧，只应用最新一帧
                int appliedBefore = cli.AppliedFrames;
                int dropBefore = cli.DroppedFrames;
                for (int f = 0; f < 10; f++) srv.SendFrame(1000 + f, live, Count);
                Thread.Sleep(250);
                cli.Tick();
                int applied = cli.AppliedFrames - appliedBefore;
                int dropped = cli.DroppedFrames - dropBefore;
                Line(string.Format("  T8 积压：连发 10 帧 → 应用 {0} 帧、丢弃 {1} 帧，最后帧号 {2}",
                    applied, dropped, cli.LastFrameId));
                Check("T8 积压时丢旧帧、只应用最新帧", applied == 1 && dropped >= 8 && cli.LastFrameId == 1009,
                    "应用 " + applied + "，丢弃 " + dropped);

                cli.Dispose();
                srv.Dispose();
            }

            Line("");
            Line(string.Format("汇总: {0} PASS / {1} FAIL", _pass, _fail));

            string text = string.Join("\n", Lines.ToArray()) + "\n";
            string outPath = ResolveOutPath();
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            File.WriteAllText(outPath, text, new UTF8Encoding(false));
            UnityEngine.Debug.Log("[N03AoiRunner]\n" + text);

            if (_fail > 0)
                throw new Exception(string.Format("N03 实测失败 {0} 项，详见 {1}", _fail, outPath));
        }

        private static void Line(string s)
        {
            Lines.Add(s);
        }

        private static void Check(string name, bool ok, string detail)
        {
            if (ok) _pass++; else _fail++;
            Line(string.Format("  [{0}] {1}  {2}", ok ? "PASS" : "FAIL", name, detail));
        }

        private static Vec2[] MakePositions(int seed, int count)
        {
            System.Random rng = new System.Random(seed);
            Vec2[] pos = new Vec2[count];
            for (int i = 0; i < count; i++)
                pos[i] = new Vec2(rng.Next(0, 2000), rng.Next(0, 2000));
            return pos;
        }

        private static bool SameSet(List<int> a, List<int> b)
        {
            if (a.Count != b.Count) return false;
            HashSet<int> sa = new HashSet<int>(a);
            for (int i = 0; i < b.Count; i++) if (!sa.Contains(b[i])) return false;
            return true;
        }

        private static string ResolveOutPath()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "-results") return args[i + 1];

            return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "test-results", "unity-aoi.txt"));
        }

        /// <summary>
        /// 测试用的 AOI 快照发送端：扮演服务端，按行推全量位置帧。
        /// 帧格式 <c>F,&lt;id&gt;,&lt;count&gt;,&lt;x0&gt;,&lt;y0&gt;,...</c>，与运行时层同一个协议。
        /// </summary>
        private sealed class LoopbackSnapshotServer : IDisposable
        {
            private TcpListener _listener;
            private Thread _accept;
            private volatile bool _running;
            private Socket _socket;
            private readonly object _gate = new object();

            public void Start(out int port)
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _listener.Start();
                port = ((IPEndPoint)_listener.LocalEndpoint).Port;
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

            public bool WaitConnected(int timeoutMs)
            {
                Stopwatch sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < timeoutMs)
                {
                    lock (_gate) { if (_socket != null) return true; }
                    Thread.Sleep(5);
                }
                return false;
            }

            public void SendFrame(int id, Vec2[] pos, int count)
            {
                StringBuilder sb = new StringBuilder(32 + count * 14);
                sb.Append('F').Append(',').Append(id).Append(',').Append(count);
                for (int i = 0; i < count; i++)
                {
                    sb.Append(',').Append(pos[i].X.ToString("F0", System.Globalization.CultureInfo.InvariantCulture));
                    sb.Append(',').Append(pos[i].Y.ToString("F0", System.Globalization.CultureInfo.InvariantCulture));
                }
                sb.Append('\n');
                byte[] bytes = Encoding.ASCII.GetBytes(sb.ToString());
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
}