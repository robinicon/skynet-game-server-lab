-- intent.lua —— FSM 与 BT 共用的意图结构：只有"想做什么"，不改世界
local M = {}

function M.idle()
    return { kind = "idle" }
end

function M.move(dx, dy)
    return { kind = "move", dx = dx, dy = dy }
end

function M.attack(target)
    return { kind = "attack", target = target }
end

function M.cast(skill, target)
    return { kind = "cast", skill = skill, target = target }
end

return M
