using System;
using System.Collections.Generic;
using System.Reflection;
using Google.Protobuf;

#if !ENABLE_IL2CPP
using System.Linq.Expressions;
#endif

namespace UnityNetFramework
{
    /// <summary>
    /// 声明式消息路由：方法贴 [MessageRoute(协议号)] 即可被自动发现。
    /// MainThread = true 时回调自动切到 Unity 主线程。
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class MessageRouteAttribute : Attribute
    {
        public ushort MsgId { get; private set; }
        public bool MainThread { get; private set; }

        public MessageRouteAttribute(ushort msgId) : this(msgId, true) { }

        public MessageRouteAttribute(ushort msgId, bool mainThread)
        {
            MsgId = msgId;
            MainThread = mainThread;
        }
    }

    /// <summary>
    /// 动态注入路由器：启动时反射扫描一次，之后按协议号 O(1) 派发。
    /// Editor/Standalone 用表达式树编译强类型委托（零装箱）；
    /// IL2CPP（iOS/Android/小游戏）无 JIT，自动降级为 MethodInfo.Invoke，保证 AOT 可发布。
    /// </summary>
    public sealed class MessageRouter
    {
        public static readonly MessageRouter Instance = new MessageRouter();

        private readonly Dictionary<ushort, List<RouteEntry>> _routes =
            new Dictionary<ushort, List<RouteEntry>>();

        private MessageRouter() { }

        /// <summary>扫描对象的所有 [MessageRoute] 方法并注册</summary>
        public int Register(object target)
        {
            if (target == null) return 0;
            Type type = target.GetType();
            int added = 0;
            MethodInfo[] methods = type.GetMethods(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo method = methods[i];
                MessageRouteAttribute attr =
                    (MessageRouteAttribute)Attribute.GetCustomAttribute(method, typeof(MessageRouteAttribute));
                if (attr == null) continue;

                ParameterInfo[] ps = method.GetParameters();
                if (ps.Length != 1 || !typeof(IMessage).IsAssignableFrom(ps[0].ParameterType))
                    throw new InvalidOperationException(
                        string.Format("{0}.{1} 必须只有 1 个 IMessage 参数", type.Name, method.Name));

                List<RouteEntry> list;
                if (!_routes.TryGetValue(attr.MsgId, out list))
                    _routes[attr.MsgId] = list = new List<RouteEntry>();

                list.Add(new RouteEntry {
                    Target = target,
                    MsgType = ps[0].ParameterType,
                    Invoker = BuildInvoker(method, ps[0].ParameterType),
                    MainThread = attr.MainThread,
                });
                added++;
            }
            return added;
        }

        /// <summary>按协议号派发，返回实际执行的处理器数量</summary>
        public int Dispatch(ushort msgId, IMessage msg)
        {
            List<RouteEntry> list;
            if (!_routes.TryGetValue(msgId, out list)) return 0;

            for (int i = 0; i < list.Count; i++)
            {
                RouteEntry entry = list[i];
                if (entry.MainThread)
                {
                    RouteEntry captured = entry;
                    IMessage capturedMsg = msg;
                    MainThreadDispatcher.Instance.Enqueue(delegate {
                        captured.Invoker(captured.Target, capturedMsg);
                    });
                }
                else
                {
                    entry.Invoker(entry.Target, msg);
                }
            }
            return list.Count;
        }

        public int RouteCount
        {
            get
            {
                int n = 0;
                foreach (KeyValuePair<ushort, List<RouteEntry>> kv in _routes) n += kv.Value.Count;
                return n;
            }
        }

        private static Action<object, IMessage> BuildInvoker(MethodInfo method, Type msgType)
        {
#if ENABLE_IL2CPP
            // AOT 平台不能动态编译表达式树，退化为反射调用（一次性开销，稳态无分配差异）
            return delegate(object target, IMessage message) {
                object[] args = new object[1];
                args[0] = message;
                method.Invoke(target, args);
            };
#else
            ParameterExpression t = Expression.Parameter(typeof(object), "t");
            ParameterExpression m = Expression.Parameter(typeof(IMessage), "m");
            MethodCallExpression call = Expression.Call(
                Expression.Convert(t, method.DeclaringType),
                method,
                Expression.Convert(m, msgType));
            return Expression.Lambda<Action<object, IMessage>>(call, t, m).Compile();
#endif
        }

        private sealed class RouteEntry
        {
            public object Target;
            public Type MsgType;
            public Action<object, IMessage> Invoker;
            public bool MainThread;
        }
    }
}
