#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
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
    public sealed class RilsScriptInteropTests
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private string _tempRootAssetDir = string.Empty;

        [SetUp]
        public void SetUp()
        {
            RilsUnityRuntime.Shutdown();
            string unique = $"_TmpRilsInterop_{Guid.NewGuid():N}";
            _tempRootAssetDir = $"Assets/{unique}";
            AssetDatabase.CreateFolder("Assets", unique);
        }

        [TearDown]
        public void TearDown()
        {
            RilsUnityRuntime.Shutdown();
            if (!string.IsNullOrEmpty(_tempRootAssetDir) && AssetDatabase.IsValidFolder(_tempRootAssetDir))
            {
                AssetDatabase.DeleteAsset(_tempRootAssetDir);
                AssetDatabase.Refresh();
            }
        }

        [Test]
        public void SameCrate_BehaviourRef_ReadWriteTryHierarchyAndValidity()
        {
            string crateDir = $"{_tempRootAssetDir}/interop_same";
            string manifestPath = CreateCrate(
                crateDir,
                "interop_same",
                extraDependencies: string.Empty,
                libSource: @"
                    use unity_engine::*;
                    use rils_for_unity::behaviour;

                    pub struct Health {
                        pub hp: i32,
                        pub tag: string,
                        pub hits: Vec<i32>,
                    }

                    impl Default for Health {
                        fn default() -> Health {
                            Health {
                                hp: 100,
                                tag: ""fresh"".to_string(),
                                hits: Vec::new(),
                            }
                        }
                    }

                    impl Health {
                        pub fn take_damage(&mut self, amount: i32) -> i32 {
                            self.hp -= amount;
                            self.tag = ""hit"".to_string();
                            self.hits.push(amount);
                            self.hp
                        }
                    }

                    impl RilsBehaviour for Health {}

                    pub struct Attacker {
                        pub power: i32,
                        pub result_code: i32,
                        pub cached_enemy: Option<BehaviourRef<Health>>,
                    }

                    impl Default for Attacker {
                        fn default() -> Attacker {
                            Attacker {
                                power: 25,
                                result_code: 0,
                                cached_enemy: None,
                            }
                        }
                    }

                    impl RilsBehaviour for Attacker {
                        fn start(&mut self, host: GameObject) {
                            // 1. Lookup Health in child (lazily initializes Health before Health.Awake!)
                            let Some(health) = behaviour::get_in_children::<Health>(host, true) else {
                                self.result_code = -1;
                                return;
                            };
                            if !health.is_valid() {
                                self.result_code = -2;
                                return;
                            }
                            let Some(enemy_go) = health.game_object() else {
                                self.result_code = -3;
                                return;
                            };
                            // 2. Reverse lookup parent Attacker from child GameObject
                            let Some(self_ref) = behaviour::get_in_parent::<Attacker>(enemy_go, true) else {
                                self.result_code = -4;
                                return;
                            };
                            // 3. Self-access while `&mut self` is active must return None
                            if self_ref.try_read(|a| a.power).is_some() {
                                self.result_code = -5;
                                return;
                            }
                            // 4. Nested read-in-read allowed, write-in-read rejected
                            let read_ok = health.read(|h| {
                                let nested = health.read(|h2| h2.hp);
                                let blocked = health.try_write(|h2| h2.hp).is_none();
                                if blocked { nested } else { -1 }
                            });
                            if read_ok != 100 {
                                self.result_code = -6;
                                return;
                            }
                            // 5. Mutate via write closure (and verify read-in-write rejected)
                            let dmg = self.power;
                            let remaining = health.write(|h| {
                                if health.try_read(|h2| h2.hp).is_some() {
                                    return -7;
                                }
                                h.take_damage(dmg)
                            });
                            if remaining != 75 {
                                self.result_code = -8;
                                return;
                            }
                            // 6. Verify mutated string and Vec persisted in zero-copy storage
                            let verified = health.read(|h| {
                                h.hp == 75 && h.tag == ""hit"" && h.hits.len() == 1
                            });
                            self.cached_enemy = Some(health);
                            self.result_code = if verified { 75 } else { -9 };
                        }

                        fn update(&mut self, _host: GameObject, _dt: f32) {
                            if let Some(enemy) = self.cached_enemy {
                                if !enemy.is_valid()
                                    && enemy.game_object().is_none()
                                    && enemy.try_read(|h| h.hp).is_none()
                                {
                                    self.result_code = 999;
                                }
                            }
                        }
                    }
                ");

            RilsEntryAsset healthEntry = FindEntry(manifestPath, "Health");
            RilsEntryAsset attackerEntry = FindEntry(manifestPath, "Attacker");

            var parentGo = new GameObject("SameCrateParent");
            var childGo = new GameObject("SameCrateChild");
            childGo.transform.SetParent(parentGo.transform);

            try
            {
                RilsBehaviour attacker = AttachBehaviour(parentGo, attackerEntry);
                RilsBehaviour health = AttachBehaviour(childGo, healthEntry);

                // Intentionally run Attacker Awake+Start BEFORE Health Awake to test EnsureStateCreated!
                InvokeHook(attacker, "Awake");
                InvokeHook(attacker, "Start");
                Assert.AreEqual(75, ReadI32Field(attacker, "result_code"));
                Assert.AreEqual(75, ReadI32Field(health, "hp"));

                // Running Health.Awake afterwards must NOT overwrite the already-mutated state!
                InvokeHook(health, "Awake");
                Assert.AreEqual(75, ReadI32Field(health, "hp"));

                // Destroy childGo and tick Update -> Attacker must observe invalid BehaviourRef cleanly!
                InvokeHook(health, "OnDestroy");
                UnityEngine.Object.DestroyImmediate(childGo);
                childGo = null!;

                RilsUnityRuntime.Current!.TickUpdates(0.016f);
                Assert.AreEqual(999, ReadI32Field(attacker, "result_code"));
            }
            finally
            {
                if (childGo != null) UnityEngine.Object.DestroyImmediate(childGo);
                if (parentGo != null) UnityEngine.Object.DestroyImmediate(parentGo);
            }
        }

        [Test]
        public void CrossCrate_BehaviourRef_SharesSingleVmAndDiamondStaticState()
        {
            string stateDir = $"{_tempRootAssetDir}/game_state_crate";
            string combatDir = $"{_tempRootAssetDir}/combat_crate";
            string playerDir = $"{_tempRootAssetDir}/player_crate";
            string uiDir = $"{_tempRootAssetDir}/ui_crate";

            // Pure library crate with NO RilsBehaviour entries — holds shared `static mut GLOBAL_SCORE`.
            string stateManifest = CreateCrate(
                stateDir,
                "game_state_crate",
                extraDependencies: string.Empty,
                libSource: @"
                    pub static mut GLOBAL_SCORE: i32 = 10;

                    pub fn add_score(delta: i32) -> i32 {
                        GLOBAL_SCORE += delta;
                        GLOBAL_SCORE
                    }

                    pub fn get_score() -> i32 {
                        GLOBAL_SCORE
                    }
                ");

            string stateFull = RilsProjectManifest.ResolveAssetFullPath(stateManifest);
            string combatManifestFull = RilsProjectManifest.ResolveAssetFullPath($"{combatDir}/rils.toml");
            string relStateFromCombat = RilsProjectManifest.ComputeRelativeDirectoryPath(combatManifestFull, stateFull);

            string combatManifest = CreateCrate(
                combatDir,
                "combat_crate",
                extraDependencies: $"[dependencies.game_state_crate]\npath = \"{relStateFromCombat}\"\n",
                libSource: @"
                    use unity_engine::*;

                    pub struct EnemyHealth {
                        pub hp: i32,
                        pub status: string,
                        pub damages: Vec<i32>,
                        pub last_pos: Vector3,
                        pub attacker: Option<GameObject>,
                    }

                    impl Default for EnemyHealth {
                        fn default() -> EnemyHealth {
                            EnemyHealth {
                                hp: 100,
                                status: ""idle"".to_string(),
                                damages: Vec::new(),
                                last_pos: Vector3::zero(),
                                attacker: None,
                            }
                        }
                    }

                    impl EnemyHealth {
                        pub fn take_damage(&mut self, amount: i32, from: GameObject, pos: Vector3) -> i32 {
                            self.hp -= amount;
                            self.status = ""wounded"".to_string();
                            self.damages.push(amount);
                            self.last_pos = pos;
                            self.attacker = Some(from);
                            game_state_crate::add_score(amount);
                            self.hp
                        }
                    }

                    impl RilsBehaviour for EnemyHealth {}
                ");

            string combatFull = RilsProjectManifest.ResolveAssetFullPath(combatManifest);
            string playerManifestFull = RilsProjectManifest.ResolveAssetFullPath($"{playerDir}/rils.toml");
            string relCombat = RilsProjectManifest.ComputeRelativeDirectoryPath(playerManifestFull, combatFull);
            string relStateFromPlayer = RilsProjectManifest.ComputeRelativeDirectoryPath(playerManifestFull, stateFull);

            string playerManifest = CreateCrate(
                playerDir,
                "player_crate",
                extraDependencies:
                    $"[dependencies.game_state_crate]\npath = \"{relStateFromPlayer}\"\n" +
                    $"[dependencies.combat_crate]\npath = \"{relCombat}\"\n",
                libSource: @"
                    use unity_engine::*;
                    use rils_for_unity::behaviour;

                    pub struct PlayerHero {
                        pub target: Option<GameObject>,
                        pub observed_hp: i32,
                        pub observed_checks: i32,
                    }

                    impl Default for PlayerHero {
                        fn default() -> PlayerHero {
                            PlayerHero {
                                target: None,
                                observed_hp: 0,
                                observed_checks: 0,
                            }
                        }
                    }

                    impl RilsBehaviour for PlayerHero {
                        fn start(&mut self, host: GameObject) {
                            let Some(enemy_go) = self.target else {
                                self.observed_checks = -1;
                                return;
                            };
                            let Some(enemy) = behaviour::get::<combat_crate::EnemyHealth>(enemy_go) else {
                                self.observed_checks = -2;
                                return;
                            };
                            let hit_pos = Vector3::new(3.0, 4.0, 5.0);
                            let remaining = enemy.write(|e| e.take_damage(40, host, hit_pos));
                            self.observed_hp = remaining;

                            // Zero-copy read back in the single shared VM!
                            let ok = enemy.read(|e| {
                                let has_attacker = match e.attacker {
                                    Some(go) => go == host,
                                    None => false,
                                };
                                e.hp == 60
                                    && e.status == ""wounded""
                                    && e.damages.len() == 1
                                    && e.last_pos.x() == 3.0
                                    && e.last_pos.y() == 4.0
                                    && e.last_pos.z() == 5.0
                                    && has_attacker
                            });
                            self.observed_checks = if ok { 1 } else { -3 };
                        }
                    }
                ");

            string uiManifestFull = RilsProjectManifest.ResolveAssetFullPath($"{uiDir}/rils.toml");
            string relStateFromUi = RilsProjectManifest.ComputeRelativeDirectoryPath(uiManifestFull, stateFull);

            string uiManifest = CreateCrate(
                uiDir,
                "ui_crate",
                extraDependencies: $"[dependencies.game_state_crate]\npath = \"{relStateFromUi}\"\n",
                libSource: @"
                    use unity_engine::*;

                    pub struct ScoreHud {
                        pub via_fn: i32,
                        pub via_static: i32,
                    }

                    impl Default for ScoreHud {
                        fn default() -> ScoreHud {
                            ScoreHud { via_fn: 0, via_static: 0 }
                        }
                    }

                    impl RilsBehaviour for ScoreHud {
                        fn start(&mut self, _host: GameObject) {
                            self.via_fn = game_state_crate::get_score();
                            self.via_static = game_state_crate::GLOBAL_SCORE;
                        }
                    }
                ");

            RilsEntryAsset enemyEntry = FindEntry(combatManifest, "EnemyHealth");
            RilsEntryAsset playerEntry = FindEntry(playerManifest, "PlayerHero");
            RilsEntryAsset hudEntry = FindEntry(uiManifest, "ScoreHud");

            var enemyGo = new GameObject("CrossCrateEnemy");
            var playerGo = new GameObject("CrossCratePlayer");
            var hudGo = new GameObject("CrossCrateHud");

            try
            {
                RilsBehaviour enemy = AttachBehaviour(enemyGo, enemyEntry);
                RilsBehaviour player = AttachBehaviour(playerGo, playerEntry);
                RilsBehaviour hud = AttachBehaviour(hudGo, hudEntry);
                player.SetSerializedFieldOverride(new RilsSerializedFieldValue
                {
                    Name = "target",
                    HasOverride = true,
                    IsOptionNone = false,
                    ObjectValue = enemyGo,
                });

                InvokeHook(enemy, "Awake");
                InvokeHook(player, "Awake");
                InvokeHook(hud, "Awake");
                InvokeHook(player, "Start");
                InvokeHook(hud, "Start");

                // All 5 crates (rils_for_unity, game_state_crate, combat_crate, player_crate, ui_crate)
                // run inside ONE single shared VM session!
                Assert.AreEqual(1, RilsUnityRuntime.Current!.LoadedProgramCount);
                Assert.GreaterOrEqual(RilsUnityRuntime.Current!.LoadedCrateCount, 5);
                Assert.AreEqual(60, ReadI32Field(player, "observed_hp"));
                Assert.AreEqual(1, ReadI32Field(player, "observed_checks"));
                Assert.AreEqual(60, ReadI32Field(enemy, "hp"));
                Assert.AreEqual("wounded", ReadStringField(enemy, "status"));

                // Diamond shared static state: 10 (initial) + 40 (damage) == 50 observed by ui_crate!
                Assert.AreEqual(50, ReadI32Field(hud, "via_fn"));
                Assert.AreEqual(50, ReadI32Field(hud, "via_static"));

                // Verify player_crate.rilsbc externalized dependency calls instead of duplicating them.
                byte[] playerBytes = RilsUnityRuntime.LoadBytecode(playerEntry);
                using (var mod = RilsUnityRuntime.Current!.NativeRuntime.LoadBytecode(playerBytes))
                {
                    var linkage = mod.GetLinkageInfo();
                    Assert.IsTrue(linkage.IsDynamic);
                    Assert.AreEqual("player_crate", linkage.CrateName);
                    Assert.Greater(linkage.ExternalFunctions, 0);
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(hudGo);
                UnityEngine.Object.DestroyImmediate(playerGo);
                UnityEngine.Object.DestroyImmediate(enemyGo);
            }
        }

        [Test]
        public void CrossCrate_EventBus_EmitSendAutoCleanupAndCSharpInterop()
        {
            string emitterDir = $"{_tempRootAssetDir}/emitter_crate";
            string listenerDir = $"{_tempRootAssetDir}/listener_crate";

            string emitterManifest = CreateCrate(
                emitterDir,
                "emitter_crate",
                extraDependencies: string.Empty,
                libSource: @"
                    use unity_engine::*;
                    use rils_for_unity::events;

                    pub struct SameCrateSink {
                        pub direct_total: i32,
                    }

                    impl Default for SameCrateSink {
                        fn default() -> SameCrateSink {
                            SameCrateSink { direct_total: 0 }
                        }
                    }

                    impl RilsBehaviour for SameCrateSink {}

                    impl RilsEventReceiver for SameCrateSink {
                        fn on_event_i32(&mut self, _host: GameObject, name: &str, value: i32) {
                            if name == ""ping"" {
                                self.direct_total += value;
                            }
                        }
                    }

                    pub struct Broadcaster {
                        pub cross_target: Option<GameObject>,
                        pub same_target: Option<GameObject>,
                    }

                    impl Default for Broadcaster {
                        fn default() -> Broadcaster {
                            Broadcaster {
                                cross_target: None,
                                same_target: None,
                            }
                        }
                    }

                    impl RilsBehaviour for Broadcaster {
                        fn start(&mut self, host: GameObject) {
                            events::named::emit(""boss_spawned"");
                            events::named::emit_i32(""score"", 250);
                            events::named::emit_str(""boss_spawned"", ""dragon"");
                            events::named::emit_vec3(""boss_spawned"", Vector3::new(7.0, 8.0, 9.0));
                            events::named::emit_object(""boss_spawned"", host);

                            if let Some(target) = self.cross_target {
                                events::named::send_i32(target, ""direct_heal"", 50);
                            }
                            if let Some(same) = self.same_target {
                                // Re-entrant synchronous same-crate send!
                                events::named::send_i32(same, ""ping"", 33);
                            }
                        }
                    }
                ");

            string listenerManifest = CreateCrate(
                listenerDir,
                "listener_crate",
                extraDependencies: string.Empty,
                libSource: @"
                    use unity_engine::*;
                    use rils_for_unity::events;

                    pub struct ScoreListener {
                        pub unit_count: i32,
                        pub score: i32,
                        pub boss_name: string,
                        pub pos_sum: f32,
                        pub got_object: i32,
                        pub healed: i32,
                        pub note: string,
                    }

                    impl Default for ScoreListener {
                        fn default() -> ScoreListener {
                            ScoreListener {
                                unit_count: 0,
                                score: 0,
                                boss_name: """".to_string(),
                                pos_sum: 0.0,
                                got_object: 0,
                                healed: 0,
                                note: """".to_string(),
                            }
                        }
                    }

                    impl RilsBehaviour for ScoreListener {
                        fn on_enable(&mut self, host: GameObject) {
                            events::named::subscribe(host, ""boss_spawned"");
                            events::named::subscribe(host, ""score"");
                        }
                    }

                    impl RilsEventReceiver for ScoreListener {
                        fn on_event(&mut self, _host: GameObject, name: &str) {
                            if name == ""boss_spawned"" {
                                self.unit_count += 1;
                            }
                        }

                        fn on_event_i32(&mut self, _host: GameObject, name: &str, value: i32) {
                            if name == ""score"" {
                                self.score += value;
                            } else if name == ""direct_heal"" {
                                self.healed += value;
                            }
                        }

                        fn on_event_str(&mut self, _host: GameObject, name: &str, value: &str) {
                            if name == ""boss_spawned"" {
                                self.boss_name = value.to_string();
                            } else if name == ""direct_note"" {
                                self.note = value.to_string();
                            }
                        }

                        fn on_event_vec3(&mut self, _host: GameObject, name: &str, value: Vector3) {
                            if name == ""boss_spawned"" {
                                self.pos_sum = value.x() + value.y() + value.z();
                            }
                        }

                        fn on_event_object(&mut self, _host: GameObject, name: &str, _value: GameObject) {
                            if name == ""boss_spawned"" {
                                self.got_object += 1;
                            }
                        }
                    }
                ");

            RilsEntryAsset broadcasterEntry = FindEntry(emitterManifest, "Broadcaster");
            RilsEntryAsset sameSinkEntry = FindEntry(emitterManifest, "SameCrateSink");
            RilsEntryAsset listenerEntry = FindEntry(listenerManifest, "ScoreListener");

            var listenerGo = new GameObject("EventListener");
            var sameSinkGo = new GameObject("SameCrateSink");
            var broadcasterGo = new GameObject("EventBroadcaster");

            int csReceivedScore = 0;
            void OnCsScore(int s) => csReceivedScore += s;

            try
            {
                RilsBehaviour listener = AttachBehaviour(listenerGo, listenerEntry);
                RilsBehaviour sameSink = AttachBehaviour(sameSinkGo, sameSinkEntry);
                RilsBehaviour broadcaster = AttachBehaviour(broadcasterGo, broadcasterEntry);
                broadcaster.SetSerializedFieldOverride(new RilsSerializedFieldValue
                {
                    Name = "cross_target",
                    HasOverride = true,
                    IsOptionNone = false,
                    ObjectValue = listenerGo,
                });
                broadcaster.SetSerializedFieldOverride(new RilsSerializedFieldValue
                {
                    Name = "same_target",
                    HasOverride = true,
                    IsOptionNone = false,
                    ObjectValue = sameSinkGo,
                });

                InvokeHook(listener, "Awake");
                InvokeHook(sameSink, "Awake");
                InvokeHook(broadcaster, "Awake");

                RilsEventBus.SubscribeI32("score", OnCsScore);

                // Broadcaster emits global events + targeted cross-crate send + targeted same-crate send!
                InvokeHook(broadcaster, "Start");

                Assert.AreEqual(1, RilsUnityRuntime.Current!.LoadedProgramCount);
                Assert.GreaterOrEqual(RilsUnityRuntime.Current!.LoadedCrateCount, 3);
                Assert.AreEqual(1, ReadI32Field(listener, "unit_count"));
                Assert.AreEqual(250, ReadI32Field(listener, "score"));
                Assert.AreEqual("dragon", ReadStringField(listener, "boss_name"));
                Assert.That(ReadF32Field(listener, "pos_sum"), Is.EqualTo(24.0f).Within(1e-4f));
                Assert.AreEqual(1, ReadI32Field(listener, "got_object"));
                Assert.AreEqual(50, ReadI32Field(listener, "healed"));
                Assert.AreEqual(33, ReadI32Field(sameSink, "direct_total"));
                Assert.AreEqual(250, csReceivedScore);

                // C# -> Rils bidirectional EmitI32 + SendStr!
                RilsEventBus.EmitI32("score", 100);
                RilsEventBus.SendStr(listenerGo, "direct_note", "from_cs");
                Assert.AreEqual(350, ReadI32Field(listener, "score"));
                Assert.AreEqual("from_cs", ReadStringField(listener, "note"));
                Assert.AreEqual(350, csReceivedScore);

                // Auto-unsubscribe on OnDisable!
                InvokeHook(listener, "OnDisable");
                RilsEventBus.EmitI32("score", 999);
                Assert.AreEqual(350, ReadI32Field(listener, "score"));
                Assert.AreEqual(1349, csReceivedScore);

                RilsEventBus.UnsubscribeI32("score", OnCsScore);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(broadcasterGo);
                UnityEngine.Object.DestroyImmediate(sameSinkGo);
                UnityEngine.Object.DestroyImmediate(listenerGo);
            }
        }

        [Test]
        public void DeferredEventDispatch_ListenerReadsEmitterStateWithoutBorrowConflict_AndSelfSendWorks()
        {
            string crateDir = $"{_tempRootAssetDir}/deferred_bus_crate";
            string manifestPath = CreateCrate(
                crateDir,
                "deferred_bus_crate",
                extraDependencies: string.Empty,
                libSource: @"
                    use unity_engine::*;
                    use rils_for_unity::{behaviour, events};

                    pub struct Producer {
                        pub score: i32,
                        pub self_pings: i32,
                        pub ack_from_consumer: i32,
                        pub consumer_ref: Option<BehaviourRef<Consumer>>,
                    }

                    impl Default for Producer {
                        fn default() -> Producer {
                            Producer {
                                score: 0,
                                self_pings: 0,
                                ack_from_consumer: 0,
                                consumer_ref: None,
                            }
                        }
                    }

                    impl RilsBehaviour for Producer {
                        fn awake(&mut self, host: GameObject) {
                            events::named::subscribe(host, ""wave2_ack"");
                        }

                        fn start(&mut self, host: GameObject) {
                            self.consumer_ref = behaviour::get::<Consumer>(host);
                            // Re-entrant self-send during start() must defer cleanly instead of throwing borrow error.
                            events::named::send_i32(host, ""self_ping"", 42);
                        }

                        fn update(&mut self, _host: GameObject, _dt: f32) {
                            if self.score == 0 {
                                self.score = 777;
                                // Emitted inside batch update(&mut self); Consumer's on_event_i32 reads Producer!
                                events::named::emit_i32(""round_done"", 1);
                            }
                        }
                    }

                    impl RilsEventReceiver for Producer {
                        fn on_event_i32(&mut self, _host: GameObject, name: &str, value: i32) {
                            if name == ""self_ping"" {
                                self.self_pings += value;
                            } else if name == ""wave2_ack"" {
                                if let Some(c) = self.consumer_ref {
                                    self.ack_from_consumer = c.read(|x: &Consumer| x.observed_score) + value;
                                }
                            }
                        }
                    }

                    pub struct Consumer {
                        pub observed_score: i32,
                        pub producer_ref: Option<BehaviourRef<Producer>>,
                    }

                    impl Default for Consumer {
                        fn default() -> Consumer {
                            Consumer {
                                observed_score: 0,
                                producer_ref: None,
                            }
                        }
                    }

                    impl RilsBehaviour for Consumer {
                        fn awake(&mut self, host: GameObject) {
                            events::named::subscribe(host, ""round_done"");
                        }

                        fn start(&mut self, host: GameObject) {
                            self.producer_ref = behaviour::get::<Producer>(host);
                        }
                    }

                    impl RilsEventReceiver for Consumer {
                        fn on_event_i32(&mut self, _host: GameObject, name: &str, value: i32) {
                            if name == ""round_done"" {
                                if let Some(p) = self.producer_ref {
                                    // Must NOT throw 'script reference handle is currently borrowed'!
                                    self.observed_score = p.read(|x: &Producer| x.score);
                                    // Cascading wave 2 event back to Producer!
                                    events::named::emit_i32(""wave2_ack"", value * 10);
                                }
                            }
                        }
                    }
                ");

            RilsEntryAsset producerEntry = FindEntry(manifestPath, "Producer");
            RilsEntryAsset consumerEntry = FindEntry(manifestPath, "Consumer");

            var go = new GameObject("DeferredBusHost");
            try
            {
                RilsBehaviour producer = AttachBehaviour(go, producerEntry);
                RilsBehaviour consumer = AttachBehaviour(go, consumerEntry);

                InvokeHook(producer, "Awake");
                InvokeHook(consumer, "Awake");
                InvokeHook(producer, "Start");
                InvokeHook(consumer, "Start");

                // Self-send in Start flushed immediately upon Start exit!
                Assert.AreEqual(42, ReadI32Field(producer, "self_pings"));
                Assert.IsNull(producer.LastErrorMessage);

                // Tick Update batch: Producer mutates score=777 & emits 'round_done' ->
                // deferred until batch completes -> Consumer reads Producer.score==777 & emits wave2_ack ->
                // Producer reads Consumer.observed_score==777 + 10 == 787!
                RilsUnityRuntime.Current!.TickUpdates(0.016f);

                Assert.IsNull(producer.LastErrorMessage);
                Assert.IsNull(consumer.LastErrorMessage);
                Assert.AreEqual(777, ReadI32Field(consumer, "observed_score"));
                Assert.AreEqual(787, ReadI32Field(producer, "ack_from_consumer"));

                // Explicit C# EmitDeferred + FlushDeferred!
                RilsEventBus.EmitDeferredI32("wave2_ack", 5);
                Assert.AreEqual(1, RilsEventBus.PendingDeferredCount);
                Assert.AreEqual(787, ReadI32Field(producer, "ack_from_consumer"));
                RilsEventBus.FlushDeferred();
                Assert.AreEqual(0, RilsEventBus.PendingDeferredCount);
                Assert.AreEqual(782, ReadI32Field(producer, "ack_from_consumer"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void TypedEvents_OnEventGeneric_CrossCrate_MultiImpl_Deferred_And_Tier1CSharpRawInterop()
        {
            string sharedDir = $"{_tempRootAssetDir}/typed_events_shared";
            string producerDir = $"{_tempRootAssetDir}/typed_events_producer";
            string consumerDir = $"{_tempRootAssetDir}/typed_events_consumer";

            string sharedManifest = CreateCrate(
                sharedDir,
                "typed_events_shared",
                extraDependencies: string.Empty,
                libSource: @"
                    use unity_engine::*;

                    // Pure-Rils event struct with NO Copy/Clone/Default required!
                    pub struct PureRilsNotice {
                        pub code: i32,
                        pub tags: Vec<i32>,
                    }

                    #[derive(Default)]
                    pub struct HitMeta {
                        pub critical: bool,
                        pub multiplier: f32,
                    }

                    #[derive(Default)]
                    #[unity(event)]
                    pub struct DamageEvent {
                        pub amount: i32,
                        pub label: string,
                        pub hit_point: Vector3,
                        pub attacker: Option<GameObject>,
                        pub meta: HitMeta,
                    }

                    #[derive(Default)]
                    #[unity(event)]
                    pub enum CombatAction {
                        #[default]
                        Idle,
                        Skill { name: string, power: i32 },
                    }
                ");

            string sharedFull = RilsProjectManifest.ResolveAssetFullPath(sharedManifest);
            string prodManifestFull = RilsProjectManifest.ResolveAssetFullPath($"{producerDir}/rils.toml");
            string relSharedFromProd = RilsProjectManifest.ComputeRelativeDirectoryPath(prodManifestFull, sharedFull);
            string consManifestFull = RilsProjectManifest.ResolveAssetFullPath($"{consumerDir}/rils.toml");
            string relSharedFromCons = RilsProjectManifest.ComputeRelativeDirectoryPath(consManifestFull, sharedFull);

            string prodManifest = CreateCrate(
                producerDir,
                "typed_events_producer",
                extraDependencies: $"[dependencies.typed_events_shared]\npath = \"{relSharedFromProd}\"\n",
                libSource: @"
                    use unity_engine::*;
                    use rils_for_unity::events;
                    use typed_events_shared::{CombatAction, DamageEvent, HitMeta, PureRilsNotice};

                    #[derive(Default)]
                    pub struct TypedEmitter {
                        pub direct_target: Option<GameObject>,
                    }

                    impl RilsBehaviour for TypedEmitter {
                        fn start(&mut self, host: GameObject) {
                            events::emit(DamageEvent {
                                amount: 25,
                                label: ""slash"".to_string(),
                                hit_point: Vector3::new(1.0, 2.0, 3.0),
                                attacker: Some(host),
                                meta: HitMeta { critical: true, multiplier: 2.5_f32 },
                            });
                            events::emit(CombatAction::Skill {
                                name: ""fireball"".to_string(),
                                power: 90,
                            });
                            if let Some(target) = self.direct_target {
                                let mut tags = Vec::new();
                                tags.push(10);
                                tags.push(20);
                                events::send(target, PureRilsNotice { code: 7, tags: tags });
                            }
                        }
                    }
                ");

            string consManifest = CreateCrate(
                consumerDir,
                "typed_events_consumer",
                extraDependencies: $"[dependencies.typed_events_shared]\npath = \"{relSharedFromCons}\"\n",
                libSource: @"
                    use unity_engine::*;
                    use rils_for_unity::events;
                    use typed_events_shared::{CombatAction, DamageEvent, PureRilsNotice};

                    #[derive(Default)]
                    pub struct TypedListener {
                        pub total_damage: i32,
                        pub last_label: string,
                        pub hit_sum: f32,
                        pub crit_count: i32,
                        pub got_attacker: i32,
                        pub skill_power: i32,
                        pub last_skill: string,
                        pub notice_score: i32,
                    }

                    impl RilsBehaviour for TypedListener {
                        fn on_enable(&mut self, host: GameObject) {
                            events::subscribe::<DamageEvent>(host);
                            events::subscribe::<CombatAction>(host);
                        }
                    }

                    impl OnEvent<DamageEvent> for TypedListener {
                        fn on_event(&mut self, _host: GameObject, event: &DamageEvent) {
                            self.total_damage += event.amount;
                            self.last_label = event.label.clone();
                            self.hit_sum = event.hit_point.x() + event.hit_point.y() + event.hit_point.z();
                            if event.meta.critical {
                                self.crit_count += 1;
                            }
                            if event.attacker.is_some() {
                                self.got_attacker += 1;
                            }
                        }
                    }

                    impl OnEvent<CombatAction> for TypedListener {
                        fn on_event(&mut self, _host: GameObject, event: &CombatAction) {
                            match event {
                                CombatAction::Idle => {}
                                CombatAction::Skill { name, power } => {
                                    self.skill_power += *power;
                                    self.last_skill = name.clone();
                                }
                            }
                        }
                    }

                    impl OnEvent<PureRilsNotice> for TypedListener {
                        fn on_event(&mut self, _host: GameObject, event: &PureRilsNotice) {
                            let tag_bonus = if event.tags.len() == 2 { 2 } else { 0 };
                            self.notice_score = event.code * 10 + tag_bonus;
                        }
                    }
                ");

            RilsEntryAsset emitterEntry = FindEntry(prodManifest, "TypedEmitter");
            RilsEntryAsset listenerEntry = FindEntry(consManifest, "TypedListener");

            var emitterGo = new GameObject("TypedEmitterGo");
            var listenerGo = new GameObject("TypedListenerGo");

            int csRawDamage = 0;
            string csRawLabel = string.Empty;
            bool csRawCrit = false;
            Vector3 csRawHit = Vector3.zero;
            GameObject? csRawAttacker = null;
            string csRawEnumVariant = string.Empty;
            int csRawSkillPower = 0;

            void OnRawDamage(in RilsEventView e)
            {
                csRawDamage += e.GetI32("amount");
                csRawLabel = e.GetString("label");
                csRawHit = e.GetVector3("hit_point");
                csRawAttacker = e.GetOptionObject<GameObject>("attacker");
                csRawCrit = e.GetStruct("meta").GetBool("critical");
            }

            void OnRawAction(in RilsEventView e)
            {
                csRawEnumVariant = e.EnumVariantName;
                if (csRawEnumVariant == "Skill")
                {
                    csRawSkillPower += e.GetI32("power");
                }
            }

            try
            {
                RilsBehaviour listener = AttachBehaviour(listenerGo, listenerEntry);
                RilsBehaviour emitter = AttachBehaviour(emitterGo, emitterEntry);
                emitter.SetSerializedFieldOverride(new RilsSerializedFieldValue
                {
                    Name = "direct_target",
                    HasOverride = true,
                    IsOptionNone = false,
                    ObjectValue = listenerGo,
                });

                InvokeHook(listener, "Awake");
                InvokeHook(listener, "OnEnable");
                InvokeHook(emitter, "Awake");

                RilsEventBus.SubscribeRaw("typed_events_shared::DamageEvent", OnRawDamage);
                RilsEventBus.SubscribeRaw("typed_events_shared::CombatAction", OnRawAction);

                // 1. Rils -> Rils + Tier 1 C# Raw subscribers (struct, nested struct, enum, pure-Rils send).
                InvokeHook(emitter, "Start");

                Assert.IsNull(emitter.LastErrorMessage);
                Assert.IsNull(listener.LastErrorMessage);
                Assert.AreEqual(25, ReadI32Field(listener, "total_damage"));
                Assert.AreEqual("slash", ReadStringField(listener, "last_label"));
                Assert.That(ReadF32Field(listener, "hit_sum"), Is.EqualTo(6.0f).Within(1e-4f));
                Assert.AreEqual(1, ReadI32Field(listener, "crit_count"));
                Assert.AreEqual(1, ReadI32Field(listener, "got_attacker"));
                Assert.AreEqual(90, ReadI32Field(listener, "skill_power"));
                Assert.AreEqual("fireball", ReadStringField(listener, "last_skill"));
                Assert.AreEqual(72, ReadI32Field(listener, "notice_score"));

                Assert.AreEqual(25, csRawDamage);
                Assert.AreEqual("slash", csRawLabel);
                Assert.IsTrue(csRawCrit);
                Assert.AreEqual(new Vector3(1f, 2f, 3f), csRawHit);
                Assert.AreSame(emitterGo, csRawAttacker);
                Assert.AreEqual("Skill", csRawEnumVariant);
                Assert.AreEqual(90, csRawSkillPower);

                // 2. Tier 1 C# -> Rils: EmitRaw struct & EmitRaw tagged payload enum!
                RilsEventBus.EmitRaw("typed_events_shared::DamageEvent", b => b
                    .Set("amount", 15)
                    .Set("label", "cs_bolt")
                    .Set("hit_point", new Vector3(4f, 5f, 6f))
                    .Set("attacker", listenerGo)
                    .SetStruct("meta", m => m.Set("critical", true).Set("multiplier", 3.0f)));

                RilsEventBus.EmitRaw("typed_events_shared::CombatAction", b => b
                    .SetVariant("Skill")
                    .Set("name", "ice_lance")
                    .Set("power", 40));

                Assert.AreEqual(40, ReadI32Field(listener, "total_damage"));
                Assert.AreEqual("cs_bolt", ReadStringField(listener, "last_label"));
                Assert.That(ReadF32Field(listener, "hit_sum"), Is.EqualTo(15.0f).Within(1e-4f));
                Assert.AreEqual(2, ReadI32Field(listener, "crit_count"));
                Assert.AreEqual(130, ReadI32Field(listener, "skill_power"));
                Assert.AreEqual("ice_lance", ReadStringField(listener, "last_skill"));
                Assert.AreEqual(40, csRawDamage);
                Assert.AreEqual(130, csRawSkillPower);

                // 3. Auto-unsubscribe on OnDisable!
                InvokeHook(listener, "OnDisable");
                RilsEventBus.EmitRaw("typed_events_shared::DamageEvent", b => b.Set("amount", 999));
                Assert.AreEqual(40, ReadI32Field(listener, "total_damage"));
                Assert.AreEqual(1039, csRawDamage);

                RilsEventBus.UnsubscribeRaw("typed_events_shared::DamageEvent", OnRawDamage);
                RilsEventBus.UnsubscribeRaw("typed_events_shared::CombatAction", OnRawAction);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(emitterGo);
                UnityEngine.Object.DestroyImmediate(listenerGo);
            }
        }

        private struct TestScoreEvent : IRilsEvent
        {
            public const string TypeName = "tier2_events_crate::ScoreEvent";
            public string RilsTypeName => TypeName;
            public int Delta;
            public string Reason;
            public List<int> Bonuses;

            internal sealed class Codec : IRilsEventCodec<TestScoreEvent>
            {
                public string RilsTypeName => TypeName;

                public TestScoreEvent ReadFrom(RilsInstance instance, ulong payloadHandle, UnityObjectHandleTable handles)
                {
                    var result = new TestScoreEvent
                    {
                        Delta = RilsEventCodecHelpers.ReadLeaf(instance, payloadHandle, new[] { RilsPathSegment.Field(0u) }).AsI32(),
                        Reason = RilsEventCodecHelpers.ReadLeaf(instance, payloadHandle, new[] { RilsPathSegment.Field(1u) }).AsString(),
                    };
                    var colPath = new[] { RilsPathSegment.Field(2u) };
                    int len = RilsEventCodecHelpers.ReadCollectionLength(instance, payloadHandle, colPath);
                    result.Bonuses = new List<int>(len);
                    for (int i = 0; i < len; i++)
                    {
                        result.Bonuses.Add(RilsEventCodecHelpers.ReadLeaf(
                            instance,
                            payloadHandle,
                            new[] { RilsPathSegment.Field(2u), RilsPathSegment.Element((uint)i) }).AsI32());
                    }
                    return result;
                }

                public ulong WriteTo(RilsInstance instance, in TestScoreEvent value, UnityObjectHandleTable handles)
                {
                    var overrides = new List<RilsFieldPathOverride>(6)
                    {
                        RilsFieldPathOverride.Leaf(new[] { RilsPathSegment.Field(0u) }, RilsValue.From(value.Delta)),
                        RilsFieldPathOverride.Leaf(new[] { RilsPathSegment.Field(1u) }, RilsValue.From(value.Reason ?? string.Empty)),
                    };
                    int len = value.Bonuses != null ? value.Bonuses.Count : 0;
                    overrides.Add(RilsFieldPathOverride.VecLength(new[] { RilsPathSegment.Field(2u) }, len));
                    for (int i = 0; i < len; i++)
                    {
                        overrides.Add(RilsFieldPathOverride.Leaf(
                            new[] { RilsPathSegment.Field(2u), RilsPathSegment.Element((uint)i) },
                            RilsValue.From(value.Bonuses![i])));
                    }
                    return instance.CreateRawValueWithPathOverrides(TypeName, overrides);
                }
            }
        }

        [Test]
        public void Tier2EventCodegen_EmitsStructAndTaggedEnum_AndBidirectionalTypedEventBusWorks()
        {
            string crateDir = $"{_tempRootAssetDir}/tier2_events_crate";
            string manifestPath = CreateCrate(
                crateDir,
                "tier2_events_crate",
                extraDependencies: string.Empty,
                libSource: @"
                    use unity_engine::*;
                    use rils_for_unity::events;

                    #[derive(Default)]
                    pub enum Rank {
                        #[default]
                        Bronze,
                        Gold,
                    }

                    #[derive(Default)]
                    #[unity(event)]
                    pub struct ScoreEvent {
                        pub delta: i32,
                        pub reason: string,
                        pub bonuses: Vec<i32>,
                    }

                    #[derive(Default)]
                    #[unity(event)]
                    pub enum MatchSignal {
                        #[default]
                        Started,
                        Finished { rank: Rank, final_score: i32 },
                    }

                    #[derive(Default)]
                    pub struct ScoreTracker {
                        pub total: i32,
                        pub last_reason: string,
                        pub bonus_sum: i32,
                    }

                    impl RilsBehaviour for ScoreTracker {
                        fn on_enable(&mut self, host: GameObject) {
                            events::subscribe::<ScoreEvent>(host);
                        }

                        fn start(&mut self, _host: GameObject) {
                            let mut bonuses = Vec::new();
                            bonuses.push(3);
                            bonuses.push(7);
                            events::emit(ScoreEvent {
                                delta: 50,
                                reason: ""rils_clear"".to_string(),
                                bonuses: bonuses,
                            });
                        }
                    }

                    impl OnEvent<ScoreEvent> for ScoreTracker {
                        fn on_event(&mut self, _host: GameObject, event: &ScoreEvent) {
                            self.total += event.delta;
                            self.last_reason = event.reason.clone();
                            let mut s = 0;
                            for b in &event.bonuses {
                                s += *b;
                            }
                            self.bonus_sum += s;
                        }
                    }
                ");

            // 1. Verify UnityEventCodeGenerator scans #[unity(event)] structs, tagged enums & helper enums.
            string manifestFull = RilsProjectManifest.ResolveAssetFullPath(manifestPath);
            RilsEventScanResult scan = RilsBehaviourSourceScanner.ScanEventTypes(new[] { manifestFull });
            Assert.AreEqual(2, scan.Events.Count);
            IReadOnlyDictionary<string, string> files = UnityEventCodeGenerator.EmitFiles(scan);
            Assert.IsTrue(files.ContainsKey("RilsGeneratedEvents.asmdef"));
            Assert.IsTrue(files.ContainsKey("Tier2EventsCrateEvents.g.cs"));
            string code = files["Tier2EventsCrateEvents.g.cs"];
            StringAssert.Contains("public struct ScoreEvent : IRilsEvent", code);
            StringAssert.Contains("public struct MatchSignal : IRilsEvent", code);
            StringAssert.Contains("public enum Rank : uint", code);
            StringAssert.Contains("public static MatchSignal Finished(", code);
            StringAssert.Contains("RilsEventCodecRegistry.Register(new ScoreEvent.__Codec());", code);
            StringAssert.Contains("RilsEventCodecRegistry.Register(new MatchSignal.__Codec());", code);

            // 2. Verify Tier 2 strongly-typed RilsEventBus.Subscribe<T> / Emit<T> / EmitDeferred<T> / Send<T>!
            RilsEventCodecRegistry.Register(new TestScoreEvent.Codec());
            RilsEntryAsset trackerEntry = FindEntry(manifestPath, "ScoreTracker");
            var go = new GameObject("Tier2Tracker");
            int csTotal = 0;
            int csBonusSum = 0;
            string csLastReason = string.Empty;
            void OnTypedScore(TestScoreEvent ev)
            {
                csTotal += ev.Delta;
                csLastReason = ev.Reason;
                if (ev.Bonuses != null)
                {
                    foreach (int b in ev.Bonuses) csBonusSum += b;
                }
            }

            try
            {
                RilsBehaviour tracker = AttachBehaviour(go, trackerEntry);
                InvokeHook(tracker, "Awake");
                InvokeHook(tracker, "OnEnable");
                RilsEventBus.Subscribe<TestScoreEvent>(OnTypedScore);

                // Rils -> Rils + C# Subscribe<TestScoreEvent>
                InvokeHook(tracker, "Start");
                Assert.IsNull(tracker.LastErrorMessage);
                Assert.AreEqual(50, ReadI32Field(tracker, "total"));
                Assert.AreEqual("rils_clear", ReadStringField(tracker, "last_reason"));
                Assert.AreEqual(10, ReadI32Field(tracker, "bonus_sum"));
                Assert.AreEqual(50, csTotal);
                Assert.AreEqual("rils_clear", csLastReason);
                Assert.AreEqual(10, csBonusSum);

                // C# Emit<TestScoreEvent> -> Rils OnEvent<ScoreEvent> + C# Subscribe<TestScoreEvent>
                RilsEventBus.Emit(new TestScoreEvent
                {
                    Delta = 25,
                    Reason = "cs_bonus",
                    Bonuses = new List<int> { 5, 15 },
                });
                Assert.AreEqual(75, ReadI32Field(tracker, "total"));
                Assert.AreEqual("cs_bonus", ReadStringField(tracker, "last_reason"));
                Assert.AreEqual(30, ReadI32Field(tracker, "bonus_sum"));
                Assert.AreEqual(75, csTotal);
                Assert.AreEqual(30, csBonusSum);

                // C# EmitDeferred<TestScoreEvent> + FlushDeferred + Send<TestScoreEvent>
                RilsEventBus.EmitDeferred(new TestScoreEvent
                {
                    Delta = 10,
                    Reason = "cs_deferred",
                    Bonuses = new List<int> { 2 },
                });
                Assert.AreEqual(1, RilsEventBus.PendingDeferredCount);
                Assert.AreEqual(75, ReadI32Field(tracker, "total"));
                RilsEventBus.FlushDeferred();
                Assert.AreEqual(85, ReadI32Field(tracker, "total"));
                Assert.AreEqual("cs_deferred", ReadStringField(tracker, "last_reason"));
                Assert.AreEqual(32, ReadI32Field(tracker, "bonus_sum"));

                RilsEventBus.Unsubscribe<TestScoreEvent>(OnTypedScore);
                RilsEventBus.Send(go, new TestScoreEvent
                {
                    Delta = 15,
                    Reason = "cs_send",
                    Bonuses = new List<int> { 8 },
                });
                Assert.AreEqual(100, ReadI32Field(tracker, "total"));
                Assert.AreEqual("cs_send", ReadStringField(tracker, "last_reason"));
                Assert.AreEqual(40, ReadI32Field(tracker, "bonus_sum"));
                // C# unsubscribed, so csTotal stayed at 85.
                Assert.AreEqual(85, csTotal);
            }
            finally
            {
                RilsEventBus.Unsubscribe<TestScoreEvent>(OnTypedScore);
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        private string CreateCrate(string crateAssetDir, string crateName, string extraDependencies, string libSource)
        {
            Directory.CreateDirectory(RilsProjectManifest.ResolveAssetFullPath($"{crateAssetDir}/src"));
            string manifestPath = $"{crateAssetDir}/rils.toml";
            string manifestFull = RilsProjectManifest.ResolveAssetFullPath(manifestPath);
            Assert.IsTrue(RilsProjectManifest.TryFindBuiltInRilsForUnityManifest(out _, out string builtInFull));
            string relBuiltIn = RilsProjectManifest.ComputeRelativeDirectoryPath(manifestFull, builtInFull);

            string toml =
                $"[project]\nname = \"{crateName}\"\nsrc = [\"src\"]\n\n" +
                $"[dependencies.rils_for_unity]\npath = \"{relBuiltIn}\"\nprelude = true\n\n" +
                extraDependencies;
            File.WriteAllText(manifestFull, toml, Utf8NoBom);
            File.WriteAllText(RilsProjectManifest.ResolveAssetFullPath($"{crateAssetDir}/src/lib.rils"), libSource, Utf8NoBom);

            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            return manifestPath;
        }

        private static RilsEntryAsset FindEntry(string manifestAssetPath, string entryId)
        {
            UnityEngine.Object[] assets = AssetDatabase.LoadAllAssetsAtPath(manifestAssetPath);
            foreach (UnityEngine.Object asset in assets)
            {
                if (asset is RilsEntryAsset entry && string.Equals(entry.EntryId, entryId, StringComparison.Ordinal))
                {
                    return entry;
                }
            }
            Assert.Fail($"RilsEntryAsset '{entryId}' was not imported at '{manifestAssetPath}'.");
            return null!;
        }

        private static RilsBehaviour AttachBehaviour(GameObject go, RilsEntryAsset entry)
        {
            RilsBehaviour behaviour = go.AddComponent<RilsBehaviour>();
            FieldInfo? entryField = typeof(RilsBehaviour).GetField("_entry", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(entryField);
            entryField!.SetValue(behaviour, entry);
            return behaviour;
        }

        private static void InvokeHook(RilsBehaviour behaviour, string methodName)
        {
            MethodInfo? method = typeof(RilsBehaviour).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method, $"Missing lifecycle method '{methodName}'.");
            method!.Invoke(behaviour, null);
        }

        private static RilsSerializedFieldSchema FindSchema(RilsBehaviour behaviour, string fieldName)
        {
            Assert.IsNotNull(behaviour.Entry);
            foreach (RilsSerializedFieldSchema schema in behaviour.Entry!.SerializedFields)
            {
                if (string.Equals(schema.Name, fieldName, StringComparison.Ordinal))
                {
                    return schema;
                }
            }
            Assert.Fail($"Field schema '{fieldName}' not found on '{behaviour.Entry.EntryId}'.");
            return null!;
        }

        private static int ReadI32Field(RilsBehaviour behaviour, string fieldName)
        {
            var box = new RilsSerializedFieldValue { Name = fieldName };
            Assert.IsTrue(behaviour.TryReadLiveField(FindSchema(behaviour, fieldName), box));
            return checked((int)box.LongValue);
        }

        private static float ReadF32Field(RilsBehaviour behaviour, string fieldName)
        {
            var box = new RilsSerializedFieldValue { Name = fieldName };
            Assert.IsTrue(behaviour.TryReadLiveField(FindSchema(behaviour, fieldName), box));
            return (float)box.DoubleValue;
        }

        private static string ReadStringField(RilsBehaviour behaviour, string fieldName)
        {
            var box = new RilsSerializedFieldValue { Name = fieldName };
            Assert.IsTrue(behaviour.TryReadLiveField(FindSchema(behaviour, fieldName), box));
            return box.StringValue;
        }
    }
}
