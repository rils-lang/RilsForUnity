#nullable enable
using System;
using System.IO;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using Rils.Unity;
using Rils.Unity.Editor;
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
                            events::emit(""boss_spawned"");
                            events::emit_i32(""score"", 250);
                            events::emit_str(""boss_spawned"", ""dragon"");
                            events::emit_vec3(""boss_spawned"", Vector3::new(7.0, 8.0, 9.0));
                            events::emit_object(""boss_spawned"", host);

                            if let Some(target) = self.cross_target {
                                events::send_i32(target, ""direct_heal"", 50);
                            }
                            if let Some(same) = self.same_target {
                                // Re-entrant synchronous same-crate send!
                                events::send_i32(same, ""ping"", 33);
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
                            events::subscribe(host, ""boss_spawned"");
                            events::subscribe(host, ""score"");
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
                            events::subscribe(host, ""wave2_ack"");
                        }

                        fn start(&mut self, host: GameObject) {
                            self.consumer_ref = behaviour::get::<Consumer>(host);
                            // Re-entrant self-send during start() must defer cleanly instead of throwing borrow error.
                            events::send_i32(host, ""self_ping"", 42);
                        }

                        fn update(&mut self, _host: GameObject, _dt: f32) {
                            if self.score == 0 {
                                self.score = 777;
                                // Emitted inside batch update(&mut self); Consumer's on_event_i32 reads Producer!
                                events::emit_i32(""round_done"", 1);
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
                            events::subscribe(host, ""round_done"");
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
                                    events::emit_i32(""wave2_ack"", value * 10);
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
