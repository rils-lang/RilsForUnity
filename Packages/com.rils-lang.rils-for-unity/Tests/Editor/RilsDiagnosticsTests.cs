#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using Rils.CSharp;
using Rils.Unity;
using Rils.Unity.Editor;
using RilsForUnity;
using UnityEditor;
using UnityEngine;

namespace RilsForUnity.Tests
{
    public sealed class RilsDiagnosticsTests
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private string _tempRootAssetDir = string.Empty;

        [SetUp]
        public void SetUp()
        {
            RilsUnityRuntime.Shutdown();
            RilsDiagnosticsHub.ResetAll();
            RilsDiagnosticsHub.DeepProfilingEnabled = false;
            RilsDiagnosticsHub.EventTracingEnabled = true;
            RilsDiagnosticsHub.EventTracePaused = false;
            string unique = $"_TmpRilsDiag_{Guid.NewGuid():N}";
            _tempRootAssetDir = $"Assets/{unique}";
            AssetDatabase.CreateFolder("Assets", unique);
        }

        [TearDown]
        public void TearDown()
        {
            RilsDiagnosticsHub.DeepProfilingEnabled = false;
            RilsDiagnosticsHub.EventTracePaused = false;
            RilsDiagnosticsHub.ResetAll();
            RilsUnityRuntime.Shutdown();
            if (!string.IsNullOrEmpty(_tempRootAssetDir) && AssetDatabase.IsValidFolder(_tempRootAssetDir))
            {
                AssetDatabase.DeleteAsset(_tempRootAssetDir);
                AssetDatabase.Refresh();
            }
        }

        [Test]
        public void RuntimeError_CapturesFullMultiFrameRilsStackTrace()
        {
            string source = @"
                fn inner_boom(d: i32, depth: i32) -> i32 {
                    if depth > 0 {
                        return inner_boom(d, depth - 1) + 1;
                    }
                    100 / d
                }

                fn middle_hop(d: i32, depth: i32) -> i32 {
                    if depth > 0 {
                        return middle_hop(d, depth - 1) + 1;
                    }
                    inner_boom(d, 0) + 1
                }

                pub fn outer_entry(d: i32) -> i32 {
                    middle_hop(d, 0) + 2
                }
            ";

            using var rt = new RilsRuntime();
            rt.AllowStandardLibrary();
            using RilsModule mod = rt.Compile(source, "stack_trace_test.rils");
            using RilsInstance inst = mod.CreateInstance();

            RilsException? caught = Assert.Throws<RilsException>(() =>
                inst.Call("outer_entry", new[] { RilsValue.From(0) }));

            Assert.That(caught, Is.Not.Null);
            Assert.That(caught!.Status, Is.EqualTo(RilsStatus.ExecutionError));
            StringAssert.Contains("division by zero", caught.Message);
            Assert.That(caught.StackTraceFrames.Count, Is.EqualTo(3),
                $"Expected 3 frames, got: {caught}");
            Assert.That(caught.StackTraceFrames[0].Function, Is.EqualTo("inner_boom"));
            Assert.That(caught.StackTraceFrames[1].Function, Is.EqualTo("middle_hop"));
            Assert.That(caught.StackTraceFrames[2].Function, Is.EqualTo("outer_entry"));
            Assert.That(caught.StackTraceFrames[0].SourceName, Is.EqualTo("stack_trace_test.rils"));
            Assert.That(caught.StackTraceFrames[0].SpanEnd, Is.GreaterThan(caught.StackTraceFrames[0].SpanStart));
        }

