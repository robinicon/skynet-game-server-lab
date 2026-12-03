using System;
using System.Collections.Generic;

namespace UnityNetFramework
{
    /// <summary>
    /// 网络线程 → Unity 主线程的单队列派发器。
    /// 业务回调里要碰 GameObject / UI，必须走这里，否则 Unity 会报跨线程错误。
    /// </summary>
    public sealed class MainThreadDispatcher
    {
        public static readonly MainThreadDispatcher Instance = new MainThreadDispatcher();

        private readonly Queue<Action> _queue = new Queue<Action>();
        private readonly object _lock = new object();

        private MainThreadDispatcher() { }

        public void Enqueue(Action action)
        {
            if (action == null) return;
            lock (_lock) _queue.Enqueue(action);
        }

        /// <summary>由 MonoBehaviour.Update 每帧调用；Editor 测试中可手动调用</summary>
        public int Pump()
        {
            Action[] batch;
            lock (_lock)
            {
                if (_queue.Count == 0) return 0;
                batch = _queue.ToArray();
                _queue.Clear();
            }
            for (int i = 0; i < batch.Length; i++) batch[i]();
            return batch.Length;
        }

        public int PendingCount
        {
            get { lock (_lock) { return _queue.Count; } }
        }
    }
}
