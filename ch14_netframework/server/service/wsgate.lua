-- wsgate.lua — WebSocket 网关（ws / wss）
-- 与 TCP 网关共用 protocol.lua 的业务处理逻辑，证明传输层可替换。
-- 小游戏 / WebGL 端只能走 WebSocket，iOS/Android 也可用同一入口，
-- 服务端只需一套协议代码即可支持三端。
local skynet    = require "skynet"
local socket    = require "skynet.socket"
local websocket = require "http.websocket"
local proto     = require "protocol"

local MODE = ...

local handler = {}

function handler.connect(id)
    skynet.error("[ws] client connect id=" .. tostring(id))
end

function handler.handshake(id, header, url)
    skynet.error("[ws] handshake id=" .. tostring(id) .. " url=" .. tostring(url))
end

function handler.message(id, msg, msg_type)
    -- WebSocket 是消息协议，一条 msg 就是一个完整 payload，无 netpack 外层长度
    local ok, responses = pcall(proto.handle_payload, msg, "ws")
    if not ok then
        skynet.error("[ws] handle error: " .. tostring(responses))
        return
    end
    for _, out in ipairs(responses) do
        websocket.write(id, out, "binary")
    end
end

function handler.ping(id) end
function handler.pong(id) end
function handler.close(id, code, reason)
    skynet.error("[ws] close id=" .. tostring(id))
end
function handler.error(id)
    skynet.error("[ws] error id=" .. tostring(id))
end

if MODE == "agent" then
    skynet.start(function()
        skynet.dispatch("lua", function(_, _, id, protocol, addr)
            local ok, err = websocket.accept(id, handler, protocol, addr)
            if not ok then skynet.error("[ws] accept error: " .. tostring(err)) end
        end)
    end)
else
    skynet.start(function()
        local port = tonumber(skynet.getenv("ws_port")) or 9001
        local address = skynet.getenv("ws_address") or "0.0.0.0"
        local fd = socket.listen(address, port)
        skynet.error(string.format("[ws] listening on %s:%d", address, port))
        socket.start(fd, function(id, addr)
            local agent = skynet.newservice(SERVICE_NAME, "agent")
            skynet.send(agent, "lua", id, "ws", addr)
        end)
    end)
end
