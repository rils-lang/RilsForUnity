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

namespace Rils.Unity.Editor
{
    /// Unified UI Toolkit workbench (`Rils > Dashboard` / `Window > Rils > Dashboard`)
    /// providing:
    /// - Crate & standalone script build status, cache hits, bytecode sizes, and clickable error jump
    /// - PlayMode live runtime monitor (batch tick timings, active `RilsBehaviour` list, hot-reload status)
    /// - One-click `Build All`, `Hot Reload`, `Clear Cache`, and `Settings` actions.
    internal sealed class RilsDashboardWindow : EditorWindow
    {
        private enum Tab
        {
            Crates = 0,
            PlayMode = 1,
        }

        private Tab _activeTab = Tab.Crates;
        private string _searchFilter = string.Empty;
        private RilsBuildAllSummary? _lastBuildSummary;
        private List<RilsProjectAsset> _cachedCrates = new List<RilsProjectAsset>();
        private List<RilsScriptAsset> _cachedStandaloneScripts = new List<RilsScriptAsset>();
        private string _lastPlayModeListSignature = string.Empty;

        // Top toolbar & tab controls
        private Button? _hotReloadBtn;
        private Button? _autoHotReloadChip;
        private Button? _cratesTabBtn;
        private Button? _playModeTabBtn;
        private VisualElement? _cratesPane;
        private VisualElement? _playModePane;

        // Crates tab elements
        private HelpBox? _buildSummaryBanner;
        private VisualElement? _cratesListContainer;
        private VisualElement? _standaloneSection;
        private VisualElement? _standaloneListContainer;
        private VisualElement? _diagnosticsSection;
        private Label? _diagnosticsTitle;
        private VisualElement? _diagnosticsListContainer;

        // PlayMode tab elements
        private HelpBox? _stickyCompileErrorBanner;
        private HelpBox? _notPlayingBanner;
        private VisualElement? _playModeLiveContainer;
        private Label? _metricBehavioursValue;
        private Label? _metricBehavioursSub;
        private Label? _metricUpdateValue;
        private Label? _metricUpdateSub;
        private Label? _metricFixedValue;
        private Label? _metricFixedSub;
        private Label? _metricLateValue;
        private Label? _metricLateSub;
        private HelpBox? _lastHotReloadBanner;
        private Label? _activeBehavioursTitle;
        private VisualElement? _activeBehavioursContainer;

        [MenuItem("Window/Rils/Dashboard", priority = 100)]
        [MenuItem("Rils/Dashboard", priority = 1)]
        internal static void ShowWindow()
        {
            var window = GetWindow<RilsDashboardWindow>("Rils Dashboard");
            window.minSize = new Vector2(600f, 380f);
            window.Show();
        }

        private void OnEnable()
        {
            RilsPlayModeHotReloader.ReloadCompleted += OnHotReloadCompleted;
            RilsCompileErrorStore.ErrorsChanged += OnCompileErrorsChanged;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            EditorApplication.projectChanged += OnProjectChanged;
        }

        private void OnDisable()
        {
            RilsPlayModeHotReloader.ReloadCompleted -= OnHotReloadCompleted;
            RilsCompileErrorStore.ErrorsChanged -= OnCompileErrorsChanged;
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.projectChanged -= OnProjectChanged;
        }

        private void OnCompileErrorsChanged()
        {
            if (rootVisualElement.childCount > 0)
            {
                UpdateTabLabels();
                RebuildCratesTab();
            }
        }

        private void OnFocus()
        {
            if (rootVisualElement.childCount > 0)
            {
                RefreshAll();
            }
        }

        public void CreateGUI()
        {
            VisualElement root = rootVisualElement;
            root.Clear();
            RilsUiToolkitTheme.Apply(root);

            root.Add(BuildTopToolbar());

            _stickyCompileErrorBanner = new HelpBox(string.Empty, HelpBoxMessageType.Error);
            _stickyCompileErrorBanner.AddToClassList("rils-helpbox");
            _stickyCompileErrorBanner.style.marginLeft = 10;
            _stickyCompileErrorBanner.style.marginRight = 10;
            _stickyCompileErrorBanner.style.marginTop = 6;
            _stickyCompileErrorBanner.style.display = DisplayStyle.None;
            root.Add(_stickyCompileErrorBanner);

            root.Add(BuildTabAndSearchBar());

            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.AddToClassList("rils-content-scroll");
            root.Add(scroll);

            _cratesPane = BuildCratesPane();
            _playModePane = BuildPlayModePane();
            scroll.Add(_cratesPane);
            scroll.Add(_playModePane);

            RefreshAll();
            SetActiveTab(_activeTab);

            // Lightweight live telemetry refresh during Play Mode.
            root.schedule.Execute(TickLiveState).Every(250);
        }

