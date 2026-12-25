#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Displays each `rils.toml` (`RilsProjectAsset`) crate's dynamic `[project].name`
    /// in Unity's Project window (both list/tree view and grid icon view) so multiple crates
    /// are immediately distinguishable even though Unity names the main asset `rils`.
    [InitializeOnLoad]
    internal sealed class RilsProjectWindowOverlay : AssetPostprocessor
    {
        private static readonly Dictionary<string, string?> CrateNameByGuid =
            new Dictionary<string, string?>(StringComparer.Ordinal);
        private static GUIStyle? _listBadgeStyle;
        private static GUIStyle? _gridBadgeStyle;

        static RilsProjectWindowOverlay()
        {
            EditorApplication.projectWindowItemOnGUI -= OnProjectWindowItemGUI;
            EditorApplication.projectWindowItemOnGUI += OnProjectWindowItemGUI;
        }

        private static void OnPostprocessAllAssets(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths)
        {
            if (HasTomlChange(importedAssets)
                || HasTomlChange(deletedAssets)
                || HasTomlChange(movedAssets)
                || HasTomlChange(movedFromAssetPaths))
            {
                CrateNameByGuid.Clear();
                EditorApplication.RepaintProjectWindow();
            }
        }

        private static bool HasTomlChange(string[] paths)
        {
            foreach (string path in paths)
            {
                if (path.EndsWith(".toml", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static void OnProjectWindowItemGUI(string guid, Rect selectionRect)
        {
            if (Event.current.type != EventType.Repaint || string.IsNullOrEmpty(guid))
            {
                return;
            }

            if (!CrateNameByGuid.TryGetValue(guid, out string? crateName))
            {
                crateName = ResolveCrateName(guid);
                CrateNameByGuid[guid] = crateName;
            }
            if (string.IsNullOrEmpty(crateName))
            {
                return;
            }

            if (selectionRect.height <= 22f)
            {
                GUIStyle style = GetListBadgeStyle();
                var content = new GUIContent($"[{crateName}]");
                Vector2 size = style.CalcSize(content);
                if (selectionRect.width < size.x + 56f) return;

                var badgeRect = new Rect(
                    selectionRect.xMax - size.x - 6f,
                    selectionRect.y + (selectionRect.height - size.y) * 0.5f,
                    size.x,
                    size.y);
                GUI.Label(badgeRect, content, style);
            }
            else
            {
                // Grid / icon view: draw a compact crate-name strip across the top of the tile.
                GUIStyle style = GetGridBadgeStyle();
                var stripRect = new Rect(selectionRect.x + 2f, selectionRect.y + 2f, selectionRect.width - 4f, 15f);
                EditorGUI.DrawRect(stripRect, new Color(0.12f, 0.22f, 0.34f, 0.85f));
                GUI.Label(stripRect, crateName, style);
            }
        }

        private static string? ResolveCrateName(string guid)
        {
            string assetPath = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(assetPath)
                || !string.Equals(Path.GetFileName(assetPath), RilsProjectManifest.FileName, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var projectAsset = AssetDatabase.LoadAssetAtPath<RilsProjectAsset>(assetPath);
            return projectAsset != null && !string.IsNullOrEmpty(projectAsset.ProjectName)
                ? projectAsset.ProjectName
                : null;
        }

        private static GUIStyle GetListBadgeStyle()
        {
            if (_listBadgeStyle == null)
            {
                _listBadgeStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    alignment = TextAnchor.MiddleRight,
                    normal = { textColor = new Color(0.55f, 0.78f, 0.95f, 0.95f) },
                };
            }
            return _listBadgeStyle;
        }

        private static GUIStyle GetGridBadgeStyle()
        {
            if (_gridBadgeStyle == null)
            {
                _gridBadgeStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    alignment = TextAnchor.MiddleCenter,
                    clipping = TextClipping.Clip,
                    normal = { textColor = new Color(0.85f, 0.94f, 1.0f, 1.0f) },
                };
            }
            return _gridBadgeStyle;
        }
    }
}
