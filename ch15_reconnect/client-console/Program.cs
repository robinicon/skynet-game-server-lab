// ch15_reconnect/client — 断线重连客户端状态机的可独立编译版本
//
// 与 unity_client_full/Assets/SeriesClient/Reconnect/ReconnectController.cs 逐字节一致（单一实现，两处镜像）。
// Unity 侧由 SeriesClient.Editor.SeriesUnityTest.RunN02() 在 2021.3 编辑器内复跑同一批用例；
// 这里用 net8.0 控制台复跑，T7 起真实 TcpListener 网关，服务端主动关连接后用 FIN 触发重连。
//
// 运行：cd ch15_reconnect/client && dotnet run -c Release
// 输出：../test-results/reconnect-client.txt（7 PASS / 0 FAIL）
//
// 实测：同 seed（20261203）下退避序列与 Unity 侧逐项一致（828 / 2394 / 3740 / … ms），
// T1–T6 是纯逻辑无需网络；T7 起真 TcpListener，耗时为实测波动（Unity 96 ms / 本程序 95 ms）。

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using SeriesClient.Reconnect;

string outDir = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "..", "test-results"));
Directory.CreateDirectory(outDir);
string outFile = Path.Combine(outDir, "reconnect-client.txt");

var L = new List<string>();
int pass = 0, fail = 0;

void Check(string name, bool ok)
{
    L.Add((ok ? "[PASS] " : "[FAIL] ") + name);
    if (ok) pass++; else fail++;
}

L.Add("=== N02 断线重连（net8.0 客户端实测）===");

// ---------------- T1 指数退避 ----------------
var cfg = ReconnectController.Config.Default();
var rc = new ReconnectController(cfg, 20261203);

bool okT1 = true;
L.Add("T1 指数退避（1s 起，±20% 抖动，上限 16s）:");
for (int i = 1; i <= 10; i++)
{
    float d = rc.BackoffDelay(i);
    float expect = Math.Min(16f, (float)(1.0 * Math.Pow(2, i - 1)));
    if (d < expect * 0.8f || d > expect * 1.2f) okT1 = false;
    L.Add(string.Format("  attempt {0,2}: {1,6:F0} ms  (期望 {2:F0} ±20%)", i, d * 1000f, expect * 1000f));
}
Check("N02-T1 退避序列", okT1);

// ---------------- T2 状态迁移 ----------------
var rc2 = new ReconnectController(cfg, 7);
var path = new List<LinkState>();
rc2.StateChanged += delegate (LinkState s) { path.Add(s); };
rc2.Connect(delegate { return true; });
rc2.OnDisconnected();
bool r2 = false;
for (int i = 0; i < 200 && !r2; i++) r2 = rc2.Tick(0.05f, delegate { return true; });
L.Add("T2 状态迁移: " + string.Join(" → ", path));
Check("N02-T2 状态机",
      r2 && path.Contains(LinkState.Connecting) && path.Contains(LinkState.Connected)
         && path.Contains(LinkState.Reconnecting));

// ---------------- T3 补发顺序 ----------------
var rc3 = new ReconnectController(cfg, 3);
for (int i = 1; i <= 5; i++) rc3.Enqueue("m" + i);
rc3.Ack(2);
rc3.OnDisconnected();
for (int i = 0; i < 300 && rc3.State != LinkState.Connected; i++) rc3.Tick(0.05f, delegate { return true; });
L.Add(string.Format("T3 补发: 未确认 {0} 条，顺序 [{1}]", rc3.LastFlushCount, rc3.DumpPending()));
Check("N02-T3 补发顺序", rc3.LastFlushCount == 3 && rc3.DumpPending() == "3,4,5");

// ---------------- T4 重复 ack ----------------
int removed = rc3.Ack(4);
int removedAgain = rc3.Ack(4);
L.Add(string.Format("T4 去重: 首次 ack(4) 移除 {0} 条（累计确认 3、4），重复 ack 移除 {1} 条，剩余 [{2}]",
                    removed, removedAgain, rc3.DumpPending()));
Check("N02-T4 重复 ack", removed == 2 && removedAgain == 0 && rc3.DumpPending() == "5");

// ---------------- T5 重试上限 ----------------
// 宽限期放宽到 300s，把"次数上限"和"宽限期"两条路径分开验证，否则 30s 宽限期会先触发 Expired。
var capCfg = ReconnectController.Config.Default();
capCfg.GraceWindowSeconds = 300f;
var rc5 = new ReconnectController(capCfg, 11);
rc5.OnDisconnected();
for (int i = 0; i < 400 && rc5.State == LinkState.Reconnecting; i++) rc5.Tick(0.5f, delegate { return false; });
L.Add(string.Format("T5 上限: 状态 {0}，退避次数 {1}，末次延迟 {2:F0} ms",
                    rc5.State, rc5.DelayHistory.Length, rc5.LastDelaySeconds * 1000f));
Check("N02-T5 重试上限", rc5.State == LinkState.Suspended && rc5.DelayHistory.Length == 10);

