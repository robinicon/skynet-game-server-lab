// ch18_interpolation/bench — 网络实体插值平滑真实基准
// 远端角色以 5Hz/10Hz 收到位置快照，渲染 60fps。
// 对比：直接跳变 vs 缓冲插值，测量帧间位移方差（越小越平滑）。

const int FPS = 60;
const float SIM_SECONDS = 2f;
const float SPEED = 4f;   // 远端角色真实速度 单位/秒

// 真实运动：匀速直线运动，每 syncHz 产生一个网络快照
(float t, float x)[] MakeSnapshots(int syncHz)
{
    var list = new List<(float, float)>();
    int n = (int)(SIM_SECONDS * syncHz);
    for (int i = 0; i <= n; i++)
    {
        float t = i / (float)syncHz;
        list.Add((t, SPEED * t));   // 理想位置
    }
    return list.ToArray();
}

// 方案A：直接跳变——每个渲染帧用最近收到的快照位置
float[] DirectRender((float t, float x)[] snaps)
{
    var outPos = new float[FPS * (int)SIM_SECONDS];
    int si = 0;
    for (int f = 0; f < outPos.Length; f++)
    {
        float t = f / (float)FPS;
        while (si + 1 < snaps.Length && snaps[si + 1].t <= t) si++;
        outPos[f] = snaps[si].x;   // 直接用最近快照，不插值
    }
    return outPos;
}

// 方案B：缓冲插值——延迟一个同步周期，在两个快照间线性插值
float[] InterpRender((float t, float x)[] snaps)
{
    var outPos = new float[FPS * (int)SIM_SECONDS];
    float delay = snaps.Length > 1 ? snaps[1].t : 0f;  // 缓冲一个周期
    int si = 0;
    for (int f = 0; f < outPos.Length; f++)
    {
        float t = f / (float)FPS - delay;   // 渲染时间回退一个缓冲期
        if (t < 0) { outPos[f] = snaps[0].x; continue; }
        while (si + 1 < snaps.Length && snaps[si + 1].t <= t) si++;
        if (si + 1 >= snaps.Length) { outPos[f] = snaps[^1].x; continue; }
        var (t0, x0) = snaps[si];
        var (t1, x1) = snaps[si + 1];
        float alpha = (t - t0) / (t1 - t0);
        outPos[f] = x0 + (x1 - x0) * alpha;   // 线性插值
    }
    return outPos;
}

// 计算帧间位移的方差（平滑度指标：越小越平滑）
double MotionVariance(float[] pos)
{
    var steps = new List<double>();
    for (int i = 1; i < pos.Length; i++) steps.Add(pos[i] - pos[i - 1]);
    double mean = steps.Average();
    double var = steps.Average(s => (s - mean) * (s - mean));
    return var;
}

Console.WriteLine("=== ch18_interpolation 插值平滑真实基准 ===");
Console.WriteLine($"渲染 {FPS} fps，模拟 {SIM_SECONDS}s，真实速度 {SPEED} 单位/s");
bool pass = true;
foreach (int hz in new[] { 5, 10 })
{
    var snaps = MakeSnapshots(hz);
    double directVar = MotionVariance(DirectRender(snaps));
    double interpVar = MotionVariance(InterpRender(snaps));
    double ratio = interpVar > 0 ? directVar / interpVar : 0;
    Console.WriteLine($"[同步 {hz}Hz] 直接跳变方差={directVar:F6}  插值方差={interpVar:F6}  平滑提升={ratio:F1}x");
    if (!(interpVar < directVar)) pass = false;
}
Console.WriteLine($"=== {(pass ? "PASS" : "FAIL")} : 缓冲插值的帧间位移方差低于直接跳变 ===");
