-- pbwire.lua — 标准 Protobuf wire format 编解码（Lua 5.3+，不依赖第三方库）
--
-- 只实现我们协议用到的三种字段类型：
--   varint   (wire type 0)  -> int32 / int64 / bool / enum
--   length-delimited (2)    -> string / bytes / embedded message
--   fixed32  (5)            -> float（可选）
--
-- 目的：让 skynet 服务端直接用标准 protobuf 与 C# Google.Protobuf 互通，
--       避免引入 sproto 造成两套协议体系。

local M = {}

-- skynet 用 Lua 5.4，直接使用位运算操作符
local function band(a, b) return a & b end
local function bor(a, b) return a | b end
local function rshift(a, n) return a >> n end
local function lshift(a, n) return a << n end

-- ========== varint ==========
function M.encode_varint(v)
    local out = {}
    v = math.tointeger(v) or 0
    -- 负数按 64 位补码处理
    if v < 0 then v = v + 0x10000000000000000 end
    while v >= 0x80 do
        out[#out + 1] = string.char(bor(band(v, 0x7f), 0x80))
        v = rshift(v, 7)
    end
    out[#out + 1] = string.char(v)
    return table.concat(out)
end

function M.decode_varint(data, pos)
    local result = 0
    local shift = 0
    local byte
    repeat
        if pos > #data then error("varint 越界") end
        byte = string.byte(data, pos)
        pos = pos + 1
        result = bor(result, lshift(band(byte, 0x7f), shift))
        shift = shift + 7
        if shift > 63 then error("varint 过长") end
    until band(byte, 0x80) == 0
    -- 还原负数
    if result >= 0x8000000000000000 then result = result - 0x10000000000000000 end
    return result, pos
end

-- ========== 字段编码 ==========
local function tag(field, wire)
    return M.encode_varint(bor(lshift(field, 3), wire))
end

function M.encode_int32(field, value)
    return tag(field, 0) .. M.encode_varint(value)
end

function M.encode_string(field, value)
    value = value or ""
    return tag(field, 2) .. M.encode_varint(#value) .. value
end

function M.encode_message(field, bytes)
    return tag(field, 2) .. M.encode_varint(#bytes) .. bytes
end

-- ========== 字段解码 ==========
function M.decode_fields(data)
    local fields = {}
    local pos = 1
    while pos <= #data do
        local key, wire
        key, pos = M.decode_varint(data, pos)
        wire = band(key, 7)
        local field = rshift(key, 3)

        if wire == 0 then
            local value
            value, pos = M.decode_varint(data, pos)
            fields[field] = value
        elseif wire == 2 then
            local len
            len, pos = M.decode_varint(data, pos)
            fields[field] = data:sub(pos, pos + len - 1)
            pos = pos + len
        elseif wire == 5 then
            fields[field] = data:sub(pos, pos + 3)
            pos = pos + 4
        elseif wire == 1 then
            fields[field] = data:sub(pos, pos + 7)
            pos = pos + 8
        else
            error("不支持的 wire type: " .. wire)
        end
    end
    return fields
end

function M.as_string(v) return v or "" end
function M.as_int(v) return v or 0 end

return M
