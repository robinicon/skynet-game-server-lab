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
    ///   1. 高频组包（100000 次 EchoReq）：数组池 vs 朴素 new，各自的 gen0 GC 次数与耗时；
    ///   2. 声明式路由派发（100000 条）：MainThread=true 会为每条消息捕获一个闭包入队，
    ///      MainThread=false 直接在调用线程回调——"零装箱"只看 GC 次数就知道成不成立。
    ///
    /// 为什么不报 KB：见 GcMeter 的注释，Unity Mono 上没有一处能精确拿到"分配了多少字节"。
    /// </summary>
    public static class N06GcCase
    {
        public const int PackCount = 100000;
        public const int RouteCount = 100000;

        /// <summary>一帧的实际长度（头 + 1003 EchoReq 的 body），用于把 GC 次数折算成"每 GC 容纳多少帧"。</summary>
        public const int FrameBytes = 41;

        public struct Result
        {
            public int PackedGen0;
            public int NaiveGen0;
            public int MainGen0;
            public int BackgroundGen0;

            public double PackedMs;
            public double NaiveMs;
            public double MainMs;
            public double BackgroundMs;

            public int PackCount;
            public int RouteCount;
        }

        // MessageRouter 是进程级单例且没有反注册接口：重复 Register 会让一条消息回调两次，
        // 分配量直接翻倍，所以整个进程只注册一次。
        private static bool _routedRegistered;

        private static Action _packed;
        private static Action _naive;
        private static Action _mainRoute;
        private static Action _backgroundRoute;

        public static Result Run()
        {
            Result r = new Result();
            r.PackCount = PackCount;
            r.RouteCount = RouteCount;

            // 池化路径：唯一变量是 byte[] 从池里借还是 new
            _packed = delegate
            {
                byte[] body = new EchoReq { Text = "gc-test", Seq = 1 }.ToByteArray();
                int size = PacketCodec.TotalHeaderSize + body.Length;
                byte[] frame = ByteBufferPool.Rent(size);
                PacketCodec.Encode(1003, body, new Span<byte>(frame, 0, size));
                ByteBufferPool.Return(frame);
            };

            // 朴素路径：其余代码一字不差，只把 Rent 换成 new
            _naive = delegate
            {
                byte[] body = new EchoReq { Text = "gc-test", Seq = 1 }.ToByteArray();
                int size = PacketCodec.TotalHeaderSize + body.Length;
                byte[] frame = new byte[size];
                PacketCodec.Encode(1003, body, new Span<byte>(frame, 0, size));
                GC.KeepAlive(frame);
            };

            if (!_routedRegistered)
            {
                MessageRouter.Instance.Register(new Routed());
                _routedRegistered = true;
            }

            // 消息对象在测量循环外构造：这里测的是派发开销，不是 Protobuf 序列化
            LoginResp login = new LoginResp { Result = 1, Message = "ok" };
            EchoResp echo = new EchoResp { Seq = 1, Text = "ok" };

            _mainRoute = delegate
            {
                MessageRouter.Instance.Dispatch(1002, login);
                MainThreadDispatcher.Instance.Pump();
            };

            _backgroundRoute = delegate
            {
                MessageRouter.Instance.Dispatch(1004, echo);
            };

            r.PackedGen0 = GcMeter.Gen0For(_packed, PackCount);
            r.NaiveGen0 = GcMeter.Gen0For(_naive, PackCount);
            r.MainGen0 = GcMeter.Gen0For(_mainRoute, RouteCount);
            r.BackgroundGen0 = GcMeter.Gen0For(_backgroundRoute, RouteCount);

            r.PackedMs = GcMeter.MsFor(_packed, PackCount);
            r.NaiveMs = GcMeter.MsFor(_naive, PackCount);
            r.MainMs = GcMeter.MsFor(_mainRoute, RouteCount);
            r.BackgroundMs = GcMeter.MsFor(_backgroundRoute, RouteCount);

            return r;
        }

        /// <summary>每触发一次 gen0 GC 平均能跑多少次组包，越大越好；0 表示一次都没触发。</summary>
        public static double PacksPerGc(int gen0)
        {
            return gen0 <= 0 ? double.PositiveInfinity : (double)PackCount / gen0;
        }

        public static string FramesPerGc(int gen0)
        {
            if (gen0 <= 0) return "一次都没触发";
            return string.Format("{0:F0} 帧", (double)PackCount / gen0);
        }

        /// <summary>组包路径是否真的压低 GC 次数（池化至少少触发 1 次 gen0）。</summary>
        public static bool PackOptimized(Result r)
        {
            return r.PackedGen0 < r.NaiveGen0;
        }

        /// <summary>主线程派发必然产生闭包、必然触发 GC；后台直接回调应当一次都不触发。</summary>
        public static bool RouteCostVisible(Result r)
        {
            return r.MainGen0 > 0 && r.BackgroundGen0 == 0;
        }

        public static string[] Lines(Result r)
        {
            return new string[]
            {
                string.Format("组包 {0} 次（每帧 {1} B，帧数据合计 {2:F1} KB）：数组池 gen0 GC {3} 次 / 朴素 new {4} 次",
                    r.PackCount, FrameBytes, (double)r.PackCount * FrameBytes / 1024.0, r.PackedGen0, r.NaiveGen0),
                string.Format("  每触发一次 GC 容纳的组包次数：数组池 {0} / 朴素 new {1}",
                    FramesPerGc(r.PackedGen0), FramesPerGc(r.NaiveGen0)),
                string.Format("  耗时：数组池 {0:F0} ms / 朴素 new {1:F0} ms", r.PackedMs, r.NaiveMs),
                string.Format("路由派发 {0} 条：MainThread=true gen0 GC {1} 次 / MainThread=false {2} 次",
                    r.RouteCount, r.MainGen0, r.BackgroundGen0),
                string.Format("  耗时：MainThread=true {0:F0} ms / MainThread=false {1:F0} ms", r.MainMs, r.BackgroundMs),
                "说明: 主线程派发每条消息都会捕获一个闭包入队，这是声明式路由的隐性成本——后台线程直接回调则一次 GC 都不触发。",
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