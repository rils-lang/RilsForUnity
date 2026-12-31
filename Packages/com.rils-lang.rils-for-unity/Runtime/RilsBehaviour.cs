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

        internal delegate string? RuntimeErrorFormatter(
            string behaviourName,
            string lifecycleHook,
            Exception exception,
            out string? sourcePath,
            out int line);

        internal static RuntimeErrorFormatter? EditorFormatRuntimeError;

        internal static Func<Exception, RilsResolvedStackFrame[]>? EditorResolveStackFrames;

        private string? _lastErrorMessage;
        private string? _lastErrorHook;
        private string? _lastErrorSourcePath;
        private int _lastErrorLine;
        private RilsResolvedStackFrame[]? _lastErrorFrames;

        public RilsEntryAsset? Entry => _entry;

        public string? LastErrorMessage => _lastErrorMessage;

        public string? LastErrorHook => _lastErrorHook;

        public string? LastErrorSourcePath => _lastErrorSourcePath;

        public int LastErrorLine => _lastErrorLine;

        public IReadOnlyList<RilsResolvedStackFrame> LastErrorFrames =>
            _lastErrorFrames ?? Array.Empty<RilsResolvedStackFrame>();

        public void ClearLastError()
        {
            _lastErrorMessage = null;
            _lastErrorHook = null;
            _lastErrorSourcePath = null;
            _lastErrorLine = 0;
            _lastErrorFrames = null;
        }

        /// Queries the full runtime field schema JSON (including private & non-serialized fields)
        /// from the active VM instance for Play Mode debug inspection.
        public bool TryGetRuntimeTypeFieldsJson(out string json)
        {
            json = string.Empty;
            if (!HasLiveState || _program == null || _entry == null) return false;
            string runtimeTypeName = _entry.IsProjectBacked ? _entry.CanonicalTypeName : _entry.EntryId;
            return _program.Instance.TryGetTypeFieldsJson(runtimeTypeName, out json);
        }

        public void ClearAllSerializedFieldOverrides()
        {
            _serializedFields.Clear();
        }

        public IReadOnlyList<RilsSerializedFieldValue> SerializedFields => _serializedFields;

        public bool HasLiveState => !_destroyed && _state != null && !_state.IsDisposed;

        internal bool IsReleased => _destroyed || _state == null;

        internal ulong StateHandle => HasLiveState && _state != null ? _state.RawHandle : 0UL;

        internal RilsValue SelfValue => _selfValue;

        internal RilsUnityRuntime.BehaviourMethodTable? Methods => _methods;

        internal RilsUnityRuntime.LoadedProgram? Program => _program;

        internal RilsScriptValue? State => _state;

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

        /// Reads a live top-level field value from the running Rils instance.
        public bool TryReadLiveField(RilsSerializedFieldSchema schema, RilsSerializedFieldValue target)
        {
            if (schema == null) return false;
            return TryReadLivePath(
                stackalloc RilsPathSegment[] { RilsPathSegment.Field(checked((uint)schema.FieldIndex)) },
                schema,
                target);
        }

        /// Writes a live top-level field value directly into the running Rils instance.
        public bool TryWriteLiveField(RilsSerializedFieldSchema schema, RilsSerializedFieldValue value)
        {
            if (schema == null) return false;
            return TryWriteLivePath(
                stackalloc RilsPathSegment[] { RilsPathSegment.Field(checked((uint)schema.FieldIndex)) },
                schema,
                value);
        }

        /// Reads a live leaf field value at an arbitrary nested struct / Vec element path.
        public bool TryReadLivePath(
            ReadOnlySpan<RilsPathSegment> path,
            RilsSerializedFieldSchema schema,
            RilsSerializedFieldValue target)
        {
            if (schema == null || target == null || !HasLiveState || _runtime == null || _state == null)
            {
                return false;
            }
            try
            {
                RilsValue val = _state.GetPath(path, out RilsFieldPathValueKind kind, out uint enumVar, out int vecLen);
                return RilsSerializedFieldValue.TryPopulateFromPathResult(
                    schema,
                    kind,
                    enumVar,
                    vecLen,
                    val,
                    _runtime.Handles,
                    target);
            }
            catch
            {
                return false;
            }
        }

        /// Writes a live leaf field value at an arbitrary nested struct / Vec element path.
        public bool TryWriteLivePath(
            ReadOnlySpan<RilsPathSegment> path,
            RilsSerializedFieldSchema schema,
            RilsSerializedFieldValue value)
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
                RilsValue rilsVal = value.ToRilsLeafValue(
                    schema,
                    _runtime,
                    out RilsFieldPathValueKind kind,
                    out uint enumVar);
                _state.SetPath(path, kind, enumVariant: enumVar, value: rilsVal);
                return true;
            }
            catch (Exception exception)
            {
                Debug.LogException(exception, this);
                return false;
            }
        }

        /// Reads the live element count of a `Vec<T>` at `path`.
        public bool TryReadLiveVecLength(ReadOnlySpan<RilsPathSegment> path, out int length)
        {
            length = 0;
            if (!HasLiveState || _state == null) return false;
            try
            {
                _state.GetPath(path, out RilsFieldPathValueKind kind, out _, out int vecLen);
                if (kind != RilsFieldPathValueKind.VecLen) return false;
                length = vecLen;
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// Resizes a live `Vec<T>` at `path` in PlayMode (shrinking drops removed elements; growing default-initializes).
        public bool TryResizeLiveVec(ReadOnlySpan<RilsPathSegment> path, int newLength)
        {
            if (newLength < 0 || !HasLiveState || _state == null) return false;
            try
            {
                _state.SetPath(path, RilsFieldPathValueKind.VecLen, vecLen: newLength);
                return true;
            }
            catch (Exception exception)
            {
                Debug.LogException(exception, this);
                return false;
            }
        }

        /// Lazily constructs this behaviour's persistent VM state so cross-script lookups
        /// (`behaviour::get::<T>(go)`) and targeted messages (`events::send`) succeed even if
        /// invoked before Unity's `Awake()` has run on this component.
        internal bool EnsureStateCreated()
        {
            if (HasLiveState) return true;
            if (_destroyed || _entry == null || RilsUnityRuntime.IsShuttingDown) return false;

            try
            {
                if (_runtime == null)
                {
                    _runtime = RilsUnityRuntime.GetOrCreate();
                    _runtime.RegisterBehaviour(this);
                }
                if (_selfValue.Tag != RilsValueTag.HostHandle)
                {
                    _selfValue = RilsValue.From(_runtime.AcquireObjectHandle(gameObject));
                }
                if (_program == null)
                {
                    _program = _runtime.GetOrLoadProgram(_entry);
                }
                string runtimeTypeName = _entry.IsProjectBacked ? _entry.CanonicalTypeName : _entry.EntryId;
                if (_methods == null)
                {
                    _methods = _program.GetOrResolveBehaviourMethods(runtimeTypeName);
                }
                if (_state == null)
                {
                    List<RilsFieldPathOverride> overrides = BuildInitialPathOverrides(_entry, _runtime);
                    _state = _program.Instance.CreateValueWithPathOverrides(runtimeTypeName, overrides);
                    _runtime.RegisterBehaviourHandle(_state.RawHandle, this);
                }
                return HasLiveState;
            }
            catch (Exception exception)
            {
                ReportLifecycleError("init", exception);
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
            if (RilsUnityRuntime.IsShuttingDown || _destroyed) return;

            try
            {
                if (!EnsureStateCreated() || _runtime == null || _program == null || _methods == null || _state == null)
                {
                    return;
                }
                _program.ExecuteOrDefer(
                    _runtime.Output,
                    this,
                    _ =>
                    {
                        if (_destroyed || _runtime == null || _methods == null || _state == null || _awakeCompleted) return;
                        _awakeCompleted = true;

                        using (_runtime.PushActiveBehaviour(this))
                        {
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
                _program.InvokeMethod1(_runtime.Output, _runtime, this, _state, _methods.Start, _selfValue, "start");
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
                _program.InvokeMethod1(_runtime.Output, _runtime, this, _state, _methods.OnEnable, _selfValue, "on_enable");
            }
            if (_started && !_destroyed)
            {
                RegisterActiveTickPhases();
            }
        }

        private void OnDisable()
        {
            _program?.UnregisterAllTickPhases(this);
            _runtime?.EventBus.UnsubscribeBehaviour(this);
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
                    _program.InvokeMethod1(_runtime.Output, _runtime, this, _state, _methods.OnDisable, _selfValue, "on_disable");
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
            _program.InvokeMethod2(_runtime.Output, _runtime, this, _state, method, _selfValue, otherVal, label);
        }

        internal void ReportLifecycleError(string functionName, Exception exception)
        {
            _lastErrorHook = functionName;
            _lastErrorMessage = exception.Message;
            _lastErrorSourcePath = null;
            _lastErrorLine = 0;
            _lastErrorFrames = EditorResolveStackFrames != null
                ? EditorResolveStackFrames(exception)
                : Array.Empty<RilsResolvedStackFrame>();

            RuntimeErrorFormatter? formatter = EditorFormatRuntimeError;
            string? formatted = formatter != null
                ? formatter(name, functionName, exception, out _lastErrorSourcePath, out _lastErrorLine)
                : null;
            RilsDiagnosticsHub.RecordRuntimeError(
                this,
                functionName,
                exception.Message,
                _lastErrorSourcePath,
                _lastErrorLine,
                _lastErrorFrames);
            if (!string.IsNullOrEmpty(formatted))
            {
                Debug.LogError(formatted, this);
            }
            else
            {
                Debug.LogException(
                    new InvalidOperationException(
                        $"Rils lifecycle function '{functionName}' failed for '{name}'.", exception),
                    this);
            }
            if (_disableOnError)
            {
                _program?.UnregisterAllTickPhases(this);
                enabled = false;
            }
        }

        private const int MaxFieldNestingDepth = 8;

        private List<RilsFieldPathOverride> BuildInitialPathOverrides(
            RilsEntryAsset entry,
            RilsUnityRuntime runtime,
            Dictionary<string, RilsSerializedFieldValue>? liveSnapshot = null)
        {
            var overrides = new List<RilsFieldPathOverride>();
            IReadOnlyList<RilsSerializedFieldSchema> schemas = entry.SerializedFields;
            if (schemas == null || schemas.Count == 0)
            {
                return overrides;
            }

            var segments = new List<RilsPathSegment>(4);
            CollectStructOverrides(entry, runtime, schemas, string.Empty, segments, overrides, 0, liveSnapshot);
            return overrides;
        }

        private RilsSerializedFieldValue? FindFieldValue(
            string key,
            Dictionary<string, RilsSerializedFieldValue>? liveSnapshot)
        {
            if (liveSnapshot != null && liveSnapshot.TryGetValue(key, out RilsSerializedFieldValue? snap))
            {
                return snap;
            }
            return FindSerializedField(key);
        }

        private bool HasAnyOverrideWithPrefix(
            string prefix,
            Dictionary<string, RilsSerializedFieldValue>? liveSnapshot)
        {
            if (liveSnapshot != null)
            {
                foreach (KeyValuePair<string, RilsSerializedFieldValue> pair in liveSnapshot)
                {
                    if (pair.Value.HasOverride && pair.Key.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
            return HasAnyOverrideWithPrefix(prefix);
        }

        private void CollectStructOverrides(
            RilsEntryAsset entry,
            RilsUnityRuntime runtime,
            IReadOnlyList<RilsSerializedFieldSchema> schemas,
            string keyPrefix,
            List<RilsPathSegment> segPrefix,
            List<RilsFieldPathOverride> overrides,
            int depth,
            Dictionary<string, RilsSerializedFieldValue>? liveSnapshot = null)
        {
            if (depth > MaxFieldNestingDepth) return;

            for (int i = 0; i < schemas.Count; i++)
            {
                RilsSerializedFieldSchema schema = schemas[i];
                if (schema.Kind == RilsSerializedFieldKind.Unsupported) continue;
                if (schema.EffectiveCollectionKind == RilsCollectionKind.HashMap
                    && schema.KeyKind == RilsSerializedFieldKind.Unsupported)
                {
                    continue;
                }

                string fieldKey = string.IsNullOrEmpty(keyPrefix)
                    ? schema.Name
                    : keyPrefix + "." + schema.Name;

                segPrefix.Add(RilsPathSegment.Field(checked((uint)schema.FieldIndex)));
                try
                {
                    CollectFieldOverrides(entry, runtime, schema, fieldKey, segPrefix, overrides, depth, liveSnapshot);
                }
                finally
                {
                    segPrefix.RemoveAt(segPrefix.Count - 1);
                }
            }
        }

        private void CollectFieldOverrides(
            RilsEntryAsset entry,
            RilsUnityRuntime runtime,
            RilsSerializedFieldSchema schema,
            string fieldKey,
            List<RilsPathSegment> segPrefix,
            List<RilsFieldPathOverride> overrides,
            int depth,
            Dictionary<string, RilsSerializedFieldValue>? liveSnapshot = null)
        {
            if (depth > MaxFieldNestingDepth) return;

            RilsCollectionKind colKind = schema.EffectiveCollectionKind;
            if (colKind != RilsCollectionKind.None)
            {
                RilsSerializedFieldValue? lenStored = FindFieldValue(fieldKey + ".$len", liveSnapshot);
                if (lenStored != null && lenStored.HasOverride)
                {
                    int len = Math.Max(0, lenStored.VecLength);
                    overrides.Add(RilsFieldPathOverride.VecLength(segPrefix.ToArray(), len));
                    RilsSerializedFieldSchema? mapKeySchema = colKind == RilsCollectionKind.HashMap
                        ? schema.CreateMapKeySchema()
                        : null;
                    RilsSerializedFieldSchema? mapValSchema = colKind == RilsCollectionKind.HashMap
                        ? schema.CreateMapValueSchema()
                        : null;

                    for (int elem = 0; elem < len; elem++)
                    {
                        string elemKey = fieldKey + "[" + elem + "]";
                        segPrefix.Add(RilsPathSegment.Element(checked((uint)elem)));
                        try
                        {
                            if (colKind == RilsCollectionKind.HashMap)
                            {
                                segPrefix.Add(RilsPathSegment.Field(0));
                                try
                                {
                                    CollectSingleValueOverrides(entry, runtime, mapKeySchema!, elemKey + ".$k", segPrefix, overrides, depth + 1, liveSnapshot);
                                }
                                finally
                                {
                                    segPrefix.RemoveAt(segPrefix.Count - 1);
                                }

                                segPrefix.Add(RilsPathSegment.Field(1));
                                try
                                {
                                    CollectSingleValueOverrides(entry, runtime, mapValSchema!, elemKey + ".$v", segPrefix, overrides, depth + 1, liveSnapshot);
                                }
                                finally
                                {
                                    segPrefix.RemoveAt(segPrefix.Count - 1);
                                }
                            }
                            else
                            {
                                CollectSingleValueOverrides(entry, runtime, schema, elemKey, segPrefix, overrides, depth + 1, liveSnapshot);
                            }
                        }
                        finally
                        {
                            segPrefix.RemoveAt(segPrefix.Count - 1);
                        }
                    }
                }
                return;
            }

            CollectSingleValueOverrides(entry, runtime, schema, fieldKey, segPrefix, overrides, depth, liveSnapshot);
        }

        private void CollectSingleValueOverrides(
            RilsEntryAsset entry,
            RilsUnityRuntime runtime,
            RilsSerializedFieldSchema schema,
            string key,
            List<RilsPathSegment> segPrefix,
            List<RilsFieldPathOverride> overrides,
            int depth,
            Dictionary<string, RilsSerializedFieldValue>? liveSnapshot = null)
        {
            if (depth > MaxFieldNestingDepth) return;

            if (schema.Kind == RilsSerializedFieldKind.UserStruct)
            {
                RilsSerializedStructSchema? nested = entry.FindNestedStruct(schema.InnerTypeName);
                if (nested != null && nested.Fields != null)
                {
                    CollectStructOverrides(entry, runtime, nested.Fields, key, segPrefix, overrides, depth + 1, liveSnapshot);
                }
                return;
            }

            if (schema.Kind == RilsSerializedFieldKind.UserEnum)
            {
                RilsSerializedFieldValue? storedEnum = FindFieldValue(key, liveSnapshot);
                RilsSerializedEnumSchema? enumSchema = entry.FindNestedEnum(schema.InnerTypeName);
                bool hasStored = storedEnum != null && storedEnum.HasOverride;
                bool isNone = schema.IsOption && (!hasStored || storedEnum!.IsOptionNone);

                if (hasStored)
                {
                    RilsValue evVal = storedEnum!.ToRilsLeafValue(schema, runtime, out RilsFieldPathValueKind evKind, out uint evVar);
                    overrides.Add(new RilsFieldPathOverride(segPrefix.ToArray(), evKind, enumVariant: evVar, value: evVal));
                }

                if (!isNone && enumSchema != null)
                {
                    int activeVariantIdx = hasStored ? Math.Max(0, storedEnum!.EnumVariantIndex) : 0;
                    RilsSerializedEnumVariantSchema? variant = enumSchema.GetVariant(activeVariantIdx);
                    if (variant != null && variant.PayloadFields != null && variant.PayloadFields.Length > 0)
                    {
                        string variantKeyPrefix = key + ".$v" + activeVariantIdx;
                        // Emit variant tag explicitly before child payload overrides if user edited payloads without changing variant 0.
                        if (!hasStored && HasAnyOverrideWithPrefix(variantKeyPrefix + ".", liveSnapshot))
                        {
                            RilsFieldPathValueKind evKind = schema.IsOption
                                ? RilsFieldPathValueKind.OptionSomeEnum
                                : RilsFieldPathValueKind.EnumVariant;
                            overrides.Add(new RilsFieldPathOverride(
                                segPrefix.ToArray(),
                                evKind,
                                enumVariant: checked((uint)activeVariantIdx)));
                        }
                        CollectStructOverrides(
                            entry,
                            runtime,
                            variant.PayloadFields,
                            variantKeyPrefix,
                            segPrefix,
                            overrides,
                            depth + 1,
                            liveSnapshot);
                    }
                }
                return;
            }

            CollectLeafOverride(entry, runtime, schema, key, segPrefix, overrides, liveSnapshot);
        }

        private bool HasAnyOverrideWithPrefix(string prefix)
        {
            for (int i = 0; i < _serializedFields.Count; i++)
            {
                RilsSerializedFieldValue f = _serializedFields[i];
                if (f.HasOverride && f.Name.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private void CollectLeafOverride(
            RilsEntryAsset entry,
            RilsUnityRuntime runtime,
            RilsSerializedFieldSchema schema,
            string key,
            List<RilsPathSegment> segPrefix,
            List<RilsFieldPathOverride> overrides,
            Dictionary<string, RilsSerializedFieldValue>? liveSnapshot = null)
        {
            RilsSerializedFieldValue? stored = FindFieldValue(key, liveSnapshot);
            bool requiredRef = !schema.IsOption && schema.Kind == RilsSerializedFieldKind.UnityObject;
            if (requiredRef)
            {
                if (stored == null || stored.ObjectValue == null)
                {
                    throw new InvalidOperationException(
                        $"Required Rils reference field '{entry.EntryId}.{key}' ({schema.InnerTypeName}) " +
                        $"is unassigned on GameObject '{name}'. Assign a reference in the Inspector or declare it as Option<...>.");
                }
                RilsValue val = stored.ToRilsLeafValue(schema, runtime, out RilsFieldPathValueKind kind, out uint enumVar);
                overrides.Add(new RilsFieldPathOverride(segPrefix.ToArray(), kind, enumVariant: enumVar, value: val));
                return;
            }

            if (stored == null || !stored.HasOverride) return;

            RilsValue leafVal = stored.ToRilsLeafValue(schema, runtime, out RilsFieldPathValueKind leafKind, out uint leafEnum);
            overrides.Add(new RilsFieldPathOverride(segPrefix.ToArray(), leafKind, enumVariant: leafEnum, value: leafVal));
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
                _program.InvokeMethod1(_runtime.Output, _runtime, this, _state, _methods.OnDestroy, _selfValue, "on_destroy");
            }
        }

        private void ReleaseState()
        {
            _destroyed = true;
            _program?.UnregisterAllTickPhases(this);
            _runtime?.EventBus.UnsubscribeBehaviour(this);
            if (_physicsRelay != null)
            {
                _physicsRelay.Unbind();
                if (Application.isPlaying) Destroy(_physicsRelay);
                else DestroyImmediate(_physicsRelay);
                _physicsRelay = null;
            }
            if (_state != null)
            {
                ulong handle = _state.RawHandle;
                if (handle != 0UL)
                {
                    _runtime?.UnregisterBehaviourHandle(handle, this);
                }
                _state.Dispose();
                _state = null;
            }
            _runtime?.UnregisterBehaviour(this);
            _methods = null;
            _program = null;
            _runtime = null;
        }

        /// Clears the last runtime error and re-enables this behaviour if it was disabled on error.
        public void RetryAfterError()
        {
            ClearLastError();
            if (_destroyed) return;
            if (!enabled)
            {
                enabled = true;
            }
            else if (HasLiveState && _started && isActiveAndEnabled)
            {
                RegisterActiveTickPhases();
            }
        }

        /// Captures the full live runtime state (both public and private fields) using the old VM's
        /// live type schema, enabling field-name-based schema evolution across hot-reloads.
        internal RilsHotReloadNode? CaptureSchemaLiveStateSnapshot(
            Dictionary<string, RilsEventTypeSchema?> schemaCache)
        {
            if (!HasLiveState || _entry == null || _state == null || _program == null || _runtime == null)
            {
                return null;
            }
            string runtimeTypeName = _entry.IsProjectBacked ? _entry.CanonicalTypeName : _entry.EntryId;
            RilsEventTypeSchema? schema = RilsHotReloadMigrator.GetOrParseSchema(
                _program.Instance,
                runtimeTypeName,
                schemaCache);
            if (schema == null) return null;
            return RilsHotReloadMigrator.Capture(_state, _runtime.Handles, schema);
        }

        /// Captures all live serialized field values (including nested structs, enums, and collections)
        /// from the running VM instance so PlayMode hot-reload preserves in-memory gameplay state.
        internal Dictionary<string, RilsSerializedFieldValue> CaptureLiveStateSnapshot()
        {
            var snapshot = new Dictionary<string, RilsSerializedFieldValue>(StringComparer.Ordinal);
            if (!HasLiveState || _entry == null || _entry.SerializedFields == null || _entry.SerializedFields.Count == 0)
            {
                return snapshot;
            }
            var segments = new List<RilsPathSegment>(4);
            SnapshotStructFields(_entry, _entry.SerializedFields, string.Empty, segments, snapshot, 0);
            return snapshot;
        }

        private void SnapshotStructFields(
            RilsEntryAsset entry,
            IReadOnlyList<RilsSerializedFieldSchema> schemas,
            string keyPrefix,
            List<RilsPathSegment> segPrefix,
            Dictionary<string, RilsSerializedFieldValue> snapshot,
            int depth)
        {
            if (depth > MaxFieldNestingDepth) return;
            for (int i = 0; i < schemas.Count; i++)
            {
                RilsSerializedFieldSchema schema = schemas[i];
                if (schema.Kind == RilsSerializedFieldKind.Unsupported) continue;
                if (schema.EffectiveCollectionKind == RilsCollectionKind.HashMap
                    && schema.KeyKind == RilsSerializedFieldKind.Unsupported)
                {
                    continue;
                }

                string fieldKey = string.IsNullOrEmpty(keyPrefix)
                    ? schema.Name
                    : keyPrefix + "." + schema.Name;

                segPrefix.Add(RilsPathSegment.Field(checked((uint)schema.FieldIndex)));
                try
                {
                    SnapshotField(entry, schema, fieldKey, segPrefix, snapshot, depth);
                }
                finally
                {
                    segPrefix.RemoveAt(segPrefix.Count - 1);
                }
            }
        }

        private void SnapshotField(
            RilsEntryAsset entry,
            RilsSerializedFieldSchema schema,
            string fieldKey,
            List<RilsPathSegment> segPrefix,
            Dictionary<string, RilsSerializedFieldValue> snapshot,
            int depth)
        {
            if (depth > MaxFieldNestingDepth) return;

            RilsCollectionKind colKind = schema.EffectiveCollectionKind;
            if (colKind != RilsCollectionKind.None)
            {
                if (!TryReadLiveVecLength(segPrefix.ToArray(), out int len)) return;
                snapshot[fieldKey + ".$len"] = new RilsSerializedFieldValue
                {
                    Name = fieldKey + ".$len",
                    HasOverride = true,
                    VecLength = len,
                };
                RilsSerializedFieldSchema? mapKeySchema = colKind == RilsCollectionKind.HashMap
                    ? schema.CreateMapKeySchema()
                    : null;
                RilsSerializedFieldSchema? mapValSchema = colKind == RilsCollectionKind.HashMap
                    ? schema.CreateMapValueSchema()
                    : null;

                for (int elem = 0; elem < len; elem++)
                {
                    string elemKey = fieldKey + "[" + elem + "]";
                    segPrefix.Add(RilsPathSegment.Element(checked((uint)elem)));
                    try
                    {
                        if (colKind == RilsCollectionKind.HashMap)
                        {
                            segPrefix.Add(RilsPathSegment.Field(0));
                            try
                            {
                                SnapshotSingleValue(entry, mapKeySchema!, elemKey + ".$k", segPrefix, snapshot, depth + 1);
                            }
                            finally
                            {
                                segPrefix.RemoveAt(segPrefix.Count - 1);
                            }
                            segPrefix.Add(RilsPathSegment.Field(1));
                            try
                            {
                                SnapshotSingleValue(entry, mapValSchema!, elemKey + ".$v", segPrefix, snapshot, depth + 1);
                            }
                            finally
                            {
                                segPrefix.RemoveAt(segPrefix.Count - 1);
                            }
                        }
                        else
                        {
                            SnapshotSingleValue(entry, schema, elemKey, segPrefix, snapshot, depth + 1);
                        }
                    }
                    finally
                    {
                        segPrefix.RemoveAt(segPrefix.Count - 1);
                    }
                }
                return;
            }

            SnapshotSingleValue(entry, schema, fieldKey, segPrefix, snapshot, depth);
        }

        private void SnapshotSingleValue(
            RilsEntryAsset entry,
            RilsSerializedFieldSchema schema,
            string key,
            List<RilsPathSegment> segPrefix,
            Dictionary<string, RilsSerializedFieldValue> snapshot,
            int depth)
        {
            if (depth > MaxFieldNestingDepth) return;

            if (schema.Kind == RilsSerializedFieldKind.UserStruct)
            {
                RilsSerializedStructSchema? nested = entry.FindNestedStruct(schema.InnerTypeName);
                if (nested != null && nested.Fields != null)
                {
                    SnapshotStructFields(entry, nested.Fields, key, segPrefix, snapshot, depth + 1);
                }
                return;
            }

            var captured = new RilsSerializedFieldValue { Name = key };
            if (!TryReadLivePath(segPrefix.ToArray(), schema, captured))
            {
                return;
            }
            captured.HasOverride = true;
            snapshot[key] = captured;

            if (schema.Kind == RilsSerializedFieldKind.UserEnum && !(schema.IsOption && captured.IsOptionNone))
            {
                RilsSerializedEnumSchema? enumSchema = entry.FindNestedEnum(schema.InnerTypeName);
                RilsSerializedEnumVariantSchema? variant = enumSchema?.GetVariant(Math.Max(0, captured.EnumVariantIndex));
                if (variant != null && variant.PayloadFields != null && variant.PayloadFields.Length > 0)
                {
                    SnapshotStructFields(
                        entry,
                        variant.PayloadFields,
                        key + ".$v" + Math.Max(0, captured.EnumVariantIndex),
                        segPrefix,
                        snapshot,
                        depth + 1);
                }
            }
        }

        /// Detaches this behaviour from the old VM session before a PlayMode hot-reload
        /// without destroying the Unity component or invoking `on_destroy`.
        internal void DetachForHotReload()
        {
            _program?.UnregisterAllTickPhases(this);
            _runtime?.EventBus.UnsubscribeBehaviour(this);
            if (_state != null)
            {
                ulong handle = _state.RawHandle;
                if (handle != 0UL)
                {
                    _runtime?.UnregisterBehaviourHandle(handle, this);
                }
                _state.Dispose();
                _state = null;
            }
            _runtime?.UnregisterBehaviour(this);
            _selfValue = default;
            _methods = null;
            _program = null;
            _runtime = null;
        }

        /// Rebinds this behaviour onto a freshly hot-reloaded `RilsUnityRuntime` and restores
        /// its previously captured live field values by field name against the new VM's live schema.
        internal bool ReattachAfterHotReload(
            RilsUnityRuntime newRuntime,
            RilsHotReloadNode? schemaSnapshot,
            Dictionary<string, RilsSerializedFieldValue>? legacySnapshot,
            Dictionary<string, RilsEventTypeSchema?> newSchemaCache)
        {
            if (_destroyed || _entry == null || newRuntime == null) return false;

            try
            {
                ClearLastError();
                _runtime = newRuntime;
                _runtime.RegisterBehaviour(this);
                _selfValue = RilsValue.From(_runtime.AcquireObjectHandle(gameObject));
                _program = _runtime.GetOrLoadProgram(_entry);
                string runtimeTypeName = _entry.IsProjectBacked ? _entry.CanonicalTypeName : _entry.EntryId;
                _methods = _program.GetOrResolveBehaviourMethods(runtimeTypeName);

                List<RilsFieldPathOverride> overrides;
                RilsEventTypeSchema? newSchema = schemaSnapshot != null
                    ? RilsHotReloadMigrator.GetOrParseSchema(_program.Instance, runtimeTypeName, newSchemaCache)
                    : null;
                if (schemaSnapshot != null && newSchema != null)
                {
                    overrides = RilsHotReloadMigrator.BuildMigrationOverrides(
                        schemaSnapshot,
                        newSchema,
                        _runtime.Handles);
                }
                else
                {
                    overrides = BuildInitialPathOverrides(_entry, _runtime, legacySnapshot);
                }

                _state = _program.Instance.CreateValueWithPathOverrides(runtimeTypeName, overrides);
                _runtime.RegisterBehaviourHandle(_state.RawHandle, this);

                if (_methods.HasAnyPhysicsHook && _physicsRelay == null)
                {
                    AttachPhysicsRelay();
                }

                if (_started && isActiveAndEnabled)
                {
                    RegisterActiveTickPhases();
                }
                return HasLiveState;
            }
            catch (Exception exception)
            {
                ReportLifecycleError("hot_reload", exception);
                return false;
            }
        }
    }
}
