-- bt.lua —— 反应式行为树（每 tick 从根重估，不在节点里存生命周期状态）
local M = { SUCCESS = "success", FAILURE = "failure", RUNNING = "running" }

local Node = {}
Node.__index = Node

local function new(t, name, children, fn, extra)
    local n = setmetatable({ type = t, name = name, children = children or {}, fn = fn }, Node)
    if extra then for k, v in pairs(extra) do n[k] = v end end
    return n
end

function M.cond(name, fn) return new("cond", name, nil, fn) end
function M.action(name, fn) return new("action", name, nil, fn) end
function M.selector(children) return new("selector", "?", children) end
function M.sequence(children) return new("sequence", "->", children) end
function M.inverter(child) return new("inverter", "!", { child }) end

function M.wait(seconds, child)
    return new("wait", "wait", { child }, nil, { seconds = seconds })
end

function M.tick(n, ctx)
    local t = n.type
    if t == "cond" or t == "action" then
        return n.fn(ctx) and M.SUCCESS or M.FAILURE
    elseif t == "selector" then
        for i = 1, #n.children do
            local s = M.tick(n.children[i], ctx)
            if s ~= M.FAILURE then return s end
        end
        return M.FAILURE
    elseif t == "sequence" then
        for i = 1, #n.children do
            local s = M.tick(n.children[i], ctx)
            if s ~= M.SUCCESS then return s end
        end
        return M.SUCCESS
    elseif t == "inverter" then
        local s = M.tick(n.children[1], ctx)
        if s == M.SUCCESS then return M.FAILURE end
        if s == M.FAILURE then return M.SUCCESS end
        return s
    elseif t == "wait" then
        local key = n
        ctx.timers[key] = (ctx.timers[key] or 0) + ctx.dt
        if ctx.timers[key] < n.seconds then return M.RUNNING end
        ctx.timers[key] = 0
        return M.tick(n.children[1], ctx)
    end
    return M.FAILURE
end

-- 由 JSON 描述构建：节点 type + name，名字映射到注册表里的条件/动作
function M.build(spec, registry)
    local t = spec.type
    if t == "selector" or t == "sequence" then
        local children = {}
        for i = 1, #spec.children do
            children[i] = M.build(spec.children[i], registry)
        end
        return t == "selector" and M.selector(children) or M.sequence(children)
    elseif t == "cond" then
        local fn = assert(registry.conds[spec.name], "unknown cond " .. tostring(spec.name))
        return M.cond(spec.name, fn)
    elseif t == "action" then
        local fn = assert(registry.actions[spec.name], "unknown action " .. tostring(spec.name))
        return M.action(spec.name, fn)
    elseif t == "inverter" then
        return M.inverter(M.build(spec.children[1], registry))
    end
    error("unknown node type " .. tostring(t))
end

return M
