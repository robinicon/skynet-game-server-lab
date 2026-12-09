using System.Collections.Generic;
using UnityEngine;

namespace SeriesClient.Render
{
    /// <summary>
    /// 实例矩阵准备：网络实体 → 每帧实例矩阵数组。
    /// 对照组每帧 new 一个 Matrix4x4[]，老手写法预分配一组数组原地复用。
    /// 注意：这里只测 CPU 侧矩阵准备，不测 GPU、不产出 FPS/DrawCall 数字。
    /// </summary>
    public static class InstancePrep
    {
        public static long RunClassPath(Vector3[] positions, int frames, out double ms, out int matrixCount)
        {
            List<Matrix4x4[]> keepAlive = new List<Matrix4x4[]>(frames);
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();

            System.GC.Collect();
            System.GC.WaitForPendingFinalizers();
            System.GC.Collect();
            long before = System.GC.GetTotalMemory(false);

            for (int f = 0; f < frames; f++)
            {
                Matrix4x4[] mats = new Matrix4x4[positions.Length];
                for (int i = 0; i < positions.Length; i++)
                    mats[i] = Matrix4x4.TRS(positions[i], Quaternion.identity, Vector3.one);
                keepAlive.Add(mats); // 保留引用，避免被 GC 回收导致分配量测不到
            }

            long after = System.GC.GetTotalMemory(false);
            sw.Stop();
            ms = sw.Elapsed.TotalMilliseconds;
            matrixCount = keepAlive.Count * positions.Length;
            long allocated = after > before ? after - before : 0;
            keepAlive.Clear();
            return allocated;
        }

        public static long RunStructPath(Vector3[] positions, int frames, out double ms, out int matrixCount)
        {
            Matrix4x4[] mats = new Matrix4x4[positions.Length];
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();

            System.GC.Collect();
            System.GC.WaitForPendingFinalizers();
            System.GC.Collect();
            long before = System.GC.GetTotalMemory(false);

            for (int f = 0; f < frames; f++)
            {
                for (int i = 0; i < positions.Length; i++)
                    mats[i] = Matrix4x4.TRS(positions[i], Quaternion.identity, Vector3.one);
                // 真实工程这里交给 Graphics.DrawMeshInstanced；测试不触发 GPU
            }

            long after = System.GC.GetTotalMemory(false);
            sw.Stop();
            ms = sw.Elapsed.TotalMilliseconds;
            matrixCount = frames * positions.Length;
            long allocated = after > before ? after - before : 0;
            return allocated;
        }
    }
}
