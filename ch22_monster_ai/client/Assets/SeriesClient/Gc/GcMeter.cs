using System;

namespace SeriesClient.Gc
{
    /// <summary>
    /// ch22 只用到"保留量"这一个口径：FSM 与行为树各建 10000 个实例，看托管堆涨了多少。
    ///
    /// 注意边界：Mono 的堆按段增长、空闲区会被复用，GC.GetTotalMemory(false) 的增量
    /// 对绝对值始终偏低（写 2 MB 只报 409 KB 那种）。所以这里的 KB 数只用来比
    /// **两条路径的相对量级**，不要当准确字节数引用——N06 那篇把这个坑拆过一遍。
    /// </summary>
    public static class GcMeter
    {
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