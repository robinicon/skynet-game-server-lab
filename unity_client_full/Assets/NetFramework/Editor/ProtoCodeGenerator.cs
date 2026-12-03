using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace UnityNetFramework.Editor
{
    /// <summary>
    /// Protobuf 工具化：改完 .proto 自动重新生成 C#，不需要每次手动敲 protoc。
    /// protoc 放在工程同级 tools/protoc/protoc.exe（libprotoc 27.2）。
    /// </summary>
    public static class ProtoCodeGenerator
    {
        private const string ProtoDir = "Assets/NetFramework/Proto";
        private const string OutputDir = "Assets/NetFramework/Proto/Generated";

        [MenuItem("Tools/Net/Generate Proto C# (one click)")]
        public static void GenerateAll()
        {
            string protoc = Path.GetFullPath(Path.Combine(
                Application.dataPath, "..", "..", "tools", "protoc", "protoc.exe"));
            if (!File.Exists(protoc))
            {
                Debug.LogError("[ProtoGen] 找不到 protoc: " + protoc);
                return;
            }
            if (!Directory.Exists(ProtoDir)) return;

            string[] files = Directory.GetFiles(ProtoDir, "*.proto", SearchOption.AllDirectories);
            Directory.CreateDirectory(OutputDir);

            for (int i = 0; i < files.Length; i++)
            {
                string args = string.Format("--proto_path=\"{0}\" --csharp_out=\"{1}\" \"{2}\"",
                    ProtoDir, OutputDir, files[i]);
                var start = new System.Diagnostics.ProcessStartInfo {
                    FileName = protoc,
                    Arguments = args,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(start))
                {
                    string err = p.StandardError.ReadToEnd();
                    p.WaitForExit();
                    if (p.ExitCode != 0)
                    {
                        Debug.LogError("[ProtoGen] protoc 失败: " + err);
                        return;
                    }
                }
            }

            AssetDatabase.Refresh();
            Debug.Log(string.Format("[ProtoGen] 生成完成，共 {0} 个协议文件", files.Length));
        }

        /// <summary>.proto 一导入/修改就触发生成，从流程上消灭“忘了重新生成”</summary>
        private sealed class ProtoPostprocessor : AssetPostprocessor
        {
            private void OnPreprocessAsset()
            {
                if (!assetPath.EndsWith(".proto", StringComparison.OrdinalIgnoreCase)) return;
                EditorApplication.delayCall += GenerateAll;
            }
        }
    }
}
