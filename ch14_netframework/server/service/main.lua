-- main.lua — skynet 启动入口
local skynet = require "skynet"

skynet.start(function()
    skynet.error("[p03] netframework test server starting")
    local gate = skynet.newservice("gate")
    local conf = {
        address = skynet.getenv("gate_address") or "0.0.0.0",
        port = tonumber(skynet.getenv("gate_port")) or 9000,
        maxclient = tonumber(skynet.getenv("maxclient")) or 1024,
    }
    skynet.call(gate, "lua", "open", conf)
    skynet.error(string.format("[p03] gate listening on %s:%d", conf.address, conf.port))

    -- WebSocket 网关（ws://，小游戏/WebGL 端入口）
    local ws_port = tonumber(skynet.getenv("ws_port")) or 9001
    skynet.newservice("wsgate")
    skynet.error(string.format("[p03] websocket gateway on port %d", ws_port))
end)
