using System;
using System.Diagnostics;

namespace SeriesClient.Gc
{
    /// <summary>
    /// N06 的计量器：只报 Unity Mono 上真的能复现的两个数——gen0 GC 次数与耗时。
    ///
    /// 为什么不用"分配字节"（2026-12-08 在 2021.3.15f1c1 上逐条验过）：
    ///   GC.GetAllocatedBytesForCurrentThread()  恒返回 0            —— Mono 未实现
    ///   GC.GetTotalAllocatedBytes()             方法不存在          —— 老 profile 没有
    ///   APP DOMAIN 分配监控                      NotImplementedException
    ///   GC.GetTotalMemory(false) 前后取差        写 2 MB 只报 409 KB —— 堆按段增长，空闲区复用不计
    ///   分批累加 GetTotalMemory                  2 MB 报成 3.2 MB   —— 段粒度取整，高报
    /// 也就是说"分批强制 GC + 堆增量"这条路在这个运行时上本身就是不准的，
    /// 继续用它报 KB 只会得到好看但不可复现的数字。
    ///
    /// GC.CollectionCount(0) 不受这些影响：它就是 GC 真的发生了几次，
    /// 而这正是高频收发最该关心的量——卡顿来自 GC，不来自"分配了多少字节"本身。
    /// </summary>
    public static class GcMeter
    {
        /// <summary>预热轮数：让 JIT、静态初始化、池预热都先付掉。</summary>
        public const int Warmup = 200;

        /// <summary>跑 iterations 次 iteration，返回期间发生的 gen0 GC 次数。</summary>
        public static int Gen0For(Action iteration, int iterations)
        {
            for (int i = 0; i < Warmup; i++) iteration();
            Collect();

            int before = GC.CollectionCount(0);
            for (int i = 0; i < iterations; i++) iteration();
            int after = GC.CollectionCount(0);
            return after - before;
        }

        /// <summary>跑 iterations 次 iteration，返回最好一次的耗时（毫秒），repeat 次取最小。</summary>
        public static double MsFor(Action iteration, int iterations, int repeat = 3)
        {
            double best = double.MaxValue;
            for (int r = 0; r < repeat; r++)
            {
                Collect();
                Stopwatch sw = Stopwatch.StartNew();
                for (int i = 0; i < iterations; i++) iteration();
                sw.Stop();
                double ms = sw.Elapsed.TotalMilliseconds;
                if (ms < best) best = ms;
            }
            return best;
        }

        public static void Collect()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }
}