// ---------------- T6 宽限期 ----------------
var rc6 = new ReconnectController(cfg, 13);
rc6.OnDisconnected();
for (int i = 0; i < 70 && rc6.State == LinkState.Reconnecting; i++) rc6.Tick(0.5f, delegate { return false; });
L.Add(string.Format("T6 宽限期: 30s 后状态 {0}（离线 {1:F1}s）", rc6.State, rc6.OfflineSeconds));
Check("N02-T6 宽限期", rc6.State == LinkState.Expired);

// ---------------- T7 真实 TCP 回环 ----------------
// 真起 TcpListener：服务端在第一条连接上读完 login 后主动关闭（FIN），客户端由 EOF 判定断线，
// 走完整退避后重建连接，第二条连接上再收一条回应 —— 全程不打桩、不模拟 Disconnected 事件。
var gate = new LoopbackGate();
var e2eCfg = ReconnectController.Config.Default();
e2eCfg.BaseDelaySeconds = 0.1f;   // 控制台里不用等 1s 起步
e2eCfg.MaxDelaySeconds = 1f;
var rc7 = new ReconnectController(e2eCfg, 99);

TcpClient sock = null;
NetworkStream ns = null;
int received = 0;

ConnectAttempt attempt = delegate
{
    try
    {
        if (sock != null) { try { sock.Close(); } catch { } sock = null; }
        sock = new TcpClient();
        sock.Connect(IPAddress.Loopback, gate.Port);
        ns = sock.GetStream();
        byte[] b = Encoding.UTF8.GetBytes("login\n");
        ns.Write(b, 0, b.Length);
        return true;
    }
    catch { return false; }
};

bool firstOk = rc7.Connect(attempt);
if (Io.ReadLine(ns, 2000) != null) received++;          // 首连的回包
Io.ReadLine(ns, 3000);                                  // 服务端关闭 → EOF，返回 null
rc7.OnDisconnected();

var sw = Stopwatch.StartNew();
bool success = false;
while (!success && sw.Elapsed.TotalSeconds < 6)
{
    Thread.Sleep(3);
    success = rc7.Tick(0.02f, attempt);
}
double costMs = sw.Elapsed.TotalMilliseconds;
if (success && Io.ReadLine(ns, 3000) != null) received++; // 重连后的回包

string detail = string.Format("首连 {0}，重连{1}，重连耗时 {2:F0} ms，累计消息 {3} 条 -> {4}",
    firstOk ? "成功" : "失败", success ? "成功" : "失败", costMs, received,
    (success && received >= 2) ? "PASS" : "FAIL");
L.Add("T7 真实 TCP 回环: " + detail);
Check("N02-T7 真实重连", success && received >= 2);
try { if (sock != null) sock.Close(); } catch { }
gate.Dispose();

L.Add("");
L.Add(string.Format("汇总: {0} PASS / {1} FAIL", pass, fail));
File.WriteAllText(outFile, string.Join("\n", L) + "\n", new UTF8Encoding(false));

Console.WriteLine(string.Join("\n", L));
Console.WriteLine();
Console.WriteLine("写入: " + outFile);
return fail == 0 ? 0 : 1;

// ---------------- 辅助 ----------------
static class Io
{
    /// <summary>按行读；EOF、超时、连接重置都返回 null。</summary>
    public static string ReadLine(NetworkStream s, int timeoutMs)
    {
        if (s == null) return null;
        var sb = new StringBuilder();
        var one = new byte[1];
        try
        {
            s.ReadTimeout = timeoutMs;
            while (true)
            {
                int n = s.Read(one, 0, 1);
                if (n <= 0) return null;               // EOF
                if (one[0] == (byte)'\n') return sb.ToString();
                sb.Append((char)one[0]);
            }
        }
        catch { return null; }                          // 超时或被重置
    }
}

/// <summary>回环网关：第一条连接读完 login 就关掉（模拟服务端踢线），之后正常回包。</summary>
sealed class LoopbackGate : IDisposable
{
    readonly TcpListener _listener;
    readonly Thread _accept;
    volatile bool _stop;
    int _accepted;

    public int Port { get; }
    public int Accepted => Volatile.Read(ref _accepted);

    public LoopbackGate()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accept = new Thread(AcceptLoop) { IsBackground = true };
        _accept.Start();
    }

    void AcceptLoop()
    {
        while (!_stop)
        {
            TcpClient c;
            try { c = _listener.AcceptTcpClient(); } catch { return; }
            int n = Interlocked.Increment(ref _accepted);
            var t = new Thread(() => Serve(c, n)) { IsBackground = true };
            t.Start();
        }
    }

    void Serve(TcpClient c, int index)
    {
        try
        {
            using (c)
            {
                var s = c.GetStream();
                Io.ReadLine(s, 3000);                              // 收 login
                byte[] b = Encoding.UTF8.GetBytes("loginresp\n");
                s.Write(b, 0, b.Length);
                Thread.Sleep(index == 1 ? 60 : 2000);            // 首连立刻踢，重连保持
            }
        }
        catch { }
    }

    public void Dispose()
    {
        _stop = true;
        try { _listener.Stop(); } catch { }
    }
}
