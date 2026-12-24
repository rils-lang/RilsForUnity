#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Rils.CSharp;
using Rils.Unity;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RilsForUnity.Tests.DroneSwarm.Editor
{
    internal static class DroneSwarmDemoSetup
    {
        private const string ScriptAssetPath = "Assets/RilsTests/drone_swarm.rils";
        private const string SceneAssetPath = "Assets/Scenes/DroneSwarm.unity";
        private const string EntryDisplayName = "DroneSwarmBehaviour";

        [MenuItem("Rils/Examples/Create And Open DroneSwarm Scene")]
        internal static void CreateAndOpenScene()
        {
            RilsEntryAsset? entry = LoadDroneSwarmEntry();
            if (entry == null)
            {
                Debug.LogError(
                    $"Could not find '{EntryDisplayName}' sub-asset under '{ScriptAssetPath}'. " +
                    "Check the Console for Rils compilation errors.");
                return;
            }

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

            Camera? mainCamera = Camera.main;
            if (mainCamera != null)
            {
                mainCamera.transform.position = new Vector3(0.0f, 4.5f, -9.5f);
                mainCamera.transform.LookAt(new Vector3(0.0f, 1.8f, 0.0f));
            }

            var host = new GameObject("DroneSwarmHost");
            var behaviour = host.AddComponent<RilsBehaviour>();
            var serialized = new SerializedObject(behaviour);
            serialized.FindProperty("_entry").objectReferenceValue = entry;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            EditorSceneManager.SaveScene(scene, SceneAssetPath);
            Selection.activeGameObject = host;
            Debug.Log($"Created and opened '{SceneAssetPath}'. Enter Play Mode to watch the Rils 0.5.0 Drone Swarm.");
        }

        [MenuItem("Rils/Examples/Verify DroneSwarm Runtime")]
        internal static void VerifyRuntimeAndCreateScene()
        {
            InstallLocalProviders();
            CreateAndOpenScene();

            RilsEntryAsset? entry = LoadDroneSwarmEntry();
            if (entry == null)
                throw new InvalidOperationException($"Missing '{EntryDisplayName}' entry asset.");

            var logs = new List<string>();
            var errors = new List<string>();
            var tempHost = new GameObject("DroneSwarmVerifyHost");
            UnityObjectHandleTable? handles = null;
            RilsRuntime? runtime = null;
            RilsHostRegistry? hosts = null;

            try
            {
                handles = new UnityObjectHandleTable();
                runtime = new RilsRuntime();
                runtime.SetOutputHandler((text, _) => logs.Add(text));
                runtime.SetErrorOutputHandler((text, _) => errors.Add(text));
                runtime.SetHostValueFormatter((logicalType, value, spec) =>
                    UnityGeneratedBindingRegistry.TryFormat(logicalType, value, spec, handles));
                runtime.AllowStandardLibrary();

                string manifestRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".rils", "manifest"));
                if (Directory.Exists(manifestRoot))
                {
                    foreach (string path in Directory.GetFiles(manifestRoot, "*.rilshm", SearchOption.AllDirectories)
                                 .OrderBy(candidate => candidate, StringComparer.OrdinalIgnoreCase))
                    {
                        runtime.RegisterHostManifest(File.ReadAllBytes(path));
                    }
                }

                hosts = new RilsHostRegistry(runtime);
                if (!UnityGeneratedBindingRegistry.RegisterAll(hosts, handles))
                    throw new InvalidOperationException("No generated Unity binding catalog is installed.");
                hosts.Freeze();

                using RilsModule module = runtime.LoadBytecode(entry.GetBytecode());
                module.ValidateHost();
                using RilsInstance instance = module.CreateInstance();

                bool logicOk = instance.Call("drone_swarm::validate_drone_swarm_logic").AsBool();
                if (!logicOk)
                    throw new InvalidOperationException("validate_drone_swarm_logic() returned false.");

                RilsObjectHandle hostHandle = handles.Acquire(tempHost);
                using RilsScriptValue state = instance.CreateDefaultValue(entry.EntryId);

                state.CallTraitTyped(
                    "RilsBehaviour",
                    "awake",
                    RilsHostArgument.NamedHandle(hostHandle, "unity_engine::GameObject"));
                if (tempHost.transform.childCount != 9)
                {
                    throw new InvalidOperationException(
                        $"Expected 9 spawned children (1 beacon + 8 drones), got {tempHost.transform.childCount}.");
                }

                state.CallTraitTyped(
                    "RilsBehaviour",
                    "start",
                    RilsHostArgument.NamedHandle(hostHandle, "unity_engine::GameObject"));

                // Simulate 65 frames at 0.1s (6.5s total) to exercise deployment, cruising,
                // periodic telemetry reports, and the Orbit -> Helix formation switch + boost.
                for (int frame = 0; frame < 65; frame++)
                {
                    state.CallTraitTyped(
                        "RilsBehaviour",
                        "update",
                        RilsHostArgument.NamedHandle(hostHandle, "unity_engine::GameObject"),
                        RilsHostArgument.From(RilsValue.From(0.1f)));
                }

                Vector3 firstDronePos = tempHost.transform.GetChild(1).localPosition;
                if (firstDronePos.sqrMagnitude < 0.1f)
                {
                    throw new InvalidOperationException(
                        $"Expected first drone to move away from origin, got {firstDronePos}.");
                }

                Debug.Log(
                    $"[DroneSwarmVerify] PASS: logicOk={logicOk}, children={tempHost.transform.childCount}, " +
                    $"drone1Pos={firstDronePos}, stdoutLines={logs.Count}, stderrLines={errors.Count}");
                foreach (string line in logs)
                    Debug.Log($"[DroneSwarmVerify][stdout] {line.TrimEnd()}");
                foreach (string line in errors)
                    Debug.Log($"[DroneSwarmVerify][stderr] {line.TrimEnd()}");
            }
            finally
            {
                runtime?.Dispose();
                hosts?.Dispose();
                handles?.Dispose();
                UnityEngine.Object.DestroyImmediate(tempHost);
            }
        }

        private static void InstallLocalProviders()
        {
            foreach (System.Reflection.Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type? catalogType = assembly.GetType("RilsForUnity.Generated.RilsGeneratedBindingCatalog", throwOnError: false);
                System.Reflection.MethodInfo? installMethod = catalogType?.GetMethod(
                    "Install",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                installMethod?.Invoke(null, null);

                object[] attributes;
                try
                {
                    attributes = assembly.GetCustomAttributes(
                        typeof(RilsGeneratedBindingProviderAttribute),
                        inherit: false);
                }
                catch (Exception)
                {
                    continue;
                }
                foreach (RilsGeneratedBindingProviderAttribute attribute in attributes)
                {
                    if (Activator.CreateInstance(attribute.ProviderType, nonPublic: true) is IRilsGeneratedBindingProvider provider)
                    {
                        provider.Install();
                    }
                }
            }
        }

        private static RilsEntryAsset? LoadDroneSwarmEntry()
        {
            RilsEntryAsset? entry = AssetDatabase.LoadAllAssetsAtPath(ScriptAssetPath)
                .OfType<RilsEntryAsset>()
                .FirstOrDefault(candidate => candidate.name == EntryDisplayName);
            if (entry == null)
            {
                AssetDatabase.ImportAsset(ScriptAssetPath, ImportAssetOptions.ForceUpdate);
                entry = AssetDatabase.LoadAllAssetsAtPath(ScriptAssetPath)
                    .OfType<RilsEntryAsset>()
                    .FirstOrDefault(candidate => candidate.name == EntryDisplayName);
            }
            return entry;
        }
    }
}
