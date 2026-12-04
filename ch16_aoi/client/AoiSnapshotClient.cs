using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace SeriesClient.Aoi
{
    /// <summary>一帧全量位置快照（服务端 AOI 裁剪后发来的「你该看见谁」）。</summary>
    public struct SnapshotFrame
    {
        public int Id;
        public int Count;
        public Vec2[] Positions;
    }

    /// <summary>
    /// AOI 客户端（引擎无关）：真连 TCP，收快照流，维护「当前可见集合」，
    /// 产出 enter/leave 给渲染层。
    ///
    /// 与「拿来当基准的 AoiGrid」的分工：
    ///   AoiGrid    —— 一次查询怎么算得快；
    ///   本类        —— 一帧怎么收、怎么对齐、积压了丢谁、差量给谁。
    ///
    /// 三条策略都是客户端才有的：
    ///   1. 网络线程只解析、不计算；计算放在 Tick()（引擎里就是 Update）；
    ///   2. 积压时丢旧帧，只应用最新一帧——补播历史只会让延迟雪崩；
    ///   3. 每帧先重建索引再查询，因为服务端发的是全量位置，不做增量维护。
    /// </summary>
    public sealed class AoiSnapshotClient : IDisposable
    {
        private readonly AoiGrid _grid;
        private readonly float _viewRadius;
        private readonly ConcurrentQueue<SnapshotFrame> _queue = new ConcurrentQueue<SnapshotFrame>();
        private readonly List<int> _view = new List<int>(128);
        private readonly List<int> _enter = new List<int>(32);
        private readonly List<int> _leave = new List<int>(32);
        private readonly HashSet<int> _prev = new HashSet<int>();

        private TcpClient _tcp;
        private Thread _reader;
        private volatile bool _running;

        public Vec2 Self;

        public int VisibleCount { get; private set; }
        public int ReceivedFrames { get; private set; }
        public int AppliedFrames { get; private set; }
        public int DroppedFrames { get; private set; }
        public int EnterTotal { get; private set; }
        public int LeaveTotal { get; private set; }
        public int LastFrameId { get; private set; }
        public int ParseErrors { get; private set; }
        public double LastTickMs { get; private set; }

        /// <summary>当前可见集合（渲染层只读；真实工程里这里换成实体列表）。</summary>
        public List<int> Visible { get { return _view; } }

        /// <summary>enter/leave 回调：渲染层在这里 Rent/Return 实体。</summary>
        public Action<List<int>, List<int>> OnEnterLeave;

        public AoiSnapshotClient(AoiGrid grid, float viewRadius)
        {
            _grid = grid;
            _viewRadius = viewRadius;
        }

        public bool Connect(string host, int port, int timeoutMs)
        {
            _tcp = new TcpClient();
            IAsyncResult ar = _tcp.BeginConnect(host, port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
            _tcp.EndConnect(ar);
            _tcp.NoDelay = true;
            return true;
        }

        public void Start()
        {
            _running = true;
            _reader = new Thread(ReadLoop);
            _reader.IsBackground = true;
            _reader.Start();
        }

        private void ReadLoop()
        {
            byte[] buf = new byte[65536];
            StringBuilder sb = new StringBuilder(65536);
            NetworkStream ns = _tcp.GetStream();
            try
            {
                while (_running)
                {
                    int n = ns.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    sb.Append(Encoding.ASCII.GetString(buf, 0, n));
                    string all = sb.ToString();
                    int idx;
                    while ((idx = all.IndexOf('\n')) >= 0)
                    {
                        string line = all.Substring(0, idx).Trim();
                        all = all.Substring(idx + 1);
                        if (line.Length > 0) ParseLine(line);
                    }
                    sb.Length = 0;
                    sb.Append(all);
                }
            }
            catch (Exception)
            {
                // 断开即退出；真实工程在这里通知重连模块（见 N02）
            }
        }

        private void ParseLine(string line)
        {
            string[] p = line.Split(',');
            if (p.Length < 3 || p[0] != "F") { ParseErrors++; return; }
            int id, count;
            if (!int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out id)) { ParseErrors++; return; }
            if (!int.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out count)) { ParseErrors++; return; }
            if (p.Length < 3 + count * 2) { ParseErrors++; return; }

            Vec2[] pos = new Vec2[count];
            for (int i = 0; i < count; i++)
            {
                float x = float.Parse(p[3 + i * 2], CultureInfo.InvariantCulture);
                float y = float.Parse(p[4 + i * 2], CultureInfo.InvariantCulture);
                pos[i] = new Vec2(x, y);
            }

            SnapshotFrame f;
            f.Id = id;
            f.Count = count;
            f.Positions = pos;
            ReceivedFrames++;
            _queue.Enqueue(f);
        }

        /// <summary>
        /// 引擎帧（Unity 里是 Update）里调一次：把队列收敛到最新帧并应用。
        /// 返回 false 表示这一帧没有新快照。
        /// </summary>
        public bool Tick()
        {
            SnapshotFrame f;
            bool got = false;
            SnapshotFrame latest = default(SnapshotFrame);
            while (_queue.TryDequeue(out f))
            {
                if (got) DroppedFrames++;
                latest = f;
                got = true;
            }
            if (!got) return false;

            Stopwatch sw = Stopwatch.StartNew();
            _grid.Rebuild(latest.Positions, latest.Count);
            _grid.Query(Self, _viewRadius, latest.Positions, _view);
            AoiGrid.Diff(_prev, _view, _enter, _leave);
            if (OnEnterLeave != null) OnEnterLeave(_enter, _leave);
            sw.Stop();

            LastTickMs = sw.Elapsed.TotalMilliseconds;
            VisibleCount = _view.Count;
            EnterTotal += _enter.Count;
            LeaveTotal += _leave.Count;
            LastFrameId = latest.Id;
            AppliedFrames++;
            return true;
        }

        public void Dispose()
        {
            _running = false;
            try { if (_tcp != null) _tcp.Close(); } catch (Exception) { }
            try { if (_reader != null) _reader.Join(300); } catch (Exception) { }
        }
    }
}
