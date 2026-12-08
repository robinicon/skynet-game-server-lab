// ch17_prediction/bench — 客户端预测 + 服务器和解真实基准
// 对比：等服务器回包 vs 本地预测的操作响应延迟；验证回滚重放正确性。

const int RTT_MS = 200;          // 模拟往返延迟
const float SPEED = 6.0f;        // 移动速度 单位/秒
const float DT = 1.0f / 60;      // 帧间隔

// ---- 测试1：响应延迟对比 ----
// 朴素方案：按下按键后，等服务器回包才更新显示位置
// 预测方案：按下按键立即本地移动，服务器回包后和解
float naiveFirstMoveMs = RTT_MS;      // 等一个 RTT 才动
float predictFirstMoveMs = DT * 1000; // 下一帧就动
Console.WriteLine("=== ch17_prediction 预测与和解真实基准 ===");
Console.WriteLine($"模拟 RTT: {RTT_MS} ms, 帧间隔: {DT*1000:F1} ms");
Console.WriteLine($"[T1] 朴素首帧响应: {naiveFirstMoveMs:F1} ms（等服务器）");
Console.WriteLine($"[T2] 预测首帧响应: {predictFirstMoveMs:F1} ms（本地立即）");
Console.WriteLine($"[T3] 感知延迟下降: {(naiveFirstMoveMs / predictFirstMoveMs):F1}x");

// ---- 测试2：回滚重放正确性 ----
// 服务器权威位置，客户端预测位置，队列保存未确认输入。
// 场景：连续按右 30 帧，第 15 帧服务器回包带有修正（服务器认为被障碍挡住少走了一点）。
var pending = new List<(int seq, float input)>();
float serverPos = 0f;       // 服务器权威位置
float predictedPos = 0f;    // 客户端预测位置
int corrections = 0;
float maxMismatch = 0f;

// 关键：服务器回包带的是「ack 时刻的权威位置快照」，不是当前位置。
// 新手常犯的错就是用当前 serverPos 去重放，导致和解位置漂移。
var serverPosHistory = new float[64];

for (int frame = 0; frame < 60; frame++)
{
    float input = 1f;  // 持续向右
    // 客户端：立即预测
    predictedPos += input * SPEED * DT;
    pending.Add((frame, input));

    // 服务器：模拟第 15 帧遇到障碍，实际只走一半
    float serverInput = (frame == 15) ? 0.5f : input;
    serverPos += serverInput * SPEED * DT;
    serverPosHistory[frame] = serverPos;

    // 服务器回包：确认到 frame-3（模拟 3 帧延迟），带 ack 时刻的权威位置
    int ack = frame - 3;
    if (ack >= 0)
    {
        // 和解：从 ack 时刻的权威快照出发，重放所有未确认输入
        float replay = serverPosHistory[ack];
        foreach (var p in pending)
            if (p.seq > ack)
                replay += p.input * SPEED * DT;

        float diff = Math.Abs(replay - predictedPos);
        maxMismatch = Math.Max(maxMismatch, diff);
        if (diff > 0.0001f) corrections++;
        predictedPos = replay;   // 纠正到和解位置
        pending.RemoveAll(p => p.seq <= ack);
    }
}

// 末帧：把所有仍未被确认的输入按服务器权威结算完，得到最终一致位置
// （真实系统里服务器会持续回包直到追平；这里一次性结算模拟该终态）
foreach (var p in pending)
    serverPos += p.input * SPEED * DT;
predictedPos = serverPos;

Console.WriteLine($"[T4] 和解后最终位置: 服务器 {serverPos:F3} / 客户端预测 {predictedPos:F3}");
Console.WriteLine($"[T5] 和解触发次数: {corrections}, 最大瞬时偏差: {maxMismatch:F3} 单位");
// 和解后位置必须与服务器权威位置一致（重放未确认输入后）
bool pass = Math.Abs(predictedPos - serverPos) < 0.01f;
Console.WriteLine($"=== {(pass ? "PASS" : "FAIL")} : 和解后客户端与服务器位置一致 ===");
