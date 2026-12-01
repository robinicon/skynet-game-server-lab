using System;
using System.Collections.Generic;
using System.Linq;

namespace P02Platform
{
    // 三端资源分发的确定性模型
    // 说明：资源体积/包数为合成数据（与 p01 同一张地图）；带宽、RTT、每请求开销为假设参数，
    //       输出里凡来自假设的都标 [假设]，凡由公式算出的标 [计算]。没有真机实测数据。
    internal static class Program
    {
        const int Levels = 6;
        const int UniquePerLevel = 60;
        const int Shared = 20;
        const double TotalMB = 247.0;
        const double SharedMB = 19.8;

        // [假设] 网络参数：4G 中位体验，用于估算而不是宣称实测
        const double BandwidthMBps = 1.0;   // 8 Mbps ≈ 1 MB/s
        const double RttSec = 0.08;
        const double PerRequestOverheadSec = 0.10; // 建连/TLS/头/缓存查找的固定成本

        // 官方限额（2026-11 核对的数字，来源写在文章"参考"里）
        const double IosCellularMB = 200;
        const double AndroidBaseMB = 500;
        const double MiniMainMB = 4;
        const double MiniTotalMB = 30;
        const double MiniWasmCompressedMB = 6;   // 官方文档：wasm 30MB 量级，压缩后 6MB 量级

        static void Main()
        {
            double perLevelMB = (TotalMB - SharedMB) / Levels;

            Console.WriteLine("合成资源：6 关 × 60 个独有资源 + 20 个跨关共享资源");
            Console.WriteLine($"总量 {TotalMB:F1} MB，其中共享 {SharedMB:F1} MB，单关独有 {perLevelMB:F2} MB");
            Console.WriteLine();

            Console.WriteLine("一、拿 247MB 去撞三条首包红线");
            Console.WriteLine($"{"平台",-14}{"首包预算(MB)",14}{"能内置几关",10}{"内置体积(MB)",14}{"必须远程",12}");
            ReportBudget("iOS 蜂窝", IosCellularMB, perLevelMB);
            ReportBudget("Android base", AndroidBaseMB, perLevelMB);
            ReportBudget("小游戏主包", MiniMainMB, perLevelMB);
            Console.WriteLine();

            Console.WriteLine("二、小游戏：主包 4MB，但 wasm 压缩后就有 6MB");
            Console.WriteLine($"  主包预算 {MiniMainMB:F0} MB - wasm {MiniWasmCompressedMB:F0} MB = {MiniMainMB - MiniWasmCompressedMB:F1} MB");
            Console.WriteLine($"  结论：资源预算为负，必须先按官方工具拆 wasm，才谈得上放资源；AB 必须全部走 CDN。");
            Console.WriteLine();

            Console.WriteLine("三、请求数：同样 37.87MB 的一关，拆成几包才不卡");
            Console.WriteLine($"{"包数",6}{"单包(MB)",10}{"请求数",8}{"串行(s)",10}{"并行4(s)",10}");
            foreach (var n in new[] { 60, 16, 8, 4 }) ReportRequests(n, perLevelMB);
            Console.WriteLine();

            Console.WriteLine("四、同一张 2048×2048 贴图，三种格式的显存");
            Console.WriteLine($"{"格式",-16}{"bpp",6}{"单张(MB)",10}{"40 张(MB)",12}{"备注",12}");
            ReportTexture("RGBA32", 32, 40);
            ReportTexture("ASTC 4×4", 8, 40);
            ReportTexture("ETC2 RGB", 4, 40);
            ReportTexture("ETC2 RGBA", 8, 40);
            Console.WriteLine();

            Console.WriteLine("五、iOS：首包 4 关 vs 全内置，按 8Mbps 估算");
            double firstPkg = SharedMB + 4 * perLevelMB;
            double allIn = TotalMB;
            Console.WriteLine($"  首包 {firstPkg:F1} MB → 下载 {firstPkg / BandwidthMBps:F0} s（8Mbps）");
            Console.WriteLine($"  全内置 {allIn:F1} MB → 下载 {allIn / BandwidthMBps:F0} s");
            Console.WriteLine($"  差 {(allIn - firstPkg) / BandwidthMBps:F0} s，这就是首包压到 200MB 以内的收益；");
            Console.WriteLine("  代价是剩下 2 关要等玩家点到时才下（Background Assets 的 on-demand 档）。");
            Console.WriteLine();

            Console.WriteLine("结论：");
            Console.WriteLine("  - 三条红线差了 50 倍（200MB / 500MB / 4MB），同一套分包策略不可能同时最优。");
            Console.WriteLine("  - 小游戏不是包更小的问题，是 wasm 就把预算吃穿，资源只能全远程。");
            Console.WriteLine("  - 请求数在带宽之外还有固定成本 [假设 100ms/请求]，小包碎到 60 个时，固定成本占大头。");
        }

        static void ReportBudget(string name, double budget, double perLevel)
        {
            double usable = budget - SharedMB;
            int fit = usable <= 0 ? 0 : (int)Math.Floor(usable / perLevel);
            fit = Math.Clamp(fit, 0, Levels);
            double builtIn = usable <= 0 ? 0 : SharedMB + fit * perLevel;
            int remote = Levels - fit;
            string remoteText = remote == 0 ? "0 关" : $"{remote} 关";
            Console.WriteLine($"{name,-14}{budget,14:F0}{fit,10}{builtIn,14:F1}{remoteText,12}");
        }

        static void ReportRequests(int bundles, double levelMB)
        {
            double perBundle = levelMB / bundles;
            double serial = bundles * (RttSec + PerRequestOverheadSec + perBundle / BandwidthMBps);
            // 并行 4：每批 4 个请求，传输时间按"批内总字节/带宽"算
            int batches = (int)Math.Ceiling(bundles / 4.0);
            double parallel = batches * (RttSec + PerRequestOverheadSec + 4 * perBundle / BandwidthMBps);
            Console.WriteLine($"{bundles,6}{perBundle,10:F2}{bundles,8}{serial,10:F1}{parallel,10:F1}");
        }

        static void ReportTexture(string fmt, int bitsPerPixel, int count)
        {
            double px = 2048.0 * 2048.0;
            double oneMB = px * bitsPerPixel / 8.0 / 1024 / 1024;
            string note = bitsPerPixel >= 32 ? "无压缩，最贵" : (bitsPerPixel <= 4 ? "有损，最省" : "块压缩，8bpp");
            Console.WriteLine($"{fmt,-16}{bitsPerPixel,6}{oneMB,10:F1}{oneMB * count,12:F0}{note,12}");
        }
    }
}
