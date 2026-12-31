#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Rils.CSharp
{
    public readonly struct RilsHostFormatSpec
    {
        public RilsHostFormatSpec(RilsFormatKind kind, bool alternate = false, int? precision = null)
        {
            Kind = kind;
            Alternate = alternate;
            Precision = precision;
        }

        public RilsFormatKind Kind { get; }
        public bool Alternate { get; }
        public int? Precision { get; }
    }

    internal static unsafe class NativeInterop
    {
        internal static void Check(int status)
        {
            if (status == (int)RilsStatus.Ok)
            {
                return;
            }

            throw ReadError((RilsStatus)status);
        }

        internal static RilsException CreateException(int status) =>
            ReadError((RilsStatus)status);

        internal static RilsException LastError()
        {
            return ReadError((RilsStatus)NativeMethods.LastErrorCode());
        }

        internal static NativeSlice Slice(byte* data, int length)
        {
            return new NativeSlice { Data = data, Length = new UIntPtr(checked((uint)length)) };
        }

        internal static ulong CreateString(string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            fixed (byte* pointer = bytes)
            {
                Check(NativeMethods.StringCreate(Slice(pointer, bytes.Length), out ulong handle));
                return handle;
            }
        }

        internal static string ReadBorrowedStrRef(ulong ptr, ulong byteLength)
        {
            if (byteLength == 0) return string.Empty;
            if (ptr == 0 || byteLength > int.MaxValue)
            {
                throw new InvalidOperationException("Native Rils borrowed &str slice has an invalid pointer or length.");
            }
            return Encoding.UTF8.GetString((byte*)ptr, checked((int)byteLength));
        }

        internal static string TakeString(ulong handle)
        {
            try
            {
                Check(NativeMethods.StringSize(handle, out UIntPtr nativeSize));
                ulong size = nativeSize.ToUInt64();
                if (size > int.MaxValue)
                    throw new InvalidOperationException("Native Rils string exceeds the managed array limit.");
                byte[] bytes = new byte[checked((int)size)];
                fixed (byte* pointer = bytes)
                {
                    Check(NativeMethods.StringWrite(
                        handle,
                        pointer,
                        new UIntPtr(checked((uint)bytes.Length)),
                        out UIntPtr written));
                    if (written.ToUInt64() != size)
                        throw new InvalidOperationException("Native Rils string length changed while copying.");
                }
                return Encoding.UTF8.GetString(bytes);
            }
            finally
            {
                Check(NativeMethods.StringDestroy(handle));
            }
        }

        private static RilsException ReadError(RilsStatus status)
        {
            // Error getters do not clear or replace the thread-local native error.
            string message = ReadUtf8(NativeMethods.LastErrorMessage());
            string sourceName = ReadUtf8(NativeMethods.LastErrorSourceName());
            ulong spanStart = NativeMethods.LastErrorSpanStart();
            ulong spanEnd = NativeMethods.LastErrorSpanEnd();
            RilsStackFrame[]? frames = null;
            try
            {
                string traceWire = ReadUtf8(NativeMethods.LastErrorStackTrace());
                if (!string.IsNullOrEmpty(traceWire))
                {
                    frames = ParseStackTraceWire(traceWire);
                }
            }
            catch (EntryPointNotFoundException)
            {
                // Allow graceful fallback if an older native DLL without stack trace export is loaded.
            }
            return new RilsException(status, message, sourceName, spanStart, spanEnd, frames);
        }

        private static RilsStackFrame[] ParseStackTraceWire(string wire)
        {
            string[] lines = wire.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return Array.Empty<RilsStackFrame>();
            var list = new List<RilsStackFrame>(lines.Length);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd('\r');
                string[] parts = line.Split('\t');
                if (parts.Length < 4) continue;
                ulong.TryParse(parts[2], out ulong start);
                ulong.TryParse(parts[3], out ulong end);
                list.Add(new RilsStackFrame(parts[0], parts[1], start, end));
            }
            return list.Count == 0 ? Array.Empty<RilsStackFrame>() : list.ToArray();
        }

        internal static string ReadUtf8(NativeSlice slice)
        {
            ulong length = slice.Length.ToUInt64();
            if (length == 0)
            {
                return string.Empty;
            }
            if (slice.Data == null || length > int.MaxValue)
            {
                throw new InvalidOperationException("Native Rils error returned an invalid UTF-8 slice.");
            }
            byte[] bytes = new byte[checked((int)length)];
            Marshal.Copy((IntPtr)slice.Data, bytes, 0, bytes.Length);
            return Encoding.UTF8.GetString(bytes);
        }
    }

    /// Dynamic linkage metadata reported by a compiled library crate `.rilsbc`.
    public sealed class RilsModuleLinkageInfo
    {
        public static readonly RilsModuleLinkageInfo Empty =
            new RilsModuleLinkageInfo(string.Empty, Array.Empty<string>(), 0, 0, 0);

        public string CrateName { get; }
        public IReadOnlyList<string> Dependencies { get; }
        public int ExternalFunctions { get; }
        public int ExternalStatics { get; }
        public int ExternalTypes { get; }
        public bool IsDynamic => !string.IsNullOrEmpty(CrateName);

        public RilsModuleLinkageInfo(
            string crateName,
            IReadOnlyList<string> dependencies,
            int externalFunctions,
            int externalStatics,
            int externalTypes)
        {
            CrateName = crateName ?? string.Empty;
            Dependencies = dependencies ?? Array.Empty<string>();
            ExternalFunctions = externalFunctions;
            ExternalStatics = externalStatics;
            ExternalTypes = externalTypes;
        }

        public static RilsModuleLinkageInfo Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Trim() == "{}")
            {
                return Empty;
            }
            string crateName = ExtractJsonString(json!, "crate_name");
            if (string.IsNullOrEmpty(crateName))
            {
                return Empty;
            }
            List<string> deps = ExtractJsonStringArray(json!, "dependencies");
            int extFns = ExtractJsonInt(json!, "external_functions");
            int extStatics = ExtractJsonInt(json!, "external_statics");
            int extTypes = ExtractJsonInt(json!, "external_types");
            return new RilsModuleLinkageInfo(crateName, deps, extFns, extStatics, extTypes);
        }

        private static string ExtractJsonString(string json, string key)
        {
            string pattern = "\"" + key + "\":\"";
            int start = json.IndexOf(pattern, StringComparison.Ordinal);
            if (start < 0) return string.Empty;
            int idx = start + pattern.Length;
            return ReadQuotedString(json, ref idx);
        }

        private static List<string> ExtractJsonStringArray(string json, string key)
        {
            var list = new List<string>();
            string pattern = "\"" + key + "\":[";
            int start = json.IndexOf(pattern, StringComparison.Ordinal);
            if (start < 0) return list;
            int idx = start + pattern.Length;
            while (idx < json.Length)
            {
                while (idx < json.Length && (json[idx] == ' ' || json[idx] == ',' || json[idx] == '\t' || json[idx] == '\r' || json[idx] == '\n'))
                {
                    idx++;
                }
                if (idx >= json.Length || json[idx] == ']') break;
                if (json[idx] != '"') break;
                idx++;
                list.Add(ReadQuotedString(json, ref idx));
            }
            return list;
        }

        private static int ExtractJsonInt(string json, string key)
        {
            string pattern = "\"" + key + "\":";
            int start = json.IndexOf(pattern, StringComparison.Ordinal);
            if (start < 0) return 0;
            int idx = start + pattern.Length;
            int value = 0;
            while (idx < json.Length && json[idx] >= '0' && json[idx] <= '9')
            {
                value = value * 10 + (json[idx] - '0');
                idx++;
            }
            return value;
        }

        private static string ReadQuotedString(string json, ref int idx)
        {
            var sb = new StringBuilder();
            while (idx < json.Length)
            {
                char c = json[idx++];
                if (c == '"') break;
                if (c == '\\' && idx < json.Length)
                {
                    char esc = json[idx++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        default: sb.Append(esc); break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }
    }

    public sealed class RilsRuntime : IDisposable
    {
        private readonly int _ownerThreadId;
        private readonly List<RilsModule> _modules = new List<RilsModule>();
        private readonly List<RilsInstance> _sessions = new List<RilsInstance>();
        private NativeOutputCallback? _nativeOutputCallback;
        private Action<string, bool>? _outputHandler;
        private NativeOutputCallback? _nativeErrorOutputCallback;
        private Action<string, bool>? _errorOutputHandler;
        private NativeHostValueFormatCallback? _nativeHostValueFormatter;
        private Func<string, RilsValue, RilsHostFormatSpec, string?>? _hostValueFormatter;
        private readonly RilsDebugController _debugController;
        private ulong _handle;

        public RilsRuntime()
        {
            _ownerThreadId = Environment.CurrentManagedThreadId;
            _handle = NativeMethods.RuntimeCreate();
            if (_handle == 0)
            {
                throw NativeInterop.LastError();
            }
            _debugController = new RilsDebugController(_handle);
        }

        /// Thread-safe source-level debugger controller for this runtime.
        public RilsDebugController Debugger => _debugController;

        public static uint NativeAbiVersion => NativeMethods.AbiVersion();

        public bool IsDisposed => _handle == 0;

        public void SetMaxSteps(ulong maxSteps)
        {
            EnsureUsable();
            NativeInterop.Check(NativeMethods.RuntimeSetMaxSteps(_handle, maxSteps));
        }

        /// Routes formatted print output to a managed callback. Pass null to restore stdout.
        /// The callback runs synchronously on the thread executing Rils and must not throw.
        public void SetOutputHandler(Action<string, bool>? handler)
        {
            EnsureUsable();
            _outputHandler = handler;
            _nativeOutputCallback = handler == null ? null : DispatchOutput;
            NativeInterop.Check(NativeMethods.RuntimeSetOutputCallback(
                _handle,
                _nativeOutputCallback,
                IntPtr.Zero));
        }

        private void DispatchOutput(IntPtr userData, NativeSlice text, uint newline)
        {
            try
            {
                _outputHandler?.Invoke(NativeInterop.ReadUtf8(text), newline != 0);
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"Rils output handler threw an exception: {exception}");
            }
        }

        /// Routes formatted stderr output (`eprint!`/`eprintln!`) to a managed callback.
        /// Pass null to restore standard error.
        public void SetErrorOutputHandler(Action<string, bool>? handler)
        {
            EnsureUsable();
            _errorOutputHandler = handler;
            _nativeErrorOutputCallback = handler == null ? null : DispatchErrorOutput;
            NativeInterop.Check(NativeMethods.RuntimeSetErrorOutputCallback(
                _handle,
                _nativeErrorOutputCallback,
                IntPtr.Zero));
        }

        private void DispatchErrorOutput(IntPtr userData, NativeSlice text, uint newline)
        {
            try
            {
                _errorOutputHandler?.Invoke(NativeInterop.ReadUtf8(text), newline != 0);
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"Rils error output handler threw an exception: {exception}");
            }
        }

        /// Routes portable host values through a managed formatter before print output is emitted.
        /// Returning null keeps the runtime's fallback representation for an unknown logical type.
        public unsafe void SetHostValueFormatter(
            Func<string, RilsValue, RilsHostFormatSpec, string?>? formatter)
        {
            EnsureUsable();
            _hostValueFormatter = formatter;
            _nativeHostValueFormatter = formatter == null ? null : DispatchHostValueFormat;
            NativeInterop.Check(NativeMethods.RuntimeSetHostValueFormatter(
                _handle,
                _nativeHostValueFormatter,
                IntPtr.Zero));
        }

        private unsafe UIntPtr DispatchHostValueFormat(
            IntPtr userData,
            NativeSlice logicalType,
            NativeValue value,
            uint kind,
            uint alternate,
            UIntPtr precision,
            byte* buffer,
            UIntPtr capacity)
        {
            try
            {
                ulong rawPrecision = precision.ToUInt64();
                ulong absentPrecision = UIntPtr.Size == 8 ? ulong.MaxValue : uint.MaxValue;
                int? managedPrecision = rawPrecision == absentPrecision
                    ? null
                    : checked((int)rawPrecision);
                string? formatted = _hostValueFormatter?.Invoke(
                    NativeInterop.ReadUtf8(logicalType),
                    RilsValue.FromNative(value),
                    new RilsHostFormatSpec(
                        (RilsFormatKind)kind,
                        alternate != 0,
                        managedPrecision));
                if (formatted == null) return UIntPtr.Size == 8
                    ? new UIntPtr(ulong.MaxValue)
                    : new UIntPtr(uint.MaxValue);
                byte[] bytes = Encoding.UTF8.GetBytes(formatted);
                if (buffer != null && capacity.ToUInt64() >= (ulong)bytes.Length)
                {
                    fixed (byte* source = bytes)
                    {
                        Buffer.MemoryCopy(
                            source,
                            buffer,
                            checked((long)capacity.ToUInt64()),
                            bytes.Length);
                    }
                }
                return new UIntPtr(checked((uint)bytes.Length));
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"Rils host value formatter threw an exception: {exception}");
                return UIntPtr.Size == 8
                    ? new UIntPtr(ulong.MaxValue)
                    : new UIntPtr(uint.MaxValue);
            }
        }

        public unsafe void RegisterHostManifest(byte[] manifest)
        {
            if (manifest == null) throw new ArgumentNullException(nameof(manifest));
            EnsureUsable();

            fixed (byte* manifestPointer = manifest)
            {
                NativeInterop.Check(NativeMethods.RuntimeRegisterHostManifest(
                    _handle,
                    NativeInterop.Slice(manifestPointer, manifest.Length)));
            }
        }

        public unsafe byte[] GetHostManifest()
        {
            EnsureUsable();
            NativeInterop.Check(NativeMethods.RuntimeHostManifestSize(_handle, out UIntPtr nativeSize));
            ulong size = nativeSize.ToUInt64();
            if (size > int.MaxValue)
            {
                throw new InvalidOperationException("Serialized Rils host manifest exceeds the managed array limit.");
            }

            byte[] manifest = new byte[checked((int)size)];
            fixed (byte* manifestPointer = manifest)
            {
                NativeInterop.Check(NativeMethods.RuntimeWriteHostManifest(
                    _handle,
                    manifestPointer,
                    new UIntPtr(checked((uint)manifest.Length)),
                    out UIntPtr nativeWritten));
                if (nativeWritten.ToUInt64() != size)
                {
                    throw new InvalidOperationException("Native Rils host manifest size changed while serializing.");
                }
            }
            return manifest;
        }

        /// Configures the MIR compilation pass pipeline for subsequent compilations on this runtime.
        public unsafe void SetPassOptions(RilsPassOptions options)
        {
            EnsureUsable();
            var native = new NativePassOptions
            {
                GenericPolicy = (byte)options.GenericPolicy,
                EnableInline = options.EnableInline ? (byte)1 : (byte)0,
                DeferHostLinkValidation = options.DeferHostLinkValidation ? (byte)1 : (byte)0,
                DisableHostReadOpt = options.EnableHostReadOpt ? (byte)0 : (byte)1,
                DisableHostConstArgOpt = options.EnableHostConstArgOpt ? (byte)0 : (byte)1,
                DisableHostCallFusion = options.EnableHostCallFusion ? (byte)0 : (byte)1,
            };
            NativeInterop.Check(NativeMethods.RuntimeSetPassOptions(_handle, &native));
        }

        /// Freezes the host declaration contract without installing managed callbacks.
        public void FreezeHostRegistry()
        {
            EnsureUsable();
            NativeInterop.Check(NativeMethods.RuntimeFreezeHostRegistry(_handle));
        }

        public unsafe void AllowCapability(string capability)
        {
            if (capability == null) throw new ArgumentNullException(nameof(capability));
            EnsureUsable();
            byte[] bytes = Encoding.UTF8.GetBytes(capability);
            fixed (byte* pointer = bytes)
            {
                NativeInterop.Check(NativeMethods.RuntimeAllowCapability(
                    _handle,
                    NativeInterop.Slice(pointer, bytes.Length)));
            }
        }

        public unsafe void DenyCapability(string capability)
        {
            if (capability == null) throw new ArgumentNullException(nameof(capability));
            EnsureUsable();
            byte[] bytes = Encoding.UTF8.GetBytes(capability);
            fixed (byte* pointer = bytes)
            {
                NativeInterop.Check(NativeMethods.RuntimeDenyCapability(
                    _handle,
                    NativeInterop.Slice(pointer, bytes.Length)));
            }
        }

        /// Enables every host-backed capability provided by the Rils standard library.
        public void AllowStandardLibrary()
        {
            EnsureUsable();
            NativeInterop.Check(NativeMethods.RuntimeAllowStandardLibrary(_handle));
        }

        public unsafe RilsModule Compile(string source, string sourceName = "<memory>")
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (sourceName == null) throw new ArgumentNullException(nameof(sourceName));
            EnsureUsable();

            byte[] sourceBytes = Encoding.UTF8.GetBytes(source);
            byte[] nameBytes = Encoding.UTF8.GetBytes(sourceName);
            fixed (byte* sourcePointer = sourceBytes)
            fixed (byte* namePointer = nameBytes)
            {
                NativeInterop.Check(NativeMethods.ModuleCompile(
                    _handle,
                    NativeInterop.Slice(namePointer, nameBytes.Length),
                    NativeInterop.Slice(sourcePointer, sourceBytes.Length),
                    out ulong module));
                var result = new RilsModule(this, module);
                _modules.Add(result);
                return result;
            }
        }

        public unsafe RilsModule CompileFile(string path)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            EnsureUsable();

            string fullPath = Path.GetFullPath(path);
            byte[] pathBytes = Encoding.UTF8.GetBytes(fullPath);
            fixed (byte* pathPointer = pathBytes)
            {
                NativeInterop.Check(NativeMethods.ModuleCompileFile(
                    _handle,
                    NativeInterop.Slice(pathPointer, pathBytes.Length),
                    out ulong module));
                var result = new RilsModule(this, module);
                _modules.Add(result);
                return result;
            }
        }

        /// Incrementally compiles a Rils source file or `rils.toml` project. Pass null or empty
        /// `cacheDir` to reuse only the runtime's in-memory incremental session; pass a directory
        /// path to persist Tier-1 disk cache artifacts across runtimes.
        public unsafe RilsModule CompileFileCached(string path, string? cacheDir = null)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            EnsureUsable();

            string fullPath = Path.GetFullPath(path);
            byte[] pathBytes = Encoding.UTF8.GetBytes(fullPath);
            byte[] cacheBytes = string.IsNullOrEmpty(cacheDir)
                ? Array.Empty<byte>()
                : Encoding.UTF8.GetBytes(Path.GetFullPath(cacheDir));
            fixed (byte* pathPointer = pathBytes)
            fixed (byte* cachePointer = cacheBytes)
            {
                NativeInterop.Check(NativeMethods.ModuleCompileFileCached(
                    _handle,
                    NativeInterop.Slice(pathPointer, pathBytes.Length),
                    NativeInterop.Slice(cachePointer, cacheBytes.Length),
                    out ulong module));
                var result = new RilsModule(this, module);
                _modules.Add(result);
                return result;
            }
        }

        /// Compiles a Rils crate (`rils.toml`, crate directory, or `lib.rils`) into a dynamically
        /// linkable library `.rilsbc` module suitable for `RilsInstance.LoadModule`.
        public unsafe RilsModule CompileDynamicCrate(string path)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            EnsureUsable();

            string fullPath = Path.GetFullPath(path);
            byte[] pathBytes = Encoding.UTF8.GetBytes(fullPath);
            fixed (byte* pathPointer = pathBytes)
            {
                NativeInterop.Check(NativeMethods.ModuleCompileDynamicCrate(
                    _handle,
                    NativeInterop.Slice(pathPointer, pathBytes.Length),
                    out ulong module));
                var result = new RilsModule(this, module);
                _modules.Add(result);
                return result;
            }
        }

        /// Incrementally compiles a Rils crate into a dynamically linkable library `.rilsbc` module.
        public unsafe RilsModule CompileDynamicCrateCached(string path, string? cacheDir = null)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            EnsureUsable();

            string fullPath = Path.GetFullPath(path);
            byte[] pathBytes = Encoding.UTF8.GetBytes(fullPath);
            byte[] cacheBytes = string.IsNullOrEmpty(cacheDir)
                ? Array.Empty<byte>()
                : Encoding.UTF8.GetBytes(Path.GetFullPath(cacheDir));
            fixed (byte* pathPointer = pathBytes)
            fixed (byte* cachePointer = cacheBytes)
            {
                NativeInterop.Check(NativeMethods.ModuleCompileDynamicCrateCached(
                    _handle,
                    NativeInterop.Slice(pathPointer, pathBytes.Length),
                    NativeInterop.Slice(cachePointer, cacheBytes.Length),
                    out ulong module));
                var result = new RilsModule(this, module);
                _modules.Add(result);
                return result;
            }
        }

        /// Creates a single-VM multi-module session instance capable of dynamically loading
        /// library crate modules via `RilsInstance.LoadModule`.
        public RilsInstance CreateSession()
        {
            EnsureUsable();
            NativeInterop.Check(NativeMethods.InstanceCreateSession(_handle, out ulong instance));
            var result = new RilsInstance(this, instance);
            _sessions.Add(result);
            return result;
        }

        public unsafe RilsModule LoadBytecode(byte[] bytecode)
        {
            if (bytecode == null) throw new ArgumentNullException(nameof(bytecode));
            EnsureUsable();

            fixed (byte* bytecodePointer = bytecode)
            {
                NativeInterop.Check(NativeMethods.ModuleLoadBytecode(
                    _handle,
                    NativeInterop.Slice(bytecodePointer, bytecode.Length),
                    out ulong module));
                var result = new RilsModule(this, module);
                _modules.Add(result);
                return result;
            }
        }

        public unsafe RilsModule LoadBytecodeFile(string path)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            EnsureUsable();

            string fullPath = Path.GetFullPath(path);
            byte[] pathBytes = Encoding.UTF8.GetBytes(fullPath);
            fixed (byte* pathPointer = pathBytes)
            {
                NativeInterop.Check(NativeMethods.ModuleLoadBytecodeFile(
                    _handle,
                    NativeInterop.Slice(pathPointer, pathBytes.Length),
                    out ulong module));
                var result = new RilsModule(this, module);
                _modules.Add(result);
                return result;
            }
        }

        public void Dispose()
        {
            if (_handle == 0)
            {
                return;
            }
            EnsureOwnerThread();
            _debugController.Invalidate();
            foreach (RilsInstance session in _sessions.ToArray())
            {
                session.Dispose();
            }
            foreach (RilsModule module in _modules.ToArray())
            {
                module.Dispose();
            }
            NativeInterop.Check(NativeMethods.RuntimeDestroy(_handle));
            _handle = 0;
            _nativeOutputCallback = null;
            _outputHandler = null;
            _nativeErrorOutputCallback = null;
            _errorOutputHandler = null;
            _nativeHostValueFormatter = null;
            _hostValueFormatter = null;
        }

        internal ulong Handle
        {
            get { EnsureUsable(); return _handle; }
        }

        internal void EnsureUsable()
        {
            EnsureOwnerThread();
            if (_handle == 0)
            {
                throw new ObjectDisposedException(nameof(RilsRuntime));
            }
        }

        internal RilsModule RegisterModule(ulong handle)
        {
            var module = new RilsModule(this, handle);
            _modules.Add(module);
            return module;
        }

        internal void Unregister(RilsModule module) => _modules.Remove(module);

        internal void UnregisterSession(RilsInstance session) => _sessions.Remove(session);

        private void EnsureOwnerThread()
        {
            if (Environment.CurrentManagedThreadId != _ownerThreadId)
            {
                throw new InvalidOperationException("Rils handles must be used and disposed on their creating thread.");
            }
        }
    }

    public sealed class RilsModule : IDisposable
    {
        private readonly RilsRuntime _runtime;
        private readonly List<RilsInstance> _instances = new List<RilsInstance>();
        private ulong _handle;

        internal RilsModule(RilsRuntime runtime, ulong handle)
        {
            _runtime = runtime;
            _handle = handle;
        }

        public bool IsDisposed => _handle == 0;

        public RilsInstance CreateInstance()
        {
            EnsureUsable();
            NativeInterop.Check(NativeMethods.InstanceCreate(_runtime.Handle, _handle, out ulong instance));
            var result = new RilsInstance(this, instance);
            _instances.Add(result);
            return result;
        }

        public void ValidateHost()
        {
            EnsureUsable();
            NativeInterop.Check(NativeMethods.ModuleValidateHost(_runtime.Handle, _handle));
        }

        /// Tree-shakes unreachable items from this module and returns a newly verified module.
        public unsafe RilsModule Prune(
            RilsPruneMode mode = RilsPruneMode.Library,
            IReadOnlyList<string>? keepExports = null,
            IReadOnlyList<string>? keepTraits = null)
        {
            EnsureUsable();
            int exportCount = keepExports?.Count ?? 0;
            int traitCount = keepTraits?.Count ?? 0;
            var exportSlices = new NativeSlice[exportCount];
            var traitSlices = new NativeSlice[traitCount];
            var pins = new List<GCHandle>(exportCount + traitCount);
            try
            {
                for (int index = 0; index < exportCount; index++)
                {
                    string name = keepExports![index]
                        ?? throw new ArgumentException("Keep export names cannot contain null.", nameof(keepExports));
                    byte[] bytes = Encoding.UTF8.GetBytes(name);
                    var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                    pins.Add(pin);
                    exportSlices[index] = NativeInterop.Slice(
                        bytes.Length == 0 ? null : (byte*)pin.AddrOfPinnedObject(),
                        bytes.Length);
                }
                for (int index = 0; index < traitCount; index++)
                {
                    string name = keepTraits![index]
                        ?? throw new ArgumentException("Keep trait names cannot contain null.", nameof(keepTraits));
                    byte[] bytes = Encoding.UTF8.GetBytes(name);
                    var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                    pins.Add(pin);
                    traitSlices[index] = NativeInterop.Slice(
                        bytes.Length == 0 ? null : (byte*)pin.AddrOfPinnedObject(),
                        bytes.Length);
                }
                fixed (NativeSlice* exportPointer = exportSlices)
                fixed (NativeSlice* traitPointer = traitSlices)
                {
                    NativeInterop.Check(NativeMethods.ModulePrune(
                        _runtime.Handle,
                        _handle,
                        (uint)mode,
                        exportCount == 0 ? null : exportPointer,
                        new UIntPtr(checked((uint)exportCount)),
                        traitCount == 0 ? null : traitPointer,
                        new UIntPtr(checked((uint)traitCount)),
                        out ulong pruned));
                    return _runtime.RegisterModule(pruned);
                }
            }
            finally
            {
                for (int index = 0; index < pins.Count; index++)
                {
                    if (pins[index].IsAllocated) pins[index].Free();
                }
            }
        }

        public unsafe IReadOnlyList<string> GetTraitImplementations(
            string traitName,
            string? sourceName = null)
        {
            if (traitName == null) throw new ArgumentNullException(nameof(traitName));
            EnsureUsable();
            byte[] traitBytes = Encoding.UTF8.GetBytes(traitName);
            byte[] sourceBytes = Encoding.UTF8.GetBytes(sourceName ?? string.Empty);
            fixed (byte* traitPointer = traitBytes)
            fixed (byte* sourcePointer = sourceBytes)
            {
                NativeSlice traitSlice = NativeInterop.Slice(traitPointer, traitBytes.Length);
                NativeSlice sourceSlice = NativeInterop.Slice(sourcePointer, sourceBytes.Length);
                NativeInterop.Check(NativeMethods.ModuleTraitImplementationCount(
                    _runtime.Handle,
                    _handle,
                    traitSlice,
                    sourceSlice,
                    out UIntPtr nativeCount));
                ulong count = nativeCount.ToUInt64();
                if (count > int.MaxValue)
                {
                    throw new InvalidOperationException("Rils trait implementation count exceeds the managed list limit.");
                }

                var implementations = new List<string>(checked((int)count));
                for (int index = 0; index < (int)count; index++)
                {
                    UIntPtr nativeIndex = new UIntPtr(checked((uint)index));
                    NativeInterop.Check(NativeMethods.ModuleTraitImplementationNameSize(
                        _runtime.Handle,
                        _handle,
                        traitSlice,
                        sourceSlice,
                        nativeIndex,
                        out UIntPtr nativeSize));
                    ulong size = nativeSize.ToUInt64();
                    if (size > int.MaxValue)
                    {
                        throw new InvalidOperationException("Rils trait implementation name exceeds the managed string limit.");
                    }
                    byte[] nameBytes = new byte[checked((int)size)];
                    fixed (byte* namePointer = nameBytes)
                    {
                        NativeInterop.Check(NativeMethods.ModuleWriteTraitImplementationName(
                            _runtime.Handle,
                            _handle,
                            traitSlice,
                            sourceSlice,
                            nativeIndex,
                            namePointer,
                            new UIntPtr(checked((uint)nameBytes.Length)),
                            out UIntPtr nativeWritten));
                        if (nativeWritten.ToUInt64() != size)
                        {
                            throw new InvalidOperationException("Native Rils trait implementation name changed while reading it.");
                        }
                    }
                    implementations.Add(Encoding.UTF8.GetString(nameBytes));
                }
                return implementations;
            }
        }

        public unsafe byte[] GetBytecode()
        {
            EnsureUsable();
            NativeInterop.Check(NativeMethods.ModuleBytecodeSize(
                _runtime.Handle,
                _handle,
                out UIntPtr nativeSize));
            ulong size = nativeSize.ToUInt64();
            if (size > int.MaxValue)
            {
                throw new InvalidOperationException("Serialized Rils bytecode exceeds the managed array limit.");
            }

            byte[] bytecode = new byte[checked((int)size)];
            fixed (byte* bytecodePointer = bytecode)
            {
                NativeInterop.Check(NativeMethods.ModuleWriteBytecode(
                    _runtime.Handle,
                    _handle,
                    bytecodePointer,
                    new UIntPtr(checked((uint)bytecode.Length)),
                    out UIntPtr nativeWritten));
                if (nativeWritten.ToUInt64() != size)
                {
                    throw new InvalidOperationException("Native Rils bytecode size changed while serializing.");
                }
            }
            return bytecode;
        }

        public unsafe void WriteBytecodeFile(string path)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            EnsureUsable();

            string fullPath = Path.GetFullPath(path);
            byte[] pathBytes = Encoding.UTF8.GetBytes(fullPath);
            fixed (byte* pathPointer = pathBytes)
            {
                NativeInterop.Check(NativeMethods.ModuleWriteBytecodeFile(
                    _runtime.Handle,
                    _handle,
                    NativeInterop.Slice(pathPointer, pathBytes.Length)));
            }
        }

        /// Serializes this module as stripped `.rilsbc`, omitting internal diagnostic symbols and spans.
        public unsafe byte[] GetStrippedBytecode()
        {
            EnsureUsable();
            NativeInterop.Check(NativeMethods.ModuleStrippedBytecodeSize(
                _runtime.Handle,
                _handle,
                out UIntPtr nativeSize));
            ulong size = nativeSize.ToUInt64();
            if (size > int.MaxValue)
            {
                throw new InvalidOperationException("Serialized Rils bytecode exceeds the managed array limit.");
            }

            byte[] bytecode = new byte[checked((int)size)];
            fixed (byte* bytecodePointer = bytecode)
            {
                NativeInterop.Check(NativeMethods.ModuleWriteStrippedBytecode(
                    _runtime.Handle,
                    _handle,
                    bytecodePointer,
                    new UIntPtr(checked((uint)bytecode.Length)),
                    out UIntPtr nativeWritten));
                if (nativeWritten.ToUInt64() != size)
                {
                    throw new InvalidOperationException("Native Rils bytecode size changed while serializing.");
                }
            }
            return bytecode;
        }

        /// Serializes this module to a stripped `.rilsbc` file.
        public unsafe void WriteStrippedBytecodeFile(string path)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            EnsureUsable();

            string fullPath = Path.GetFullPath(path);
            byte[] pathBytes = Encoding.UTF8.GetBytes(fullPath);
            fixed (byte* pathPointer = pathBytes)
            {
                NativeInterop.Check(NativeMethods.ModuleWriteStrippedBytecodeFile(
                    _runtime.Handle,
                    _handle,
                    NativeInterop.Slice(pathPointer, pathBytes.Length)));
            }
        }

        /// Exports the host function and generic instantiation usage report JSON collected during compilation.
        public unsafe string ExportHostUsageJson()
        {
            EnsureUsable();
            NativeInterop.Check(NativeMethods.ModuleHostUsageJsonSize(_handle, out UIntPtr nativeSize));
            int byteLen = checked((int)nativeSize.ToUInt64());
            if (byteLen == 0)
            {
                return "{\"functions\":[],\"generic_instantiations\":[]}";
            }
            var buffer = new byte[byteLen];
            fixed (byte* bufferPtr = buffer)
            {
                NativeInterop.Check(NativeMethods.ModuleWriteHostUsageJson(
                    _handle,
                    bufferPtr,
                    new UIntPtr(checked((uint)buffer.Length)),
                    out UIntPtr written));
                return Encoding.UTF8.GetString(buffer, 0, checked((int)written.ToUInt64()));
            }
        }

        /// Queries the JSON struct field metadata document (visibility, types, attributes) for `targetType`.
        public unsafe bool TryGetTypeFieldsJson(string targetType, out string json)
        {
            if (targetType == null) throw new ArgumentNullException(nameof(targetType));
            EnsureUsable();
            json = string.Empty;
            if (targetType.Length == 0) return false;

            byte[] targetBytes = Encoding.UTF8.GetBytes(targetType);
            fixed (byte* targetPtr = targetBytes)
            {
                NativeSlice targetSlice = NativeInterop.Slice(targetPtr, targetBytes.Length);
                int sizeStatus = NativeMethods.ModuleTypeFieldsJsonSize(
                    _runtime.Handle,
                    _handle,
                    targetSlice,
                    out UIntPtr nativeSize);
                if (sizeStatus != (int)RilsStatus.Ok)
                {
                    return false;
                }
                int byteLen = checked((int)nativeSize.ToUInt64());
                if (byteLen == 0)
                {
                    json = string.Empty;
                    return true;
                }
                var buffer = new byte[byteLen];
                fixed (byte* bufferPtr = buffer)
                {
                    NativeInterop.Check(NativeMethods.ModuleWriteTypeFieldsJson(
                        _runtime.Handle,
                        _handle,
                        targetSlice,
                        bufferPtr,
                        new UIntPtr(checked((uint)buffer.Length)),
                        out UIntPtr written));
                    json = Encoding.UTF8.GetString(buffer, 0, checked((int)written.ToUInt64()));
                    return true;
                }
            }
        }

        /// Exports dynamic linkage metadata JSON (`{}` for non-dynamic modules).
        public unsafe string ExportLinkageJson()
        {
            EnsureUsable();
            NativeInterop.Check(NativeMethods.ModuleLinkageJsonSize(_handle, out UIntPtr nativeSize));
            int byteLen = checked((int)nativeSize.ToUInt64());
            if (byteLen == 0) return "{}";
            var buffer = new byte[byteLen];
            fixed (byte* bufferPtr = buffer)
            {
                NativeInterop.Check(NativeMethods.ModuleWriteLinkageJson(
                    _handle,
                    bufferPtr,
                    new UIntPtr(checked((uint)buffer.Length)),
                    out UIntPtr written));
                return Encoding.UTF8.GetString(buffer, 0, checked((int)written.ToUInt64()));
            }
        }

        /// Returns parsed dynamic linkage metadata for this module (`IsDynamic == false` for standalone scripts).
        public RilsModuleLinkageInfo GetLinkageInfo() => RilsModuleLinkageInfo.Parse(ExportLinkageJson());

        public void Dispose()
        {
            if (_handle == 0)
            {
                return;
            }
            _runtime.EnsureUsable();
            foreach (RilsInstance instance in _instances.ToArray())
            {
                instance.Dispose();
            }
            NativeInterop.Check(NativeMethods.ModuleDestroy(_runtime.Handle, _handle));
            _handle = 0;
            _runtime.Unregister(this);
        }

        internal RilsRuntime Runtime => _runtime;

        internal ulong Handle
        {
            get { EnsureUsable(); return _handle; }
        }

        internal void EnsureUsable()
        {
            _runtime.EnsureUsable();
            if (_handle == 0)
            {
                throw new ObjectDisposedException(nameof(RilsModule));
            }
        }

        internal void Unregister(RilsInstance instance) => _instances.Remove(instance);
    }

    public sealed class RilsInstance : IDisposable
    {
        private readonly RilsRuntime _runtime;
        private readonly RilsModule? _module;
        private readonly List<RilsScriptValue> _scriptValues = new List<RilsScriptValue>();
        private ulong _handle;

        internal RilsInstance(RilsModule module, ulong handle)
        {
            _runtime = module.Runtime;
            _module = module;
            _handle = handle;
        }

        internal RilsInstance(RilsRuntime runtime, ulong handle)
        {
            _runtime = runtime;
            _module = null;
            _handle = handle;
        }

        public bool IsDisposed => _handle == 0;

        public bool IsSession => _module == null;

        /// Dynamically links a compiled library crate `module` into this multi-module session VM.
        /// Returns `true` if newly loaded, or `false` if the crate was already loaded.
        public bool LoadModule(RilsModule module)
        {
            if (module == null) throw new ArgumentNullException(nameof(module));
            EnsureUsable();
            module.EnsureUsable();
            NativeInterop.Check(NativeMethods.InstanceLoadModule(
                _runtime.Handle,
                _handle,
                module.Handle,
                out uint loaded));
            return loaded != 0;
        }

        public unsafe RilsScriptValue CreateDefaultValue(string targetType)
        {
            if (targetType == null) throw new ArgumentNullException(nameof(targetType));
            EnsureUsable();
            byte[] targetBytes = Encoding.UTF8.GetBytes(targetType);
            fixed (byte* targetPointer = targetBytes)
            {
                NativeInterop.Check(NativeMethods.ScriptValueCreateDefault(
                    _runtime.Handle,
                    _handle,
                    NativeInterop.Slice(targetPointer, targetBytes.Length),
                    out ulong value));
                var result = new RilsScriptValue(this, value);
                _scriptValues.Add(result);
                return result;
            }
        }

        /// Resolves a trait method and its argument transport metadata once into a lightweight
        /// O(1) numeric handle for zero-GC repeated invocation via `RilsScriptValue.CallMethod`.
        public unsafe RilsTraitMethodHandle ResolveTraitMethod(
            string targetType,
            string traitName,
            string methodName,
            params RilsHostParameter[] argumentTypes)
        {
            if (targetType == null) throw new ArgumentNullException(nameof(targetType));
            if (traitName == null) throw new ArgumentNullException(nameof(traitName));
            if (methodName == null) throw new ArgumentNullException(nameof(methodName));
            if (argumentTypes == null) throw new ArgumentNullException(nameof(argumentTypes));
            EnsureUsable();

            byte[] targetBytes = Encoding.UTF8.GetBytes(targetType);
            byte[] traitBytes = Encoding.UTF8.GetBytes(traitName);
            byte[] methodBytes = Encoding.UTF8.GetBytes(methodName);
            var nativeTypes = new NativeHostParameter[argumentTypes.Length];
            var logicalTypes = new byte[argumentTypes.Length][];
            var pins = new GCHandle[argumentTypes.Length];
            for (int index = 0; index < argumentTypes.Length; index++)
            {
                string? logicalType = argumentTypes[index].LogicalTypeName;
                logicalTypes[index] = logicalType == null
                    ? Array.Empty<byte>()
                    : Encoding.UTF8.GetBytes(logicalType);
                byte* logicalPointer = null;
                if (logicalTypes[index].Length != 0)
                {
                    pins[index] = GCHandle.Alloc(logicalTypes[index], GCHandleType.Pinned);
                    logicalPointer = (byte*)pins[index].AddrOfPinnedObject();
                }
                nativeTypes[index] = new NativeHostParameter
                {
                    LogicalType = NativeInterop.Slice(logicalPointer, logicalTypes[index].Length),
                    TransportTag = argumentTypes[index].Tag,
                };
            }
            try
            {
                fixed (byte* targetPointer = targetBytes)
                fixed (byte* traitPointer = traitBytes)
                fixed (byte* methodPointer = methodBytes)
                fixed (NativeHostParameter* typePointer = nativeTypes)
                {
                    NativeInterop.Check(NativeMethods.TraitMethodResolve(
                        _runtime.Handle,
                        _handle,
                        NativeInterop.Slice(targetPointer, targetBytes.Length),
                        NativeInterop.Slice(traitPointer, traitBytes.Length),
                        NativeInterop.Slice(methodPointer, methodBytes.Length),
                        typePointer,
                        new UIntPtr(checked((uint)nativeTypes.Length)),
                        out ulong methodHandle));
                    return new RilsTraitMethodHandle(this, methodHandle);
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

        /// Attempts to resolve a trait method without throwing if the target does not implement the trait or method.
        public unsafe bool TryResolveTraitMethod(
            string targetType,
            string traitName,
            string methodName,
            RilsHostParameter[] argumentTypes,
            out RilsTraitMethodHandle handle)
        {
            if (targetType == null) throw new ArgumentNullException(nameof(targetType));
            if (traitName == null) throw new ArgumentNullException(nameof(traitName));
            if (methodName == null) throw new ArgumentNullException(nameof(methodName));
            if (argumentTypes == null) throw new ArgumentNullException(nameof(argumentTypes));
            EnsureUsable();
            handle = default;

            byte[] targetBytes = Encoding.UTF8.GetBytes(targetType);
            byte[] traitBytes = Encoding.UTF8.GetBytes(traitName);
            byte[] methodBytes = Encoding.UTF8.GetBytes(methodName);
            var nativeTypes = new NativeHostParameter[argumentTypes.Length];
            var logicalTypes = new byte[argumentTypes.Length][];
            var pins = new GCHandle[argumentTypes.Length];
            for (int index = 0; index < argumentTypes.Length; index++)
            {
                string? logicalType = argumentTypes[index].LogicalTypeName;
                logicalTypes[index] = logicalType == null
                    ? Array.Empty<byte>()
                    : Encoding.UTF8.GetBytes(logicalType);
                byte* logicalPointer = null;
                if (logicalTypes[index].Length != 0)
                {
                    pins[index] = GCHandle.Alloc(logicalTypes[index], GCHandleType.Pinned);
                    logicalPointer = (byte*)pins[index].AddrOfPinnedObject();
                }
                nativeTypes[index] = new NativeHostParameter
                {
                    LogicalType = NativeInterop.Slice(logicalPointer, logicalTypes[index].Length),
                    TransportTag = argumentTypes[index].Tag,
                };
            }
            try
            {
                fixed (byte* targetPointer = targetBytes)
                fixed (byte* traitPointer = traitBytes)
                fixed (byte* methodPointer = methodBytes)
                fixed (NativeHostParameter* typePointer = nativeTypes)
                {
                    int status = NativeMethods.TraitMethodResolve(
                        _runtime.Handle,
                        _handle,
                        NativeInterop.Slice(targetPointer, targetBytes.Length),
                        NativeInterop.Slice(traitPointer, traitBytes.Length),
                        NativeInterop.Slice(methodPointer, methodBytes.Length),
                        typePointer,
                        new UIntPtr(checked((uint)nativeTypes.Length)),
                        out ulong methodHandle);
                    if (status != (int)RilsStatus.Ok)
                    {
                        return false;
                    }
                    handle = new RilsTraitMethodHandle(this, methodHandle);
                    return true;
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

        /// Attempts to resolve a ref-payload trait method (e.g. `OnEvent<E>::on_event(&mut self, host, &E)`)
        /// without throwing if the target does not implement the trait or method.
        public unsafe bool TryResolveTraitMethodWithRefPayload(
            string targetType,
            string traitName,
            string methodName,
            RilsHostParameter[] prefixArgumentTypes,
            out RilsTraitMethodHandle handle)
        {
            if (targetType == null) throw new ArgumentNullException(nameof(targetType));
            if (traitName == null) throw new ArgumentNullException(nameof(traitName));
            if (methodName == null) throw new ArgumentNullException(nameof(methodName));
            if (prefixArgumentTypes == null) throw new ArgumentNullException(nameof(prefixArgumentTypes));
            EnsureUsable();
            handle = default;

            byte[] targetBytes = Encoding.UTF8.GetBytes(targetType);
            byte[] traitBytes = Encoding.UTF8.GetBytes(traitName);
            byte[] methodBytes = Encoding.UTF8.GetBytes(methodName);
            var nativeTypes = new NativeHostParameter[prefixArgumentTypes.Length];
            var logicalTypes = new byte[prefixArgumentTypes.Length][];
            var pins = new GCHandle[prefixArgumentTypes.Length];
            for (int index = 0; index < prefixArgumentTypes.Length; index++)
            {
                string? logicalType = prefixArgumentTypes[index].LogicalTypeName;
                logicalTypes[index] = logicalType == null
                    ? Array.Empty<byte>()
                    : Encoding.UTF8.GetBytes(logicalType);
                byte* logicalPointer = null;
                if (logicalTypes[index].Length != 0)
                {
                    pins[index] = GCHandle.Alloc(logicalTypes[index], GCHandleType.Pinned);
                    logicalPointer = (byte*)pins[index].AddrOfPinnedObject();
                }
                nativeTypes[index] = new NativeHostParameter
                {
                    LogicalType = NativeInterop.Slice(logicalPointer, logicalTypes[index].Length),
                    TransportTag = prefixArgumentTypes[index].Tag,
                };
            }
            try
            {
                fixed (byte* targetPointer = targetBytes)
                fixed (byte* traitPointer = traitBytes)
                fixed (byte* methodPointer = methodBytes)
                fixed (NativeHostParameter* typePointer = nativeTypes)
                {
                    int status = NativeMethods.TraitMethodResolveWithRefPayload(
                        _runtime.Handle,
                        _handle,
                        NativeInterop.Slice(targetPointer, targetBytes.Length),
                        NativeInterop.Slice(traitPointer, traitBytes.Length),
                        NativeInterop.Slice(methodPointer, methodBytes.Length),
                        prefixArgumentTypes.Length == 0 ? null : typePointer,
                        new UIntPtr(checked((uint)nativeTypes.Length)),
                        out ulong methodHandle);
                    if (status != (int)RilsStatus.Ok)
                    {
                        return false;
                    }
                    handle = new RilsTraitMethodHandle(this, methodHandle);
                    return true;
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

        /// Queries the JSON struct/enum field metadata document for `targetType` resolved against
        /// this instance's merged linked module (works for both single-module and multi-crate session VMs).
        public unsafe bool TryGetTypeFieldsJson(string targetType, out string json)
        {
            if (targetType == null) throw new ArgumentNullException(nameof(targetType));
            EnsureUsable();
            json = string.Empty;
            if (targetType.Length == 0) return false;

            byte[] targetBytes = Encoding.UTF8.GetBytes(targetType);
            fixed (byte* targetPtr = targetBytes)
            {
                NativeSlice targetSlice = NativeInterop.Slice(targetPtr, targetBytes.Length);
                int sizeStatus = NativeMethods.InstanceTypeFieldsJsonSize(
                    _runtime.Handle,
                    _handle,
                    targetSlice,
                    out UIntPtr nativeSize);
                if (sizeStatus != (int)RilsStatus.Ok)
                {
                    return false;
                }
                int byteLen = checked((int)nativeSize.ToUInt64());
                if (byteLen == 0)
                {
                    json = string.Empty;
                    return true;
                }
                var buffer = new byte[byteLen];
                fixed (byte* bufferPtr = buffer)
                {
                    NativeInterop.Check(NativeMethods.InstanceWriteTypeFieldsJson(
                        _runtime.Handle,
                        _handle,
                        targetSlice,
                        bufferPtr,
                        new UIntPtr(checked((uint)buffer.Length)),
                        out UIntPtr written));
                    json = Encoding.UTF8.GetString(buffer, 0, checked((int)written.ToUInt64()));
                    return true;
                }
            }
        }

        /// Creates a raw native script value handle for struct or enum `targetType` with nested path overrides.
        /// Caller is responsible for freeing the handle via `DestroyScriptValueHandle`.
        public unsafe ulong CreateRawValueWithPathOverrides(
            string targetType,
            IReadOnlyList<RilsFieldPathOverride> overrides)
        {
            if (targetType == null) throw new ArgumentNullException(nameof(targetType));
            if (overrides == null) throw new ArgumentNullException(nameof(overrides));
            EnsureUsable();

            byte[] targetBytes = Encoding.UTF8.GetBytes(targetType);
            int count = overrides.Count;
            var nativeOverrides = new NativeFieldPathOverride[count];
            var pins = new GCHandle[count];
            try
            {
                for (int i = 0; i < count; i++)
                {
                    RilsFieldPathOverride ov = overrides[i];
                    RilsPathSegment[] segments = ov.Segments ?? Array.Empty<RilsPathSegment>();
                    RilsPathSegment* segPtr = null;
                    if (segments.Length > 0)
                    {
                        pins[i] = GCHandle.Alloc(segments, GCHandleType.Pinned);
                        segPtr = (RilsPathSegment*)pins[i].AddrOfPinnedObject();
                    }
                    nativeOverrides[i] = new NativeFieldPathOverride
                    {
                        Segments = segPtr,
                        SegmentCount = new UIntPtr(checked((uint)segments.Length)),
                        ValueKind = ov.ValueKind,
                        EnumVariant = ov.EnumVariant,
                        VecLen = new UIntPtr(checked((uint)ov.VecLen)),
                        Value = ov.ValueKind == RilsFieldPathValueKind.Value || ov.ValueKind == RilsFieldPathValueKind.OptionSome
                            ? ov.Value.ToNative()
                            : default,
                    };
                }

                fixed (byte* targetPointer = targetBytes)
                fixed (NativeFieldPathOverride* overridePointer = nativeOverrides)
                {
                    NativeInterop.Check(NativeMethods.ScriptValueCreateWithPathOverrides(
                        _runtime.Handle,
                        _handle,
                        NativeInterop.Slice(targetPointer, targetBytes.Length),
                        count == 0 ? null : overridePointer,
                        new UIntPtr(checked((uint)count)),
                        out ulong valueHandle));
                    return valueHandle;
                }
            }
            finally
            {
                for (int i = 0; i < pins.Length; i++)
                {
                    if (pins[i].IsAllocated) pins[i].Free();
                }
            }
        }

        /// Reads a nested field, enum variant, `Option<T>`, or collection length from a raw native script value handle.
        public unsafe RilsValue GetPathByHandle(
            ulong rawValueHandle,
            ReadOnlySpan<RilsPathSegment> segments,
            out RilsFieldPathValueKind valueKind,
            out uint enumVariant,
            out int vecLen)
        {
            EnsureUsable();
            fixed (RilsPathSegment* segPtr = segments)
            {
                NativeInterop.Check(NativeMethods.ScriptValueGetPath(
                    _runtime.Handle,
                    _handle,
                    rawValueHandle,
                    segments.Length == 0 ? null : segPtr,
                    new UIntPtr(checked((uint)segments.Length)),
                    out valueKind,
                    out enumVariant,
                    out UIntPtr nativeVecLen,
                    out NativeValue nativeVal));
                vecLen = checked((int)nativeVecLen.ToUInt64());
                return valueKind == RilsFieldPathValueKind.Value || valueKind == RilsFieldPathValueKind.OptionSome
                    ? RilsValue.FromNative(nativeVal)
                    : RilsValue.Unit;
            }
        }

        /// Destroys a raw native script value handle (such as one boxed by `core::script::box_value` or
        /// created via `CreateRawValueWithPathOverrides`). Silently ignores already-disposed runtimes.
        public void DestroyScriptValueHandle(ulong rawValueHandle)
        {
            if (rawValueHandle == 0 || _handle == 0 || _runtime.IsDisposed)
            {
                return;
            }
            NativeMethods.ScriptValueDestroy(_runtime.Handle, rawValueHandle);
        }

        /// Returns `true` when `method` compiles to a pure side-effect-free empty unit return.
        public bool IsTraitMethodNoop(RilsTraitMethodHandle method)
        {
            EnsureUsable();
            if (!method.IsValid || !ReferenceEquals(method.Instance, this))
            {
                return true;
            }
            NativeInterop.Check(NativeMethods.TraitMethodIsNoop(
                _runtime.Handle,
                _handle,
                method.Handle,
                out uint isNoop));
            return isNoop != 0;
        }

        /// Creates a persistent struct value for `targetType` with optional field overrides.
        /// Works for both `Default` types and non-`Default` structs with required `HostHandle` fields.
        public unsafe RilsScriptValue CreateValueWithFields(
            string targetType,
            ReadOnlySpan<RilsFieldOverride> overrides)
        {
            if (targetType == null) throw new ArgumentNullException(nameof(targetType));
            EnsureUsable();

            byte[] targetBytes = Encoding.UTF8.GetBytes(targetType);
            int count = overrides.Length;
            NativeFieldOverride* nativeOverrides = stackalloc NativeFieldOverride[count == 0 ? 1 : count];
            for (int i = 0; i < count; i++)
            {
                RilsFieldOverride ov = overrides[i];
                nativeOverrides[i] = new NativeFieldOverride
                {
                    FieldIndex = ov.FieldIndex,
                    IsOptionNone = ov.IsOptionNone ? 1U : 0U,
                    Value = ov.IsOptionNone ? default : ov.Value.ToNative(),
                };
            }

            fixed (byte* targetPointer = targetBytes)
            {
                NativeInterop.Check(NativeMethods.ScriptValueCreateWithFields(
                    _runtime.Handle,
                    _handle,
                    NativeInterop.Slice(targetPointer, targetBytes.Length),
                    count == 0 ? null : nativeOverrides,
                    new UIntPtr(checked((uint)count)),
                    out ulong valueHandle));
                var value = new RilsScriptValue(this, valueHandle);
                _scriptValues.Add(value);
                return value;
            }
        }

        /// Creates a persistent struct value for `targetType` with nested path overrides
        /// (supporting nested structs, unit enums, `Option<T>`, and `Vec<T>`).
        public unsafe RilsScriptValue CreateValueWithPathOverrides(
            string targetType,
            IReadOnlyList<RilsFieldPathOverride> overrides)
        {
            if (targetType == null) throw new ArgumentNullException(nameof(targetType));
            if (overrides == null) throw new ArgumentNullException(nameof(overrides));
            EnsureUsable();

            byte[] targetBytes = Encoding.UTF8.GetBytes(targetType);
            int count = overrides.Count;
            var nativeOverrides = new NativeFieldPathOverride[count];
            var pins = new GCHandle[count];
            try
            {
                for (int i = 0; i < count; i++)
                {
                    RilsFieldPathOverride ov = overrides[i];
                    RilsPathSegment[] segments = ov.Segments ?? Array.Empty<RilsPathSegment>();
                    RilsPathSegment* segPtr = null;
                    if (segments.Length > 0)
                    {
                        pins[i] = GCHandle.Alloc(segments, GCHandleType.Pinned);
                        segPtr = (RilsPathSegment*)pins[i].AddrOfPinnedObject();
                    }
                    nativeOverrides[i] = new NativeFieldPathOverride
                    {
                        Segments = segPtr,
                        SegmentCount = new UIntPtr(checked((uint)segments.Length)),
                        ValueKind = ov.ValueKind,
                        EnumVariant = ov.EnumVariant,
                        VecLen = new UIntPtr(checked((uint)ov.VecLen)),
                        Value = ov.ValueKind == RilsFieldPathValueKind.Value || ov.ValueKind == RilsFieldPathValueKind.OptionSome
                            ? ov.Value.ToNative()
                            : default,
                    };
                }

                fixed (byte* targetPointer = targetBytes)
                fixed (NativeFieldPathOverride* overridePointer = nativeOverrides)
                {
                    NativeInterop.Check(NativeMethods.ScriptValueCreateWithPathOverrides(
                        _runtime.Handle,
                        _handle,
                        NativeInterop.Slice(targetPointer, targetBytes.Length),
                        count == 0 ? null : overridePointer,
                        new UIntPtr(checked((uint)count)),
                        out ulong valueHandle));
                    var value = new RilsScriptValue(this, valueHandle);
                    _scriptValues.Add(value);
                    return value;
                }
            }
            finally
            {
                for (int i = 0; i < pins.Length; i++)
                {
                    if (pins[i].IsAllocated) pins[i].Free();
                }
            }
        }

        public unsafe RilsValue Call(string functionName, params RilsValue[] arguments)
        {
            if (functionName == null) throw new ArgumentNullException(nameof(functionName));
            if (arguments == null) throw new ArgumentNullException(nameof(arguments));
            EnsureUsable();

            byte[] nameBytes = Encoding.UTF8.GetBytes(functionName);
            var nativeArguments = new NativeValue[arguments.Length];
            for (int index = 0; index < arguments.Length; index++)
            {
                nativeArguments[index] = arguments[index].ToNative();
            }

            fixed (byte* namePointer = nameBytes)
            fixed (NativeValue* argumentPointer = nativeArguments)
            {
                NativeInterop.Check(NativeMethods.InstanceCall(
                    _runtime.Handle,
                    _handle,
                    NativeInterop.Slice(namePointer, nameBytes.Length),
                    argumentPointer,
                    new UIntPtr(checked((uint)nativeArguments.Length)),
                    out NativeValue result));
                return RilsValue.FromNative(result);
            }
        }

        public RilsValue Execute()
        {
            EnsureUsable();
            NativeInterop.Check(NativeMethods.InstanceExecute(
                _runtime.Handle,
                _handle,
                out NativeValue result));
            return RilsValue.FromNative(result);
        }

        /// Executes a contiguous slice of pre-resolved 2-argument trait calls on this instance
        /// in a single native FFI call. Returns true if every item in `[startIndex, startIndex + count)`
        /// succeeded; otherwise sets `failedOffset` (relative to `startIndex`) and `error`.
        public unsafe bool TryCallMethodBatch2(
            RilsBatchCallItem2[] items,
            int startIndex,
            int count,
            RilsValue sharedArg1,
            out int failedOffset,
            out Exception? error)
        {
            if (items == null) throw new ArgumentNullException(nameof(items));
            if (startIndex < 0 || count < 0 || startIndex + count > items.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }
            EnsureUsable();
            failedOffset = -1;
            error = null;
            if (count == 0)
            {
                return true;
            }

            NativeValue nativeArg1 = sharedArg1.ToNative();
            fixed (RilsBatchCallItem2* basePtr = items)
            {
                int status = NativeMethods.InstanceCallMethodBatch2(
                    _runtime.Handle,
                    _handle,
                    (NativeBatchCallItem2*)(basePtr + startIndex),
                    new UIntPtr(checked((uint)count)),
                    nativeArg1,
                    out UIntPtr nativeFailed);
                if (status == (int)RilsStatus.Ok)
                {
                    return true;
                }
                ulong failed = nativeFailed.ToUInt64();
                failedOffset = failed < (ulong)count ? (int)failed : 0;
                error = NativeInterop.CreateException(status);
                return false;
            }
        }

        public void Dispose()
        {
            if (_handle == 0)
            {
                return;
            }
            if (_module != null) _module.EnsureUsable();
            else _runtime.EnsureUsable();
            foreach (RilsScriptValue value in _scriptValues.ToArray())
            {
                value.Dispose();
            }
            NativeInterop.Check(NativeMethods.InstanceDestroy(_runtime.Handle, _handle));
            _handle = 0;
            if (_module != null) _module.Unregister(this);
            else _runtime.UnregisterSession(this);
        }

        internal RilsRuntime Runtime => _runtime;

        internal RilsModule? Module => _module;

        internal ulong Handle
        {
            get { EnsureUsable(); return _handle; }
        }

        internal void EnsureUsable()
        {
            if (_module != null) _module.EnsureUsable();
            else _runtime.EnsureUsable();
            if (_handle == 0)
            {
                throw new ObjectDisposedException(nameof(RilsInstance));
            }
        }

        internal void Unregister(RilsScriptValue value) => _scriptValues.Remove(value);
    }

    /// Pre-resolved O(1) numeric handle to a trait method on a specific `RilsInstance`.
    public readonly struct RilsTraitMethodHandle
    {
        private readonly RilsInstance? _instance;
        private readonly ulong _handle;

        internal RilsTraitMethodHandle(RilsInstance instance, ulong handle)
        {
            _instance = instance;
            _handle = handle;
        }

        public bool IsValid => _handle != 0 && _instance != null && !_instance.IsDisposed;

        internal RilsInstance? Instance => _instance;

        internal ulong Handle => _handle;

        public ulong RawHandle => _handle;
    }

    /// Blittable 40-byte entry for `RilsInstance.TryCallMethodBatch2` matching native `RilsBatchCallItem2`.
    [StructLayout(LayoutKind.Sequential)]
    public readonly struct RilsBatchCallItem2
    {
        internal readonly ulong ValueHandle;
        internal readonly ulong MethodHandle;
        internal readonly NativeValue Arg0;

        public RilsBatchCallItem2(RilsScriptValue value, RilsTraitMethodHandle method, RilsValue arg0)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            if (value.IsDisposed) throw new ObjectDisposedException(nameof(RilsScriptValue));
            if (!method.IsValid || !ReferenceEquals(method.Instance, value.Instance))
            {
                throw new ArgumentException(
                    "Trait method handle is invalid or belongs to a different RilsInstance.",
                    nameof(method));
            }
            ValueHandle = value.Handle;
            MethodHandle = method.Handle;
            Arg0 = arg0.ToNative();
        }
    }

    /// Field initialization entry passed to `RilsInstance.CreateValueWithFields`.
    public readonly struct RilsFieldOverride
    {
        public uint FieldIndex { get; }
        public bool IsOptionNone { get; }
        public RilsValue Value { get; }

        public RilsFieldOverride(uint fieldIndex, RilsValue value)
        {
            FieldIndex = fieldIndex;
            IsOptionNone = false;
            Value = value;
        }

        private RilsFieldOverride(uint fieldIndex, bool isOptionNone, RilsValue value)
        {
            FieldIndex = fieldIndex;
            IsOptionNone = isOptionNone;
            Value = value;
        }

        public static RilsFieldOverride OptionNone(uint fieldIndex) =>
            new RilsFieldOverride(fieldIndex, true, RilsValue.Unit);

        public static RilsFieldOverride OptionSome(uint fieldIndex, RilsValue value) =>
            new RilsFieldOverride(fieldIndex, false, value);
    }

    /// Nested path initialization entry passed to `RilsInstance.CreateValueWithPathOverrides`.
    public readonly struct RilsFieldPathOverride
    {
        public RilsPathSegment[] Segments { get; }
        public RilsFieldPathValueKind ValueKind { get; }
        public uint EnumVariant { get; }
        public int VecLen { get; }
        public RilsValue Value { get; }

        public RilsFieldPathOverride(
            RilsPathSegment[] segments,
            RilsFieldPathValueKind valueKind,
            uint enumVariant = 0,
            int vecLen = 0,
            RilsValue value = default)
        {
            Segments = segments ?? throw new ArgumentNullException(nameof(segments));
            ValueKind = valueKind;
            EnumVariant = enumVariant;
            VecLen = vecLen;
            Value = value;
        }

        public static RilsFieldPathOverride Leaf(RilsPathSegment[] segments, RilsValue value) =>
            new RilsFieldPathOverride(segments, RilsFieldPathValueKind.Value, value: value);

        public static RilsFieldPathOverride OptionNone(RilsPathSegment[] segments) =>
            new RilsFieldPathOverride(segments, RilsFieldPathValueKind.OptionNone);

        public static RilsFieldPathOverride OptionSome(RilsPathSegment[] segments, RilsValue value) =>
            new RilsFieldPathOverride(segments, RilsFieldPathValueKind.OptionSome, value: value);

        public static RilsFieldPathOverride Enum(RilsPathSegment[] segments, uint variantIndex) =>
            new RilsFieldPathOverride(segments, RilsFieldPathValueKind.EnumVariant, enumVariant: variantIndex);

        public static RilsFieldPathOverride OptionSomeEnum(RilsPathSegment[] segments, uint variantIndex) =>
            new RilsFieldPathOverride(segments, RilsFieldPathValueKind.OptionSomeEnum, enumVariant: variantIndex);

        public static RilsFieldPathOverride VecLength(RilsPathSegment[] segments, int length) =>
            new RilsFieldPathOverride(segments, RilsFieldPathValueKind.VecLen, vecLen: length);
    }

    public sealed class RilsScriptValue : IDisposable
    {
        private readonly RilsInstance _instance;
        private ulong _handle;

        internal RilsScriptValue(RilsInstance instance, ulong handle)
        {
            _instance = instance;
            _handle = handle;
        }

        public bool IsDisposed => _handle == 0;

        internal RilsInstance Instance => _instance;

        internal ulong Handle => _handle;

        public ulong RawHandle => _handle;

        /// Reads field `fieldIndex` from this persistent struct value (`isOptionNone` is true for `Option::None`).
        public RilsValue GetField(uint fieldIndex, out bool isOptionNone)
        {
            EnsureUsable();
            NativeInterop.Check(NativeMethods.ScriptValueGetField(
                _instance.Runtime.Handle,
                _instance.Handle,
                _handle,
                fieldIndex,
                out uint isNone,
                out NativeValue nativeVal));
            isOptionNone = isNone != 0;
            return isOptionNone ? RilsValue.Unit : RilsValue.FromNative(nativeVal);
        }

        /// Overwrites field `fieldIndex` on this persistent struct value.
        public void SetField(uint fieldIndex, bool isOptionNone, RilsValue value)
        {
            EnsureUsable();
            NativeInterop.Check(NativeMethods.ScriptValueSetField(
                _instance.Runtime.Handle,
                _instance.Handle,
                _handle,
                fieldIndex,
                isOptionNone ? 1U : 0U,
                isOptionNone ? default : value.ToNative()));
        }

        /// Reads a nested field, enum variant, `Option<T>`, or `Vec<T>` length at `segments`.
        public unsafe RilsValue GetPath(
            ReadOnlySpan<RilsPathSegment> segments,
            out RilsFieldPathValueKind valueKind,
            out uint enumVariant,
            out int vecLen)
        {
            EnsureUsable();
            fixed (RilsPathSegment* segPtr = segments)
            {
                NativeInterop.Check(NativeMethods.ScriptValueGetPath(
                    _instance.Runtime.Handle,
                    _instance.Handle,
                    _handle,
                    segments.Length == 0 ? null : segPtr,
                    new UIntPtr(checked((uint)segments.Length)),
                    out valueKind,
                    out enumVariant,
                    out UIntPtr nativeVecLen,
                    out NativeValue nativeVal));
                vecLen = checked((int)nativeVecLen.ToUInt64());
                return valueKind == RilsFieldPathValueKind.Value || valueKind == RilsFieldPathValueKind.OptionSome
                    ? RilsValue.FromNative(nativeVal)
                    : RilsValue.Unit;
            }
        }

        /// Writes a nested field, enum variant, `Option<T>`, or resizes a `Vec<T>` at `segments`.
        public unsafe void SetPath(
            ReadOnlySpan<RilsPathSegment> segments,
            RilsFieldPathValueKind valueKind,
            uint enumVariant = 0,
            int vecLen = 0,
            RilsValue value = default)
        {
            EnsureUsable();
            fixed (RilsPathSegment* segPtr = segments)
            {
                NativeInterop.Check(NativeMethods.ScriptValueSetPath(
                    _instance.Runtime.Handle,
                    _instance.Handle,
                    _handle,
                    segments.Length == 0 ? null : segPtr,
                    new UIntPtr(checked((uint)segments.Length)),
                    valueKind,
                    enumVariant,
                    new UIntPtr(checked((uint)vecLen)),
                    valueKind == RilsFieldPathValueKind.Value || valueKind == RilsFieldPathValueKind.OptionSome
                        ? value.ToNative()
                        : default));
            }
        }

        /// Zero-GC invocation of a pre-resolved trait method with 0 arguments.
        public unsafe RilsValue CallMethod(RilsTraitMethodHandle method)
        {
            EnsureUsableForMethod(method);
            NativeInterop.Check(NativeMethods.ScriptValueCallMethod(
                _instance.Runtime.Handle,
                _instance.Handle,
                _handle,
                method.Handle,
                null,
                UIntPtr.Zero,
                out NativeValue result));
            return RilsValue.FromNative(result);
        }

        /// Zero-GC invocation of a pre-resolved trait method with 1 argument (stack-allocated).
        public unsafe RilsValue CallMethod(RilsTraitMethodHandle method, RilsValue arg0)
        {
            EnsureUsableForMethod(method);
            NativeValue nativeArg0 = arg0.ToNative();
            NativeInterop.Check(NativeMethods.ScriptValueCallMethod(
                _instance.Runtime.Handle,
                _instance.Handle,
                _handle,
                method.Handle,
                &nativeArg0,
                new UIntPtr(1),
                out NativeValue result));
            return RilsValue.FromNative(result);
        }

        /// Zero-GC invocation of a pre-resolved trait method with 2 arguments (stack-allocated).
        public unsafe RilsValue CallMethod(RilsTraitMethodHandle method, RilsValue arg0, RilsValue arg1)
        {
            EnsureUsableForMethod(method);
            NativeValue* nativeArgs = stackalloc NativeValue[2];
            nativeArgs[0] = arg0.ToNative();
            nativeArgs[1] = arg1.ToNative();
            NativeInterop.Check(NativeMethods.ScriptValueCallMethod(
                _instance.Runtime.Handle,
                _instance.Handle,
                _handle,
                method.Handle,
                nativeArgs,
                new UIntPtr(2),
                out NativeValue result));
            return RilsValue.FromNative(result);
        }

        /// Zero-GC invocation of a pre-resolved trait method with 3 arguments (stack-allocated).
        public unsafe RilsValue CallMethod(RilsTraitMethodHandle method, RilsValue arg0, RilsValue arg1, RilsValue arg2)
        {
            EnsureUsableForMethod(method);
            NativeValue* nativeArgs = stackalloc NativeValue[3];
            nativeArgs[0] = arg0.ToNative();
            nativeArgs[1] = arg1.ToNative();
            nativeArgs[2] = arg2.ToNative();
            NativeInterop.Check(NativeMethods.ScriptValueCallMethod(
                _instance.Runtime.Handle,
                _instance.Handle,
                _handle,
                method.Handle,
                nativeArgs,
                new UIntPtr(3),
                out NativeValue result));
            return RilsValue.FromNative(result);
        }

        /// Zero-GC invocation of a pre-resolved trait method with an arbitrary stack span of arguments.
        public unsafe RilsValue CallMethod(RilsTraitMethodHandle method, ReadOnlySpan<RilsValue> arguments)
        {
            EnsureUsableForMethod(method);
            int count = arguments.Length;
            NativeValue* nativeArgs = stackalloc NativeValue[count == 0 ? 1 : count];
            for (int index = 0; index < count; index++)
            {
                nativeArgs[index] = arguments[index].ToNative();
            }
            NativeInterop.Check(NativeMethods.ScriptValueCallMethod(
                _instance.Runtime.Handle,
                _instance.Handle,
                _handle,
                method.Handle,
                count == 0 ? null : nativeArgs,
                new UIntPtr(checked((uint)count)),
                out NativeValue result));
            return RilsValue.FromNative(result);
        }

        /// Zero-GC invocation of a pre-resolved ref-payload trait method with 1 prefix argument
        /// and a borrowed immutable `&E` payload handle (e.g. `OnEvent<E>::on_event(&mut self, host, &event)`).
        public unsafe RilsValue CallMethodWithRefPayload(
            RilsTraitMethodHandle method,
            RilsValue arg0,
            ulong payloadHandle)
        {
            EnsureUsableForMethod(method);
            NativeValue nativeArg0 = arg0.ToNative();
            NativeInterop.Check(NativeMethods.ScriptValueCallMethodWithRefPayload(
                _instance.Runtime.Handle,
                _instance.Handle,
                _handle,
                method.Handle,
                &nativeArg0,
                new UIntPtr(1),
                payloadHandle,
                out NativeValue result));
            return RilsValue.FromNative(result);
        }

        /// Zero-GC invocation of a pre-resolved ref-payload trait method with an arbitrary prefix span
        /// and a borrowed immutable `&E` payload handle.
        public unsafe RilsValue CallMethodWithRefPayload(
            RilsTraitMethodHandle method,
            ReadOnlySpan<RilsValue> prefixArguments,
            ulong payloadHandle)
        {
            EnsureUsableForMethod(method);
            int count = prefixArguments.Length;
            NativeValue* nativeArgs = stackalloc NativeValue[count == 0 ? 1 : count];
            for (int index = 0; index < count; index++)
            {
                nativeArgs[index] = prefixArguments[index].ToNative();
            }
            NativeInterop.Check(NativeMethods.ScriptValueCallMethodWithRefPayload(
                _instance.Runtime.Handle,
                _instance.Handle,
                _handle,
                method.Handle,
                count == 0 ? null : nativeArgs,
                new UIntPtr(checked((uint)count)),
                payloadHandle,
                out NativeValue result));
            return RilsValue.FromNative(result);
        }

        private void EnsureUsableForMethod(RilsTraitMethodHandle method)
        {
            EnsureUsable();
            if (method.Handle == 0 || !ReferenceEquals(method.Instance, _instance))
            {
                throw new ArgumentException(
                    "Trait method handle is invalid or belongs to a different RilsInstance.",
                    nameof(method));
            }
        }

        public unsafe RilsValue CallTrait(
            string traitName,
            string methodName,
            params RilsValue[] arguments)
        {
            if (arguments == null) throw new ArgumentNullException(nameof(arguments));
            var typedArguments = new RilsHostArgument[arguments.Length];
            for (int index = 0; index < arguments.Length; index++)
            {
                typedArguments[index] = RilsHostArgument.From(arguments[index]);
            }
            return CallTraitTyped(traitName, methodName, typedArguments);
        }

        public unsafe RilsValue CallTraitTyped(
            string traitName,
            string methodName,
            params RilsHostArgument[] arguments)
        {
            if (traitName == null) throw new ArgumentNullException(nameof(traitName));
            if (methodName == null) throw new ArgumentNullException(nameof(methodName));
            if (arguments == null) throw new ArgumentNullException(nameof(arguments));
            EnsureUsable();

            byte[] traitBytes = Encoding.UTF8.GetBytes(traitName);
            byte[] methodBytes = Encoding.UTF8.GetBytes(methodName);
            var nativeArguments = new NativeValue[arguments.Length];
            var nativeTypes = new NativeHostParameter[arguments.Length];
            var logicalTypes = new byte[arguments.Length][];
            var pins = new GCHandle[arguments.Length];
            for (int index = 0; index < arguments.Length; index++)
            {
                nativeArguments[index] = arguments[index].Value.ToNative();
                string? logicalType = arguments[index].Parameter.LogicalTypeName;
                logicalTypes[index] = logicalType == null
                    ? Array.Empty<byte>()
                    : Encoding.UTF8.GetBytes(logicalType);
                byte* logicalPointer = null;
                if (logicalTypes[index].Length != 0)
                {
                    pins[index] = GCHandle.Alloc(logicalTypes[index], GCHandleType.Pinned);
                    logicalPointer = (byte*)pins[index].AddrOfPinnedObject();
                }
                nativeTypes[index] = new NativeHostParameter
                {
                    LogicalType = NativeInterop.Slice(logicalPointer, logicalTypes[index].Length),
                    TransportTag = arguments[index].Parameter.Tag,
                };
            }
            try
            {
                fixed (byte* traitPointer = traitBytes)
                fixed (byte* methodPointer = methodBytes)
                fixed (NativeValue* argumentPointer = nativeArguments)
                fixed (NativeHostParameter* typePointer = nativeTypes)
                {
                    NativeInterop.Check(NativeMethods.ScriptValueCallTrait(
                        _instance.Runtime.Handle,
                        _instance.Handle,
                        _handle,
                        NativeInterop.Slice(traitPointer, traitBytes.Length),
                        NativeInterop.Slice(methodPointer, methodBytes.Length),
                        argumentPointer,
                        typePointer,
                        new UIntPtr(checked((uint)nativeArguments.Length)),
                        out NativeValue result));
                    return RilsValue.FromNative(result);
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

        public void Dispose()
        {
            if (_handle == 0)
            {
                return;
            }
            _instance.EnsureUsable();
            NativeInterop.Check(NativeMethods.ScriptValueDestroy(
                _instance.Runtime.Handle,
                _handle));
            _handle = 0;
            _instance.Unregister(this);
        }

        private void EnsureUsable()
        {
            _instance.EnsureUsable();
            if (_handle == 0)
            {
                throw new ObjectDisposedException(nameof(RilsScriptValue));
            }
        }
    }
}
