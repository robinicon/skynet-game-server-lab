using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SeriesClient.Editor
{
    /// <summary>
    /// 把 N03 的客户端打成一个真的 Unity player（StandaloneWindows64）。
    /// 编辑器命令行：
    ///   Unity.exe -batchmode -nographics -projectPath . -executeMethod SeriesClient.Editor.N03PlayerBuilder.Build -logFile build-n03.log
    /// 生成场景 Assets/Scenes/N03Aoi.unity，产物 Build/N03Aoi/N03Aoi.exe。
    /// 运行：
    ///   Build/N03Aoi/N03Aoi.exe -batchmode -nographics -logFile run-n03.log -results ../../ch16_aoi/test-results/unity-aoi-player.txt
    /// 退出码 0 表示全部 PASS。
    /// </summary>
    public static class N03PlayerBuilder
    {
        private const string ScenePath = "Assets/Scenes/N03Aoi.unity";
        private const string PlayerPath = "Build/N03Aoi/N03Aoi.exe";

        [MenuItem("SeriesClient/Build N03 Player")]
        public static void Build()
        {
            int code = 0;
            try
            {
                Directory.CreateDirectory("Assets/Scenes");

                Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                GameObject go = new GameObject("N03SelfTest");
                go.AddComponent<SeriesClient.Aoi.N03AoiSelfTest>();
                EditorSceneManager.SaveScene(scene, ScenePath);
                AssetDatabase.Refresh();

                BuildPlayerOptions opt = new BuildPlayerOptions();
                opt.scenes = new string[] { ScenePath };
                opt.locationPathName = PlayerPath;
                opt.target = BuildTarget.StandaloneWindows64;
                opt.options = BuildOptions.None;

                BuildReport report = BuildPipeline.BuildPlayer(opt);
                BuildSummary s = report.summary;
                Debug.Log(string.Format("[N03Build] result={0} size={1} bytes errors={2} warnings={3} time={4:F1}s",
                    s.result, s.totalSize, s.totalErrors, s.totalWarnings, s.totalTime.TotalSeconds));
                if (s.result != BuildResult.Succeeded) code = 2;
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                code = 1;
            }

            EditorApplication.Exit(code);
        }
    }
}
