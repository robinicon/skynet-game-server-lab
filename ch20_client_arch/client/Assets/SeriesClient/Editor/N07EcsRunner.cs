using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SeriesClient.Ecs;
using SeriesClient.Gc;
using UnityEditor;
using UnityEngine;

namespace SeriesClient.Editor
{
    /// <summary>
    /// N07（客户端 ECS）在 Unity 里的实测入口。
    /// 命令：Unity -batchmode -quit -nographics -projectPath client \
    ///        -executeMethod SeriesClient.Editor.N07EcsRunner.RunBatch -results test-results/unity-ecs.txt
    /// 对照：同一套"移动 + 回血"逻辑，SoA 数组布局 vs 每实体一个 class。
    /// </summary>
    public static class N07EcsRunner
    {
        private const int Entities = 1000;
        private const int Ticks = 1000;
        private const int ScanTicks = 200;
        private const int Passes = 3;

        private static readonly List<string> Lines = new List<string>();
        private static int _pass;
        private static int _fail;

        public static void RunBatch()
        {
            Lines.Clear();
            _pass = 0;
            _fail = 0;
            Lines.Add("=== N07 客户端 ECS（Unity 客户端实测）===");

            double soaMs = MeasureSoa(Entities, Ticks, false);
            double ooMs = MeasureOo(Entities, Ticks, false);

            Lines.Add("1000 实体 × 1000 tick（移动 + 回血）：");
            Lines.Add(string.Format("  SoA 数组: {0:F2} ms，每实体每 tick {1:F1} ns", soaMs, soaMs * 1e6 / (Entities * Ticks)));
            Lines.Add(string.Format("  OO class: {0:F2} ms，每实体每 tick {1:F1} ns", ooMs, ooMs * 1e6 / (Entities * Ticks)));
            Lines.Add(string.Format("  速度比: {0:F2}x（{1}）", ooMs / soaMs, soaMs < ooMs ? "SoA 更快" : "OO 更快"));

            Lines.Add("");
            Lines.Add("规模扫描（200 tick，观察每实体每 tick 成本）：");
            int[] sizes = new int[] { 1000, 10000, 50000 };
            for (int s = 0; s < sizes.Length; s++)
            {
                int n = sizes[s];
                double sms = MeasureSoa(n, ScanTicks, true);
                double oms = MeasureOo(n, ScanTicks, true);
                Lines.Add(string.Format("  {0,6} 实体: SoA {1:F2} ms ({2:F1} ns/实体tick) / OO {3:F2} ms ({4:F1} ns) / {5:F2}x",
                    n, sms, sms * 1e6 / (n * ScanTicks), oms, oms * 1e6 / (n * ScanTicks), oms / sms));
            }

            long soaBytes = GcMeter.MeasureRetained(delegate
            {
                SoaWorld w = new SoaWorld(10000);
                for (int i = 0; i < 10000; i++) w.Create(0, 0, 0, 0, 0, 0, 100f);
            }, 1);
            long ooBytes = GcMeter.MeasureRetained(delegate
            {
                OoWorld w = new OoWorld();
                for (int i = 0; i < 10000; i++) w.Create(0, 0, 0, 0, 0, 0, 100f);
            }, 1);
            Lines.Add(string.Format("内存（10000 实体）: SoA {0:F1} KB / OO {1:F1} KB", soaBytes / 1024f, ooBytes / 1024f));
            Lines.Add("说明: Mono 下小规模 SoA 未必更快（边界检查 + 多数组寻址），收益主要在内存与扩展性；规模扫描给出真实交叉点。");
            Lines.Add(string.Format("  （世界建一次，计时区重复多遍摊薄调度抖动、跑 {0} 遍取最好：这台机器后台常有别的程序，单遍会差两三倍）", Passes));

            Check("N07 客户端 ECS", soaBytes < ooBytes);

            string text = string.Join("\n", Lines.ToArray()) + "\n";
            string outPath = ResolveOutPath();
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            File.WriteAllText(outPath, text, new UTF8Encoding(false));
            Debug.Log("[N07EcsRunner]\n" + text);

            if (_fail > 0)
                throw new Exception(string.Format("N07 实测失败 {0} 项，详见 {1}", _fail, outPath));
        }

        private static SoaWorld BuildSoa(int n, bool spread)
        {
            System.Random rng = new System.Random(77);
            SoaWorld w = new SoaWorld(n);
            for (int i = 0; i < n; i++)
            {
                float x = spread ? rng.Next(0, 1000) : i;
                float vx = spread && (i % 3 != 0) ? 0.5f : 1f;
                w.Create(x, 0, 0, vx, 0, 0, 100f);
            }
            return w;
        }

        private static OoWorld BuildOo(int n, bool spread)
        {
            System.Random rng = new System.Random(77);
            OoWorld w = new OoWorld();
            for (int i = 0; i < n; i++)
            {
                float x = spread ? rng.Next(0, 1000) : i;
                float vx = spread && (i % 3 != 0) ? 0.5f : 1f;
                w.Create(x, 0, 0, vx, 0, 0, 100f);
            }
            return w;
        }

        /// <summary>
        /// 世界只建一次，预热后在同一份数据上跑 Passes 遍取最好；每遍把 ticks 重复 reps 次再平均，
        /// 让单次计时落在几十毫秒量级——1000 实体 200 tick 只有 3 ms，完全被系统调度埋掉。
        /// 每遍重建世界会让 5 万实体那次在计时区触发 GC，OO 的耗时会虚高，所以不重建。
        /// </summary>
        private static double MeasureSoa(int n, int ticks, bool spread)
        {
            SoaWorld w = BuildSoa(n, spread);
            return Measure(delegate (int t) { w.Tick(0.016f); }, n, ticks);
        }

        private static double MeasureOo(int n, int ticks, bool spread)
        {
            OoWorld w = BuildOo(n, spread);
            return Measure(delegate (int t) { w.Tick(0.016f); }, n, ticks);
        }

        private static double Measure(Action<int> tick, int n, int ticks)
        {
            int reps = n <= 1000 ? 10 : (n <= 10000 ? 3 : 1);
            for (int i = 0; i < 20; i++) tick(i);
            double best = double.MaxValue;
            for (int p = 0; p < Passes; p++)
            {
                System.GC.Collect();
                System.GC.WaitForPendingFinalizers();
                System.GC.Collect();
                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                for (int r = 0; r < reps; r++)
                    for (int t = 0; t < ticks; t++) tick(t);
                sw.Stop();
                double ms = sw.Elapsed.TotalMilliseconds / reps;
                if (ms < best) best = ms;
            }
            return best;
        }

        private static void Check(string name, bool ok)
        {
            if (ok) { _pass++; Lines.Add("[PASS] " + name); }
            else { _fail++; Lines.Add("[FAIL] " + name); }
        }

        private static string ResolveOutPath()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "-results") return args[i + 1];

            return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "test-results", "unity-ecs.txt"));
        }
    }
}