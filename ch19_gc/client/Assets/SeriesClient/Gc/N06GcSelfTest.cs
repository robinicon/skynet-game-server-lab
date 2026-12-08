using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace SeriesClient.Gc
{
    /// <summary>
    /// N06 的 Unity 侧实测入口：打包 player 后跑一次，把 GC 数字写进 test-results。
    ///
    ///   Build/N06Gc/N06Gc.exe -batchmode -nographics -logFile run-n06.log -results ..\test-results\unity-gc-player.txt
    ///
    /// 退出码 0 = 两项判据全过。Editor 内同一条用例走 SeriesClient.Gc.Editor.N06GcRunner。
    /// </summary>
    public sealed class N06GcSelfTest : MonoBehaviour
    {
        private readonly List<string> _lines = new List<string>();
        private int _pass;
        private int _fail;
        private string _outPath;
        private bool _finished;

        private void Awake()
        {
            _outPath = ResolveOutPath();
        }

        private static string ResolveOutPath()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "-results") return args[i + 1];
            }
            return Path.Combine(Application.persistentDataPath, "n06-gc-player.txt");
        }

        private void Check(string name, bool ok, string detail)
        {
            if (ok) _pass++; else _fail++;
            string line = (ok ? "[PASS] " : "[FAIL] ") + name + (string.IsNullOrEmpty(detail) ? "" : "  " + detail);
            _lines.Add(line);
            Debug.Log("[N06] " + line);
        }

        private IEnumerator Start()
        {
            _lines.Add("=== N06 高频收发 GC · Unity player 实测（" + Application.unityVersion + " / " + Application.platform + "）===");
            _lines.Add("参数：组包 " + N06GcCase.PackCount + " 次（1003 EchoReq）、路由派发 " + N06GcCase.RouteCount + " 条");

            // 让引擎把首帧渲染与初始化走完，别把启动开销算进来
            yield return null;

            N06GcCase.Result r = N06GcCase.Run();
            foreach (string line in N06GcCase.Lines(r)) _lines.Add(line);

            Check("T1 数组池组包分配低于朴素 new（省 ≥20%）", N06GcCase.PackOptimized(r),
                string.Format("pooled={0:F1} KB / naive={1:F1} KB / 省 {2:F1}%",
                    r.PooledBytes / 1024f, r.NaiveBytes / 1024f, N06GcCase.SavePercent(r)));

            Check("T2 主线程派发有额外分配、后台派发无（闭包入队成本可见）", N06GcCase.RouteCostVisible(r),
                string.Format("main={0:F1} KB / background={1:F1} KB（{2:F0} B/条）",
                    r.MainThreadBytes / 1024f, r.BackgroundBytes / 1024f, N06GcCase.BackgroundBytesPerMsg(r)));

            Finish();
        }

        private void Finish()
        {
            if (_finished) return;
            _finished = true;

            _lines.Add(string.Empty);
            _lines.Add(string.Format("汇总: {0} PASS / {1} FAIL（Unity {2} / {3}）", _pass, _fail, Application.unityVersion, Application.platform));
            _lines.Add("说明：本文件是 player 内实测；Editor 内同一用例见 ch19_gc/test-results/unity-gc.txt，两份共用同一份 N06GcCase.cs");

            try
            {
                string dir = Path.GetDirectoryName(_outPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(_outPath, string.Join("\n", _lines.ToArray()) + "\n", new UTF8Encoding(false));
                Debug.Log("[N06] 结果写入 " + _outPath);
            }
            catch (Exception ex)
            {
                Debug.LogError("[N06] 写结果失败: " + ex);
            }

            Application.Quit(_fail == 0 ? 0 : 1);
        }
    }
}