using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace SeriesClient.Reconnect
{
    /// <summary>
    /// N02 的 Unity 运行时层：把 ReconnectController 接到引擎循环上。
    ///
    /// 这一层负责「真实客户端才有的东西」，逻辑本身仍在 ReconnectController：
    ///   1. 时钟用 Time.unscaledTimeAsDouble —— 暂停菜单把 timeScale 设 0 时，重连不许停；
    ///   2. socket 全部在后台 I/O 线程，Unity API 只在 Update 里碰（主线程），
    ///      事件经 ConcurrentQueue 跨线程投递；
    ///   3. OnApplicationPause 收到系统回调时主动 close 并强制进入 Reconnecting
    ///      —— 安卓/iOS 切后台会被系统掐 socket，回来不能装没事；
    ///   4. 单帧 delta 夹到 0.25s，避免卡顿或断点后一帧把计时器打穿；
    ///   5. 回前台调用 ForceRetryNow，不让玩家盯着 16 秒的退避干等。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ReconnectClientBehaviour : MonoBehaviour
    {
        private enum IoKind
        {
            Connected,
            ConnectFailed,
            Disconnected,
            Data,
        }

        private struct IoEvent
        {
            public IoKind Kind;
            public string Text;
        }

        [Header("目标")]
        [SerializeField] private string _host = "127.0.0.1";
        [SerializeField] private int _port = 4000;
        [SerializeField] private int _connectTimeoutMs = 300;

        [Header("退避策略")]
        [SerializeField] private float _baseDelaySeconds = 1f;
        [SerializeField] private float _maxDelaySeconds = 16f;
        [SerializeField, Range(0f, 0.5f)] private float _jitter = 0.2f;
        [SerializeField] private int _maxAttempts = 10;
        [SerializeField] private float _graceWindowSeconds = 30f;
        [SerializeField] private int _seed = 20261203;

        [Header("调试")]
        [SerializeField] private bool _verboseLog = true;

        private readonly ConcurrentQueue<IoEvent> _events = new ConcurrentQueue<IoEvent>();
        private readonly ConcurrentQueue<byte[]> _sendQueue = new ConcurrentQueue<byte[]>();
        private readonly List<string> _received = new List<string>();

        private ReconnectController _ctl;
        private Socket _socket;
        private Thread _ioThread;
        private volatile bool _ioRunning;
        private volatile bool _attemptInFlight;
        private volatile bool _initialInFlight;
        private volatile Socket _freshSocket;
        private double _lastUnscaledTime;
        private bool _paused;
        private bool _blueprintReady;

        /// <summary>逻辑时钟推进过的总秒数（unscaled），测试用来核对「暂停期间没走」。</summary>
        public double ClientClock { get; private set; }
        public int AttemptsStarted { get; private set; }
        public int LastAttemptFrame { get; private set; }
        public bool IsPaused { get { return _paused; } }
        public bool AttemptInFlight { get { return _attemptInFlight; } }
        public LinkState State { get { return _ctl == null ? LinkState.Disconnected : _ctl.State; } }
        public ReconnectController Controller { get { return _ctl; } }
        public IList<string> Received { get { return _received; } }

        public event Action<LinkState> StateChanged;
        public event Action Reconnected;

        /// <summary>测试/运行时注入参数（必须在 StartClient 之前调用）。</summary>
        public void Configure(string host, int port, float baseDelay, float maxDelay, float jitter,
            int maxAttempts, float graceSeconds, int seed, int connectTimeoutMs)
        {
            _host = host;
            _port = port;
            _baseDelaySeconds = baseDelay;
            _maxDelaySeconds = maxDelay;
            _jitter = jitter;
            _maxAttempts = maxAttempts;
            _graceWindowSeconds = graceSeconds;
            _seed = seed;
            _connectTimeoutMs = connectTimeoutMs;
            RebuildController();
        }

        private void RebuildController()
        {
            if (_ctl != null) _ctl.StateChanged -= OnControllerStateChanged;
            _blueprintReady = false;
            BuildController();
        }

        private void Awake()
        {
            DontDestroyOnLoad(gameObject);
            Application.runInBackground = true;
            BuildController();
        }

        private void BuildController()
        {
            if (_blueprintReady) return;
            ReconnectController.Config cfg = ReconnectController.Config.Default();
            cfg.BaseDelaySeconds = _baseDelaySeconds;
            cfg.MaxDelaySeconds = _maxDelaySeconds;
            cfg.Jitter = _jitter;
            cfg.MaxAttempts = _maxAttempts;
            cfg.GraceWindowSeconds = _graceWindowSeconds;
            _ctl = new ReconnectController(cfg, _seed);
            _ctl.StateChanged += OnControllerStateChanged;
            _blueprintReady = true;
            _lastUnscaledTime = Time.unscaledTimeAsDouble;
        }

        /// <summary>发起首连（异步，结果在后续帧里回填）。</summary>
        public void StartClient()
        {
            if (!_blueprintReady) BuildController();
            _ctl.BeginInitialConnect();
            BeginAttempt(true);
        }

        public void EnqueueOutbound(string payload)
        {
            _ctl.Enqueue(payload);
            byte[] bytes = Encoding.ASCII.GetBytes(payload + "\n");
            _sendQueue.Enqueue(bytes);
        }

        public int AckThrough(int seq)
        {
            return _ctl.Ack(seq);
        }

        private void OnControllerStateChanged(LinkState next)
        {
            if (_verboseLog) Debug.Log("[Reconnect] state -> " + next);
            if (StateChanged != null) StateChanged(next);
        }

        private void Update()
        {
            double now = Time.unscaledTimeAsDouble;
            float dt = (float)(now - _lastUnscaledTime);
            _lastUnscaledTime = now;
            if (dt < 0f) dt = 0f;
            if (dt > 0.25f) dt = 0.25f;   // 卡顿/断点保护

            DrainEvents();

            if (_ctl == null || _paused) return;
            if (_ctl.State != LinkState.Reconnecting) return;

            ClientClock += dt;

            if (_attemptInFlight)
            {
                // 连接在途：只推宽限期时钟，不重复排期
                _ctl.AdvanceOfflineClock(dt);
                return;
            }

            if (_ctl.TickSchedule(dt))
            {
                BeginAttempt(false);
            }
        }

        private void BeginAttempt(bool initial)
        {
            if (_attemptInFlight) return;
            _attemptInFlight = true;
            _initialInFlight = initial;
            AttemptsStarted++;
            LastAttemptFrame = Time.frameCount;

            string host = _host;
            int port = _port;
            int timeout = _connectTimeoutMs;

            ThreadPool.QueueUserWorkItem(delegate
            {
                Socket s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                bool ok = false;
                try
                {
                    IAsyncResult ar = s.BeginConnect(host, port, null, null);
                    if (ar.AsyncWaitHandle.WaitOne(timeout))
                    {
                        s.EndConnect(ar);
                        ok = true;
                    }
                }
                catch (Exception)
                {
                    ok = false;
                }

                if (!ok)
                {
                    try { s.Close(); } catch (Exception) { }
                    _events.Enqueue(new IoEvent { Kind = IoKind.ConnectFailed });
                    return;
                }

                s.NoDelay = true;
                _freshSocket = s;
                _events.Enqueue(new IoEvent { Kind = IoKind.Connected });
            });
        }

        private void DrainEvents()
        {
            IoEvent e;
            while (_events.TryDequeue(out e))
            {
                switch (e.Kind)
                {
                    case IoKind.Connected:
                        _attemptInFlight = false;
                        Socket s = _freshSocket;
                        _freshSocket = null;
                        if (_initialInFlight)
                        {
                            _initialInFlight = false;
                            _ctl.CompleteInitialConnect(true);
                        }
                        else
                        {
                            bool wasReconnecting = _ctl.State == LinkState.Reconnecting;
                            _ctl.NotifyAttemptResult(true);
                            if (wasReconnecting && _ctl.State == LinkState.Connected && Reconnected != null) Reconnected();
                        }
                        AttachSocket(s);
                        break;

                    case IoKind.ConnectFailed:
                        _attemptInFlight = false;
                        if (_initialInFlight)
                        {
                            _initialInFlight = false;
                            _ctl.CompleteInitialConnect(false);
                        }
                        else
                        {
                            _ctl.NotifyAttemptResult(false);
                        }
                        break;

                    case IoKind.Disconnected:
                        StopIo();
                        if (_ctl.State == LinkState.Connected || _ctl.State == LinkState.Connecting)
                        {
                            _ctl.OnDisconnected();
                        }
                        break;

                    case IoKind.Data:
                        _received.Add(e.Text);
                        break;
                }
            }
        }

        private void AttachSocket(Socket s)
        {
            if (s == null) return;
            StopIo();
            _socket = s;
            _ioRunning = true;
            _ioThread = new Thread(IoLoop);
            _ioThread.IsBackground = true;
            _ioThread.Name = "N02-ReconnectIO";
            _ioThread.Start();
        }

        private void IoLoop()
        {
            byte[] buf = new byte[4096];
            Socket s = _socket;
            while (_ioRunning && s != null)
            {
                try
                {
                    byte[] payload;
                    while (_sendQueue.TryDequeue(out payload))
                    {
                        s.Send(payload);
                    }

                    if (s.Poll(0, SelectMode.SelectRead))
                    {
                        int n = s.Receive(buf);
                        if (n == 0)
                        {
                            _events.Enqueue(new IoEvent { Kind = IoKind.Disconnected });
                            return;
                        }
                        string text = Encoding.ASCII.GetString(buf, 0, n).Trim();
                        if (text.Length > 0) _events.Enqueue(new IoEvent { Kind = IoKind.Data, Text = text });
                    }
                }
                catch (Exception)
                {
                    _events.Enqueue(new IoEvent { Kind = IoKind.Disconnected });
                    return;
                }

                Thread.Sleep(1);
            }
        }

        private void StopIo()
        {
            _ioRunning = false;
            Socket s = _socket;
            _socket = null;
            if (s != null)
            {
                try { s.Close(); } catch (Exception) { }
            }
            if (_ioThread != null && _ioThread.IsAlive && _ioThread != Thread.CurrentThread)
            {
                try { _ioThread.Join(200); } catch (Exception) { }
            }
            _ioThread = null;
        }

        /// <summary>切后台：系统会掐 socket，这里主动关干净并强制走重连。</summary>
        private void OnApplicationPause(bool paused)
        {
            _paused = paused;
            if (_verboseLog) Debug.Log("[Reconnect] OnApplicationPause(" + paused + ")");
            if (paused)
            {
                StopIo();
                if (_ctl != null && _ctl.State == LinkState.Connected) _ctl.OnDisconnected();
            }
            else
            {
                _lastUnscaledTime = Time.unscaledTimeAsDouble;
                if (_ctl != null) _ctl.ForceRetryNow();
            }
        }

        /// <summary>手机息屏/来电等，Unity 也会发 focus 事件，处理同上。</summary>
        private void OnApplicationFocus(bool focused)
        {
            if (focused && _paused)
            {
                _paused = false;
                _lastUnscaledTime = Time.unscaledTimeAsDouble;
                if (_ctl != null) _ctl.ForceRetryNow();
            }
        }

        private void OnDestroy()
        {
            StopIo();
            _ioRunning = false;
            if (_ctl != null) _ctl.StateChanged -= OnControllerStateChanged;
        }
    }
}
