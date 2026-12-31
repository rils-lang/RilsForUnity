#nullable enable
using System;
using System.Text;

namespace Rils.CSharp
{
    /// Live inspection handle valid ONLY synchronously inside a debugger pause callback
    /// on the VM thread.
    public readonly struct RilsDebugPauseContext
    {
        private readonly IntPtr _pauseCtx;

        internal RilsDebugPauseContext(IntPtr pauseCtx, RilsDebugStopReason reason, string exceptionMessage)
        {
            _pauseCtx = pauseCtx;
            Reason = reason;
            ExceptionMessage = exceptionMessage ?? string.Empty;
        }

        public RilsDebugStopReason Reason { get; }

        public string ExceptionMessage { get; }

        public bool IsValid => _pauseCtx != IntPtr.Zero;

        public unsafe string GetStackFramesJson()
        {
            IntPtr ctx = _pauseCtx;
            if (ctx == IntPtr.Zero) return "[]";
            return ReadJson((byte* buf, UIntPtr cap, out UIntPtr len) =>
                NativeMethods.DebugPauseStackFramesJson(ctx, buf, cap, out len));
        }

        public unsafe string GetFrameVariablesJson(uint frameId)
        {
            IntPtr ctx = _pauseCtx;
            if (ctx == IntPtr.Zero) return "[]";
            return ReadJson((byte* buf, UIntPtr cap, out UIntPtr len) =>
                NativeMethods.DebugPauseFrameVariablesJson(ctx, frameId, buf, cap, out len));
        }

        public unsafe string ExpandVariableJson(uint variablesReference)
        {
            IntPtr ctx = _pauseCtx;
            if (ctx == IntPtr.Zero || variablesReference == 0) return "[]";
            return ReadJson((byte* buf, UIntPtr cap, out UIntPtr len) =>
                NativeMethods.DebugPauseExpandVariableJson(ctx, variablesReference, buf, cap, out len));
        }

        public unsafe string EvaluateJson(uint frameId, string expression)
        {
            IntPtr ctx = _pauseCtx;
            if (ctx == IntPtr.Zero) return "{\"ok\":false,\"error\":\"invalid pause context\"}";
            byte[] exprBytes = Encoding.UTF8.GetBytes(expression ?? string.Empty);
            fixed (byte* exprPtr = exprBytes)
            {
                NativeSlice slice = NativeInterop.Slice(exprPtr, exprBytes.Length);
                return ReadJson((byte* buf, UIntPtr cap, out UIntPtr len) =>
                    NativeMethods.DebugPauseEvaluateJson(ctx, frameId, slice, buf, cap, out len));
            }
        }

        private unsafe delegate int JsonReader(byte* buffer, UIntPtr capacity, out UIntPtr outLength);

        private static unsafe string ReadJson(JsonReader reader)
        {
            byte[] buffer = new byte[16384];
            fixed (byte* ptr = buffer)
            {
                int status = reader(ptr, new UIntPtr((uint)buffer.Length), out UIntPtr needed);
                ulong neededU64 = needed.ToUInt64();
                if (status == (int)RilsStatus.Ok)
                {
                    return Encoding.UTF8.GetString(buffer, 0, checked((int)neededU64));
                }
                if (neededU64 > (ulong)buffer.Length && neededU64 <= int.MaxValue)
                {
                    byte[] grown = new byte[checked((int)neededU64)];
                    fixed (byte* grownPtr = grown)
                    {
                        NativeInterop.Check(reader(grownPtr, new UIntPtr((uint)grown.Length), out UIntPtr written));
                        return Encoding.UTF8.GetString(grown, 0, checked((int)written.ToUInt64()));
                    }
                }
                NativeInterop.Check(status);
                return string.Empty;
            }
        }
    }

    /// Thread-safe debugger controller bound to a `RilsRuntime`.
    /// Control methods (`SetAttached`, `SetBreakpoints`, `RequestPause`, etc.) can safely be invoked
    /// from background DAP networking threads while the VM executes on the Unity main thread.
    public sealed class RilsDebugController
    {
        private readonly object _lock = new object();
        private ulong _runtimeHandle;
        private NativeDebugPauseCallback? _nativeCallback;
        private Func<RilsDebugPauseContext, RilsDebugResumeAction>? _pauseHandler;

