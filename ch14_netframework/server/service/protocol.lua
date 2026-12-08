-- protocol.lua — 协议处理公共模块（TCP 网关与 WebSocket 网关共用）
-- 同一份业务逻辑，两种传输层，证明"业务与传输解耦"的设计。
local skynet = require "skynet"
local pb = require "pbwire"

local M = {}

-- 统计
local stats = { recv = 0, sent = 0, logins = 0, echoes = 0 }
M.stats = stats

local function pack(msg_id, body)
    return string.pack("<I2I4", msg_id, #body) .. body
end

local function decode_login_req(body)
    local f = pb.decode_fields(body)
    return { account = pb.as_string(f[1]), password = pb.as_string(f[2]) }
end

local function encode_login_resp(result, message, player_id, nick, level)
    local player = pb.encode_int32(1, player_id)
                 .. pb.encode_string(2, nick)
                 .. pb.encode_int32(3, level)
    return pb.encode_int32(1, result)
        .. pb.encode_string(2, message)
        .. pb.encode_message(3, player)
end

local function decode_echo_req(body)
    local f = pb.decode_fields(body)
    return { text = pb.as_string(f[1]), seq = pb.as_int(f[2]) }
end

local function encode_echo_resp(text, seq)
    return pb.encode_string(1, text) .. pb.encode_int32(2, seq)
end

--- 处理一条 payload（[msgId:2][len:4][body]），返回响应 payload 列表
function M.handle_payload(payload, transport_tag)
    local responses = {}
    local pos = 1
    while pos + 6 <= #payload do
        local msg_id, body_len = string.unpack("<I2I4", payload, pos)
        pos = pos + 6
        if body_len < 0 or pos + body_len - 1 > #payload then
            skynet.error(string.format("[%s] 非法包长度 id=%d len=%d", transport_tag, msg_id, body_len))
            break
        end
        local body = payload:sub(pos, pos + body_len - 1)
        pos = pos + body_len
        stats.recv = stats.recv + 1

        if msg_id == 1001 then
            local req = decode_login_req(body)
            stats.logins = stats.logins + 1
            skynet.error(string.format("[%s] LoginReq account=%s", transport_tag, req.account))
            responses[#responses + 1] = pack(1002, encode_login_resp(0, "login ok", 10086, req.account, 42))
        elseif msg_id == 1003 then
            local req = decode_echo_req(body)
            stats.echoes = stats.echoes + 1
            responses[#responses + 1] = pack(1004, encode_echo_resp(req.text, req.seq))
        else
            skynet.error(string.format("[%s] 未知协议号 %d", transport_tag, msg_id))
        end
    end
    for _, out in ipairs(responses) do stats.sent = stats.sent + 1 end
    return responses
end

function M.reset_stats()
    stats.recv, stats.sent, stats.logins, stats.echoes = 0, 0, 0, 0
end

return M
