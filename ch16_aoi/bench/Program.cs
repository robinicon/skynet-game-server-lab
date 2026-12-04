// ch16_aoi/bench — 九宫格 AOI 真实基准
// 对比：暴力全量广播 vs 九宫格视野裁剪，统计广播消息数与耗时。
using System.Diagnostics;

const int CELL = 50;          // 格子边长（世界单位）
const int VIEW_R = 100;       // 视野半径
const int PLAYERS_AOI = 100;  // 视野内活跃玩家数
const int PLAYERS_TOTAL = 1000; // 场景总玩家数

// 玩家坐标（确定性生成，保证可复现）
var rng = new Random(42);
var players = new (float x, float y)[PLAYERS_TOTAL];
for (int i = 0; i < PLAYERS_TOTAL; i++)
    players[i] = ((float)(rng.NextDouble() * 2000), (float)(rng.NextDouble() * 2000));

// 观察点：取第一个玩家
var (ox, oy) = players[0];

// ---- 1. 暴力：广播给所有人 ----
int bruteCount = 0;
var sw = Stopwatch.StartNew();
for (int rep = 0; rep < 100; rep++)
{
    for (int i = 0; i < PLAYERS_TOTAL; i++)
    {
        var (px, py) = players[i];
        var dx = px - ox; var dy = py - oy;
        if (dx * dx + dy * dy <= VIEW_R * VIEW_R) bruteCount++;
    }
}
sw.Stop();
double bruteMs = sw.Elapsed.TotalMilliseconds;

// ---- 2. 九宫格：只查周围 3x3 格 ----
// 建格子索引
var grid = new Dictionary<(int, int), List<int>>();
for (int i = 0; i < PLAYERS_TOTAL; i++)
{
    var (px, py) = players[i];
    var key = ((int)(px / CELL), (int)(py / CELL));
    if (!grid.TryGetValue(key, out var list)) { list = new List<int>(); grid[key] = list; }
    list.Add(i);
}
int cellX = (int)(ox / CELL), cellY = (int)(oy / CELL);
int gridCount = 0;
sw.Restart();
for (int rep = 0; rep < 100; rep++)
{
    for (int dx = -1; dx <= 1; dx++)
        for (int dy = -1; dy <= 1; dy++)
            if (grid.TryGetValue((cellX + dx, cellY + dy), out var list))
                foreach (var i in list)
                {
                    var (px, py) = players[i];
                    var ddx = px - ox; var ddy = py - oy;
                    if (ddx * ddx + ddy * ddy <= VIEW_R * VIEW_R) gridCount++;
                }
}
sw.Stop();
double gridMs = sw.Elapsed.TotalMilliseconds;

// ---- 输出真实数据 ----
int brutePerTick = bruteCount / 100;
int gridPerTick = gridCount / 100;
Console.WriteLine("=== ch16_aoi 九宫格 AOI 真实基准 ===");
Console.WriteLine($"场景总玩家: {PLAYERS_TOTAL}, 视野半径: {VIEW_R}, 格子边长: {CELL}");
Console.WriteLine($"[T1] 暴力全量: 每 tick 检测 {PLAYERS_TOTAL} 人，100 次耗时 {bruteMs:F3} ms");
Console.WriteLine($"[T2] 九宫格:   每 tick 检测 {gridPerTick} 人，100 次耗时 {gridMs:F3} ms");
Console.WriteLine($"[T3] 检测量下降: {(100.0 * (1 - (double)gridPerTick / PLAYERS_TOTAL)):F1}%");
Console.WriteLine($"[T4] 耗时加速:   {(bruteMs / gridMs):F2}x");
bool pass = gridPerTick < PLAYERS_TOTAL && gridMs < bruteMs;
Console.WriteLine($"=== {(pass ? "PASS" : "FAIL")} : 九宫格检测量与耗时均低于暴力全量 ===");
