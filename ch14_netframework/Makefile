# ch14_netframework — 客户端网络底座真实测试
#
# 架构：
#   server/   → skynet Lua 网关（WSL 运行，TCP 9000 + WS 9001）
#   client/   → Unity 2021.3 工程（Assets/NetFramework/）
#   proto/    → .proto 协议定义
#   tools/    → protoc + WebSocket 测试脚本
#
# 用法（在 WSL 里执行：make 在 Git Bash 里没有，Unity 与 skynet 都在 Windows 侧）：
#   cd /mnt/c/workspaces/bookskynet/ch14_netframework
#   make gen-proto   — 生成 C# 协议代码到 Unity Assets
#   make server      — 启动 skynet 服务端（阻塞，需另开一个终端）
#   make test        — Unity batchmode 端到端测试（真实连服务端），结果写 test-results/unity-e2e.txt
#   make test-ws     — Python WebSocket 协议测试（纯标准库，python3 即可，无需装包）
#   make stop        — 停掉 9000/9001 上的服务端
#   make verify      — 一键：检查服务端 + 跑全部测试
#
# 注意：Unity.exe 是 Windows 程序，-projectPath 必须给 C:/ 形式的 Windows 路径；
# 而 Unity.exe 自身要从 /mnt/c 进，所以下面 Windows 路径与 WSL 路径各留一份。

.PHONY: gen-proto server test test-ws stop verify clean

WIN_ROOT ?= C:/workspaces/bookskynet/ch14_netframework
MNT_ROOT ?= /mnt/c/workspaces/bookskynet/ch14_netframework
UNITY    ?= /mnt/c/Program Files/Unity/Hub/Editor/2021.3.15f1c1/Editor/Unity.exe
PYTHON   ?= python3

PROJ := $(WIN_ROOT)/client
RES  := $(WIN_ROOT)/test-results

gen-proto:
	@mkdir -p client/Assets/NetFramework/Proto/Generated
	tools/protoc/protoc.exe --proto_path=proto --csharp_out=client/Assets/NetFramework/Proto/Generated proto/game.proto
	@echo "[OK] 协议代码已生成到 Unity Assets"

server:
	@echo "启动 skynet 服务端（TCP 9000 + WS 9001）..."
	cd $(MNT_ROOT)/server && exec ../../skynet/skynet conf/skynet.conf

test:
	"$(UNITY)" -batchmode -quit -nographics \
	  -projectPath "$(PROJ)" \
	  -logFile "$(RES)/unity-compile.log" \
	  -executeMethod UnityNetFramework.Editor.NetFrameworkUnityTest.Run

test-ws:
	@$(PYTHON) tools/ws_test.py

stop:
	@pkill -f '[s]kynet conf/skynet\.conf' 2>/dev/null && echo "已停止服务端" || echo "服务端未运行"

verify:
	@ss -tln 2>/dev/null | grep -q ':9000' || (echo "服务端未启动，请先 make server"; exit 1)
	$(MAKE) test
	$(MAKE) test-ws

clean:
	rm -rf client/Library client/Temp client/obj client/Bin
	rm -f server/p03.log