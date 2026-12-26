#nullable enable
using System;
using System.Collections.Generic;
using Rils.CSharp;
using UnityEngine;

namespace Rils.Unity
{
    /// Runs one imported `RilsBehaviour` entry on the shared `RilsUnityRuntime`
    /// using pre-resolved O(1) trait method handles, Unity-style serialized fields,
    /// centralized batched frame ticks (`Update`/`FixedUpdate`/`LateUpdate`), and
    /// on-demand `RilsPhysicsBehaviour` event forwarding.
    public sealed class RilsBehaviour : MonoBehaviour
    {
        [SerializeField] private RilsEntryAsset? _entry;
        [SerializeField] private bool _disableOnError = true;
        [SerializeField] private List<RilsSerializedFieldValue> _serializedFields =
            new List<RilsSerializedFieldValue>();

        private RilsUnityRuntime? _runtime;
        private RilsUnityRuntime.LoadedProgram? _program;
        private RilsUnityRuntime.BehaviourMethodTable? _methods;
        private RilsScriptValue? _state;
        private RilsPhysicsRelay? _physicsRelay;
        private RilsValue _selfValue;
        private bool _started;
        private bool _destroyed;
        private bool _awakeCompleted;
        private bool _enabledHookActive;

        // Per-tick-phase slot indices (0=Update, 1=FixedUpdate, 2=LateUpdate)
        private int _updateSlot = -1;
        private int _fixedUpdateSlot = -1;
        private int _lateUpdateSlot = -1;
        private byte _pendingTickAddMask;

        public RilsEntryAsset? Entry => _entry;

        public IReadOnlyList<RilsSerializedFieldValue> SerializedFields => _serializedFields;

        public bool HasLiveState => !_destroyed && _state != null && !_state.IsDisposed;

        internal bool IsReleased => _destroyed || _state == null;

        internal int GetTickSlot(int phase) => phase switch
        {
            0 => _updateSlot,
            1 => _fixedUpdateSlot,
            2 => _lateUpdateSlot,
            _ => -1,
        };

        internal void SetTickSlot(int phase, int slot)
        {
            switch (phase)
            {
                case 0: _updateSlot = slot; break;
                case 1: _fixedUpdateSlot = slot; break;
                case 2: _lateUpdateSlot = slot; break;
            }
        }

        internal bool IsPendingTickAdd(int phase) => (_pendingTickAddMask & (1 << phase)) != 0;

        internal void SetPendingTickAdd(int phase, bool pending)
        {
            byte bit = (byte)(1 << phase);
            if (pending) _pendingTickAddMask |= bit;
            else _pendingTickAddMask = (byte)(_pendingTickAddMask & ~bit);
        }

        public RilsSerializedFieldValue? FindSerializedField(string fieldName)
        {
            if (string.IsNullOrEmpty(fieldName)) return null;
            for (int i = 0; i < _serializedFields.Count; i++)
            {
                if (string.Equals(_serializedFields[i].Name, fieldName, StringComparison.Ordinal))
                {
                    return _serializedFields[i];
                }
            }
            return null;
        }

        public void SetSerializedFieldOverride(RilsSerializedFieldValue value)
        {
            if (value == null || string.IsNullOrEmpty(value.Name)) return;
            for (int i = 0; i < _serializedFields.Count; i++)
            {
                if (string.Equals(_serializedFields[i].Name, value.Name, StringComparison.Ordinal))
                {
                    _serializedFields[i] = value;
                    return;
                }
            }
            _serializedFields.Add(value);
        }