        private VisualElement BuildTopToolbar()
        {
            var toolbar = new VisualElement();
            toolbar.AddToClassList("rils-toolbar");

            var buildAllBtn = new Button(() =>
            {
                RilsBytecodePruneSetting prune = RilsProjectSettings.instance.EditorPruneMode;
                _lastBuildSummary = RilsCrateBuildPipeline.BuildAllEntryArtifacts(prune, logSummary: true);
                RebuildCratesTab();
                UpdateTabLabels();
            })
            {
                text = "Build All",
                tooltip = "Incrementally compile all entry crates and standalone RilsBehaviour scripts.",
            };
            buildAllBtn.AddToClassList("rils-action-btn");
            buildAllBtn.AddToClassList("rils-action-btn--primary");
            toolbar.Add(buildAllBtn);

            _hotReloadBtn = new Button(() =>
            {
                RilsPlayModeHotReloader.TriggerHotReload(force: true);
                UpdateToolbarState();
                UpdatePlayModeTelemetry(forceListRebuild: true);
            })
            {
                text = "Hot Reload",
                tooltip = "Recompile changed crates and swap the live VM in Play Mode (Ctrl+Shift+R).",
            };
            _hotReloadBtn.AddToClassList("rils-action-btn");
            toolbar.Add(_hotReloadBtn);

            var clearCacheBtn = new Button(() =>
            {
                RilsCrateBuildPipeline.ClearBuildCache();
                _lastBuildSummary = null;
                RebuildCratesTab();
            })
            {
                text = "Clear Cache",
                tooltip = "Clear Library/RilsBuild/, .rils/cache/, and reset the incremental compiler session.",
            };
            clearCacheBtn.AddToClassList("rils-action-btn");
            toolbar.Add(clearCacheBtn);

            var settingsBtn = new Button(RilsSettingsWindow.ShowWindow)
            {
                text = "Settings",
                tooltip = "Open the Rils Settings window.",
            };
            settingsBtn.AddToClassList("rils-action-btn");
            toolbar.Add(settingsBtn);

            var spacer = new VisualElement();
            spacer.AddToClassList("rils-toolbar-spacer");
            toolbar.Add(spacer);

            _autoHotReloadChip = new Button(() =>
            {
                bool next = !RilsProjectSettings.instance.AutoHotReloadInPlayMode;
                RilsProjectSettings.instance.AutoHotReloadInPlayMode = next;
                RilsProjectSettings.instance.SaveSettings();
                UpdateToolbarState();
            })
            {
                tooltip = "Automatically hot-reload edited .rils files during Play Mode.",
            };
            _autoHotReloadChip.AddToClassList("rils-toggle-chip");
            toolbar.Add(_autoHotReloadChip);

            return toolbar;
        }

        private VisualElement BuildTabAndSearchBar()
        {
            var bar = new VisualElement();
            bar.AddToClassList("rils-tab-bar");

            _cratesTabBtn = new Button(() => SetActiveTab(Tab.Crates)) { text = "Crates & Diagnostics" };
            _cratesTabBtn.AddToClassList("rils-tab-btn");
            bar.Add(_cratesTabBtn);

            _playModeTabBtn = new Button(() => SetActiveTab(Tab.PlayMode)) { text = "PlayMode Monitor" };
            _playModeTabBtn.AddToClassList("rils-tab-btn");
            bar.Add(_playModeTabBtn);

            var tools = new VisualElement();
            tools.AddToClassList("rils-tab-tools");

            var searchField = new ToolbarSearchField { value = _searchFilter };
            searchField.AddToClassList("rils-search");
            searchField.RegisterValueChangedCallback(evt =>
            {
                _searchFilter = evt.newValue ?? string.Empty;
                if (_activeTab == Tab.Crates)
                {
                    RebuildCratesTab();
                }
                else
                {
                    UpdatePlayModeTelemetry(forceListRebuild: true);
                }
            });
            tools.Add(searchField);

            var refreshBtn = new Button(RefreshAll) { text = "Refresh" };
            refreshBtn.AddToClassList("rils-btn-sm");
            tools.Add(refreshBtn);

            bar.Add(tools);

            return bar;
        }

