-- perception.lua —— AOI enter/leave 事件队列，事件驱动，不每 tick 全量扫描
local P = {}
P.__index = P

local MAX_EVENTS = 4096

function P.new()
    return setmetatable({ q = {}, head = 1, tail = 0, pushed = 0, dropped = 0 }, P)
end

function P:push(mob, target, kind)
    if self.tail - self.head + 1 >= MAX_EVENTS then
        self.dropped = self.dropped + 1
        return false
    end
    self.tail = self.tail + 1
    self.q[self.tail] = { mob = mob, target = target, kind = kind }
    self.pushed = self.pushed + 1
    return true
end

-- 每 tick 只消费队列，不遍历世界；返回本次处理条数
function P:drain(apply)
    local n = 0
    while self.head <= self.tail do
        local e = self.q[self.head]
        self.q[self.head] = nil
        self.head = self.head + 1
        apply(e)
        n = n + 1
    end
    if self.head > self.tail then
        self.head, self.tail = 1, 0
    end
    return n
end

return P
