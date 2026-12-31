#nullable enable
#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Rils.CSharp;

namespace Rils.Unity
{
    /// Embedded Debug Adapter Protocol (DAP) TCP server for source-level Rils debugging.
    /// Compiled only in Unity Editor and Development Builds (`UNITY_EDITOR || DEVELOPMENT_BUILD`);
    /// incurs zero overhead when no DAP client is attached.
    public sealed class RilsDapServer : IDisposable
    {
        public const int DefaultPort = 27910;
        private const int FrameScopeRefBase = 1_000_000;

        private readonly object _controllerLock = new object();
        private RilsDebugController _controller;
        private readonly Dictionary<string, uint[]> _activeBreakpoints =
            new Dictionary<string, uint[]>(StringComparer.OrdinalIgnoreCase);
        private bool _breakOnException;
        private bool _clientAttached;

        private readonly IPAddress _bindAddress;
        private readonly int _requestedPort;
        private readonly string? _projectRootPath;

        private readonly object _sendLock = new object();
        private readonly object _clientLock = new object();
        private readonly ConcurrentDictionary<string, string> _clientSourcePaths =
            new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Main-thread pause coordination
        private readonly ConcurrentQueue<Action<RilsDebugPauseContext>> _pauseWorkQueue =
            new ConcurrentQueue<Action<RilsDebugPauseContext>>();
        private readonly AutoResetEvent _pauseWakeEvent = new AutoResetEvent(false);
        private volatile bool _isPaused;
        private int _resumeAction = -1; // -1 = waiting, >=0 = (int)RilsDebugResumeAction

        private TcpListener? _listener;
        private Thread? _acceptThread;
        private TcpClient? _activeClient;
        private NetworkStream? _activeStream;
        private volatile bool _running;
        private volatile bool _clientConnected;
        private volatile bool _disposed;
        private int _seqCounter;

        public RilsDapServer(
            RilsDebugController controller,
            IPAddress? bindAddress = null,
            int port = DefaultPort,
            string? projectRootPath = null)
        {
            _controller = controller ?? throw new ArgumentNullException(nameof(controller));
            _bindAddress = bindAddress ?? IPAddress.Loopback;
            _requestedPort = port;
            _projectRootPath = string.IsNullOrWhiteSpace(projectRootPath)
                ? null
                : Path.GetFullPath(projectRootPath);
        }

        public bool IsListening => _running && _listener != null;

        public bool IsClientConnected => _clientConnected;

        public bool IsPaused => _isPaused;

        public int ListeningPort { get; private set; }

        public string BindHost => _bindAddress.ToString();

        public void Start()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(RilsDapServer));
            if (_running) return;

            _listener = new TcpListener(_bindAddress, _requestedPort);
            _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _listener.Start();
            ListeningPort = ((IPEndPoint)_listener.LocalEndpoint).Port;

            lock (_controllerLock)
            {
                _controller.SetPauseHandler(OnVmPause);
            }
            _running = true;

