#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Custom PropertyDrawer and reusable Inspector selector for `RilsProjectAsset`.
    /// Because Unity forces the main object of every `rils.toml` file to have `.name == "rils"`,
    /// this drawer displays the dynamic `[project].name` (crate name) in Inspector fields and
    /// provides a crate-name picker dropdown alongside standard drag-and-drop and click-to-ping.
    [CustomPropertyDrawer(typeof(RilsProjectAsset))]
    internal sealed class RilsProjectAssetDrawer : PropertyDrawer
    {
        private const float PickerButtonWidth = 22f;

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            EditorGUI.BeginProperty(position, label, property);
            var current = property.objectReferenceValue as RilsProjectAsset;
            SerializedObject serializedObject = property.serializedObject;
            string propertyPath = property.propertyPath;
            DrawField(
                position,
                label,
                current,
                selected =>
                {
                    if (serializedObject.targetObject == null) return;
                    serializedObject.Update();
                    SerializedProperty? targetProp = serializedObject.FindProperty(propertyPath);
                    if (targetProp != null)
                    {
                        targetProp.objectReferenceValue = selected;
                        serializedObject.ApplyModifiedProperties();
                    }
                },
                allowNone: true,
                excludeAssetPath: null);
            EditorGUI.EndProperty();
        }

        internal static void DrawLayoutField(
            string label,
            RilsProjectAsset? current,
            Action<RilsProjectAsset?> onSelected,
            bool allowNone = true,
            string? excludeAssetPath = null)
        {
            Rect rect = EditorGUILayout.GetControlRect(hasLabel: true);
            DrawField(
                rect,
                new GUIContent(label),
                current,
                onSelected,
                allowNone,
                excludeAssetPath);
        }

        internal static void DrawField(
            Rect position,
            GUIContent label,
            RilsProjectAsset? current,
            Action<RilsProjectAsset?> onSelected,
            bool allowNone,
            string? excludeAssetPath)
        {
            Rect fieldRect = EditorGUI.PrefixLabel(position, label);
            var pickerRect = new Rect(
                fieldRect.xMax - PickerButtonWidth,
                fieldRect.y,
                PickerButtonWidth,
                fieldRect.height);
            var displayRect = new Rect(
                fieldRect.x,
                fieldRect.y,
                Mathf.Max(20f, fieldRect.width - PickerButtonWidth - 2f),
                fieldRect.height);

            string displayText = current != null
                ? $"{GetDisplayName(current)} (RilsProjectAsset)"
                : "None (RilsProjectAsset)";
            string tooltip = current != null ? AssetDatabase.GetAssetPath(current) : "Drop a rils.toml crate or click the picker";

            GUIContent boxContent = new GUIContent(
                displayText,
                EditorGUIUtility.IconContent("TextAsset Icon").image,
                tooltip);

            if (GUI.Button(displayRect, boxContent, EditorStyles.objectField))
            {
                if (current != null)
                {
                    if (Event.current.clickCount >= 2)
                    {
                        Selection.activeObject = current;
                    }
                    EditorGUIUtility.PingObject(current);
                }
            }

            HandleDragAndDrop(fieldRect, excludeAssetPath, onSelected);

            if (GUI.Button(pickerRect, GUIContent.none, EditorStyles.popup))
            {
                Rect screenRect = GUIUtility.GUIToScreenRect(fieldRect);
                RilsCratePickerPopup.Show(screenRect, current, allowNone, excludeAssetPath, onSelected);
            }
        }

        internal static string GetDisplayName(RilsProjectAsset asset)
        {
            if (!string.IsNullOrWhiteSpace(asset.ProjectName))
            {
                return asset.ProjectName;
            }
            string assetPath = AssetDatabase.GetAssetPath(asset);
            string? folder = Path.GetFileName(Path.GetDirectoryName(assetPath));
            return string.IsNullOrWhiteSpace(folder) ? asset.name : folder;
        }

        internal static List<RilsProjectAsset> FindAllCrateAssets()
        {
            var results = new List<RilsProjectAsset>();
            string[] guids = AssetDatabase.FindAssets("t:RilsProjectAsset");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || !seen.Add(path)) continue;
                var asset = AssetDatabase.LoadAssetAtPath<RilsProjectAsset>(path);
                if (asset != null)
                {
                    results.Add(asset);
                }
            }
            return results
                .OrderBy(a => GetDisplayName(a), StringComparer.OrdinalIgnoreCase)
                .ThenBy(a => AssetDatabase.GetAssetPath(a), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static void HandleDragAndDrop(
            Rect dropRect,
            string? excludeAssetPath,
            Action<RilsProjectAsset?> onSelected)
        {
            Event evt = Event.current;
            if ((evt.type != EventType.DragUpdated && evt.type != EventType.DragPerform)
                || !dropRect.Contains(evt.mousePosition))
            {
                return;
            }

            RilsProjectAsset? dragged = ExtractDraggedProject(excludeAssetPath);
            if (dragged == null) return;

            DragAndDrop.visualMode = DragAndDropVisualMode.Link;
            if (evt.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                onSelected(dragged);
            }
            evt.Use();
        }

        private static RilsProjectAsset? ExtractDraggedProject(string? excludeAssetPath)
        {
            foreach (UnityEngine.Object candidate in DragAndDrop.objectReferences)
            {
                RilsProjectAsset? project = candidate as RilsProjectAsset;
                if (project == null)
                {
                    string path = AssetDatabase.GetAssetPath(candidate);
                    if (!string.IsNullOrEmpty(path)
                        && string.Equals(Path.GetFileName(path), RilsProjectManifest.FileName, StringComparison.OrdinalIgnoreCase))
                    {
                        project = AssetDatabase.LoadAssetAtPath<RilsProjectAsset>(path);
                    }
                }
                if (project == null) continue;

                string projectPath = AssetDatabase.GetAssetPath(project);
                if (!string.IsNullOrEmpty(excludeAssetPath)
                    && string.Equals(projectPath, excludeAssetPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                return project;
            }
            return null;
        }
    }
}
