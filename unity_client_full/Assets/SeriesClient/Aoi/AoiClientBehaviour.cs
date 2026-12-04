using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace SeriesClient.Aoi
{
    /// <summary>一帧全量位置快照：服务端 AOI 裁剪后发来的「你该看见谁」。</summary>
    public struct SnapshotFrame
    {
        public int Id;
        public int Count;
        public Vec2[] Positions;
    }

    /// <summary>
    /// N03 的 Unity 运行时层：客户端 AOI。
    ///
    /// 这一层的价值不在 AoiGrid（那是纯逻辑，控制台跑得出来），而在这四件事：
    ///   1. 快照按帧对齐：网络线程收到的帧进队列，Update 只在引擎帧里消费；
    ///   2. 积压丢旧帧：主线程慢一帧时不要补播历史，直接跳最新帧——
    ///      补帧只会让延迟雪崩，玩家要的是「现在我该看见谁」；
    ///   3. 切后台只收不应用（OnApplicationPause），回前台立刻应用最新帧；
    ///   4. enter/leave 驱动真实对象池（GameObject.SetActive），
    ///      进出视野不 Instantiate/Destroy。
    /// </summary>
    public sealed class AoiClientBehaviour : MonoBehaviour
    {
        public float CellSize = 50f;
        public float ViewRadius = 100f;

        /// <summary>玩家自己的位置（真实工程里来自本地预测，测试里直接写）。</summary>
        public Vec2 SelfPos;

        private AoiGrid _grid;
        private readonly ConcurrentQueue<SnapshotFrame> _queue = new ConcurrentQueue<SnapshotFrame>();
        private SnapshotFrame _latest;
        private bool _hasLatest;

        private readonly List<int> _view = new List<int>(128);
        private readonly List<int> _enter = new List<int>(32);
        private readonly List<int> _leave = new List<int>(32);
        private readonly HashSet<int> _prev = new HashSet<int>();
        private readonly List<double> _samplesUs = new List<double>(512);
        private AoiEntityPool _pool;

        public int VisibleCount { get; private set; }
        public int AppliedFrames { get; private set; }
        public int DroppedFrames { get; private set; }
        public int ReceivedFrames { get; private set; }
        public int EnterTotal { get; private set; }
        public int LeaveTotal { get; private set; }
        public int LastFrameId { get; private set; }
        public double LastApplyMs { get; private set; }
        public bool IsPaused { get; private set; }
        public int LastCellsScanned { get { return _grid == null ? 0 : _grid.LastCellsScanned; } }
        public AoiEntityPool Pool { get { return _pool; } }

        private void Awake()
        {
            _grid = new AoiGrid(CellSize);
            _pool = new AoiEntityPool(transform);
        }

        /// <summary>
        /// 显式配置。注意：Awake 之后调用也要生效（Awake 里不能把默认值再写回去，
        /// 这是 N02 踩过的坑：Configure 被默认值覆盖，表现是参数怎么改都不对）。
        /// </summary>
        public void Configure(float cellSize, float viewRadius)
        {
            CellSize = cellSize;
            ViewRadius = viewRadius;
            _grid = new AoiGrid(cellSize);
            _prev.Clear();
            _samplesUs.Clear();
        }

        /// <summary>网络线程调用：投递一帧快照。</summary>
        public void Push(SnapshotFrame frame)
        {
            ReceivedFrames++;
            _queue.Enqueue(frame);
        }

        private void Update()
        {
            SnapshotFrame f;
            while (_queue.TryDequeue(out f))
            {
                if (_hasLatest) DroppedFrames++;   // 上一帧还没被应用就被顶掉
                _latest = f;
                _hasLatest = true;
            }

            if (!_hasLatest) return;
            if (IsPaused) return;                  // 后台只保留最新帧，不做 AOI 计算

            SnapshotFrame frame = _latest;
            _hasLatest = false;

            Stopwatch sw = Stopwatch.StartNew();
            _grid.Rebuild(frame.Positions, frame.Count);
            _grid.Query(SelfPos, ViewRadius, frame.Positions, _view);
            AoiGrid.Diff(_prev, _view, _enter, _leave);
            _pool.Apply(_enter, _leave, frame.Positions, SelfPos);
            sw.Stop();

            LastApplyMs = sw.Elapsed.TotalMilliseconds;
            _samplesUs.Add(LastApplyMs * 1000.0);
            VisibleCount = _view.Count;
            EnterTotal += _enter.Count;
            LeaveTotal += _leave.Count;
            LastFrameId = frame.Id;
            AppliedFrames++;
        }

        private void OnApplicationPause(bool paused)
        {
            IsPaused = paused;
        }

        private void OnApplicationFocus(bool focused)
        {
            // 移动端失焦等同后台：停止应用快照，回前台自然取最新帧
            IsPaused = !focused;
        }

        /// <summary>P50 / P99 单帧成本（微秒）。样本不足 2 个返回 0。</summary>
        public void Percentiles(out double p50, out double p99)
        {
            p50 = 0; p99 = 0;
            if (_samplesUs.Count < 2) return;
            List<double> copy = new List<double>(_samplesUs);
            copy.Sort();
            p50 = copy[(int)(copy.Count * 0.50)];
            int i99 = (int)(copy.Count * 0.99);
            if (i99 >= copy.Count) i99 = copy.Count - 1;
            p99 = copy[i99];
        }

        public int SampleCount { get { return _samplesUs.Count; } }

        public void ResetStats()
        {
            AppliedFrames = 0;
            DroppedFrames = 0;
            ReceivedFrames = 0;
            EnterTotal = 0;
            LeaveTotal = 0;
            _samplesUs.Clear();
        }
    }

    /// <summary>
    /// 真实对象池：enter 从池里取（没有就建）、leave 关掉回池。
    /// 渲染细节（材质、网格）不在这层，N08 讲；这里验证的是「进出视野不触发 Instantiate/Destroy」。
    /// </summary>
    public sealed class AoiEntityPool
    {
        private readonly Stack<GameObject> _free = new Stack<GameObject>();
        private readonly Dictionary<int, GameObject> _live = new Dictionary<int, GameObject>();
        private readonly Transform _root;

        public int Active { get { return _live.Count; } }
        public int Peak { get; private set; }
        public int Rented { get; private set; }
        public int Returned { get; private set; }
        public int Created { get; private set; }

        public AoiEntityPool(Transform root)
        {
            _root = root;
        }

        /// <summary>enter 取出并摆位，leave 关掉回池。位置按「相对玩家」落在 XY 平面。</summary>
        public void Apply(List<int> enter, List<int> leave, Vec2[] positions, Vec2 self)
        {
            for (int i = 0; i < leave.Count; i++)
            {
                GameObject old;
                if (_live.TryGetValue(leave[i], out old))
                {
                    old.SetActive(false);
                    _live.Remove(leave[i]);
                    _free.Push(old);
                    Returned++;
                }
            }
            for (int i = 0; i < enter.Count; i++)
            {
                int id = enter[i];
                if (_live.ContainsKey(id)) continue;
                GameObject go;
                if (_free.Count > 0)
                {
                    go = _free.Pop();
                }
                else
                {
                    go = new GameObject("AoiEntity");
                    if (_root != null) go.transform.SetParent(_root, false);
                    Created++;
                }
                go.transform.localPosition = new Vector3(positions[id].X - self.X, positions[id].Y - self.Y, 0f);
                go.SetActive(true);
                _live[id] = go;
                Rented++;
            }
            if (_live.Count > Peak) Peak = _live.Count;
        }

        public void Clear()
        {
            foreach (KeyValuePair<int, GameObject> kv in _live)
            {
                if (kv.Value != null) kv.Value.SetActive(false);
            }
            _live.Clear();
            _free.Clear();
            Peak = 0;
            Rented = 0;
            Returned = 0;
            Created = 0;
        }
    }

    /// <summary>
    /// 快照接收器：后台线程读 TCP 行协议 → 解析成 SnapshotFrame → 投递给 Behaviour。
    /// 行格式：<c>F,&lt;frameId&gt;,&lt;count&gt;,&lt;x0&gt;,&lt;y0&gt;,...</c>
    /// </summary>
    public sealed class AoiSnapshotReceiver : IDisposable
    {
        private readonly TcpClient _client = new TcpClient();
        private Thread _thread;
        private volatile bool _running;
        private AoiClientBehaviour _target;

        public string LastError { get; private set; }
        public int ParseErrors { get; private set; }

        public bool Connect(string host, int port, int timeoutMs)
        {
            try
            {
                IAsyncResult ar = _client.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
                _client.EndConnect(ar);
                _client.NoDelay = true;
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }

        public void Attach(AoiClientBehaviour target)
        {
            _target = target;
            _running = true;
            _thread = new Thread(ReadLoop);
            _thread.IsBackground = true;
            _thread.Start();
        }

        private void ReadLoop()
        {
            byte[] buf = new byte[65536];
            StringBuilder sb = new StringBuilder(65536);
            NetworkStream ns = _client.GetStream();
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
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }

        private void ParseLine(string line)
        {
            string[] parts = line.Split(',');
            if (parts.Length < 3 || parts[0] != "F") { ParseErrors++; return; }
            int id, count;
            if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out id)) { ParseErrors++; return; }
            if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out count)) { ParseErrors++; return; }
            if (parts.Length < 3 + count * 2) { ParseErrors++; return; }

            Vec2[] pos = new Vec2[count];
            for (int i = 0; i < count; i++)
            {
                float x = float.Parse(parts[3 + i * 2], CultureInfo.InvariantCulture);
                float y = float.Parse(parts[4 + i * 2], CultureInfo.InvariantCulture);
                pos[i] = new Vec2(x, y);
            }

            SnapshotFrame f;
            f.Id = id;
            f.Count = count;
            f.Positions = pos;
            if (_target != null) _target.Push(f);
        }

        public void Dispose()
        {
            _running = false;
            try { _client.Close(); } catch (Exception) { }
            try { if (_thread != null) _thread.Join(500); } catch (Exception) { }
        }
    }
}
