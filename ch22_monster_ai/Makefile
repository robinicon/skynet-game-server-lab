# ch22_monster_ai — 怪物 AI：服务端 Lua（FSM / 行为树 / 感知 / 黑板 / AI Director）+ Unity 客户端实测
#
# 用法（在 WSL 里执行：Git Bash 没有 make，Unity 与 lua 装在 Windows 侧）：
#   cd /mnt/c/workspaces/bookskynet/ch22_monster_ai
#   make test      — 服务端三组断言（FSM 8 + BT 8 + Guard 6 PASS）
#   make bench     — 服务端 1000 怪 × 1000 tick 基准
#   make unity-ai  — Unity Editor 内跑 N09 客户端实测，结果写 test-results/unity-ai.txt
#   make all       — test + bench
#
# 没有名为 lua 的可执行文件时，用 LUA= 指定解释器：
#   make test LUA=/path/to/lua
#
# Unity.exe 是 Windows 程序，-projectPath / -results 必须给 C:/ 形式路径，
# 但 Unity.exe 自身要从 /mnt/c 进，所以下面 Windows 路径与 WSL 路径各留一份。

.RECIPEPREFIX = >
LUA ?= lua

WIN_ROOT ?= C:/workspaces/bookskynet/ch22_monster_ai
MNT_ROOT ?= /mnt/c/workspaces/bookskynet/ch22_monster_ai
UNITY    ?= /mnt/c/Program Files/Unity/Hub/Editor/2021.3.15f1c1/Editor/Unity.exe

PROJ := $(WIN_ROOT)/client
RES  := $(WIN_ROOT)/test-results

.PHONY: test bench unity-ai all clean

test:
> cd server && $(LUA) test/test_fsm.lua
> cd server && $(LUA) test/test_bt.lua
> cd server && $(LUA) test/test_guard.lua

bench:
> cd server && $(LUA) test/bench_ai.lua

unity-ai:
> "$(UNITY)" -batchmode -quit -nographics \
>   -projectPath "$(PROJ)" \
>   -logFile "$(RES)/unity-ai.log" \
>   -executeMethod SeriesClient.Editor.N09AiRunner.RunBatch \
>   -results "$(RES)/unity-ai.txt"

all: test bench

clean:
> rm -f test-results/lua-ai.txt test-results/lua-tests.txt