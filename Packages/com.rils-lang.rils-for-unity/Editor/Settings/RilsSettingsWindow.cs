#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using EnumField = UnityEngine.UIElements.EnumField;
using IntegerField = UnityEngine.UIElements.IntegerField;

namespace Rils.Unity.Editor
{
    /// Dedicated UI Toolkit configuration window (`Rils > Settings` / `Window > Rils > Settings`)
    /// replacing the legacy `Project Settings > Rils` IMGUI provider.
    internal sealed class RilsSettingsWindow : EditorWindow
    {
        private bool _buildOnPlayMode = true;
        private bool _autoCompileInEditMode = true;
        private bool _blockPlayModeOnCompileErrors = true;
        private bool _autoHotReloadInPlayMode = true;
        private RilsBytecodePruneSetting _editorPruneMode = RilsBytecodePruneSetting.Library;
        private RilsBytecodePruneSetting _playerPruneMode = RilsBytecodePruneSetting.Library;
        private RilsBindingEmissionMode _bindingEmissionMode = RilsBindingEmissionMode.Full;
        private bool _autoSyncBindingsOnCSharpRecompile = true;
        private bool _playerBuildTreeShakeBindings = true;
        private bool _enableDebuggerServer = true;
        private int _debuggerPort = RilsDapServer.DefaultPort;
        private bool _debugDisableInlining = false;
        private readonly HashSet<string> _selectedAssemblies = new HashSet<string>(StringComparer.Ordinal);
        private string _manifestDirectory = RilsProjectSettings.DefaultManifestDirectory;
        private string _csharpOutputDirectory = RilsProjectSettings.DefaultCSharpOutputDirectory;
        private string _assemblySearch = string.Empty;
        private bool _showSelectedOnly;
        private bool _showEngineModules = true;
        private bool _showPackageAssemblies = true;
        private bool _dirty;

        // UI references
        private Label? _crateSummaryLabel;
        private Label? _dirtyBadge;
        private HelpBox? _pendingSyncBanner;
        private HelpBox? _unsavedFileBanner;
        private HelpBox? _assemblyValidationBanner;
        private Label? _assemblySummaryLabel;
        private ScrollView? _assemblyListScroll;

        private Toggle? _buildOnPlayToggle;
        private Toggle? _autoCompileInEditModeToggle;
        private Toggle? _blockPlayModeOnCompileErrorsToggle;
        private Toggle? _autoHotReloadToggle;
        private EnumField? _editorPruneField;
        private EnumField? _playerPruneField;
        private TextField? _manifestDirField;
        private TextField? _csharpOutputDirField;
        private EnumField? _bindingEmissionField;
        private Toggle? _piggybackSyncToggle;
        private Toggle? _playerTreeShakeToggle;
        private Toggle? _enableDebuggerToggle;
        private IntegerField? _debuggerPortField;
        private Toggle? _debugDisableInliningToggle;

        private Button? _revertButton;
        private Button? _saveButton;
        private Button? _saveAndRegenButton;
        private Button? _syncBindingsButton;

        [MenuItem("Rils/Settings", priority = 2)]
        [MenuItem("Window/Rils/Settings", priority = 101)]
        internal static void ShowWindow()
        {
            var window = GetWindow<RilsSettingsWindow>("Rils Settings");
            window.minSize = new Vector2(560f, 520f);
            window.Show();
        }

        private void OnEnable()
        {
            ReloadFromSettings();
        }

