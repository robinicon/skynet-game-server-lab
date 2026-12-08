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

            // U3 粘包 + 半包：20 条帧一次发出（粘包），再单独发 1 条拆成两次（半包），应回 21 条
            var echoHandler = new Handler();
            MessageRouter.Instance.Register(echoHandler);
            Check("U3 粘包 20 条 + 半包 1 条（拆两次发出）全部回包", delegate {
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
                    client.SendRaw(batch, 0, total);      // 20 条挤在一个 write 里

                    // 帧格式固定，先算出这一条的总长，再从中间切断分两次写
                    byte[] body2 = new EchoReq { Text = "unity_half", Seq = 20 }.ToByteArray();
                    byte[] frame2 = new byte[256];
                    int len2 = PacketCodec.Encode(1003, body2, new Span<byte>(frame2, 0, frame2.Length));
                    int cut = 5;                          // 5B：长度前缀 + 协议号 + body 长度都没发全
                    client.SendRaw(frame2, 0, cut);
                    Thread.Sleep(200);                     // 让服务端先收到半截
                    client.SendRaw(frame2, cut, len2 - cut);

                    WaitUntil(delegate { return echoHandler.EchoCount >= 21; }, 6000);
                    Thread.Sleep(300);                     // 再等一会，确认没有多解出来的脏包
                    MainThreadDispatcher.Instance.Pump();
                    Report.AppendLine(string.Format("   粘包 20 条 + 半包第 1 条分 2 次发（{0}B / {1}B）：回包 {2} 条",
                        cut, len2 - cut, echoHandler.EchoCount));
                    return echoHandler.EchoCount == 21;
                }
            }, ref pass, ref fail);

            // U4 GC：同一段编解码逻辑，数组池 vs 朴素 new
            Check("U4 数组池把 gen0 GC 次数压得更低", delegate {
                const int N = 100000;
                int pooled = CountGen0(N, true);
                int naive = CountGen0(N, false);
                Report.AppendLine(string.Format("   数组池: gen0 GC {0} 次 / 朴素 new: {1} 次（每 GC {2:F0} 帧 → {3:F0} 帧，共 {4} 次编解码）",
                    pooled, naive, (double)N / naive, (double)N / pooled, N));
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

        private static int CountGen0(int n, bool pooled)
        {
            Action step = delegate
            {
                byte[] body = new EchoReq { Text = "gc-test", Seq = 1 }.ToByteArray();
                int size = PacketCodec.TotalHeaderSize + body.Length;
                byte[] frame = pooled ? ByteBufferPool.Rent(size) : new byte[size];
                PacketCodec.Encode(1003, body, new Span<byte>(frame, 0, size));
                if (pooled) ByteBufferPool.Return(frame);
                GC.KeepAlive(frame);
            };

            for (int i = 0; i < 200; i++) step();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            // 为什么不用"分配字节"：Unity 2021.3 的 Mono 上 GetAllocatedBytesForCurrentThread()
            // 恒返回 0、GetTotalAllocatedBytes() 不存在、AppDomain 分配监控 NotImplemented，
            // 只剩 GetTotalMemory(false)，而它按段增长（写 2 MB 只报 409 KB，分小批累加又高报）。
            // 唯一稳定可复现的是 gen0 GC 次数——而这正是卡顿的来源。
            int before = GC.CollectionCount(0);
            for (int i = 0; i < n; i++) step();
            return GC.CollectionCount(0) - before;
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
