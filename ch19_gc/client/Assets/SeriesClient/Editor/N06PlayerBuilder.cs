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
    /// 把 N06 的客户端打成一个真的 Unity player（StandaloneWindows64）。
    ///   Unity.exe -batchmode -nographics -quit -projectPath . -executeMethod SeriesClient.Editor.N06PlayerBuilder.Build -logFile build-n06.log
    /// 生成场景 Assets/Scenes/N06Gc.unity，产物 Build/N06Gc/N06Gc.exe。
    /// 运行：
    ///   Build/N06Gc/N06Gc.exe -batchmode -nographics -logFile run-n06.log -results ..\..\test-results\unity-gc-player.txt
    /// 退出码 0 表示两项判据全过。
    /// </summary>
    public static class N06PlayerBuilder
    {
        private const string ScenePath = "Assets/Scenes/N06Gc.unity";
        private const string PlayerPath = "Build/N06Gc/N06Gc.exe";

        [MenuItem("SeriesClient/Build N06 Player")]
        public static void Build()
        {
            int code = 0;
            try
            {
                Directory.CreateDirectory("Assets/Scenes");

                Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                GameObject go = new GameObject("N06SelfTest");
                go.AddComponent<SeriesClient.Gc.N06GcSelfTest>();
                EditorSceneManager.SaveScene(scene, ScenePath);
                AssetDatabase.Refresh();

                BuildPlayerOptions opt = new BuildPlayerOptions();
                opt.scenes = new string[] { ScenePath };
                opt.locationPathName = PlayerPath;
                opt.target = BuildTarget.StandaloneWindows64;
                opt.options = BuildOptions.None;

                BuildReport report = BuildPipeline.BuildPlayer(opt);
                BuildSummary s = report.summary;
                Debug.Log(string.Format("[N06Build] result={0} size={1} bytes errors={2} warnings={3} time={4:F1}s",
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