        public void CreateGUI()
        {
            ReloadFromSettings();
            VisualElement root = rootVisualElement;
            root.Clear();
            RilsUiToolkitTheme.Apply(root);

            // --- Header bar ---
            var header = new VisualElement();
            header.AddToClassList("rils-header-bar");

            var titleLabel = new Label("Rils Settings");
            titleLabel.AddToClassList("rils-header-title");
            header.Add(titleLabel);

            _crateSummaryLabel = new Label();
            _crateSummaryLabel.AddToClassList("rils-header-subtitle");
            header.Add(_crateSummaryLabel);

            var headerSpacer = new VisualElement();
            headerSpacer.AddToClassList("rils-toolbar-spacer");
            header.Add(headerSpacer);

            _dirtyBadge = RilsUiToolkitTheme.CreateBadge("Unsaved Changes", "rils-badge--warn");
            _dirtyBadge.style.display = DisplayStyle.None;
            header.Add(_dirtyBadge);

            var openDashboardBtn = new Button(RilsDashboardWindow.ShowWindow) { text = "Dashboard" };
            openDashboardBtn.AddToClassList("rils-btn-sm");
            header.Add(openDashboardBtn);

            root.Add(header);

            // --- Main scrollable content ---
            var mainScroll = new ScrollView(ScrollViewMode.Vertical);
            mainScroll.AddToClassList("rils-content-scroll");
            root.Add(mainScroll);

            _unsavedFileBanner = new HelpBox(
                $"'{RilsProjectSettings.RelativeSettingsPath}' has not been saved yet. Click 'Save Settings' or 'Save & Regenerate Bindings' to persist it.",
                HelpBoxMessageType.Info);
            _unsavedFileBanner.AddToClassList("rils-helpbox");
            mainScroll.Add(_unsavedFileBanner);

            _pendingSyncBanner = new HelpBox(string.Empty, HelpBoxMessageType.Info);
            _pendingSyncBanner.AddToClassList("rils-helpbox");
            mainScroll.Add(_pendingSyncBanner);

            mainScroll.Add(BuildBuildAndHotReloadCard());
            mainScroll.Add(BuildDebuggerCard());
            mainScroll.Add(BuildBindingConfigCard());
            mainScroll.Add(BuildAssembliesCard());

            // --- Sticky footer ---
            var footer = new VisualElement();
            footer.AddToClassList("rils-footer");

            _revertButton = new Button(() =>
            {
                ReloadFromSettings();
                SyncUiFromModel();
                RebuildAssemblyList();
                RefreshStatusIndicators();
            })
            {
                text = "Revert",
                tooltip = "Discard unsaved changes and reload from ProjectSettings/RilsSettings.asset.",
            };
            _revertButton.AddToClassList("rils-btn");
            footer.Add(_revertButton);

            var footerSpacer = new VisualElement();
            footerSpacer.AddToClassList("rils-toolbar-spacer");
            footer.Add(footerSpacer);

            _saveButton = new Button(SaveChanges) { text = "Save Settings" };
            _saveButton.AddToClassList("rils-btn");
            footer.Add(_saveButton);

            _syncBindingsButton = new Button(() =>
            {
                SaveChanges();
                EditorApplication.ExecuteMenuItem("Rils/Sync Generated Bindings");
                RefreshStatusIndicators();
            })
            {
                text = "Sync Generated Bindings",
                tooltip = "Flush pending demand-driven and monomorphized static C# bindings from current usage.",
            };
            _syncBindingsButton.AddToClassList("rils-btn");
            footer.Add(_syncBindingsButton);

            _saveAndRegenButton = new Button(() =>
            {
                SaveChanges();
                EditorApplication.ExecuteMenuItem("Rils/Generate Unity Bindings");
                RefreshStatusIndicators();
            })
            {
                text = "Save & Regenerate Bindings",
                tooltip = "Save settings and scan selected assemblies to regenerate host manifests and C# bindings.",
            };
            _saveAndRegenButton.AddToClassList("rils-btn");
            _saveAndRegenButton.AddToClassList("rils-btn-primary");
            _saveAndRegenButton.style.marginRight = 0;
            footer.Add(_saveAndRegenButton);

            root.Add(footer);

            SyncUiFromModel();
            RebuildAssemblyList();
            RefreshStatusIndicators();
        }

