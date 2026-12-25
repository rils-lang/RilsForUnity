#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Unity Project Settings UI (`Edit -> Project Settings -> Rils`) for managing
    /// incremental crate builds, bytecode pruning, and Unity API binding generation.
    internal sealed class RilsSettingsProvider : SettingsProvider
    {
        private bool _buildOnPlayMode = true;
        private RilsBytecodePruneSetting _editorPruneMode = RilsBytecodePruneSetting.Library;
        private RilsBytecodePruneSetting _playerPruneMode = RilsBytecodePruneSetting.Library;
        private List<string> _assemblies = new List<string>();
        private string _manifestDirectory = RilsProjectSettings.DefaultManifestDirectory;
        private string _csharpOutputDirectory = RilsProjectSettings.DefaultCSharpOutputDirectory;
        private string _newAssemblyName = string.Empty;
        private bool _loaded;

        private RilsSettingsProvider(string path, SettingsScope scope)
            : base(path, scope)
        {
            keywords = new HashSet<string>(new[]
            {
                "Rils", "Bindings", "Manifest", "Assemblies", "Crate", "Prune", "Build", "rils.toml"
            });
        }

        [SettingsProvider]
        internal static SettingsProvider CreateProvider() =>
            new RilsSettingsProvider("Project/Rils", SettingsScope.Project);

        private void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            ReloadFromSettings();
        }

        private void ReloadFromSettings()
        {
            RilsProjectSettings settings = RilsProjectSettings.instance;
            _buildOnPlayMode = settings.BuildOnPlayMode;
            _editorPruneMode = settings.EditorPruneMode;
            _playerPruneMode = settings.PlayerPruneMode;
            _manifestDirectory = settings.ManifestDirectory;
            _csharpOutputDirectory = settings.CSharpOutputDirectory;
            _assemblies = new List<string>(settings.BindingAssemblies);
        }

        public override void OnGUI(string searchContext)
        {
            EnsureLoaded();
            EditorGUILayout.Space(6);

            EditorGUILayout.LabelField("Incremental Crate Build & Pruning", EditorStyles.boldLabel);
            using (new EditorGUI.IndentLevelScope())
            {
                EditorGUILayout.HelpBox(
                    "Any Rils crate containing RilsBehaviour implementations acts as an independent entry crate " +
                    "and builds incrementally into Library/RilsBuild/<crate>.rilsbc (StreamingAssets/RilsBuild/ in Player builds). " +
                    "Pure library crates emit no runtime bytecode.",
                    MessageType.None);

                _buildOnPlayMode = EditorGUILayout.Toggle("Build On Enter Play Mode", _buildOnPlayMode);
                _editorPruneMode = (RilsBytecodePruneSetting)EditorGUILayout.EnumPopup(
                    "Editor Bytecode Prune",
                    _editorPruneMode);
                _playerPruneMode = (RilsBytecodePruneSetting)EditorGUILayout.EnumPopup(
                    "Player Bytecode Prune",
                    _playerPruneMode);

                List<RilsProjectAsset> crates = RilsProjectAssetDrawer.FindAllCrateAssets();
                int entryCount = crates.Count(c => c.HasEntries);
                int libCount = crates.Count - entryCount;
                EditorGUILayout.LabelField(
                    "Discovered Crates",
                    $"{entryCount} entry crate(s), {libCount} library/config crate(s)");

                EditorGUILayout.Space(4);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Build All Entry Crates", GUILayout.Height(24)))
                    {
                        SaveChanges();
                        RilsCrateBuildPipeline.BuildAllEntryArtifacts(_editorPruneMode, logSummary: true);
                    }
                    if (GUILayout.Button("Clear Build Cache", GUILayout.Height(24)))
                    {
                        RilsCrateBuildPipeline.ClearBuildCache();
                    }
                }
            }

            EditorGUILayout.Space(10);
            EditorGUILayout.LabelField("Unity API Binding Generation", EditorStyles.boldLabel);
            using (new EditorGUI.IndentLevelScope())
            {
                _manifestDirectory = EditorGUILayout.TextField("Host Manifest Directory", _manifestDirectory);
                _csharpOutputDirectory = EditorGUILayout.TextField("C# Binding Output", _csharpOutputDirectory);

                EditorGUILayout.Space(4);
                EditorGUILayout.LabelField("Bound Unity Assemblies", EditorStyles.miniBoldLabel);
                for (int index = 0; index < _assemblies.Count; index++)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        _assemblies[index] = EditorGUILayout.TextField(_assemblies[index]);
                        GUI.enabled = _assemblies.Count > 1;
                        if (GUILayout.Button("Remove", GUILayout.Width(68)))
                        {
                            _assemblies.RemoveAt(index);
                            GUI.enabled = true;
                            break;
                        }
                        GUI.enabled = true;
                    }
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    _newAssemblyName = EditorGUILayout.TextField("Add Assembly", _newAssemblyName);
                    if (GUILayout.Button("Add", GUILayout.Width(68)) && !string.IsNullOrWhiteSpace(_newAssemblyName))
                    {
                        string trimmed = _newAssemblyName.Trim();
                        if (!_assemblies.Contains(trimmed))
                        {
                            _assemblies.Add(trimmed);
                        }
                        _newAssemblyName = string.Empty;
                    }
                }
            }

            EditorGUILayout.Space(10);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Save Settings", GUILayout.Height(26)))
                {
                    SaveChanges();
                }
                if (GUILayout.Button("Generate Unity Bindings", GUILayout.Height(26)))
                {
                    SaveChanges();
                    EditorApplication.ExecuteMenuItem("Rils/Generate Unity Bindings");
                }
            }

            if (!RilsProjectSettings.ExistsOnDisk())
            {
                EditorGUILayout.Space(4);
                EditorGUILayout.HelpBox(
                    $"'{RilsProjectSettings.RelativeSettingsPath}' has not been saved yet. Click 'Save Settings' to persist it.",
                    MessageType.None);
            }
        }

        private void SaveChanges()
        {
            RilsProjectSettings settings = RilsProjectSettings.instance;
            settings.BuildOnPlayMode = _buildOnPlayMode;
            settings.EditorPruneMode = _editorPruneMode;
            settings.PlayerPruneMode = _playerPruneMode;
            settings.SetBindingConfiguration(_assemblies, _manifestDirectory, _csharpOutputDirectory);
            ReloadFromSettings();
        }
    }
}
