// AUTO-SYNCED FROM ~/.agents/skills/cli — DO NOT EDIT DIRECTLY (run cli/scripts/sync.ps1)

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Start.Cli.Kit
{
    /// <summary>
    /// Shared Named Pipe helpers and defaults for persistent Ring-0 / Ring-1 CLI daemon workers.
    /// Zero NuGet dependencies; C# 7.3 compatible across <c>net48</c> and <c>net8.0</c>.
    /// </summary>
    internal static class CliDaemon
    {
        public const int ProtocolVersion = 1;
        public const int DefaultIdleSeconds = 180;
        public const int DefaultConnectTimeoutMs = 1500;
        public const int DefaultStartupTimeoutMs = 5000;

        internal static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private static readonly string[] ForwardedHostEnvVars = new[]
        {
            "OC_BUDGET",
            "START_CLI_OUTPUT_LIMIT",
            "ANTIGRAVITY_AGENT",
            "ANTIGRAVITY_CONVERSATION_ID",
            "ANTIGRAVITY_SESSION_ID",
            "ANTIGRAVITY_APP_DATA_DIR",
            "CLAUDECODE",
            "CLAUDE_CODE_ENTRYPOINT",
            "CODEX_CI",
            "CODEX_SANDBOX",
            "CODEX_THREAD_ID",
            "CURSOR_AGENT",
            "WINDSURF_AGENT",
            "OPENCODE",
            "AIDER"
        };

        /// <summary>
        /// Resolves a per-user, per-Windows-session Named Pipe name for <paramref name="cliCommand"/>,
        /// honoring <c>START_CLI_PIPE_&lt;CMD&gt;</c> overrides.
        /// </summary>
        public static string ResolvePipeName(string cliCommand, Func<string, string> envGetter = null)
        {
            var get = envGetter ?? Environment.GetEnvironmentVariable;
            var cmd = SanitizeToken(cliCommand, "cli");
            var envKey = "START_CLI_PIPE_" + cmd.ToUpperInvariant().Replace('-', '_');
            var overridePipe = get(envKey);
            if (!string.IsNullOrWhiteSpace(overridePipe))
                return overridePipe.Trim();

            var identity = BuildUserSessionIdentity();
            var hash = ShortSha256Hex(identity, 8);
            return "start-cli-" + cmd + "-" + hash;
        }

        /// <summary>
        /// Resolves daemon idle timeout in milliseconds from <paramref name="explicitIdleMs"/>,
        /// <c>START_CLI_DAEMON_IDLE_SEC</c>, or <see cref="DefaultIdleSeconds"/>.
        /// </summary>
        public static int ResolveIdleTimeoutMs(int? explicitIdleMs = null, Func<string, string> envGetter = null)
        {
            if (explicitIdleMs.HasValue && explicitIdleMs.Value > 0)
                return explicitIdleMs.Value;

            var get = envGetter ?? Environment.GetEnvironmentVariable;
            var raw = get("START_CLI_DAEMON_IDLE_SEC");
            if (!string.IsNullOrWhiteSpace(raw))
            {
                double secs;
                if (double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out secs) && secs > 0)
                {
                    var ms = secs * 1000.0;
                    return ms >= int.MaxValue ? int.MaxValue : Math.Max(1, (int)Math.Round(ms));
                }
            }

            return DefaultIdleSeconds * 1000;
        }

        private const uint DetachedProcess = 0x00000008;
        private const uint CreateUnicodeEnvironment = 0x00000400;
        private const uint CreateNoWindow = 0x08000000;
        private const int StartfUseShowWindow = 0x00000001;
        private const short SwHide = 0;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFOW
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public int dwProcessId;
            public int dwThreadId;
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcessW(
            string lpApplicationName,
            StringBuilder lpCommandLine,
            IntPtr lpProcessAttributes,
            IntPtr lpThreadAttributes,
            [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
            uint dwCreationFlags,
            IntPtr lpEnvironment,
            string lpCurrentDirectory,
            ref STARTUPINFOW lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        /// <summary>
        /// Spawns <paramref name="exePath"/> detached with no console window and
        /// <c>bInheritHandles = false</c> so parent stdout/stderr pipes (e.g. PowerShell <c>| Out-Null</c>)
        /// are never held open by the background daemon. Returns the child PID, or <c>0</c> on failure.
        /// </summary>
        public static int StartDetached(
            string exePath,
            string arguments,
            string workingDirectory = null,
            IDictionary<string, string> environmentOverrides = null)
        {
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                return 0;

            var cwd = !string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory)
                ? workingDirectory
                : null;

            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = exePath,
                        Arguments = arguments ?? string.Empty,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardInput = false,
                        RedirectStandardOutput = false,
                        RedirectStandardError = false
                    };
                    if (cwd != null) psi.WorkingDirectory = cwd;
                    if (environmentOverrides != null)
                    {
                        foreach (var kv in environmentOverrides)
                        {
                            if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
                                psi.EnvironmentVariables[kv.Key] = kv.Value;
                        }
                    }
                    using (var proc = Process.Start(psi))
                        return proc != null ? proc.Id : 0;
                }
                catch
                {
                    return 0;
                }
            }

            var quotedExe = "\"" + exePath.Replace("\"", "\\\"") + "\"";
            var cmdText = string.IsNullOrWhiteSpace(arguments) ? quotedExe : (quotedExe + " " + arguments);
            var cmdLine = new StringBuilder(cmdText, Math.Max(cmdText.Length + 1, 260));

            var si = new STARTUPINFOW
            {
                cb = Marshal.SizeOf(typeof(STARTUPINFOW)),
                dwFlags = StartfUseShowWindow,
                wShowWindow = SwHide
            };

            var flags = CreateNoWindow | DetachedProcess;
            var envPtr = IntPtr.Zero;
            try
            {
                if (environmentOverrides != null && environmentOverrides.Count > 0)
                {
                    envPtr = AllocateUnicodeEnvBlock(environmentOverrides);
                    if (envPtr != IntPtr.Zero)
                        flags |= CreateUnicodeEnvironment;
                }

                PROCESS_INFORMATION pi;
                if (!CreateProcessW(
                    exePath,
                    cmdLine,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    flags,
                    envPtr,
                    cwd,
                    ref si,
                    out pi))
                {
                    return 0;
                }

                var pid = pi.dwProcessId;
                if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
                if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
                return pid;
            }
            catch
            {
                return 0;
            }
            finally
            {
                if (envPtr != IntPtr.Zero)
                    Marshal.FreeHGlobal(envPtr);
            }
        }

        private static IntPtr AllocateUnicodeEnvBlock(IDictionary<string, string> overrides)
        {
            var merged = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
            {
                var k = entry.Key as string;
                var v = entry.Value as string;
                if (!string.IsNullOrEmpty(k) && v != null)
                    merged[k] = v;
            }
            foreach (var kv in overrides)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
                    merged[kv.Key] = kv.Value;
            }

            var sb = new StringBuilder(4096);
            foreach (var kv in merged)
                sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
            sb.Append('\0');
            return Marshal.StringToHGlobalUni(sb.ToString());
        }

        internal static IDictionary<string, string> CaptureHostEnv(string cliCommand = null, Func<string, string> envGetter = null)
        {
            var get = envGetter ?? Environment.GetEnvironmentVariable;
            var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < ForwardedHostEnvVars.Length; i++)
            {
                var k = ForwardedHostEnvVars[i];
                var v = get(k);
                if (!string.IsNullOrEmpty(v))
                    env[k] = v;
            }

            if (!string.IsNullOrWhiteSpace(cliCommand))
            {
                var prodKey = SanitizeToken(cliCommand, "cli").ToUpperInvariant().Replace('-', '_') + "_OUTPUT_LIMIT";
                var prodVal = get(prodKey);
                if (!string.IsNullOrEmpty(prodVal))
                    env[prodKey] = prodVal;
            }

            return env;
        }

        private static string BuildUserSessionIdentity()
        {
            var domain = Environment.UserDomainName ?? string.Empty;
            var user = Environment.UserName ?? string.Empty;
            var sessionId = 0;
            try
            {
                using (var p = Process.GetCurrentProcess())
                    sessionId = p.SessionId;
            }
            catch { }

            return domain + "\\" + user + "@" + sessionId.ToString(CultureInfo.InvariantCulture);
        }

        private static string ShortSha256Hex(string input, int hexLength)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Utf8NoBom.GetBytes(input ?? string.Empty));
                var sb = new StringBuilder(hexLength);
                for (var i = 0; i < bytes.Length && sb.Length < hexLength; i++)
                    sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        private static string SanitizeToken(string value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            var s = value.Trim().ToLowerInvariant();
            var sb = new StringBuilder(s.Length);
            for (var i = 0; i < s.Length; i++)
            {
                var c = s[i];
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_')
                    sb.Append(c);
                else
                    sb.Append('-');
            }
            return sb.Length == 0 ? fallback : sb.ToString();
        }
    }

    /// <summary>
    /// Line-framed JSON request sent from a CLI shim or client to a <see cref="CliDaemonServer"/>.
    /// </summary>
    internal sealed class CliDaemonRequest
    {
        public int Version { get; set; } = CliDaemon.ProtocolVersion;
        public string Op { get; set; } = "run";
        public string[] Args { get; set; } = new string[0];
        public string Cwd { get; set; }
        public IDictionary<string, string> Env { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static CliDaemonRequest CreateFromCurrentEnv(string op, string[] args, string cwd = null, string cliCommand = null)
        {
            return new CliDaemonRequest
            {
                Version = CliDaemon.ProtocolVersion,
                Op = string.IsNullOrWhiteSpace(op) ? "run" : op,
                Args = args ?? new string[0],
                Cwd = string.IsNullOrWhiteSpace(cwd) ? Directory.GetCurrentDirectory() : cwd,
                Env = CliDaemon.CaptureHostEnv(cliCommand)
            };
        }

        public string ToJson()
        {
            var sb = new StringBuilder(256);
            sb.Append("{\"v\":").Append(Version.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"op\":");
            CliDaemonJson.AppendString(sb, Op ?? "run");
            sb.Append(",\"args\":[");
            if (Args != null)
            {
                for (var i = 0; i < Args.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    CliDaemonJson.AppendString(sb, Args[i] ?? string.Empty);
                }
            }
            sb.Append("],\"cwd\":");
            if (Cwd == null) sb.Append("null");
            else CliDaemonJson.AppendString(sb, Cwd);
            sb.Append(",\"env\":{");
            if (Env != null)
            {
                var first = true;
                foreach (var kv in Env)
                {
                    if (kv.Key == null) continue;
                    if (!first) sb.Append(',');
                    first = false;
                    CliDaemonJson.AppendString(sb, kv.Key);
                    sb.Append(':');
                    if (kv.Value == null) sb.Append("null");
                    else CliDaemonJson.AppendString(sb, kv.Value);
                }
            }
            sb.Append("}}");
            return sb.ToString();
        }

        public static CliDaemonRequest FromJson(string json)
        {
            var obj = CliDaemonJson.ParseObject(json);
            var req = new CliDaemonRequest
            {
                Version = CliDaemonJson.GetInt(obj, "v", CliDaemon.ProtocolVersion),
                Op = CliDaemonJson.GetString(obj, "op") ?? "run",
                Cwd = CliDaemonJson.GetString(obj, "cwd")
            };

            object rawArgs;
            if (obj.TryGetValue("args", out rawArgs))
            {
                var list = rawArgs as IList<object>;
                if (list != null)
                {
                    var arr = new string[list.Count];
                    for (var i = 0; i < list.Count; i++)
                        arr[i] = list[i] == null ? string.Empty : Convert.ToString(list[i], CultureInfo.InvariantCulture);
                    req.Args = arr;
                }
            }

            object rawEnv;
            if (obj.TryGetValue("env", out rawEnv))
            {
                var envDict = rawEnv as IDictionary<string, object>;
                if (envDict != null)
                {
                    var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in envDict)
                    {
                        if (kv.Key != null && kv.Value != null)
                            env[kv.Key] = Convert.ToString(kv.Value, CultureInfo.InvariantCulture);
                    }
                    req.Env = env;
                }
            }

            return req;
        }
    }

    /// <summary>
    /// Line-framed JSON response returned by <see cref="CliDaemonServer"/>.
    /// </summary>
    internal sealed class CliDaemonResponse
    {
        public int Version { get; set; } = CliDaemon.ProtocolVersion;
        public bool Ok { get; set; }
        public int ExitCode { get; set; }
        public string Stdout { get; set; } = string.Empty;
        public string Stderr { get; set; } = string.Empty;
        public int DaemonPid { get; set; }
        public long UptimeMs { get; set; }
        public long IdleRemainingMs { get; set; } = -1;
        public long RequestsServed { get; set; }
        public bool Warm { get; set; } = true;
        public IDictionary<string, object> Extra { get; set; }

        public string ToJson()
        {
            var sb = new StringBuilder(256);
            sb.Append("{\"v\":").Append(Version.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"ok\":").Append(Ok ? "true" : "false");
            sb.Append(",\"exitCode\":").Append(ExitCode.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"stdout\":");
            CliDaemonJson.AppendString(sb, Stdout ?? string.Empty);
            sb.Append(",\"stderr\":");
            CliDaemonJson.AppendString(sb, Stderr ?? string.Empty);
            sb.Append(",\"daemonPid\":").Append(DaemonPid.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"uptimeMs\":").Append(UptimeMs.ToString(CultureInfo.InvariantCulture));
            if (IdleRemainingMs >= 0)
                sb.Append(",\"idleRemainingMs\":").Append(IdleRemainingMs.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"requestsServed\":").Append(RequestsServed.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"warm\":").Append(Warm ? "true" : "false");
            if (Extra != null)
            {
                sb.Append(",\"extra\":");
                CliDaemonJson.AppendValue(sb, Extra);
            }
            sb.Append('}');
            return sb.ToString();
        }

        public static CliDaemonResponse FromJson(string json)
        {
            var obj = CliDaemonJson.ParseObject(json);
            var resp = new CliDaemonResponse
            {
                Version = CliDaemonJson.GetInt(obj, "v", CliDaemon.ProtocolVersion),
                Ok = CliDaemonJson.GetBool(obj, "ok", false),
                ExitCode = CliDaemonJson.GetInt(obj, "exitCode", 1),
                Stdout = CliDaemonJson.GetString(obj, "stdout") ?? string.Empty,
                Stderr = CliDaemonJson.GetString(obj, "stderr") ?? string.Empty,
                DaemonPid = CliDaemonJson.GetInt(obj, "daemonPid", 0),
                UptimeMs = CliDaemonJson.GetLong(obj, "uptimeMs", 0),
                IdleRemainingMs = CliDaemonJson.GetLong(obj, "idleRemainingMs", -1),
                RequestsServed = CliDaemonJson.GetLong(obj, "requestsServed", 0),
                Warm = CliDaemonJson.GetBool(obj, "warm", true)
            };

            object rawExtra;
            if (obj.TryGetValue("extra", out rawExtra))
                resp.Extra = rawExtra as IDictionary<string, object>;

            return resp;
        }
    }

    /// <summary>
    /// Options for configuring a <see cref="CliDaemonServer"/> instance.
    /// </summary>
    internal sealed class CliDaemonServerOptions
    {
        public string PipeName { get; set; }
        public Func<CliDaemonRequest, CliDaemonResponse> Handler { get; set; }
        public int? IdleTimeoutMs { get; set; }
        public Func<IDictionary<string, object>> OnStatus { get; set; }
        public Action OnIdleCleanup { get; set; }
        public Action OnBeforeShutdown { get; set; }
    }

    /// <summary>
    /// Single-STA-thread Named Pipe server that serializes incoming requests FIFO,
    /// tracks uptime/request counters, and automatically shuts down after an idle period.
    /// </summary>
    internal sealed class CliDaemonServer : IDisposable
    {
        private const int MaxServerInstances = 16;
        private const int PipeBufferBytes = 65536;

        private readonly string _pipeName;
        private readonly Func<CliDaemonRequest, CliDaemonResponse> _handler;
        private readonly int _idleTimeoutMs;
        private readonly Func<IDictionary<string, object>> _onStatus;
        private readonly Action _onIdleCleanup;
        private readonly Action _onBeforeShutdown;
        private readonly int _pid;

        private readonly object _queueLock = new object();
        private readonly Queue<WorkItem> _queue = new Queue<WorkItem>();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly ManualResetEventSlim _listeningReady = new ManualResetEventSlim(false);
        private readonly ManualResetEventSlim _exited = new ManualResetEventSlim(false);

        private Thread _staThread;
        private Thread _acceptThread;
        private Stopwatch _uptime;
        private long _requestsServed;
        private long _lastActivityStamp;
        private bool _started;
        private bool _stopRequested;
        private int _shutdownHookRan;
        private int _disposed;
        private Exception _startupError;

        private sealed class WorkItem
        {
            public CliDaemonRequest Request;
            public CliDaemonResponse Response;
            public ManualResetEventSlim Done = new ManualResetEventSlim(false);
        }

        public CliDaemonServer(
            string pipeName,
            Func<CliDaemonRequest, CliDaemonResponse> handler,
            int? idleTimeoutMs = null,
            Func<IDictionary<string, object>> onStatus = null,
            Action onIdleCleanup = null,
            Action onBeforeShutdown = null)
        {
            if (string.IsNullOrWhiteSpace(pipeName))
                throw new ArgumentException("pipeName is required.", "pipeName");
            _pipeName = pipeName.Trim();
            _handler = handler;
            _idleTimeoutMs = CliDaemon.ResolveIdleTimeoutMs(idleTimeoutMs);
            _onStatus = onStatus;
            _onIdleCleanup = onIdleCleanup;
            _onBeforeShutdown = onBeforeShutdown;
            _pid = ResolveCurrentPid();
        }

        public CliDaemonServer(CliDaemonServerOptions options)
            : this(
                options != null ? options.PipeName : null,
                options != null ? options.Handler : null,
                options != null ? options.IdleTimeoutMs : null,
                options != null ? options.OnStatus : null,
                options != null ? options.OnIdleCleanup : null,
                options != null ? options.OnBeforeShutdown : null)
        {
        }

        public string PipeName { get { return _pipeName; } }
        public int IdleTimeoutMs { get { return _idleTimeoutMs; } }
        public bool HasExited { get { return _exited.IsSet; } }

        /// <summary>
        /// Starts the STA worker thread and Named Pipe acceptor, returning once the pipe is listening.
        /// </summary>
        public void Start()
        {
            lock (_queueLock)
            {
                if (_started) return;
                _started = true;
            }

            _uptime = Stopwatch.StartNew();
            _lastActivityStamp = Stopwatch.GetTimestamp();

            _staThread = new Thread(RunStaLoop)
            {
                IsBackground = true,
                Name = "CliDaemon.STA(" + _pipeName + ")"
            };
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                _staThread.SetApartmentState(ApartmentState.STA);
            _staThread.Start();

            _acceptThread = new Thread(RunAcceptLoop)
            {
                IsBackground = true,
                Name = "CliDaemon.Accept(" + _pipeName + ")"
            };
            _acceptThread.Start();

            _listeningReady.Wait();
            if (_startupError != null)
            {
                RequestStop();
                _exited.Wait(2000);
                throw new InvalidOperationException("Failed to start CliDaemonServer on pipe '" + _pipeName + "': " + _startupError.Message, _startupError);
            }
        }

        /// <summary>
        /// Starts the server and blocks until <c>stop</c>, idle timeout, or <paramref name="cancellationToken"/> cancellation.
        /// </summary>
        public void Run(CancellationToken cancellationToken = default(CancellationToken))
        {
            Start();
            if (cancellationToken.CanBeCanceled)
            {
                using (cancellationToken.Register(RequestStop))
                {
                    _exited.Wait();
                }
            }
            else
            {
                _exited.Wait();
            }
        }

        /// <summary>
        /// Signals the server to stop gracefully and waits up to <paramref name="timeoutMs"/> for exit.
        /// </summary>
        public bool Stop(int timeoutMs = 5000)
        {
            RequestStop();
            return _exited.Wait(timeoutMs);
        }

        /// <summary>
        /// Waits for the server to shut down (e.g. via idle timeout or remote <c>stop</c>).
        /// </summary>
        public bool WaitForExit(int timeoutMs = Timeout.Infinite)
        {
            return _exited.Wait(timeoutMs);
        }

        public void RequestStop()
        {
            lock (_queueLock)
            {
                _stopRequested = true;
                Monitor.PulseAll(_queueLock);
            }
            try { _cts.Cancel(); }
            catch { }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            Stop(3000);
            _cts.Dispose();
            _listeningReady.Dispose();
            _exited.Dispose();
        }

        private void RunAcceptLoop()
        {
            NamedPipeServerStream current = null;
            NamedPipeServerStream standby = null;
            try
            {
                current = CreateListeningPipe();
                standby = CreateListeningPipe();
                _listeningReady.Set();

                while (!_cts.IsCancellationRequested)
                {
                    current.WaitForConnectionAsync(_cts.Token).GetAwaiter().GetResult();

                    var connected = current;
                    current = standby;
                    try
                    {
                        standby = CreateListeningPipe();
                    }
                    catch
                    {
                        standby = null;
                    }

                    ThreadPool.QueueUserWorkItem(HandleClientCallback, connected);

                    if (current == null)
                        current = CreateListeningPipe();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!_listeningReady.IsSet)
                    _startupError = ex;
                _listeningReady.Set();
                RequestStop();
            }
            finally
            {
                SafeDisposePipe(current);
                SafeDisposePipe(standby);
            }
        }

        private NamedPipeServerStream CreateListeningPipe()
        {
#if NETFRAMEWORK
            PipeSecurity security = null;
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                {
                    if (identity != null && identity.User != null)
                    {
                        security = new PipeSecurity();
                        security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
                    }
                }
            }
            catch
            {
                security = null;
            }

            return new NamedPipeServerStream(
                _pipeName,
                PipeDirection.InOut,
                MaxServerInstances,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                PipeBufferBytes,
                PipeBufferBytes,
                security);
#else
            return new NamedPipeServerStream(
                _pipeName,
                PipeDirection.InOut,
                MaxServerInstances,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                PipeBufferBytes,
                PipeBufferBytes);
#endif
        }

        private void HandleClientCallback(object state)
        {
            var pipe = state as NamedPipeServerStream;
            if (pipe == null) return;

            try
            {
                using (pipe)
                using (var reader = new StreamReader(pipe, CliDaemon.Utf8NoBom, false, 4096, true))
                using (var writer = new StreamWriter(pipe, CliDaemon.Utf8NoBom, 4096, true) { AutoFlush = true, NewLine = "\n" })
                {
                    var line = reader.ReadLine();
                    if (string.IsNullOrWhiteSpace(line))
                        return;

                    CliDaemonRequest req;
                    try
                    {
                        req = CliDaemonRequest.FromJson(line);
                    }
                    catch (Exception ex)
                    {
                        var bad = BuildMetaResponse(false, 2, string.Empty, "Invalid request JSON: " + ex.Message);
                        writer.WriteLine(bad.ToJson());
                        return;
                    }

                    var item = new WorkItem { Request = req };
                    var enqueued = false;
                    lock (_queueLock)
                    {
                        if (!_stopRequested)
                        {
                            _queue.Enqueue(item);
                            Monitor.PulseAll(_queueLock);
                            enqueued = true;
                        }
                    }

                    if (!enqueued)
                    {
                        var stopping = BuildMetaResponse(false, 1, string.Empty, "Daemon is shutting down.");
                        writer.WriteLine(stopping.ToJson());
                        return;
                    }

                    item.Done.Wait();
                    var resp = item.Response ?? BuildMetaResponse(false, 1, string.Empty, "Daemon produced no response.");
                    writer.WriteLine(resp.ToJson());
                }
            }
            catch
            {
                // Client disconnected early or pipe closed during shutdown.
            }
        }

        private void RunStaLoop()
        {
            var idleTriggered = false;
            try
            {
                while (true)
                {
                    WorkItem item = null;

                    lock (_queueLock)
                    {
                        while (_queue.Count == 0 && !_stopRequested)
                        {
                            if (_idleTimeoutMs <= 0)
                            {
                                Monitor.Wait(_queueLock);
                            }
                            else
                            {
                                var elapsed = ElapsedMsSince(_lastActivityStamp);
                                var remaining = _idleTimeoutMs - elapsed;
                                if (remaining <= 0)
                                {
                                    idleTriggered = true;
                                    _stopRequested = true;
                                    break;
                                }
                                Monitor.Wait(_queueLock, (int)Math.Min(remaining, int.MaxValue));
                            }
                        }

                        if (_queue.Count > 0)
                            item = _queue.Dequeue();
                        else if (_stopRequested)
                            break;
                    }

                    if (item != null)
                    {
                        _lastActivityStamp = Stopwatch.GetTimestamp();
                        try
                        {
                            item.Response = ExecuteOnSta(item.Request);
                        }
                        catch (Exception ex)
                        {
                            item.Response = BuildMetaResponse(false, 1, string.Empty, ex.Message);
                        }
                        finally
                        {
                            _lastActivityStamp = Stopwatch.GetTimestamp();
                            item.Done.Set();
                        }
                    }
                }

                if (idleTriggered)
                {
                    try { if (_onIdleCleanup != null) _onIdleCleanup(); }
                    catch { }
                }
            }
            finally
            {
                DrainPendingQueue();
                try { _cts.Cancel(); }
                catch { }

                if (Interlocked.Exchange(ref _shutdownHookRan, 1) == 0)
                {
                    try { if (_onBeforeShutdown != null) _onBeforeShutdown(); }
                    catch { }
                }

                _exited.Set();
            }
        }

        private CliDaemonResponse ExecuteOnSta(CliDaemonRequest req)
        {
            var op = (req != null && !string.IsNullOrWhiteSpace(req.Op))
                ? req.Op.Trim().ToLowerInvariant()
                : "run";

            _requestsServed++;

            if (op == "ping")
                return BuildMetaResponse(true, 0, "pong", string.Empty);

            if (op == "status")
            {
                var status = BuildMetaResponse(true, 0, string.Empty, string.Empty);
                if (_onStatus != null)
                {
                    try { status.Extra = _onStatus(); }
                    catch (Exception ex)
                    {
                        status.Extra = new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "statusError", ex.Message }
                        };
                    }
                }
                return status;
            }

            if (op == "stop")
            {
                lock (_queueLock)
                {
                    _stopRequested = true;
                    Monitor.PulseAll(_queueLock);
                }
                return BuildMetaResponse(true, 0, "stopping", string.Empty);
            }

            if (op != "run")
                return BuildMetaResponse(false, 2, string.Empty, "Unknown daemon operation: " + op);

            if (_handler == null)
                return BuildMetaResponse(false, 2, string.Empty, "Daemon server has no run handler configured.");

            try
            {
                var resp = _handler(req);
                if (resp == null)
                    return BuildMetaResponse(false, 1, string.Empty, "Daemon handler returned null response.");

                resp.Version = CliDaemon.ProtocolVersion;
                resp.DaemonPid = _pid;
                resp.UptimeMs = _uptime != null ? _uptime.ElapsedMilliseconds : 0;
                resp.IdleRemainingMs = ComputeIdleRemainingMs();
                resp.RequestsServed = _requestsServed;
                resp.Warm = true;
                return resp;
            }
            catch (Exception ex)
            {
                return BuildMetaResponse(false, 1, string.Empty, ex.GetType().Name + ": " + ex.Message);
            }
        }

        private CliDaemonResponse BuildMetaResponse(bool ok, int exitCode, string stdout, string stderr)
        {
            return new CliDaemonResponse
            {
                Version = CliDaemon.ProtocolVersion,
                Ok = ok,
                ExitCode = exitCode,
                Stdout = stdout ?? string.Empty,
                Stderr = stderr ?? string.Empty,
                DaemonPid = _pid,
                UptimeMs = _uptime != null ? _uptime.ElapsedMilliseconds : 0,
                IdleRemainingMs = ComputeIdleRemainingMs(),
                RequestsServed = _requestsServed,
                Warm = true
            };
        }

        private long ComputeIdleRemainingMs()
        {
            if (_idleTimeoutMs <= 0) return -1;
            var rem = _idleTimeoutMs - ElapsedMsSince(_lastActivityStamp);
            return rem < 0 ? 0 : rem;
        }

        private void DrainPendingQueue()
        {
            lock (_queueLock)
            {
                while (_queue.Count > 0)
                {
                    var item = _queue.Dequeue();
                    item.Response = BuildMetaResponse(false, 1, string.Empty, "Daemon stopped before executing request.");
                    item.Done.Set();
                }
            }
        }

        private static long ElapsedMsSince(long stamp)
        {
            var delta = Stopwatch.GetTimestamp() - stamp;
            if (delta <= 0) return 0;
            return (delta * 1000L) / Stopwatch.Frequency;
        }

        private static int ResolveCurrentPid()
        {
            try
            {
                using (var p = Process.GetCurrentProcess())
                    return p.Id;
            }
            catch { return 0; }
        }

        private static void SafeDisposePipe(NamedPipeServerStream pipe)
        {
            if (pipe == null) return;
            try { pipe.Dispose(); }
            catch { }
        }
    }

    /// <summary>
    /// Fast Named Pipe client for probing, sending line-framed JSON requests, and optionally
    /// auto-starting a hidden background daemon worker.
    /// </summary>
    internal static class CliDaemonClient
    {
        private const int ErrorFileNotFound = 2;
        private const int ErrorSemTimeout = 121;
        private const int ErrorPipeBusy = 231;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WaitNamedPipe(string lpNamedPipeName, int nTimeOut);

        /// <summary>
        /// Zero-hang probe returning <c>true</c> only if the Windows Named Pipe currently exists.
        /// </summary>
        public static bool IsPipeAvailable(string pipeName)
        {
            if (string.IsNullOrWhiteSpace(pipeName)) return false;
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                return true;

            var fullPipe = @"\\.\pipe\" + pipeName.Trim();
            if (WaitNamedPipe(fullPipe, 1))
                return true;

            var err = Marshal.GetLastWin32Error();
            return err == ErrorPipeBusy || err == ErrorSemTimeout;
        }

        /// <summary>
        /// Attempts to send a single request to a running daemon pipe; fails fast if the pipe is absent.
        /// </summary>
        public static bool TrySend(string pipeName, CliDaemonRequest req, int connectTimeoutMs, out CliDaemonResponse resp)
        {
            resp = null;
            if (string.IsNullOrWhiteSpace(pipeName) || req == null)
                return false;

            var trimmedPipe = pipeName.Trim();
            if (!IsPipeAvailable(trimmedPipe))
                return false;

            var timeout = connectTimeoutMs > 0 ? connectTimeoutMs : CliDaemon.DefaultConnectTimeoutMs;
            try
            {
#if NETFRAMEWORK
                var clientOptions = PipeOptions.None;
#else
                var clientOptions = PipeOptions.CurrentUserOnly;
#endif
                using (var client = new NamedPipeClientStream(".", trimmedPipe, PipeDirection.InOut, clientOptions))
                {
                    client.Connect(timeout);
                    using (var writer = new StreamWriter(client, CliDaemon.Utf8NoBom, 4096, true) { AutoFlush = true, NewLine = "\n" })
                    using (var reader = new StreamReader(client, CliDaemon.Utf8NoBom, false, 4096, true))
                    {
                        writer.WriteLine(req.ToJson());
                        var line = reader.ReadLine();
                        if (string.IsNullOrWhiteSpace(line))
                            return false;

                        resp = CliDaemonResponse.FromJson(line);
                        return resp != null;
                    }
                }
            }
            catch
            {
                resp = null;
                return false;
            }
        }

        /// <summary>
        /// Sends <paramref name="req"/> to a warm daemon if present; otherwise spawns
        /// <paramref name="workerExePath"/> hidden with <paramref name="daemonServeArgs"/>,
        /// polls with short exponential backoff up to <paramref name="startupTimeoutMs"/>, and sends the request.
        /// </summary>
        public static bool EnsureStartedAndSend(
            string pipeName,
            string workerExePath,
            string daemonServeArgs,
            CliDaemonRequest req,
            int startupTimeoutMs,
            int connectTimeoutMs,
            out CliDaemonResponse resp,
            string workingDirectory = null,
            IDictionary<string, string> spawnEnv = null)
        {
            if (TrySend(pipeName, req, connectTimeoutMs, out resp))
                return true;

            resp = null;
            if (string.IsNullOrWhiteSpace(workerExePath) || !File.Exists(workerExePath))
                return false;

            var maxWaitMs = startupTimeoutMs > 0 ? startupTimeoutMs : CliDaemon.DefaultStartupTimeoutMs;
            try
            {
                var serveArgs = string.IsNullOrWhiteSpace(daemonServeArgs) ? "--daemon-serve" : daemonServeArgs;
                var pid = CliDaemon.StartDetached(workerExePath, serveArgs, workingDirectory, spawnEnv);
                if (pid <= 0)
                    return false;

                var sw = Stopwatch.StartNew();
                var delayMs = 10;
                while (sw.ElapsedMilliseconds < maxWaitMs)
                {
                    if (IsPipeAvailable(pipeName))
                    {
                        if (TrySend(pipeName, req, connectTimeoutMs, out resp))
                            return true;
                    }

                    if (!IsPidRunning(pid))
                    {
                        // Another worker may have bound the pipe before this spawned process exited.
                        return TrySend(pipeName, req, connectTimeoutMs, out resp);
                    }

                    var remaining = (int)(maxWaitMs - sw.ElapsedMilliseconds);
                    if (remaining <= 0) break;
                    Thread.Sleep(Math.Min(delayMs, remaining));
                    if (delayMs < 100)
                        delayMs = Math.Min(100, delayMs * 2);
                }
            }
            catch
            {
                resp = null;
                return false;
            }

            return TrySend(pipeName, req, connectTimeoutMs, out resp);
        }

        private static bool IsPidRunning(int pid)
        {
            if (pid <= 0) return false;
            try
            {
                using (var p = Process.GetProcessById(pid))
                    return !p.HasExited;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Self-contained RFC 8259 JSON serializer/parser used by <see cref="CliDaemon"/> so
    /// native shim binaries can include <c>CliDaemon.cs</c> without pulling <c>CliTelemetryLog.cs</c>.
    /// </summary>
    internal static class CliDaemonJson
    {
        public static void AppendString(StringBuilder sb, string value)
        {
            var s = value ?? string.Empty;
            sb.Append('"');
            for (var i = 0; i < s.Length; i++)
            {
                var ch = s[i];
                switch (ch)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20)
                            sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(ch);
                        break;
                }
            }
            sb.Append('"');
        }

        public static void AppendValue(StringBuilder sb, object value)
        {
            if (value == null) { sb.Append("null"); return; }
            var s = value as string;
            if (s != null) { AppendString(sb, s); return; }
            if (value is bool) { sb.Append(((bool)value) ? "true" : "false"); return; }
            if (value is int) { sb.Append(((int)value).ToString(CultureInfo.InvariantCulture)); return; }
            if (value is long) { sb.Append(((long)value).ToString(CultureInfo.InvariantCulture)); return; }
            if (value is double) { sb.Append(((double)value).ToString("R", CultureInfo.InvariantCulture)); return; }

            var dict = value as IDictionary<string, object>;
            if (dict != null)
            {
                sb.Append('{');
                var first = true;
                foreach (var kv in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    AppendString(sb, kv.Key);
                    sb.Append(':');
                    AppendValue(sb, kv.Value);
                }
                sb.Append('}');
                return;
            }

            var list = value as IEnumerable;
            if (list != null)
            {
                sb.Append('[');
                var first = true;
                foreach (var item in list)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    AppendValue(sb, item);
                }
                sb.Append(']');
                return;
            }

            AppendString(sb, Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        public static Dictionary<string, object> ParseObject(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new FormatException("Empty JSON input.");
            var index = 0;
            var root = ParseValue(json, ref index);
            SkipWhitespace(json, ref index);
            if (index != json.Length)
                throw new FormatException("Unexpected trailing characters in JSON.");
            var obj = root as Dictionary<string, object>;
            if (obj == null)
                throw new FormatException("Root JSON value is not an object.");
            return obj;
        }

        public static string GetString(IDictionary<string, object> obj, string key)
        {
            object val;
            if (obj == null || !obj.TryGetValue(key, out val) || val == null)
                return null;
            return val as string ?? Convert.ToString(val, CultureInfo.InvariantCulture);
        }

        public static int GetInt(IDictionary<string, object> obj, string key, int fallback)
        {
            object val;
            if (obj == null || !obj.TryGetValue(key, out val) || val == null)
                return fallback;
            if (val is long) return (int)(long)val;
            if (val is int) return (int)val;
            int parsed;
            return int.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)
                ? parsed
                : fallback;
        }

        public static long GetLong(IDictionary<string, object> obj, string key, long fallback)
        {
            object val;
            if (obj == null || !obj.TryGetValue(key, out val) || val == null)
                return fallback;
            if (val is long) return (long)val;
            if (val is int) return (int)val;
            long parsed;
            return long.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)
                ? parsed
                : fallback;
        }

        public static bool GetBool(IDictionary<string, object> obj, string key, bool fallback)
        {
            object val;
            if (obj == null || !obj.TryGetValue(key, out val) || val == null)
                return fallback;
            if (val is bool) return (bool)val;
            bool parsed;
            return bool.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), out parsed) ? parsed : fallback;
        }

        private static object ParseValue(string s, ref int i)
        {
            SkipWhitespace(s, ref i);
            if (i >= s.Length) throw new FormatException("Unexpected end of JSON.");
            var c = s[i];
            if (c == '{') return ParseDict(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == '"') return ParseString(s, ref i);
            if (c == 't') { ExpectLiteral(s, ref i, "true"); return true; }
            if (c == 'f') { ExpectLiteral(s, ref i, "false"); return false; }
            if (c == 'n') { ExpectLiteral(s, ref i, "null"); return null; }
            if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber(s, ref i);
            throw new FormatException("Unexpected character '" + c + "' in JSON.");
        }

        private static Dictionary<string, object> ParseDict(string s, ref int i)
        {
            var dict = new Dictionary<string, object>(StringComparer.Ordinal);
            i++;
            SkipWhitespace(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return dict; }

            while (true)
            {
                SkipWhitespace(s, ref i);
                if (i >= s.Length || s[i] != '"')
                    throw new FormatException("Expected property name in JSON object.");
                var key = ParseString(s, ref i);
                SkipWhitespace(s, ref i);
                if (i >= s.Length || s[i] != ':')
                    throw new FormatException("Expected ':' in JSON object.");
                i++;
                dict[key] = ParseValue(s, ref i);
                SkipWhitespace(s, ref i);
                if (i >= s.Length) throw new FormatException("Unterminated JSON object.");
                if (s[i] == '}') { i++; return dict; }
                if (s[i] != ',') throw new FormatException("Expected ',' or '}' in JSON object.");
                i++;
            }
        }

        private static List<object> ParseArray(string s, ref int i)
        {
            var list = new List<object>();
            i++;
            SkipWhitespace(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return list; }

            while (true)
            {
                list.Add(ParseValue(s, ref i));
                SkipWhitespace(s, ref i);
                if (i >= s.Length) throw new FormatException("Unterminated JSON array.");
                if (s[i] == ']') { i++; return list; }
                if (s[i] != ',') throw new FormatException("Expected ',' or ']' in JSON array.");
                i++;
            }
        }

        private static string ParseString(string s, ref int i)
        {
            i++;
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                var c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\')
                {
                    if (c < 0x20) throw new FormatException("Unescaped control character in JSON string.");
                    sb.Append(c);
                    continue;
                }
                if (i >= s.Length) throw new FormatException("Unterminated escape in JSON string.");
                var esc = s[i++];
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
                        if (i + 4 > s.Length) throw new FormatException("Short \\uXXXX escape in JSON string.");
                        int codeUnit;
                        if (!int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out codeUnit))
                            throw new FormatException("Invalid \\uXXXX hex in JSON string.");
                        i += 4;
                        sb.Append((char)codeUnit);
                        break;
                    default:
                        throw new FormatException("Invalid escape '\\" + esc + "' in JSON string.");
                }
            }
            throw new FormatException("Unterminated JSON string.");
        }

        private static object ParseNumber(string s, ref int i)
        {
            var start = i;
            if (s[i] == '-') i++;
            if (i >= s.Length || s[i] < '0' || s[i] > '9')
                throw new FormatException("Invalid number in JSON.");
            while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;

            var isFloat = false;
            if (i < s.Length && s[i] == '.')
            {
                isFloat = true;
                i++;
                if (i >= s.Length || s[i] < '0' || s[i] > '9')
                    throw new FormatException("Invalid fraction in JSON number.");
                while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
            }
            if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
            {
                isFloat = true;
                i++;
                if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
                if (i >= s.Length || s[i] < '0' || s[i] > '9')
                    throw new FormatException("Invalid exponent in JSON number.");
                while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
            }

            var token = s.Substring(start, i - start);
            if (!isFloat)
            {
                long l;
                if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out l))
                    return l;
            }
            double d;
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                return d;
            throw new FormatException("Numeric overflow in JSON.");
        }

        private static void ExpectLiteral(string s, ref int i, string literal)
        {
            if (i + literal.Length > s.Length || string.CompareOrdinal(s, i, literal, 0, literal.Length) != 0)
                throw new FormatException("Invalid JSON literal.");
            i += literal.Length;
        }

        private static void SkipWhitespace(string s, ref int i)
        {
            while (i < s.Length)
            {
                var c = s[i];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') i++;
                else break;
            }
        }
    }
}
