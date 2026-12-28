#nullable enable
using System;
using System.IO;
using Unity.CodeEditor;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEditorInternal;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Opens `.rils` scripts, `RilsEntryAsset` definitions, and `rils.toml` manifests in Unity's
    /// configured External Script Editor (VS Code / Cursor / Rider / etc.) at the exact line & column.
    internal static class RilsExternalEditorLauncher
    {
        [OnOpenAsset(0)]
        private static bool OnOpenRilsAsset(int instanceId, int line)
        {
            UnityEngine.Object? obj = EditorUtility.InstanceIDToObject(instanceId);
            if (obj == null)
            {
                return false;
            }

            if (obj is RilsEntryAsset entry)
            {
                if (RilsSourceDiagnostics.TryFindEntryDefinition(entry, out string fullPath, out int defLine))
                {
                    int targetLine = line > 0 ? line : defLine;
                    return OpenFileAtLine(fullPath, targetLine, 1);
                }
                return false;
            }

            if (obj is RilsScriptAsset script)
            {
                string path = !string.IsNullOrWhiteSpace(script.SourceName)
                    ? script.SourceName
                    : AssetDatabase.GetAssetPath(script);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    return OpenFileAtLine(path, line > 0 ? line : 1, 1);
                }
                return false;
            }

            if (obj is RilsProjectAsset project)
            {
                string path = !string.IsNullOrWhiteSpace(project.ManifestAssetPath)
                    ? project.ManifestAssetPath
                    : AssetDatabase.GetAssetPath(project);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    return OpenFileAtLine(path, line > 0 ? line : 1, 1);
                }
                return false;
            }

            return false;
        }

        internal static bool OpenFileAtLine(string assetOrFullPath, int line = 1, int column = 1)
        {
            if (string.IsNullOrWhiteSpace(assetOrFullPath))
            {
                return false;
            }

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string fullPath = RilsSourceDiagnostics.ResolveFullPath(projectRoot, assetOrFullPath);
            if (!File.Exists(fullPath))
            {
                return false;
            }

            int safeLine = Math.Max(1, line);
            int safeCol = Math.Max(1, column);

            try
            {
                if (CodeEditor.CurrentEditor != null &&
                    CodeEditor.CurrentEditor.OpenProject(fullPath, safeLine, safeCol))
                {
                    return true;
                }
            }
            catch
            {
                // Fall back to InternalEditorUtility below.
            }

            return InternalEditorUtility.OpenFileAtLineExternal(fullPath, safeLine, safeCol);
        }
    }
}
