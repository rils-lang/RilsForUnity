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
        private bool _autoHotReloadInPlayMode = true;
        private RilsBytecodePruneSetting _editorPruneMode = RilsBytecodePruneSetting.Library;
        private RilsBytecodePruneSetting _playerPruneMode = RilsBytecodePruneSetting.Library;
        private RilsBindingEmissionMode _bindingEmissionMode = RilsBindingEmissionMode.Full;
        private bool _autoSyncBindingsOnCSharpRecompile = true;
        private bool _playerBuildTreeShakeBindings = true;
        private readonly HashSet<string> _selectedAssemblies = new HashSet<string>(StringComparer.Ordinal);
        private string _manifestDirectory = RilsProjectSettings.DefaultManifestDirectory;
        private string _csharpOutputDirectory = RilsProjectSettings.DefaultCSharpOutputDirectory;
        private string _assemblySearch = string.Empty;
        private bool _showSelectedOnly;
        private bool _showEngineModules = true;
        private bool _showPackageAssemblies = true;
        private Vector2 _assemblyScrollPosition;
        private bool _loaded;

        private static GUIStyle? _countLabelStyle;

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
            _autoHotReloadInPlayMode = settings.AutoHotReloadInPlayMode;
            _editorPruneMode = settings.EditorPruneMode;
            _playerPruneMode = settings.PlayerPruneMode;
            _bindingEmissionMode = settings.BindingEmissionMode;
            _autoSyncBindingsOnCSharpRecompile = settings.AutoSyncBindingsOnCSharpRecompile;
            _playerBuildTreeShakeBindings = settings.PlayerBuildTreeShakeBindings;
            _manifestDirectory = settings.ManifestDirectory;
            _csharpOutputDirectory = settings.CSharpOutputDirectory;
            _selectedAssemblies.Clear();
            foreach (string assembly in settings.BindingAssemblies)
            {
                if (!string.IsNullOrWhiteSpace(assembly))
                {
                    _selectedAssemblies.Add(assembly.Trim());
                }
            }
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
                _autoHotReloadInPlayMode = EditorGUILayout.Toggle(
                    new GUIContent(
                        "Auto Hot-Reload In Play Mode",
                        "Automatically recompile changed .rils crates and swap the live VM in-place during Play Mode (preserving behaviour field state, zero Domain Reload)."),
                    _autoHotReloadInPlayMode);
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
            DrawBindingSection();

            if (!RilsProjectSettings.ExistsOnDisk())
            {
                EditorGUILayout.Space(6);
                EditorGUILayout.HelpBox(
                    $"'{RilsProjectSettings.RelativeSettingsPath}' has not been saved yet. Click 'Save Settings' or 'Save & Regenerate Bindings' to persist it.",
                    MessageType.None);
            }
        }

        private void DrawBindingSection()
        {
            EditorGUILayout.LabelField("Unity API Binding Generation", EditorStyles.boldLabel);
            using (new EditorGUI.IndentLevelScope())
            {
                _manifestDirectory = EditorGUILayout.TextField("Host Manifest Directory", _manifestDirectory);
                _csharpOutputDirectory = EditorGUILayout.TextField("C# Binding Output", _csharpOutputDirectory);
                _bindingEmissionMode = (RilsBindingEmissionMode)EditorGUILayout.EnumPopup(
                    new GUIContent(
                        "Editor Binding Emission",
                        "Full: emit static C# bindings for all scanned APIs.\nDemandDriven: tree-shake C# bindings to only Unity APIs used by Rils scripts (new APIs run in Editor via compiled Expression delegates without Domain Reload)."),
                    _bindingEmissionMode);
                _autoSyncBindingsOnCSharpRecompile = EditorGUILayout.Toggle(
                    new GUIContent(
                        "Piggyback Sync On C# Edit",
                        "Automatically flush pending static/monomorphized bindings whenever you edit a C# script, avoiding extra Domain Reloads."),
                    _autoSyncBindingsOnCSharpRecompile);
                _playerBuildTreeShakeBindings = EditorGUILayout.Toggle(
                    new GUIContent(
                        "Player Build Tree-Shaking",
                        "Enforce demand-driven Tree-Shaking + ForceMonomorphized static bindings during Player Builds for minimum IL2CPP size and maximum speed."),
                    _playerBuildTreeShakeBindings);

                bool pendingSync = RilsHostUsageStore.HasPendingStaticSync();
                int dynamicFallbackCount = RilsEditorDynamicHostBinder.LastDynamicFallbackCount;
                if (pendingSync || dynamicFallbackCount > 0)
                {
                    EditorGUILayout.HelpBox(
                        $"Static binding sync pending (last Play Mode dynamic Expression fallbacks: {dynamicFallbackCount}). " +
                        "Click 'Sync Generated Bindings' or edit any C# script to flush static C# specializations.",
                        MessageType.Info);
                }

                IReadOnlyList<UnityBindingAssemblyEntry> available = UnityBindingAssemblyCatalog.GetAvailableAssemblies();
                var availableNames = new HashSet<string>(available.Select(e => e.Name), StringComparer.Ordinal);
                int selectedTypes = available
                    .Where(e => _selectedAssemblies.Contains(e.Name))
                    .Sum(e => e.SupportedTypeCount);

                EditorGUILayout.Space(6);
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(
                        $"Supported Project Assemblies ({_selectedAssemblies.Count} selected / {available.Count} available, ~{selectedTypes:N0} types)",
                        EditorStyles.miniBoldLabel);
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("Refresh", EditorStyles.miniButton, GUILayout.Width(64)))
                    {
                        UnityBindingAssemblyCatalog.GetAvailableAssemblies(forceRefresh: true);
                    }
                }

                // Filter & quick-action toolbar
                using (new EditorGUILayout.HorizontalScope())
                {
                    _assemblySearch = EditorGUILayout.TextField(_assemblySearch, EditorStyles.toolbarSearchField);
                    if (!string.IsNullOrEmpty(_assemblySearch)
                        && GUILayout.Button("×", EditorStyles.toolbarButton, GUILayout.Width(20)))
                    {
                        _assemblySearch = string.Empty;
                        GUI.FocusControl(null);
                    }
                    _showSelectedOnly = GUILayout.Toggle(
                        _showSelectedOnly,
                        "Selected Only",
                        EditorStyles.toolbarButton,
                        GUILayout.Width(94));
                    if (GUILayout.Button("Core Only", EditorStyles.toolbarButton, GUILayout.Width(72)))
                    {
                        _selectedAssemblies.Clear();
                        _selectedAssemblies.Add("UnityEngine.CoreModule");
                    }
                }

                if (_selectedAssemblies.Count == 0)
                {
                    EditorGUILayout.HelpBox(
                        "Select at least one assembly before regenerating Unity bindings.",
                        MessageType.Error);
                }
                else if (!_selectedAssemblies.Contains("UnityEngine.CoreModule"))
                {
                    EditorGUILayout.HelpBox(
                        "UnityEngine.CoreModule is unchecked. RilsBehaviour scripts require unity_engine::GameObject from CoreModule.",
                        MessageType.Warning);
                }

                // Scrollable grouped checkbox list
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                using (var scroll = new EditorGUILayout.ScrollViewScope(_assemblyScrollPosition, GUILayout.Height(260)))
                {
                    _assemblyScrollPosition = scroll.scrollPosition;

                    List<UnityBindingAssemblyEntry> engineModules = FilterEntries(
                        available, UnityBindingAssemblyCategory.UnityEngineModule);
                    List<UnityBindingAssemblyEntry> packageAssemblies = FilterEntries(
                        available, UnityBindingAssemblyCategory.PackageOrProject);
                    List<string> missingAssemblies = _selectedAssemblies
                        .Where(name => !availableNames.Contains(name))
                        .Where(MatchesSearch)
                        .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    DrawCategoryGroup(
                        "Unity Engine Modules",
                        ref _showEngineModules,
                        engineModules,
                        available.Count(e => e.Category == UnityBindingAssemblyCategory.UnityEngineModule));

                    if (packageAssemblies.Count > 0 || available.Any(e => e.Category == UnityBindingAssemblyCategory.PackageOrProject))
                    {
                        EditorGUILayout.Space(4);
                        DrawCategoryGroup(
                            "Packages & Project Assemblies (.asmdef)",
                            ref _showPackageAssemblies,
                            packageAssemblies,
                            available.Count(e => e.Category == UnityBindingAssemblyCategory.PackageOrProject));
                    }

                    if (missingAssemblies.Count > 0)
                    {
                        EditorGUILayout.Space(6);
                        EditorGUILayout.LabelField("Unavailable / Unloaded Configured Assemblies", EditorStyles.miniBoldLabel);
                        foreach (string missing in missingAssemblies)
                        {
                            using (new EditorGUILayout.HorizontalScope())
                            {
                                EditorGUILayout.LabelField($"{missing}  (not loaded)");
                                if (GUILayout.Button("Remove", EditorStyles.miniButton, GUILayout.Width(64)))
                                {
                                    _selectedAssemblies.Remove(missing);
                                    break;
                                }
                            }
                        }
                    }

                    if (engineModules.Count == 0 && packageAssemblies.Count == 0 && missingAssemblies.Count == 0)
                    {
                        EditorGUILayout.LabelField("No matching assemblies.", EditorStyles.centeredGreyMiniLabel);
                    }
                }

                EditorGUILayout.Space(8);
                bool canSave = _selectedAssemblies.Count > 0;
                using (new EditorGUI.DisabledScope(!canSave))
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Save Settings", GUILayout.Height(26)))
                    {
                        SaveChanges();
                    }
                    if (GUILayout.Button("Save & Regenerate Bindings", GUILayout.Height(26)))
                    {
                        SaveChanges();
                        EditorApplication.ExecuteMenuItem("Rils/Generate Unity Bindings");
                    }
                    if (GUILayout.Button("Sync Generated Bindings", GUILayout.Height(26)))
                    {
                        SaveChanges();
                        EditorApplication.ExecuteMenuItem("Rils/Sync Generated Bindings");
                    }
                }
            }
        }

        private List<UnityBindingAssemblyEntry> FilterEntries(
            IReadOnlyList<UnityBindingAssemblyEntry> all,
            UnityBindingAssemblyCategory category)
        {
            var filtered = new List<UnityBindingAssemblyEntry>();
            for (int index = 0; index < all.Count; index++)
            {
                UnityBindingAssemblyEntry entry = all[index];
                if (entry.Category != category) continue;
                if (_showSelectedOnly && !_selectedAssemblies.Contains(entry.Name)) continue;
                if (!MatchesSearch(entry.Name)) continue;
                filtered.Add(entry);
            }
            return filtered;
        }

        private bool MatchesSearch(string name) =>
            string.IsNullOrWhiteSpace(_assemblySearch)
            || name.IndexOf(_assemblySearch.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;

        private void DrawCategoryGroup(
            string title,
            ref bool expanded,
            List<UnityBindingAssemblyEntry> visibleEntries,
            int totalInCategory)
        {
            int selectedInVisible = visibleEntries.Count(e => _selectedAssemblies.Contains(e.Name));
            string header = $"{title}  ({selectedInVisible} selected / {visibleEntries.Count}" +
                            (visibleEntries.Count != totalInCategory ? $" of {totalInCategory}" : string.Empty) +
                            ")";
            expanded = EditorGUILayout.Foldout(expanded, header, toggleOnLabelClick: true, EditorStyles.foldoutHeader);
            if (!expanded) return;

            GUIStyle countStyle = GetCountLabelStyle();
            using (new EditorGUI.IndentLevelScope())
            {
                foreach (UnityBindingAssemblyEntry entry in visibleEntries)
                {
                    bool isSelected = _selectedAssemblies.Contains(entry.Name);
                    string label = string.Equals(entry.Name, "UnityEngine.CoreModule", StringComparison.Ordinal)
                        ? $"{entry.Name}  (Core)"
                        : entry.Name;
                    var content = new GUIContent(label, $"{entry.Name}\n{entry.SourceHint}\n{entry.SupportedTypeCount} bindable types");

                    using (new EditorGUILayout.HorizontalScope())
                    {
                        bool next = EditorGUILayout.ToggleLeft(content, isSelected);
                        if (next != isSelected)
                        {
                            if (next) _selectedAssemblies.Add(entry.Name);
                            else _selectedAssemblies.Remove(entry.Name);
                        }
                        GUILayout.Label($"{entry.SupportedTypeCount} types", countStyle, GUILayout.Width(76));
                    }
                }
            }
        }

        private static GUIStyle GetCountLabelStyle()
        {
            if (_countLabelStyle == null)
            {
                _countLabelStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    alignment = TextAnchor.MiddleRight,
                    normal = { textColor = new Color(0.6f, 0.6f, 0.6f, 1f) },
                };
            }
            return _countLabelStyle;
        }

        private void SaveChanges()
        {
            RilsProjectSettings settings = RilsProjectSettings.instance;
            settings.BuildOnPlayMode = _buildOnPlayMode;
            settings.AutoHotReloadInPlayMode = _autoHotReloadInPlayMode;
            settings.EditorPruneMode = _editorPruneMode;
            settings.PlayerPruneMode = _playerPruneMode;
            settings.BindingEmissionMode = _bindingEmissionMode;
            settings.AutoSyncBindingsOnCSharpRecompile = _autoSyncBindingsOnCSharpRecompile;
            settings.PlayerBuildTreeShakeBindings = _playerBuildTreeShakeBindings;

            // Keep deterministic ordering: CoreModule first, then alphabetical.
            List<string> ordered = _selectedAssemblies
                .OrderBy(name => string.Equals(name, "UnityEngine.CoreModule", StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(name => name, StringComparer.Ordinal)
                .ToList();
            settings.SetBindingConfiguration(ordered, _manifestDirectory, _csharpOutputDirectory);
            ReloadFromSettings();
        }
    }
}
