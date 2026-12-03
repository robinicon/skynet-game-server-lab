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
    /// 把 N02 的客户端打成一个真的 Unity player（StandaloneWindows64），
    /// 用 <c>-executeMethod SeriesClient.Editor.N02PlayerBuilder.Build</c> 调用。
    /// 生成场景 Assets/Scenes/N02Reconnect.unity，再出 Build/N02Reconnect/N02Reconnect.exe。
    /// </summary>
    public static class N02PlayerBuilder
    {
        private const string ScenePath = "Assets/Scenes/N02Reconnect.unity";
        private const string PlayerPath = "Build/N02Reconnect/N02Reconnect.exe";

        [MenuItem("SeriesClient/Build N02 Player")]
        public static void Build()
        {
            int code = 0;
            try
            {
                Directory.CreateDirectory("Assets/Scenes");

                Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                GameObject go = new GameObject("N02SelfTest");
                go.AddComponent<SeriesClient.Reconnect.N02ReconnectSelfTest>();
                EditorSceneManager.SaveScene(scene, ScenePath);
                AssetDatabase.Refresh();

                BuildPlayerOptions opt = new BuildPlayerOptions();
                opt.scenes = new string[] { ScenePath };
                opt.locationPathName = PlayerPath;
                opt.target = BuildTarget.StandaloneWindows64;
                opt.options = BuildOptions.None;

                BuildReport report = BuildPipeline.BuildPlayer(opt);
                BuildSummary s = report.summary;
                Debug.Log(string.Format("[N02Build] result={0} size={1} bytes errors={2} warnings={3} time={4:F1}s",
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
