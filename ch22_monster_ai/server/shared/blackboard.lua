-- blackboard.lua —— 只放可重建的短期数据；生命周期状态留在 FSM，不进黑板
local B = {}
B.__index = B

function B.new()
    return setmetatable({
        target = nil,
        target_visible = false,
        in_range = false,
        skill_ready = false,
        low_hp = false,
        patrol_timeout = false,
        stunned = false,
        timers = {},
    }, B)
end

function B:clear()
    self.target = nil
    self.target_visible = false
    self.in_range = false
    self.skill_ready = false
    self.low_hp = false
    self.patrol_timeout = false
    self.stunned = false
    self.timers = {}
end

return B
