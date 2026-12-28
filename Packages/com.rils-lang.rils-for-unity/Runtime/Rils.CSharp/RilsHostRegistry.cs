#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace Rils.CSharp
{
    /// Zero-GC host function handler receiving stack-allocated arguments via `ReadOnlySpan<RilsValue>`.
    public delegate RilsValue RilsSpanHostHandler(ReadOnlySpan<RilsValue> arguments);

    /// Zero-copy, zero-GC-write-barrier host function handler receiving a direct unmanaged view
    /// over native ABI arguments (`NativeValue*` reinterpreted as `ReadOnlySpan<RilsRawValue>`).
    public delegate RilsRawValue RilsRawHostHandler(ReadOnlySpan<RilsRawValue> arguments);

    /// Describes one scalar host function exposed to Rils.
    public sealed class RilsHostFunction
    {
        private readonly RilsValueTag[] _parameterTags;

        public RilsHostFunction(
            RilsHostFunctionDescriptor descriptor,
            Func<RilsValue[], RilsValue> handler)
        {
            Descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
            Handler = handler ?? throw new ArgumentNullException(nameof(handler));
            _parameterTags = CreateTags(descriptor);
        }

        private RilsHostFunction(
            RilsHostFunctionDescriptor descriptor,
            RilsSpanHostHandler spanHandler)
        {
            Descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
            SpanHandler = spanHandler ?? throw new ArgumentNullException(nameof(spanHandler));
            _parameterTags = CreateTags(descriptor);
        }

        private RilsHostFunction(
            RilsHostFunctionDescriptor descriptor,
            RilsRawHostHandler rawHandler)
        {
            Descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
            RawHandler = rawHandler ?? throw new ArgumentNullException(nameof(rawHandler));
            _parameterTags = CreateTags(descriptor);
        }

        /// Creates a zero-GC host function whose arguments are passed on the stack as `ReadOnlySpan<RilsValue>`.
        public static RilsHostFunction FromSpan(
            RilsHostFunctionDescriptor descriptor,
            RilsSpanHostHandler handler) =>
            new RilsHostFunction(descriptor, handler);

        /// Creates a zero-copy host function receiving unmanaged `ReadOnlySpan<RilsRawValue>` directly
        /// over the native ABI buffer with zero copying and zero managed GC write barriers.
        public static RilsHostFunction FromRaw(
            RilsHostFunctionDescriptor descriptor,
            RilsRawHostHandler handler) =>
            new RilsHostFunction(descriptor, handler);

        public RilsHostFunction(
            ulong functionId,
            string name,
            string capability,
            RilsValueTag returnTag,
            IReadOnlyList<RilsValueTag> parameterTags,
            Func<RilsValue[], RilsValue> handler)
        {
            if (functionId == 0) throw new ArgumentOutOfRangeException(nameof(functionId));
            if (parameterTags == null) throw new ArgumentNullException(nameof(parameterTags));
            RilsHostParameter[] parameters = CreateParameters(parameterTags);
            Descriptor = new RilsHostFunctionDescriptor(
                functionId,
                name,
                capability,
                new RilsHostParameter(returnTag),
                parameters);
            _parameterTags = CreateTags(Descriptor);
            Handler = handler ?? throw new ArgumentNullException(nameof(handler));
        }

        public RilsHostFunction(
            ulong functionId,
            string name,
            string capability,
            RilsHostParameter returnParameter,
            IReadOnlyList<RilsHostParameter> parameters,
            Func<RilsValue[], RilsValue> handler,
            RilsHostThreadPolicy threadPolicy = RilsHostThreadPolicy.MainThreadOnly,
            RilsHostReceiver receiver = RilsHostReceiver.None)
        {
            if (functionId == 0) throw new ArgumentOutOfRangeException(nameof(functionId));
            Descriptor = new RilsHostFunctionDescriptor(
                functionId,
                name,
                capability,
                returnParameter,
                parameters,
                threadPolicy,
                receiver);
            _parameterTags = CreateTags(Descriptor);
            Handler = handler ?? throw new ArgumentNullException(nameof(handler));
        }

        public RilsHostFunctionDescriptor Descriptor { get; }
        public ulong FunctionId => Descriptor.FunctionId;
        public string Name => Descriptor.Name;
        public string Capability => Descriptor.Capability;
        public RilsValueTag ReturnTag => Descriptor.ReturnParameter.Tag;
        public IReadOnlyList<RilsValueTag> ParameterTags => _parameterTags;
        internal RilsValueTag[] ParameterTagsArray => _parameterTags;
        public IReadOnlyList<RilsHostParameter> Parameters => Descriptor.Parameters;
        public RilsHostTransferMode ReturnTransferMode => Descriptor.ReturnParameter.TransferMode;
        public RilsHostThreadPolicy ThreadPolicy => Descriptor.ThreadPolicy;
        public RilsHostReceiver Receiver => Descriptor.Receiver;
        internal Func<RilsValue[], RilsValue>? Handler { get; }
        internal RilsSpanHostHandler? SpanHandler { get; }
        internal RilsRawHostHandler? RawHandler { get; }

        private static RilsHostParameter[] CreateParameters(IReadOnlyList<RilsValueTag> tags)
        {
            var parameters = new RilsHostParameter[tags.Count];
            for (int index = 0; index < parameters.Length; index++)
            {
                parameters[index] = new RilsHostParameter(tags[index]);
            }
            return parameters;
        }

        private static RilsValueTag[] CreateTags(RilsHostFunctionDescriptor descriptor)
        {
            int regularCount = descriptor.Parameters.Count;
            int typeParamCount = descriptor.DispatchMode == RilsHostGenericDispatchMode.TypeErased
                ? descriptor.TypeParameters.Count
                : 0;
            var tags = new RilsValueTag[regularCount + typeParamCount];
            for (int index = 0; index < regularCount; index++) tags[index] = descriptor.Parameters[index].Tag;
            for (int index = 0; index < typeParamCount; index++) tags[regularCount + index] = RilsValueTag.U64;
            return tags;
        }
    }

    /// Minimal synchronous scalar bridge for the Unity prototype.
    /// Registration must finish before the runtime is frozen or a module is created.
    public sealed unsafe class RilsHostRegistry : IDisposable
    {
        private struct FastDispatchSlot
        {
            public ulong FunctionId;
            public RilsRawHostHandler? RawHandler;
            public RilsSpanHostHandler? SpanHandler;
            public Func<RilsValue[], RilsValue>? LegacyHandler;
            public RilsValueTag[]? ParameterTags;
            public int ParameterCount;
            public RilsValueTag ReturnTag;
            public bool ReturnOptionalValue;
            public RilsHostThreadPolicy ThreadPolicy;
        }

        private static bool IsOptionalNonHandleReturn(RilsHostFunction fn)
        {
            string? logical = fn.Descriptor.ReturnParameter.LogicalTypeName;
            return fn.ReturnTag != RilsValueTag.HostHandle &&
                logical != null &&
                logical.StartsWith("Option<", StringComparison.Ordinal) &&
                logical.EndsWith(">", StringComparison.Ordinal);
        }

        private static readonly NativeHostDispatcher Dispatcher = Dispatch;
        private static readonly NativeHostSlotDispatcher SlotDispatcher = DispatchSlot;
        private static readonly object s_registryLock = new object();
        private static RilsHostRegistry?[] s_registries = new RilsHostRegistry?[16];

        private readonly RilsRuntime _runtime;
        private readonly Dictionary<ulong, RilsHostFunction> _functions =
            new Dictionary<ulong, RilsHostFunction>();
        private readonly HashSet<ulong>? _predeclaredFunctionIds;
        private readonly HashSet<string>? _predeclaredTypeNames;
        private FastDispatchSlot[]? _fastTable;
        private ulong _fastMask;
        private FastDispatchSlot[]? _denseSlots;
        // Reusable non-reentrant main-thread argument buffer for zero-GC `FromSpan` host dispatch.
        private readonly RilsValue[] _dispatchBuffer = new RilsValue[16];
        private readonly GCHandle _selfHandle;
        private readonly int _registryIndex;
        private bool _frozen;
        private bool _disposed;
        private readonly int _ownerThreadId;

        public RilsHostRegistry(RilsRuntime runtime)
        {
            _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
            _ownerThreadId = Environment.CurrentManagedThreadId;
            _selfHandle = GCHandle.Alloc(this, GCHandleType.Normal);
            _registryIndex = RegisterActiveRegistry(this);
            NativeInterop.Check(NativeMethods.RuntimeSetHostDispatcher(
                _runtime.Handle,
                Dispatcher,
                GCHandle.ToIntPtr(_selfHandle)));
            NativeInterop.Check(NativeMethods.RuntimeSetHostSlotDispatcher(
                _runtime.Handle,
                SlotDispatcher,
                (IntPtr)_registryIndex));
            (_predeclaredFunctionIds, _predeclaredTypeNames) = ReadPredeclaredManifest(_runtime);
        }

        private static int RegisterActiveRegistry(RilsHostRegistry registry)
        {
            lock (s_registryLock)
            {
                RilsHostRegistry?[] table = s_registries;
                for (int i = 1; i < table.Length; i++)
                {
                    if (table[i] == null)
                    {
                        table[i] = registry;
                        return i;
                    }
                }
                int oldLen = table.Length;
                var grown = new RilsHostRegistry?[oldLen * 2];
                Array.Copy(table, grown, oldLen);
                grown[oldLen] = registry;
                s_registries = grown;
                return oldLen;
            }
        }

        private static void UnregisterActiveRegistry(int index, RilsHostRegistry registry)
        {
            if (index <= 0) return;
            lock (s_registryLock)
            {
                RilsHostRegistry?[] table = s_registries;
                if ((uint)index < (uint)table.Length && ReferenceEquals(table[index], registry))
                {
                    table[index] = null;
                }
            }
        }

        private static (HashSet<ulong>?, HashSet<string>?) ReadPredeclaredManifest(RilsRuntime runtime)
        {
            ulong handle = runtime.Handle;
            HashSet<ulong>? functionIds = null;
            NativeInterop.Check(NativeMethods.RuntimeDeclaredFunctionIdCount(handle, out UIntPtr fnCountNative));
            int fnCount = checked((int)fnCountNative.ToUInt64());
            if (fnCount > 0)
            {
                var ids = new ulong[fnCount];
                fixed (ulong* ptr = ids)
                {
                    NativeInterop.Check(NativeMethods.RuntimeWriteDeclaredFunctionIds(
                        handle,
                        ptr,
                        new UIntPtr(checked((uint)ids.Length)),
                        out UIntPtr written));
                    int count = checked((int)written.ToUInt64());
                    functionIds = new HashSet<ulong>(count);
                    for (int i = 0; i < count; i++)
                    {
                        functionIds.Add(ids[i]);
                    }
                }
            }

            HashSet<string>? typeNames = null;
            NativeInterop.Check(NativeMethods.RuntimeDeclaredTypeNamesSize(handle, out UIntPtr typeBytesNative));
            int typeBytesLen = checked((int)typeBytesNative.ToUInt64());
            if (typeBytesLen > 0)
            {
                var bytes = new byte[typeBytesLen];
                fixed (byte* ptr = bytes)
                {
                    NativeInterop.Check(NativeMethods.RuntimeWriteDeclaredTypeNames(
                        handle,
                        ptr,
                        new UIntPtr(checked((uint)bytes.Length)),
                        out UIntPtr written));
                    string joined = Encoding.UTF8.GetString(bytes, 0, checked((int)written.ToUInt64()));
                    string[] split = joined.Split('\n');
                    typeNames = new HashSet<string>(split.Length, StringComparer.Ordinal);
                    for (int i = 0; i < split.Length; i++)
                    {
                        if (split[i].Length > 0) typeNames.Add(split[i]);
                    }
                }
            }

            return (functionIds, typeNames);
        }

        public void Register(RilsHostFunction function)
        {
            EnsureOpen();
            if (function == null) throw new ArgumentNullException(nameof(function));
            if (_frozen) throw new InvalidOperationException("The Rils host registry is already frozen.");
            if (_functions.ContainsKey(function.FunctionId))
            {
                throw new InvalidOperationException(
                    $"A host function with ID {function.FunctionId} is already registered.");
            }
            if (function.ThreadPolicy == RilsHostThreadPolicy.ScheduleToMainThread)
            {
                throw new NotSupportedException(
                    "Main-thread scheduling is not enabled by the synchronous host bridge yet.");
            }
            if (_predeclaredFunctionIds == null || !_predeclaredFunctionIds.Contains(function.FunctionId))
            {
                try
                {
                    RilsHostDeclarationInterop.Register(_runtime, function.Descriptor);
                }
                catch (RilsException exception) when (
                    exception.Message.IndexOf("already declared", StringComparison.Ordinal) >= 0)
                {
                    // The declaration came from a registered manifest fragment;
                    // retain the managed callback for dispatch.
                }
            }
            _functions.Add(function.FunctionId, function);
        }

        public void Register(RilsHostTypeDescriptor type)
        {
            EnsureOpen();
            if (type == null) throw new ArgumentNullException(nameof(type));
            if (_frozen) throw new InvalidOperationException("The Rils host registry is already frozen.");
            if (_predeclaredTypeNames != null && _predeclaredTypeNames.Contains(type.Name))
            {
                return;
            }
            RilsHostDeclarationInterop.Register(_runtime, type);
        }

        public void AllowCapability(string capability)
        {
            EnsureOpen();
            if (capability == null) throw new ArgumentNullException(nameof(capability));
            byte[] bytes = Encoding.UTF8.GetBytes(capability);
            fixed (byte* pointer = bytes)
            {
                NativeInterop.Check(NativeMethods.RuntimeAllowCapability(
                    _runtime.Handle,
                    NativeInterop.Slice(pointer, bytes.Length)));
            }
        }

        public void DenyCapability(string capability)
        {
            EnsureOpen();
            if (capability == null) throw new ArgumentNullException(nameof(capability));
            byte[] bytes = Encoding.UTF8.GetBytes(capability);
            fixed (byte* pointer = bytes)
            {
                NativeInterop.Check(NativeMethods.RuntimeDenyCapability(
                    _runtime.Handle,
                    NativeInterop.Slice(pointer, bytes.Length)));
            }
        }

        public IReadOnlyCollection<RilsHostFunction> RegisteredFunctions => _functions.Values;

        public bool ContainsFunctionId(ulong functionId) => _functions.ContainsKey(functionId);

        /// Binds an already-registered host function to a zero-FFI native intrinsic.
        public void BindIntrinsic(ulong functionId, RilsHostIntrinsic intrinsic)
        {
            EnsureOpen();
            if (_frozen) throw new InvalidOperationException("The Rils host registry is already frozen.");
            NativeInterop.Check(NativeMethods.RuntimeBindHostIntrinsic(
                _runtime.Handle,
                functionId,
                (uint)intrinsic));
        }

        /// Attempts to bind an already-registered host function to a zero-FFI native intrinsic,
        /// returning false if the signature or inline value layout does not match.
        public bool TryBindIntrinsic(ulong functionId, RilsHostIntrinsic intrinsic)
        {
            EnsureOpen();
            if (_frozen) return false;
            return NativeMethods.RuntimeBindHostIntrinsic(
                _runtime.Handle,
                functionId,
                (uint)intrinsic) == (int)RilsStatus.Ok;
        }

        /// Registers constant-argument string-to-ID rewrite rules before the registry is frozen.
        public void RegisterConstArgRewrites(IReadOnlyList<RilsHostConstArgRewrite> rewrites)
        {
            EnsureOpen();
            if (rewrites == null) throw new ArgumentNullException(nameof(rewrites));
            if (_frozen) throw new InvalidOperationException("The Rils host registry is already frozen.");
            if (rewrites.Count == 0) return;
            RilsHostDeclarationInterop.RegisterConstArgRewrites(_runtime, rewrites);
        }

        /// Registers declarative host call fusion rules before the registry is frozen.
        public void RegisterCallFusions(IReadOnlyList<RilsHostCallFusionRule> rules)
        {
            EnsureOpen();
            if (rules == null) throw new ArgumentNullException(nameof(rules));
            if (_frozen) throw new InvalidOperationException("The Rils host registry is already frozen.");
            if (rules.Count == 0) return;
            RilsHostDeclarationInterop.RegisterCallFusions(_runtime, rules);
        }

        public void Freeze()
        {
            EnsureOpen();
            BuildFastDispatchTable();
            NativeInterop.Check(NativeMethods.RuntimeFreezeHostRegistry(_runtime.Handle));
            _frozen = true;
        }

        private void BuildFastDispatchTable()
        {
            int count = _functions.Count;
            if (count == 0)
            {
                _fastTable = null;
                _fastMask = 0;
                _denseSlots = null;
                return;
            }
            int capacity = 16;
            int minCapacity = count * 2;
            while (capacity < minCapacity) capacity <<= 1;
            var table = new FastDispatchSlot[capacity];
            var dense = new FastDispatchSlot[count];
            var functionIds = new ulong[count];
            var slotIndices = new uint[count];
            ulong mask = (ulong)(capacity - 1);
            int denseIdx = 0;
            foreach (KeyValuePair<ulong, RilsHostFunction> pair in _functions)
            {
                ulong id = pair.Key;
                RilsHostFunction fn = pair.Value;
                ulong idx = id & mask;
                while (table[idx].FunctionId != 0)
                {
                    idx = (idx + 1) & mask;
                }
                RilsValueTag[] tags = fn.ParameterTagsArray;
                var slot = new FastDispatchSlot
                {
                    FunctionId = id,
                    RawHandler = fn.RawHandler,
                    SpanHandler = fn.SpanHandler,
                    LegacyHandler = fn.Handler,
                    ParameterTags = tags,
                    ParameterCount = tags.Length,
                    ReturnTag = fn.ReturnTag,
                    ReturnOptionalValue = IsOptionalNonHandleReturn(fn),
                    ThreadPolicy = fn.ThreadPolicy,
                };
                table[idx] = slot;
                dense[denseIdx] = slot;
                functionIds[denseIdx] = id;
                slotIndices[denseIdx] = (uint)denseIdx;
                denseIdx++;
            }
            _fastTable = table;
            _fastMask = mask;
            _denseSlots = dense;
            fixed (ulong* idsPtr = functionIds)
            fixed (uint* slotsPtr = slotIndices)
            {
                NativeInterop.Check(NativeMethods.RuntimeBindHostDispatchSlots(
                    _runtime.Handle,
                    idsPtr,
                    slotsPtr,
                    new UIntPtr(checked((uint)count))));
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            if (_frozen && !_runtime.IsDisposed)
            {
                throw new InvalidOperationException(
                    "A frozen host registry must be disposed after its RilsRuntime.");
            }
            if (!_runtime.IsDisposed && !_frozen)
            {
                NativeInterop.Check(NativeMethods.RuntimeSetHostDispatcher(
                    _runtime.Handle,
                    null!,
                    IntPtr.Zero));
                NativeInterop.Check(NativeMethods.RuntimeSetHostSlotDispatcher(
                    _runtime.Handle,
                    null!,
                    IntPtr.Zero));
            }
            UnregisterActiveRegistry(_registryIndex, this);
            _selfHandle.Free();
            _disposed = true;
        }

        private void EnsureOpen()
        {
            _runtime.EnsureUsable();
            if (_disposed) throw new ObjectDisposedException(nameof(RilsHostRegistry));
        }

        private static int DispatchSlot(
            IntPtr userData,
            uint slotIndex,
            NativeValue* arguments,
            UIntPtr argumentCount,
            NativeValue* outValue,
            NativeSlice* outError)
        {
            int registryIndex = (int)userData;
            RilsHostRegistry?[] registries = s_registries;
            if ((uint)registryIndex >= (uint)registries.Length)
            {
                return (int)RilsStatus.InvalidHandle;
            }
            RilsHostRegistry? registry = registries[registryIndex];
            if (registry == null)
            {
                return (int)RilsStatus.InvalidHandle;
            }
            FastDispatchSlot[]? denseSlots = registry._denseSlots;
            if (denseSlots == null || slotIndex >= (uint)denseSlots.Length)
            {
                return (int)RilsStatus.InvalidArgument;
            }
            ref FastDispatchSlot slot = ref denseSlots[slotIndex];
            RilsRawHostHandler? rawHandler = slot.RawHandler;
            if (rawHandler != null)
            {
                try
                {
                    // `RilsRuntime` and native `STATE` are strictly pinned to `_ownerThreadId`,
                    // so synchronous callbacks from Rust are guaranteed to run on `_ownerThreadId`.
                    RilsRawValue rawResult = rawHandler(
                        new ReadOnlySpan<RilsRawValue>(arguments, slot.ParameterCount));
                    if (rawResult.Tag != slot.ReturnTag &&
                        !(slot.ReturnOptionalValue && rawResult.Tag == RilsValueTag.Unit && rawResult.Low == 0 && rawResult.High == 0))
                    {
                        return (int)RilsStatus.InvalidArgument;
                    }
                    *outValue = rawResult.ToNative();
                    return (int)RilsStatus.Ok;
                }
                catch
                {
                    if (outError != null) *outError = default;
                    return (int)RilsStatus.ExecutionError;
                }
            }
            return registry.DispatchFast(ref slot, arguments, argumentCount, outValue, outError);
        }

        private static int Dispatch(
            IntPtr userData,
            ulong functionId,
            NativeValue* arguments,
            UIntPtr argumentCount,
            NativeValue* outValue,
            NativeSlice* outError)
        {
            if (userData == IntPtr.Zero || arguments == null || outValue == null)
            {
                return (int)RilsStatus.InvalidArgument;
            }
            var handle = GCHandle.FromIntPtr(userData);
            if (!(handle.Target is RilsHostRegistry registry))
            {
                return (int)RilsStatus.InvalidHandle;
            }
            return registry.Dispatch(functionId, arguments, argumentCount, outValue, outError);
        }

        private int Dispatch(
            ulong functionId,
            NativeValue* arguments,
            UIntPtr argumentCount,
            NativeValue* outValue,
            NativeSlice* outError)
        {
            FastDispatchSlot[]? fastTable = _fastTable;
            if (fastTable != null)
            {
                ulong mask = _fastMask;
                ulong idx = functionId & mask;
                while (true)
                {
                    ulong slotId = fastTable[idx].FunctionId;
                    if (slotId == functionId)
                    {
                        return DispatchFast(
                            ref fastTable[idx],
                            arguments,
                            argumentCount,
                            outValue,
                            outError);
                    }
                    if (slotId == 0)
                    {
                        return (int)RilsStatus.InvalidArgument;
                    }
                    idx = (idx + 1) & mask;
                }
            }

            if (!_functions.TryGetValue(functionId, out RilsHostFunction? function))
            {
                return (int)RilsStatus.InvalidArgument;
            }
            var slot = new FastDispatchSlot
            {
                FunctionId = functionId,
                RawHandler = function.RawHandler,
                SpanHandler = function.SpanHandler,
                LegacyHandler = function.Handler,
                ParameterTags = function.ParameterTagsArray,
                ParameterCount = function.ParameterTagsArray.Length,
                ReturnTag = function.ReturnTag,
                ReturnOptionalValue = IsOptionalNonHandleReturn(function),
                ThreadPolicy = function.ThreadPolicy,
            };
            return DispatchFast(ref slot, arguments, argumentCount, outValue, outError);
        }

        private int DispatchFast(
            ref FastDispatchSlot slot,
            NativeValue* arguments,
            UIntPtr argumentCount,
            NativeValue* outValue,
            NativeSlice* outError)
        {
            if (slot.ThreadPolicy == RilsHostThreadPolicy.MainThreadOnly &&
                Environment.CurrentManagedThreadId != _ownerThreadId)
            {
                if (outError != null) *outError = default;
                return (int)RilsStatus.ExecutionError;
            }
            ulong count = argumentCount.ToUInt64();
            if (count != (ulong)slot.ParameterCount)
            {
                return (int)RilsStatus.InvalidArgument;
            }

            int argCount = slot.ParameterCount;
            try
            {
                if (slot.RawHandler != null)
                {
                    // Zero-copy, zero-write-barrier direct view over native `NativeValue*`.
                    var rawArgs = new ReadOnlySpan<RilsRawValue>(arguments, argCount);
                    RilsRawValue rawResult = slot.RawHandler(rawArgs);
                    if (rawResult.Tag != slot.ReturnTag &&
                        !(slot.ReturnOptionalValue && rawResult.Tag == RilsValueTag.Unit && rawResult.Low == 0 && rawResult.High == 0))
                    {
                        return (int)RilsStatus.InvalidArgument;
                    }
                    *outValue = rawResult.ToNative();
                    return (int)RilsStatus.Ok;
                }

                RilsValueTag[] parameterTags = slot.ParameterTags!;
                RilsValue result;
                if (slot.SpanHandler != null)
                {
                    RilsValue[] buffer = argCount <= _dispatchBuffer.Length
                        ? _dispatchBuffer
                        : new RilsValue[argCount];
                    bool clearStrings = false;
                    for (int index = 0; index < argCount; index++)
                    {
                        RilsValueTag tag = arguments[index].Tag;
                        if (tag != parameterTags[index])
                        {
                            return (int)RilsStatus.InvalidArgument;
                        }
                        if (tag == RilsValueTag.String || tag == RilsValueTag.StrRef)
                        {
                            clearStrings = true;
                        }
                        buffer[index] = RilsValue.FromNative(arguments[index]);
                    }
                    try
                    {
                        result = slot.SpanHandler(new ReadOnlySpan<RilsValue>(buffer, 0, argCount));
                    }
                    finally
                    {
                        if (clearStrings && ReferenceEquals(buffer, _dispatchBuffer))
                        {
                            Array.Clear(buffer, 0, argCount);
                        }
                    }
                }
                else
                {
                    var values = argCount == 0 ? Array.Empty<RilsValue>() : new RilsValue[argCount];
                    for (int index = 0; index < argCount; index++)
                    {
                        if (arguments[index].Tag != parameterTags[index])
                        {
                            return (int)RilsStatus.InvalidArgument;
                        }
                        values[index] = RilsValue.FromNative(arguments[index]);
                    }
                    result = slot.LegacyHandler!(values);
                }

                if (result.Tag != slot.ReturnTag &&
                    !(slot.ReturnOptionalValue && result.Tag == RilsValueTag.Unit))
                {
                    return (int)RilsStatus.InvalidArgument;
                }
                *outValue = result.ToNative();
                return (int)RilsStatus.Ok;
            }
            catch
            {
                // The prototype deliberately returns a generic status. A later ABI revision
                // will add an owned error-buffer protocol for managed exception messages.
                if (outError != null) *outError = default;
                return (int)RilsStatus.ExecutionError;
            }
        }
    }

    internal static unsafe class RilsHostDeclarationInterop
    {
        internal static void Register(RilsRuntime runtime, RilsHostTypeDescriptor type)
        {
            byte[] name = Encoding.UTF8.GetBytes(type.Name);
            byte[] baseType = type.BaseTypeName == null
                ? Array.Empty<byte>()
                : Encoding.UTF8.GetBytes(type.BaseTypeName);
            byte[] valueLayout = type.ValueLayoutName == null
                ? Array.Empty<byte>()
                : Encoding.UTF8.GetBytes(type.ValueLayoutName);
            var variantNames = new byte[type.EnumVariants.Count][];
            var variantPins = new GCHandle[type.EnumVariants.Count];
            NativeHostEnumVariant* variants =
                stackalloc NativeHostEnumVariant[Math.Max(type.EnumVariants.Count, 1)];
            try
            {
                for (int index = 0; index < type.EnumVariants.Count; index++)
                {
                    RilsHostEnumVariantDescriptor variant = type.EnumVariants[index];
                    variantNames[index] = Encoding.UTF8.GetBytes(variant.Name);
                    variantPins[index] = GCHandle.Alloc(variantNames[index], GCHandleType.Pinned);
                    variants[index] = new NativeHostEnumVariant
                    {
                        Name = NativeInterop.Slice(
                            (byte*)variantPins[index].AddrOfPinnedObject(),
                            variantNames[index].Length),
                        RawLow = variant.RawLow,
                        RawHigh = variant.RawHigh,
                    };
                }
                fixed (byte* namePointer = name)
                fixed (byte* baseTypePointer = baseType)
                fixed (byte* valueLayoutPointer = valueLayout)
                {
                    var native = new NativeHostTypeV3
                    {
                        Name = NativeInterop.Slice(namePointer, name.Length),
                        BaseType = NativeInterop.Slice(baseTypePointer, baseType.Length),
                        ValueLayout = NativeInterop.Slice(valueLayoutPointer, valueLayout.Length),
                        EnumVariants = variants,
                        EnumVariantCount = new UIntPtr(checked((uint)type.EnumVariants.Count)),
                        TransportTag = type.TransportTag,
                        Kind = type.Kind,
                        EnumFlags = type.IsFlagsEnum ? 1U : 0U,
                    };
                    NativeInterop.Check(NativeMethods.RuntimeRegisterHostTypesV3(
                        runtime.Handle,
                        &native,
                        new UIntPtr(1)));
                }
            }
            finally
            {
                for (int index = 0; index < variantPins.Length; index++)
                {
                    if (variantPins[index].IsAllocated) variantPins[index].Free();
                }
            }
        }

        internal static void RegisterConstArgRewrites(
            RilsRuntime runtime,
            IReadOnlyList<RilsHostConstArgRewrite> rewrites)
        {
            if (rewrites.Count == 0) return;
            var native = new NativeHostConstArgRewrite[rewrites.Count];
            for (int i = 0; i < rewrites.Count; i++)
            {
                RilsHostConstArgRewrite rule = rewrites[i];
                native[i] = new NativeHostConstArgRewrite
                {
                    SourceFunctionId = rule.SourceFunctionId,
                    TargetFunctionId = rule.TargetFunctionId,
                    ResolverFunctionId = rule.ResolverFunctionId,
                    ArgIndex = rule.ArgIndex,
                };
            }
            fixed (NativeHostConstArgRewrite* ptr = native)
            {
                NativeInterop.Check(NativeMethods.RuntimeRegisterHostConstArgRewrites(
                    runtime.Handle,
                    ptr,
                    new UIntPtr(checked((uint)native.Length))));
            }
        }

        internal static void RegisterCallFusions(
            RilsRuntime runtime,
            IReadOnlyList<RilsHostCallFusionRule> rules)
        {
            if (rules.Count == 0) return;
            var native = new NativeHostCallFusionRule[rules.Count];
            for (int i = 0; i < rules.Count; i++)
            {
                RilsHostCallFusionRule rule = rules[i];
                native[i] = new NativeHostCallFusionRule
                {
                    Kind = (byte)rule.Kind,
                    Flags = rule.Flags,
                    FirstFunctionId = rule.FirstFunctionId,
                    SecondFunctionId = rule.SecondFunctionId,
                    CombineFunctionId = rule.CombineFunctionId,
                    TargetFunctionId = rule.TargetFunctionId,
                };
            }
            fixed (NativeHostCallFusionRule* ptr = native)
            {
                NativeInterop.Check(NativeMethods.RuntimeRegisterHostCallFusions(
                    runtime.Handle,
                    ptr,
                    new UIntPtr(checked((uint)native.Length))));
            }
        }

        internal static void Register(
            RilsRuntime runtime,
            RilsHostFunctionDescriptor function)
        {
            byte[] name = Encoding.UTF8.GetBytes(function.Name);
            byte[] capability = Encoding.UTF8.GetBytes(function.Capability);
            int paramCount = function.Parameters.Count;
            int tpCount = function.TypeParameters.Count;
            var logicalTypes = new byte[paramCount][];
            var pins = new GCHandle[paramCount + tpCount * 2];
            NativeHostParameter* parameters = stackalloc NativeHostParameter[Math.Max(paramCount, 1)];
            NativeHostTypeParameter* typeParameters = stackalloc NativeHostTypeParameter[Math.Max(tpCount, 1)];
            try
            {
                for (int index = 0; index < paramCount; index++)
                {
                    string? logicalType = function.Parameters[index].LogicalTypeName;
                    logicalTypes[index] = logicalType == null
                        ? Array.Empty<byte>()
                        : Encoding.UTF8.GetBytes(logicalType);
                    byte* logicalPointer = null;
                    if (logicalTypes[index].Length != 0)
                    {
                        pins[index] = GCHandle.Alloc(logicalTypes[index], GCHandleType.Pinned);
                        logicalPointer = (byte*)pins[index].AddrOfPinnedObject();
                    }
                    parameters[index] = new NativeHostParameter
                    {
                        LogicalType = NativeInterop.Slice(logicalPointer, logicalTypes[index].Length),
                        TransportTag = function.Parameters[index].Tag,
                    };
                }

                for (int index = 0; index < tpCount; index++)
                {
                    RilsHostTypeParameter tp = function.TypeParameters[index];
                    byte[] tpNameBytes = Encoding.UTF8.GetBytes(tp.Name);
                    byte[] tpBaseBytes = tp.BaseTypeName == null
                        ? Array.Empty<byte>()
                        : Encoding.UTF8.GetBytes(tp.BaseTypeName);
                    int pinSlot = paramCount + index * 2;
                    pins[pinSlot] = GCHandle.Alloc(tpNameBytes, GCHandleType.Pinned);
                    byte* tpNamePtr = (byte*)pins[pinSlot].AddrOfPinnedObject();
                    byte* tpBasePtr = null;
                    if (tpBaseBytes.Length != 0)
                    {
                        pins[pinSlot + 1] = GCHandle.Alloc(tpBaseBytes, GCHandleType.Pinned);
                        tpBasePtr = (byte*)pins[pinSlot + 1].AddrOfPinnedObject();
                    }
                    typeParameters[index] = new NativeHostTypeParameter
                    {
                        Name = NativeInterop.Slice(tpNamePtr, tpNameBytes.Length),
                        BaseType = NativeInterop.Slice(tpBasePtr, tpBaseBytes.Length),
                        Constraint = (uint)tp.Constraint,
                        Reserved = 0,
                    };
                }

                byte[] returnLogicalType = function.ReturnParameter.LogicalTypeName == null
                    ? Array.Empty<byte>()
                    : Encoding.UTF8.GetBytes(function.ReturnParameter.LogicalTypeName);

                fixed (byte* namePointer = name)
                fixed (byte* capabilityPointer = capability)
                fixed (byte* returnLogicalPointer = returnLogicalType)
                {
                    if (tpCount > 0 || function.Purity != RilsHostFunctionPurity.Impure)
                    {
                        var nativeV3 = new NativeHostFunctionV3
                        {
                            FunctionId = function.FunctionId,
                            Name = NativeInterop.Slice(namePointer, name.Length),
                            Capability = NativeInterop.Slice(capabilityPointer, capability.Length),
                            TypeParameters = tpCount == 0 ? null : typeParameters,
                            TypeParameterCount = new UIntPtr(checked((uint)tpCount)),
                            Parameters = paramCount == 0 ? null : parameters,
                            ParameterCount = new UIntPtr(checked((uint)paramCount)),
                            ReturnParameter = new NativeHostParameter
                            {
                                LogicalType = NativeInterop.Slice(returnLogicalPointer, returnLogicalType.Length),
                                TransportTag = function.ReturnParameter.Tag,
                            },
                            Receiver = (uint)function.Receiver,
                            Reserved = (uint)function.DispatchMode | ((uint)function.Purity << 1),
                        };
                        NativeInterop.Check(NativeMethods.RuntimeRegisterHostFunctionsV3(
                            runtime.Handle,
                            &nativeV3,
                            new UIntPtr(1)));
                    }
                    else
                    {
                        var native = new NativeHostFunctionV2
                        {
                            FunctionId = function.FunctionId,
                            Name = NativeInterop.Slice(namePointer, name.Length),
                            Capability = NativeInterop.Slice(capabilityPointer, capability.Length),
                            Parameters = paramCount == 0 ? null : parameters,
                            ParameterCount = new UIntPtr(checked((uint)paramCount)),
                            ReturnParameter = new NativeHostParameter
                            {
                                LogicalType = NativeInterop.Slice(returnLogicalPointer, returnLogicalType.Length),
                                TransportTag = function.ReturnParameter.Tag,
                            },
                            Receiver = (uint)function.Receiver,
                            Reserved = (uint)function.DispatchMode,
                        };
                        NativeInterop.Check(NativeMethods.RuntimeRegisterHostFunctionsV2(
                            runtime.Handle,
                            &native,
                            new UIntPtr(1)));
                    }
                }
            }
            finally
            {
                for (int index = 0; index < pins.Length; index++)
                {
                    if (pins[index].IsAllocated) pins[index].Free();
                }
            }
        }
    }
}
