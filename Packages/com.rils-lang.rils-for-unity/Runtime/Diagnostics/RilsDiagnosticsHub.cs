#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using RilsForUnity;
using Unity.Profiling;
using UnityEngine;

namespace Rils.Unity
{
    public enum RilsEventTraceMode
    {
        Broadcast = 0,
        Send = 1,
        BroadcastTyped = 2,
        SendTyped = 3,
    }

    /// One resolved source frame in a Rils runtime stack trace.
    /// Serializable snapshot shape shared between local Play Mode and future remote Dev Build diagnostics.
    [Serializable]
    public readonly struct RilsResolvedStackFrame
    {
        public readonly string Function;
        public readonly string SourcePath;
        public readonly int Line;
        public readonly int Column;

        public RilsResolvedStackFrame(string function, string sourcePath, int line, int column)
        {
            Function = function ?? string.Empty;
            SourcePath = sourcePath ?? string.Empty;
            Line = line;
            Column = column;
        }

        public bool HasLocation => !string.IsNullOrEmpty(SourcePath) && Line > 0;
    }

    /// Snapshot of one Rils runtime error including its full resolved Rils call stack.
    public sealed class RilsRuntimeErrorRecord
    {
        public readonly int FrameCount;
        public readonly float TimestampSeconds;
        public readonly string BehaviourName;
        public readonly string EntryId;
        public readonly string Hook;
        public readonly string Message;
        public readonly string SourcePath;
        public readonly int Line;
        public readonly RilsResolvedStackFrame[] Frames;

        public RilsRuntimeErrorRecord(
            int frameCount,
            float timestampSeconds,
            string behaviourName,
            string entryId,
            string hook,
            string message,
            string sourcePath,
            int line,
            RilsResolvedStackFrame[] frames)
        {
            FrameCount = frameCount;
            TimestampSeconds = timestampSeconds;
            BehaviourName = behaviourName ?? string.Empty;
            EntryId = entryId ?? string.Empty;
            Hook = hook ?? string.Empty;
            Message = message ?? string.Empty;
            SourcePath = sourcePath ?? string.Empty;
            Line = line;
            Frames = frames ?? Array.Empty<RilsResolvedStackFrame>();
        }
    }

    /// Per-frame aggregated Rils execution timing sample (stored in a fixed-size ring buffer).
    public struct RilsFrameTimingSample
    {
        public int FrameCount;
        public double UpdateMs;
        public double FixedUpdateMs;
        public double LateUpdateMs;
        public double EventMs;
        public int ActiveBehaviourCount;
        public int LiveHandleCount;

        public double TotalMs => UpdateMs + FixedUpdateMs + LateUpdateMs + EventMs;
    }

    /// Per-entry (`RilsBehaviour` type) cumulative and peak timing statistics.
    public sealed class RilsEntryTimingStat
    {
        public string EntryId = string.Empty;
        public string CrateName = string.Empty;
        public int ActiveInstances;
        public long UpdateCalls;
        public double UpdateTotalMs;
        public double UpdatePeakMs;
        public long FixedUpdateCalls;
        public double FixedUpdateTotalMs;
        public double FixedUpdatePeakMs;
        public long LateUpdateCalls;
        public double LateUpdateTotalMs;
        public double LateUpdatePeakMs;
        public long EventCalls;
        public double EventTotalMs;
        public double EventPeakMs;
        public long LifecycleCalls;
        public double LifecycleTotalMs;
        public double LastSampleMs;

        public double TotalMs =>
            UpdateTotalMs + FixedUpdateTotalMs + LateUpdateTotalMs + EventTotalMs + LifecycleTotalMs;

        public long TotalCalls =>
            UpdateCalls + FixedUpdateCalls + LateUpdateCalls + EventCalls + LifecycleCalls;

        public double PeakMs =>
            Math.Max(Math.Max(UpdatePeakMs, FixedUpdatePeakMs), Math.Max(LateUpdatePeakMs, EventPeakMs));

