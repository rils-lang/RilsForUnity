#nullable enable
using System;
using Rils.CSharp;
using UnityEngine;

namespace Rils.Unity
{
    /// Runs one imported `RilsBehaviour` entry on the shared `RilsUnityRuntime`
    /// using pre-resolved O(1) trait method handles and zero-GC lifecycle dispatch.
    public sealed class RilsBehaviour : MonoBehaviour
    {
        [SerializeField] private RilsEntryAsset? _entry;
        [SerializeField] private bool _disableOnError = true;

        private RilsUnityRuntime? _runtime;
        private RilsUnityRuntime.LoadedProgram? _program;
        private RilsUnityRuntime.BehaviourMethodTable? _methods;
        private RilsScriptValue? _state;
        private RilsValue _selfValue;
        private bool _destroyed;

        public RilsEntryAsset? Entry => _entry;

        internal bool IsReleased => _destroyed || _state == null;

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
                _selfValue = RilsValue.From(_runtime.AcquireObjectHandle(gameObject));
                _program = _runtime.GetOrLoadProgram(_entry);
                _program.ExecuteOrDefer(
                    _runtime.Output,
                    this,
                    instance =>
                    {
                        if (_destroyed) return;
                        _methods = _program.GetOrResolveBehaviourMethods(_entry.EntryId);
                        _state = instance.CreateDefaultValue(_entry.EntryId);
                        if (Has(RilsLifecycleFlags.Awake))
                        {
                            _state.CallMethod(_methods.Awake, _selfValue);
                        }
                    },
                    exception => ReportLifecycleError("awake", exception));
            }
            catch (Exception exception)
            {
                ReportLifecycleError("awake", exception);
            }
        }

        private void Start()
        {
            if (!Has(RilsLifecycleFlags.Start) || _state == null || _methods == null || _program == null || _runtime == null || _destroyed)
            {
                return;
            }
            _program.InvokeMethod1(_runtime.Output, this, _state, _methods.Start, _selfValue, "start");
        }

        private void Update()
        {
            if (!Has(RilsLifecycleFlags.Update) || _state == null || _methods == null || _program == null || _runtime == null || _destroyed)
            {
                return;
            }
            _program.InvokeMethod2(
                _runtime.Output,
                this,
                _state,
                _methods.Update,
                _selfValue,
                RilsValue.From(Time.deltaTime),
                "update");
        }

        private void OnDestroy()
        {
            if (_destroyed) return;
            InvokeOnDestroy();
            ReleaseState();
        }

        /// Called by `RilsUnityRuntime.Shutdown()` to release script state before native teardown.
        internal void DetachFromRuntime()
        {
            if (_destroyed) return;
            InvokeOnDestroy();
            ReleaseState();
        }

        internal void ReportLifecycleError(string functionName, Exception exception)
        {
            Debug.LogException(
                new InvalidOperationException(
                    $"Rils lifecycle function '{functionName}' failed for '{name}'.", exception),
                this);
            if (_disableOnError) enabled = false;
        }

        private void InvokeOnDestroy()
        {
            if (!Has(RilsLifecycleFlags.OnDestroy) || _state == null || _methods == null || _program == null || _runtime == null || _destroyed)
            {
                return;
            }
            _program.InvokeMethod1(_runtime.Output, this, _state, _methods.OnDestroy, _selfValue, "on_destroy");
        }

        private void ReleaseState()
        {
            _destroyed = true;
            _state?.Dispose();
            _state = null;
            _runtime?.UnregisterBehaviour(this);
            _methods = null;
            _program = null;
            _runtime = null;
        }

        private bool Has(RilsLifecycleFlags flag) =>
            _entry != null && (_entry.LifecycleFlags & flag) != 0;
    }
}
