-- test_guard.lua —— 挂机输入的服务端校验：超速、瞬移、冷却、洪水
package.path = "./?.lua;./?/init.lua;" .. package.path
local Agent = require("service.monster_agent")

local pass, fail = 0, 0
local function check(name, ok, reason)
    if ok then pass = pass + 1; print("[PASS] " .. name)
    else fail = fail + 1; print("[FAIL] " .. name .. "  reason=" .. tostring(reason)) end
end

local g = Agent.new_guard({ speed = 3.0, teleport = 50.0, max_inputs = 20, window = 1.0 })
local st = { x = 0, y = 0 }

-- 1. 正常移动（1/60 s，最多 3*0.0167 = 0.05 单位）
local ok, why = g:allow_move(st, 0.04, 0, 1 / 60)
check("G1 正常移动放行", ok, why)

-- 2. 超速：一帧走 0.4 单位，是上限的 8 倍
ok, why = g:allow_move(st, 0.4, 0, 1 / 60)
check("G2 超速拒绝", not ok and why == "speed", why)

-- 3. 瞬移：单包跨 60 单位
ok, why = g:allow_move(st, 60, 0, 1 / 60)
check("G3 瞬移拒绝", not ok and why == "teleport", why)

-- 4. 技能冷却
g.cd[1001] = 1.0
local now = 0.5
ok, why = g:allow_skill(st, 1001, now)
check("G4 冷却中拒绝", not ok and why == "cooldown", why)

-- 5. 冷却到期后放行
ok, why = g:allow_skill(st, 1001, 1.2)
check("G5 冷却结束放行", ok, why)

-- 6. 输入洪水：1 秒内第 21 条被拒
local g2 = Agent.new_guard({ max_inputs = 20, window = 1.0 })
local accepted, rejected = 0, 0
for i = 1, 25 do
    local a = g2:allow_rate(0.001 * i)
    if a then accepted = accepted + 1 else rejected = rejected + 1 end
end
check("G6 超频拒绝", accepted <= 20 and rejected >= 1, accepted .. "/" .. rejected)

print(string.format("GUARD: %d PASS / %d FAIL", pass, fail))
local f = io.open("../test-results/lua-tests.txt", "a")
if f then f:write(string.format("GUARD: %d PASS / %d FAIL\n", pass, fail)); f:close() end
if fail > 0 then os.exit(1) end
