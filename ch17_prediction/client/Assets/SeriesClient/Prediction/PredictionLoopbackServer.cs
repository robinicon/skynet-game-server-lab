using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace SeriesClient.Prediction
{
    /// <summary>
    /// player 内自测用的权威服务器（回环，单连接）。
    ///
    /// 行协议与 ch17_prediction/client 里的控制台服务器完全一致：
    ///   上行 <c>I,&lt;seq&gt;,&lt;dir&gt;,&lt;dt&gt;</c>
    ///   下行 <c>A,&lt;ackSeq&gt;,&lt;pos&gt;</c> / <c>S,&lt;pos&gt;</c>
    ///
    /// 为了在回环上也造出真实的 200ms RTT：收到输入后延迟 <see cref="OneWayMs"/> 才结算，
    /// ack 再延迟 <see cref="OneWayMs"/> 才下发，单程各 100ms。
    /// 第 <see cref="BlockedSeq"/> 个输入按 50% 结算（模拟被障碍挡一下），逼出一次真实纠正。
    /// </summary>
    public sealed class PredictionLoopbackServer : IDisposable
    {
        public int OneWayMs = 100;
        public int BlockedSeq = 60;
        public float BlockedMultiplier = 0.5f;

        private TcpListener _listener;
        private Socket _socket;
        private Thread _accept;
        private Thread _flush;
        private volatile bool _running;
        private readonly object _gate = new object();

        private readonly Queue<long[]> _applyDue = new Queue<long[]>();   // [dueTick, seq] + 并行保存 dir/dt
        private readonly Queue<float[]> _applyArgs = new Queue<float[]>(); // [dir, dt]
        private readonly Queue<long[]> _ackDue = new Queue<long[]>();
        private readonly Queue<float> _ackPos = new Queue<float>();
        private float _pos;
        private int _inputs;

        /// <summary>单调毫秒时钟。Unity 的 .NET 2.0 子集里没有 Environment.TickCount64。</summary>
        private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        private static long Now() { return (long)Clock.Elapsed.TotalMilliseconds; }

        public int ReceivedInputs { get { lock (_gate) return _inputs; } }
        public float AuthorityPos { get { lock (_gate) return _pos; } }

        public void Start(out int port)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _listener.Start();
            port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _running = true;

            _accept = new Thread(AcceptLoop) { IsBackground = true };
            _accept.Start();
            _flush = new Thread(FlushLoop) { IsBackground = true };
            _flush.Start();
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    Socket s = _listener.AcceptSocket();
                    s.NoDelay = true;
                    lock (_gate) { _socket = s; }
                    ThreadPool.QueueUserWorkItem(delegate { ReadLoop(s); });
                }
                catch (Exception)
                {
                    return;
                }
            }
        }

        private void ReadLoop(Socket s)
        {
            byte[] buf = new byte[2048];
            StringBuilder sb = new StringBuilder(2048);
            try
            {
                while (_running)
                {
                    int n = s.Receive(buf);
                    if (n <= 0) break;
                    sb.Append(Encoding.ASCII.GetString(buf, 0, n));
                    string all = sb.ToString();
                    int idx;
                    while ((idx = all.IndexOf('\n')) >= 0)
                    {
                        string line = all.Substring(0, idx).Trim();
                        all = all.Substring(idx + 1);
                        HandleInput(line);
                    }
                    sb.Length = 0;
                    sb.Append(all);
                }
            }
            catch (Exception)
            {
            }
        }

        private void HandleInput(string line)
        {
            string[] p = line.Split(',');
            if (p.Length != 4 || p[0] != "I") return;
            int seq;
            float dir, dt;
            if (!int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out seq)) return;
            if (!float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out dir)) return;
            if (!float.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out dt)) return;

            lock (_gate)
            {
                _inputs++;
                _applyDue.Enqueue(new long[] { Now() + OneWayMs, seq });
                _applyArgs.Enqueue(new float[] { dir, dt });
            }
        }

        public bool WaitConnected(int timeoutMs)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < end)
            {
                lock (_gate) { if (_socket != null) return true; }
                Thread.Sleep(5);
            }
            return false;
        }

        private void FlushLoop()
        {
            long lastBroadcast = 0;
            while (_running)
            {
                try
                {
                    long now = Now();
                    List<string> outLines = new List<string>();
                    lock (_gate)
                    {
                        while (_applyDue.Count > 0 && _applyDue.Peek()[0] <= now)
                        {
                            long[] head = _applyDue.Dequeue();
                            float[] args = _applyArgs.Dequeue();
                            float mult = (head[1] == BlockedSeq) ? BlockedMultiplier : 1f;
                            _pos += args[0] * PredictionClient.Speed * args[1] * mult;
                            _ackDue.Enqueue(new long[] { now + OneWayMs, head[1] });
                            _ackPos.Enqueue(_pos);
                        }
                        while (_ackDue.Count > 0 && _ackDue.Peek()[0] <= now)
                        {
                            long[] head = _ackDue.Dequeue();
                            float pos = _ackPos.Dequeue();
                            outLines.Add(string.Format(CultureInfo.InvariantCulture, "A,{0},{1:F5}\n", head[1], pos));
                        }
                        if (now - lastBroadcast >= 50)
                        {
                            outLines.Add(string.Format(CultureInfo.InvariantCulture, "S,{0:F5}\n", _pos));
                            lastBroadcast = now;
                        }
                        if (outLines.Count > 0 && _socket != null)
                        {
                            byte[] bytes = Encoding.ASCII.GetBytes(string.Concat(outLines));
                            try { _socket.Send(bytes); } catch (Exception) { }
                        }
                    }
                    Thread.Sleep(3);
                }
                catch (Exception)
                {
                    return;
                }
            }
        }

        public void Dispose()
        {
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch (Exception) { }
            lock (_gate)
            {
                try { if (_socket != null) _socket.Close(); } catch (Exception) { }
                _socket = null;
            }
        }
    }
}
