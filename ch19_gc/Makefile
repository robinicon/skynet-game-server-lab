# ch19_gc — 服务端对象池 + 客户端 GC 实测
#
# 架构：
#   server/   → Skynet Lua：共享业务对象池（shared/pool.lua）+ 59 项断言（test/test_pool.lua）
#   client/   → Unity 2021.3 工程：GC 计量（Assets/SeriesClient/Gc）+ 复用 N01 的 NetFramework 组包/路由
#   proto/    → 协议定义（与 N01 同一份 game.proto）
#
# 用法：
#   make test      — 服务端对象池 59 项断言（WSL + skynet），结果写 test-results/pool-bench.txt
#   make unity-gc  — Unity Editor 内跑 GC 用例，结果写 test-results/unity-gc.txt
#   make player    — 打 StandaloneWindows64 player 并跑同一用例，结果写 test-results/unity-gc-player.txt
#   make clean     — 清掉编辑器缓存与运行日志（不删入库的 test-results）

.PHONY: test unity-gc player clean

UNITY := /c/Program Files/Unity/Hub/Editor/2021.3.15f1c1/Editor/Unity.exe
PROJ  := C:/workspaces/bookskynet/ch19_gc/client
RES   := C:/workspaces/bookskynet/ch19_gc/test-results

test:
	wsl -e sh -c "cd /mnt/c/workspaces/bookskynet/ch19_gc/server && ../../skynet/skynet conf/skynet.conf > ../test-results/pool-bench.txt 2>&1; echo exit=$$?; tail -2 ../test-results/pool-bench.txt"

unity-gc:
	"$(UNITY)" -batchmode -quit -nographics \
	  -projectPath "$(PROJ)" \
	  -logFile "$(RES)/unity-gc.log" \
	  -executeMethod SeriesClient.Editor.N06GcRunner.RunBatch \
	  -results "$(RES)/unity-gc.txt"

player:
	"$(UNITY)" -batchmode -quit -nographics \
	  -projectPath "$(PROJ)" \
	  -executeMethod SeriesClient.Editor.N06PlayerBuilder.Build \
	  -logFile "$(RES)/build-n06.log"
	"$(PROJ)/Build/N06Gc/N06Gc.exe" -batchmode -nographics \
	  -logFile "$(RES)/run-n06.log" \
	  -results "$(RES)/unity-gc-player.txt"

clean:
	rm -rf client/Library client/Temp client/obj client/Build
	rm -f server/pool.log