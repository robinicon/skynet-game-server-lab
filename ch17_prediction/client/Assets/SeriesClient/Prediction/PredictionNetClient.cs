using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace SeriesClient.Prediction
{
    /// <summary>服务器回包：确认序号 + ack 时刻的权威位置快照。</summary>
    public struct AckPacket
    {
        public int AckSeq;
        public float AuthorityPos;
    }

    /// <summary>
    /// 预测客户端（引擎无关）：真连 TCP，上行输入、下行 ack，收到就走和解。
    ///
    /// 行协议（测试用，字段少到能一眼看懂）：
    ///   上行 <c>I,&lt;seq&gt;,&lt;dir&gt;,&lt;dt&gt;</c>
    ///   下行 <c>A,&lt;ackSeq&gt;,&lt;pos&gt;</c>（服务端每确认一个输入回一条）
    ///   下行 <c>S,&lt;pos&gt;</c>（服务端周期性播报当前权威位置，供对账）
    /// </summary>
    public sealed class PredictionNetClient : IDisposable
    {
        private readonly PredictionClient _client;
        private readonly ConcurrentQueue<AckPacket> _acks = new ConcurrentQueue<AckPacket>();
        private readonly object _sendGate = new object();

        private TcpClient _tcp;
        private NetworkStream _stream;
        private Thread _reader;
        private volatile bool _running;

        public PredictionNetClient(PredictionClient client)
        {
            _client = client;
        }

        public float LastServerPos { get; private set; }
        public int ReceivedAcks { get; private set; }
        public int ParseErrors { get; private set; }
        public double TotalReconcileMs { get; private set; }
        public int ReconcileCalls { get; private set; }

        public PredictionClient Client { get { return _client; } }

        public bool Connect(string host, int port, int timeoutMs)
        {
            _tcp = new TcpClient();
            IAsyncResult ar = _tcp.BeginConnect(host, port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
            _tcp.EndConnect(ar);
            _tcp.NoDelay = true;
            _stream = _tcp.GetStream();
            return true;
        }

        public void Start()
        {
            _running = true;
            _reader = new Thread(ReadLoop);
            _reader.IsBackground = true;
            _reader.Start();
        }

        private void ReadLoop()
        {
            byte[] buf = new byte[4096];
            StringBuilder sb = new StringBuilder(4096);
            try
            {
                while (_running)
                {
                    int n = _stream.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    sb.Append(Encoding.ASCII.GetString(buf, 0, n));
                    string all = sb.ToString();
                    int idx;
                    while ((idx = all.IndexOf('\n')) >= 0)
                    {
                        string line = all.Substring(0, idx).Trim();
                        all = all.Substring(idx + 1);
                        if (line.Length > 0) ParseLine(line);
                    }
                    sb.Length = 0;
                    sb.Append(all);
                }
            }
            catch (Exception)
            {
            }
        }

        private void ParseLine(string line)
        {
            string[] p = line.Split(',');
            if (p.Length == 3 && p[0] == "A")
            {
                AckPacket ack;
                if (!int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out ack.AckSeq)) { ParseErrors++; return; }
                if (!float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out ack.AuthorityPos)) { ParseErrors++; return; }
                ReceivedAcks++;
                _acks.Enqueue(ack);
            }
            else if (p.Length == 2 && p[0] == "S")
            {
                float v;
                if (float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out v)) LastServerPos = v;
                else ParseErrors++;
            }
            else
            {
                ParseErrors++;
            }
        }

        /// <summary>
        /// 一个固定步：本地预测 + 上行输入 + 消费所有已到的 ack 做和解。
        /// </summary>
        public int Tick(float dir, float dt)
        {
            int seq = _client.ApplyInput(dir, dt);
            Send(string.Format(CultureInfo.InvariantCulture, "I,{0},{1:F4},{2:F6}\n", seq, dir, dt));

            AckPacket ack;
            while (_acks.TryDequeue(out ack))
            {
                Stopwatch sw = Stopwatch.StartNew();
                _client.Reconcile(ack.AuthorityPos, ack.AckSeq);
                sw.Stop();
                TotalReconcileMs += sw.Elapsed.TotalMilliseconds;
                ReconcileCalls++;
            }

            _client.StepDisplay(dt);
            return seq;
        }

        /// <summary>只消费已到的 ack（不再产生新输入），用于验证「停手后能量收敛」。</summary>
        public int DrainAcks()
        {
            int n = 0;
            AckPacket ack;
            while (_acks.TryDequeue(out ack))
            {
                Stopwatch sw = Stopwatch.StartNew();
                _client.Reconcile(ack.AuthorityPos, ack.AckSeq);
                sw.Stop();
                TotalReconcileMs += sw.Elapsed.TotalMilliseconds;
                ReconcileCalls++;
                n++;
            }
            _client.StepDisplay(1f / 60f);
            return n;
        }

        private void Send(string line)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(line);
            lock (_sendGate)
            {
                try { _stream.Write(bytes, 0, bytes.Length); } catch (Exception) { }
            }
        }

        public void Dispose()
        {
            _running = false;
            try { if (_tcp != null) _tcp.Close(); } catch (Exception) { }
            try { if (_reader != null) _reader.Join(300); } catch (Exception) { }
        }
    }
}