        public RilsEntryTimingStat Clone() => new RilsEntryTimingStat
        {
            EntryId = EntryId,
            CrateName = CrateName,
            ActiveInstances = ActiveInstances,
            UpdateCalls = UpdateCalls,
            UpdateTotalMs = UpdateTotalMs,
            UpdatePeakMs = UpdatePeakMs,
            FixedUpdateCalls = FixedUpdateCalls,
            FixedUpdateTotalMs = FixedUpdateTotalMs,
            FixedUpdatePeakMs = FixedUpdatePeakMs,
            LateUpdateCalls = LateUpdateCalls,
            LateUpdateTotalMs = LateUpdateTotalMs,
            LateUpdatePeakMs = LateUpdatePeakMs,
            EventCalls = EventCalls,
            EventTotalMs = EventTotalMs,
            EventPeakMs = EventPeakMs,
            LifecycleCalls = LifecycleCalls,
            LifecycleTotalMs = LifecycleTotalMs,
            LastSampleMs = LastSampleMs,
        };
    }

    /// One recorded Event Bus / GameObject Message Bus dispatch.
    public sealed class RilsEventTraceRecord
    {
        public readonly long Sequence;
        public readonly int FrameCount;
        public readonly float TimestampSeconds;
        public readonly RilsEventTraceMode Mode;
        public readonly bool IsDeferred;
        public readonly string EventName;
        public readonly string TargetName;
        public readonly string SenderName;
        public readonly string PayloadSummary;
        public readonly int ReceiverCount;
        public readonly double ElapsedMs;

        public RilsEventTraceRecord(
            long sequence,
            int frameCount,
            float timestampSeconds,
            RilsEventTraceMode mode,
            bool isDeferred,
            string eventName,
            string targetName,
            string senderName,
            string payloadSummary,
            int receiverCount,
            double elapsedMs)
        {
            Sequence = sequence;
            FrameCount = frameCount;
            TimestampSeconds = timestampSeconds;
            Mode = mode;
            IsDeferred = isDeferred;
            EventName = eventName ?? string.Empty;
            TargetName = targetName ?? string.Empty;
            SenderName = senderName ?? string.Empty;
            PayloadSummary = payloadSummary ?? string.Empty;
            ReceiverCount = receiverCount;
            ElapsedMs = elapsedMs;
        }
    }

    /// Snapshot of one active event topic subscription (named or typed `OnEvent<E>`).
    public sealed class RilsEventSubscriptionInfo
    {
        public readonly string EventName;
        public readonly bool IsTyped;
        public readonly int RilsSubscriberCount;
        public readonly int ManagedSubscriberCount;
        public readonly string[] SubscriberLabels;

        public RilsEventSubscriptionInfo(
            string eventName,
            bool isTyped,
            int rilsSubscriberCount,
            int managedSubscriberCount,
            string[] subscriberLabels)
        {
            EventName = eventName ?? string.Empty;
            IsTyped = isTyped;
            RilsSubscriberCount = rilsSubscriberCount;
            ManagedSubscriberCount = managedSubscriberCount;
            SubscriberLabels = subscriberLabels ?? Array.Empty<string>();
        }
    }

    public readonly struct RilsHandleTypeStat
    {
        public readonly string TypeName;
        public readonly int AliveCount;
        public readonly int DestroyedCount;

        public RilsHandleTypeStat(string typeName, int aliveCount, int destroyedCount)
        {
            TypeName = typeName ?? string.Empty;
            AliveCount = aliveCount;
            DestroyedCount = destroyedCount;
        }
    }

    public sealed class RilsHandleTableSnapshot
    {
        public static readonly RilsHandleTableSnapshot Empty =
            new RilsHandleTableSnapshot(0, 0, 0, Array.Empty<RilsHandleTypeStat>());

        public readonly int TotalSlots;
        public readonly int AliveCount;
        public readonly int DestroyedCount;
        public readonly RilsHandleTypeStat[] ByType;

