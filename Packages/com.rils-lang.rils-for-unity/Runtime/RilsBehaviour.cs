#nullable enable
using System;
using Rils.CSharp;
using UnityEngine;

namespace Rils.Unity
{
    /// Runs one imported RilsBehaviour entry on the shared `RilsUnityRuntime`
    /// using standard Unity lifecycle conventions.
    public sealed class RilsBehaviour : MonoBehaviour
    {
        [SerializeField] private RilsEntryAsset? _entry;
        [SerializeField] private bool _disableOnError = true;

        private RilsUnityRuntime? _runtime;
        private RilsUnityRuntime.LoadedProgram? _program;
        private RilsScriptValue? _state;
        private RilsObjectHandle _selfHandle;
        private bool _destroyed;

        public RilsEntryAsset? Entry => _entry;

        private void Awake()
        {
            if (_entry == null)
            {
                Debug.LogWarning("RilsBehaviour has no RilsEntryAsset assigned.", this);
                return;
            }
            if (RilsUnityRuntime.IsShuttingDown) return;

            try
            {
                _runtime = RilsUnityRuntime.GetOrCreate();
                _runtime.RegisterBehaviour(this);
                _selfHandle = _runtime.AcquireObjectHandle(gameObject);
                _program = _runtime.GetOrLoadProgram(_entry);
                _program.ExecuteOrDefer(
                    _runtime.Output,
                    this,
                    instance =>
                    {
                        if (_destroyed) return;
                        _state = instance.CreateDefaultValue(_entry.EntryId);
                        if (Has(RilsLifecycleFlags.Awake))
                        {
                            _state.CallTraitTyped(
                                "RilsBehaviour",
                                "awake",
                                RilsHostArgument.NamedHandle(_selfHandle, "unity_engine::GameObject"));
                        }
                    },
                    exception => Fail("awake", exception));
            }
            catch (Exception exception)
            {
                Fail("awake", exception);
            }
        }

        private void Start() => InvokeIfPresent(RilsLifecycleFlags.Start, "start");

        private void Update()
        {
            if (!Has(RilsLifecycleFlags.Update) || _state == null || _program == null || _runtime == null || _destroyed)
            {
                return;
            }
            float dt = Time.deltaTime;
            _program.ExecuteOrDefer(
                _runtime.Output,
                this,
                _ =>
                {
                    if (_state == null || _destroyed) return;
                    _state.CallTraitTyped(
                        "RilsBehaviour",
                        "update",
                        RilsHostArgument.NamedHandle(_selfHandle, "unity_engine::GameObject"),
                        RilsHostArgument.From(RilsValue.From(dt)));
                },
                exception => Fail("update", exception));
        }

        private void OnDestroy()
        {
            if (_destroyed) return;
            InvokeIfPresent(RilsLifecycleFlags.OnDestroy, "on_destroy");
            ReleaseState();
        }

        /// Called by `RilsUnityRuntime.Shutdown()` to release script state before native teardown.
        internal void DetachFromRuntime()
        {
            if (_destroyed) return;
            InvokeIfPresent(RilsLifecycleFlags.OnDestroy, "on_destroy");
            ReleaseState();
        }

        private void ReleaseState()
        {
            _destroyed = true;
            _state?.Dispose();
            _state = null;
            _runtime?.UnregisterBehaviour(this);
            _program = null;
            _runtime = null;
        }

        private void InvokeIfPresent(RilsLifecycleFlags flag, string functionName)
        {
            if (!Has(flag) || _state == null || _program == null || _runtime == null || _destroyed)
            {
                return;
            }
            _program.ExecuteOrDefer(
                _runtime.Output,
                this,
                _ =>
                {
                    if (_state == null || _destroyed) return;
                    _state.CallTraitTyped(
                        "RilsBehaviour",
                        functionName,
                        RilsHostArgument.NamedHandle(_selfHandle, "unity_engine::GameObject"));
                },
                exception => Fail(functionName, exception));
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
