# ch19_gc — 服务端对象池 + 客户端 GC 实测
#
# 架构：
#   server/   → Skynet Lua：共享业务对象池（shared/pool.lua）+ 59 项断言（test/test_pool.lua）
#   client/   → Unity 2021.3 工程：GC 计量（Assets/SeriesClient/Gc）+ 复用 N01 的 NetFramework 组包/路由
#   proto/    → 协议定义（与 N01 同一份 game.proto）
#
# 用法（在 WSL 里执行：make 在 Git Bash 里没有，Unity 与 skynet 都在 Windows 侧）：
#   cd /mnt/c/workspaces/bookskynet/ch19_gc
#   make test      — 服务端对象池 59 项断言（skynet），结果写 test-results/pool-bench.txt
#   make unity-gc  — Unity Editor 内跑 GC 用例，结果写 test-results/unity-gc.txt
#   make player    — 打 StandaloneWindows64 player 并跑同一用例，结果写 test-results/unity-gc-player.txt
#   make clean     — 清掉编辑器缓存与产物（不删入库的 test-results）
#
# 连跑留档：结果文件名可以覆盖，跑几次就留几份
#   make unity-gc GC_OUT=$(RES)/unity-gc-run2.txt
#   make player   PL_OUT=$(RES)/unity-gc-player-run2.txt
#
# 注意：Unity.exe 是 Windows 程序，-projectPath / -results 必须给 C:/ 形式的 Windows 路径；
# 而 Unity.exe 自身要从 /mnt/c 进，所以下面 Windows 路径与 WSL 路径各留一份。

.PHONY: test unity-gc player clean

# Windows 侧路径（传给 Unity.exe）
WIN_ROOT ?= C:/workspaces/bookskynet/ch19_gc
PROJ     := $(WIN_ROOT)/client
RES      := $(WIN_ROOT)/test-results

# WSL 侧路径（给 make 自己用）
MNT_ROOT ?= /mnt/c/workspaces/bookskynet/ch19_gc
UNITY    ?= /mnt/c/Program Files/Unity/Hub/Editor/2021.3.15f1c1/Editor/Unity.exe

# 结果文件（可覆盖，用于连跑留档）
GC_OUT ?= $(RES)/unity-gc.txt
PL_OUT ?= $(RES)/unity-gc-player.txt

test:
	cd $(MNT_ROOT)/server && ../../skynet/skynet conf/skynet.conf > ../test-results/pool-bench.txt 2>&1; \
	  echo "exit=$$?"; tail -2 ../test-results/pool-bench.txt

unity-gc:
	"$(UNITY)" -batchmode -quit -nographics \
	  -projectPath "$(PROJ)" \
	  -logFile "$(RES)/unity-gc.log" \
	  -executeMethod SeriesClient.Editor.N06GcRunner.RunBatch \
	  -results "$(GC_OUT)"

player:
	"$(UNITY)" -batchmode -quit -nographics \
	  -projectPath "$(PROJ)" \
	  -executeMethod SeriesClient.Editor.N06PlayerBuilder.Build \
	  -logFile "$(RES)/build-n06.log"
	"$(MNT_ROOT)/client/Build/N06Gc/N06Gc.exe" -batchmode -nographics \
	  -logFile "$(RES)/run-n06.log" \
	  -results "$(PL_OUT)"

clean:
	rm -rf client/Library client/Temp client/obj client/Build
	rm -f server/pool.log