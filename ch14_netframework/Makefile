# ch14_netframework — 客户端网络底座真实测试
#
# 架构：
#   server/   → skynet Lua 网关（WSL 运行，TCP 9000 + WS 9001）
#   client/   → Unity 2021.3 工程（Assets/NetFramework/）
#   proto/    → .proto 协议定义
#   tools/    → protoc + WebSocket 测试脚本
#
# 用法：
#   make gen-proto   — 生成 C# 协议代码到 Unity Assets
#   make server      — 启动 skynet 服务端（WSL，需另开终端）
#   make test        — Unity batchmode 端到端测试（真实连服务端）
#   make test-ws     — Python WebSocket 协议测试
#   make stop        — 停止服务端
#   make verify      — 一键：检查服务端 + 跑全部测试

.PHONY: gen-proto server test test-ws stop verify clean

UNITY := /c/Program Files/Unity/Hub/Editor/2021.3.15f1c1/Editor/Unity.exe
SERVER_PID := $(shell wsl -e sh -c "ss -tlnp 2>/dev/null | grep 9000" 2>/dev/null | grep -o 'pid=[0-9]*' | head -1 | cut -d= -f2)

gen-proto:
	@mkdir -p client/Assets/NetFramework/Proto/Generated
	tools/protoc/protoc.exe --proto_path=proto --csharp_out=client/Assets/NetFramework/Proto/Generated proto/game.proto
	@echo "[OK] 协议代码已生成到 Unity Assets"

server:
	@echo "启动 skynet 服务端（TCP 9000 + WS 9001）..."
	wsl -e sh -c "cd /mnt/c/workspaces/bookskynet/ch14_netframework/server && exec ../../skynet/skynet conf/skynet.conf"

test:
	"$(UNITY)" -batchmode -quit -nographics \
	  -projectPath "C:/workspaces/bookskynet/ch14_netframework/client" \
	  -logFile "C:/workspaces/bookskynet/ch14_netframework/test-results/unity-compile.log" \
	  -executeMethod UnityNetFramework.Editor.NetFrameworkUnityTest.Run

test-ws:
	python tools/ws_test.py

stop:
	@if [ -n "$(SERVER_PID)" ]; then wsl -e sh -c "kill -9 $(SERVER_PID)"; echo "已停止 pid=$(SERVER_PID)"; else echo "服务端未运行"; fi

verify:
	@echo "=== 检查服务端 ==="
	@wsl -e sh -c "ss -tlnp 2>/dev/null | grep 9000" || (echo "服务端未启动，请先 make server"; exit 1)
	$(MAKE) test
	$(MAKE) test-ws

clean:
	rm -rf client/Library client/Temp client/obj client/Bin
	rm -f server/p03.log
