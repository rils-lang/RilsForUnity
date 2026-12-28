#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Rils.Unity.Editor
{
    /// Unified Unity Editor workbench (`Window > Rils > Dashboard` or `Rils > Dashboard`)
    /// providing:
    /// - Crate & standalone script build status, cache hits, bytecode sizes, and clickable error jump
    /// - PlayMode live runtime monitor (batch tick timings, active `RilsBehaviour` list, hot-reload status)
    /// - One-click `Build All`, `Hot Reload`, `Clear Cache`, `Sync Bindings`, and `Settings` actions.
    internal sealed class RilsDashboardWindow : EditorWindow
    {
        private enum Tab
        {
            Crates = 0,
            PlayMode = 1,
        }

        private Tab _activeTab = Tab.Crates;
        private Vector2 _scrollPosition;
        private string _searchFilter = string.Empty;
        private RilsBuildAllSummary? _lastBuildSummary;
        private List<RilsProjectAsset> _cachedCrates = new List<RilsProjectAsset>();
        private List<RilsScriptAsset> _cachedStandaloneScripts = new List<RilsScriptAsset>();
        private double _lastAssetScanTime;

        private static GUIStyle? _okBadgeStyle;
        private static GUIStyle? _errBadgeStyle;
        private static GUIStyle? _mutedStyle;

        [MenuItem("Window/Rils/Dashboard", priority = 100)]
        [MenuItem("Rils/Dashboard", priority = 1)]
        internal static void ShowWindow()
        {
            var window = GetWindow<RilsDashboardWindow>("Rils Dashboard");
            window.minSize = new Vector2(560f, 360f);
            window.RefreshAssetLists(force: true);
            window.Show();
        }

        private void OnEnable()
        {
            RefreshAssetLists(force: true);
            RilsPlayModeHotReloader.ReloadCompleted += OnHotReloadCompleted;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        private void OnDisable()
        {
            RilsPlayModeHotReloader.ReloadCompleted -= OnHotReloadCompleted;
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
        }

        private void OnHotReloadCompleted() => Repaint();

        private void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.EnteredPlayMode)
            {
                _activeTab = Tab.PlayMode;
            }
            Repaint();
        }

        private void OnInspectorUpdate()
        {
            if (EditorApplication.isPlaying)
            {
                Repaint();
            }
        }

        private void RefreshAssetLists(bool force = false)
        {
            double now = EditorApplication.timeSinceStartup;
            if (!force && now - _lastAssetScanTime < 2.0) return;
            _lastAssetScanTime = now;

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

        private void OnGUI()
        {
            EnsureStyles();
            RefreshAssetLists();

            DrawTopToolbar();
            EditorGUILayout.Space(4f);

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                string crateTabLabel = $"Crates & Diagnostics ({_cachedCrates.Count + _cachedStandaloneScripts.Count})";
                int liveCount = RilsUnityRuntime.Current?.ActiveBehaviourCount ?? 0;
                string playTabLabel = EditorApplication.isPlaying
                    ? $"PlayMode Monitor ({liveCount} live)"
                    : "PlayMode Monitor";

                _activeTab = (Tab)GUILayout.Toolbar(
                    (int)_activeTab,
                    new[] { crateTabLabel, playTabLabel },
                    EditorStyles.toolbarButton);

                GUILayout.FlexibleSpace();
                _searchFilter = EditorGUILayout.TextField(_searchFilter, EditorStyles.toolbarSearchField, GUILayout.Width(180f));
                if (GUILayout.Button("Refresh", EditorStyles.toolbarButton, GUILayout.Width(58f)))
                {
                    RefreshAssetLists(force: true);
                }
            }

            _scrollPosition = EditorGUILayout.BeginScrollView(_scrollPosition);
            if (_activeTab == Tab.Crates)
            {
                DrawCratesTab();
            }
            else
            {
                DrawPlayModeTab();
            }
            EditorGUILayout.EndScrollView();
        }

        private void DrawTopToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                if (GUILayout.Button("Build All", EditorStyles.toolbarButton, GUILayout.Width(70f)))
                {
                    RilsBytecodePruneSetting prune = RilsProjectSettings.instance.EditorPruneMode;
                    _lastBuildSummary = RilsCrateBuildPipeline.BuildAllEntryArtifacts(prune, logSummary: true);
                    Repaint();
                }

                using (new EditorGUI.DisabledScope(!EditorApplication.isPlaying))
                {
                    string reloadLabel = RilsUnityRuntime.HotReloadGeneration > 0
                        ? $"Hot Reload (#{RilsUnityRuntime.HotReloadGeneration})"
                        : "Hot Reload";
                    if (GUILayout.Button(new GUIContent(reloadLabel, "Recompile changed crates & swap VM in Play Mode (Ctrl+Shift+R)."), EditorStyles.toolbarButton, GUILayout.Width(105f)))
                    {
                        RilsPlayModeHotReloader.TriggerHotReload(force: true);
                        Repaint();
                    }
                }

                if (GUILayout.Button("Clear Cache", EditorStyles.toolbarButton, GUILayout.Width(82f)))
                {
                    RilsCrateBuildPipeline.ClearBuildCache();
                    _lastBuildSummary = null;
                    Repaint();
                }

                if (GUILayout.Button("Settings", EditorStyles.toolbarButton, GUILayout.Width(64f)))
                {
                    SettingsService.OpenProjectSettings("Project/Rils");
                }

                GUILayout.FlexibleSpace();

                bool autoHot = RilsProjectSettings.instance.AutoHotReloadInPlayMode;
                bool nextAutoHot = GUILayout.Toggle(
                    autoHot,
                    new GUIContent("Auto Hot-Reload", "Automatically hot-reload edited .rils files during Play Mode."),
                    EditorStyles.toolbarButton);
                if (nextAutoHot != autoHot)
                {
                    RilsProjectSettings.instance.AutoHotReloadInPlayMode = nextAutoHot;
                    RilsProjectSettings.instance.SaveSettings();
                }
            }
        }

        private void DrawCratesTab()
        {
            EditorGUILayout.Space(4f);
            if (_lastBuildSummary.HasValue)
            {
                RilsBuildAllSummary s = _lastBuildSummary.Value;
                MessageType msgType = s.FailedCount > 0 ? MessageType.Error : MessageType.Info;
                EditorGUILayout.HelpBox(
                    $"Last Build All: {s.EntryCrateCount} entry crate(s), {s.PureLibraryCrateCount} lib(s), " +
                    $"{s.StandaloneScriptCount} standalone ({s.CacheHitCount} cache hits) | " +
                    $"{s.TotalBytecodeBytes / 1024.0:F1} KB | {s.ElapsedMilliseconds} ms | Failed: {s.FailedCount}",
                    msgType);
            }

            var failedRecords = new List<(string Label, RilsCrateBuildRecord Record)>();

            EditorGUILayout.LabelField("Rils Crates (rils.toml)", EditorStyles.boldLabel);
            if (_cachedCrates.Count == 0)
            {
                EditorGUILayout.LabelField("  No Rils crates found under Assets/.", _mutedStyle);
            }
            else
            {
                for (int i = 0; i < _cachedCrates.Count; i++)
                {
                    RilsProjectAsset crate = _cachedCrates[i];
                    if (crate == null) continue;
                    if (!MatchesFilter(crate.ProjectName) && !MatchesFilter(crate.ManifestAssetPath)) continue;

                    DrawCrateRow(crate, failedRecords);
                }
            }

            if (_cachedStandaloneScripts.Count > 0)
            {
                EditorGUILayout.Space(8f);
                EditorGUILayout.LabelField("Standalone Behaviour Scripts (.rils)", EditorStyles.boldLabel);
                for (int i = 0; i < _cachedStandaloneScripts.Count; i++)
                {
                    RilsScriptAsset script = _cachedStandaloneScripts[i];
                    if (script == null) continue;
                    if (!MatchesFilter(script.SourceName)) continue;

                    DrawStandaloneScriptRow(script, failedRecords);
                }
            }

            if (failedRecords.Count > 0)
            {
                EditorGUILayout.Space(10f);
                EditorGUILayout.LabelField($"Diagnostics ({failedRecords.Count} Error(s))", EditorStyles.boldLabel);
                for (int i = 0; i < failedRecords.Count; i++)
                {
                    (string label, RilsCrateBuildRecord rec) = failedRecords[i];
                    using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                    {
                        EditorGUILayout.LabelField(label, EditorStyles.boldLabel);
                        EditorGUILayout.LabelField(rec.ErrorMessage, EditorStyles.wordWrappedMiniLabel);
                        if (!string.IsNullOrEmpty(rec.ErrorSourcePath))
                        {
                            int targetLine = rec.ErrorLine > 0 ? rec.ErrorLine : 1;
                            string btnLabel = rec.ErrorLine > 0
                                ? $"Jump to {rec.ErrorSourcePath}:{rec.ErrorLine}"
                                : $"Open {rec.ErrorSourcePath}";
                            if (GUILayout.Button(btnLabel, EditorStyles.miniButton, GUILayout.Width(280f)))
                            {
                                RilsExternalEditorLauncher.OpenFileAtLine(
                                    rec.ErrorSourcePath,
                                    targetLine,
                                    Math.Max(1, rec.ErrorColumn));
                            }
                        }
                    }
                }
            }
        }

        private void DrawCrateRow(
            RilsProjectAsset crate,
            List<(string Label, RilsCrateBuildRecord Record)> failedRecords)
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                string kindTag = crate.HasEntries ? "[Entry]" : "[Lib]";
                EditorGUILayout.LabelField($"{kindTag} {crate.ProjectName}", EditorStyles.boldLabel, GUILayout.Width(175f));

                if (!crate.HasEntries)
                {
                    EditorGUILayout.LabelField("Library crate (linked into dependents)", _mutedStyle);
                }
                else if (RilsCrateBuildPipeline.TryGetBuildRecord(crate.ArtifactKey, out RilsCrateBuildRecord rec))
                {
                    if (rec.Succeeded)
                    {
                        string status = rec.CacheHit
                            ? $"OK (cached) · {rec.BytecodeLength / 1024.0:F1} KB"
                            : $"OK ({rec.ElapsedMilliseconds} ms) · {rec.BytecodeLength / 1024.0:F1} KB";
                        EditorGUILayout.LabelField(status, _okBadgeStyle);
                    }
                    else
                    {
                        EditorGUILayout.LabelField("FAILED", _errBadgeStyle, GUILayout.Width(65f));
                        EditorGUILayout.LabelField(rec.ErrorMessage, EditorStyles.miniLabel);
                        failedRecords.Add((crate.ProjectName, rec));
                    }
                }
                else
                {
                    string outPath = RilsCrateBuildPipeline.GetEditorArtifactFullPath(crate.ArtifactKey);
                    string diskStatus = File.Exists(outPath)
                        ? $"On disk ({new FileInfo(outPath).Length / 1024.0:F1} KB)"
                        : "Not built yet";
                    EditorGUILayout.LabelField(diskStatus, _mutedStyle);
                }

                GUILayout.FlexibleSpace();

                if (crate.HasEntries && GUILayout.Button("Build", EditorStyles.miniButtonLeft, GUILayout.Width(48f)))
                {
                    RilsCrateBuildPipeline.BuildProjectCrate(crate, RilsProjectSettings.instance.EditorPruneMode);
                    Repaint();
                }
                if (GUILayout.Button("Open", EditorStyles.miniButtonMid, GUILayout.Width(46f)))
                {
                    string path = !string.IsNullOrWhiteSpace(crate.EntrySourcePath)
                        ? crate.EntrySourcePath
                        : crate.ManifestAssetPath;
                    RilsExternalEditorLauncher.OpenFileAtLine(path, 1, 1);
                }
                if (GUILayout.Button("Ping", EditorStyles.miniButtonRight, GUILayout.Width(42f)))
                {
                    EditorGUIUtility.PingObject(crate);
                    Selection.activeObject = crate;
                }
            }
        }

        private void DrawStandaloneScriptRow(
            RilsScriptAsset script,
            List<(string Label, RilsCrateBuildRecord Record)> failedRecords)
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(Path.GetFileName(script.SourceName), EditorStyles.boldLabel, GUILayout.Width(175f));
                if (RilsCrateBuildPipeline.TryGetBuildRecord(script.ArtifactKey, out RilsCrateBuildRecord rec))
                {
                    if (rec.Succeeded)
                    {
                        string status = rec.CacheHit
                            ? $"OK (cached) · {rec.BytecodeLength / 1024.0:F1} KB"
                            : $"OK ({rec.ElapsedMilliseconds} ms) · {rec.BytecodeLength / 1024.0:F1} KB";
                        EditorGUILayout.LabelField(status, _okBadgeStyle);
                    }
                    else
                    {
                        EditorGUILayout.LabelField("FAILED", _errBadgeStyle, GUILayout.Width(65f));
                        EditorGUILayout.LabelField(rec.ErrorMessage, EditorStyles.miniLabel);
                        failedRecords.Add((script.SourceName, rec));
                    }
                }
                else
                {
                    EditorGUILayout.LabelField("Not built yet", _mutedStyle);
                }

                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Build", EditorStyles.miniButtonLeft, GUILayout.Width(48f)))
                {
                    RilsCrateBuildPipeline.BuildStandaloneScript(script, RilsProjectSettings.instance.EditorPruneMode);
                    Repaint();
                }
                if (GUILayout.Button("Open", EditorStyles.miniButtonMid, GUILayout.Width(46f)))
                {
                    RilsExternalEditorLauncher.OpenFileAtLine(script.SourceName, 1, 1);
                }
                if (GUILayout.Button("Ping", EditorStyles.miniButtonRight, GUILayout.Width(42f)))
                {
                    EditorGUIUtility.PingObject(script);
                    Selection.activeObject = script;
                }
            }
        }

        private void DrawPlayModeTab()
        {
            EditorGUILayout.Space(4f);
            RilsUnityRuntime? runtime = RilsUnityRuntime.Current;
            if (!EditorApplication.isPlaying || runtime == null)
            {
                EditorGUILayout.HelpBox(
                    "Enter Play Mode to inspect live RilsBehaviour instances, batch tick timings, and hot-reload status.",
                    MessageType.Info);
                return;
            }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("Live VM Session Telemetry", EditorStyles.boldLabel);
                EditorGUILayout.LabelField(
                    $"Active Behaviours: {runtime.ActiveBehaviourCount}   |   " +
                    $"Loaded Programs: {runtime.LoadedProgramCount}   |   " +
                    $"Hot-Reload Gen: #{RilsUnityRuntime.HotReloadGeneration}");
                EditorGUILayout.LabelField(
                    $"Update: {runtime.ActiveUpdateCount} ({runtime.LastUpdateMs:F3} ms)   |   " +
                    $"FixedUpdate: {runtime.ActiveFixedUpdateCount} ({runtime.LastFixedUpdateMs:F3} ms)   |   " +
                    $"LateUpdate: {runtime.ActiveLateUpdateCount} ({runtime.LastLateUpdateMs:F3} ms)");

                if (RilsPlayModeHotReloader.LastReloadResult.HasValue)
                {
                    RilsHotReloadResult hr = RilsPlayModeHotReloader.LastReloadResult.Value;
                    string summary = hr.FailedCount == 0
                        ? $"Last Hot-Reload: {hr.ReloadedCount} reloaded ({hr.PreservedStateCount} state preserved) in {hr.ElapsedMilliseconds} ms"
                        : $"Last Hot-Reload: {hr.ReloadedCount} reloaded, {hr.FailedCount} failed ({hr.ErrorMessage})";
                    EditorGUILayout.LabelField(summary, hr.FailedCount == 0 ? _okBadgeStyle : _errBadgeStyle);
                }
            }

            EditorGUILayout.Space(6f);
            List<RilsBehaviour> behaviours = runtime.SnapshotActiveBehaviours();
            EditorGUILayout.LabelField($"Active RilsBehaviours ({behaviours.Count})", EditorStyles.boldLabel);

            if (behaviours.Count == 0)
            {
                EditorGUILayout.LabelField("  No active RilsBehaviour instances in the loaded scene(s).", _mutedStyle);
                return;
            }

            for (int i = 0; i < behaviours.Count; i++)
            {
                RilsBehaviour b = behaviours[i];
                if (b == null) continue;
                string entryName = b.Entry != null ? b.Entry.CanonicalTypeName : "(unassigned)";
                if (!MatchesFilter(b.name) && !MatchesFilter(entryName)) continue;

                using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    EditorGUILayout.LabelField(b.name, EditorStyles.boldLabel, GUILayout.Width(160f));
                    EditorGUILayout.LabelField(entryName, GUILayout.Width(180f));

                    bool hasErr = !string.IsNullOrEmpty(b.LastErrorMessage);
                    if (hasErr)
                    {
                        EditorGUILayout.LabelField($"ERROR ({b.LastErrorHook})", _errBadgeStyle, GUILayout.Width(115f));
                    }
                    else if (!b.isActiveAndEnabled)
                    {
                        EditorGUILayout.LabelField("Disabled", _mutedStyle, GUILayout.Width(75f));
                    }
                    else
                    {
                        EditorGUILayout.LabelField("Running", _okBadgeStyle, GUILayout.Width(75f));
                    }

                    GUILayout.FlexibleSpace();

                    if (hasErr && !string.IsNullOrEmpty(b.LastErrorSourcePath) && b.LastErrorLine > 0)
                    {
                        if (GUILayout.Button("Error", EditorStyles.miniButtonLeft, GUILayout.Width(48f)))
                        {
                            RilsExternalEditorLauncher.OpenFileAtLine(b.LastErrorSourcePath!, b.LastErrorLine, 1);
                        }
                    }
                    if (hasErr && GUILayout.Button("Retry", EditorStyles.miniButtonMid, GUILayout.Width(46f)))
                    {
                        b.RetryAfterError();
                    }
                    if (b.Entry != null && GUILayout.Button("Source", EditorStyles.miniButtonMid, GUILayout.Width(52f)))
                    {
                        if (RilsSourceDiagnostics.TryFindEntryDefinition(b.Entry, out string p, out int ln))
                        {
                            RilsExternalEditorLauncher.OpenFileAtLine(p, ln, 1);
                        }
                    }
                    if (GUILayout.Button("Select", EditorStyles.miniButtonRight, GUILayout.Width(50f)))
                    {
                        Selection.activeGameObject = b.gameObject;
                        EditorGUIUtility.PingObject(b.gameObject);
                    }
                }
            }
        }

        private bool MatchesFilter(string? value) =>
            string.IsNullOrWhiteSpace(_searchFilter) ||
            (!string.IsNullOrEmpty(value) && value!.IndexOf(_searchFilter.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);

        private static void EnsureStyles()
        {
            if (_okBadgeStyle == null)
            {
                _okBadgeStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    normal = { textColor = new Color(0.42f, 0.85f, 0.52f, 1f) },
                };
            }
            if (_errBadgeStyle == null)
            {
                _errBadgeStyle = new GUIStyle(EditorStyles.miniBoldLabel)
                {
                    normal = { textColor = new Color(0.95f, 0.38f, 0.38f, 1f) },
                };
            }
            if (_mutedStyle == null)
            {
                _mutedStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    normal = { textColor = new Color(0.62f, 0.62f, 0.62f, 1f) },
                };
            }
        }
    }
}