        internal RilsDebugController(ulong runtimeHandle)
        {
            _runtimeHandle = runtimeHandle;
        }

        public bool IsValid
        {
            get
            {
                lock (_lock)
                {
                    return _runtimeHandle != 0;
                }
            }
        }

        internal void Invalidate()
        {
            lock (_lock)
            {
                if (_runtimeHandle != 0)
                {
                    try
                    {
                        NativeMethods.DebugSetAttached(_runtimeHandle, 0);
                        NativeMethods.DebugSetPauseCallback(_runtimeHandle, null, IntPtr.Zero);
                    }
                    catch
                    {
                        // Ignore during teardown.
                    }
                    _runtimeHandle = 0;
                }
                _nativeCallback = null;
                _pauseHandler = null;
            }
        }

        public void SetAttached(bool attached)
        {
            lock (_lock)
            {
                if (_runtimeHandle == 0) return;
                NativeInterop.Check(NativeMethods.DebugSetAttached(_runtimeHandle, attached ? 1u : 0u));
            }
        }

        public void SetBreakOnException(bool enabled)
        {
            lock (_lock)
            {
                if (_runtimeHandle == 0) return;
                NativeInterop.Check(NativeMethods.DebugSetBreakOnException(_runtimeHandle, enabled ? 1u : 0u));
            }
        }

        public void RequestPause()
        {
            lock (_lock)
            {
                if (_runtimeHandle == 0) return;
                NativeInterop.Check(NativeMethods.DebugRequestPause(_runtimeHandle));
            }
        }

        public unsafe void SetBreakpoints(string sourcePath, uint[]? lines)
        {
            if (sourcePath == null) throw new ArgumentNullException(nameof(sourcePath));
            lock (_lock)
            {
                if (_runtimeHandle == 0) return;
                byte[] pathBytes = Encoding.UTF8.GetBytes(sourcePath);
                fixed (byte* pathPtr = pathBytes)
                {
                    NativeSlice pathSlice = NativeInterop.Slice(pathPtr, pathBytes.Length);
                    if (lines == null || lines.Length == 0)
                    {
                        NativeInterop.Check(NativeMethods.DebugSetBreakpoints(
                            _runtimeHandle,
                            pathSlice,
                            null,
                            UIntPtr.Zero));
                    }
                    else
                    {
                        fixed (uint* linesPtr = lines)
                        {
                            NativeInterop.Check(NativeMethods.DebugSetBreakpoints(
                                _runtimeHandle,
                                pathSlice,
                                linesPtr,
                                new UIntPtr(checked((uint)lines.Length))));
                        }
                    }
                }
            }
        }

        public void ClearBreakpoints()
        {
            lock (_lock)
            {
                if (_runtimeHandle == 0) return;
                NativeInterop.Check(NativeMethods.DebugClearBreakpoints(_runtimeHandle));
            }
        }

        public void SetPauseHandler(Func<RilsDebugPauseContext, RilsDebugResumeAction>? handler)
        {
            lock (_lock)
            {
                if (_runtimeHandle == 0) return;
                _pauseHandler = handler;
                _nativeCallback = handler == null ? null : DispatchPause;
                NativeInterop.Check(NativeMethods.DebugSetPauseCallback(
                    _runtimeHandle,
                    _nativeCallback,
                    IntPtr.Zero));
            }
        }

        private uint DispatchPause(
            IntPtr userData,
            IntPtr pauseContext,
            uint stopReason,
            NativeSlice exceptionMessage)
        {
            try
            {
                Func<RilsDebugPauseContext, RilsDebugResumeAction>? handler = _pauseHandler;
                if (handler == null)
                {
                    return (uint)RilsDebugResumeAction.Continue;
                }
                string exc = NativeInterop.ReadUtf8(exceptionMessage);
                var ctx = new RilsDebugPauseContext(pauseContext, (RilsDebugStopReason)stopReason, exc);
                return (uint)handler(ctx);
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine($"Rils debug pause handler threw: {exception}");
                return (uint)RilsDebugResumeAction.Continue;
            }
        }
    }
}
