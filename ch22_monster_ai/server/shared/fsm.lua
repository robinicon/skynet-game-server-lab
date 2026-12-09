-- fsm.lua —— 状态表 + 迁移守卫 + 超时 + 存档/恢复
-- 迁移表外置于 config/fsm_mob.csv，加载一次后缓存，1000 只怪共用同一份。

local FSM = {}
FSM.__index = FSM

local cache = {}

local function parse_csv(path)
    local list = {}
    for line in io.lines(path) do
        local l = line:gsub("\r", "")
        if l ~= "" and not l:match("^#") and not l:match("^from,") then
            local from, to, guard = l:match("^([^,]+),([^,]+),([^,]*)$")
            if from and to and to ~= "" then
                list[#list + 1] = {
                    from = from,
                    to = to,
                    guard_name = guard ~= "" and guard or nil,
                }
            end
        end
    end
    return list
end

local function load(path, guards)
    if not guards then
        -- 无守卫时整张迁移表共享，1000 只怪不再各建 30 个表
        if not cache[path] then cache[path] = parse_csv(path) end
        return cache[path]
    end
    local entry = cache[path]
    if not entry then
        entry = parse_csv(path)
        cache[path] = entry
    end
    local bound = {}
    for i = 1, #entry do
        local t = entry[i]
        bound[i] = {
            from = t.from,
            to = t.to,
            guard = t.guard_name and guards and guards[t.guard_name] or nil,
            guard_name = t.guard_name,
        }
    end
    return bound
end

function FSM.new(def, ctx, guards)
    local self = setmetatable({
        def = def,
        ctx = ctx,
        state = def.initial,
        last = def.initial,
        time = 0,
        transitions = load(def.csv, guards),
    }, FSM)
    return self
end

function FSM:can(to)
    for i = 1, #self.transitions do
        local t = self.transitions[i]
        if t.from == self.state and t.to == to then
            if not t.guard or t.guard(self.ctx) then
                return true
            end
        end
    end
    return false
end

function FSM:go(to)
    if not self:can(to) then
        return false, string.format("illegal %s->%s", self.state, to)
    end
    self.last, self.state, self.time = self.state, to, 0
    return true
end

function FSM:force(to)
    self.last, self.state, self.time = self.state, to, 0
end

function FSM:tick(dt)
    self.time = self.time + dt
    local st = self.def.states[self.state]
    if st and st.timeout and self.time >= st.timeout and st.on_timeout then
        local ok = self:go(st.on_timeout)
        if ok then return st.on_timeout end
    end
    return nil
end

function FSM:save()
    return { state = self.state, time = self.time, last = self.last }
end

function FSM:restore(s)
    self.state, self.time, self.last = s.state, s.time, s.last or s.state
end

return FSM
