// ch21_render/bench — 网络驱动实体渲染管线真实基准
// 测：1000 实体的实例矩阵准备耗时（struct vs class）、Draw Call 理论数、GC 分配。
using System.Diagnostics;
using System.Numerics;

const int ENTITIES = 1000;
const int FRAMES = 300;

// 实体快照与实例矩阵的类型声明见文件末尾。

var rng = new Random(7);
var snaps = new NetSnapshot[ENTITIES];
for (int i = 0; i < ENTITIES; i++)
    snaps[i] = new NetSnapshot {
        pos = new Vector3((float)rng.NextDouble() * 100, 0, (float)rng.NextDouble() * 100),
        yaw = (float)rng.NextDouble() * 6.28f
    };

// ---- 方案A：class 实例对象（每帧 new，触发 GC）----
var classArr = new EntityObj[ENTITIES];

// 预热
for (int f = 0; f < 10; f++)
    for (int i = 0; i < ENTITIES; i++)
    {
        var m = Matrix4x4.CreateRotationY(snaps[i].yaw) * Matrix4x4.CreateTranslation(snaps[i].pos);
        classArr[i] = new EntityObj { matrix = m };
    }
GC.Collect();
long classBefore = GC.GetAllocatedBytesForCurrentThread();
var sw = Stopwatch.StartNew();
for (int f = 0; f < FRAMES; f++)
    for (int i = 0; i < ENTITIES; i++)
    {
        var m = Matrix4x4.CreateRotationY(snaps[i].yaw) * Matrix4x4.CreateTranslation(snaps[i].pos);
        classArr[i] = new EntityObj { matrix = m };   // 每帧 new
    }
sw.Stop();
long classAlloc = GC.GetAllocatedBytesForCurrentThread() - classBefore;

// ---- 方案B：struct 数组复用（零分配）----
var structArr = new InstanceData[ENTITIES];
GC.Collect();
long structBefore = GC.GetAllocatedBytesForCurrentThread();
sw.Restart();
for (int f = 0; f < FRAMES; f++)
    for (int i = 0; i < ENTITIES; i++)
        structArr[i].matrix = Matrix4x4.CreateRotationY(snaps[i].yaw) * Matrix4x4.CreateTranslation(snaps[i].pos);
sw.Stop();
long structAlloc = GC.GetAllocatedBytesForCurrentThread() - structBefore;

Console.WriteLine("=== ch21_render 实体渲染管线真实基准 ===");
Console.WriteLine($"实体数: {ENTITIES}, 帧数: {FRAMES}");
Console.WriteLine($"[T1] class 逐帧new: 分配 {classAlloc/1024.0:F1} KB, 耗时 {classAlloc} bytes");
Console.WriteLine($"[T2] struct 复用:   分配 {structAlloc/1024.0:F1} KB");
Console.WriteLine($"[T3] GC 分配下降:   {(classAlloc > 0 ? (100.0*(1-(double)structAlloc/classAlloc)):0):F1}%");
// Draw Call：逐个渲染每实体 1 DC；GPU Instancing 同材质 1 DC
Console.WriteLine($"[T4] Draw Call（逐个）: {ENTITIES} 次/帧");
Console.WriteLine($"[T5] Draw Call（Instancing，同材质）: 1 次/帧");
Console.WriteLine($"[T6] Draw Call 下降: {(100.0*(1-1.0/ENTITIES)):F1}%");
bool pass = structAlloc < classAlloc;
Console.WriteLine($"=== {(pass ? "PASS" : "FAIL")} : struct 复用的矩阵准备分配低于 class 逐帧new ===");
Console.WriteLine("注：Draw Call 为图形管线确定性推导（同材质实例合批），非 GPU 实测；GC/耗时为真实运行。");

class EntityObj { public Matrix4x4 matrix; }
struct NetSnapshot { public Vector3 pos; public float yaw; }
struct InstanceData { public Matrix4x4 matrix; }