        public RilsHandleTableSnapshot(
            int totalSlots,
            int aliveCount,
            int destroyedCount,
            RilsHandleTypeStat[] byType)
        {
            TotalSlots = totalSlots;
            AliveCount = aliveCount;
            DestroyedCount = destroyedCount;
            ByType = byType ?? Array.Empty<RilsHandleTypeStat>();
        }
    }

    /// Immutable point-in-time diagnostics snapshot rendered by Editor Dashboard
    /// (and transportable over TCP / PlayerConnection from remote Development Builds).
    public sealed class RilsDiagnosticsSnapshot
    {
        public string TargetLabel = "Local Play Mode";
        public bool IsPlaying;
        public bool DeepProfilingEnabled;
        public bool EventTracingEnabled;
        public int ActiveBehaviourCount;
        public int LoadedCrateCount;
        public int LoadedProgramCount;
        public double LastUpdateMs;
        public double LastFixedUpdateMs;
        public double LastLateUpdateMs;
        public double LastEventFlushMs;
        public int PendingDeferredEvents;
        public RilsFrameTimingSample[] FrameHistory = Array.Empty<RilsFrameTimingSample>();
        public RilsEntryTimingStat[] EntryStats = Array.Empty<RilsEntryTimingStat>();
        public RilsEventTraceRecord[] EventTrace = Array.Empty<RilsEventTraceRecord>();
        public RilsEventSubscriptionInfo[] EventSubscriptions = Array.Empty<RilsEventSubscriptionInfo>();
        public RilsHandleTableSnapshot HandleTable = RilsHandleTableSnapshot.Empty;
        public RilsRuntimeErrorRecord[] RecentErrors = Array.Empty<RilsRuntimeErrorRecord>();
    }

    /// Diagnostics data source boundary for Dashboard and tools.
    /// Local Play Mode uses `RilsLocalDiagnosticsSource`; future remote Development Build
    /// debugging (TCP / PlayerConnection / DAP) implements this same interface.
    public interface IRilsDiagnosticsSource
    {
        bool IsConnected { get; }
        string TargetLabel { get; }
        bool DeepProfilingEnabled { get; set; }
        bool EventTracingEnabled { get; set; }
        void ResetStats();
        void ClearEventTrace();
        void ClearErrorHistory();
        void PruneDestroyedHandles();
        RilsDiagnosticsSnapshot CaptureSnapshot();
    }

    /// Central runtime telemetry, ProfilerMarker registry, Event Bus ring buffer, and error history.
    /// Active in Editor and Development Builds; release player builds skip all overhead.
    public static class RilsDiagnosticsHub
    {
        public const int FrameHistoryCapacity = 90;
        public const int EventTraceCapacity = 256;
        public const int ErrorHistoryCapacity = 64;

        internal static readonly ProfilerMarker UpdateBatchMarker = new ProfilerMarker("Rils.Update");
        internal static readonly ProfilerMarker FixedUpdateBatchMarker = new ProfilerMarker("Rils.FixedUpdate");
        internal static readonly ProfilerMarker LateUpdateBatchMarker = new ProfilerMarker("Rils.LateUpdate");
        internal static readonly ProfilerMarker EventFlushMarker = new ProfilerMarker("Rils.EventBus.FlushDeferred");
        internal static readonly ProfilerMarker EventDispatchMarker = new ProfilerMarker("Rils.EventBus.Dispatch");

        private static readonly Dictionary<string, ProfilerMarker> s_entryMarkers =
            new Dictionary<string, ProfilerMarker>(StringComparer.Ordinal);

        private static readonly Dictionary<string, RilsEntryTimingStat> s_entryStats =
            new Dictionary<string, RilsEntryTimingStat>(StringComparer.Ordinal);

        private static readonly RilsFrameTimingSample[] s_frameRing =
            new RilsFrameTimingSample[FrameHistoryCapacity];
        private static int s_frameWriteIndex;
        private static int s_frameCountStored;
        private static int s_currentSampleFrame = -1;
        private static int s_currentSampleSlot = -1;