        private VisualElement BuildBuildAndHotReloadCard()
        {
            var card = new VisualElement();
            card.AddToClassList("rils-card");

            var title = new Label("Incremental Crate Build & PlayMode Hot-Reload");
            title.AddToClassList("rils-section-title");
            card.Add(title);

            var desc = new Label(
                "Any Rils crate containing RilsBehaviour implementations acts as an independent entry crate " +
                "and builds incrementally into Library/RilsBuild/<crate>.rilsbc (StreamingAssets/RilsBuild/ in Player builds). " +
                "Pure library crates emit no standalone runtime bytecode.");
            desc.AddToClassList("rils-description");
            card.Add(desc);

            _buildOnPlayToggle = new Toggle("Build On Enter Play Mode");
            _buildOnPlayToggle.AddToClassList("rils-field");
            _buildOnPlayToggle.RegisterValueChangedCallback(evt =>
            {
                _buildOnPlayMode = evt.newValue;
                MarkDirty();
            });
            card.Add(_buildOnPlayToggle);

            _autoCompileInEditModeToggle = new Toggle("Auto Compile In Edit Mode")
            {
                tooltip = "Incrementally recompile edited .rils crates in Edit Mode so compile errors stay sticky in the Unity Console until fixed.",
            };
            _autoCompileInEditModeToggle.AddToClassList("rils-field");
            _autoCompileInEditModeToggle.RegisterValueChangedCallback(evt =>
            {
                _autoCompileInEditMode = evt.newValue;
                MarkDirty();
            });
            card.Add(_autoCompileInEditModeToggle);

            _blockPlayModeOnCompileErrorsToggle = new Toggle("Block Play Mode On Compile Errors")
            {
                tooltip = "Prevent entering Play Mode while any Rils crate or script has unresolved compile errors (matching C# compiler behavior).",
            };
            _blockPlayModeOnCompileErrorsToggle.AddToClassList("rils-field");
            _blockPlayModeOnCompileErrorsToggle.RegisterValueChangedCallback(evt =>
            {
                _blockPlayModeOnCompileErrors = evt.newValue;
                MarkDirty();
            });
            card.Add(_blockPlayModeOnCompileErrorsToggle);

            _autoHotReloadToggle = new Toggle("Auto Hot-Reload In Play Mode")
            {
                tooltip = "Automatically recompile changed .rils crates and swap the live VM in-place during Play Mode (preserving behaviour field state, zero Domain Reload).",
            };
            _autoHotReloadToggle.AddToClassList("rils-field");
            _autoHotReloadToggle.RegisterValueChangedCallback(evt =>
            {
                _autoHotReloadInPlayMode = evt.newValue;
                MarkDirty();
            });
            card.Add(_autoHotReloadToggle);

            _editorPruneField = new EnumField("Editor Bytecode Prune", _editorPruneMode);
            _editorPruneField.AddToClassList("rils-field");
            _editorPruneField.RegisterValueChangedCallback(evt =>
            {
                _editorPruneMode = (RilsBytecodePruneSetting)evt.newValue;
                MarkDirty();
            });
            card.Add(_editorPruneField);

            _playerPruneField = new EnumField("Player Bytecode Prune", _playerPruneMode);
            _playerPruneField.AddToClassList("rils-field");
            _playerPruneField.RegisterValueChangedCallback(evt =>
            {
                _playerPruneMode = (RilsBytecodePruneSetting)evt.newValue;
                MarkDirty();
            });
            card.Add(_playerPruneField);

            var actions = new VisualElement();
            actions.AddToClassList("rils-row-actions");

            var buildAllBtn = new Button(() =>
            {
                SaveChanges();
                RilsCrateBuildPipeline.BuildAllEntryArtifacts(_editorPruneMode, logSummary: true);
                RefreshStatusIndicators();
            })
            { text = "Build All Entry Crates" };
            buildAllBtn.AddToClassList("rils-btn");
            actions.Add(buildAllBtn);

            var clearCacheBtn = new Button(() =>
            {
                RilsCrateBuildPipeline.ClearBuildCache();
                RefreshStatusIndicators();
            })
            { text = "Clear Build Cache" };
            clearCacheBtn.AddToClassList("rils-btn");
            actions.Add(clearCacheBtn);

            var syncDepsBtn = new Button(() =>
            {
                RilsProjectDependencySync.SyncAllCrates(logSummary: true);
                RefreshStatusIndicators();
            })
            { text = "Sync Crate Dependency Paths" };
            syncDepsBtn.AddToClassList("rils-btn");
            actions.Add(syncDepsBtn);

            card.Add(actions);
            return card;
        }

