-- bench_ai.lua —— 1000 怪 × 1000 tick：FSM vs BT 全树 vs BT 200ms 节流
local Agent = require("service.monster_agent")

local N = 1000
local T = 1000
local DT = 1 / 60

local function make_ctx(i)
    local c = {
        id = i, x = 0, y = 0, spawn_x = 0, spawn_y = 0,
        hp = 100, hp_max = 100,
        atk_cd = 0, atk_interval = 1.2,
        attack_range = 2.5, speed = 3.0,
        stun_t = 0, patrol_t = 0,
        patrol_dir = (i % 2 == 0) and 1 or -1,
        cd = {}, timers = {},
    }
    local m = i % 10
    if m < 4 then
        c.target = { id = i + 1, x = 2, y = 0 }
    elseif m < 7 then
        c.target = { id = i + 1, x = 20, y = 0 }
    elseif m == 7 then
        c.hp = 25
        c.target = { id = i + 1, x = 2, y = 0 }
    end
    return c
end

local function step(c, it, dt)
    c.atk_cd = math.max(0, c.atk_cd - dt)
    c.stun_t = math.max(0, c.stun_t - dt)
    if c.target then c.patrol_t = 0 else c.patrol_t = c.patrol_t + dt end
    if it.kind == "move" then
        c.x = c.x + it.dx * c.speed * dt
        c.y = c.y + it.dy * c.speed * dt
    elseif it.kind == "attack" then
        c.atk_cd = c.atk_interval
    end
    local dx, dy = c.x - c.spawn_x, c.y - c.spawn_y
    c.at_spawn = dx * dx + dy * dy < 0.25
end

local function build(set)
    local list = {}
    for i = 1, set.n do
        local c = make_ctx(i)
        local brain
        if set.kind == "fsm" then
            brain = Agent.new_fsm(c)
        else
            brain = Agent.new_bt(c, set.tree)
        end
        list[i] = { c = c, b = brain }
    end
    return list
end

local function run_fsm(list, ticks, dt)
    for t = 1, ticks do
        for i = 1, #list do
            local e = list[i]
            step(e.c, e.b:think(dt), dt)
        end
    end
end

local function run_bt(list, ticks, dt)
    for t = 1, ticks do
        for i = 1, #list do
            local e = list[i]
            step(e.c, e.b:think(dt), dt)
        end
    end
end

local function run_bt_throttled(list, ticks, dt, interval)
    local acc = 0
    local held = {}
    for i = 1, #list do held[i] = { kind = "idle" } end
    for t = 1, ticks do
        acc = acc + dt
        if acc >= interval then
            acc = 0
            for i = 1, #list do
                held[i] = list[i].b:think(interval)
            end
        end
        for i = 1, #list do
            step(list[i].c, held[i], dt)
        end
    end
end

