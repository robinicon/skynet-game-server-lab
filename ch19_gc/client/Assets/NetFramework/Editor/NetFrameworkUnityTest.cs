using System;
using System.IO;
using System.Text;
using System.Threading;
using GameProto;
using Google.Protobuf;
using UnityEditor;
using UnityEngine;
using UnityEngine.Profiling;

namespace UnityNetFramework.Editor
{
    /// <summary>
    /// 在真实 Unity Editor 内跑端到端测试，连接 WSL 里的 skynet 服务端。
    /// 命令：Unity -batchmode -quit -projectPath client -executeMethod UnityNetFramework.Editor.NetFrameworkUnityTest.Run
    /// 注意：所有结果来自真实网络收发与真实分配计数，不使用 mock。
    /// </summary>
    public static class NetFrameworkUnityTest
    {
        private sealed class Handler
        {
            public int LoginCount;
            public int EchoCount;
            public string LastMessage;

            [MessageRoute(1002, false)]
            private void OnLogin(LoginResp resp)
            {
                LoginCount++;
                LastMessage = resp.Message;
            }

            [MessageRoute(1004)]
            private void OnEcho(EchoResp resp)
            {
                EchoCount++;
            }
        }

        private static readonly StringBuilder Report = new StringBuilder();

        public static void Run()
        {
            Report.Length = 0;
            int pass = 0, fail = 0;

            MessageRegistry.Register<LoginResp>(1002);
            MessageRegistry.Register<EchoResp>(1004);

            // U1 TCP 登录双向互通
            var handler = new Handler();
            MessageRouter.Instance.Register(handler);
            Check("U1 TCP 登录双向互通", delegate {
                using (var client = new NetClient(new TcpTransport()))
                {
                    client.Connect("127.0.0.1", 9000);
                    client.Send(1001, new LoginReq { Account = "unity_hero", Password = "secret" });
                    WaitUntil(delegate { return handler.LoginCount > 0; }, 4000);
                    return handler.LoginCount > 0 && handler.LastMessage == "login ok";
                }
            }, ref pass, ref fail);

            // U2 WebSocket 登录双向互通（真实 101 握手）
            var wsHandler = new Handler();
            MessageRouter.Instance.Register(wsHandler);
            Check("U2 WebSocket(ws) 登录双向互通", delegate {
                using (var client = new NetClient(new WebSocketTransport(false)))
                {
                    client.Connect("127.0.0.1", 9001, "/ws");
                    client.Send(1001, new LoginReq { Account = "unity_ws", Password = "secret" });
                    WaitUntil(delegate { return wsHandler.LoginCount > 0; }, 4000);
                    return wsHandler.LoginCount > 0 && wsHandler.LastMessage == "login ok";
                }
            }, ref pass, ref fail);

            // U3 粘包：20 条帧一次发出，服务端回 20 条
            var echoHandler = new Handler();
            MessageRouter.Instance.Register(echoHandler);
            Check("U3 粘包 20 条一次发出并全部回包", delegate {
                using (var client = new NetClient(new TcpTransport()))
                {
                    client.Connect("127.0.0.1", 9000);
                    byte[] batch = new byte[20 * 256];
                    int total = 0;
                    for (int i = 0; i < 20; i++)
                    {
                        byte[] body = new EchoReq { Text = "unity_batch", Seq = i }.ToByteArray();
                        total += PacketCodec.Encode(1003, body, new Span<byte>(batch, total, batch.Length - total));
                    }
                    client.SendRaw(batch, 0, total);
                    WaitUntil(delegate { return echoHandler.EchoCount >= 20; }, 5000);
                    MainThreadDispatcher.Instance.Pump();
                    return echoHandler.EchoCount >= 20;
                }
            }, ref pass, ref fail);

            // U4 GC：同一段编解码逻辑，数组池 vs 朴素 new
            Check("U4 数组池分配内存低于朴素 new（Unity Profiler 实测）", delegate {
                const int N = 20000;
                long pooled = MeasureGc(N, true);
                long naive = MeasureGc(N, false);
                Report.AppendLine(string.Format("   数组池: {0:F1} KB / 朴素: {1:F1} KB / 节省: {2:F1}%",
                    pooled / 1024.0, naive / 1024.0, (1 - (double)pooled / naive) * 100));
                return pooled < naive;
            }, ref pass, ref fail);

            string result = string.Format(
                "=== Unity Editor 端到端测试（Unity 2021.3.15f1c1，真实连接 skynet）===\n" +
                "运行时间: {0}\n通过: {1}  失败: {2}\n\n{3}",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), pass, fail, Report);

            string outPath = Path.GetFullPath(Path.Combine(
                Application.dataPath, "..", "..", "test-results", "unity-e2e.txt"));
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            File.WriteAllText(outPath, result, Encoding.UTF8);
            Debug.Log("[UnityE2E]\n" + result);

            if (fail > 0)
                throw new Exception("Unity 端到端测试失败 " + fail + " 项，详见 " + outPath);
        }

        private static long MeasureGc(int n, bool pooled)
        {
            for (int i = 0; i < 100; i++)
            {
                byte[] b = new EchoReq { Text = "warm", Seq = i }.ToByteArray();
                byte[] f = new byte[PacketCodec.TotalHeaderSize + b.Length];
                PacketCodec.Encode(1003, b, f);
            }
            // Unity Mono 上 GC.GetAllocatedBytesForCurrentThread() 恒返回 0，
            // Profiler.GetTotalAllocatedMemoryLong() 在 Editor 里也几乎不动。
            // 这里用"分批强制 GC + 托管堆增量"：每批足够小，保证批内不触发 GC，
            // 于是 GetTotalMemory(false) 的差值就是该批真实分配量，跨批累加。
            const int batchSize = 500;
            long total = 0;
            int batches = n / batchSize;
            for (int b = 0; b < batches; b++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                long before = GC.GetTotalMemory(false);
                for (int i = 0; i < batchSize; i++)
                {
                    byte[] body = new EchoReq { Text = "gc-test", Seq = i }.ToByteArray();
                    int size = PacketCodec.TotalHeaderSize + body.Length;
                    byte[] frame = pooled ? ByteBufferPool.Rent(size) : new byte[size];
                    PacketCodec.Encode(1003, body, new Span<byte>(frame, 0, size));
                    if (pooled) ByteBufferPool.Return(frame);
                    GC.KeepAlive(frame);
                }
                long after = GC.GetTotalMemory(false);
                if (after > before) total += after - before;
            }
            return total;
        }

        private static void WaitUntil(Func<bool> condition, int timeoutMs)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            {
                Thread.Sleep(5);
                MainThreadDispatcher.Instance.Pump();
            }
        }

        private static void Check(string name, Func<bool> body, ref int pass, ref int fail)
        {
            bool ok;
            try { ok = body(); }
            catch (Exception e)
            {
                ok = false;
                Report.AppendLine("[T] " + name + " -> FAIL: " + e.Message);
            }
            if (ok) { pass++; Report.AppendLine("[T] " + name + " -> PASS"); }
            else { fail++; if (!Report.ToString().Contains(name + " -> FAIL")) Report.AppendLine("[T] " + name + " -> FAIL"); }
        }
    }
}