        private VisualElement BuildDebuggerCard()
        {
            var card = new VisualElement();
            card.AddToClassList("rils-card");

            var title = new Label("Source-Level Debugger (DAP over TCP)");
            title.AddToClassList("rils-section-title");
            card.Add(title);

            var desc = new Label(
                "Runs an embedded Debug Adapter Protocol (DAP) TCP server in Editor Play Mode (127.0.0.1) " +
                "and Development Builds (0.0.0.0). Zero overhead when no debugger is attached; compiled out of Release builds.");
            desc.AddToClassList("rils-description");
            card.Add(desc);

            _enableDebuggerToggle = new Toggle("Enable DAP Debugger Server")
            {
                tooltip = "Start the TCP DAP listener automatically when entering Play Mode so VS Code can attach breakpoints.",
            };
            _enableDebuggerToggle.AddToClassList("rils-field");
            _enableDebuggerToggle.RegisterValueChangedCallback(evt =>
            {
                _enableDebuggerServer = evt.newValue;
                MarkDirty();
            });
            card.Add(_enableDebuggerToggle);

            _debuggerPortField = new IntegerField("Debugger TCP Port")
            {
                tooltip = "TCP port for VS Code DAP attach (default 27910).",
            };
            _debuggerPortField.AddToClassList("rils-field");
            _debuggerPortField.RegisterValueChangedCallback(evt =>
            {
                _debuggerPort = Math.Clamp(evt.newValue, 1024, 65535);
                MarkDirty();
            });
            card.Add(_debuggerPortField);

            _debugDisableInliningToggle = new Toggle("Disable Inlining For Accurate Stepping")
            {
                tooltip = "When enabled, Editor builds disable MIR function inlining so Step Into / Step Over match .rils source lines 1:1. Release Player builds always keep inlining enabled.",
            };
            _debugDisableInliningToggle.AddToClassList("rils-field");
            _debugDisableInliningToggle.RegisterValueChangedCallback(evt =>
            {
                _debugDisableInlining = evt.newValue;
                MarkDirty();
            });
            card.Add(_debugDisableInliningToggle);

            var actions = new VisualElement();
            actions.AddToClassList("rils-row-actions");

            var writeLaunchBtn = new Button(() =>
            {
                SaveChanges();
                WriteVsCodeLaunchJson(_debuggerPort);
            })
            {
                text = "Create/Update .vscode/launch.json",
                tooltip = "Writes Attach to Unity Editor & Remote Dev Build debug configurations into .vscode/launch.json.",
            };
            writeLaunchBtn.AddToClassList("rils-btn");
            actions.Add(writeLaunchBtn);

            card.Add(actions);
            return card;
        }

        private static void WriteVsCodeLaunchJson(int port)
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string vscodeDir = Path.Combine(projectRoot, ".vscode");
            string launchPath = Path.Combine(vscodeDir, "launch.json");
            Directory.CreateDirectory(vscodeDir);
            string json = "{\n" +
                "  \"version\": \"0.2.0\",\n" +
                "  \"configurations\": [\n" +
                "    {\n" +
                "      \"type\": \"rils\",\n" +
                "      \"request\": \"attach\",\n" +
                "      \"name\": \"Attach to Rils (Unity Editor)\",\n" +
                "      \"host\": \"127.0.0.1\",\n" +
                $"      \"port\": {port}\n" +
                "    },\n" +
                "    {\n" +
                "      \"type\": \"rils\",\n" +
                "      \"request\": \"attach\",\n" +
                "      \"name\": \"Attach to Rils (Remote Dev Build)\",\n" +
                "      \"host\": \"${input:rilsDeviceIp}\",\n" +
                $"      \"port\": {port}\n" +
                "    }\n" +
                "  ],\n" +
                "  \"inputs\": [\n" +
                "    {\n" +
                "      \"id\": \"rilsDeviceIp\",\n" +
                "      \"type\": \"promptString\",\n" +
                "      \"description\": \"Remote Development Build IP address\",\n" +
                "      \"default\": \"192.168.1.100\"\n" +
                "    }\n" +
                "  ]\n" +
                "}\n";
            File.WriteAllText(launchPath, json, new UTF8Encoding(false));
            Debug.Log($"[RilsDebugger] Wrote VS Code attach configuration to '{launchPath}'.");
        }

