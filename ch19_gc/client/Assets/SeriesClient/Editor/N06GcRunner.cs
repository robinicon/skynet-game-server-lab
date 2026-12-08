using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using SeriesClient.Gc;

namespace SeriesClient.Editor
{
    /// <summary>
    /// N06 的 Editor 内批处理入口（`make unity-gc` 走这里，不用先打 player）：
    ///
    ///   Unity.exe -batchmode -quit -nographics -projectPath ch19_gc/client \
    ///     -executeMethod SeriesClient.Editor.N06GcRunner.RunBatch \
    ///     -logFile ..\test-results\unity-gc.log -results ..\test-results\unity-gc.txt
    ///
    /// 退出码 0 = 两项判据全过，方便脚本判断。
    /// </summary>
    public static class N06GcRunner
    {
        [MenuItem("SeriesClient/Run N06 GC Test")]
        public static void RunBatch()
        {
            int code = 1;
            try
            {
                string outPath = ResolveOutPath();
                List<string> lines = new List<string>();
                lines.Add("=== N06 高频收发 GC（Unity Editor 实测）===");
                lines.Add("参数：组包 " + N06GcCase.PackCount + " 次（1003 EchoReq）、路由派发 " + N06GcCase.RouteCount + " 条");

                N06GcCase.Result r = N06GcCase.Run();
                foreach (string line in N06GcCase.Lines(r)) lines.Add(line);

                int pass = 0, fail = 0;
                bool t1 = N06GcCase.PackOptimized(r);
                bool t2 = N06GcCase.RouteCostVisible(r);
                if (t1) pass++; else fail++;
                if (t2) pass++; else fail++;

                lines.Add((t1 ? "[PASS] " : "[FAIL] ") + "T1 数组池组包分配低于朴素 new（省 ≥20%）  " +
                          string.Format("pooled={0:F1} KB / naive={1:F1} KB / 省 {2:F1}%",
                              r.PooledBytes / 1024f, r.NaiveBytes / 1024f, N06GcCase.SavePercent(r)));
                lines.Add((t2 ? "[PASS] " : "[FAIL] ") + "T2 主线程派发有额外分配、后台派发无（闭包入队成本可见）  " +
                          string.Format("main={0:F1} KB / background={1:F1} KB（{2:F0} B/条）",
                              r.MainThreadBytes / 1024f, r.BackgroundBytes / 1024f, N06GcCase.BackgroundBytesPerMsg(r)));

                lines.Add(string.Empty);
                lines.Add(string.Format("汇总: {0} PASS / {1} FAIL（Unity {2}）", pass, fail, Application.unityVersion));

                Write(outPath, lines);
                code = fail == 0 ? 0 : 2;
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                code = 1;
            }

            EditorApplication.Exit(code);
        }

        private static string ResolveOutPath()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "-results") return args[i + 1];
            }
            return Path.Combine("test-results", "unity-gc.txt");
        }

        private static void Write(string path, List<string> lines)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, string.Join("\n", lines.ToArray()) + "\n", new UTF8Encoding(false));
            Debug.Log("[N06] 结果写入 " + Path.GetFullPath(path));
            foreach (string line in lines) Debug.Log("[N06] " + line);
        }
    }
}