        private VisualElement BuildCratesPane()
        {
            var pane = new VisualElement();

            _buildSummaryBanner = new HelpBox(string.Empty, HelpBoxMessageType.Info);
            _buildSummaryBanner.AddToClassList("rils-helpbox");
            _buildSummaryBanner.style.display = DisplayStyle.None;
            pane.Add(_buildSummaryBanner);

            var cratesCard = new VisualElement();
            cratesCard.AddToClassList("rils-card");
            var cratesTitle = new Label("Rils Crates (rils.toml)");
            cratesTitle.AddToClassList("rils-section-title");
            cratesCard.Add(cratesTitle);
            _cratesListContainer = new VisualElement();
            cratesCard.Add(_cratesListContainer);
            pane.Add(cratesCard);

            _standaloneSection = new VisualElement();
            _standaloneSection.AddToClassList("rils-card");
            var standaloneTitle = new Label("Standalone Behaviour Scripts (.rils)");
            standaloneTitle.AddToClassList("rils-section-title");
            _standaloneSection.Add(standaloneTitle);
            _standaloneListContainer = new VisualElement();
            _standaloneSection.Add(_standaloneListContainer);
            pane.Add(_standaloneSection);

            _diagnosticsSection = new VisualElement();
            _diagnosticsSection.AddToClassList("rils-card");
            _diagnosticsTitle = new Label("Diagnostics");
            _diagnosticsTitle.AddToClassList("rils-section-title");
            _diagnosticsSection.Add(_diagnosticsTitle);
            _diagnosticsListContainer = new VisualElement();
            _diagnosticsSection.Add(_diagnosticsListContainer);
            pane.Add(_diagnosticsSection);

            return pane;
        }

        private VisualElement BuildPlayModePane()
        {
            var pane = new VisualElement();

            _notPlayingBanner = new HelpBox(
                "Enter Play Mode to inspect live RilsBehaviour instances, batch tick timings, and hot-reload status.",
                HelpBoxMessageType.Info);
            _notPlayingBanner.AddToClassList("rils-helpbox");
            pane.Add(_notPlayingBanner);

            _playModeLiveContainer = new VisualElement();
            pane.Add(_playModeLiveContainer);

            // Telemetry metric tiles
            var metricsGrid = new VisualElement();
            metricsGrid.AddToClassList("rils-metrics-grid");
            metricsGrid.Add(CreateMetricTile("Active Behaviours", out _metricBehavioursValue, out _metricBehavioursSub));
            metricsGrid.Add(CreateMetricTile("Update Batch", out _metricUpdateValue, out _metricUpdateSub));
            metricsGrid.Add(CreateMetricTile("FixedUpdate Batch", out _metricFixedValue, out _metricFixedSub));
            metricsGrid.Add(CreateMetricTile("LateUpdate Batch", out _metricLateValue, out _metricLateSub));
            _playModeLiveContainer.Add(metricsGrid);

            _lastHotReloadBanner = new HelpBox(string.Empty, HelpBoxMessageType.Info);
            _lastHotReloadBanner.AddToClassList("rils-helpbox");
            _lastHotReloadBanner.style.display = DisplayStyle.None;
            _playModeLiveContainer.Add(_lastHotReloadBanner);

            var behavioursCard = new VisualElement();
            behavioursCard.AddToClassList("rils-card");
            _activeBehavioursTitle = new Label("Active RilsBehaviours (0)");
            _activeBehavioursTitle.AddToClassList("rils-section-title");
            behavioursCard.Add(_activeBehavioursTitle);
            _activeBehavioursContainer = new VisualElement();
            behavioursCard.Add(_activeBehavioursContainer);
            _playModeLiveContainer.Add(behavioursCard);

            return pane;
        }

        private static VisualElement CreateMetricTile(string label, out Label valueLabel, out Label subLabel)
        {
            var tile = new VisualElement();
            tile.AddToClassList("rils-metric-tile");

            var title = new Label(label);
            title.AddToClassList("rils-metric-label");
            tile.Add(title);

            valueLabel = new Label("0");
            valueLabel.AddToClassList("rils-metric-value");
            tile.Add(valueLabel);

            subLabel = new Label(string.Empty);
            subLabel.AddToClassList("rils-metric-sub");
            tile.Add(subLabel);

            return tile;
        }

        private void SetActiveTab(Tab tab)
        {
            _activeTab = tab;
            if (_cratesPane != null)
            {
                _cratesPane.style.display = tab == Tab.Crates ? DisplayStyle.Flex : DisplayStyle.None;
            }
            if (_playModePane != null)
            {
                _playModePane.style.display = tab == Tab.PlayMode ? DisplayStyle.Flex : DisplayStyle.None;
            }

            _cratesTabBtn?.EnableInClassList("rils-tab-btn--active", tab == Tab.Crates);
            _playModeTabBtn?.EnableInClassList("rils-tab-btn--active", tab == Tab.PlayMode);

            if (tab == Tab.Crates)
            {
                RebuildCratesTab();
            }
            else
            {
                UpdatePlayModeTelemetry(forceListRebuild: true);
            }
        }

