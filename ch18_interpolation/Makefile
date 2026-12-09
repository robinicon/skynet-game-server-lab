# ch18_interpolation — N05 缓冲插值：Unity 客户端实测
#
# 用法（在 WSL 里执行，Git Bash 没有 make，Unity 装在 Windows 侧）：
#   cd /mnt/c/workspaces/bookskynet/ch18_interpolation
#   make unity     — Unity Editor 里跑 N05 缓冲插值，结果写 test-results/unity-interpolation.txt
#
# Unity.exe 是 Windows 程序，-projectPath / -results 必须给 C:/ 形式路径。

.RECIPEPREFIX = >

WIN_ROOT ?= C:/workspaces/bookskynet/ch18_interpolation
UNITY    ?= /mnt/c/Program Files/Unity/Hub/Editor/2021.3.15f1c1/Editor/Unity.exe

PROJ := $(WIN_ROOT)/client
RES  := $(WIN_ROOT)/test-results

.PHONY: unity

unity:
> "$(UNITY)" -batchmode -quit -nographics \
>   -projectPath "$(PROJ)" \
>   -logFile "$(RES)/unity-interpolation.log" \
>   -executeMethod SeriesClient.Editor.N05InterpRunner.RunBatch \
>   -results "$(RES)/unity-interpolation.txt"