using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SeriesClient.Render;
using UnityEditor;
using UnityEngine;

namespace SeriesClient.Editor
{
    /// <summary>
    /// N08（实例矩阵准备）在 Unity 里的实测入口，只测 CPU 侧。
    /// 命令：Unity -batchmode -quit -nographics -projectPath client \
    ///        -executeMethod SeriesClient.Editor.N08RenderRunner.RunBatch -results test-results/unity-render.txt
    /// 对照：每帧 new Matrix4x4[] vs 预分配一组数组原地写。
    /// </summary>
    public static class N08RenderRunner
    {
        private const int Entities = 1000;
        private const int Frames = 300;
        private const int Passes = 3;

        private static readonly List<string> Lines = new List<string>();
        private static int _pass;
        private static int _fail;

        public static void RunBatch()
        {
            Lines.Clear();
            _pass = 0;
            _fail = 0;
            Lines.Add("=== N08 实例矩阵准备（Unity 客户端实测，CPU 侧）===");

            Vector3[] pos = new Vector3[Entities];
            for (int i = 0; i < Entities; i++) pos[i] = new Vector3(i, 1, 0);

            double classMs = double.MaxValue, structMs = double.MaxValue;
            long classBytes = 0, structBytes = 0;
            int classCount = 0, structCount = 0;

            // 分配量是这条用例的重点，取第一遍的实测值；耗时取三遍里最好的一遍
            for (int p = 0; p < Passes; p++)
            {
                double ms;
                int count;
                long bytes = InstancePrep.RunClassPath(pos, Frames, out ms, out count);
                if (p == 0) { classBytes = bytes; classCount = count; }
                if (ms < classMs) classMs = ms;

                bytes = InstancePrep.RunStructPath(pos, Frames, out ms, out count);
                if (p == 0) { structBytes = bytes; structCount = count; }
                if (ms < structMs) structMs = ms;
            }

            Lines.Add(string.Format("1000 实体 × {0} 帧：", Frames));
            Lines.Add(string.Format("  class 每帧 new Matrix4x4[]: 分配 {0:F1} KB，耗时 {1:F1} ms，矩阵 {2}", classBytes / 1024f, classMs, classCount));
            Lines.Add(string.Format("  struct 预分配原地写:       分配 {0:F1} KB，耗时 {1:F1} ms，矩阵 {2}", structBytes / 1024f, structMs, structCount));
            Lines.Add("说明: 只测 CPU 侧矩阵准备；DrawCall 是管线推导，不是 GPU 实测，本环境不出 FPS。");
            Lines.Add(string.Format("  （耗时跑 {0} 遍取最好：这台机器后台常有别的程序，单遍会差两三倍；分配量是托管堆前后差，取第一遍）", Passes));

            Check("N08 实例矩阵准备", structBytes < classBytes / 10 && structMs <= classMs);

            string text = string.Join("\n", Lines.ToArray()) + "\n";
            string outPath = ResolveOutPath();
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            File.WriteAllText(outPath, text, new UTF8Encoding(false));
            Debug.Log("[N08RenderRunner]\n" + text);

            if (_fail > 0)
                throw new Exception(string.Format("N08 实测失败 {0} 项，详见 {1}", _fail, outPath));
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

            return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "test-results", "unity-render.txt"));
        }
    }
}