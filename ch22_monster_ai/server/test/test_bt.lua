-- test_bt.lua —— 组合、优先级、打断、JSON 构建
package.path = "./?.lua;./?/init.lua;" .. package.path
local Agent = require("service.monster_agent")
local BT = require("shared.bt")
local json = require("shared.json")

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

-- 1. JSON 解码
local spec = json.load("config/bt_boss.json")
check("T1 JSON 根节点是 selector", spec and spec.type == "selector" and #spec.children == 6,
    spec and spec.type)

-- 2. 树构建
local tree = Agent.build_tree("config/bt_boss.json")
check("T2 行为树构建", tree ~= nil and tree.type == "selector")

-- 3. 低血优先：即使目标在范围内也先逃
local c3 = ctx({ hp = 20, target = { id = 2, x = 1, y = 0 } })
local b3 = Agent.new_bt(c3, tree)
local it3 = b3:think(1 / 60)
check("T3 低血优先 flee", it3.kind == "move" and it3.dx < 0, it3.kind .. "/" .. tostring(it3.dx))

-- 4. 范围内且冷却好 -> attack
local c4 = ctx({ target = { id = 3, x = 1, y = 0 } })
local b4 = Agent.new_bt(c4, tree)
local it4 = b4:think(1 / 60)
check("T4 范围内攻击", it4.kind == "attack" and it4.target == 3, it4.kind)

-- 5. 冷却中 -> 停在原地等，不重复放技能
local c5 = ctx({ target = { id = 4, x = 1, y = 0 }, atk_cd = 0.8 })
local b5 = Agent.new_bt(c5, tree)
local it5 = b5:think(1 / 60)
check("T5 冷却中 hold", it5.kind == "idle", it5.kind)

-- 6. 眩晕打断一切
local c6 = ctx({ target = { id = 5, x = 1, y = 0 }, stun_t = 0.4 })
local b6 = Agent.new_bt(c6, tree)
local it6 = b6:think(1 / 60)
check("T6 眩晕打断", it6.kind == "idle", it6.kind)

-- 7. 无目标超时 -> 巡逻移动
local c7 = ctx({ patrol_t = 2.5 })
local b7 = Agent.new_bt(c7, tree)
local it7 = b7:think(1 / 60)
check("T7 巡逻超时移动", it7.kind == "move" and math.abs(it7.dx) > 0, it7.kind)

-- 8. 树被多只怪共享时，实例状态不串
local c8a = ctx({ target = { id = 6, x = 1, y = 0 } })
local c8b = ctx({ hp = 20, target = { id = 7, x = 1, y = 0 } })
local b8a = Agent.new_bt(c8a, tree)
local b8b = Agent.new_bt(c8b, tree)
local ita = b8a:think(1 / 60)
local itb = b8b:think(1 / 60)
check("T8 共享树实例隔离", ita.kind == "attack" and itb.kind == "move", ita.kind .. "/" .. itb.kind)

print(string.format("BT: %d PASS / %d FAIL", pass, fail))
local f = io.open("../test-results/lua-tests.txt", "a")
if f then f:write(string.format("BT: %d PASS / %d FAIL\n", pass, fail)); f:close() end
if fail > 0 then os.exit(1) end
