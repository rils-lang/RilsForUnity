#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Custom Inspector for `rils.toml` (`RilsProjectImporter`) allowing Unity users to
    /// configure crate name, source roots, drag-and-drop crate dependencies, and permissions
    /// much like Unity's `.asmdef` Inspector.
    [CustomEditor(typeof(RilsProjectImporter))]
    internal sealed class RilsProjectAssetEditor : ScriptedImporterEditor
    {
        private static readonly string[] KnownStdCapabilities =
        {
            "std::io", "std::fs", "std::env", "std::process", "std::time"
        };

        private RilsProjectManifest? _manifest;
        private string _assetPath = string.Empty;
        private string _fullPath = string.Empty;
        private bool _isRilsManifest;
        private bool _dirty;
        private bool _showRawToml;

        public override void OnEnable()
        {
            base.OnEnable();
            ReloadManifest();
        }

        public override bool HasModified() => _dirty || base.HasModified();

        protected override void Apply()
        {
            if (_isRilsManifest && _manifest != null && !string.IsNullOrEmpty(_fullPath))
            {
                WriteDependencyLinksToSerializedImporter();
                File.WriteAllText(_fullPath, _manifest.Serialize(), new UTF8Encoding(false));
                _dirty = false;
                base.Apply();
                AssetDatabase.ImportAsset(_assetPath, ImportAssetOptions.ForceUpdate);
                ReloadManifest();
                return;
            }
            base.Apply();
        }

        public override void DiscardChanges()
        {
            base.DiscardChanges();
            ReloadManifest();
        }

        public override void OnInspectorGUI()
        {
            if (!_isRilsManifest || _manifest == null)
            {
                base.OnInspectorGUI();
                return;
            }

            serializedObject.Update();

            EditorGUILayout.LabelField($"Rils Crate — {_manifest.Name}", EditorStyles.boldLabel);
            using (new EditorGUI.IndentLevelScope())
            {
                EditorGUI.BeginChangeCheck();
                string nextName = EditorGUILayout.TextField("Crate Name", _manifest.Name);
                if (EditorGUI.EndChangeCheck())
                {
                    _manifest.Name = nextName;
                    _dirty = true;
                }
            }

            EditorGUILayout.Space(6);
            DrawSourceDirectories();

            EditorGUILayout.Space(6);
            DrawDependencies();

            EditorGUILayout.Space(6);
            DrawPermissions();

            EditorGUILayout.Space(8);
            DrawCompiledSummary();

            EditorGUILayout.Space(6);
            _showRawToml = EditorGUILayout.Foldout(_showRawToml, "Preview Generated rils.toml", true);
            if (_showRawToml)
            {
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.TextArea(_manifest.Serialize(), GUILayout.MinHeight(110));
                }
            }

            serializedObject.ApplyModifiedProperties();
            ApplyRevertGUI();
        }

        private void DrawSourceDirectories()
        {
            EditorGUILayout.LabelField(
                new GUIContent(
                    "Source Directories ([project].src)",
                    "Read-only in Inspector. Edit rils.toml directly to modify source directories."),
                EditorStyles.boldLabel);
            using (new EditorGUI.IndentLevelScope())
            using (new EditorGUI.DisabledScope(true))
            {
                for (int index = 0; index < _manifest!.SourceDirectories.Count; index++)
                {
                    EditorGUILayout.TextField(_manifest.SourceDirectories[index]);
                }
            }
        }

        private void DrawDependencies()
        {
            EditorGUILayout.LabelField("Crate Dependencies ([dependencies])", EditorStyles.boldLabel);
            using (new EditorGUI.IndentLevelScope())
            {
                for (int index = 0; index < _manifest!.Dependencies.Count; index++)
                {
                    RilsDependencySpec dep = _manifest.Dependencies[index];
                    RilsProjectDependencySync.TryResolveDependencyAsset(
                        _fullPath,
                        dep,
                        out RilsProjectAsset? depAsset,
                        out string depAssetPath,
                        out string resolvedGuid);
                    if (string.IsNullOrEmpty(dep.Guid) && !string.IsNullOrEmpty(resolvedGuid))
                    {
                        dep.Guid = resolvedGuid;
                    }

                    using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                    {
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            RilsDependencySpec capturedDep = dep;
                            RilsProjectAssetDrawer.DrawLayoutField(
                                "Crate Asset",
                                depAsset,
                                selected =>
                                {
                                    if (selected != null && selected != depAsset)
                                    {
                                        AssignDependencyAsset(capturedDep, selected);
                                        Repaint();
                                    }
                                },
                                allowNone: false,
                                excludeAssetPath: _assetPath);
                            if (GUILayout.Button("Remove", GUILayout.Width(64)))
                            {
                                _manifest.Dependencies.RemoveAt(index);
                                _dirty = true;
                                break;
                            }
                        }

                        if (depAsset == null)
                        {
                            EditorGUILayout.HelpBox(
                                $"Could not resolve crate asset at '{dep.Path}'. Re-select a Crate Asset or remove this dependency.",
                                MessageType.Warning);
                        }
                        else
                        {
                            string expectedRel = !string.IsNullOrEmpty(depAssetPath)
                                ? RilsProjectManifest.ComputeRelativeDirectoryPath(
                                    _fullPath,
                                    RilsProjectManifest.ResolveAssetFullPath(depAssetPath))
                                : dep.Path;
                            if (!string.IsNullOrEmpty(expectedRel)
                                && !RilsProjectManifest.AreRelativePathsEqual(dep.Path, expectedRel))
                            {
                                EditorGUILayout.HelpBox(
                                    $"Crate moved to '{expectedRel}'. Click Sync Relative Path or Apply to update rils.toml.",
                                    MessageType.Info);
                                if (GUILayout.Button("Sync Relative Path", GUILayout.Width(150)))
                                {
                                    dep.Path = expectedRel;
                                    _dirty = true;
                                }
                            }

                            if (!string.IsNullOrWhiteSpace(depAsset.ProjectName)
                                && !string.Equals(dep.Name, depAsset.ProjectName, StringComparison.Ordinal))
                            {
                                EditorGUILayout.HelpBox(
                                    $"Target crate was renamed to '{depAsset.ProjectName}' (currently imported as '{dep.Name}'). " +
                                    $"Syncing may require updating 'use {dep.Name}::...' imports in your .rils files.",
                                    MessageType.Warning);
                                if (GUILayout.Button($"Sync Package Name to '{depAsset.ProjectName}'"))
                                {
                                    dep.Name = depAsset.ProjectName;
                                    _dirty = true;
                                }
                            }
                        }

                        using (new EditorGUI.DisabledScope(true))
                        {
                            EditorGUILayout.LabelField("Package Name", dep.Name);
                            EditorGUILayout.LabelField("Relative Path", dep.Path);
                        }

                        EditorGUI.BeginChangeCheck();
                        dep.Prelude = EditorGUILayout.Toggle("Import Prelude", dep.Prelude);
                        if (EditorGUI.EndChangeCheck())
                        {
                            _dirty = true;
                        }
                    }
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    RilsProjectAssetDrawer.DrawLayoutField(
                        "Add Crate Dependency",
                        null,
                        selected =>
                        {
                            if (selected != null)
                            {
                                AddDependencyFromAsset(selected);
                                Repaint();
                            }
                        },
                        allowNone: false,
                        excludeAssetPath: _assetPath);
                }

                bool hasRilsForUnity = _manifest.Dependencies.Any(d => d.Name == "rils_for_unity");
                if (!hasRilsForUnity
                    && RilsProjectManifest.TryFindBuiltInRilsForUnityManifest(
                        out string builtInAssetPath,
                        out string builtInFullPath)
                    && GUILayout.Button("+ Add Built-in 'rils_for_unity' Dependency (prelude = true)"))
                {
                    string rel = RilsProjectManifest.ComputeRelativeDirectoryPath(_fullPath, builtInFullPath);
                    string builtInGuid = AssetDatabase.AssetPathToGUID(builtInAssetPath);
                    _manifest.Dependencies.Add(new RilsDependencySpec("rils_for_unity", rel, prelude: true, guid: builtInGuid));
                    _dirty = true;
                }
            }
        }

        private void DrawPermissions()
        {
            EditorGUILayout.LabelField("Standard Library Permissions ([permissions])", EditorStyles.boldLabel);
            using (new EditorGUI.IndentLevelScope())
            {
                EditorGUI.BeginChangeCheck();
                var nextMode = (RilsPermissionMode)EditorGUILayout.EnumPopup("Mode", _manifest!.PermissionMode);
                if (EditorGUI.EndChangeCheck())
                {
                    _manifest.PermissionMode = nextMode;
                    _dirty = true;
                }

                if (_manifest.PermissionMode != RilsPermissionMode.All)
                {
                    string hint = _manifest.PermissionMode == RilsPermissionMode.Whitelist
                        ? "Only checked capabilities are allowed ([permissions].allow)."
                        : "Checked capabilities are blocked ([permissions].deny).";
                    EditorGUILayout.LabelField(hint, EditorStyles.miniLabel);

                    foreach (string cap in KnownStdCapabilities)
                    {
                        bool present = _manifest.Permissions.Contains(cap);
                        EditorGUI.BeginChangeCheck();
                        bool toggled = EditorGUILayout.Toggle(cap, present);
                        if (EditorGUI.EndChangeCheck())
                        {
                            if (toggled && !present) _manifest.Permissions.Add(cap);
                            else if (!toggled && present) _manifest.Permissions.Remove(cap);
                            _dirty = true;
                        }
                    }
                }
            }
        }

        private void DrawCompiledSummary()
        {
            UnityEngine.Object[] allAssets = AssetDatabase.LoadAllAssetsAtPath(_assetPath);
            RilsProjectAsset? projectAsset = allAssets.OfType<RilsProjectAsset>().FirstOrDefault();
            RilsEntryAsset[] entries = allAssets.OfType<RilsEntryAsset>().ToArray();

            EditorGUILayout.LabelField("Crate Artifact & Entries", EditorStyles.boldLabel);
            using (new EditorGUI.IndentLevelScope())
            {
                if (projectAsset != null)
                {
                    string role = projectAsset.HasEntries
                        ? "Dynamic Library Crate (with RilsBehaviour entries)"
                        : !string.IsNullOrEmpty(projectAsset.EntrySourcePath)
                            ? "Dynamic Library Crate (shared lib module)"
                            : "Config-Only Manifest (standalone scripts)";
                    EditorGUILayout.LabelField("Crate Role", role);
                    EditorGUILayout.LabelField(
                        "Entry Source",
                        string.IsNullOrEmpty(projectAsset.EntrySourcePath) ? "(none)" : projectAsset.EntrySourcePath);

                    if (!string.IsNullOrEmpty(projectAsset.EntrySourcePath))
                    {
                        string artifactKey = !string.IsNullOrEmpty(projectAsset.ArtifactKey)
                            ? projectAsset.ArtifactKey
                            : RilsBehaviourSourceScanner.ComputeCrateArtifactKey(projectAsset.ProjectName);
                        EditorGUILayout.LabelField("Artifact Key", artifactKey);
                        string artifactPath = RilsCrateBuildPipeline.GetEditorArtifactFullPath(artifactKey);
                        if (RilsCrateBuildPipeline.TryGetBuildRecord(artifactKey, out RilsCrateBuildRecord record))
                        {
                            string tag = record.CacheHit ? "cache hit" : "compiled";
                            string status = record.Succeeded
                                ? $"{record.BytecodeLength:N0} B ({tag}, {record.ElapsedMilliseconds} ms)"
                                : $"Build failed: {record.ErrorMessage}";
                            EditorGUILayout.LabelField("Last Incremental Build", status);
                        }
                        else if (File.Exists(artifactPath))
                        {
                            long fileLen = new FileInfo(artifactPath).Length;
                            EditorGUILayout.LabelField("Cached Artifact", $"{fileLen:N0} B in Library/RilsBuild/");
                        }
                        else
                        {
                            EditorGUILayout.LabelField("Cached Artifact", "(builds automatically on Enter Play Mode)");
                        }

                        if (GUILayout.Button("Build This Crate Now", GUILayout.Width(160)))
                        {
                            RilsCrateBuildRecord built = RilsCrateBuildPipeline.BuildProjectCrate(
                                projectAsset,
                                RilsProjectSettings.instance.EditorPruneMode);
                            if (built.Succeeded)
                            {
                                Debug.Log(
                                    $"[RilsBuild] Built '{projectAsset.ProjectName}' -> {built.ArtifactKey} " +
                                    $"({built.BytecodeLength:N0} B, {(built.CacheHit ? "cache hit" : "compiled")}, {built.ElapsedMilliseconds} ms)");
                            }
                            Repaint();
                        }
                    }
                }

                EditorGUILayout.Space(4);
                EditorGUILayout.LabelField($"Exported RilsBehaviours ({entries.Length})", EditorStyles.miniBoldLabel);
                foreach (RilsEntryAsset entry in entries)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUILayout.LabelField($"{entry.name}  ({entry.EntryId})");
                        if (GUILayout.Button("Ping", GUILayout.Width(48)))
                        {
                            EditorGUIUtility.PingObject(entry);
                        }
                    }
                }
            }
        }

        private void AssignDependencyAsset(RilsDependencySpec dep, RilsProjectAsset targetAsset)
        {
            string targetAssetPath = AssetDatabase.GetAssetPath(targetAsset);
            if (string.IsNullOrEmpty(targetAssetPath) || string.Equals(targetAssetPath, _assetPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            string targetFull = RilsProjectManifest.ResolveAssetFullPath(targetAssetPath);
            dep.Name = string.IsNullOrWhiteSpace(targetAsset.ProjectName) ? dep.Name : targetAsset.ProjectName;
            dep.Path = RilsProjectManifest.ComputeRelativeDirectoryPath(_fullPath, targetFull);
            dep.Guid = AssetDatabase.AssetPathToGUID(targetAssetPath);
            _dirty = true;
        }

        private void AddDependencyFromAsset(RilsProjectAsset targetAsset)
        {
            string targetAssetPath = AssetDatabase.GetAssetPath(targetAsset);
            if (string.IsNullOrEmpty(targetAssetPath) || string.Equals(targetAssetPath, _assetPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            string targetFull = RilsProjectManifest.ResolveAssetFullPath(targetAssetPath);
            string targetGuid = AssetDatabase.AssetPathToGUID(targetAssetPath);
            string name = string.IsNullOrWhiteSpace(targetAsset.ProjectName)
                ? RilsProjectManifest.SanitizeIdentifier(Path.GetFileName(Path.GetDirectoryName(targetFull) ?? "dep"))
                : targetAsset.ProjectName;
            string rel = RilsProjectManifest.ComputeRelativeDirectoryPath(_fullPath, targetFull);
            RilsDependencySpec? existing = _manifest!.Dependencies.FirstOrDefault(
                d => (!string.IsNullOrEmpty(targetGuid) && string.Equals(d.Guid, targetGuid, StringComparison.OrdinalIgnoreCase))
                    || string.Equals(d.Name, name, StringComparison.Ordinal)
                    || RilsProjectManifest.AreRelativePathsEqual(d.Path, rel));
            if (existing != null)
            {
                existing.Name = name;
                existing.Path = rel;
                existing.Guid = targetGuid;
            }
            else
            {
                _manifest.Dependencies.Add(
                    new RilsDependencySpec(name, rel, prelude: name == "rils_for_unity", guid: targetGuid));
            }
            _dirty = true;
        }

        private void WriteDependencyLinksToSerializedImporter()
        {
            if (_manifest == null)
            {
                return;
            }

            serializedObject.Update();
            SerializedProperty? linksProp = serializedObject.FindProperty("_dependencyLinks");
            if (linksProp == null || !linksProp.isArray)
            {
                return;
            }

            var links = new List<RilsDependencyGuidLink>(_manifest.Dependencies.Count);
            foreach (RilsDependencySpec dep in _manifest.Dependencies)
            {
                if (string.IsNullOrWhiteSpace(dep.Name)) continue;
                string guid = dep.Guid;
                if (string.IsNullOrEmpty(guid))
                {
                    RilsProjectDependencySync.TryResolveDependencyAsset(_fullPath, dep, out _, out _, out guid);
                    dep.Guid = guid;
                }
                if (!string.IsNullOrEmpty(guid))
                {
                    links.Add(new RilsDependencyGuidLink(dep.Name.Trim(), guid));
                }
            }

            linksProp.arraySize = links.Count;
            for (int index = 0; index < links.Count; index++)
            {
                SerializedProperty element = linksProp.GetArrayElementAtIndex(index);
                element.FindPropertyRelative("packageName").stringValue = links[index].packageName;
                element.FindPropertyRelative("guid").stringValue = links[index].guid;
            }
            serializedObject.ApplyModifiedPropertiesWithoutUndo();
        }

        private void ReloadManifest()
        {
            _dirty = false;
            var importer = target as RilsProjectImporter;
            _assetPath = importer != null ? importer.assetPath : string.Empty;
            _fullPath = string.IsNullOrEmpty(_assetPath) ? string.Empty : RilsProjectManifest.ResolveAssetFullPath(_assetPath);
            _isRilsManifest = !string.IsNullOrEmpty(_fullPath)
                && File.Exists(_fullPath)
                && string.Equals(Path.GetFileName(_fullPath), RilsProjectManifest.FileName, StringComparison.OrdinalIgnoreCase);
            if (_isRilsManifest)
            {
                string folderName = Path.GetFileName(Path.GetDirectoryName(_fullPath) ?? "rils_crate");
                _manifest = RilsProjectManifest.Parse(File.ReadAllText(_fullPath), folderName);
                if (importer != null)
                {
                    foreach (RilsDependencySpec dep in _manifest.Dependencies)
                    {
                        dep.Guid = importer.FindDependencyGuid(dep.Name);
                    }
                }
            }
            else
            {
                _manifest = null;
            }
        }
    }
}
