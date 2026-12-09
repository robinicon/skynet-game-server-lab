# ch21_render — N08 实例矩阵准备：Unity 客户端实测
#
# 用法（在 WSL 里执行，Git Bash 没有 make，Unity 装在 Windows 侧）：
#   cd /mnt/c/workspaces/bookskynet/ch21_render
#   make unity     — Unity Editor 里跑 N08 实例矩阵准备，结果写 test-results/unity-render.txt
#
# Unity.exe 是 Windows 程序，-projectPath / -results 必须给 C:/ 形式路径。

.RECIPEPREFIX = >

WIN_ROOT ?= C:/workspaces/bookskynet/ch21_render
UNITY    ?= /mnt/c/Program Files/Unity/Hub/Editor/2021.3.15f1c1/Editor/Unity.exe

PROJ := $(WIN_ROOT)/client
RES  := $(WIN_ROOT)/test-results

.PHONY: unity

unity:
> "$(UNITY)" -batchmode -quit -nographics \
>   -projectPath "$(PROJ)" \
>   -logFile "$(RES)/unity-render.log" \
>   -executeMethod SeriesClient.Editor.N08RenderRunner.RunBatch \
>   -results "$(RES)/unity-render.txt"