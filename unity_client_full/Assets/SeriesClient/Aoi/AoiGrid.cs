using System.Collections.Generic;
using UnityEngine;

namespace SeriesClient.Aoi
{
    /// <summary>
    /// 客户端 AOI：服务端已经按九宫格裁剪过，客户端这一层做的是
    /// "把进入视野的实体集合变成可渲染集合"，并给出 enter/leave 差量。
    /// 这里用格子索引替代全量遍历，目的是让客户端在 1000 实体下每帧的开销可控。
    /// </summary>
    public sealed class AoiGrid
    {
        private readonly Dictionary<long, List<int>> _cells = new Dictionary<long, List<int>>();
        private readonly float _cellSize;
        private readonly List<int> _tmp = new List<int>(64);

        public AoiGrid(float cellSize)
        {
            _cellSize = cellSize;
        }

        private long Key(int cx, int cy)
        {
            return ((long)(cx + 4096) << 13) + (cy + 4096);
        }

        public void Clear()
        {
            foreach (KeyValuePair<long, List<int>> kv in _cells)
                kv.Value.Clear();
        }

        public void Insert(int id, Vector2 pos)
        {
            int cx = Mathf.FloorToInt(pos.x / _cellSize);
            int cy = Mathf.FloorToInt(pos.y / _cellSize);
            long key = Key(cx, cy);
            List<int> list;
            if (!_cells.TryGetValue(key, out list))
            {
                list = new List<int>(8);
                _cells[key] = list;
            }
            list.Add(id);
        }

        /// <summary>查询中心周围 3x3 格内的实体（视野半径约等于一个格子）。</summary>
        public int Query(Vector2 center, List<int> result)
        {
            result.Clear();
            int cx = Mathf.FloorToInt(center.x / _cellSize);
            int cy = Mathf.FloorToInt(center.y / _cellSize);
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    List<int> list;
                    if (!_cells.TryGetValue(Key(cx + dx, cy + dy), out list)) continue;
                    for (int i = 0; i < list.Count; i++) result.Add(list[i]);
                }
            }
            return result.Count;
        }

        /// <summary>全量遍历：对照组。</summary>
        public int QueryNaive(Vector2 center, float radius, Vector2[] positions, List<int> result)
        {
            result.Clear();
            float r2 = radius * radius;
            for (int i = 0; i < positions.Length; i++)
            {
                Vector2 d = positions[i] - center;
                if (d.sqrMagnitude <= r2) result.Add(i);
            }
            return result.Count;
        }

        /// <summary>enter/leave 差量：返回新增数，移除数通过 out 返回。</summary>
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
