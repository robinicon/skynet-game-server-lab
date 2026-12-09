using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SeriesClient.Ai;
using SeriesClient.AutoPlay;
using SeriesClient.Gc;
using UnityEditor;
using UnityEngine;

namespace SeriesClient.Editor
{
    /// <summary>
    /// N09（怪物行为与自动挂机）在 Unity 里的实测入口。
    /// 命令：Unity -batchmode -quit -nographics -projectPath client \
    ///        -executeMethod SeriesClient.Editor.N09AiRunner.RunBatch -results test-results/unity-ai.txt
    /// 所有数字来自真实运行：1000 怪 × 1000 tick 的 FSM / 行为树对比，以及自动挂机控制器的一整套场景。
    /// </summary>
    public static class N09AiRunner
    {
        private const int Mobs = 1000;
        private const int Ticks = 1000;
        private const float Dt = 1f / 60f;

        private static readonly List<string> Lines = new List<string>();
        private static int _pass;
        private static int _fail;

        public static void RunBatch()
        {
            Lines.Clear();
            _pass = 0;
            _fail = 0;

            Lines.Add("=== N09 怪物行为与自动挂机（Unity 客户端实测）===");
            BenchMobTick();
            BenchAutoPlay();

            string text = string.Join("\n", Lines.ToArray()) + "\n";
            string outPath = ResolveOutPath();
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            File.WriteAllText(outPath, text, new UTF8Encoding(false));
            Debug.Log("[N09AiRunner]\n" + text);

            if (_fail > 0)
                throw new Exception(string.Format("N09 实测失败 {0} 项，详见 {1}", _fail, outPath));
        }

        // ------------------------------------------------------------ FSM vs 行为树
        private static void BenchMobTick()
        {
            double fsmMs = MeasureMobTicks(delegate
            {
                FsmMob[] fsm = MakeFsmMobs();
                return (Action<int>)delegate (int t)
                {
                    for (int i = 0; i < Mobs; i++) fsm[i].Tick(Dt);
                };
            }, Ticks);

            double btMs = MeasureMobTicks(delegate
            {
                BtMob[] bt = MakeBtMobs();
                return (Action<int>)delegate (int t)
                {
                    for (int i = 0; i < Mobs; i++) bt[i].TickEveryFrame(Dt);
                };
            }, Ticks);

            double btThrottleMs = MeasureMobTicks(delegate
            {
                BtMob[] bt = MakeBtMobs();
                return (Action<int>)delegate (int t)
                {
                    for (int i = 0; i < Mobs; i++) bt[i].TickThrottled(Dt, 0.2f);
                };
            }, Ticks);

            Lines.Add(string.Format("{0} 怪 × {1} tick（计时区重复 {2} 遍、跑 {3} 遍取最好）：", Mobs, Ticks, Reps, Passes));
            Lines.Add(string.Format("  FSM 显式状态机:        {0:F2} ms，每怪每 tick {1:F1} ns", fsmMs, fsmMs * 1e6 / (Mobs * Ticks)));
            Lines.Add(string.Format("  行为树每帧全树:        {0:F2} ms，每怪每 tick {1:F1} ns", btMs, btMs * 1e6 / (Mobs * Ticks)));
            Lines.Add(string.Format("  行为树 200ms 决策:     {0:F2} ms，每怪每 tick {1:F1} ns", btThrottleMs, btThrottleMs * 1e6 / (Mobs * Ticks)));
            Lines.Add(string.Format("  相对 FSM: 全树 {0:F1}x，节流 {1:F1}x", btMs / fsmMs, btThrottleMs / fsmMs));

            long fsmBytes = GcMeter.MeasureRetained(delegate
            {
                FsmMob[] arr = new FsmMob[10000];
                for (int i = 0; i < 10000; i++) arr[i] = new FsmMob();
            }, 1);
            long btBytes = GcMeter.MeasureRetained(delegate
            {
                BtMob[] arr = new BtMob[10000];
                for (int i = 0; i < 10000; i++) arr[i] = new BtMob { Ctx = new BtContext() };
            }, 1);
            Lines.Add(string.Format("  内存（10000 实例）: FSM {0:F0} KB / BT(共享树) {1:F0} KB", fsmBytes / 1024f, btBytes / 1024f));
            Lines.Add(string.Format("  （同一份代码单遍计时会随后台负载差 2–3 倍：计时区重复 {0} 遍、跑 {1} 遍取最好；绝对值看量级，倍数更稳）", Reps, Passes));

            bool ok = fsmMs < btMs && btThrottleMs < btMs;
            Check("N09 FSM/BT 基准", ok);
        }

