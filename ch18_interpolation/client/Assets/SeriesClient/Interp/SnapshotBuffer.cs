using System;
using System.Collections.Generic;

namespace SeriesClient.Interp
{
    public struct Snapshot
    {
        public float T;
        public float X;
    }

    /// <summary>
    /// 缓冲插值：渲染时间故意回退一个同步周期，在两条快照之间线性插值。
    /// 代价是一个同步周期的延迟，换到的是帧间位移稳定。
    /// </summary>
    public sealed class SnapshotBuffer
    {
        private readonly List<Snapshot> _snaps = new List<Snapshot>(32);
        private readonly float _interval;

        public SnapshotBuffer(float intervalSeconds, int capacity)
        {
            _interval = intervalSeconds;
            _snaps.Capacity = capacity;
        }

        public void Push(float t, float x)
        {
            _snaps.Add(new Snapshot { T = t, X = x });
        }

        public void Clear() { _snaps.Clear(); }

        public float Delay { get { return _interval; } }
        public int Count { get { return _snaps.Count; } }

        public float Sample(float renderTime)
        {
            float t = renderTime - _interval;
            if (_snaps.Count == 0) return 0f;
            if (_snaps.Count == 1) return _snaps[0].X;
            if (t <= _snaps[0].T) return _snaps[0].X;
            if (t >= _snaps[_snaps.Count - 1].T) return _snaps[_snaps.Count - 1].X;

            int lo = 0, hi = _snaps.Count - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (_snaps[mid].T <= t) lo = mid; else hi = mid;
            }

            float span = _snaps[hi].T - _snaps[lo].T;
            if (span <= 0f) return _snaps[hi].X;
            float alpha = (t - _snaps[lo].T) / span;
            return _snaps[lo].X + (_snaps[hi].X - _snaps[lo].X) * alpha;
        }
    }

    /// <summary>平滑度指标：帧间位移的方差，越小越平滑。</summary>
    public static class MotionStats
    {
        public static float FrameDeltaVariance(List<float> positions)
        {
            if (positions.Count < 3) return 0f;
            float mean = 0f;
            int n = 0;
            for (int i = 1; i < positions.Count; i++)
            {
                mean += positions[i] - positions[i - 1];
                n++;
            }
            mean /= n;

            float sum = 0f;
            for (int i = 1; i < positions.Count; i++)
            {
                float d = (positions[i] - positions[i - 1]) - mean;
                sum += d * d;
            }
            return sum / n;
        }
    }
}
