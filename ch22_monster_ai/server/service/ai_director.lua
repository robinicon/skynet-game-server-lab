-- ai_director.lua —— 分桶调度：按预算把 N 只怪拆到多帧，摊平单帧峰值
local D = {}
D.__index = D

-- mobs: 实例数组；bucket: 每帧处理多少只；step_fn(e, dt, frame)
function D.new(mobs, bucket, step_fn)
    return setmetatable({
        mobs = mobs,
        bucket = math.max(1, bucket),
        step_fn = step_fn,
        cursor = 1,
        frames = 0,
    }, D)
end

function D:frame(dt)
    self.frames = self.frames + 1
    local n = 0
    while n < self.bucket do
        local e = self.mobs[self.cursor]
        if not e then break end
        self.step_fn(e, dt, self.frames)
        e.last = self.frames
        self.cursor = self.cursor + 1
        if self.cursor > #self.mobs then self.cursor = 1 end
        n = n + 1
    end
    return n
end

-- 一圈所需帧数
function D:cycle_frames()
    return math.ceil(#self.mobs / self.bucket)
end

-- 最大决策年龄（帧）：跑完 frames 帧后，看最久没被 tick 到的怪
function D:max_age(frames)
    local max_age = 0
    for i = 1, #self.mobs do
        local a = frames - (self.mobs[i].last or 0)
        if a > max_age then max_age = a end
    end
    return max_age
end

return D
