using GameProto;
using UnityEngine;

namespace UnityNetFramework.Demo
{
    /// <summary>
    /// 最小可运行示例：挂到任意 GameObject 上，点 Play 即可连 skynet 服务端。
    /// 业务层只写 [MessageRoute] 方法，不写 if-else 派发，也不手动切线程。
    /// </summary>
    public sealed class NetDemo : MonoBehaviour
    {
        [SerializeField] private string host = "127.0.0.1";
        [SerializeField] private int tcpPort = 9000;
        [SerializeField] private int wsPort = 9001;
        [SerializeField] private TransportType transport = TransportType.Tcp;

        private void Start()
        {
            // 协议号 → 消息类型注册（可由 Editor 工具自动生成，见 ProtoRegistrationGenerator）
            MessageRegistry.Register<LoginResp>(1002);
            MessageRegistry.Register<EchoResp>(1004);

            // 动态注入：把当前对象里所有 [MessageRoute] 方法注册进路由器
            NetManager.Instance.RegisterRoutes(this);

            NetManager.Instance.Configure(transport, host,
                transport == TransportType.Tcp ? tcpPort : wsPort);
            NetManager.Instance.Connect();

            NetManager.Instance.Send(1001, new LoginReq { Account = "unity_hero", Password = "secret" });
        }

        private void Update()
        {
            NetManager.Instance.PumpOrUpdate();
        }

        private void OnDestroy()
        {
            NetManager.Instance.Close();
        }

        // 默认 MainThread = true，回调自动在主线程执行，可直接操作 Unity 对象
        [MessageRoute(1002)]
        private void OnLoginResp(LoginResp resp)
        {
            Debug.Log(string.Format("[NetDemo] 登录结果={0} 昵称={1} 等级={2}",
                resp.Result, resp.Player != null ? resp.Player.NickName : "-",
                resp.Player != null ? resp.Player.Level : 0));
        }

        [MessageRoute(1004)]
        private void OnEchoResp(EchoResp resp)
        {
            Debug.Log(string.Format("[NetDemo] Echo seq={0} text={1}", resp.Seq, resp.Text));
        }
    }
}
