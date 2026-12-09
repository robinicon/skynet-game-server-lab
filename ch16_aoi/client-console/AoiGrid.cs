using System;
using System.Collections.Generic;

namespace SeriesClient.Aoi
{
    /// <summary>引擎无关的二维向量，避免 AOI 逻辑绑死 UnityEngine。</summary>
    public struct Vec2
    {
        public float X;
        public float Y;

        public Vec2(float x, float y)
        {
            X = x;
            Y = y;
        }

        public float SqrMagnitude { get { return X * X + Y * Y; } }

        public static Vec2 operator -(Vec2 a, Vec2 b)
        {
            return new Vec2(a.X - b.X, a.Y - b.Y);
        }
    }

    /// <summary>
    /// 客户端 AOI 索引：把「这一帧该显示谁」从全量遍历降到只扫周围若干格。
    ///
    /// 设计要点（都是被实测逼出来的）：
    ///   1. 查询范围按**半径**算格数：r = ceil(viewRadius / cellSize)，不是固定 3×3。
    ///      3×3 只在 cellSize ≈ viewRadius 时才成立；cell=50、radius=100 要 5×5。
    ///   2. 格内仍然做精确圆形校验，所以结果必须与全量遍历**逐项相同**——
    ///      这也是客户端这层唯一的正确性判据（只快不对等于崩）。
    ///   3. 每帧全量重建索引（服务端快照是全量位置），不做增量维护：
    ///      1000 实体重建 ≈ 几十微秒，比维护增量的 bug 便宜。
    /// </summary>
    public sealed class AoiGrid
    {
        private readonly Dictionary<long, List<int>> _cells = new Dictionary<long, List<int>>();
        private readonly float _cellSize;

        public AoiGrid(float cellSize)
        {
            if (cellSize <= 0f) throw new ArgumentOutOfRangeException("cellSize");
            _cellSize = cellSize;
        }

        public float CellSize { get { return _cellSize; } }

        /// <summary>上一次 Query 实际扫描的格子数，用于说明「格子大小 vs 视野」的代价。</summary>
        public int LastCellsScanned { get; private set; }

        /// <summary>上一次 Query 落进候选列表的实体数（还没做圆形校验的部分）。</summary>
        public int LastCandidates { get; private set; }

        private long Key(int cx, int cy)
        {
            return ((long)(cx + 4096) << 13) + (cy + 4096);
        }

        private int CellCoord(float v)
        {
            return (int)Math.Floor(v / _cellSize);
        }

        /// <summary>清空但保留格子容器，避免每帧重新分配。</summary>
        public void Clear()
        {
            foreach (KeyValuePair<long, List<int>> kv in _cells)
                kv.Value.Clear();
        }

        public void Insert(int id, Vec2 pos)
        {
            long key = Key(CellCoord(pos.X), CellCoord(pos.Y));
            List<int> list;
            if (!_cells.TryGetValue(key, out list))
            {
                list = new List<int>(8);
                _cells[key] = list;
            }
            list.Add(id);
        }

        /// <summary>每帧重建：全量位置 → 格子索引。</summary>
        public void Rebuild(Vec2[] positions, int count)
        {
            Clear();
            for (int i = 0; i < count; i++) Insert(i, positions[i]);
        }

        /// <summary>九宫格查询：按半径决定扫描几圈格子，格内做精确圆形校验。</summary>
        public int Query(Vec2 center, float viewRadius, Vec2[] positions, List<int> result)
        {
            result.Clear();
            int r = (int)Math.Ceiling(viewRadius / _cellSize);
            if (r < 1) r = 1;
            int cx = CellCoord(center.X);
            int cy = CellCoord(center.Y);
            float r2 = viewRadius * viewRadius;
            int scanned = 0;
            int candidates = 0;

            for (int dx = -r; dx <= r; dx++)
            {
                for (int dy = -r; dy <= r; dy++)
                {
                    scanned++;
                    List<int> list;
                    if (!_cells.TryGetValue(Key(cx + dx, cy + dy), out list)) continue;
                    candidates += list.Count;
                    for (int i = 0; i < list.Count; i++)
                    {
                        int id = list[i];
                        Vec2 d = positions[id] - center;
                        if (d.SqrMagnitude <= r2) result.Add(id);
                    }
                }
            }

            LastCellsScanned = scanned;
            LastCandidates = candidates;
            return result.Count;
        }

        /// <summary>全量遍历：对照组，结果必须与 Query 完全一致。</summary>
        public static int QueryNaive(Vec2 center, float viewRadius, Vec2[] positions, int count, List<int> result)
        {
            result.Clear();
            float r2 = viewRadius * viewRadius;
            for (int i = 0; i < count; i++)
            {
                Vec2 d = positions[i] - center;
                if (d.SqrMagnitude <= r2) result.Add(i);
            }
            return result.Count;
        }

        /// <summary>enter/leave 差量：返回新增数，离开数通过 leave.Count 读。</summary>
        public static int Diff(HashSet<int> previous, List<int> current, List<int> enter, List<int> leave)
        {
            enter.Clear();
            leave.Clear();
            for (int i = 0; i < current.Count; i++)
                if (!previous.Contains(current[i])) enter.Add(current[i]);

            foreach (int id in previous)
            {
                bool found = false;
                for (int i = 0; i < current.Count; i++)
                    if (current[i] == id) { found = true; break; }
                if (!found) leave.Add(id);
            }

            previous.Clear();
            for (int i = 0; i < current.Count; i++) previous.Add(current[i]);
            return enter.Count;
        }
    }
}