        private VisualElement BuildBindingConfigCard()
        {
            var card = new VisualElement();
            card.AddToClassList("rils-card");

            var title = new Label("Unity API Binding Generation");
            title.AddToClassList("rils-section-title");
            card.Add(title);

            _manifestDirField = new TextField("Host Manifest Directory");
            _manifestDirField.AddToClassList("rils-field");
            _manifestDirField.RegisterValueChangedCallback(evt =>
            {
                _manifestDirectory = evt.newValue;
                MarkDirty();
            });
            card.Add(_manifestDirField);

            _csharpOutputDirField = new TextField("C# Binding Output");
            _csharpOutputDirField.AddToClassList("rils-field");
            _csharpOutputDirField.RegisterValueChangedCallback(evt =>
            {
                _csharpOutputDirectory = evt.newValue;
                MarkDirty();
            });
            card.Add(_csharpOutputDirField);

            _bindingEmissionField = new EnumField("Editor Binding Emission", _bindingEmissionMode)
            {
                tooltip = "Full: emit static C# bindings for all scanned APIs.\nDemandDriven: tree-shake C# bindings to only Unity APIs used by Rils scripts (new APIs run in Editor via compiled Expression delegates without Domain Reload).",
            };
            _bindingEmissionField.AddToClassList("rils-field");
            _bindingEmissionField.RegisterValueChangedCallback(evt =>
            {
                _bindingEmissionMode = (RilsBindingEmissionMode)evt.newValue;
                MarkDirty();
            });
            card.Add(_bindingEmissionField);

            _piggybackSyncToggle = new Toggle("Piggyback Sync On C# Edit")
            {
                tooltip = "Automatically flush pending static/monomorphized bindings whenever you edit a C# script, avoiding extra Domain Reloads.",
            };
            _piggybackSyncToggle.AddToClassList("rils-field");
            _piggybackSyncToggle.RegisterValueChangedCallback(evt =>
            {
                _autoSyncBindingsOnCSharpRecompile = evt.newValue;
                MarkDirty();
            });
            card.Add(_piggybackSyncToggle);

            _playerTreeShakeToggle = new Toggle("Player Build Tree-Shaking")
            {
                tooltip = "Enforce demand-driven Tree-Shaking + ForceMonomorphized static bindings during Player Builds for minimum IL2CPP size and maximum speed.",
            };
            _playerTreeShakeToggle.AddToClassList("rils-field");
            _playerTreeShakeToggle.RegisterValueChangedCallback(evt =>
            {
                _playerBuildTreeShakeBindings = evt.newValue;
                MarkDirty();
            });
            card.Add(_playerTreeShakeToggle);

            return card;
        }

        private VisualElement BuildAssembliesCard()
        {
            var card = new VisualElement();
            card.AddToClassList("rils-card");

            var header = new VisualElement();
            header.AddToClassList("rils-card-header");

            _assemblySummaryLabel = new Label("Supported Project Assemblies");
            _assemblySummaryLabel.AddToClassList("rils-card-title");
            header.Add(_assemblySummaryLabel);

            var spacer = new VisualElement();
            spacer.AddToClassList("rils-toolbar-spacer");
            header.Add(spacer);

            var refreshBtn = new Button(() =>
            {
                UnityBindingAssemblyCatalog.GetAvailableAssemblies(forceRefresh: true);
                RebuildAssemblyList();
                RefreshStatusIndicators();
            })
            { text = "Refresh" };
            refreshBtn.AddToClassList("rils-btn-sm");
            header.Add(refreshBtn);

            card.Add(header);

            // Search & filter bar
            var filterBar = new VisualElement();
            filterBar.AddToClassList("rils-assembly-toolbar");

            var searchField = new ToolbarSearchField { value = _assemblySearch };
            searchField.AddToClassList("rils-search");
            searchField.style.flexGrow = 1;
            searchField.style.maxWidth = StyleKeyword.None;
            searchField.RegisterValueChangedCallback(evt =>
            {
                _assemblySearch = evt.newValue ?? string.Empty;
                RebuildAssemblyList();
            });
            filterBar.Add(searchField);

            var selectedOnlyToggle = new Toggle { text = "Selected Only", value = _showSelectedOnly };
            selectedOnlyToggle.style.marginRight = 8;
            selectedOnlyToggle.RegisterValueChangedCallback(evt =>
            {
                _showSelectedOnly = evt.newValue;
                RebuildAssemblyList();
            });
            filterBar.Add(selectedOnlyToggle);

            var coreOnlyBtn = new Button(() =>
            {
                _selectedAssemblies.Clear();
                _selectedAssemblies.Add("UnityEngine.CoreModule");
                MarkDirty();
                RebuildAssemblyList();
                RefreshStatusIndicators();
            })
            { text = "Core Only" };
            coreOnlyBtn.AddToClassList("rils-btn-sm");
            filterBar.Add(coreOnlyBtn);

            card.Add(filterBar);

            _assemblyValidationBanner = new HelpBox(string.Empty, HelpBoxMessageType.Warning);
            _assemblyValidationBanner.AddToClassList("rils-helpbox");
            _assemblyValidationBanner.style.display = DisplayStyle.None;
            card.Add(_assemblyValidationBanner);

            _assemblyListScroll = new ScrollView(ScrollViewMode.Vertical);
            _assemblyListScroll.AddToClassList("rils-assembly-scroll");
            card.Add(_assemblyListScroll);

            return card;
        }