        private static readonly RilsEventTraceRecord[] s_eventRing =
            new RilsEventTraceRecord[EventTraceCapacity];
        private static int s_eventWriteIndex;
        private static int s_eventCountStored;
        private static long s_eventSequence;

        private static readonly List<RilsRuntimeErrorRecord> s_recentErrors =
            new List<RilsRuntimeErrorRecord>(ErrorHistoryCapacity);

        private static readonly Dictionary<string, (int Alive, int Destroyed)> s_handleScratch =
            new Dictionary<string, (int Alive, int Destroyed)>(StringComparer.Ordinal);

        private static readonly List<RilsEventSubscriptionInfo> s_subScratch =
            new List<RilsEventSubscriptionInfo>(32);

        private static readonly RilsLocalDiagnosticsSource s_localSource =
            new RilsLocalDiagnosticsSource();

        private static IRilsDiagnosticsSource s_activeSource = s_localSource;

        private static bool s_deepProfilingEnabled;
        private static bool s_eventTracingEnabled =
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            true;
#else
            false;
#endif
        private static bool s_eventTracePaused;

        public static double LastEventFlushMs { get; private set; }

        /// Active diagnostics source consumed by Editor Dashboard (defaults to local Play Mode).
        public static IRilsDiagnosticsSource ActiveSource
        {
            get => s_activeSource;
            set => s_activeSource = value ?? s_localSource;
        }

        public static IRilsDiagnosticsSource LocalSource => s_localSource;

        /// When enabled, `TickPhaseBatch` times each individual `RilsBehaviour` invocation and emits
        /// per-EntryId `ProfilerMarker` scopes instead of running one opaque native batch call.
        public static bool DeepProfilingEnabled
        {
            get => s_deepProfilingEnabled;
            set => s_deepProfilingEnabled = value;
        }

        /// Controls whether `RilsEventBus` records dispatched events into the diagnostics ring buffer.
        public static bool EventTracingEnabled
        {
            get => s_eventTracingEnabled;
            set => s_eventTracingEnabled = value;
        }

        public static bool EventTracePaused
        {
            get => s_eventTracePaused;
            set => s_eventTracePaused = value;
        }

        internal static bool ShouldRecordEvents =>
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            s_eventTracingEnabled && !s_eventTracePaused;
#else
            false;
#endif

        internal static ProfilerMarker GetOrCreateEntryMarker(string entryId, string hookName)
        {
            string key = string.IsNullOrEmpty(entryId)
                ? "Rils." + hookName
                : "Rils." + entryId + "." + hookName;
            if (!s_entryMarkers.TryGetValue(key, out ProfilerMarker marker))
            {
                marker = new ProfilerMarker(key);
                s_entryMarkers[key] = marker;
            }
            return marker;
        }

        internal static void RecordFramePhase(
            int tickPhase,
            double elapsedMs,
            int activeBehaviours,
            int liveHandles)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            int frame = Time.frameCount;
            int slot = EnsureFrameSlot(frame, activeBehaviours, liveHandles);
            switch (tickPhase)
            {
                case 0: s_frameRing[slot].UpdateMs += elapsedMs; break;
                case 1: s_frameRing[slot].FixedUpdateMs += elapsedMs; break;
                case 2: s_frameRing[slot].LateUpdateMs += elapsedMs; break;
            }
            s_frameRing[slot].ActiveBehaviourCount = activeBehaviours;
            s_frameRing[slot].LiveHandleCount = liveHandles;
#endif
        }

        internal static void RecordEventFlush(double elapsedMs)
        {
            LastEventFlushMs = elapsedMs;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            int frame = Time.frameCount;
            RilsUnityRuntime? rt = RilsUnityRuntime.Current;
            int slot = EnsureFrameSlot(
                frame,
                rt?.ActiveBehaviourCount ?? 0,
                rt?.Handles.Count ?? 0);
            s_frameRing[slot].EventMs += elapsedMs;
#endif
        }