            _acceptThread = new Thread(AcceptLoop)
            {
                IsBackground = true,
                Name = $"RilsDapServer:{ListeningPort}",
            };
            _acceptThread.Start();
        }

        public void Stop()
        {
            if (!_running) return;
            _running = false;

            lock (_controllerLock)
            {
                _activeBreakpoints.Clear();
                _breakOnException = false;
                _clientAttached = false;
                try { _controller.SetAttached(false); } catch { }
                try { _controller.ClearBreakpoints(); } catch { }
                try { _controller.SetPauseHandler(null); } catch { }
            }

            SignalResume(RilsDebugResumeAction.Detach);
            CloseActiveClient();

            try { _listener?.Stop(); } catch { }
            _listener = null;

            if (_acceptThread != null && _acceptThread.IsAlive && Thread.CurrentThread != _acceptThread)
            {
                _acceptThread.Join(500);
            }
            _acceptThread = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            _pauseWakeEvent.Dispose();
        }

        /// Atomically rebinds this running DAP TCP server onto a newly created `RilsDebugController`
        /// (e.g., across a Play Mode hot-reload) without disconnecting the attached IDE client,
        /// replaying all active breakpoints and exception-break settings onto the new VM.
        public void RebindController(RilsDebugController newController)
        {
            if (newController == null) throw new ArgumentNullException(nameof(newController));
            if (_disposed) return;

            lock (_controllerLock)
            {
                RilsDebugController oldController = _controller;
                if (ReferenceEquals(oldController, newController)) return;

                try { oldController.SetPauseHandler(null); } catch { }
                try { oldController.SetAttached(false); } catch { }

                _controller = newController;
                if (_running)
                {
                    _controller.SetPauseHandler(OnVmPause);
                    if (_clientConnected && _clientAttached)
                    {
                        _controller.SetBreakOnException(_breakOnException);
                        foreach (KeyValuePair<string, uint[]> kv in _activeBreakpoints)
                        {
                            _controller.SetBreakpoints(kv.Key, kv.Value);
                        }
                        _controller.SetAttached(true);
                    }
                }
            }
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                TcpClient? client = null;
                try
                {
                    TcpListener? listener = _listener;
                    if (listener == null) break;
                    client = listener.AcceptTcpClient();
                    client.NoDelay = true;
                }
                catch (SocketException)
                {
                    if (!_running) break;
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch
                {
                    if (!_running) break;
                    continue;
                }

                if (client == null) continue;
                HandleClientSession(client);
            }
        }

        private void HandleClientSession(TcpClient client)
        {
            lock (_clientLock)
            {
                CloseActiveClientLocked();
                _activeClient = client;
                _activeStream = client.GetStream();
                _clientConnected = true;
                _clientSourcePaths.Clear();
            }

            try
            {
                NetworkStream stream = client.GetStream();
                while (_running && _clientConnected)
                {
                    string? payload = ReadDapMessage(stream);
                    if (payload == null) break;
                    ProcessDapRequest(payload);
                }
            }
            catch
            {
                // Client disconnected or stream closed.
            }
            finally
            {
                _clientConnected = false;
                lock (_controllerLock)
                {
                    _activeBreakpoints.Clear();
                    _breakOnException = false;
                    _clientAttached = false;
                    try
                    {
                        _controller.ClearBreakpoints();
                        _controller.SetBreakOnException(false);
                        _controller.SetAttached(false);
                    }
                    catch
                    {
                        // Runtime may already be disposed.
                    }
                }
                SignalResume(RilsDebugResumeAction.Detach);
                CloseActiveClient();
            }
        }

        private void CloseActiveClient()
        {
            lock (_clientLock)
            {
                CloseActiveClientLocked();
            }
        }

        private void CloseActiveClientLocked()
        {
            _clientConnected = false;
            try { _activeStream?.Close(); } catch { }
            try { _activeClient?.Close(); } catch { }
            _activeStream = null;
            _activeClient = null;
        }

        /// Executes synchronously on the Unity main thread when the VM hits a breakpoint, step, pause, or exception.
        private RilsDebugResumeAction OnVmPause(RilsDebugPauseContext ctx)
        {
            if (!_running || !_clientConnected)
            {
                return RilsDebugResumeAction.Detach;
            }

            Interlocked.Exchange(ref _resumeAction, -1);
            // Clear stale work items from any prior pause.
            while (_pauseWorkQueue.TryDequeue(out _)) { }
            _isPaused = true;

            try
            {
                string reasonStr = ctx.Reason switch
                {
                    RilsDebugStopReason.Breakpoint => "breakpoint",
                    RilsDebugStopReason.Step => "step",
                    RilsDebugStopReason.Pause => "pause",
                    RilsDebugStopReason.Exception => "exception",
                    _ => "pause",
                };

                var body = new StringBuilder(128);
                body.Append("{\"reason\":");
                AppendJsonString(body, reasonStr);
                body.Append(",\"threadId\":1,\"allThreadsStopped\":true");
                if (ctx.Reason == RilsDebugStopReason.Exception && !string.IsNullOrEmpty(ctx.ExceptionMessage))
                {
                    body.Append(",\"description\":\"Rils Runtime Exception\",\"text\":");
                    AppendJsonString(body, ctx.ExceptionMessage);
                }
                body.Append('}');
                SendEvent("stopped", body.ToString());

                while (_running && _clientConnected && Volatile.Read(ref _resumeAction) < 0)
                {
                    bool didWork = false;
                    while (_pauseWorkQueue.TryDequeue(out Action<RilsDebugPauseContext>? work))
                    {
                        didWork = true;
                        try
                        {
                            work(ctx);
                        }
                        catch
                        {
                            // Work wrapper reports its own errors.
                        }
                    }

                    if (!didWork && Volatile.Read(ref _resumeAction) < 0 && _running && _clientConnected)
                    {
                        _pauseWakeEvent.WaitOne(20);
                    }
                }

                int chosen = Volatile.Read(ref _resumeAction);
                return chosen >= 0
                    ? (RilsDebugResumeAction)chosen
                    : RilsDebugResumeAction.Detach;
            }
            finally
            {
                _isPaused = false;
                while (_pauseWorkQueue.TryDequeue(out Action<RilsDebugPauseContext>? leftover))
                {
                    // Notify any blocked reader thread that the pause ended.
                    try { leftover(default); } catch { }
                }
            }
        }

        private void SignalResume(RilsDebugResumeAction action)
        {
            Interlocked.Exchange(ref _resumeAction, (int)action);
            try { _pauseWakeEvent.Set(); } catch { }
        }

        private bool TryRunOnPausedVm<T>(Func<RilsDebugPauseContext, T> func, out T result)
        {
            result = default!;
            if (!_isPaused) return false;

            using var done = new ManualResetEventSlim(false);
            T localResult = default!;
            bool ran = false;

            _pauseWorkQueue.Enqueue(ctx =>
            {
                try
                {
                    if (ctx.IsValid)
                    {
                        localResult = func(ctx);
                        ran = true;
                    }
                }
                finally
                {
                    done.Set();
                }
            });
            try { _pauseWakeEvent.Set(); } catch { }

            // Wait while paused; break out if pause ends before dequeued.
            while (!done.Wait(25))
            {
                if (!_isPaused || !_running || !_clientConnected)
                {
                    break;
                }
            }

            if (ran)
            {
                result = localResult;
                return true;
            }
            return false;
        }

        private void ProcessDapRequest(string json)
        {
            DapJson.Node? root = DapJson.Parse(json);
            if (root == null || root.Object == null) return;

            string type = root.GetString("type");
            if (!string.Equals(type, "request", StringComparison.Ordinal)) return;

            int requestSeq = root.GetInt("seq");
            string command = root.GetString("command");
            DapJson.Node? args = root.Get("arguments");

            switch (command)
            {
                case "initialize":
                    HandleInitialize(requestSeq);
                    break;
                case "attach":
                case "launch":
                    HandleAttach(requestSeq);
                    break;
                case "setBreakpoints":
                    HandleSetBreakpoints(requestSeq, args);
                    break;
                case "setExceptionBreakpoints":
                    HandleSetExceptionBreakpoints(requestSeq, args);
                    break;
                case "configurationDone":
                    SendResponse(requestSeq, command, "{}");
                    break;
                case "threads":
                    SendResponse(requestSeq, command,
                        "{\"threads\":[{\"id\":1,\"name\":\"Unity Main Thread (Rils VM)\"}]}");
                    break;
                case "pause":
                    lock (_controllerLock)
                    {
                        _controller.RequestPause();
                    }
                    SendResponse(requestSeq, command, "{}");
                    break;
                case "stackTrace":
                    HandleStackTrace(requestSeq, args);
                    break;
                case "scopes":
                    HandleScopes(requestSeq, args);
                    break;
                case "variables":
                    HandleVariables(requestSeq, args);
                    break;
                case "evaluate":
                    HandleEvaluate(requestSeq, args);
                    break;
                case "continue":
                    SignalResume(RilsDebugResumeAction.Continue);
                    SendResponse(requestSeq, command, "{\"allThreadsContinued\":true}");
                    break;
                case "next":
                    SignalResume(RilsDebugResumeAction.StepOver);
                    SendResponse(requestSeq, command, "{}");
                    break;
                case "stepIn":
                    SignalResume(RilsDebugResumeAction.StepInto);
                    SendResponse(requestSeq, command, "{}");
                    break;
                case "stepOut":
                    SignalResume(RilsDebugResumeAction.StepOut);
                    SendResponse(requestSeq, command, "{}");
                    break;
                case "disconnect":
                case "terminate":
                    lock (_controllerLock)
                    {
                        _activeBreakpoints.Clear();
                        _breakOnException = false;
                        _clientAttached = false;
                        _controller.ClearBreakpoints();
                        _controller.SetBreakOnException(false);
                        _controller.SetAttached(false);
                    }
                    SignalResume(RilsDebugResumeAction.Detach);
                    SendResponse(requestSeq, command, "{}");
                    _clientConnected = false;
                    break;
                default:
                    SendResponse(requestSeq, command, "{}");
                    break;
            }
        }

        private void HandleInitialize(int requestSeq)
        {
            const string capabilities =
                "{" +
                "\"supportsConfigurationDoneRequest\":true," +
                "\"supportsEvaluateForHovers\":true," +
                "\"supportsSetVariable\":false," +
                "\"supportsStepBack\":false," +
                "\"supportsRestartFrame\":false," +
                "\"supportsTerminateRequest\":true," +
                "\"exceptionBreakpointFilters\":[" +
                "{\"filter\":\"all\",\"label\":\"All Rils Runtime Exceptions\",\"default\":false}" +
                "]" +
                "}";
            SendResponse(requestSeq, "initialize", capabilities);
            SendEvent("initialized", "{}");
        }

        private void HandleAttach(int requestSeq)
        {
            lock (_controllerLock)
            {
                _clientAttached = true;
                _controller.SetAttached(true);
            }
            SendResponse(requestSeq, "attach", "{}");
        }

        private void HandleSetBreakpoints(int requestSeq, DapJson.Node? args)
        {
            DapJson.Node? source = args?.Get("source");
            string sourcePath = source?.GetString("path") ?? string.Empty;
            if (string.IsNullOrEmpty(sourcePath))
            {
                sourcePath = source?.GetString("name") ?? string.Empty;
            }

            if (!string.IsNullOrEmpty(sourcePath))
            {
                string norm = NormalizePath(sourcePath);
                _clientSourcePaths[norm] = sourcePath;
            }

            var lineList = new List<uint>();
            DapJson.Node? bps = args?.Get("breakpoints");
            if (bps?.Array != null)
            {
                for (int i = 0; i < bps.Array.Count; i++)
                {
                    int line = bps.Array[i].GetInt("line");
                    if (line > 0) lineList.Add((uint)line);
                }
            }
            else
            {
                // Legacy DAP fallback (`lines` array)
                DapJson.Node? legacyLines = args?.Get("lines");
                if (legacyLines?.Array != null)
                {
                    for (int i = 0; i < legacyLines.Array.Count; i++)
                    {
                        int line = (int)legacyLines.Array[i].Number;
                        if (line > 0) lineList.Add((uint)line);
                    }
                }
            }

            if (!string.IsNullOrEmpty(sourcePath))
            {
                uint[] lineArray = lineList.ToArray();
                lock (_controllerLock)
                {
                    if (lineArray.Length == 0)
                    {
                        _activeBreakpoints.Remove(sourcePath);
                    }
                    else
                    {
                        _activeBreakpoints[sourcePath] = lineArray;
                    }
                    _controller.SetBreakpoints(sourcePath, lineArray);
                }
            }

            var sb = new StringBuilder(lineList.Count * 40 + 32);
            sb.Append("{\"breakpoints\":[");
            for (int i = 0; i < lineList.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append("{\"verified\":true,\"line\":");
                sb.Append(lineList[i]);
                sb.Append('}');
            }
            sb.Append("]}");
            SendResponse(requestSeq, "setBreakpoints", sb.ToString());
        }

        private void HandleSetExceptionBreakpoints(int requestSeq, DapJson.Node? args)
        {
            bool breakOnExc = false;
            DapJson.Node? filters = args?.Get("filters");
            if (filters?.Array != null)
            {
                for (int i = 0; i < filters.Array.Count; i++)
                {
                    string f = filters.Array[i].String ?? string.Empty;
                    if (string.Equals(f, "all", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(f, "uncaught", StringComparison.OrdinalIgnoreCase))
                    {
                        breakOnExc = true;
                        break;
                    }
                }
            }
            lock (_controllerLock)
            {
                _breakOnException = breakOnExc;
                _controller.SetBreakOnException(breakOnExc);
            }
            SendResponse(requestSeq, "setExceptionBreakpoints", "{}");
        }

        private void HandleStackTrace(int requestSeq, DapJson.Node? args)
        {
            int startFrame = Math.Max(0, args?.GetInt("startFrame") ?? 0);
            int levels = args?.GetInt("levels") ?? 0;

            if (!TryRunOnPausedVm(ctx => ctx.GetStackFramesJson(), out string rawJson))
            {
                SendResponse(requestSeq, "stackTrace", "{\"stackFrames\":[],\"totalFrames\":0}");
                return;
            }

            DapJson.Node? parsed = DapJson.Parse(rawJson);
            List<DapJson.Node>? frames = parsed?.Array;
            if (frames == null || frames.Count == 0)
            {
                SendResponse(requestSeq, "stackTrace", "{\"stackFrames\":[],\"totalFrames\":0}");
                return;
            }

            int total = frames.Count;
            int end = levels > 0 ? Math.Min(total, startFrame + levels) : total;

            var sb = new StringBuilder(total * 128 + 48);
            sb.Append("{\"stackFrames\":[");
            bool first = true;
            for (int i = startFrame; i < end; i++)
            {
                DapJson.Node f = frames[i];
                int id = f.GetInt("id");
                string fn = f.GetString("function");
                string rawSource = f.GetString("source");
                int line = Math.Max(1, f.GetInt("line"));
                int column = Math.Max(1, f.GetInt("column"));

                if (!first) sb.Append(',');
                first = false;

                sb.Append("{\"id\":");
                sb.Append(id);
                sb.Append(",\"name\":");
                AppendJsonString(sb, string.IsNullOrEmpty(fn) ? "<anonymous>" : fn);
                sb.Append(",\"line\":");
                sb.Append(line);
                sb.Append(",\"column\":");
                sb.Append(column);

                string resolvedPath = ResolveClientSourcePath(rawSource);
                if (!string.IsNullOrEmpty(resolvedPath))
                {
                    string fileName = Path.GetFileName(resolvedPath);
                    sb.Append(",\"source\":{\"name\":");
                    AppendJsonString(sb, string.IsNullOrEmpty(fileName) ? resolvedPath : fileName);
                    sb.Append(",\"path\":");
                    AppendJsonString(sb, resolvedPath);
                    sb.Append('}');
                }
                sb.Append('}');
            }
            sb.Append("],\"totalFrames\":");
            sb.Append(total);
            sb.Append('}');
            SendResponse(requestSeq, "stackTrace", sb.ToString());
        }

        private void HandleScopes(int requestSeq, DapJson.Node? args)
        {
            int frameId = Math.Max(0, args?.GetInt("frameId") ?? 0);
            int varRef = FrameScopeRefBase + frameId;
            string body =
                "{\"scopes\":[{\"name\":\"Locals\",\"presentationHint\":\"locals\",\"variablesReference\":" +
                varRef.ToString(CultureInfo.InvariantCulture) +
                ",\"expensive\":false}]}";
            SendResponse(requestSeq, "scopes", body);
        }

        private void HandleVariables(int requestSeq, DapJson.Node? args)
        {
            int varRef = args?.GetInt("variablesReference") ?? 0;
            if (varRef <= 0)
            {
                SendResponse(requestSeq, "variables", "{\"variables\":[]}");
                return;
            }

            string varsJson;
            if (varRef >= FrameScopeRefBase)
            {
                uint frameId = (uint)(varRef - FrameScopeRefBase);
                if (!TryRunOnPausedVm(ctx => ctx.GetFrameVariablesJson(frameId), out varsJson))
                {
                    varsJson = "[]";
                }
            }
            else
            {
                uint childRef = (uint)varRef;
                if (!TryRunOnPausedVm(ctx => ctx.ExpandVariableJson(childRef), out varsJson))
                {
                    varsJson = "[]";
                }
            }

            SendResponse(requestSeq, "variables", "{\"variables\":" + varsJson + "}");
        }

        private void HandleEvaluate(int requestSeq, DapJson.Node? args)
        {
            string expr = args?.GetString("expression") ?? string.Empty;
            uint frameId = (uint)Math.Max(0, args?.GetInt("frameId") ?? 0);

            if (!TryRunOnPausedVm(ctx => ctx.EvaluateJson(frameId, expr), out string evalJson))
            {
                SendErrorResponse(requestSeq, "evaluate", "VM is not currently paused");
                return;
            }

            DapJson.Node? parsed = DapJson.Parse(evalJson);
            if (parsed == null || !parsed.GetBool("ok"))
            {
                string err = parsed?.GetString("error") ?? "evaluation failed";
                SendErrorResponse(requestSeq, "evaluate", err);
                return;
            }

            string value = parsed.GetString("value");
            string typeName = parsed.GetString("type");
            int varRef = parsed.GetInt("variablesReference");

            var sb = new StringBuilder(128);
            sb.Append("{\"result\":");
            AppendJsonString(sb, value);
            sb.Append(",\"type\":");
            AppendJsonString(sb, typeName);
            sb.Append(",\"variablesReference\":");
            sb.Append(varRef);
            sb.Append('}');
            SendResponse(requestSeq, "evaluate", sb.ToString());
        }

        private string ResolveClientSourcePath(string rawSource)
        {
            if (string.IsNullOrWhiteSpace(rawSource)) return string.Empty;

            string normRaw = NormalizePath(rawSource);

            // 1. Prefer an exact or suffix match from client-provided breakpoint paths
            //    (critical for remote Dev Builds where the device path differs from host workspace).
            foreach (KeyValuePair<string, string> kv in _clientSourcePaths)
            {
                if (PathsMatch(normRaw, kv.Key))
                {
                    return kv.Value;
                }
            }

            // 2. If already rooted and exists locally, return normalized full path.
            if (Path.IsPathRooted(rawSource))
            {
                return rawSource;
            }

            // 3. Resolve relative path against Unity project root in Editor.
            if (!string.IsNullOrEmpty(_projectRootPath))
            {
                try
                {
                    string candidate = Path.GetFullPath(Path.Combine(_projectRootPath, rawSource));
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                    // Fall through to raw path.
                }
            }

            return rawSource;
        }

        private static string NormalizePath(string path)
        {
            string s = path.Trim().Replace('\\', '/');
            while (s.StartsWith("./", StringComparison.Ordinal))
            {
                s = s.Substring(2);
            }
            return s;
        }

        private static bool PathsMatch(string modulePath, string clientPath)
        {
            if (string.IsNullOrEmpty(modulePath) || string.IsNullOrEmpty(clientPath)) return false;
            if (string.Equals(modulePath, clientPath, StringComparison.OrdinalIgnoreCase)) return true;

            if (clientPath.EndsWith(modulePath, StringComparison.OrdinalIgnoreCase))
            {
                int idx = clientPath.Length - modulePath.Length;
                if (idx == 0 || clientPath[idx - 1] == '/') return true;
            }
            if (modulePath.EndsWith(clientPath, StringComparison.OrdinalIgnoreCase))
            {
                int idx = modulePath.Length - clientPath.Length;
                if (idx == 0 || modulePath[idx - 1] == '/') return true;
            }
            return false;
        }

        private void SendResponse(int requestSeq, string command, string bodyJson)
        {
            int seq = Interlocked.Increment(ref _seqCounter);
            var sb = new StringBuilder(bodyJson.Length + 96);
            sb.Append("{\"seq\":");
            sb.Append(seq);
            sb.Append(",\"type\":\"response\",\"request_seq\":");
            sb.Append(requestSeq);
            sb.Append(",\"success\":true,\"command\":");
            AppendJsonString(sb, command);
            sb.Append(",\"body\":");
            sb.Append(bodyJson);
            sb.Append('}');
            SendRawMessage(sb.ToString());
        }

        private void SendErrorResponse(int requestSeq, string command, string message)
        {
            int seq = Interlocked.Increment(ref _seqCounter);
            var sb = new StringBuilder(message.Length + 112);
            sb.Append("{\"seq\":");
            sb.Append(seq);
            sb.Append(",\"type\":\"response\",\"request_seq\":");
            sb.Append(requestSeq);
            sb.Append(",\"success\":false,\"command\":");
            AppendJsonString(sb, command);
            sb.Append(",\"message\":");
            AppendJsonString(sb, message);
            sb.Append('}');
            SendRawMessage(sb.ToString());
        }

        private void SendEvent(string eventName, string bodyJson)
        {
            int seq = Interlocked.Increment(ref _seqCounter);
            var sb = new StringBuilder(bodyJson.Length + 80);
            sb.Append("{\"seq\":");
            sb.Append(seq);
            sb.Append(",\"type\":\"event\",\"event\":");
            AppendJsonString(sb, eventName);
            sb.Append(",\"body\":");
            sb.Append(bodyJson);
            sb.Append('}');
            SendRawMessage(sb.ToString());
        }

        private void SendRawMessage(string json)
        {
            byte[] payload = Encoding.UTF8.GetBytes(json);
            byte[] header = Encoding.ASCII.GetBytes($"Content-Length: {payload.Length}\r\n\r\n");

            lock (_sendLock)
            {
                NetworkStream? stream = _activeStream;
                if (stream == null || !_clientConnected) return;
                try
                {
                    stream.Write(header, 0, header.Length);
                    stream.Write(payload, 0, payload.Length);
                    stream.Flush();
                }
                catch
                {
                    _clientConnected = false;
                }
            }
        }

        private static string? ReadDapMessage(NetworkStream stream)
        {
            int contentLength = -1;
            var lineBuf = new List<byte>(64);

            while (true)
            {
                lineBuf.Clear();
                while (true)
                {
                    int b = stream.ReadByte();
                    if (b < 0) return null;
                    if (b == '\n') break;
                    if (b != '\r') lineBuf.Add((byte)b);
                }

                if (lineBuf.Count == 0)
                {
                    if (contentLength >= 0) break;
                    continue;
                }

                string headerLine = Encoding.ASCII.GetString(lineBuf.ToArray());
                int colon = headerLine.IndexOf(':');
                if (colon > 0)
                {
                    string name = headerLine.Substring(0, colon).Trim();
                    if (string.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase))
                    {
                        string val = headerLine.Substring(colon + 1).Trim();
                        int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out contentLength);
                    }
                }
            }

            if (contentLength <= 0 || contentLength > 16 * 1024 * 1024)
            {
                return contentLength == 0 ? string.Empty : null;
            }

            byte[] buffer = new byte[contentLength];
            int offset = 0;
            while (offset < contentLength)
            {
                int read = stream.Read(buffer, offset, contentLength - offset);
                if (read <= 0) return null;
                offset += read;
            }
            return Encoding.UTF8.GetString(buffer);
        }

        private static void AppendJsonString(StringBuilder sb, string value)
        {
            sb.Append('"');
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u");
                            sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
        }

        /// Zero-dependency minimal JSON parser for DAP payloads.
        private static class DapJson
        {
            internal sealed class Node
            {
                internal Dictionary<string, Node>? Object;
                internal List<Node>? Array;
                internal string? String;
                internal double Number;
                internal bool Bool;

                internal Node? Get(string key) =>
                    Object != null && Object.TryGetValue(key, out Node? val) ? val : null;

                internal string GetString(string key) => Get(key)?.String ?? string.Empty;

                internal int GetInt(string key) => (int)(Get(key)?.Number ?? 0);

                internal bool GetBool(string key) => Get(key)?.Bool ?? false;
            }

            internal static Node? Parse(string json)
            {
                if (string.IsNullOrEmpty(json)) return null;
                int index = 0;
                return ParseValue(json, ref index);
            }

            private static void SkipWhitespace(string s, ref int i)
            {
                while (i < s.Length)
                {
                    char c = s[i];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') i++;
                    else break;
                }
            }

            private static Node? ParseValue(string s, ref int i)
            {
                SkipWhitespace(s, ref i);
                if (i >= s.Length) return null;
                char c = s[i];
                if (c == '{') return ParseObject(s, ref i);
                if (c == '[') return ParseArray(s, ref i);
                if (c == '"') return new Node { String = ParseString(s, ref i) };
                if (c == 't' && i + 4 <= s.Length && s.Substring(i, 4) == "true")
                {
                    i += 4;
                    return new Node { Bool = true };
                }
                if (c == 'f' && i + 5 <= s.Length && s.Substring(i, 5) == "false")
                {
                    i += 5;
                    return new Node { Bool = false };
                }
                if (c == 'n' && i + 4 <= s.Length && s.Substring(i, 4) == "null")
                {
                    i += 4;
                    return new Node();
                }
                return ParseNumber(s, ref i);
            }

            private static Node ParseObject(string s, ref int i)
            {
                var dict = new Dictionary<string, Node>(StringComparer.Ordinal);
                i++; // '{'
                while (i < s.Length)
                {
                    SkipWhitespace(s, ref i);
                    if (i >= s.Length || s[i] == '}') { i++; break; }
                    if (s[i] != '"') break;
                    string key = ParseString(s, ref i);
                    SkipWhitespace(s, ref i);
                    if (i < s.Length && s[i] == ':') i++;
                    Node? val = ParseValue(s, ref i);
                    if (val != null) dict[key] = val;
                    SkipWhitespace(s, ref i);
                    if (i < s.Length && s[i] == ',') i++;
                }
                return new Node { Object = dict };
            }

            private static Node ParseArray(string s, ref int i)
            {
                var list = new List<Node>();
                i++; // '['
                while (i < s.Length)
                {
                    SkipWhitespace(s, ref i);
                    if (i >= s.Length || s[i] == ']') { i++; break; }
                    Node? val = ParseValue(s, ref i);
                    if (val != null) list.Add(val);
                    SkipWhitespace(s, ref i);
                    if (i < s.Length && s[i] == ',') i++;
                }
                return new Node { Array = list };
            }

            private static string ParseString(string s, ref int i)
            {
                i++; // '"'
                var sb = new StringBuilder();
                while (i < s.Length)
                {
                    char c = s[i++];
                    if (c == '"') break;
                    if (c == '\\' && i < s.Length)
                    {
                        char esc = s[i++];
                        switch (esc)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (i + 4 <= s.Length &&
                                    int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                                {
                                    sb.Append((char)code);
                                    i += 4;
                                }
                                break;
                            default:
                                sb.Append(esc);
                                break;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                return sb.ToString();
            }

            private static Node ParseNumber(string s, ref int i)
            {
                int start = i;
                while (i < s.Length)
                {
                    char c = s[i];
                    if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E')
                    {
                        i++;
                    }
                    else break;
                }
                string token = s.Substring(start, i - start);
                double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double num);
                return new Node { Number = num };
            }
        }
    }
}
#endif