        private void RebuildAssemblyList()
        {
            if (_assemblyListScroll == null) return;
            _assemblyListScroll.Clear();

            IReadOnlyList<UnityBindingAssemblyEntry> available = UnityBindingAssemblyCatalog.GetAvailableAssemblies();
            var availableNames = new HashSet<string>(available.Select(e => e.Name), StringComparer.Ordinal);

            List<UnityBindingAssemblyEntry> engineModules = FilterEntries(
                available, UnityBindingAssemblyCategory.UnityEngineModule);
            List<UnityBindingAssemblyEntry> packageAssemblies = FilterEntries(
                available, UnityBindingAssemblyCategory.PackageOrProject);
            List<string> missingAssemblies = _selectedAssemblies
                .Where(name => !availableNames.Contains(name))
                .Where(MatchesSearch)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            AddCategoryFoldout(
                _assemblyListScroll,
                "Unity Engine Modules",
                _showEngineModules,
                v => _showEngineModules = v,
                engineModules,
                available.Count(e => e.Category == UnityBindingAssemblyCategory.UnityEngineModule));

            int totalPackages = available.Count(e => e.Category == UnityBindingAssemblyCategory.PackageOrProject);
            if (packageAssemblies.Count > 0 || totalPackages > 0)
            {
                AddCategoryFoldout(
                    _assemblyListScroll,
                    "Packages & Project Assemblies (.asmdef)",
                    _showPackageAssemblies,
                    v => _showPackageAssemblies = v,
                    packageAssemblies,
                    totalPackages);
            }

            if (missingAssemblies.Count > 0)
            {
                var missingTitle = new Label("Unavailable / Unloaded Configured Assemblies");
                missingTitle.AddToClassList("rils-section-title");
                missingTitle.style.marginTop = 8;
                _assemblyListScroll.Add(missingTitle);

                foreach (string missing in missingAssemblies)
                {
                    string captured = missing;
                    var row = new VisualElement();
                    row.AddToClassList("rils-assembly-row");

                    var label = new Label($"{captured}  (not loaded)");
                    label.AddToClassList("rils-assembly-toggle");
                    label.AddToClassList("rils-muted");
                    row.Add(label);

                    var removeBtn = new Button(() =>
                    {
                        _selectedAssemblies.Remove(captured);
                        MarkDirty();
                        RebuildAssemblyList();
                        RefreshStatusIndicators();
                    })
                    { text = "Remove" };
                    removeBtn.AddToClassList("rils-btn-sm");
                    row.Add(removeBtn);

                    _assemblyListScroll.Add(row);
                }
            }

            if (engineModules.Count == 0 && packageAssemblies.Count == 0 && missingAssemblies.Count == 0)
            {
                var empty = new Label("No matching assemblies.");
                empty.AddToClassList("rils-muted");
                empty.style.unityTextAlign = TextAnchor.MiddleCenter;
                empty.style.marginTop = 16;
                _assemblyListScroll.Add(empty);
            }
        }