        internal static void RecordEntryTiming(
            RilsBehaviour? behaviour,
            string hookCategory,
            double elapsedMs)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (behaviour == null || behaviour.Entry == null) return;
            string entryId = behaviour.Entry.EntryId;
            if (string.IsNullOrEmpty(entryId)) return;
            if (!s_entryStats.TryGetValue(entryId, out RilsEntryTimingStat? stat))
            {
                stat = new RilsEntryTimingStat
                {
                    EntryId = entryId,
                    CrateName = behaviour.Entry.IsProjectBacked && behaviour.Entry.Project != null
                        ? behaviour.Entry.Project.ProjectName
                        : "(standalone)",
                };
                s_entryStats[entryId] = stat;
            }
            stat.LastSampleMs = elapsedMs;
            switch (hookCategory)
            {
                case "update":
                    stat.UpdateCalls++;
                    stat.UpdateTotalMs += elapsedMs;
                    if (elapsedMs > stat.UpdatePeakMs) stat.UpdatePeakMs = elapsedMs;
                    break;
                case "fixed_update":
                    stat.FixedUpdateCalls++;
                    stat.FixedUpdateTotalMs += elapsedMs;
                    if (elapsedMs > stat.FixedUpdatePeakMs) stat.FixedUpdatePeakMs = elapsedMs;
                    break;
                case "late_update":
                    stat.LateUpdateCalls++;
                    stat.LateUpdateTotalMs += elapsedMs;
                    if (elapsedMs > stat.LateUpdatePeakMs) stat.LateUpdatePeakMs = elapsedMs;
                    break;
                case "event":
                    stat.EventCalls++;
                    stat.EventTotalMs += elapsedMs;
                    if (elapsedMs > stat.EventPeakMs) stat.EventPeakMs = elapsedMs;
                    break;
                default:
                    stat.LifecycleCalls++;
                    stat.LifecycleTotalMs += elapsedMs;
                    break;
            }
#endif
        }

        internal static void RecordEventTrace(
            RilsEventTraceMode mode,
            bool isDeferred,
            string eventName,
            string targetName,
            string senderName,
            string payloadSummary,
            int receiverCount,
            double elapsedMs)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (!ShouldRecordEvents) return;
            long seq = ++s_eventSequence;
            var record = new RilsEventTraceRecord(
                seq,
                Time.frameCount,
                Time.realtimeSinceStartup,
                mode,
                isDeferred,
                eventName,
                targetName,
                senderName,
                payloadSummary,
                receiverCount,
                elapsedMs);
            s_eventRing[s_eventWriteIndex] = record;
            s_eventWriteIndex = (s_eventWriteIndex + 1) % EventTraceCapacity;
            if (s_eventCountStored < EventTraceCapacity) s_eventCountStored++;
#endif
        }

        internal static void RecordRuntimeError(
            RilsBehaviour behaviour,
            string hook,
            string message,
            string? sourcePath,
            int line,
            RilsResolvedStackFrame[]? frames)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            string entryId = behaviour != null && behaviour.Entry != null
                ? behaviour.Entry.EntryId
                : string.Empty;
            string behaviourName = behaviour != null ? behaviour.name : "<unknown>";
            var record = new RilsRuntimeErrorRecord(
                Time.frameCount,
                Time.realtimeSinceStartup,
                behaviourName,
                entryId,
                hook,
                message,
                sourcePath ?? string.Empty,
                line,
                frames ?? Array.Empty<RilsResolvedStackFrame>());
            if (s_recentErrors.Count >= ErrorHistoryCapacity)
            {
                s_recentErrors.RemoveAt(0);
            }
            s_recentErrors.Add(record);
