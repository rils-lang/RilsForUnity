#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Enables Unity C#-style drag-and-drop attachment of `.rils` scripts, `RilsEntryAsset`
    /// sub-assets, and `rils.toml` crates directly onto `GameObject`s in the Hierarchy or Inspector.
    [InitializeOnLoad]
    internal static class RilsDragDropAttacher
    {
        static RilsDragDropAttacher()
        {
            DragAndDrop.RemoveDropHandler(OnHierarchyDrop);
            DragAndDrop.AddDropHandler(OnHierarchyDrop);
            DragAndDrop.RemoveDropHandler(OnInspectorDrop);
            DragAndDrop.AddDropHandler(OnInspectorDrop);
        }

        private static DragAndDropVisualMode OnHierarchyDrop(
            int dropTargetInstanceID,
            HierarchyDropFlags dropMode,
            Transform? parentForDraggedObjects,
            bool perform)
        {
            List<RilsEntryAsset> entries = ExtractDraggedEntries(DragAndDrop.objectReferences);
            if (entries.Count == 0)
            {
                return DragAndDropVisualMode.None;
            }

            if (dropTargetInstanceID == 0 || (dropMode & HierarchyDropFlags.DropUpon) == 0)
            {
                return DragAndDropVisualMode.None;
            }

            var targetGo = EditorUtility.InstanceIDToObject(dropTargetInstanceID) as GameObject;
            if (targetGo == null || EditorUtility.IsPersistent(targetGo))
            {
                return DragAndDropVisualMode.None;
            }

            if (perform)
            {
                AttachEntriesWithPicker(new[] { targetGo }, entries);
            }
            return DragAndDropVisualMode.Link;
        }

        private static DragAndDropVisualMode OnInspectorDrop(
            UnityEngine.Object[] targets,
            bool perform)
        {
            if (targets == null || targets.Length == 0)
            {
                return DragAndDropVisualMode.None;
            }

            List<RilsEntryAsset> entries = ExtractDraggedEntries(DragAndDrop.objectReferences);
            if (entries.Count == 0)
            {
                return DragAndDropVisualMode.None;
            }

            var targetGos = new List<GameObject>(targets.Length);
            for (int i = 0; i < targets.Length; i++)
            {
                if (targets[i] is GameObject go)
                {
                    targetGos.Add(go);
                }
                else if (targets[i] is Component comp && comp.gameObject != null)
                {
                    if (!targetGos.Contains(comp.gameObject))
                    {
                        targetGos.Add(comp.gameObject);
                    }
                }
            }
            if (targetGos.Count == 0)
            {
                return DragAndDropVisualMode.None;
            }

            if (perform)
            {
                AttachEntriesWithPicker(targetGos, entries);
            }
            return DragAndDropVisualMode.Link;
        }

        internal static List<RilsEntryAsset> ExtractDraggedEntries(UnityEngine.Object[]? dragged)
        {
            var result = new List<RilsEntryAsset>();
            if (dragged == null || dragged.Length == 0)
            {
                return result;
            }

            var seen = new HashSet<RilsEntryAsset>();
            for (int i = 0; i < dragged.Length; i++)
            {
                UnityEngine.Object obj = dragged[i];
                if (obj is RilsEntryAsset entry)
                {
                    if (seen.Add(entry)) result.Add(entry);
                }
                else if (obj is RilsScriptAsset script)
                {
                    CollectEntriesForScript(script, seen, result);
                }
                else if (obj is RilsProjectAsset project)
                {
                    CollectSubAssetEntries(AssetDatabase.GetAssetPath(project), seen, result);
                }
            }
            return result;
        }

        private static void CollectEntriesForScript(
            RilsScriptAsset script,
            HashSet<RilsEntryAsset> seen,
            List<RilsEntryAsset> result)
        {
            string scriptPath = AssetDatabase.GetAssetPath(script);
            if (!script.IsCrateOwned)
            {
                CollectSubAssetEntries(scriptPath, seen, result);
                return;
            }

            if (string.IsNullOrWhiteSpace(script.OwningCrateManifestPath))
            {
                return;
            }

            var crateEntries = new List<RilsEntryAsset>();
            CollectSubAssetEntries(script.OwningCrateManifestPath, new HashSet<RilsEntryAsset>(), crateEntries);
            if (crateEntries.Count == 0) return;

            // Prefer entries whose struct definition actually resides in this dragged `.rils` file.
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string draggedFull = RilsSourceDiagnostics.ResolveFullPath(projectRoot, scriptPath);
            var matched = new List<RilsEntryAsset>();
            for (int i = 0; i < crateEntries.Count; i++)
            {
                if (RilsSourceDiagnostics.TryFindEntryDefinition(crateEntries[i], out string defPath, out _) &&
                    string.Equals(Path.GetFullPath(defPath), draggedFull, StringComparison.OrdinalIgnoreCase))
                {
                    matched.Add(crateEntries[i]);
                }
            }

            List<RilsEntryAsset> chosen = matched.Count > 0 ? matched : crateEntries;
            for (int i = 0; i < chosen.Count; i++)
            {
                if (seen.Add(chosen[i])) result.Add(chosen[i]);
            }
        }

        private static void CollectSubAssetEntries(
            string assetPath,
            HashSet<RilsEntryAsset> seen,
            List<RilsEntryAsset> result)
        {
            if (string.IsNullOrWhiteSpace(assetPath)) return;
            UnityEngine.Object[] assets = AssetDatabase.LoadAllAssetsAtPath(assetPath);
            for (int i = 0; i < assets.Length; i++)
            {
                if (assets[i] is RilsEntryAsset entry && seen.Add(entry))
                {
                    result.Add(entry);
                }
            }
        }

        private static void AttachEntriesWithPicker(
            IReadOnlyList<GameObject> targets,
            List<RilsEntryAsset> entries)
        {
            if (entries.Count == 1)
            {
                AttachEntryToTargets(targets, entries[0]);
                return;
            }

            var menu = new GenericMenu();
            for (int i = 0; i < entries.Count; i++)
            {
                RilsEntryAsset entry = entries[i];
                string label = string.IsNullOrEmpty(entry.CanonicalTypeName)
                    ? entry.name
                    : entry.CanonicalTypeName;
                menu.AddItem(new GUIContent(label), false, () => AttachEntryToTargets(targets, entry));
            }
            menu.ShowAsContext();
        }

        internal static RilsBehaviour AttachEntry(GameObject target, RilsEntryAsset entry)
        {
            RilsBehaviour behaviour = Undo.AddComponent<RilsBehaviour>(target);
            var so = new SerializedObject(behaviour);
            SerializedProperty entryProp = so.FindProperty("_entry");
            entryProp.objectReferenceValue = entry;
            so.ApplyModifiedProperties();
            EditorUtility.SetDirty(behaviour);
            return behaviour;
        }

        private static void AttachEntryToTargets(IReadOnlyList<GameObject> targets, RilsEntryAsset entry)
        {
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName($"Attach RilsBehaviour ({entry.name})");
            int group = Undo.GetCurrentGroup();
            for (int i = 0; i < targets.Count; i++)
            {
                if (targets[i] != null)
                {
                    AttachEntry(targets[i], entry);
                }
            }
            Undo.CollapseUndoOperations(group);
        }
    }
}