        private void AddCategoryFoldout(
            VisualElement container,
            string title,
            bool initialExpanded,
            Action<bool> onExpandedChanged,
            List<UnityBindingAssemblyEntry> visibleEntries,
            int totalInCategory)
        {
            int selectedInVisible = visibleEntries.Count(e => _selectedAssemblies.Contains(e.Name));
            string headerText = $"{title}  ({selectedInVisible} selected / {visibleEntries.Count}" +
                                (visibleEntries.Count != totalInCategory ? $" of {totalInCategory}" : string.Empty) +
                                ")";

            var foldout = new Foldout { text = headerText, value = initialExpanded };
            foldout.style.marginBottom = 4;
            foldout.RegisterValueChangedCallback(evt => onExpandedChanged(evt.newValue));

            foreach (UnityBindingAssemblyEntry entry in visibleEntries)
            {
                UnityBindingAssemblyEntry captured = entry;
                bool isSelected = _selectedAssemblies.Contains(captured.Name);
                string label = string.Equals(captured.Name, "UnityEngine.CoreModule", StringComparison.Ordinal)
                    ? $"{captured.Name}  (Core)"
                    : captured.Name;

                var row = new VisualElement();
                row.AddToClassList("rils-assembly-row");
                row.tooltip = $"{captured.Name}\n{captured.SourceHint}\n{captured.SupportedTypeCount} bindable types";

                var toggle = new Toggle { value = isSelected, text = label };
                toggle.AddToClassList("rils-assembly-toggle");
                toggle.RegisterValueChangedCallback(evt =>
                {
                    if (evt.newValue) _selectedAssemblies.Add(captured.Name);
                    else _selectedAssemblies.Remove(captured.Name);

                    int updatedSelected = visibleEntries.Count(e => _selectedAssemblies.Contains(e.Name));
                    foldout.text = $"{title}  ({updatedSelected} selected / {visibleEntries.Count}" +
                                   (visibleEntries.Count != totalInCategory ? $" of {totalInCategory}" : string.Empty) +
                                   ")";
                    MarkDirty();
                    RefreshStatusIndicators();
                });
                row.Add(toggle);

                var countLabel = new Label($"{captured.SupportedTypeCount} types");
                countLabel.AddToClassList("rils-assembly-count");
                row.Add(countLabel);

                foldout.Add(row);
            }

            container.Add(foldout);
        }

        private void SyncUiFromModel()
        {
            _buildOnPlayToggle?.SetValueWithoutNotify(_buildOnPlayMode);
            _autoCompileInEditModeToggle?.SetValueWithoutNotify(_autoCompileInEditMode);
            _blockPlayModeOnCompileErrorsToggle?.SetValueWithoutNotify(_blockPlayModeOnCompileErrors);
            _autoHotReloadToggle?.SetValueWithoutNotify(_autoHotReloadInPlayMode);
            _editorPruneField?.SetValueWithoutNotify(_editorPruneMode);
            _playerPruneField?.SetValueWithoutNotify(_playerPruneMode);
            _manifestDirField?.SetValueWithoutNotify(_manifestDirectory);
            _csharpOutputDirField?.SetValueWithoutNotify(_csharpOutputDirectory);
            _bindingEmissionField?.SetValueWithoutNotify(_bindingEmissionMode);
            _piggybackSyncToggle?.SetValueWithoutNotify(_autoSyncBindingsOnCSharpRecompile);
            _playerTreeShakeToggle?.SetValueWithoutNotify(_playerBuildTreeShakeBindings);
            _enableDebuggerToggle?.SetValueWithoutNotify(_enableDebuggerServer);
            _debuggerPortField?.SetValueWithoutNotify(_debuggerPort);
            _debugDisableInliningToggle?.SetValueWithoutNotify(_debugDisableInlining);
        }

