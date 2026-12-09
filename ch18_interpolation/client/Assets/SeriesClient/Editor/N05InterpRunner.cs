using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SeriesClient.Interp;
using UnityEditor;
using UnityEngine;

namespace SeriesClient.Editor
{
    /// <summary>
    /// N05（缓冲插值）在 Unity 里的实测入口。
    /// 命令：Unity -batchmode -quit -nographics -projectPath client \
    ///        -executeMethod SeriesClient.Editor.N05InterpRunner.RunBatch -results test-results/unity-interpolation.txt
    /// 场景：一条 4 m/s 的匀速直线，分别按 5Hz / 10Hz 推快照，比较"直接跳变"与"缓冲插值"的帧间位移方差。
    /// </summary>
    public static class N05InterpRunner
    {
        private const float Dt = 1f / 60f;
        private const float Duration = 2f;
        private const float Speed = 4f;
        private const int Passes = 3;

        private static readonly List<string> Lines = new List<string>();
        private static int _pass;
        private static int _fail;

        public static void RunBatch()
        {
            Lines.Clear();
            _pass = 0;
            _fail = 0;
            Lines.Add("=== N05 缓冲插值（Unity 客户端实测）===");

            int frames = (int)(Duration / Dt);
            for (int rateIndex = 0; rateIndex < 2; rateIndex++)
            {
                float hz = rateIndex == 0 ? 5f : 10f;
                float interval = 1f / hz;
                SnapshotBuffer buf = new SnapshotBuffer(interval, 64);
                List<float> direct = new List<float>(frames);
                List<float> smooth = new List<float>(frames);

                int snapCount = (int)(Duration * hz) + 2;
                for (int i = 0; i <= snapCount; i++)
                    buf.Push(i * interval, i * interval * Speed);

                float lastSnap = 0f;
                for (int f = 0; f < frames; f++)
                {
                    float t = f * Dt;
                    while ((lastSnap + interval) <= t) lastSnap += interval;
                    direct.Add(lastSnap * Speed);
                    smooth.Add(buf.Sample(t));
                }

                float vDirect = MotionStats.FrameDeltaVariance(direct);
                float vSmooth = MotionStats.FrameDeltaVariance(smooth);
                double sampleUs = MeasureSampleCost(buf, frames);

                Lines.Add(string.Format("[{0:F0}Hz 同步] 直接跳变方差 {1:F6} / 缓冲插值方差 {2:F6} / 平滑提升 {3:F1}x / 采样 {4:F2} us/帧",
                    hz, vDirect, vSmooth, vDirect / Math.Max(vSmooth, 1e-9f), sampleUs));
                if (rateIndex == 0)
                    Check("N05 插值平滑", vSmooth < vDirect);
            }

            Lines.Add("说明: 方差为帧间位移方差，越小越平滑；插值代价是一个同步周期的延迟。");

            string text = string.Join("\n", Lines.ToArray()) + "\n";
            string outPath = ResolveOutPath();
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            File.WriteAllText(outPath, text, new UTF8Encoding(false));
            Debug.Log("[N05InterpRunner]\n" + text);

            if (_fail > 0)
                throw new Exception(string.Format("N05 实测失败 {0} 项，详见 {1}", _fail, outPath));
        }

        /// <summary>
        /// 采样一次的成本：20 遍取最好再除以帧数。单遍计时在这台机器上会随后台负载差两三倍。
        /// </summary>
        private static double MeasureSampleCost(SnapshotBuffer buf, int frames)
        {
            double bestMs = double.MaxValue;
            for (int p = 0; p < Passes; p++)
            {
                float acc = 0f;
                for (int f = 0; f < frames; f++) acc += buf.Sample(f * Dt);   // 预热 + 防优化掉
                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                for (int rep = 0; rep < 20; rep++)
                    for (int f = 0; f < frames; f++) acc += buf.Sample(f * Dt);
                sw.Stop();
                double ms = sw.Elapsed.TotalMilliseconds;
                if (ms < bestMs) bestMs = ms;
                if (acc == float.MinValue) Debug.Log("");                     // 让编译器保留 acc
            }
            return bestMs * 1000.0 / (20 * frames);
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

            return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "test-results", "unity-interpolation.txt"));
        }
    }
}