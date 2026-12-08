using System;

namespace SeriesClient.Gc
{
    /// <summary>
    /// Unity Mono 下 GC.GetAllocatedBytesForCurrentThread() 恒为 0，
    /// Profiler.GetTotalAllocatedMemoryLong 在 Editor 里噪声过大。
    /// 这里用"分批强制 GC + 托管堆增量"测量：每批 500 次，批内不触发 GC，
    /// 批前批后各取一次 GC.GetTotalMemory(false)，差值累加。
    /// </summary>
    public static class GcMeter
    {
        public const int DefaultBatchSize = 500;

        public static long Measure(Action iteration, int iterations, int batchSize = DefaultBatchSize)
        {
            // 预热，排除 JIT 与首次分配
            for (int i = 0; i < 100; i++) iteration();

            long total = 0;
            int batches = iterations / batchSize;
            for (int b = 0; b < batches; b++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                long before = GC.GetTotalMemory(false);

                for (int i = 0; i < batchSize; i++) iteration();

                long after = GC.GetTotalMemory(false);
                if (after > before) total += after - before;
            }
            return total;
        }

        /// <summary>测量"保留引用"的总分配量：用于必须对比真实分配字节、但对象会被 GC 的场景。</summary>
        public static long MeasureRetained(Action iteration, int iterations)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long before = GC.GetTotalMemory(false);
            for (int i = 0; i < iterations; i++) iteration();
            long after = GC.GetTotalMemory(false);
            return after > before ? after - before : 0;
        }
    }
}