        private void RefreshStatusIndicators()
        {
            List<RilsProjectAsset> crates = RilsProjectAssetDrawer.FindAllCrateAssets();
            int entryCount = crates.Count(c => c.HasEntries);
            int libCount = crates.Count - entryCount;
            if (_crateSummaryLabel != null)
            {
                _crateSummaryLabel.text = $"{entryCount} entry crate(s) · {libCount} library crate(s)";
            }

            if (_dirtyBadge != null)
            {
                _dirtyBadge.style.display = _dirty ? DisplayStyle.Flex : DisplayStyle.None;
            }

            if (_unsavedFileBanner != null)
            {
                _unsavedFileBanner.style.display = RilsProjectSettings.ExistsOnDisk()
                    ? DisplayStyle.None
                    : DisplayStyle.Flex;
            }

            if (_pendingSyncBanner != null)
            {
                bool pendingSync = RilsHostUsageStore.HasPendingStaticSync();
                int dynamicFallbackCount = RilsEditorDynamicHostBinder.LastDynamicFallbackCount;
                if (pendingSync || dynamicFallbackCount > 0)
                {
                    _pendingSyncBanner.text =
                        $"Static binding sync pending (last Play Mode dynamic Expression fallbacks: {dynamicFallbackCount}). " +
                        "Click 'Sync Generated Bindings' or edit any C# script to flush static C# specializations.";
                    _pendingSyncBanner.style.display = DisplayStyle.Flex;
                }
                else
                {
                    _pendingSyncBanner.style.display = DisplayStyle.None;
                }
            }

            IReadOnlyList<UnityBindingAssemblyEntry> available = UnityBindingAssemblyCatalog.GetAvailableAssemblies();
            int selectedTypes = available
                .Where(e => _selectedAssemblies.Contains(e.Name))
                .Sum(e => e.SupportedTypeCount);
            if (_assemblySummaryLabel != null)
            {
                _assemblySummaryLabel.text =
                    $"Supported Project Assemblies  ({_selectedAssemblies.Count} selected / {available.Count} available · ~{selectedTypes:N0} types)";
            }

            if (_assemblyValidationBanner != null)
            {
                if (_selectedAssemblies.Count == 0)
                {
                    _assemblyValidationBanner.text = "Select at least one assembly before regenerating Unity bindings.";
                    _assemblyValidationBanner.messageType = HelpBoxMessageType.Error;
                    _assemblyValidationBanner.style.display = DisplayStyle.Flex;
                }
                else if (!_selectedAssemblies.Contains("UnityEngine.CoreModule"))
                {
                    _assemblyValidationBanner.text =
                        "UnityEngine.CoreModule is unchecked. RilsBehaviour scripts require unity_engine::GameObject from CoreModule.";
                    _assemblyValidationBanner.messageType = HelpBoxMessageType.Warning;
                    _assemblyValidationBanner.style.display = DisplayStyle.Flex;
                }
                else
                {
                    _assemblyValidationBanner.style.display = DisplayStyle.None;
                }
            }

            bool canSave = _selectedAssemblies.Count > 0;
            _saveButton?.SetEnabled(canSave);
            _saveAndRegenButton?.SetEnabled(canSave);
            _syncBindingsButton?.SetEnabled(canSave);
            _revertButton?.SetEnabled(_dirty);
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

        private void MarkDirty()
        {
            _dirty = true;
            if (_dirtyBadge != null)
            {
                _dirtyBadge.style.display = DisplayStyle.Flex;
            }
            _revertButton?.SetEnabled(true);
        }

        private void ReloadFromSettings()
        {
            RilsProjectSettings settings = RilsProjectSettings.instance;
            _buildOnPlayMode = settings.BuildOnPlayMode;
            _autoCompileInEditMode = settings.AutoCompileInEditMode;
            _blockPlayModeOnCompileErrors = settings.BlockPlayModeOnCompileErrors;
            _autoHotReloadInPlayMode = settings.AutoHotReloadInPlayMode;
            _editorPruneMode = settings.EditorPruneMode;
            _playerPruneMode = settings.PlayerPruneMode;
            _bindingEmissionMode = settings.BindingEmissionMode;
            _autoSyncBindingsOnCSharpRecompile = settings.AutoSyncBindingsOnCSharpRecompile;
            _playerBuildTreeShakeBindings = settings.PlayerBuildTreeShakeBindings;
            _enableDebuggerServer = settings.EnableDebuggerServer;
            _debuggerPort = settings.DebuggerPort;
            _debugDisableInlining = settings.DebugDisableInlining;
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
            _dirty = false;
        }

        private void SaveChanges()
        {
            RilsProjectSettings settings = RilsProjectSettings.instance;
            settings.BuildOnPlayMode = _buildOnPlayMode;
            settings.AutoCompileInEditMode = _autoCompileInEditMode;
            settings.BlockPlayModeOnCompileErrors = _blockPlayModeOnCompileErrors;
            settings.AutoHotReloadInPlayMode = _autoHotReloadInPlayMode;
            settings.EditorPruneMode = _editorPruneMode;
            settings.PlayerPruneMode = _playerPruneMode;
            settings.BindingEmissionMode = _bindingEmissionMode;
            settings.AutoSyncBindingsOnCSharpRecompile = _autoSyncBindingsOnCSharpRecompile;
            settings.PlayerBuildTreeShakeBindings = _playerBuildTreeShakeBindings;
            settings.EnableDebuggerServer = _enableDebuggerServer;
            settings.DebuggerPort = _debuggerPort;
            settings.DebugDisableInlining = _debugDisableInlining;

            List<string> ordered = _selectedAssemblies
                .OrderBy(name => string.Equals(name, "UnityEngine.CoreModule", StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(name => name, StringComparer.Ordinal)
                .ToList();
            settings.SetBindingConfiguration(ordered, _manifestDirectory, _csharpOutputDirectory);
            ReloadFromSettings();
            SyncUiFromModel();
            RefreshStatusIndicators();
        }
    }
}