#endif
        }

        public static void ResetTimingStats()
        {
            s_entryStats.Clear();
            Array.Clear(s_frameRing, 0, s_frameRing.Length);
            s_frameWriteIndex = 0;
            s_frameCountStored = 0;
            s_currentSampleFrame = -1;
            s_currentSampleSlot = -1;
            LastEventFlushMs = 0.0;
        }

        public static void ClearEventTrace()
        {
            Array.Clear(s_eventRing, 0, s_eventRing.Length);
            s_eventWriteIndex = 0;
            s_eventCountStored = 0;
        }

        public static void ClearErrorHistory()
        {
            s_recentErrors.Clear();
        }

        public static void ResetAll()
        {
            ResetTimingStats();
            ClearEventTrace();
            ClearErrorHistory();
        }

        public static RilsDiagnosticsSnapshot CaptureLocalSnapshot()
        {
            RilsUnityRuntime? rt = RilsUnityRuntime.Current;
            var snapshot = new RilsDiagnosticsSnapshot
            {
                TargetLabel = "Local Play Mode",
                IsPlaying = Application.isPlaying && rt != null,
                DeepProfilingEnabled = s_deepProfilingEnabled,
                EventTracingEnabled = s_eventTracingEnabled,
                ActiveBehaviourCount = rt?.ActiveBehaviourCount ?? 0,
                LoadedCrateCount = rt?.LoadedCrateCount ?? 0,
                LoadedProgramCount = rt?.LoadedProgramCount ?? 0,
                LastUpdateMs = rt?.LastUpdateMs ?? 0.0,
                LastFixedUpdateMs = rt?.LastFixedUpdateMs ?? 0.0,
                LastLateUpdateMs = rt?.LastLateUpdateMs ?? 0.0,
                LastEventFlushMs = LastEventFlushMs,
                PendingDeferredEvents = rt?.EventBus.PendingDeferredCount ?? 0,
            };

            // 1. Frame history ordered oldest -> newest
            if (s_frameCountStored > 0)
            {
                var frames = new RilsFrameTimingSample[s_frameCountStored];
                int start = s_frameCountStored < FrameHistoryCapacity ? 0 : s_frameWriteIndex;
                for (int i = 0; i < s_frameCountStored; i++)
                {
                    frames[i] = s_frameRing[(start + i) % FrameHistoryCapacity];
                }
                snapshot.FrameHistory = frames;
            }

            // 2. Per-entry timing stats merged with live active instance counts
            var activeInstanceCounts = new Dictionary<string, (int Count, string Crate)>(StringComparer.Ordinal);
            if (rt != null)
            {
                foreach (RilsBehaviour b in rt.ActiveBehaviours)
                {
                    if (b == null || b.Entry == null) continue;
                    string id = b.Entry.EntryId;
                    string crate = b.Entry.IsProjectBacked && b.Entry.Project != null
                        ? b.Entry.Project.ProjectName
                        : "(standalone)";
                    if (activeInstanceCounts.TryGetValue(id, out (int Count, string Crate) existing))
                    {
                        activeInstanceCounts[id] = (existing.Count + 1, existing.Crate);
                    }
                    else
                    {
                        activeInstanceCounts[id] = (1, crate);
                    }
                }
            }

            var entryList = new List<RilsEntryTimingStat>(Math.Max(s_entryStats.Count, activeInstanceCounts.Count));
            foreach (KeyValuePair<string, RilsEntryTimingStat> pair in s_entryStats)
            {
                RilsEntryTimingStat copy = pair.Value.Clone();
                copy.ActiveInstances = activeInstanceCounts.TryGetValue(pair.Key, out var info) ? info.Count : 0;
                entryList.Add(copy);
            }
            foreach (KeyValuePair<string, (int Count, string Crate)> pair in activeInstanceCounts)
            {
                if (s_entryStats.ContainsKey(pair.Key)) continue;
                entryList.Add(new RilsEntryTimingStat
                {
                    EntryId = pair.Key,
                    CrateName = pair.Value.Crate,
                    ActiveInstances = pair.Value.Count,
                });
            }
            entryList.Sort((a, b) =>
            {
                int cmp = b.TotalMs.CompareTo(a.TotalMs);
                return cmp != 0 ? cmp : string.Compare(a.EntryId, b.EntryId, StringComparison.Ordinal);
            });
            snapshot.EntryStats = entryList.ToArray();

            // 3. Event trace ordered newest -> oldest for immediate inspection
            if (s_eventCountStored > 0)
            {
                var events = new RilsEventTraceRecord[s_eventCountStored];
                for (int i = 0; i < s_eventCountStored; i++)
                {
                    int idx = (s_eventWriteIndex - 1 - i + EventTraceCapacity) % EventTraceCapacity;
                    events[i] = s_eventRing[idx];
                }
                snapshot.EventTrace = events;
            }

            // 4. Event subscriptions
            if (rt != null)
            {
                s_subScratch.Clear();
                rt.EventBus.CaptureSubscriptions(s_subScratch);
                snapshot.EventSubscriptions = s_subScratch.ToArray();
            }

            // 5. HandleTable breakdown
            if (rt != null)
            {
                s_handleScratch.Clear();
                rt.Handles.CaptureDiagnostics(
                    out int totalSlots,
                    out int aliveCount,
                    out int destroyedCount,
                    s_handleScratch);
                var byType = new List<RilsHandleTypeStat>(s_handleScratch.Count);
                foreach (KeyValuePair<string, (int Alive, int Destroyed)> pair in s_handleScratch)
                {
                    byType.Add(new RilsHandleTypeStat(pair.Key, pair.Value.Alive, pair.Value.Destroyed));
                }
                byType.Sort((a, b) =>
                {
                    int cmp = (b.AliveCount + b.DestroyedCount).CompareTo(a.AliveCount + a.DestroyedCount);
                    return cmp != 0 ? cmp : string.Compare(a.TypeName, b.TypeName, StringComparison.Ordinal);
                });
                snapshot.HandleTable = new RilsHandleTableSnapshot(
                    totalSlots,
                    aliveCount,
                    destroyedCount,
                    byType.ToArray());
            }

            // 6. Recent runtime errors (newest first)
            if (s_recentErrors.Count > 0)
            {
                var errors = new RilsRuntimeErrorRecord[s_recentErrors.Count];
                for (int i = 0; i < s_recentErrors.Count; i++)
                {
                    errors[i] = s_recentErrors[s_recentErrors.Count - 1 - i];
                }
                snapshot.RecentErrors = errors;
            }

            return snapshot;
        }

        private static int EnsureFrameSlot(int frame, int activeBehaviours, int liveHandles)
        {
            if (s_currentSampleFrame == frame && s_currentSampleSlot >= 0)
            {
                return s_currentSampleSlot;
            }
            int slot = s_frameWriteIndex;
            s_frameRing[slot] = new RilsFrameTimingSample
            {
                FrameCount = frame,
                ActiveBehaviourCount = activeBehaviours,
                LiveHandleCount = liveHandles,
            };
            s_frameWriteIndex = (s_frameWriteIndex + 1) % FrameHistoryCapacity;
            if (s_frameCountStored < FrameHistoryCapacity) s_frameCountStored++;
            s_currentSampleFrame = frame;
            s_currentSampleSlot = slot;
            return slot;
        }

        private sealed class RilsLocalDiagnosticsSource : IRilsDiagnosticsSource
        {
            public bool IsConnected => Application.isPlaying && RilsUnityRuntime.Current != null;
            public string TargetLabel => "Local Play Mode";

            public bool DeepProfilingEnabled
            {
                get => RilsDiagnosticsHub.DeepProfilingEnabled;
                set => RilsDiagnosticsHub.DeepProfilingEnabled = value;
            }

            public bool EventTracingEnabled
            {
                get => RilsDiagnosticsHub.EventTracingEnabled;
                set => RilsDiagnosticsHub.EventTracingEnabled = value;
            }

            public void ResetStats() => RilsDiagnosticsHub.ResetTimingStats();
            public void ClearEventTrace() => RilsDiagnosticsHub.ClearEventTrace();
            public void ClearErrorHistory() => RilsDiagnosticsHub.ClearErrorHistory();
            public void PruneDestroyedHandles() => RilsUnityRuntime.Current?.PruneDestroyedHandles();
            public RilsDiagnosticsSnapshot CaptureSnapshot() => RilsDiagnosticsHub.CaptureLocalSnapshot();
        }
    }
}
