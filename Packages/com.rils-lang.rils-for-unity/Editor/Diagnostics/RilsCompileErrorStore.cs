#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Rils.Unity.Editor
{
    [Serializable]
    internal sealed class RilsCompileErrorEntry
    {
        public string AssetPath = string.Empty;
        public string ArtifactKey = string.Empty;
        public string DisplayName = string.Empty;
        public string FormattedMessage = string.Empty;
        public string ShortMessage = string.Empty;
        public string SourcePath = string.Empty;
        public int Line;
        public int Column;

        internal bool ContentEquals(RilsCompileErrorEntry other) =>
            string.Equals(AssetPath, other.AssetPath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(ArtifactKey, other.ArtifactKey, StringComparison.OrdinalIgnoreCase)
            && string.Equals(FormattedMessage, other.FormattedMessage, StringComparison.Ordinal)
            && string.Equals(ShortMessage, other.ShortMessage, StringComparison.Ordinal)
            && string.Equals(SourcePath, other.SourcePath, StringComparison.OrdinalIgnoreCase)
            && Line == other.Line
            && Column == other.Column;

        internal RilsCrateBuildRecord ToBuildRecord() =>
            new RilsCrateBuildRecord(
                ArtifactKey,
                succeeded: false,
                bytecodeLength: 0,
                elapsedMilliseconds: 0,
                cacheHit: false,
                diskWritten: false,
                errorMessage: ShortMessage,
                errorSourcePath: SourcePath,
                errorLine: Line,
                errorColumn: Column);
    }

    /// Persists active Rils compile errors per crate/script under `Library/RilsBuild/compile-errors.json`
    /// and keeps them sticky in the Unity Console across `Clear` clicks and Domain Reloads
    /// (mirroring native C# compiler errors) until fixed and recompiled.
    [InitializeOnLoad]
    internal static class RilsCompileErrorStore
    {
        private const string StoreFileName = "compile-errors.json";
        private const double ConsolePollIntervalSeconds = 0.15;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        [Serializable]
        private sealed class StoreDocument
        {
            public List<RilsCompileErrorEntry> Entries = new List<RilsCompileErrorEntry>();
        }

        private static bool _loaded;
        private static readonly Dictionary<string, RilsCompileErrorEntry> ErrorsByAssetPath =
            new Dictionary<string, RilsCompileErrorEntry>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, RilsCompileErrorEntry> ErrorsByArtifactKey =
            new Dictionary<string, RilsCompileErrorEntry>(StringComparer.OrdinalIgnoreCase);

        // UnityEditor.LogEntries reflection bridge for detecting Console `Clear` clicks.
        private static readonly MethodInfo? LogEntriesGetCount;
        private static readonly MethodInfo? LogEntriesStartGetting;
        private static readonly MethodInfo? LogEntriesGetEntryInternal;
        private static readonly MethodInfo? LogEntriesEndGetting;
        private static readonly object? ReusableLogEntry;
        private static readonly FieldInfo? LogEntryMessageField;

        private static int _lastConsoleCount = -1;
        private static double _lastPollTime;
        private static bool _pendingEnsureInConsole;

        internal static event Action? ErrorsChanged;

        static RilsCompileErrorStore()
        {
            try
            {
                Assembly editorAssembly = typeof(UnityEditor.Editor).Assembly;
                Type? logEntriesType = editorAssembly.GetType("UnityEditor.LogEntries");
                Type? logEntryType = editorAssembly.GetType("UnityEditor.LogEntry");
                if (logEntriesType != null)
                {
                    const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                    LogEntriesGetCount = logEntriesType.GetMethod("GetCount", flags, null, Type.EmptyTypes, null);
                    LogEntriesStartGetting = logEntriesType.GetMethod("StartGettingEntries", flags, null, Type.EmptyTypes, null);
                    LogEntriesEndGetting = logEntriesType.GetMethod("EndGettingEntries", flags, null, Type.EmptyTypes, null);
                    if (logEntryType != null)
                    {
                        LogEntriesGetEntryInternal = logEntriesType.GetMethod(
                            "GetEntryInternal",
                            flags,
                            null,
                            new[] { typeof(int), logEntryType },
                            null);
                        LogEntryMessageField = logEntryType.GetField("message", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (LogEntriesGetEntryInternal != null && LogEntryMessageField != null)
                        {
                            ReusableLogEntry = Activator.CreateInstance(logEntryType);
                        }
                    }
                }
            }
            catch
            {
                // Gracefully degrade if Unity internals change in a future version.
            }

            if (!Application.isBatchMode)
            {
                EditorApplication.update -= OnEditorUpdate;
                EditorApplication.update += OnEditorUpdate;
                EditorApplication.delayCall += () =>
                {
                    if (HasErrors)
                    {
                        _pendingEnsureInConsole = true;
                        EnsureActiveErrorsPresentInConsole();
                    }
                };
            }
        }

        internal static string StoreFullPath =>
            Path.Combine(RilsCrateBuildPipeline.EditorBuildOutputRoot, StoreFileName);

        internal static int ErrorCount
        {
            get
            {
                EnsureLoaded();
                return ErrorsByAssetPath.Count;
            }
        }

        internal static bool HasErrors => ErrorCount > 0;

        internal static bool TryGetError(string importerAssetPath, out RilsCompileErrorEntry entry)
        {
            EnsureLoaded();
            string normalized = NormalizeAssetPath(importerAssetPath);
            return ErrorsByAssetPath.TryGetValue(normalized, out entry!);
        }

        internal static bool TryGetErrorByArtifactKey(string artifactKey, out RilsCompileErrorEntry entry)
        {
            EnsureLoaded();
            if (string.IsNullOrWhiteSpace(artifactKey))
            {
                entry = null!;
                return false;
            }
            return ErrorsByArtifactKey.TryGetValue(artifactKey, out entry!);
        }

        internal static IReadOnlyList<RilsCompileErrorEntry> GetAllErrors()
        {
            EnsureLoaded();
            if (ErrorsByAssetPath.Count == 0) return Array.Empty<RilsCompileErrorEntry>();
            return ErrorsByAssetPath.Values
                .OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.AssetPath, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// Records a compile error for `importerAssetPath`. Returns `true` if the stored error
        /// state changed (new error or different error message/location).
        internal static bool RecordFailure(
            string importerAssetPath,
            string artifactKey,
            string displayName,
            string formattedMessage,
            string shortMessage,
            string sourcePath,
            int line,
            int column)
        {
            EnsureLoaded();
            string normalized = NormalizeAssetPath(importerAssetPath);
            if (string.IsNullOrEmpty(normalized)) return false;

            var next = new RilsCompileErrorEntry
            {
                AssetPath = normalized,
                ArtifactKey = artifactKey ?? string.Empty,
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? Path.GetFileNameWithoutExtension(normalized) : displayName,
                FormattedMessage = formattedMessage ?? string.Empty,
                ShortMessage = shortMessage ?? string.Empty,
                SourcePath = sourcePath ?? string.Empty,
                Line = line,
                Column = column,
            };

            if (ErrorsByAssetPath.TryGetValue(normalized, out RilsCompileErrorEntry? existing)
                && existing.ContentEquals(next))
            {
                // Still ensure it is visible in Console in case Console was cleared just before rebuild.
                if (!Application.isBatchMode)
                {
                    EnsureActiveErrorsPresentInConsole();
                }
                return false;
            }

            if (existing != null && !string.IsNullOrEmpty(existing.ArtifactKey))
            {
                ErrorsByArtifactKey.Remove(existing.ArtifactKey);
            }

            ErrorsByAssetPath[normalized] = next;
            if (!string.IsNullOrEmpty(next.ArtifactKey))
            {
                ErrorsByArtifactKey[next.ArtifactKey] = next;
            }

            SaveToDisk();
            EmitErrorToConsole(next);
            UpdateObservedConsoleCount();
            ErrorsChanged?.Invoke();
            return true;
        }

        /// Clears any stored compile error for `importerAssetPath`.
        internal static bool ClearSuccess(string importerAssetPath)
        {
            EnsureLoaded();
            string normalized = NormalizeAssetPath(importerAssetPath);
            if (string.IsNullOrEmpty(normalized)) return false;
            if (!ErrorsByAssetPath.TryGetValue(normalized, out RilsCompileErrorEntry? existing))
            {
                return false;
            }

            ErrorsByAssetPath.Remove(normalized);
            if (!string.IsNullOrEmpty(existing.ArtifactKey))
            {
                ErrorsByArtifactKey.Remove(existing.ArtifactKey);
            }

            SaveToDisk();
            ErrorsChanged?.Invoke();
            return true;
        }

        /// Removes entries whose `rils.toml` or standalone `.rils` asset no longer exists on disk.
        internal static bool PruneMissingAssets()
        {
            EnsureLoaded();
            if (ErrorsByAssetPath.Count == 0) return false;

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            List<string>? toRemove = null;
            foreach (KeyValuePair<string, RilsCompileErrorEntry> pair in ErrorsByAssetPath)
            {
                string fullPath = Path.GetFullPath(Path.Combine(projectRoot, pair.Key));
                if (!File.Exists(fullPath))
                {
                    toRemove ??= new List<string>();
                    toRemove.Add(pair.Key);
                }
            }
            if (toRemove == null) return false;

            foreach (string key in toRemove)
            {
                if (ErrorsByAssetPath.TryGetValue(key, out RilsCompileErrorEntry? entry)
                    && !string.IsNullOrEmpty(entry.ArtifactKey))
                {
                    ErrorsByArtifactKey.Remove(entry.ArtifactKey);
                }
                ErrorsByAssetPath.Remove(key);
            }
            SaveToDisk();
            ErrorsChanged?.Invoke();
            return true;
        }

        /// Clears all persisted errors.
        internal static void ClearAll()
        {
            EnsureLoaded();
            if (ErrorsByAssetPath.Count == 0)
            {
                DeleteStoreFileIfPresent();
                return;
            }

            ErrorsByAssetPath.Clear();
            ErrorsByArtifactKey.Clear();
            DeleteStoreFileIfPresent();
            ErrorsChanged?.Invoke();
        }

        /// Ensures every active Rils compile error is currently visible in the Unity Console
        /// (re-emitting only those missing after a Console `Clear` click).
        internal static int EnsureActiveErrorsPresentInConsole()
        {
            EnsureLoaded();
            _pendingEnsureInConsole = false;
            if (ErrorsByAssetPath.Count == 0)
            {
                UpdateObservedConsoleCount();
                return 0;
            }

            HashSet<string>? presentMessages = SnapshotConsoleMessages();
            int emitted = 0;
            foreach (RilsCompileErrorEntry entry in ErrorsByAssetPath.Values)
            {
                if (string.IsNullOrWhiteSpace(entry.FormattedMessage)) continue;
                if (presentMessages != null && ConsoleContainsMessage(presentMessages, entry.FormattedMessage))
                {
                    continue;
                }
                EmitErrorToConsole(entry);
                emitted++;
            }
            UpdateObservedConsoleCount();
            return emitted;
        }

        internal static void ResetInMemoryForTests()
        {
            _loaded = false;
            ErrorsByAssetPath.Clear();
            ErrorsByArtifactKey.Clear();
            _lastConsoleCount = -1;
            _pendingEnsureInConsole = false;
        }

        private static void OnEditorUpdate()
        {
            double now = EditorApplication.timeSinceStartup;
            if (!_pendingEnsureInConsole && now - _lastPollTime < ConsolePollIntervalSeconds)
            {
                return;
            }
            _lastPollTime = now;

            if (!HasErrors)
            {
                _lastConsoleCount = TryGetConsoleEntryCount();
                return;
            }

            int currentCount = TryGetConsoleEntryCount();
            if (currentCount < 0) return;

            // Detect Console `Clear` (entry count dropped or empty) or post-Domain-Reload sync.
            if (_pendingEnsureInConsole
                || currentCount == 0
                || (_lastConsoleCount >= 0 && currentCount < _lastConsoleCount))
            {
                EnsureActiveErrorsPresentInConsole();
            }
            else
            {
                _lastConsoleCount = currentCount;
            }
        }

        private static void EmitErrorToConsole(RilsCompileErrorEntry entry)
        {
            UnityEngine.Object? context = null;
            if (!string.IsNullOrEmpty(entry.SourcePath) && entry.SourcePath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                context = AssetDatabase.LoadMainAssetAtPath(entry.SourcePath);
            }
            if (context == null && !string.IsNullOrEmpty(entry.AssetPath))
            {
                context = AssetDatabase.LoadMainAssetAtPath(entry.AssetPath);
            }
            Debug.LogError(entry.FormattedMessage, context);
        }

        private static int TryGetConsoleEntryCount()
        {
            if (LogEntriesGetCount == null) return -1;
            try
            {
                return (int)LogEntriesGetCount.Invoke(null, null);
            }
            catch
            {
                return -1;
            }
        }

        private static void UpdateObservedConsoleCount()
        {
            int count = TryGetConsoleEntryCount();
            if (count >= 0) _lastConsoleCount = count;
        }

        private static HashSet<string>? SnapshotConsoleMessages()
        {
            if (LogEntriesStartGetting == null
                || LogEntriesGetEntryInternal == null
                || LogEntriesEndGetting == null
                || ReusableLogEntry == null
                || LogEntryMessageField == null)
            {
                return null;
            }

            try
            {
                int count = (int)LogEntriesStartGetting.Invoke(null, null);
                try
                {
                    var messages = new HashSet<string>(StringComparer.Ordinal);
                    object[] args = { 0, ReusableLogEntry };
                    for (int i = 0; i < count; i++)
                    {
                        args[0] = i;
                        if ((bool)LogEntriesGetEntryInternal.Invoke(null, args))
                        {
                            string? msg = LogEntryMessageField.GetValue(ReusableLogEntry) as string;
                            if (!string.IsNullOrEmpty(msg))
                            {
                                messages.Add(NormalizeLineEndings(msg!));
                            }
                        }
                    }
                    return messages;
                }
                finally
                {
                    LogEntriesEndGetting.Invoke(null, null);
                }
            }
            catch
            {
                return null;
            }
        }

        private static bool ConsoleContainsMessage(HashSet<string> presentMessages, string expectedFormatted)
        {
            string normalized = NormalizeLineEndings(expectedFormatted).Trim();
            if (presentMessages.Contains(normalized)) return true;
            foreach (string existing in presentMessages)
            {
                if (existing.StartsWith(normalized, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static string NormalizeLineEndings(string text) =>
            text.Replace("\r\n", "\n").Replace('\r', '\n');

        private static void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            ErrorsByAssetPath.Clear();
            ErrorsByArtifactKey.Clear();

            string path = StoreFullPath;
            if (!File.Exists(path)) return;

            try
            {
                string json = File.ReadAllText(path, Utf8);
                StoreDocument? doc = JsonUtility.FromJson<StoreDocument>(json);
                if (doc?.Entries == null) return;

                string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                foreach (RilsCompileErrorEntry entry in doc.Entries)
                {
                    if (entry == null || string.IsNullOrWhiteSpace(entry.AssetPath)) continue;
                    string normalized = NormalizeAssetPath(entry.AssetPath);
                    string fullPath = Path.GetFullPath(Path.Combine(projectRoot, normalized));
                    if (!File.Exists(fullPath)) continue;

                    entry.AssetPath = normalized;
                    ErrorsByAssetPath[normalized] = entry;
                    if (!string.IsNullOrEmpty(entry.ArtifactKey))
                    {
                        ErrorsByArtifactKey[entry.ArtifactKey] = entry;
                    }
                }
            }
            catch
            {
                // Ignore corrupt local cache file; next build will rewrite it cleanly.
            }
        }

        private static void SaveToDisk()
        {
            if (ErrorsByAssetPath.Count == 0)
            {
                DeleteStoreFileIfPresent();
                return;
            }

            try
            {
                string path = StoreFullPath;
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                var doc = new StoreDocument { Entries = ErrorsByAssetPath.Values.ToList() };
                File.WriteAllText(path, JsonUtility.ToJson(doc, prettyPrint: true), Utf8);
            }
            catch
            {
                // Ignore transient disk write failures in Library/.
            }
        }

        private static void DeleteStoreFileIfPresent()
        {
            try
            {
                string path = StoreFullPath;
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // Ignore.
            }
        }

        private static string NormalizeAssetPath(string? assetPath) =>
            string.IsNullOrWhiteSpace(assetPath) ? string.Empty : assetPath!.Replace('\\', '/').Trim();
    }
}
