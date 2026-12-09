-- monster_agent.lua —— 单怪 agent：think → intent；FSM 与 BT 同接口、同场景、同行为集
local FSM = require("shared.fsm")
local BT = require("shared.bt")
local I = require("shared.intent")
local BB = require("shared.blackboard")

local M = {}

local def = {
    initial = "idle",
    csv = "config/fsm_mob.csv",
    states = {
        idle = { timeout = 2.0, on_timeout = "patrol" },
        patrol = { timeout = 6.0, on_timeout = "return" },
        seek = { timeout = 4.0, on_timeout = "return" },
        attack = { timeout = 3.0, on_timeout = "seek" },
        flee = { timeout = 4.0, on_timeout = "return" },
        ["return"] = { timeout = 5.0, on_timeout = "idle" },
        stun = {},
    },
}

local function dist2(c)
    if not c.target then return math.huge end
    local dx, dy = c.target.x - c.x, c.target.y - c.y
    return dx * dx + dy * dy
end

local function unit_to(c, tx, ty)
    local dx, dy = tx - c.x, ty - c.y
    local d = math.sqrt(dx * dx + dy * dy)
    if d < 1e-6 then return 0, 0 end
    return dx / d, dy / d
end

local function move_toward(c, tx, ty)
    local dx, dy = unit_to(c, tx, ty)
    return I.move(dx, dy)
end

local function move_away(c)
    if not c.target then return I.idle() end
    local dx, dy = unit_to(c, c.target.x, c.target.y)
    return I.move(-dx, -dy)
end

local function move_patrol(c)
    -- 围绕出生点来回巡逻：id 奇偶决定初始朝向，超出 ±12 单位折返
    local dir = c.patrol_dir or 1
    if c.x > c.spawn_x + 12 then dir = -1 elseif c.x < c.spawn_x - 12 then dir = 1 end
    c.patrol_dir = dir
    return I.move(dir, 0)
end

-- ---------------- FSM 实现 ----------------
local FsmAgent = {}
FsmAgent.__index = FsmAgent

function M.new_fsm(ctx)
    local self = setmetatable({ ctx = ctx, fsm = FSM.new(def, ctx), kind = "fsm" }, FsmAgent)
    return self
end

function FsmAgent:refresh()
    local c = self.ctx
    c.target_visible = c.target ~= nil
    c.in_range = c.target ~= nil and dist2(c) <= c.attack_range * c.attack_range
    c.low_hp = c.hp <= c.hp_max * 0.3
    c.stunned = c.stun_t > 0
    c.skill_ready = c.atk_cd <= 0
    c.patrol_timeout = c.patrol_t >= 2.0
    local sx, sy = c.x - c.spawn_x, c.y - c.spawn_y
    c.at_spawn = sx * sx + sy * sy < 0.25
end

function FsmAgent:think(dt)
    local c = self.ctx
    c.dt = dt
    self:refresh()

    if c.stunned then
        if self.fsm.state ~= "stun" then self.fsm:go("stun") end
        return I.idle()
    end
    if self.fsm.state == "stun" then
        local back = self.fsm.last ~= "stun" and self.fsm.last or "idle"
        self.fsm:go(back)
    end

    self.fsm:tick(dt)
    local st = self.fsm.state

    if st == "idle" then
        if c.low_hp then self.fsm:go("flee"); return move_away(c) end
        if c.target_visible then self.fsm:go("seek"); return I.idle() end
        return I.idle()
    elseif st == "patrol" then
        if c.low_hp then self.fsm:go("flee"); return move_away(c) end
        if c.target_visible then self.fsm:go("seek"); return I.idle() end
        return move_patrol(c)
    elseif st == "seek" then
        if c.low_hp then self.fsm:go("flee"); return move_away(c) end
        if c.in_range then self.fsm:go("attack"); return I.idle() end
        if not c.target_visible then return I.idle() end
        return move_toward(c, c.target.x, c.target.y)
    elseif st == "attack" then
        if c.low_hp then self.fsm:go("flee"); return move_away(c) end
        if not c.in_range then self.fsm:go("seek"); return I.idle() end
        if c.skill_ready then return I.attack(c.target.id) end
        return I.idle()
    elseif st == "flee" then
        if c.hp > c.hp_max * 0.5 then self.fsm:go("return"); return I.idle() end
        return move_away(c)
    elseif st == "return" then
        if c.target_visible and not c.low_hp then self.fsm:go("seek"); return I.idle() end
        if c.at_spawn then self.fsm:go("idle"); return I.idle() end
        return move_toward(c, c.spawn_x, c.spawn_y)
    end
    return I.idle()
