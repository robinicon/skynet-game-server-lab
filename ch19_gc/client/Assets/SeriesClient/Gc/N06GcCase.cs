using System;
using GameProto;
using Google.Protobuf;
using UnityNetFramework;

namespace SeriesClient.Gc
{
    /// <summary>
    /// N06 的度量用例本体：同一段代码被 player 自测（N06GcSelfTest）和 Editor 批处理
    /// （N06GcRunner）共用，保证两条路径报的是同一组数。
    ///
    /// 测两件事：
    ///   1. 高频组包（20000 次 EchoReq）：数组池 vs 朴素 new 的托管堆增量；
    ///   2. 声明式路由派发（5000 条）：MainThread=true 会为每条消息捕获一个闭包入队，
    ///      MainThread=false 直接在调用线程回调——这条常被说成"零装箱"，实测不是。
    ///
    /// 计量方式见 GcMeter：Unity Mono 下 GC.GetAllocatedBytesForCurrentThread() 恒返回 0，
    /// Profiler.GetTotalAllocatedMemoryLong() 在 Editor 里噪声过大，只能分批强制 GC + 堆增量。
    /// </summary>
    public static class N06GcCase
    {
        public const int PackCount = 20000;
        public const int RouteCount = 5000;
        private const int RouteBatch = 500;

        public struct Result
        {
            public long PooledBytes;
            public long NaiveBytes;
            public long MainThreadBytes;
            public long BackgroundBytes;
            public int PackCount;
            public int RouteCount;
        }

        // MessageRouter 是进程级单例且没有反注册接口：重复 Register 会让一条消息回调两次，
        // 分配量直接翻倍，所以整个进程只注册一次。
        private static bool _routedRegistered;

        public static Result Run()
        {
            Result r = new Result();
            r.PackCount = PackCount;
            r.RouteCount = RouteCount;

            // 池化路径：唯一变量是 byte[] 从池里借还是 new
            r.PooledBytes = GcMeter.Measure(delegate
            {
                byte[] body = new EchoReq { Text = "gc-test", Seq = 1 }.ToByteArray();
                int size = PacketCodec.TotalHeaderSize + body.Length;
                byte[] frame = ByteBufferPool.Rent(size);
                PacketCodec.Encode(1003, body, new Span<byte>(frame, 0, size));
                ByteBufferPool.Return(frame);
            }, PackCount);

            // 朴素路径：其余代码一字不差，只把 Rent 换成 new
            r.NaiveBytes = GcMeter.Measure(delegate
            {
                byte[] body = new EchoReq { Text = "gc-test", Seq = 1 }.ToByteArray();
                int size = PacketCodec.TotalHeaderSize + body.Length;
                byte[] frame = new byte[size];
                PacketCodec.Encode(1003, body, new Span<byte>(frame, 0, size));
                GC.KeepAlive(frame);
            }, PackCount);

            if (!_routedRegistered)
            {
                MessageRouter.Instance.Register(new Routed());
                _routedRegistered = true;
            }

            // 消息对象在测量循环外构造：这里测的是派发开销，不是 Protobuf 序列化
            LoginResp login = new LoginResp { Result = 1, Message = "ok" };
            EchoResp echo = new EchoResp { Seq = 1, Text = "ok" };

            r.MainThreadBytes = GcMeter.Measure(delegate
            {
                MessageRouter.Instance.Dispatch(1002, login);
                MainThreadDispatcher.Instance.Pump();
            }, RouteCount, RouteBatch);

            r.BackgroundBytes = GcMeter.Measure(delegate
            {
                MessageRouter.Instance.Dispatch(1004, echo);
            }, RouteCount, RouteBatch);

            return r;
        }

        public static double SavePercent(Result r)
        {
            if (r.NaiveBytes <= 0) return 0;
            return (1.0 - (double)r.PooledBytes / r.NaiveBytes) * 100.0;
        }

        public static double BackgroundBytesPerMsg(Result r)
        {
            return r.RouteCount <= 0 ? 0 : (double)r.BackgroundBytes / r.RouteCount;
        }

        /// <summary>组包路径是否真的省了分配（阈值 20%：低于这个数说明池没起作用）。</summary>
        public static bool PackOptimized(Result r)
        {
            return r.PooledBytes < r.NaiveBytes && SavePercent(r) >= 20.0;
        }

        /// <summary>主线程派发必然比后台派发多分配（闭包入队），后台应接近 0。</summary>
        public static bool RouteCostVisible(Result r)
        {
            return r.MainThreadBytes > r.BackgroundBytes;
        }

        public static string[] Lines(Result r)
        {
            return new string[]
            {
                string.Format("组包 {0} 次：数组池 {1:F1} KB / 朴素 new {2:F1} KB / 节省 {3:F1}%",
                    r.PackCount, r.PooledBytes / 1024f, r.NaiveBytes / 1024f, SavePercent(r)),
                string.Format("路由派发 {0} 条：MainThread=true {1:F1} KB（约 {2:F0} B/条） / MainThread=false {3:F1} KB",
                    r.RouteCount, r.MainThreadBytes / 1024f, BackgroundBytesPerMsg(r), r.BackgroundBytes / 1024f),
                "说明: 主线程派发每条消息会捕获一个闭包入队，这是声明式路由的隐性成本。",
            };
        }

        private sealed class Routed
        {
            public int Hits;

            [MessageRoute(1002, true)]
            private void OnLogin(LoginResp msg) { Hits++; }

            [MessageRoute(1004, false)]
            private void OnEcho(EchoResp msg) { Hits++; }
        }
    }
}