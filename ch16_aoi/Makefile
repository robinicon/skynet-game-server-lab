# ch16_aoi — AOI 裁剪：客户端 Unity 工程 + 离线基准
#
# 用法（在 WSL 里执行；make 只有 Git Bash 侧有，Unity 与 dotnet 装在 Windows 侧）：
#   cd /mnt/c/workspaces/bookskynet/ch16_aoi
#   make bench    — 服务端口径的九宫格基准（bench/，net8.0），写 test-results/aoi-bench.txt
#   make console  — 控制台版客户端复跑（client-console/，net8.0），写 test-results/aoi-client.txt
#   make unity    — Unity Editor 内跑 N03 客户端实测，写 test-results/unity-aoi.txt
#
# Unity.exe 是 Windows 程序，-projectPath / -results 必须给 C:/ 形式路径，
# 但 Unity.exe 自身要从 /mnt/c 进，所以下面 Windows 路径与 WSL 路径各留一份。

.RECIPEPREFIX = >
WIN_ROOT ?= C:/workspaces/bookskynet/ch16_aoi
MNT_ROOT ?= /mnt/c/workspaces/bookskynet/ch16_aoi
UNITY    ?= /mnt/c/Program Files/Unity/Hub/Editor/2021.3.15f1c1/Editor/Unity.exe

PROJ := $(WIN_ROOT)/client
RES  := $(WIN_ROOT)/test-results

.PHONY: bench console unity clean

bench:
> cd bench && dotnet run -c Release

console:
> cd client-console && dotnet run -c Release

unity:
> "$(UNITY)" -batchmode -quit -nographics \
>   -projectPath "$(PROJ)" \
>   -logFile "$(RES)/unity-aoi.log" \
>   -executeMethod SeriesClient.Editor.N03AoiRunner.RunBatch \
>   -results "$(RES)/unity-aoi.txt"

clean:
> rm -f test-results/unity-aoi.log