end

function FsmAgent:save()
    return { fsm = self.fsm:save(), kind = "fsm" }
end

function FsmAgent:restore(s)
    self.fsm:restore(s.fsm)
end

-- ---------------- BT 实现（反应式，全树每 tick 从根重估） ----------------
local BtAgent = {}
BtAgent.__index = BtAgent

local function registry()
    local r = { conds = {}, actions = {} }
    r.conds.stunned = function(c) return c.stun_t > 0 end
    r.conds.low_hp = function(c) return c.hp <= c.hp_max * 0.3 end
    r.conds.in_range = function(c)
        return c.target ~= nil and dist2(c) <= c.attack_range * c.attack_range
    end
    r.conds.skill_ready = function(c) return c.atk_cd <= 0 end
    r.conds.has_target = function(c) return c.target ~= nil end
    r.conds.patrol_timeout = function(c) return c.patrol_t >= 2.0 end

    r.actions.do_stun = function(c) c.intent = I.idle(); return true end
    r.actions.flee = function(c) c.intent = move_away(c); return true end
    r.actions.attack = function(c) c.intent = I.attack(c.target and c.target.id); return true end
    r.actions.approach_or_hold = function(c)
        if c.target and dist2(c) <= c.attack_range * c.attack_range then
            c.intent = I.idle()
        else
            c.intent = move_toward(c, c.target.x, c.target.y)
        end
        return true
    end
    r.actions.patrol = function(c) c.intent = move_patrol(c); return true end
    r.actions.idle = function(c) c.intent = I.idle(); return true end
    return r
end

local shared_tree = nil
local shared_registry = nil

function M.build_tree(json_path)
    if not shared_tree then
        shared_registry = registry()
        shared_tree = BT.build(require("shared.json").load(json_path), shared_registry)
    end
    return shared_tree
end

function M.new_bt(ctx, tree)
    return setmetatable({
        ctx = ctx,
        tree = tree or M.build_tree("config/bt_boss.json"),
        kind = "bt",
        bb = BB.new(),
    }, BtAgent)
end

function BtAgent:think(dt)
    local c = self.ctx
    c.dt = dt
    self.bb.stunned = c.stun_t > 0
    BT.tick(self.tree, c)
    return c.intent or I.idle()
end

-- ---------------- 挂机输入守卫（服务端权威侧） ----------------
local Guard = {}
Guard.__index = Guard

function M.new_guard(cfg)
    cfg = cfg or {}
    return setmetatable({
        speed = cfg.speed or 3.0,
        teleport = cfg.teleport or 50.0,
        max_inputs = cfg.max_inputs or 20,
        window = cfg.window or 1.0,
        tokens = cfg.max_inputs or 20,
        cd = {},
    }, Guard)
end

function Guard:allow_move(state, nx, ny, dt)
    local dx, dy = nx - state.x, ny - state.y
    local d = math.sqrt(dx * dx + dy * dy)
    if d > self.teleport then return false, "teleport" end
    if d > self.speed * dt * 1.15 + 0.01 then return false, "speed" end
    return true
end

function Guard:allow_skill(state, skill_id, now)
    local left = (self.cd[skill_id] or 0) - now
    if left > 0 then return false, "cooldown" end
    return true
end

function Guard:allow_rate(now)
    local refill = (now - (self.last or now)) * (self.max_inputs / self.window)
    self.tokens = math.min(self.max_inputs, self.tokens + refill)
    self.last = now
    if self.tokens < 1 then return false, "flood" end
    self.tokens = self.tokens - 1
    return true
end

return M
