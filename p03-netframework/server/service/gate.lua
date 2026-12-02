-- gate.lua — p03-netframework 的 skynet TCP 网关（snax.gateserver）
--
-- 包格式（与客户端 C# PacketCodec 完全一致）：
--   [ 协议号 2 字节小端 ][ 消息体长度 4 字节小端 ][ 消息体 N 字节 ]
--
-- 职责：
--   1. 接收 LoginReq（msgId=1001），解析 protobuf，返回 LoginResp（msgId=1002）
--   2. 接收 EchoReq（msgId=1003），原样回 EchoResp（msgId=1004），用于吞吐/粘包测试
--   3. 统计收发包数与字节数，供测试断言

local skynet     = require "skynet"
local gateserver = require "snax.gateserver"
local netpack    = require "skynet.netpack"
local socketdriver = require "skynet.socketdriver"
local pb         = require "pbwire"

local CMD = {}

-- 统计信息（供测试查询）
local stats = { recv = 0, sent = 0, recv_bytes = 0, sent_bytes = 0, logins = 0, echoes = 0 }

-- 组包：netpack 2字节长度前缀 + 协议号 + 长度 + body，小端序
-- netpack.pack 负责加 2 字节大端长度前缀，与客户端 PacketCodec 对齐
local function pack(msg_id, body)
    return string.pack("<I2I4", msg_id, #body) .. body
end

-- 拆出消息体字段（protobuf wire format）
local function decode_login_req(body)
    local f = pb.decode_fields(body)
    return {
        account  = pb.as_string(f[1]),
        password = pb.as_string(f[2]),
    }
end

-- 编码 LoginResp: result=1(field1), message=2(field2), player=3(field3, embedded)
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

local handler = {}

function handler.connect(fd)
    skynet.error("[p03] client connect fd=" .. fd)
    gateserver.openclient(fd)
end

function handler.disconnect(fd)
    skynet.error("[p03] client disconnect fd=" .. fd)
end

function handler.message(fd, msg, sz)
    -- netpack 已去掉外层 2 字节长度前缀，msg 是本框架的 payload
    local payload = netpack.tostring(msg, sz)
    stats.recv = stats.recv + 1
    stats.recv_bytes = stats.recv_bytes + #payload

    -- 按 [msgId:2][len:4][body] 拆包（可能粘包，循环处理）
    local pos = 1
    while pos + 6 <= #payload do
        local msg_id, body_len = string.unpack("<I2I4", payload, pos)
        pos = pos + 6

        if body_len < 0 or pos + body_len - 1 > #payload then
            skynet.error(string.format("[gate] 非法包长度 msg_id=%d len=%d", msg_id, body_len))
            return
        end

        local body = payload:sub(pos, pos + body_len - 1)
        pos = pos + body_len

        if msg_id == 1001 then
            -- LoginReq
            local req = decode_login_req(body)
            stats.logins = stats.logins + 1
            skynet.error(string.format("[gate] LoginReq account=%s", req.account))
            local resp = encode_login_resp(0, "login ok", 10086, req.account, 42)
            local out = pack(1002, resp)
            socketdriver.send(fd, netpack.pack(out))
            stats.sent = stats.sent + 1
            stats.sent_bytes = stats.sent_bytes + #out

        elseif msg_id == 1003 then
            -- EchoReq
            local req = decode_echo_req(body)
            stats.echoes = stats.echoes + 1
            local resp = encode_echo_resp(req.text, req.seq)
            local out = pack(1004, resp)
            socketdriver.send(fd, netpack.pack(out))
            stats.sent = stats.sent + 1
            stats.sent_bytes = stats.sent_bytes + #out

        else
            skynet.error(string.format("[gate] 未知协议号 %d", msg_id))
        end
    end
end

function CMD.stats()
    return stats
end

function CMD.reset_stats()
    stats.recv, stats.sent, stats.recv_bytes, stats.sent_bytes = 0, 0, 0, 0
    stats.logins, stats.echoes = 0, 0
end

gateserver.start(handler)