        public void ClearSerializedFieldOverride(string fieldName)
        {
            for (int i = _serializedFields.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_serializedFields[i].Name, fieldName, StringComparison.Ordinal))
                {
                    _serializedFields.RemoveAt(i);
                }
            }
        }

        /// Reads a live field value from the running Rils instance (for PlayMode Inspector / C# interop).
        public bool TryReadLiveField(RilsSerializedFieldSchema schema, RilsSerializedFieldValue target)
        {
            if (schema == null || target == null || !HasLiveState || _runtime == null || _state == null)
            {
                return false;
            }
            try
            {
                RilsValue val = _state.GetField(checked((uint)schema.FieldIndex), out bool isOptionNone);
                return RilsSerializedFieldValue.TryPopulateFromRilsValue(
                    schema,
                    val,
                    isOptionNone,
                    _runtime.Handles,
                    target);
            }
            catch
            {
                return false;
            }
        }

        /// Writes a live field value directly into the running Rils instance (for PlayMode Inspector / C# interop).
        public bool TryWriteLiveField(RilsSerializedFieldSchema schema, RilsSerializedFieldValue value)
        {
            if (schema == null || value == null || !HasLiveState || _runtime == null || _state == null)
            {
                return false;
            }
            if (schema.IsRequiredReference && value.ObjectValue == null)
            {
                return false;
            }
            try
            {
                RilsValue rilsVal = value.ToRilsValue(schema, _runtime, out bool isOptionNone);
                _state.SetField(checked((uint)schema.FieldIndex), isOptionNone, rilsVal);
                return true;
            }
            catch (Exception exception)
            {
                Debug.LogException(exception, this);
                return false;
            }
        }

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
                        if (_destroyed || _runtime == null) return;
                        RilsFieldOverride[] overrides = BuildInitialFieldOverrides(_entry, _runtime);
                        _methods = _program.GetOrResolveBehaviourMethods(_entry.EntryId);
                        _state = instance.CreateValueWithFields(_entry.EntryId, overrides);
                        _awakeCompleted = true;

                        if (_methods.Awake.IsValid)
                        {
                            _state.CallMethod(_methods.Awake, _selfValue);
                        }
                        if (_methods.HasAnyPhysicsHook && !_destroyed)
                        {
                            AttachPhysicsRelay();
                        }
                        if (isActiveAndEnabled && !_destroyed && _methods.OnEnable.IsValid && !_enabledHookActive)
                        {
                            _enabledHookActive = true;
                            _state.CallMethod(_methods.OnEnable, _selfValue);
                        }
                        if (_started && isActiveAndEnabled && !_destroyed)
                        {
                            RegisterActiveTickPhases();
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
            if (_destroyed) return;
            _started = true;
            if (_state == null || _methods == null || _program == null || _runtime == null)
            {
                return;
            }
            if (_methods.Start.IsValid)
            {
                _program.InvokeMethod1(_runtime.Output, this, _state, _methods.Start, _selfValue, "start");
            }
            if (isActiveAndEnabled && !_destroyed)
            {
                RegisterActiveTickPhases();
            }
        }

        private void OnEnable()
        {
            if (_destroyed || !_awakeCompleted || _state == null || _methods == null || _program == null || _runtime == null)
            {
                return;
            }
            if (_methods.OnEnable.IsValid && !_enabledHookActive)
            {
                _enabledHookActive = true;
                _program.InvokeMethod1(_runtime.Output, this, _state, _methods.OnEnable, _selfValue, "on_enable");
            }
            if (_started && !_destroyed)
            {
                RegisterActiveTickPhases();
            }
        }

        private void OnDisable()
        {
            _program?.UnregisterAllTickPhases(this);
            if (_destroyed || !_awakeCompleted || _state == null || _methods == null || _program == null || _runtime == null)
            {
                _enabledHookActive = false;
                return;
            }
            if (_enabledHookActive)
            {
                _enabledHookActive = false;
                if (_methods.OnDisable.IsValid)
                {
                    _program.InvokeMethod1(_runtime.Output, this, _state, _methods.OnDisable, _selfValue, "on_disable");
                }
            }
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

        internal void DispatchPhysicsCallback(RilsPhysicsEventKind kind, GameObject other)
        {
            if (_destroyed || !isActiveAndEnabled || _state == null || _methods == null || _program == null || _runtime == null)
            {
                return;
            }
            RilsTraitMethodHandle method;
            string label;
            switch (kind)
            {
                case RilsPhysicsEventKind.TriggerEnter:
                    method = _methods.OnTriggerEnter;
                    label = "on_trigger_enter";
                    break;
                case RilsPhysicsEventKind.TriggerExit:
                    method = _methods.OnTriggerExit;
                    label = "on_trigger_exit";
                    break;
                case RilsPhysicsEventKind.CollisionEnter:
                    method = _methods.OnCollisionEnter;
                    label = "on_collision_enter";
                    break;
                case RilsPhysicsEventKind.CollisionExit:
                    method = _methods.OnCollisionExit;
                    label = "on_collision_exit";
                    break;
                default:
                    return;
            }
            if (!method.IsValid) return;

            RilsValue otherVal = RilsValue.From(_runtime.AcquireObjectHandle(other));
            _program.InvokeMethod2(_runtime.Output, this, _state, method, _selfValue, otherVal, label);
        }

        internal void ReportLifecycleError(string functionName, Exception exception)
        {
            Debug.LogException(
                new InvalidOperationException(
                    $"Rils lifecycle function '{functionName}' failed for '{name}'.", exception),
                this);
            if (_disableOnError)
            {
                _program?.UnregisterAllTickPhases(this);
                enabled = false;
            }
        }

        private RilsFieldOverride[] BuildInitialFieldOverrides(RilsEntryAsset entry, RilsUnityRuntime runtime)
        {
            IReadOnlyList<RilsSerializedFieldSchema> schemas = entry.SerializedFields;
            if (schemas == null || schemas.Count == 0)
            {
                return Array.Empty<RilsFieldOverride>();
            }

            List<RilsFieldOverride>? overrides = null;
            for (int i = 0; i < schemas.Count; i++)
            {
                RilsSerializedFieldSchema schema = schemas[i];
                if (schema.Kind == RilsSerializedFieldKind.Unsupported) continue;

                RilsSerializedFieldValue? stored = FindSerializedField(schema.Name);
                if (schema.IsRequiredReference)
                {
                    if (stored == null || stored.ObjectValue == null)
                    {
                        throw new InvalidOperationException(
                            $"Required Rils reference field '{entry.EntryId}.{schema.Name}' ({schema.InnerTypeName}) " +
                            $"is unassigned on GameObject '{name}'. Assign a reference in the Inspector or declare it as Option<...>.");
                    }
                    overrides ??= new List<RilsFieldOverride>();
                    RilsValue val = stored.ToRilsValue(schema, runtime, out _);
                    overrides.Add(new RilsFieldOverride(checked((uint)schema.FieldIndex), val));
                    continue;
                }

                if (stored == null || !stored.HasOverride) continue;

                overrides ??= new List<RilsFieldOverride>();
                RilsValue rilsVal = stored.ToRilsValue(schema, runtime, out bool isNone);
                overrides.Add(isNone
                    ? RilsFieldOverride.OptionNone(checked((uint)schema.FieldIndex))
                    : schema.IsOption
                        ? RilsFieldOverride.OptionSome(checked((uint)schema.FieldIndex), rilsVal)
                        : new RilsFieldOverride(checked((uint)schema.FieldIndex), rilsVal));
            }

            return overrides != null ? overrides.ToArray() : Array.Empty<RilsFieldOverride>();
        }

        private void RegisterActiveTickPhases()
        {
            if (_state == null || _methods == null || _program == null || _runtime == null || _destroyed)
            {
                return;
            }
            bool needsManager = _methods.Update.IsValid
                || _methods.FixedUpdate.IsValid
                || _methods.LateUpdate.IsValid;
            if (!needsManager)
            {
                return;
            }
            _runtime.EnsureUpdateManager();
            if (_methods.Update.IsValid)
            {
                _program.RegisterTickPhase(RilsUnityRuntime.TickPhase.Update, this, _state, _methods.Update, _selfValue);
            }
            if (_methods.FixedUpdate.IsValid)
            {
                _program.RegisterTickPhase(RilsUnityRuntime.TickPhase.FixedUpdate, this, _state, _methods.FixedUpdate, _selfValue);
            }
            if (_methods.LateUpdate.IsValid)
            {
                _program.RegisterTickPhase(RilsUnityRuntime.TickPhase.LateUpdate, this, _state, _methods.LateUpdate, _selfValue);
            }
        }

        private void AttachPhysicsRelay()
        {
            if (_physicsRelay != null || gameObject == null) return;
            _physicsRelay = gameObject.AddComponent<RilsPhysicsRelay>();
            _physicsRelay.Bind(this);
        }

        private void InvokeOnDestroy()
        {
            if (_state == null || _methods == null || _program == null || _runtime == null || _destroyed)
            {
                return;
            }
            if (_methods.OnDestroy.IsValid)
            {
                _program.InvokeMethod1(_runtime.Output, this, _state, _methods.OnDestroy, _selfValue, "on_destroy");
            }
        }

        private void ReleaseState()
        {
            _destroyed = true;
            _program?.UnregisterAllTickPhases(this);
            if (_physicsRelay != null)
            {
                _physicsRelay.Unbind();
                if (Application.isPlaying) Destroy(_physicsRelay);
                else DestroyImmediate(_physicsRelay);
                _physicsRelay = null;
            }
            _state?.Dispose();
            _state = null;
            _runtime?.UnregisterBehaviour(this);
            _methods = null;
            _program = null;
            _runtime = null;
        }
    }
}
