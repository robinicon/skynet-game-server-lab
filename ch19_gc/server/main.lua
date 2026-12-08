-- main.lua — ch19 启动入口
--
-- 只做一件事：拉起 test_pool 服务，调一次 run，打印总数并按结果设置退出码。
-- 用法（WSL，在 server/ 目录下）：
--   ../../skynet/skynet conf/skynet.conf 2>&1 | tee ../test-results/pool-bench.txt
--
-- 退出码 0 = 全部断言通过，1 = 有 FAIL 或服务崩溃。

local skynet = require "skynet"

local TEST_SERVICE = "test_pool"

skynet.start(function()
    skynet.error(string.format("[main] launching test: %s", TEST_SERVICE))

    local svc = skynet.newservice(TEST_SERVICE)
    local ok, res = pcall(skynet.call, svc, "lua", "run")
    if not ok then
        local msg = string.format("[main] test %s crashed: %s", TEST_SERVICE, tostring(res))
        skynet.error(msg)
        io.stderr:write(msg .. "\n")
        io.stderr:flush()
        os.exit(1)
    end

    local pass = (type(res) == "table") and (res.pass or 0) or 0
    local fail = (type(res) == "table") and (res.fail or 0) or 0

    io.write(string.format("\n=== TOTAL: %d PASS, %d FAIL ===\n", pass, fail))
    io.flush()
    os.exit(fail > 0 and 1 or 0)
end)