local out = {}
local function say(fmt, ...)
    local line = string.format(fmt, ...)
    out[#out + 1] = line
    print(line)
end

local function ms(f)
    local t0 = os.clock()
    f()
    return (os.clock() - t0) * 1000
end

say("=== N09 服务端 Lua 怪物 AI（%s）===", _VERSION)
say("场景: %d 怪 × %d tick，dt=%.4f s", N, T, DT)

-- 预热
local warm = build({ n = 200, kind = "fsm" })
run_fsm(warm, 100, DT)

local tree = Agent.build_tree("config/bt_boss.json")

-- 每个场景跑 3 次取中位数，避免单次调度抖动被当成结论
local function median3(build_fn, run_fn)
    local v = {}
    for k = 1, 3 do
        local list = build_fn()
        v[k] = ms(function() run_fn(list) end)
    end
    table.sort(v)
    return v[2], v[1], v[3]
end

local fsm_ms, fsm_lo, fsm_hi = median3(
    function() return build({ n = N, kind = "fsm" }) end,
    function(l) run_fsm(l, T, DT) end)

local bt_ms, bt_lo, bt_hi = median3(
    function() return build({ n = N, kind = "bt", tree = tree }) end,
    function(l) run_bt(l, T, DT) end)

local thr_ms, thr_lo, thr_hi = median3(
    function() return build({ n = N, kind = "bt", tree = tree }) end,
    function(l) run_bt_throttled(l, T, DT, 0.2) end)

local ticks = N * T
say("")
say("FSM         %8.2f ms  %6.1f ns/怪 tick   [%.1f, %.1f]", fsm_ms, fsm_ms * 1e6 / ticks, fsm_lo, fsm_hi)
say("BT 全树     %8.2f ms  %6.1f ns/怪 tick  (%.2fx FSM)  [%.1f, %.1f]", bt_ms, bt_ms * 1e6 / ticks, bt_ms / fsm_ms, bt_lo, bt_hi)
say("BT 200ms    %8.2f ms  %6.1f ns/怪 tick  (%.2fx FSM)  [%.1f, %.1f]", thr_ms, thr_ms * 1e6 / ticks, thr_ms / fsm_ms, thr_lo, thr_hi)
say("（3 次取中位数，方括号为 min/max）")

-- 状态分布，确认三套实现跑的是同一批行为，不是空转
local moved, attacked, idle = 0, 0, 0
local function sample(list)
    for i = 1, #list do
        local c = list[i].c
        if c.atk_cd > 0 then attacked = attacked + 1
        elseif math.abs(c.x) > 0.01 or math.abs(c.y) > 0.01 then moved = moved + 1
        else idle = idle + 1 end
    end
end
local dist_fsm = build({ n = N, kind = "fsm" })
run_fsm(dist_fsm, T, DT)
sample(dist_fsm)
local fsm_m, fsm_a, fsm_i = moved, attacked, idle
moved, attacked, idle = 0, 0, 0
local dist_bt = build({ n = N, kind = "bt", tree = tree })
run_bt(dist_bt, T, DT)
sample(dist_bt)
local bt_m, bt_a, bt_i = moved, attacked, idle
say("FSM 末态分布: 移动 %d / 攻击冷却中 %d / 待机 %d", fsm_m, fsm_a, fsm_i)
say("BT  末态分布: 移动 %d / 攻击冷却中 %d / 待机 %d", bt_m, bt_a, bt_i)
local dist_ok = math.abs(fsm_m - bt_m) <= N * 0.05 and math.abs(fsm_a - bt_a) <= N * 0.05

-- 内存：10000 实例，树只建一次
collectgarbage("collect")
local before_fsm = collectgarbage("count")
local mem_fsm = {}
for i = 1, 10000 do
    local c = make_ctx(i)
    mem_fsm[i] = { c = c, b = Agent.new_fsm(c) }
end
local fsm_kb = collectgarbage("count") - before_fsm
mem_fsm = nil
collectgarbage("collect")

collectgarbage("collect")
local before_bt = collectgarbage("count")
local mem_bt = {}
for i = 1, 10000 do
    local c = make_ctx(i)
    mem_bt[i] = { c = c, b = Agent.new_bt(c, tree) }
end
local bt_kb = collectgarbage("count") - before_bt
mem_bt = nil
collectgarbage("collect")

say("")
say("内存（10000 实例，含运行时表开销）: FSM %.1f KB / BT %.1f KB", fsm_kb, bt_kb)

-- AI Director：按 500 us 预算分桶，实测每帧耗时与最大决策年龄
local per_mob_us = fsm_ms * 1000 / ticks
local budget_us = 500
local bucket = math.max(1, math.floor(budget_us / math.max(per_mob_us, 0.001)))
local Director = require("service.ai_director")
local dir_list = build({ n = N, kind = "fsm" })
local director = Director.new(dir_list, bucket, function(e, dt)
    step(e.c, e.b:think(dt), dt)
end)
local frame_ms = {}
local frames = 300
for f = 1, frames do
    local t0 = os.clock()
    director:frame(DT)
    frame_ms[f] = (os.clock() - t0) * 1000
end
local max_age = director:max_age(frames)

local maxf, sumf = 0, 0
for f = 1, frames do
    if frame_ms[f] > maxf then maxf = frame_ms[f] end
    sumf = sumf + frame_ms[f]
end
table.sort(frame_ms)
local p99 = frame_ms[math.floor(frames * 0.99)]
say("")
say("AI Director: 预算 %d us/帧，单桶 %d 怪，%d 怪一圈约 %d 帧",
    budget_us, bucket, N, director:cycle_frames())
say("  每帧耗时: 均值 %.3f ms / P99 %.3f ms / 最大 %.3f ms（nographics 服务器进程，非 Unity 帧）",
    sumf / frames, p99, maxf)
say("  最大决策年龄: %d 帧（%.0f ms）", max_age, max_age * DT * 1000)

say("")
say("数据一致: 末态分布差 <= 5%% -> %s", dist_ok and "PASS" or "FAIL")

local f = assert(io.open("../test-results/lua-ai.txt", "w"))
f:write(table.concat(out, "\n"), "\n")
f:close()

if not dist_ok then os.exit(1) end
