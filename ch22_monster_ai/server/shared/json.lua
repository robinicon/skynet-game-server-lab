-- json.lua —— 够用的 JSON 解码，只服务于 bt_boss.json（对象/数组/字符串/数字/布尔/null）
local M = {}

local function skip_ws(s, i)
    while true do
        local c = s:sub(i, i)
        if c == " " or c == "\t" or c == "\n" or c == "\r" then i = i + 1 else return i end
    end
end

local parse_value

local function parse_string(s, i)
    local out = {}
    i = i + 1
    while true do
        local c = s:sub(i, i)
        if c == "" then error("unterminated string") end
        if c == '"' then return table.concat(out), i + 1 end
        if c == "\\" then
            local n = s:sub(i + 1, i + 1)
            local map = { ['"'] = '"', ["\\"] = "\\", ["/"] = "/", b = "\b", f = "\f", r = "\r", t = "\t", n = "\n" }
            out[#out + 1] = map[n] or n
            i = i + 2
        else
            out[#out + 1] = c
            i = i + 1
        end
    end
end

local function parse_number(s, i)
    local start = i
    while s:sub(i, i):match("[%-%+%d%.eE]") do i = i + 1 end
    return tonumber(s:sub(start, i - 1)), i
end

local function parse_array(s, i)
    local t = {}
    i = skip_ws(s, i + 1)
    if s:sub(i, i) == "]" then return t, i + 1 end
    while true do
        local v
        v, i = parse_value(s, i)
        t[#t + 1] = v
        i = skip_ws(s, i)
        local c = s:sub(i, i)
        i = i + 1
        if c == "]" then return t, i end
        if c ~= "," then error("bad array at " .. i) end
    end
end

local function parse_object(s, i)
    local t = {}
    i = skip_ws(s, i + 1)
    if s:sub(i, i) == "}" then return t, i + 1 end
    while true do
        local k
        k, i = parse_string(s, skip_ws(s, i))
        i = skip_ws(s, i)
        if s:sub(i, i) ~= ":" then error("expected : at " .. i) end
        local v
        v, i = parse_value(s, i + 1)
        t[k] = v
        i = skip_ws(s, i)
        local c = s:sub(i, i)
        i = i + 1
        if c == "}" then return t, i end
        if c ~= "," then error("bad object at " .. i) end
    end
end

parse_value = function(s, i)
    i = skip_ws(s, i)
    local c = s:sub(i, i)
    if c == '"' then return parse_string(s, i) end
    if c == "{" then return parse_object(s, i) end
    if c == "[" then return parse_array(s, i) end
    if c == "t" and s:sub(i, i + 3) == "true" then return true, i + 4 end
    if c == "f" and s:sub(i, i + 4) == "false" then return false, i + 5 end
    if c == "n" and s:sub(i, i + 3) == "null" then return nil, i + 4 end
    return parse_number(s, i)
end

function M.decode(s)
    local v = parse_value(s, 1)
    return v
end

function M.load(path)
    local f = assert(io.open(path, "rb"))
    local s = f:read("*a")
    f:close()
    return M.decode(s)
end

return M
