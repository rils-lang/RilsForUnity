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
            base.Apply();
            if (_isRilsManifest && _manifest != null && !string.IsNullOrEmpty(_fullPath))
            {
                File.WriteAllText(_fullPath, _manifest.Serialize(), new UTF8Encoding(false));
                _dirty = false;
                AssetDatabase.ImportAsset(_assetPath, ImportAssetOptions.ForceUpdate);
                ReloadManifest();
            }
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
            EditorGUILayout.LabelField("Source Directories ([project].src)", EditorStyles.boldLabel);
            using (new EditorGUI.IndentLevelScope())
            {
                for (int index = 0; index < _manifest!.SourceDirectories.Count; index++)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUI.BeginChangeCheck();
                        string updated = EditorGUILayout.TextField(_manifest.SourceDirectories[index]);
                        if (EditorGUI.EndChangeCheck())
                        {
                            _manifest.SourceDirectories[index] = updated;
                            _dirty = true;
                        }
                        GUI.enabled = _manifest.SourceDirectories.Count > 1;
                        if (GUILayout.Button("-", GUILayout.Width(26)))
                        {
                            _manifest.SourceDirectories.RemoveAt(index);
                            _dirty = true;
                            GUI.enabled = true;
                            break;
                        }
                        GUI.enabled = true;
                    }
                }
                if (GUILayout.Button("+ Add Source Directory", GUILayout.Width(170)))
                {
                    _manifest.SourceDirectories.Add("src");
                    _dirty = true;
                }
            }
        }

        private void DrawDependencies()
        {
            EditorGUILayout.LabelField("Crate Dependencies ([dependencies])", EditorStyles.boldLabel);
            using (new EditorGUI.IndentLevelScope())
            {
                string crateDir = Path.GetDirectoryName(_fullPath) ?? string.Empty;
                for (int index = 0; index < _manifest!.Dependencies.Count; index++)
                {
                    RilsDependencySpec dep = _manifest.Dependencies[index];
                    string resolvedManifestPath = string.IsNullOrWhiteSpace(dep.Path)
                        ? string.Empty
                        : Path.GetFullPath(Path.Combine(crateDir, dep.Path, RilsProjectManifest.FileName));
                    string depAssetPath = File.Exists(resolvedManifestPath)
                        ? RilsProjectManifest.ToProjectRelativeAssetPath(resolvedManifestPath)
                        : string.Empty;
                    RilsProjectAsset? depAsset = !string.IsNullOrEmpty(depAssetPath)
                        ? AssetDatabase.LoadAssetAtPath<RilsProjectAsset>(depAssetPath)
                        : null;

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

                        EditorGUI.BeginChangeCheck();
                        dep.Name = EditorGUILayout.TextField("Package Name", dep.Name);
                        dep.Path = EditorGUILayout.TextField("Relative Path", dep.Path);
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
                if (!hasRilsForUnity)
                {
                    string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                    string builtInManifest = Path.Combine(
                        projectRoot,
                        RilsProjectManifest.BuiltInRilsForUnityRelativePackagePath,
                        RilsProjectManifest.FileName);
                    if (File.Exists(builtInManifest)
                        && GUILayout.Button("+ Add Built-in 'rils_for_unity' Dependency (prelude = true)"))
                    {
                        string rel = RilsProjectManifest.ComputeRelativeDirectoryPath(_fullPath, builtInManifest);
                        _manifest.Dependencies.Add(new RilsDependencySpec("rils_for_unity", rel, prelude: true));
                        _dirty = true;
                    }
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
                        ? "Entry Crate (emits incremental .rilsbc)"
                        : !string.IsNullOrEmpty(projectAsset.EntrySourcePath)
                            ? "Pure Library Crate (0 B runtime artifact)"
                            : "Config-Only Manifest (standalone scripts)";
                    EditorGUILayout.LabelField("Crate Role", role);
                    EditorGUILayout.LabelField(
                        "Entry Source",
                        string.IsNullOrEmpty(projectAsset.EntrySourcePath) ? "(none)" : projectAsset.EntrySourcePath);

                    if (projectAsset.HasEntries)
                    {
                        EditorGUILayout.LabelField("Artifact Key", projectAsset.ArtifactKey);
                        string artifactPath = RilsCrateBuildPipeline.GetEditorArtifactFullPath(projectAsset.ArtifactKey);
                        if (RilsCrateBuildPipeline.TryGetBuildRecord(projectAsset.ArtifactKey, out RilsCrateBuildRecord record))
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
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string targetFull = Path.GetFullPath(Path.Combine(projectRoot, targetAssetPath));
            dep.Name = string.IsNullOrWhiteSpace(targetAsset.ProjectName) ? dep.Name : targetAsset.ProjectName;
            dep.Path = RilsProjectManifest.ComputeRelativeDirectoryPath(_fullPath, targetFull);
            _dirty = true;
        }

        private void AddDependencyFromAsset(RilsProjectAsset targetAsset)
        {
            string targetAssetPath = AssetDatabase.GetAssetPath(targetAsset);
            if (string.IsNullOrEmpty(targetAssetPath) || string.Equals(targetAssetPath, _assetPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string targetFull = Path.GetFullPath(Path.Combine(projectRoot, targetAssetPath));
            string name = string.IsNullOrWhiteSpace(targetAsset.ProjectName)
                ? RilsProjectManifest.SanitizeIdentifier(Path.GetFileName(Path.GetDirectoryName(targetFull) ?? "dep"))
                : targetAsset.ProjectName;
            string rel = RilsProjectManifest.ComputeRelativeDirectoryPath(_fullPath, targetFull);
            RilsDependencySpec? existing = _manifest!.Dependencies.FirstOrDefault(d => d.Name == name);
            if (existing != null)
            {
                existing.Path = rel;
            }
            else
            {
                _manifest.Dependencies.Add(new RilsDependencySpec(name, rel, prelude: name == "rils_for_unity"));
            }
            _dirty = true;
        }

        private void ReloadManifest()
        {
            _dirty = false;
            var importer = target as RilsProjectImporter;
            _assetPath = importer != null ? importer.assetPath : string.Empty;
            _fullPath = string.IsNullOrEmpty(_assetPath) ? string.Empty : Path.GetFullPath(_assetPath);
            _isRilsManifest = !string.IsNullOrEmpty(_fullPath)
                && File.Exists(_fullPath)
                && string.Equals(Path.GetFileName(_fullPath), RilsProjectManifest.FileName, StringComparison.OrdinalIgnoreCase);
            if (_isRilsManifest)
            {
                string folderName = Path.GetFileName(Path.GetDirectoryName(_fullPath) ?? "rils_crate");
                _manifest = RilsProjectManifest.Parse(File.ReadAllText(_fullPath), folderName);
            }
            else
            {
                _manifest = null;
            }
        }
    }
}