        // ------------------------------------------------------------ 自动挂机
        private static void BenchAutoPlay()
        {
            AutoPlayController auto = new AutoPlayController();
            Lines.Add("");
            Lines.Add("自动挂机:");

            string path;
            int inputs = SimulateAuto(auto, 10f, out path);

            // 手动抢占：一帧内让出，之后自动恢复
            auto.OnManualInput();
            int yieldFrames = auto.State == AutoState.Manual ? 0 : -1;
            float resume = 0f;
            AutoPlayController.Snapshot snap = MakeSnap();
            for (int i = 0; i < 200 && auto.State == AutoState.Manual; i++)
            {
                auto.Tick(Dt, snap);
                resume += Dt;
            }
            Lines.Add(string.Format("  10s 挂机: 输入 {0} 条，状态路径 {1}", inputs, path));
            Lines.Add(string.Format("  手动抢占: {0} 帧内让出，{1:F2}s 后自动恢复", yieldFrames, resume));

            // 卡住检测与脱困
            AutoPlayController stuckAuto = new AutoPlayController();
            AutoPlayController.Snapshot stuckSnap = MakeSnap();
            stuckSnap.HasTarget = true;
            stuckSnap.TargetDistance = 100f;
            stuckSnap.PlayerX = 0f;
            stuckSnap.PlayerY = 0f;
            float t = 0f;
            bool stuckOk = false;
            for (int i = 0; i < 600; i++)
            {
                stuckAuto.Tick(Dt, stuckSnap);
                t += Dt;
                if (stuckAuto.State == AutoState.Stuck) { stuckOk = true; break; }
            }
            Lines.Add(string.Format("  卡住检测: {0:F2}s 进入 Stuck，脱困次数 {1}", t, stuckAuto.StuckRecoveries));

            // 断线：状态不清零，恢复后接着打
            AutoPlayController rcAuto = new AutoPlayController();
            AutoPlayController.Snapshot live = MakeSnap();
            live.HasTarget = true;
            live.TargetId = 9;
            live.TargetDistance = 10f;
            for (int i = 0; i < 180 && rcAuto.State != AutoState.Engage; i++) rcAuto.Tick(Dt, live);
            AutoState before = rcAuto.State;
            AutoPlayController.Snapshot off = live;
            off.Connected = false;
            rcAuto.Tick(Dt, off);
            AutoState during = rcAuto.State;
            rcAuto.Tick(Dt, live);
            AutoState after = rcAuto.State;
            Lines.Add(string.Format("  断线: 断线前 {0} / 断线中 {1} / 恢复后 {2}", before, during, after));

            // 输入合法性守卫：超距 / 冷却中 / 超频
            int blocked = 0;
            AutoPlayController guard = new AutoPlayController();
            if (!guard.AcceptInput(1, 250f, 0f, 10f, 0f, 0.1f)) blocked++;
            if (!guard.AcceptInput(1, 20f, 1.5f, 10f, 9.95f, 0.1f)) blocked++;
            if (!guard.AcceptInput(1, 20f, 0f, 10f, 9.99f, 0.1f)) blocked++;
            Lines.Add(string.Format("  非法输入: 超距/冷却/超频 3 条全部拦截 {0}", blocked == 3 ? "PASS" : "FAIL"));

            bool autoOk = inputs > 0 && yieldFrames == 0 && stuckOk && during == AutoState.Engage && blocked == 3;
            Check("N09 自动挂机", autoOk);
        }

        private static int SimulateAuto(AutoPlayController auto, float seconds, out string path)
        {
            List<string> steps = new List<string>();
            AutoPlayController.Snapshot snap = MakeSnap();
            snap.HasTarget = true;
            snap.TargetId = 7;
            snap.TargetDistance = 100f;
            snap.PlayerX = 0;
            snap.PlayerY = 0;

            float dt = 1f / 60f;
            int frames = (int)(seconds / dt);
            AutoState last = auto.State;
            for (int f = 0; f < frames; f++)
            {
                auto.Tick(dt, snap);
                if (auto.State != last)
                {
                    steps.Add(auto.State.ToString());
                    last = auto.State;
                }
            }
            path = string.Join(" → ", steps.ToArray());
            return auto.InputsGenerated;
        }

        private static AutoPlayController.Snapshot MakeSnap()
        {
            AutoPlayController.Snapshot s = new AutoPlayController.Snapshot();
            s.Connected = true;
            s.HpPct = 0.8f;
            s.FreeSlots = 5;
            s.HasTarget = false;
            s.TargetDistance = 0f;
            return s;
        }

        private const int Passes = 3;
        private const int Reps = 10;

        private static FsmMob[] MakeFsmMobs()
        {
            FsmMob[] arr = new FsmMob[Mobs];
            System.Random rng = new System.Random(2026);
            for (int i = 0; i < Mobs; i++)
            {
                float x = rng.Next(0, 500);
                float hp = rng.Next(20, 101);
                arr[i] = new FsmMob { X = x, Hp = hp, TargetX = x + 60, SpawnX = x, State = MobAction.Patrol };
            }
            return arr;
        }

        private static BtMob[] MakeBtMobs()
        {
            BtMob[] arr = new BtMob[Mobs];
            System.Random rng = new System.Random(2026);
            for (int i = 0; i < Mobs; i++)
            {
                float x = rng.Next(0, 500);
                float hp = rng.Next(20, 101);
                arr[i] = new BtMob { X = x, Hp = hp, TargetX = x + 60, SpawnX = x };
            }
            return arr;
        }

        /// <summary>
        /// 每组重建 1000 只怪，计时区里把 1000 tick 重复 Reps 遍（约 200 ms，摊薄系统调度抖动），
        /// 再跑 Passes 遍取最好的一遍。这台机器后台常有别的程序，同一份代码单遍能从 15.5 ns 抖到 43.4 ns。
        /// </summary>
        private static double MeasureMobTicks(Func<Action<int>> makeBody, int ticks)
        {
            double best = double.MaxValue;
            for (int p = 0; p < Passes; p++)
            {
                Action<int> body = makeBody();
                for (int i = 0; i < 20; i++) body(i);          // 预热：JIT + 静态初始化
                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                for (int r = 0; r < Reps; r++)
                    for (int t = 0; t < ticks; t++) body(t);
                sw.Stop();
                double ms = sw.Elapsed.TotalMilliseconds / Reps;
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

            return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "test-results", "unity-ai.txt"));
        }
    }
}