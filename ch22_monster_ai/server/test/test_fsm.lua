-- test_fsm.lua —— 迁移表、守卫、超时、存档恢复
package.path = "./?.lua;./?/init.lua;" .. package.path
local Agent = require("service.monster_agent")

local pass, fail = 0, 0
local function check(name, ok, detail)
    if ok then pass = pass + 1; print("[PASS] " .. name)
    else fail = fail + 1; print("[FAIL] " .. name .. (detail and ("  " .. tostring(detail)) or "")) end
end

local function ctx(over)
    local c = {
        id = 1, x = 0, y = 0, spawn_x = 0, spawn_y = 0,
        hp = 100, hp_max = 100, atk_cd = 0, atk_interval = 1.2,
        attack_range = 2.5, speed = 3.0, stun_t = 0, patrol_t = 0,
        patrol_dir = 1, cd = {}, timers = {},
    }
    for k, v in pairs(over or {}) do c[k] = v end
    return c
end

local function step(c, brain, it, dt)
    c.atk_cd = math.max(0, c.atk_cd - dt)
    c.stun_t = math.max(0, c.stun_t - dt)
    if c.target then c.patrol_t = 0 else c.patrol_t = c.patrol_t + dt end
    if it.kind == "move" then
        c.x = c.x + it.dx * c.speed * dt
        c.y = c.y + it.dy * c.speed * dt
    elseif it.kind == "attack" then
        c.atk_cd = c.atk_interval
    end
    local sx, sy = c.x - c.spawn_x, c.y - c.spawn_y
    c.at_spawn = sx * sx + sy * sy < 0.25
end

-- 1. 无目标，2s 后 idle -> patrol
local c1 = ctx()
local b1 = Agent.new_fsm(c1)
for t = 1, 130 do step(c1, b1, b1:think(1 / 60), 1 / 60) end
check("T1 超时迁移 idle->patrol", b1.fsm.state == "patrol", b1.fsm.state)

-- 2. 目标进入攻击距离，seek -> attack，并产出攻击意图
local c2 = ctx({ target = { id = 2, x = 1, y = 0 } })
local b2 = Agent.new_fsm(c2)
local got_attack = false
for t = 1, 120 do
    local it = b2:think(1 / 60)
    if it.kind == "attack" then got_attack = true end
    step(c2, b2, it, 1 / 60)
end
check("T2 目标在范围内 seek->attack", b2.fsm.state == "attack" and got_attack, b2.fsm.state)

-- 3. 非法迁移被拒：idle 不能直接 attack
check("T3 迁移守卫拒绝 idle->attack", not b1.fsm:can("attack"))

-- 4. 存档/恢复：状态与计时器一致
local save = b2:save()
b2.fsm.state, b2.fsm.time = "idle", 99
b2:restore(save)
check("T4 存档恢复", b2.fsm.state == save.fsm.state and math.abs(b2.fsm.time - save.fsm.time) < 1e-9,
    b2.fsm.state .. "/" .. save.fsm.state)

-- 5. 目标丢失后 seek 超时 -> return（之后到点会回 idle/patrol，只验证 return 发生过）
local c5 = ctx({ x = 30, target = { id = 3, x = 31, y = 0 } })
local b5 = Agent.new_fsm(c5)
for t = 1, 60 do step(c5, b5, b5:think(1 / 60), 1 / 60) end
c5.target = nil
local saw_return = false
for t = 1, 400 do
    step(c5, b5, b5:think(1 / 60), 1 / 60)
    if b5.fsm.state == "return" then saw_return = true end
end
check("T5 seek 超时->return", saw_return, b5.fsm.state)

-- 6. 眩晕打断与恢复
local c6 = ctx()
local b6 = Agent.new_fsm(c6)
for t = 1, 200 do step(c6, b6, b6:think(1 / 60), 1 / 60) end
c6.stun_t = 0.5
local it = b6:think(1 / 60)
check("T6 眩晕打断", b6.fsm.state == "stun" and it.kind == "idle", b6.fsm.state)
for t = 1, 40 do step(c6, b6, b6:think(1 / 60), 1 / 60) end
check("T6b 眩晕结束回到上一状态", b6.fsm.state == "patrol", b6.fsm.state)

-- 7. 低血优先逃跑（攻击范围内也 flee）
local c7 = ctx({ hp = 20, target = { id = 4, x = 1, y = 0 } })
local b7 = Agent.new_fsm(c7)
for t = 1, 60 do step(c7, b7, b7:think(1 / 60), 1 / 60) end
check("T7 低血优先 flee", b7.fsm.state == "flee", b7.fsm.state)

print(string.format("FSM: %d PASS / %d FAIL", pass, fail))
local f = io.open("../test-results/lua-tests.txt", "a")
if f then f:write(string.format("FSM: %d PASS / %d FAIL\n", pass, fail)); f:close() end
if fail > 0 then os.exit(1) end
