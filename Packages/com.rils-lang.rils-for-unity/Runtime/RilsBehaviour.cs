#nullable enable
using System;
using Rils.CSharp;
using RilsForUnity;
using UnityEngine;

namespace Rils.Unity
{
    /// Runs one imported RilsBehaviour entry using Unity lifecycle conventions.
    public sealed class RilsBehaviour : MonoBehaviour
    {
        [SerializeField] private RilsEntryAsset? _entry;
        [SerializeField] private bool _disableOnError = true;

        private RilsRuntime? _runtime;
        private RilsHostRegistry? _hosts;
        private RilsModule? _module;
        private RilsInstance? _instance;
        private RilsScriptValue? _state;
        private UnityObjectHandleTable? _handles;
        private RilsObjectHandle _selfHandle;
        private RilsUnityOutput? _output;
        private bool _destroyed;

        public RilsEntryAsset? Entry => _entry;

        private void Awake()
        {
            if (_entry == null)
            {
                Debug.LogWarning("RilsBehaviour has no RilsEntryAsset assigned.", this);
                return;
            }

            try
            {
                _runtime = new RilsRuntime();
                var handles = new UnityObjectHandleTable();
                _handles = handles;
                _output = new RilsUnityOutput(this);
                _runtime.SetOutputHandler(_output.Write);
                _runtime.SetErrorOutputHandler(_output.WriteError);
                _runtime.SetHostValueFormatter((logicalType, value, spec) =>
                    UnityGeneratedBindingRegistry.TryFormat(logicalType, value, spec, handles));
                _runtime.AllowStandardLibrary();
                byte[] hostManifest = _entry.GetHostManifest();
                if (hostManifest.Length != 0)
                {
                    _runtime.RegisterHostManifest(hostManifest);
                }
                _selfHandle = handles.Acquire(gameObject);
                _hosts = new RilsHostRegistry(_runtime);
                if (!UnityGeneratedBindingRegistry.RegisterAll(_hosts, handles))
                {
                    throw new InvalidOperationException(
                        "No generated Unity binding catalog is installed. " +
                        "Run 'Rils/Generate Unity Bindings' before entering Play Mode or building the Player.");
                }
                _hosts.Freeze();
                _module = _runtime.LoadBytecode(_entry.GetBytecode());
                _module.ValidateHost();
                _instance = _module.CreateInstance();
                _state = _instance.CreateDefaultValue(_entry.EntryId);
                InvokeIfPresent(RilsLifecycleFlags.Awake, "awake");
            }
            catch (Exception exception)
            {
                Fail("awake", exception);
            }
        }

        private void Start() => InvokeIfPresent(RilsLifecycleFlags.Start, "start");

        private void Update()
        {
            if (!Has(RilsLifecycleFlags.Update) || _state == null) return;
            try
            {
                _state.CallTraitTyped(
                    "RilsBehaviour",
                    "update",
                    RilsHostArgument.NamedHandle(_selfHandle, "unity_engine::GameObject"),
                    RilsHostArgument.From(RilsValue.From(Time.deltaTime)));
            }
            catch (Exception exception)
            {
                Fail("update", exception);
            }
        }

        private void OnDestroy()
        {
            if (_destroyed) return;
            InvokeIfPresent(RilsLifecycleFlags.OnDestroy, "on_destroy");
            _destroyed = true;
            _state?.Dispose();
            _instance?.Dispose();
            _module?.Dispose();
            _output?.Flush();
            _runtime?.Dispose();
            _hosts?.Dispose();
            _handles?.Dispose();
        }

        private void InvokeIfPresent(RilsLifecycleFlags flag, string functionName)
        {
            if (!Has(flag) || _state == null || _destroyed) return;
            try
            {
                _state.CallTraitTyped(
                    "RilsBehaviour",
                    functionName,
                    RilsHostArgument.NamedHandle(_selfHandle, "unity_engine::GameObject"));
            }
            catch (Exception exception)
            {
                Fail(functionName, exception);
            }
        }

        private bool Has(RilsLifecycleFlags flag) =>
            _entry != null && (_entry.LifecycleFlags & flag) != 0;

        private void Fail(string functionName, Exception exception)
        {
            Debug.LogException(
                new InvalidOperationException(
                    $"Rils lifecycle function '{functionName}' failed for '{name}'.", exception),
                this);
            if (_disableOnError) enabled = false;
        }
    }
}
