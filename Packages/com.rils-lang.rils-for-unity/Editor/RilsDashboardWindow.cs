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
            Events = 2,
        }

        private Tab _activeTab = Tab.Crates;
        private string _searchFilter = string.Empty;
        private RilsBuildAllSummary? _lastBuildSummary;
        private List<RilsProjectAsset> _cachedCrates = new List<RilsProjectAsset>();
        private List<RilsScriptAsset> _cachedStandaloneScripts = new List<RilsScriptAsset>();
        private string _lastPlayModeListSignature = string.Empty;
        private long _lastRenderedEventSeq = -1;
        private int _lastRenderedEventCount = -1;
        private string _lastEventFilterRendered = string.Empty;

        // Top toolbar & tab controls
        private HelpBox? _stickyCompileErrorBanner;
        private Button? _hotReloadBtn;
        private Button? _autoHotReloadChip;
        private Button? _cratesTabBtn;
        private Button? _playModeTabBtn;
        private Button? _eventsTabBtn;
        private VisualElement? _cratesPane;
        private VisualElement? _playModePane;
        private VisualElement? _eventsPane;

        // Crates tab elements
        private HelpBox? _buildSummaryBanner;
        private VisualElement? _cratesListContainer;
        private VisualElement? _standaloneSection;
        private VisualElement? _standaloneListContainer;
        private VisualElement? _diagnosticsSection;
        private Label? _diagnosticsTitle;
        private VisualElement? _diagnosticsListContainer;

        // PlayMode & Profiler tab elements
        private HelpBox? _notPlayingBanner;
        private VisualElement? _playModeLiveContainer;
        private Label? _targetSourceBadge;
        private Label? _debuggerStatusBadge;
        private Button? _deepProfilingChip;
        private Label? _metricBehavioursValue;
        private Label? _metricBehavioursSub;
        private Label? _metricUpdateValue;
        private Label? _metricUpdateSub;
        private Label? _metricFixedValue;
        private Label? _metricFixedSub;
        private Label? _metricLateValue;
        private Label? _metricLateSub;
        private Label? _metricHandlesValue;
        private Label? _metricHandlesSub;
        private Label? _frameGraphCaption;
        private VisualElement? _frameGraphBox;
        private Label? _entryTimingHint;
        private VisualElement? _entryTimingContainer;
        private VisualElement? _handleBreakdownContainer;
        private VisualElement? _runtimeErrorsSection;
        private Label? _runtimeErrorsTitle;
        private VisualElement? _runtimeErrorsContainer;
        private HelpBox? _lastHotReloadBanner;
        private Label? _activeBehavioursTitle;
        private VisualElement? _activeBehavioursContainer;

        // Events tab elements
        private HelpBox? _eventsNotPlayingBanner;
        private VisualElement? _eventsLiveContainer;
        private Button? _eventTracingChip;
        private Button? _eventPauseBtn;
        private Label? _eventSummaryLabel;
        private Label? _eventSubsTitle;
        private VisualElement? _eventSubsContainer;
        private Label? _eventTraceTitle;
        private VisualElement? _eventTraceContainer;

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
            _eventsPane = BuildEventsPane();
            scroll.Add(_cratesPane);
            scroll.Add(_playModePane);
            scroll.Add(_eventsPane);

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

            _cratesTabBtn = new Button(() => SetActiveTab(Tab.Crates)) { text = "Crates" };
            _cratesTabBtn.AddToClassList("rils-tab-btn");
            bar.Add(_cratesTabBtn);

            _playModeTabBtn = new Button(() => SetActiveTab(Tab.PlayMode)) { text = "Profiler" };
            _playModeTabBtn.AddToClassList("rils-tab-btn");
            bar.Add(_playModeTabBtn);

            _eventsTabBtn = new Button(() => SetActiveTab(Tab.Events)) { text = "Events" };
            _eventsTabBtn.AddToClassList("rils-tab-btn");
            bar.Add(_eventsTabBtn);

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
                else if (_activeTab == Tab.PlayMode)
                {
                    UpdatePlayModeTelemetry(forceListRebuild: true);
                }
                else
                {
                    UpdateEventsTab(forceRebuild: true);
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
                "Enter Play Mode to profile live RilsBehaviour timings, Unity handle usage, stack traces, and hot-reload state.",
                HelpBoxMessageType.Info);
            _notPlayingBanner.AddToClassList("rils-helpbox");
            pane.Add(_notPlayingBanner);

            _playModeLiveContainer = new VisualElement();
            pane.Add(_playModeLiveContainer);

            // Profiler controls toolbar
            var diagBar = new VisualElement();
            diagBar.AddToClassList("rils-diag-toolbar");

            _targetSourceBadge = RilsUiToolkitTheme.CreateBadge("Target: Local Play Mode", "rils-badge--info");
            _targetSourceBadge.style.marginRight = 8;
            diagBar.Add(_targetSourceBadge);

            _debuggerStatusBadge = RilsUiToolkitTheme.CreateBadge("DAP: Off");
            _debuggerStatusBadge.style.marginRight = 8;
            diagBar.Add(_debuggerStatusBadge);

            _deepProfilingChip = new Button(() =>
            {
                IRilsDiagnosticsSource src = RilsDiagnosticsHub.ActiveSource;
                src.DeepProfilingEnabled = !src.DeepProfilingEnabled;
                UpdatePlayModeTelemetry(forceListRebuild: true);
            })
            {
                text = "○ Deep Per-Behaviour Timing: OFF",
                tooltip = "When ON, times each RilsBehaviour individually and emits per-Entry Unity ProfilerMarkers (slightly disables single-call batching while active).",
            };
            _deepProfilingChip.AddToClassList("rils-toggle-chip");
            diagBar.Add(_deepProfilingChip);

            var resetStatsBtn = new Button(() =>
            {
                RilsDiagnosticsHub.ActiveSource.ResetStats();
                UpdatePlayModeTelemetry(forceListRebuild: true);
            })
            { text = "Reset Stats" };
            resetStatsBtn.AddToClassList("rils-btn-sm");
            diagBar.Add(resetStatsBtn);

            var pruneBtn = new Button(() =>
            {
                RilsDiagnosticsHub.ActiveSource.PruneDestroyedHandles();
                UpdatePlayModeTelemetry(forceListRebuild: true);
            })
            {
                text = "Prune Handles",
                tooltip = "Sweep UnityObjectHandleTable and release any remaining destroyed Unity object wrappers.",
            };
            pruneBtn.AddToClassList("rils-btn-sm");
            diagBar.Add(pruneBtn);

            var unityProfilerBtn = new Button(() => EditorApplication.ExecuteMenuItem("Window/Analysis/Profiler"))
            {
                text = "Unity Profiler",
                tooltip = "Open Unity Profiler (Rils emits native ProfilerMarkers: Rils.Update, Rils.FixedUpdate, Rils.LateUpdate, Rils.EventBus.*).",
            };
            unityProfilerBtn.AddToClassList("rils-btn-sm");
            diagBar.Add(unityProfilerBtn);

            _playModeLiveContainer.Add(diagBar);

            // Telemetry metric tiles
            var metricsGrid = new VisualElement();
            metricsGrid.AddToClassList("rils-metrics-grid");
            metricsGrid.Add(CreateMetricTile("Active Behaviours", out _metricBehavioursValue, out _metricBehavioursSub));
            metricsGrid.Add(CreateMetricTile("Update Batch", out _metricUpdateValue, out _metricUpdateSub));
            metricsGrid.Add(CreateMetricTile("FixedUpdate", out _metricFixedValue, out _metricFixedSub));
            metricsGrid.Add(CreateMetricTile("LateUpdate", out _metricLateValue, out _metricLateSub));
            metricsGrid.Add(CreateMetricTile("Unity Handles", out _metricHandlesValue, out _metricHandlesSub));
            _playModeLiveContainer.Add(metricsGrid);

            _lastHotReloadBanner = new HelpBox(string.Empty, HelpBoxMessageType.Info);
            _lastHotReloadBanner.AddToClassList("rils-helpbox");
            _lastHotReloadBanner.style.display = DisplayStyle.None;
            _playModeLiveContainer.Add(_lastHotReloadBanner);

            // Frame timing bar graph card
            var graphCard = new VisualElement();
            graphCard.AddToClassList("rils-card");
            var graphHeader = new VisualElement();
            graphHeader.AddToClassList("rils-card-header");
            var graphTitle = new Label("Rils Frame Time History (Last 90 Frames)");
            graphTitle.AddToClassList("rils-card-title");
            graphHeader.Add(graphTitle);
            var graphSpacer = new VisualElement();
            graphSpacer.AddToClassList("rils-toolbar-spacer");
            graphHeader.Add(graphSpacer);
            _frameGraphCaption = new Label("Peak: 0.000 ms");
            _frameGraphCaption.AddToClassList("rils-muted");
            graphHeader.Add(_frameGraphCaption);
            graphCard.Add(graphHeader);

            _frameGraphBox = new VisualElement();
            _frameGraphBox.AddToClassList("rils-graph-box");
            graphCard.Add(_frameGraphBox);
            _playModeLiveContainer.Add(graphCard);

            // Per-entry timing breakdown card
            var entryCard = new VisualElement();
            entryCard.AddToClassList("rils-card");
            var entryTitle = new Label("Per-Behaviour Timing Breakdown");
            entryTitle.AddToClassList("rils-section-title");
            entryCard.Add(entryTitle);
            _entryTimingHint = new Label("Enable 'Deep Per-Behaviour Timing' above to measure per-script Update/FixedUpdate/LateUpdate cost (Event & Lifecycle hooks are always sampled).");
            _entryTimingHint.AddToClassList("rils-description");
            entryCard.Add(_entryTimingHint);
            _entryTimingContainer = new VisualElement();
            entryCard.Add(_entryTimingContainer);
            _playModeLiveContainer.Add(entryCard);

            // HandleTable breakdown card
            var handlesCard = new VisualElement();
            handlesCard.AddToClassList("rils-card");
            var handlesTitle = new Label("Unity Object HandleTable (By Type)");
            handlesTitle.AddToClassList("rils-section-title");
            handlesCard.Add(handlesTitle);
            _handleBreakdownContainer = new VisualElement();
            handlesCard.Add(_handleBreakdownContainer);
            _playModeLiveContainer.Add(handlesCard);

            // Runtime Errors & Stack Traces card
            _runtimeErrorsSection = new VisualElement();
            _runtimeErrorsSection.AddToClassList("rils-card");
            _runtimeErrorsSection.style.display = DisplayStyle.None;
            var errHeader = new VisualElement();
            errHeader.AddToClassList("rils-card-header");
            _runtimeErrorsTitle = new Label("Runtime Errors & Stack Traces");
            _runtimeErrorsTitle.AddToClassList("rils-card-title");
            errHeader.Add(_runtimeErrorsTitle);
            var errSpacer = new VisualElement();
            errSpacer.AddToClassList("rils-toolbar-spacer");
            errHeader.Add(errSpacer);
            var clearErrBtn = new Button(() =>
            {
                RilsDiagnosticsHub.ActiveSource.ClearErrorHistory();
                UpdatePlayModeTelemetry(forceListRebuild: true);
            })
            { text = "Clear" };
            clearErrBtn.AddToClassList("rils-btn-sm");
            errHeader.Add(clearErrBtn);
            _runtimeErrorsSection.Add(errHeader);
            _runtimeErrorsContainer = new VisualElement();
            _runtimeErrorsSection.Add(_runtimeErrorsContainer);
            _playModeLiveContainer.Add(_runtimeErrorsSection);

            // Active behaviours card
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

        private VisualElement BuildEventsPane()
        {
            var pane = new VisualElement();

            _eventsNotPlayingBanner = new HelpBox(
                "Enter Play Mode to monitor live RilsEventBus dispatches, typed OnEvent<E> payloads, and active subscriptions.",
                HelpBoxMessageType.Info);
            _eventsNotPlayingBanner.AddToClassList("rils-helpbox");
            pane.Add(_eventsNotPlayingBanner);

            _eventsLiveContainer = new VisualElement();
            pane.Add(_eventsLiveContainer);

            var controls = new VisualElement();
            controls.AddToClassList("rils-diag-toolbar");

            _eventTracingChip = new Button(() =>
            {
                IRilsDiagnosticsSource src = RilsDiagnosticsHub.ActiveSource;
                src.EventTracingEnabled = !src.EventTracingEnabled;
                UpdateEventsTab(forceRebuild: true);
            })
            { text = "● Event Tracing: ON" };
            _eventTracingChip.AddToClassList("rils-toggle-chip");
            controls.Add(_eventTracingChip);

            _eventPauseBtn = new Button(() =>
            {
                RilsDiagnosticsHub.EventTracePaused = !RilsDiagnosticsHub.EventTracePaused;
                UpdateEventsTab(forceRebuild: true);
            })
            { text = "Pause" };
            _eventPauseBtn.AddToClassList("rils-btn-sm");
            controls.Add(_eventPauseBtn);

            var clearEventsBtn = new Button(() =>
            {
                RilsDiagnosticsHub.ActiveSource.ClearEventTrace();
                _lastRenderedEventSeq = -1;
                UpdateEventsTab(forceRebuild: true);
            })
            { text = "Clear Trace" };
            clearEventsBtn.AddToClassList("rils-btn-sm");
            controls.Add(clearEventsBtn);

            var spacer = new VisualElement();
            spacer.AddToClassList("rils-toolbar-spacer");
            controls.Add(spacer);

            _eventSummaryLabel = new Label("Deferred queue: 0");
            _eventSummaryLabel.AddToClassList("rils-muted");
            controls.Add(_eventSummaryLabel);

            _eventsLiveContainer.Add(controls);

            var subsCard = new VisualElement();
            subsCard.AddToClassList("rils-card");
            _eventSubsTitle = new Label("Active Subscriptions (0)");
            _eventSubsTitle.AddToClassList("rils-section-title");
            subsCard.Add(_eventSubsTitle);
            _eventSubsContainer = new VisualElement();
            subsCard.Add(_eventSubsContainer);
            _eventsLiveContainer.Add(subsCard);

            var traceCard = new VisualElement();
            traceCard.AddToClassList("rils-card");
            _eventTraceTitle = new Label("Recent Event Dispatches (0)");
            _eventTraceTitle.AddToClassList("rils-section-title");
            traceCard.Add(_eventTraceTitle);
            _eventTraceContainer = new VisualElement();
            traceCard.Add(_eventTraceContainer);
            _eventsLiveContainer.Add(traceCard);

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
            if (_eventsPane != null)
            {
                _eventsPane.style.display = tab == Tab.Events ? DisplayStyle.Flex : DisplayStyle.None;
            }

            _cratesTabBtn?.EnableInClassList("rils-tab-btn--active", tab == Tab.Crates);
            _playModeTabBtn?.EnableInClassList("rils-tab-btn--active", tab == Tab.PlayMode);
            _eventsTabBtn?.EnableInClassList("rils-tab-btn--active", tab == Tab.Events);

            if (tab == Tab.Crates)
            {
                RebuildCratesTab();
            }
            else if (tab == Tab.PlayMode)
            {
                UpdatePlayModeTelemetry(forceListRebuild: true);
            }
            else
            {
                UpdateEventsTab(forceRebuild: true);
            }
        }

        private void RefreshAll()
        {
            RefreshAssetLists();
            UpdateToolbarState();
            UpdateTabLabels();
            RebuildCratesTab();
            UpdatePlayModeTelemetry(forceListRebuild: true);
            UpdateEventsTab(forceRebuild: true);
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
                    ? $"Crates ({total} · {errorCount} err)"
                    : $"Crates ({total})";
            }
            if (_playModeTabBtn != null)
            {
                int liveCount = RilsUnityRuntime.Current?.ActiveBehaviourCount ?? 0;
                _playModeTabBtn.text = EditorApplication.isPlaying
                    ? $"Profiler ({liveCount} live)"
                    : "Profiler";
            }
            if (_eventsTabBtn != null)
            {
                _eventsTabBtn.text = "Events";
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
            else if (_activeTab == Tab.Events)
            {
                UpdateEventsTab(forceRebuild: false);
            }
        }

        private void UpdatePlayModeTelemetry(bool forceListRebuild)
        {
            if (_notPlayingBanner == null || _playModeLiveContainer == null || _activeBehavioursContainer == null)
            {
                return;
            }

            IRilsDiagnosticsSource source = RilsDiagnosticsHub.ActiveSource;
            RilsDiagnosticsSnapshot snap = source.CaptureSnapshot();
            RilsUnityRuntime? runtime = RilsUnityRuntime.Current;
            bool isLive = snap.IsPlaying;

            _notPlayingBanner.style.display = isLive ? DisplayStyle.None : DisplayStyle.Flex;
            _playModeLiveContainer.style.display = isLive ? DisplayStyle.Flex : DisplayStyle.None;
            if (!isLive)
            {
                _lastPlayModeListSignature = string.Empty;
                return;
            }

            if (_targetSourceBadge != null)
            {
                _targetSourceBadge.text = $"Target: {snap.TargetLabel}";
            }
            if (_debuggerStatusBadge != null)
            {
                RilsDapServer? dap = runtime?.DapServer;
                _debuggerStatusBadge.RemoveFromClassList("rils-badge--ok");
                _debuggerStatusBadge.RemoveFromClassList("rils-badge--warn");
                _debuggerStatusBadge.RemoveFromClassList("rils-badge--info");
                if (dap == null || !dap.IsListening)
                {
                    _debuggerStatusBadge.text = "DAP: Off";
                }
                else if (dap.IsPaused)
                {
                    _debuggerStatusBadge.text = $"DAP: Paused (:{dap.ListeningPort})";
                    _debuggerStatusBadge.AddToClassList("rils-badge--warn");
                }
                else if (dap.IsClientConnected)
                {
                    _debuggerStatusBadge.text = $"DAP: Attached (:{dap.ListeningPort})";
                    _debuggerStatusBadge.AddToClassList("rils-badge--ok");
                }
                else
                {
                    _debuggerStatusBadge.text = $"DAP: Listening :{dap.ListeningPort}";
                    _debuggerStatusBadge.AddToClassList("rils-badge--info");
                }
            }
            if (_deepProfilingChip != null)
            {
                _deepProfilingChip.EnableInClassList("rils-toggle-chip--on", snap.DeepProfilingEnabled);
                _deepProfilingChip.text = snap.DeepProfilingEnabled
                    ? "● Deep Per-Behaviour Timing: ON"
                    : "○ Deep Per-Behaviour Timing: OFF";
            }
            if (_entryTimingHint != null)
            {
                _entryTimingHint.style.display = snap.DeepProfilingEnabled ? DisplayStyle.None : DisplayStyle.Flex;
            }

            if (_metricBehavioursValue != null) _metricBehavioursValue.text = snap.ActiveBehaviourCount.ToString();
            if (_metricBehavioursSub != null)
            {
                _metricBehavioursSub.text =
                    $"{snap.LoadedCrateCount} crate(s) · Gen #{RilsUnityRuntime.HotReloadGeneration}";
            }

            if (_metricUpdateValue != null) _metricUpdateValue.text = $"{snap.LastUpdateMs:F3} ms";
            if (_metricUpdateSub != null) _metricUpdateSub.text = $"{runtime?.ActiveUpdateCount ?? 0} active";

            if (_metricFixedValue != null) _metricFixedValue.text = $"{snap.LastFixedUpdateMs:F3} ms";
            if (_metricFixedSub != null) _metricFixedSub.text = $"{runtime?.ActiveFixedUpdateCount ?? 0} active";

            if (_metricLateValue != null) _metricLateValue.text = $"{snap.LastLateUpdateMs:F3} ms";
            if (_metricLateSub != null) _metricLateSub.text = $"{runtime?.ActiveLateUpdateCount ?? 0} active";

            if (_metricHandlesValue != null) _metricHandlesValue.text = snap.HandleTable.AliveCount.ToString();
            if (_metricHandlesSub != null)
            {
                _metricHandlesSub.text = snap.HandleTable.DestroyedCount > 0
                    ? $"{snap.HandleTable.DestroyedCount} destroyed pending"
                    : $"{snap.HandleTable.TotalSlots} total slot(s)";
            }

            RenderFrameGraph(snap.FrameHistory);
            RenderEntryTimingTable(snap.EntryStats);
            RenderHandleBreakdown(snap.HandleTable);
            RenderRuntimeErrors(snap.RecentErrors);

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

            if (runtime == null) return;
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

        private void RenderFrameGraph(RilsFrameTimingSample[] history)
        {
            if (_frameGraphBox == null) return;
            _frameGraphBox.Clear();
            if (history == null || history.Length == 0)
            {
                if (_frameGraphCaption != null) _frameGraphCaption.text = "No frame samples yet";
                var empty = new Label("Waiting for Play Mode frame samples...");
                empty.AddToClassList("rils-muted");
                _frameGraphBox.Add(empty);
                return;
            }

            double peak = 0.0;
            double sum = 0.0;
            for (int i = 0; i < history.Length; i++)
            {
                double total = history[i].TotalMs;
                sum += total;
                if (total > peak) peak = total;
            }
            double avg = sum / history.Length;
            double scaleMax = Math.Max(peak, 0.25);
            if (_frameGraphCaption != null)
            {
                _frameGraphCaption.text = $"Avg: {avg:F3} ms  |  Peak: {peak:F3} ms  ({history.Length} frames)";
            }

            for (int i = 0; i < history.Length; i++)
            {
                RilsFrameTimingSample s = history[i];
                double total = s.TotalMs;
                float pct = Mathf.Clamp((float)(total / scaleMax) * 100f, 3f, 100f);
                var bar = new VisualElement();
                bar.AddToClassList("rils-graph-bar");
                if (total >= 4.0) bar.AddToClassList("rils-graph-bar--err");
                else if (total >= 1.5) bar.AddToClassList("rils-graph-bar--warn");
                bar.style.height = Length.Percent(pct);
                bar.tooltip =
                    $"Frame #{s.FrameCount}\nTotal: {total:F3} ms\n" +
                    $"Update: {s.UpdateMs:F3} ms | Fixed: {s.FixedUpdateMs:F3} ms | Late: {s.LateUpdateMs:F3} ms | Events: {s.EventMs:F3} ms\n" +
                    $"Behaviours: {s.ActiveBehaviourCount} | Handles: {s.LiveHandleCount}";
                _frameGraphBox.Add(bar);
            }
        }

        private void RenderEntryTimingTable(RilsEntryTimingStat[] stats)
        {
            if (_entryTimingContainer == null) return;
            _entryTimingContainer.Clear();
            if (stats == null || stats.Length == 0)
            {
                var empty = new Label("No behaviour timing samples collected yet.");
                empty.AddToClassList("rils-muted");
                _entryTimingContainer.Add(empty);
                return;
            }

            var header = new VisualElement();
            header.AddToClassList("rils-table-header");
            header.Add(CreateColLabel("Entry", 180, flexGrow: 1));
            header.Add(CreateColLabel("Inst", 36));
            header.Add(CreateColLabel("Update", 78));
            header.Add(CreateColLabel("Events", 72));
            header.Add(CreateColLabel("Peak", 66));
            header.Add(CreateColLabel("Total", 76));
            header.Add(CreateColLabel("Calls", 54));
            _entryTimingContainer.Add(header);

            int shown = 0;
            for (int i = 0; i < stats.Length; i++)
            {
                RilsEntryTimingStat st = stats[i];
                if (!MatchesFilter(st.EntryId) && !MatchesFilter(st.CrateName)) continue;
                var row = new VisualElement();
                row.AddToClassList("rils-table-row");
                row.tooltip =
                    $"{st.EntryId} ({st.CrateName})\n" +
                    $"Update: {st.UpdateTotalMs:F3} ms ({st.UpdateCalls} calls, peak {st.UpdatePeakMs:F3} ms)\n" +
                    $"Fixed: {st.FixedUpdateTotalMs:F3} ms ({st.FixedUpdateCalls} calls)\n" +
                    $"Late: {st.LateUpdateTotalMs:F3} ms ({st.LateUpdateCalls} calls)\n" +
                    $"Events: {st.EventTotalMs:F3} ms ({st.EventCalls} calls, peak {st.EventPeakMs:F3} ms)\n" +
                    $"Lifecycle: {st.LifecycleTotalMs:F3} ms ({st.LifecycleCalls} calls)";

                row.Add(CreateColLabel(st.EntryId, 180, flexGrow: 1));
                row.Add(CreateColLabel(st.ActiveInstances.ToString(), 36));
                row.Add(CreateColLabel($"{st.UpdateTotalMs:F2} ms", 78));
                row.Add(CreateColLabel($"{st.EventTotalMs:F2} ms", 72));
                row.Add(CreateColLabel($"{st.PeakMs:F3} ms", 66));
                row.Add(CreateColLabel($"{st.TotalMs:F2} ms", 76));
                row.Add(CreateColLabel(st.TotalCalls.ToString(), 54));
                _entryTimingContainer.Add(row);
                shown++;
            }
            if (shown == 0)
            {
                var empty = new Label("No entries match the current search filter.");
                empty.AddToClassList("rils-muted");
                _entryTimingContainer.Add(empty);
            }
        }

        private void RenderHandleBreakdown(RilsHandleTableSnapshot handles)
        {
            if (_handleBreakdownContainer == null) return;
            _handleBreakdownContainer.Clear();
            if (handles.ByType == null || handles.ByType.Length == 0)
            {
                var empty = new Label("UnityObjectHandleTable is empty (0 active slots).");
                empty.AddToClassList("rils-muted");
                _handleBreakdownContainer.Add(empty);
                return;
            }

            var wrap = new VisualElement();
            wrap.style.flexDirection = FlexDirection.Row;
            wrap.style.flexWrap = Wrap.Wrap;
            for (int i = 0; i < handles.ByType.Length; i++)
            {
                RilsHandleTypeStat s = handles.ByType[i];
                if (!MatchesFilter(s.TypeName)) continue;
                string text = s.DestroyedCount > 0
                    ? $"{s.TypeName}: {s.AliveCount} alive / {s.DestroyedCount} dead"
                    : $"{s.TypeName}: {s.AliveCount}";
                Label badge = RilsUiToolkitTheme.CreateBadge(
                    text,
                    s.DestroyedCount > 0 ? "rils-badge--warn" : "rils-badge--info");
                badge.style.marginRight = 5;
                badge.style.marginBottom = 4;
                wrap.Add(badge);
            }
            _handleBreakdownContainer.Add(wrap);
        }

        private void RenderRuntimeErrors(RilsRuntimeErrorRecord[] errors)
        {
            if (_runtimeErrorsSection == null || _runtimeErrorsContainer == null) return;
            if (errors == null || errors.Length == 0)
            {
                _runtimeErrorsSection.style.display = DisplayStyle.None;
                return;
            }

            _runtimeErrorsSection.style.display = DisplayStyle.Flex;
            if (_runtimeErrorsTitle != null)
            {
                _runtimeErrorsTitle.text = $"Runtime Errors & Stack Traces ({errors.Length})";
            }
            _runtimeErrorsContainer.Clear();
            int showCount = Math.Min(errors.Length, 12);
            for (int i = 0; i < showCount; i++)
            {
                RilsRuntimeErrorRecord err = errors[i];
                var card = new VisualElement();
                card.AddToClassList("rils-diag-card");

                var title = new Label($"[Frame #{err.FrameCount}] {err.BehaviourName}.{err.Hook} ({err.EntryId})");
                title.AddToClassList("rils-diag-title");
                card.Add(title);

                var msg = new Label(err.Message);
                msg.AddToClassList("rils-diag-msg");
                card.Add(msg);

                if (err.Frames != null && err.Frames.Length > 0)
                {
                    for (int f = 0; f < err.Frames.Length; f++)
                    {
                        RilsResolvedStackFrame frame = err.Frames[f];
                        string locText = frame.HasLocation
                            ? $"{frame.SourcePath}:{frame.Line}"
                            : frame.SourcePath;
                        var frameBtn = new Button(() =>
                        {
                            if (frame.HasLocation)
                            {
                                RilsExternalEditorLauncher.OpenFileAtLine(frame.SourcePath, frame.Line, Math.Max(1, frame.Column));
                            }
                        })
                        {
                            text = string.IsNullOrEmpty(locText)
                                ? $"at {frame.Function}"
                                : $"at {frame.Function}  ({locText})",
                        };
                        frameBtn.AddToClassList("rils-stack-frame-btn");
                        frameBtn.SetEnabled(frame.HasLocation);
                        card.Add(frameBtn);
                    }
                }
                else if (!string.IsNullOrEmpty(err.SourcePath) && err.Line > 0)
                {
                    string p = err.SourcePath;
                    int ln = err.Line;
                    var jumpBtn = new Button(() => RilsExternalEditorLauncher.OpenFileAtLine(p, ln, 1))
                    { text = $"Jump to {p}:{ln}" };
                    jumpBtn.AddToClassList("rils-stack-frame-btn");
                    card.Add(jumpBtn);
                }

                _runtimeErrorsContainer.Add(card);
            }
        }

        private void UpdateEventsTab(bool forceRebuild)
        {
            if (_eventsNotPlayingBanner == null || _eventsLiveContainer == null) return;
            IRilsDiagnosticsSource source = RilsDiagnosticsHub.ActiveSource;
            RilsDiagnosticsSnapshot snap = source.CaptureSnapshot();
            bool isLive = snap.IsPlaying;

            _eventsNotPlayingBanner.style.display = isLive ? DisplayStyle.None : DisplayStyle.Flex;
            _eventsLiveContainer.style.display = isLive ? DisplayStyle.Flex : DisplayStyle.None;
            if (!isLive) return;

            if (_eventTracingChip != null)
            {
                _eventTracingChip.EnableInClassList("rils-toggle-chip--on", snap.EventTracingEnabled);
                _eventTracingChip.text = snap.EventTracingEnabled ? "● Event Tracing: ON" : "○ Event Tracing: OFF";
            }
            if (_eventPauseBtn != null)
            {
                _eventPauseBtn.text = RilsDiagnosticsHub.EventTracePaused ? "Resume" : "Pause";
            }
            if (_eventSummaryLabel != null)
            {
                _eventSummaryLabel.text =
                    $"Last flush: {snap.LastEventFlushMs:F3} ms  |  Pending deferred: {snap.PendingDeferredEvents}";
            }

            // Active subscriptions
            if (_eventSubsContainer != null)
            {
                _eventSubsContainer.Clear();
                RilsEventSubscriptionInfo[] subs = snap.EventSubscriptions;
                if (_eventSubsTitle != null)
                {
                    _eventSubsTitle.text = $"Active Subscriptions ({subs.Length})";
                }
                int shownSubs = 0;
                for (int i = 0; i < subs.Length; i++)
                {
                    RilsEventSubscriptionInfo sub = subs[i];
                    if (!MatchesFilter(sub.EventName)) continue;
                    var row = new VisualElement();
                    row.AddToClassList("rils-list-row");
                    row.Add(RilsUiToolkitTheme.CreateBadge(
                        sub.IsTyped ? "TYPED" : "NAMED",
                        sub.IsTyped ? "rils-badge--info" : null));
                    var nameLabel = new Label(sub.EventName);
                    nameLabel.AddToClassList("rils-list-name");
                    row.Add(nameLabel);
                    var countLabel = new Label(
                        $"Rils: {sub.RilsSubscriberCount} · C#: {sub.ManagedSubscriberCount}" +
                        (sub.SubscriberLabels.Length > 0
                            ? "  —  " + string.Join(", ", sub.SubscriberLabels.Take(4)) +
                              (sub.SubscriberLabels.Length > 4 ? $" (+{sub.SubscriberLabels.Length - 4})" : string.Empty)
                            : string.Empty));
                    countLabel.AddToClassList("rils-list-status");
                    countLabel.AddToClassList("rils-muted");
                    row.Add(countLabel);
                    _eventSubsContainer.Add(row);
                    shownSubs++;
                }
                if (shownSubs == 0)
                {
                    var empty = new Label(subs.Length == 0
                        ? "No active event subscriptions."
                        : "No subscriptions match the current search filter.");
                    empty.AddToClassList("rils-muted");
                    _eventSubsContainer.Add(empty);
                }
            }

            // Recent event trace (skip DOM rebuild when sequence & filter unchanged)
            RilsEventTraceRecord[] trace = snap.EventTrace;
            long latestSeq = trace.Length > 0 ? trace[0].Sequence : 0;
            if (!forceRebuild
                && latestSeq == _lastRenderedEventSeq
                && trace.Length == _lastRenderedEventCount
                && string.Equals(_searchFilter, _lastEventFilterRendered, StringComparison.Ordinal))
            {
                return;
            }
            _lastRenderedEventSeq = latestSeq;
            _lastRenderedEventCount = trace.Length;
            _lastEventFilterRendered = _searchFilter;

            if (_eventTraceContainer == null) return;
            _eventTraceContainer.Clear();
            if (_eventTraceTitle != null)
            {
                _eventTraceTitle.text = $"Recent Event Dispatches ({trace.Length} / {RilsDiagnosticsHub.EventTraceCapacity})";
            }
            if (trace.Length == 0)
            {
                var empty = new Label("No events recorded yet.");
                empty.AddToClassList("rils-muted");
                _eventTraceContainer.Add(empty);
                return;
            }

            var header = new VisualElement();
            header.AddToClassList("rils-table-header");
            header.Add(CreateColLabel("Frame", 50));
            header.Add(CreateColLabel("Mode", 64));
            header.Add(CreateColLabel("Event", 150, flexGrow: 1));
            header.Add(CreateColLabel("Payload", 140, flexGrow: 1));
            header.Add(CreateColLabel("Recv", 36));
            header.Add(CreateColLabel("Time", 60));
            _eventTraceContainer.Add(header);

            int shownEvents = 0;
            int maxRows = Math.Min(trace.Length, 100);
            for (int i = 0; i < trace.Length && shownEvents < maxRows; i++)
            {
                RilsEventTraceRecord ev = trace[i];
                if (!MatchesFilter(ev.EventName)
                    && !MatchesFilter(ev.SenderName)
                    && !MatchesFilter(ev.TargetName)
                    && !MatchesFilter(ev.PayloadSummary))
                {
                    continue;
                }

                var row = new VisualElement();
                row.AddToClassList("rils-table-row");
                string route = string.IsNullOrEmpty(ev.TargetName)
                    ? $"{ev.SenderName} -> Broadcast"
                    : $"{ev.SenderName} -> {ev.TargetName}";
                row.tooltip =
                    $"#{ev.Sequence} Frame {ev.FrameCount} ({ev.TimestampSeconds:F2}s)\n" +
                    $"Route: {route}\n" +
                    $"Event: {ev.EventName} ({ev.Mode}{(ev.IsDeferred ? ", Deferred" : string.Empty)})\n" +
                    $"Payload: {ev.PayloadSummary}\n" +
                    $"Receivers: {ev.ReceiverCount} | Elapsed: {ev.ElapsedMs:F3} ms";

                row.Add(CreateColLabel($"#{ev.FrameCount}", 50));
                string modeTag = ev.Mode switch
                {
                    RilsEventTraceMode.BroadcastTyped => ev.IsDeferred ? "T·DEF" : "TYPED",
                    RilsEventTraceMode.SendTyped => ev.IsDeferred ? "TS·DEF" : "T·SEND",
                    RilsEventTraceMode.Send => ev.IsDeferred ? "S·DEF" : "SEND",
                    _ => ev.IsDeferred ? "B·DEF" : "BCAST",
                };
                Label modeBadge = RilsUiToolkitTheme.CreateBadge(
                    modeTag,
                    ev.Mode == RilsEventTraceMode.BroadcastTyped || ev.Mode == RilsEventTraceMode.SendTyped
                        ? "rils-badge--info"
                        : null);
                modeBadge.style.width = 58;
                modeBadge.style.marginRight = 6;
                row.Add(modeBadge);

                string eventDisplay = string.IsNullOrEmpty(ev.TargetName)
                    ? ev.EventName
                    : $"{ev.EventName} -> {ev.TargetName}";
                row.Add(CreateColLabel(eventDisplay, 150, flexGrow: 1));
                row.Add(CreateColLabel(ev.PayloadSummary, 140, flexGrow: 1, muted: true));
                row.Add(CreateColLabel(ev.ReceiverCount.ToString(), 36));
                row.Add(CreateColLabel($"{ev.ElapsedMs:F2}ms", 60));
                _eventTraceContainer.Add(row);
                shownEvents++;
            }
            if (shownEvents == 0)
            {
                var empty = new Label("No recorded events match the current search filter.");
                empty.AddToClassList("rils-muted");
                _eventTraceContainer.Add(empty);
            }
        }

        private static Label CreateColLabel(string text, float minWidth, float flexGrow = 0f, bool muted = false)
        {
            var label = new Label(text);
            label.style.minWidth = minWidth;
            if (flexGrow > 0f)
            {
                label.style.flexGrow = flexGrow;
                label.style.flexShrink = 1;
            }
            else
            {
                label.style.width = minWidth;
                label.style.flexShrink = 0;
            }
            label.style.overflow = Overflow.Hidden;
            label.style.textOverflow = TextOverflow.Ellipsis;
            label.style.whiteSpace = WhiteSpace.NoWrap;
            label.style.marginRight = 4;
            if (muted) label.AddToClassList("rils-muted");
            return label;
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