        private void RefreshAll()
        {
            RefreshAssetLists();
            UpdateToolbarState();
            UpdateTabLabels();
            RebuildCratesTab();
            UpdatePlayModeTelemetry(forceListRebuild: true);
        }

        private void RefreshAssetLists()
        {
            _cachedCrates = RilsProjectAssetDrawer.FindAllCrateAssets()
                .OrderByDescending(c => c.HasEntries)
                .ThenBy(c => c.ProjectName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _cachedStandaloneScripts = new List<RilsScriptAsset>();
            foreach (string guid in AssetDatabase.FindAssets("t:RilsScriptAsset"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var script = AssetDatabase.LoadAssetAtPath<RilsScriptAsset>(path);
                if (script != null && !script.IsCrateOwned && script.HasEntries)
                {
                    _cachedStandaloneScripts.Add(script);
                }
            }
            _cachedStandaloneScripts.Sort((a, b) =>
                string.Compare(a.SourceName, b.SourceName, StringComparison.OrdinalIgnoreCase));
        }

        private void UpdateToolbarState()
        {
            bool playing = EditorApplication.isPlaying;
            if (_hotReloadBtn != null)
            {
                _hotReloadBtn.SetEnabled(playing);
                _hotReloadBtn.EnableInClassList("rils-action-btn--success", playing);
                _hotReloadBtn.text = RilsUnityRuntime.HotReloadGeneration > 0
                    ? $"Hot Reload (#{RilsUnityRuntime.HotReloadGeneration})"
                    : "Hot Reload";
            }
            if (_autoHotReloadChip != null)
            {
                bool autoOn = RilsProjectSettings.instance.AutoHotReloadInPlayMode;
                _autoHotReloadChip.EnableInClassList("rils-toggle-chip--on", autoOn);
                _autoHotReloadChip.text = autoOn ? "● Auto Hot-Reload: ON" : "○ Auto Hot-Reload: OFF";
            }
        }

        private void UpdateTabLabels()
        {
            int errorCount = RilsCompileErrorStore.ErrorCount;
            if (_stickyCompileErrorBanner != null)
            {
                if (errorCount > 0)
                {
                    _stickyCompileErrorBanner.text =
                        $"{errorCount} Rils compile error(s) active. Errors stay sticky in Console until fixed" +
                        (RilsProjectSettings.instance.BlockPlayModeOnCompileErrors
                            ? " (Play Mode entry is blocked)."
                            : ".");
                    _stickyCompileErrorBanner.style.display = DisplayStyle.Flex;
                }
                else
                {
                    _stickyCompileErrorBanner.style.display = DisplayStyle.None;
                }
            }
            if (_cratesTabBtn != null)
            {
                int total = _cachedCrates.Count + _cachedStandaloneScripts.Count;
                _cratesTabBtn.text = errorCount > 0
                    ? $"Crates & Diagnostics ({total} · {errorCount} err)"
                    : $"Crates & Diagnostics ({total})";
            }
            if (_playModeTabBtn != null)
            {
                int liveCount = RilsUnityRuntime.Current?.ActiveBehaviourCount ?? 0;
                _playModeTabBtn.text = EditorApplication.isPlaying
                    ? $"PlayMode Monitor ({liveCount} live)"
                    : "PlayMode Monitor";
            }
        }

        private void RebuildCratesTab()
        {
            if (_cratesListContainer == null || _standaloneListContainer == null || _diagnosticsListContainer == null)
            {
                return;
            }

            if (_buildSummaryBanner != null)
            {
                if (_lastBuildSummary.HasValue)
                {
                    RilsBuildAllSummary s = _lastBuildSummary.Value;
                    _buildSummaryBanner.messageType = s.FailedCount > 0
                        ? HelpBoxMessageType.Error
                        : HelpBoxMessageType.Info;
                    _buildSummaryBanner.text =
                        $"Last Build All: {s.EntryCrateCount} entry crate(s), {s.PureLibraryCrateCount} lib(s), " +
                        $"{s.StandaloneScriptCount} standalone ({s.CacheHitCount} cache hits)  |  " +
                        $"{s.TotalBytecodeBytes / 1024.0:F1} KB  |  {s.ElapsedMilliseconds} ms  |  Failed: {s.FailedCount}";
                    _buildSummaryBanner.style.display = DisplayStyle.Flex;
                }
                else
                {
                    _buildSummaryBanner.style.display = DisplayStyle.None;
                }
            }

            var failedRecords = new List<(string Label, RilsCrateBuildRecord Record)>();

            // Crates list
            _cratesListContainer.Clear();
            int shownCrates = 0;
            for (int i = 0; i < _cachedCrates.Count; i++)
            {
                RilsProjectAsset crate = _cachedCrates[i];
                if (crate == null) continue;
                if (!MatchesFilter(crate.ProjectName) && !MatchesFilter(crate.ManifestAssetPath)) continue;
                _cratesListContainer.Add(CreateCrateRow(crate, failedRecords));
                shownCrates++;
            }
            if (shownCrates == 0)
            {
                var empty = new Label(_cachedCrates.Count == 0
                    ? "No Rils crates found under Assets/."
                    : "No crates match the current search filter.");
                empty.AddToClassList("rils-muted");
                _cratesListContainer.Add(empty);
            }

            // Standalone scripts list
            _standaloneListContainer.Clear();
            int shownStandalone = 0;
            for (int i = 0; i < _cachedStandaloneScripts.Count; i++)
            {
                RilsScriptAsset script = _cachedStandaloneScripts[i];
                if (script == null) continue;
                if (!MatchesFilter(script.SourceName)) continue;
                _standaloneListContainer.Add(CreateStandaloneRow(script, failedRecords));
                shownStandalone++;
            }
            if (_standaloneSection != null)
            {
                _standaloneSection.style.display = _cachedStandaloneScripts.Count > 0
                    ? DisplayStyle.Flex
                    : DisplayStyle.None;
            }
            if (shownStandalone == 0 && _cachedStandaloneScripts.Count > 0)
            {
                var empty = new Label("No standalone scripts match the current search filter.");
                empty.AddToClassList("rils-muted");
                _standaloneListContainer.Add(empty);
            }

            // Diagnostics cards
            _diagnosticsListContainer.Clear();
            if (_diagnosticsSection != null)
            {
                _diagnosticsSection.style.display = failedRecords.Count > 0
                    ? DisplayStyle.Flex
                    : DisplayStyle.None;
            }
            if (_diagnosticsTitle != null)
            {
                _diagnosticsTitle.text = $"Diagnostics ({failedRecords.Count} Error(s))";
            }
            for (int i = 0; i < failedRecords.Count; i++)
            {
                (string label, RilsCrateBuildRecord rec) = failedRecords[i];
                var card = new VisualElement();
                card.AddToClassList("rils-diag-card");

                var title = new Label(label);
                title.AddToClassList("rils-diag-title");
                card.Add(title);

                var msg = new Label(rec.ErrorMessage);
                msg.AddToClassList("rils-diag-msg");
                card.Add(msg);

                if (!string.IsNullOrEmpty(rec.ErrorSourcePath))
                {
                    string srcPath = rec.ErrorSourcePath;
                    int targetLine = rec.ErrorLine > 0 ? rec.ErrorLine : 1;
                    int targetCol = Math.Max(1, rec.ErrorColumn);
                    string btnLabel = rec.ErrorLine > 0
                        ? $"Jump to {srcPath}:{rec.ErrorLine}"
                        : $"Open {srcPath}";
                    var jumpBtn = new Button(() =>
                        RilsExternalEditorLauncher.OpenFileAtLine(srcPath, targetLine, targetCol))
                    { text = btnLabel };
                    jumpBtn.AddToClassList("rils-btn-sm");
                    jumpBtn.style.alignSelf = Align.FlexStart;
                    jumpBtn.style.marginLeft = 0;
                    card.Add(jumpBtn);
                }

                _diagnosticsListContainer.Add(card);
            }
        }

        private VisualElement CreateCrateRow(
            RilsProjectAsset crate,
            List<(string Label, RilsCrateBuildRecord Record)> failedRecords)
        {
            var row = new VisualElement();
            row.AddToClassList("rils-list-row");
            row.tooltip = crate.ManifestAssetPath;

            row.Add(crate.HasEntries
                ? RilsUiToolkitTheme.CreateBadge("ENTRY", "rils-badge--info")
                : RilsUiToolkitTheme.CreateBadge("LIB"));

            var nameLabel = new Label(crate.ProjectName);
            nameLabel.AddToClassList("rils-list-name");
            row.Add(nameLabel);

            bool hasRecord = RilsCrateBuildPipeline.TryGetBuildRecord(crate.ArtifactKey, out RilsCrateBuildRecord rec);
            if (hasRecord && !rec.Succeeded)
            {
                row.Add(RilsUiToolkitTheme.CreateBadge("FAILED", "rils-badge--err"));
                var err = new Label(rec.ErrorMessage);
                err.AddToClassList("rils-list-status");
                err.AddToClassList("rils-muted");
                row.Add(err);
                failedRecords.Add((crate.ProjectName, rec));
            }
            else if (!crate.HasEntries)
            {
                var status = new Label("Library crate (linked into dependents)");
                status.AddToClassList("rils-list-status");
                status.AddToClassList("rils-muted");
                row.Add(status);
            }
            else if (hasRecord)
            {
                row.Add(RilsUiToolkitTheme.CreateBadge(
                    rec.CacheHit ? "CACHED" : "OK",
                    "rils-badge--ok"));
                var info = new Label(rec.CacheHit
                    ? $"{rec.BytecodeLength / 1024.0:F1} KB"
                    : $"{rec.ElapsedMilliseconds} ms · {rec.BytecodeLength / 1024.0:F1} KB");
                info.AddToClassList("rils-list-status");
                info.AddToClassList("rils-muted");
                row.Add(info);
            }
            else
            {
                string outPath = RilsCrateBuildPipeline.GetEditorArtifactFullPath(crate.ArtifactKey);
                string diskStatus = File.Exists(outPath)
                    ? $"On disk ({new FileInfo(outPath).Length / 1024.0:F1} KB)"
                    : "Not built yet";
                var info = new Label(diskStatus);
                info.AddToClassList("rils-list-status");
                info.AddToClassList("rils-muted");
                row.Add(info);
            }

            if (crate.HasEntries)
            {
                var buildBtn = new Button(() =>
                {
                    RilsCrateBuildPipeline.BuildProjectCrate(crate, RilsProjectSettings.instance.EditorPruneMode);
                    RebuildCratesTab();
                })
                { text = "Build" };
                buildBtn.AddToClassList("rils-btn-sm");
                row.Add(buildBtn);
            }

            var openBtn = new Button(() =>
            {
                string path = !string.IsNullOrWhiteSpace(crate.EntrySourcePath)
                    ? crate.EntrySourcePath
                    : crate.ManifestAssetPath;
                RilsExternalEditorLauncher.OpenFileAtLine(path, 1, 1);
            })
            { text = "Open" };
            openBtn.AddToClassList("rils-btn-sm");
            row.Add(openBtn);

            var pingBtn = new Button(() =>
            {
                EditorGUIUtility.PingObject(crate);
                Selection.activeObject = crate;
            })
            { text = "Ping" };
            pingBtn.AddToClassList("rils-btn-sm");
            row.Add(pingBtn);

            return row;
        }

        private VisualElement CreateStandaloneRow(
            RilsScriptAsset script,
            List<(string Label, RilsCrateBuildRecord Record)> failedRecords)
        {
            var row = new VisualElement();
            row.AddToClassList("rils-list-row");
            row.tooltip = script.SourceName;

            row.Add(RilsUiToolkitTheme.CreateBadge("SCRIPT", "rils-badge--info"));

            var nameLabel = new Label(Path.GetFileName(script.SourceName));
            nameLabel.AddToClassList("rils-list-name");
            row.Add(nameLabel);

            if (RilsCrateBuildPipeline.TryGetBuildRecord(script.ArtifactKey, out RilsCrateBuildRecord rec))
            {
                if (rec.Succeeded)
                {
                    row.Add(RilsUiToolkitTheme.CreateBadge(
                        rec.CacheHit ? "CACHED" : "OK",
                        "rils-badge--ok"));
                    var info = new Label(rec.CacheHit
                        ? $"{rec.BytecodeLength / 1024.0:F1} KB"
                        : $"{rec.ElapsedMilliseconds} ms · {rec.BytecodeLength / 1024.0:F1} KB");
                    info.AddToClassList("rils-list-status");
                    info.AddToClassList("rils-muted");
                    row.Add(info);
                }
                else
                {
                    row.Add(RilsUiToolkitTheme.CreateBadge("FAILED", "rils-badge--err"));
                    var err = new Label(rec.ErrorMessage);
                    err.AddToClassList("rils-list-status");
                    err.AddToClassList("rils-muted");
                    row.Add(err);
                    failedRecords.Add((script.SourceName, rec));
                }
            }
            else
            {
                var info = new Label("Not built yet");
                info.AddToClassList("rils-list-status");
                info.AddToClassList("rils-muted");
                row.Add(info);
            }

            var buildBtn = new Button(() =>
            {
                RilsCrateBuildPipeline.BuildStandaloneScript(script, RilsProjectSettings.instance.EditorPruneMode);
                RebuildCratesTab();
            })
            { text = "Build" };
            buildBtn.AddToClassList("rils-btn-sm");
            row.Add(buildBtn);

            var openBtn = new Button(() => RilsExternalEditorLauncher.OpenFileAtLine(script.SourceName, 1, 1))
            { text = "Open" };
            openBtn.AddToClassList("rils-btn-sm");
            row.Add(openBtn);

            var pingBtn = new Button(() =>
            {
                EditorGUIUtility.PingObject(script);
                Selection.activeObject = script;
            })
            { text = "Ping" };
            pingBtn.AddToClassList("rils-btn-sm");
            row.Add(pingBtn);

            return row;
        }

        private void TickLiveState()
        {
            UpdateToolbarState();
            UpdateTabLabels();
            if (_activeTab == Tab.PlayMode)
            {
                UpdatePlayModeTelemetry(forceListRebuild: false);
            }
        }

        private void UpdatePlayModeTelemetry(bool forceListRebuild)
        {
            if (_notPlayingBanner == null || _playModeLiveContainer == null || _activeBehavioursContainer == null)
            {
                return;
            }

            RilsUnityRuntime? runtime = RilsUnityRuntime.Current;
            bool isLive = EditorApplication.isPlaying && runtime != null;

            _notPlayingBanner.style.display = isLive ? DisplayStyle.None : DisplayStyle.Flex;
            _playModeLiveContainer.style.display = isLive ? DisplayStyle.Flex : DisplayStyle.None;
            if (!isLive || runtime == null)
            {
                _lastPlayModeListSignature = string.Empty;
                return;
            }

            if (_metricBehavioursValue != null) _metricBehavioursValue.text = runtime.ActiveBehaviourCount.ToString();
            if (_metricBehavioursSub != null)
            {
                _metricBehavioursSub.text =
                    $"{runtime.LoadedProgramCount} program(s) · Gen #{RilsUnityRuntime.HotReloadGeneration}";
            }

            if (_metricUpdateValue != null) _metricUpdateValue.text = $"{runtime.LastUpdateMs:F3} ms";
            if (_metricUpdateSub != null) _metricUpdateSub.text = $"{runtime.ActiveUpdateCount} active";

            if (_metricFixedValue != null) _metricFixedValue.text = $"{runtime.LastFixedUpdateMs:F3} ms";
            if (_metricFixedSub != null) _metricFixedSub.text = $"{runtime.ActiveFixedUpdateCount} active";

            if (_metricLateValue != null) _metricLateValue.text = $"{runtime.LastLateUpdateMs:F3} ms";
            if (_metricLateSub != null) _metricLateSub.text = $"{runtime.ActiveLateUpdateCount} active";

            if (_lastHotReloadBanner != null)
            {
                if (RilsPlayModeHotReloader.LastReloadResult.HasValue)
                {
                    RilsHotReloadResult hr = RilsPlayModeHotReloader.LastReloadResult.Value;
                    _lastHotReloadBanner.messageType = hr.FailedCount == 0
                        ? HelpBoxMessageType.Info
                        : HelpBoxMessageType.Error;
                    _lastHotReloadBanner.text = hr.FailedCount == 0
                        ? $"Last Hot-Reload (#{RilsUnityRuntime.HotReloadGeneration}): {hr.ReloadedCount} reloaded ({hr.PreservedStateCount} state preserved) in {hr.ElapsedMilliseconds} ms"
                        : $"Last Hot-Reload: {hr.ReloadedCount} reloaded, {hr.FailedCount} failed ({hr.ErrorMessage})";
                    _lastHotReloadBanner.style.display = DisplayStyle.Flex;
                }
                else
                {
                    _lastHotReloadBanner.style.display = DisplayStyle.None;
                }
            }

            List<RilsBehaviour> behaviours = runtime.SnapshotActiveBehaviours();
            if (_activeBehavioursTitle != null)
            {
                _activeBehavioursTitle.text = $"Active RilsBehaviours ({behaviours.Count})";
            }

            // Compute a lightweight signature so we only rebuild DOM rows when list/status actually changes.
            var sig = new StringBuilder(behaviours.Count * 24 + 16);
            sig.Append(_searchFilter).Append('|');
            for (int i = 0; i < behaviours.Count; i++)
            {
                RilsBehaviour b = behaviours[i];
                if (b == null) continue;
                sig.Append(b.GetInstanceID()).Append(':')
                    .Append(b.isActiveAndEnabled ? '1' : '0')
                    .Append(b.LastErrorHook ?? string.Empty).Append(':')
                    .Append(b.LastErrorMessage?.Length ?? 0).Append(';');
            }
            string currentSignature = sig.ToString();
            if (!forceListRebuild && string.Equals(currentSignature, _lastPlayModeListSignature, StringComparison.Ordinal))
            {
                return;
            }
            _lastPlayModeListSignature = currentSignature;

            _activeBehavioursContainer.Clear();
            int shown = 0;
            for (int i = 0; i < behaviours.Count; i++)
            {
                RilsBehaviour b = behaviours[i];
                if (b == null) continue;
                string entryName = b.Entry != null ? b.Entry.CanonicalTypeName : "(unassigned)";
                if (!MatchesFilter(b.name) && !MatchesFilter(entryName)) continue;

                _activeBehavioursContainer.Add(CreateLiveBehaviourRow(b, entryName));
                shown++;
            }

            if (shown == 0)
            {
                var empty = new Label(behaviours.Count == 0
                    ? "No active RilsBehaviour instances in the loaded scene(s)."
                    : "No active behaviours match the current search filter.");
                empty.AddToClassList("rils-muted");
                _activeBehavioursContainer.Add(empty);
            }
        }

        private VisualElement CreateLiveBehaviourRow(RilsBehaviour behaviour, string entryName)
        {
            var row = new VisualElement();
            row.AddToClassList("rils-list-row");

            var nameLabel = new Label(behaviour.name);
            nameLabel.AddToClassList("rils-list-name");
            row.Add(nameLabel);

            var typeLabel = new Label(entryName);
            typeLabel.AddToClassList("rils-list-secondary");
            row.Add(typeLabel);

            bool hasErr = !string.IsNullOrEmpty(behaviour.LastErrorMessage);
            if (hasErr)
            {
                row.Add(RilsUiToolkitTheme.CreateBadge($"ERROR ({behaviour.LastErrorHook})", "rils-badge--err"));
                row.tooltip = behaviour.LastErrorMessage;
            }
            else if (!behaviour.isActiveAndEnabled)
            {
                row.Add(RilsUiToolkitTheme.CreateBadge("DISABLED"));
            }
            else
            {
                row.Add(RilsUiToolkitTheme.CreateBadge("RUNNING", "rils-badge--ok"));
            }

            var spacer = new VisualElement();
            spacer.AddToClassList("rils-toolbar-spacer");
            row.Add(spacer);

            if (hasErr && !string.IsNullOrEmpty(behaviour.LastErrorSourcePath) && behaviour.LastErrorLine > 0)
            {
                string errPath = behaviour.LastErrorSourcePath!;
                int errLine = behaviour.LastErrorLine;
                var errBtn = new Button(() => RilsExternalEditorLauncher.OpenFileAtLine(errPath, errLine, 1))
                { text = "Error" };
                errBtn.AddToClassList("rils-btn-sm");
                errBtn.AddToClassList("rils-btn-danger");
                row.Add(errBtn);
            }

            if (hasErr)
            {
                var retryBtn = new Button(() =>
                {
                    behaviour.RetryAfterError();
                    UpdatePlayModeTelemetry(forceListRebuild: true);
                })
                { text = "Retry" };
                retryBtn.AddToClassList("rils-btn-sm");
                row.Add(retryBtn);
            }

            if (behaviour.Entry != null)
            {
                RilsEntryAsset entry = behaviour.Entry;
                var sourceBtn = new Button(() =>
                {
                    if (RilsSourceDiagnostics.TryFindEntryDefinition(entry, out string p, out int ln))
                    {
                        RilsExternalEditorLauncher.OpenFileAtLine(p, ln, 1);
                    }
                })
                { text = "Source" };
                sourceBtn.AddToClassList("rils-btn-sm");
                row.Add(sourceBtn);
            }

            var selectBtn = new Button(() =>
            {
                Selection.activeGameObject = behaviour.gameObject;
                EditorGUIUtility.PingObject(behaviour.gameObject);
            })
            { text = "Select" };
            selectBtn.AddToClassList("rils-btn-sm");
            row.Add(selectBtn);

            return row;
        }

        private void OnHotReloadCompleted()
        {
            UpdateToolbarState();
            UpdatePlayModeTelemetry(forceListRebuild: true);
        }

        private void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            UpdateToolbarState();
            UpdateTabLabels();
            if (change == PlayModeStateChange.EnteredPlayMode)
            {
                SetActiveTab(Tab.PlayMode);
            }
            else if (change == PlayModeStateChange.EnteredEditMode)
            {
                UpdatePlayModeTelemetry(forceListRebuild: true);
            }
        }

        private void OnProjectChanged()
        {
            if (rootVisualElement.childCount > 0)
            {
                RefreshAssetLists();
                UpdateTabLabels();
                if (_activeTab == Tab.Crates)
                {
                    RebuildCratesTab();
                }
            }
        }

        private bool MatchesFilter(string? value) =>
            string.IsNullOrWhiteSpace(_searchFilter) ||
            (!string.IsNullOrEmpty(value) && value!.IndexOf(_searchFilter.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
    }
}