        [Test]
        public void DiagnosticsHub_RecordsDeepTiming_EventTrace_HandleBreakdown_AndPrivateFields()
        {
            string crateDir = $"{_tempRootAssetDir}/diag_crate";
            CreateCrate(
                crateDir,
                "diag_crate",
                @"
                use unity_engine::*;
                use rils_for_unity::events;

                pub struct PingEvent {
                    pub code: i32,
                    pub label: string,
                }

                #[unity(serializable)]
                #[derive(Default)]
                pub struct DiagActor {
                    pub visible_count: i32,
                    secret_accumulator: i32,
                    secret_tag: string,
                    secret_items: Vec<i32>,
                    last_named: i32,
                    last_typed: i32,
                }

                impl RilsBehaviour for DiagActor {
                    fn start(&mut self, host: GameObject) {
                        self.secret_accumulator = 77;
                        self.secret_tag = ""internal-ok"".to_string();
                        self.secret_items.push(10);
                        self.secret_items.push(20);
                        events::named::subscribe(host, ""ping_named"");
                        events::subscribe::<PingEvent>(host);
                    }

                    fn update(&mut self, host: GameObject, _dt: f32) {
                        self.visible_count += 1;
                        self.secret_accumulator += 1;
                        if self.visible_count == 1 {
                            events::named::emit_i32(""ping_named"", 99);
                            events::emit(PingEvent { code: 42, label: ""hello"".to_string() });
                        }
                    }
                }

                impl RilsEventReceiver for DiagActor {
                    fn on_event_i32(&mut self, _host: GameObject, _name: &str, value: i32) {
                        self.last_named = value;
                    }
                }

                impl OnEvent<PingEvent> for DiagActor {
                    fn on_event(&mut self, _host: GameObject, evt: &PingEvent) {
                        self.last_typed = evt.code;
                    }
                }
                ");

            string manifestAssetPath = $"{crateDir}/rils.toml";
            var project = AssetDatabase.LoadAssetAtPath<RilsProjectAsset>(manifestAssetPath);
            Assert.That(project, Is.Not.Null);
            RilsCrateBuildRecord build = RilsCrateBuildPipeline.BuildProjectCrate(
                project!,
                RilsBytecodePruneSetting.Library);
            Assert.That(build.Succeeded, Is.True, build.ErrorMessage);

            RilsEntryAsset? entry = AssetDatabase.LoadAllAssetsAtPath(manifestAssetPath)
                .OfType<RilsEntryAsset>()
                .FirstOrDefault(e => e.EntryId == "DiagActor");
            Assert.That(entry, Is.Not.Null);

            var go = new GameObject("DiagActorGO");
            var extraDeadGo = new GameObject("TempDestroyedGO");
            try
            {
                RilsDiagnosticsHub.DeepProfilingEnabled = true;
                RilsDiagnosticsHub.EventTracingEnabled = true;

                var behaviour = go.AddComponent<RilsBehaviour>();
                SetEntry(behaviour, entry!);
                InvokeHook(behaviour, "Awake");
                InvokeHook(behaviour, "OnEnable");
                InvokeHook(behaviour, "Start");

                RilsUnityRuntime rt = RilsUnityRuntime.GetOrCreate();
                // Acquire one extra handle and destroy it to verify HandleTable breakdown + Prune.
                rt.Handles.Acquire(extraDeadGo);
                UnityEngine.Object.DestroyImmediate(extraDeadGo);

                // Tick twice so events emit on tick 1 and flush cleanly.
                rt.TickUpdates(0.016f);
                rt.TickUpdates(0.016f);

                RilsDiagnosticsSnapshot snap = RilsDiagnosticsHub.ActiveSource.CaptureSnapshot();

                // 1. Frame history and Deep Per-Behaviour Timing
                Assert.That(snap.FrameHistory.Length, Is.GreaterThanOrEqualTo(1));
                RilsEntryTimingStat? actorStat = snap.EntryStats.FirstOrDefault(s => s.EntryId == "DiagActor");
                Assert.That(actorStat, Is.Not.Null, "Expected DiagActor in EntryStats.");
                Assert.That(actorStat!.UpdateCalls, Is.EqualTo(2));
                Assert.That(actorStat.EventCalls, Is.GreaterThanOrEqualTo(2));
                Assert.That(actorStat.ActiveInstances, Is.EqualTo(1));

                // 2. Event Subscriptions & Event Trace
                Assert.That(snap.EventSubscriptions.Any(s => !s.IsTyped && s.EventName == "ping_named" && s.RilsSubscriberCount == 1), Is.True);
                Assert.That(snap.EventSubscriptions.Any(s => s.IsTyped && s.EventName.EndsWith("PingEvent") && s.RilsSubscriberCount == 1), Is.True);

                RilsEventTraceRecord? namedTrace = snap.EventTrace.FirstOrDefault(e => e.EventName == "ping_named");
                Assert.That(namedTrace, Is.Not.Null, "Expected ping_named in EventTrace.");
                Assert.That(namedTrace!.Mode, Is.EqualTo(RilsEventTraceMode.Broadcast));
                Assert.That(namedTrace.PayloadSummary, Is.EqualTo("99"));
                Assert.That(namedTrace.ReceiverCount, Is.EqualTo(1));

                RilsEventTraceRecord? typedTrace = snap.EventTrace.FirstOrDefault(e => e.EventName.EndsWith("PingEvent"));
                Assert.That(typedTrace, Is.Not.Null, "Expected PingEvent in EventTrace.");
                Assert.That(typedTrace!.Mode, Is.EqualTo(RilsEventTraceMode.BroadcastTyped));
                StringAssert.Contains("code: 42", typedTrace.PayloadSummary);
                StringAssert.Contains("hello", typedTrace.PayloadSummary);
                Assert.That(typedTrace.ReceiverCount, Is.EqualTo(1));

                // 3. HandleTable breakdown + Prune
                Assert.That(snap.HandleTable.AliveCount, Is.GreaterThanOrEqualTo(1));
                Assert.That(snap.HandleTable.DestroyedCount, Is.EqualTo(1));
                Assert.That(snap.HandleTable.ByType.Any(t => t.TypeName == "GameObject" && t.AliveCount >= 1), Is.True);

                RilsDiagnosticsHub.ActiveSource.PruneDestroyedHandles();
                RilsDiagnosticsSnapshot afterPrune = RilsDiagnosticsHub.ActiveSource.CaptureSnapshot();
                Assert.That(afterPrune.HandleTable.DestroyedCount, Is.EqualTo(0));

                // 4. Full Runtime Debug State (private non-serialized fields readable!)
                Assert.That(behaviour.TryGetRuntimeTypeFieldsJson(out string fullJson), Is.True);
                RilsEventTypeSchema parsed = RilsEventTypeSchema.Parse(fullJson);
                Assert.That(parsed.RootStruct, Is.Not.Null);
                Assert.That(parsed.RootStruct!.TryGetField("secret_accumulator", out RilsEventTypeSchema.FieldInfo? accField), Is.True);
                Assert.That(parsed.RootStruct.TryGetField("secret_tag", out RilsEventTypeSchema.FieldInfo? tagField), Is.True);
                Assert.That(parsed.RootStruct.TryGetField("secret_items", out RilsEventTypeSchema.FieldInfo? itemsField), Is.True);
                Assert.That(parsed.RootStruct.TryGetField("last_typed", out RilsEventTypeSchema.FieldInfo? typedField), Is.True);

                RilsInstance inst = behaviour.Program!.Instance;
                ulong handle = behaviour.StateHandle;
                RilsValue accVal = inst.GetPathByHandle(handle, new[] { RilsPathSegment.Field((uint)accField!.Index) }, out _, out _, out _);
                RilsValue tagVal = inst.GetPathByHandle(handle, new[] { RilsPathSegment.Field((uint)tagField!.Index) }, out _, out _, out _);
                inst.GetPathByHandle(handle, new[] { RilsPathSegment.Field((uint)itemsField!.Index) }, out RilsFieldPathValueKind itemsKind, out _, out int itemsLen);
                RilsValue typedVal = inst.GetPathByHandle(handle, new[] { RilsPathSegment.Field((uint)typedField!.Index) }, out _, out _, out _);

                Assert.That(accVal.AsI32(), Is.EqualTo(79)); // 77 + 2 updates
                Assert.That(tagVal.AsString(), Is.EqualTo("internal-ok"));
                Assert.That(itemsKind, Is.EqualTo(RilsFieldPathValueKind.VecLen));
                Assert.That(itemsLen, Is.EqualTo(2));
                Assert.That(typedVal.AsI32(), Is.EqualTo(42));
            }
            finally
            {
                if (extraDeadGo != null) UnityEngine.Object.DestroyImmediate(extraDeadGo);
                if (go != null) UnityEngine.Object.DestroyImmediate(go);
            }
        }

        private static void CreateCrate(string assetDir, string crateName, string libSource)
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string fullDir = Path.Combine(projectRoot, assetDir.Replace('/', Path.DirectorySeparatorChar));
            string srcDir = Path.Combine(fullDir, "src");
            Directory.CreateDirectory(srcDir);

            string builtInDir = Path.GetFullPath(Path.Combine(
                projectRoot, "Packages/com.rils-lang.rils-for-unity/Runtime/Rils"));
            string relBuiltIn = Path.GetRelativePath(fullDir, builtInDir).Replace('\\', '/');

            string toml =
                "[project]\n" +
                $"name = \"{crateName}\"\n" +
                "src = [\"src\"]\n\n" +
                "[dependencies.rils_for_unity]\n" +
                $"path = \"{relBuiltIn}\"\n" +
                "prelude = true\n";
            File.WriteAllText(Path.Combine(fullDir, "rils.toml"), toml, Utf8NoBom);
            File.WriteAllText(Path.Combine(srcDir, "lib.rils"), libSource, Utf8NoBom);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        }

        private static void SetEntry(RilsBehaviour behaviour, RilsEntryAsset entry)
        {
            FieldInfo? field = typeof(RilsBehaviour).GetField("_entry", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            field!.SetValue(behaviour, entry);
        }

        private static void InvokeHook(RilsBehaviour behaviour, string methodName)
        {
            MethodInfo? method = typeof(RilsBehaviour).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, $"Missing lifecycle method '{methodName}'.");
            method!.Invoke(behaviour, null);
        }
    }
}
