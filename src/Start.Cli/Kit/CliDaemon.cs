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
        public const int DefaultRequestRetentionSeconds = 300;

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

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

        private const uint StillActive = 259;

        /// <summary>
        /// Checks whether a process handle returned by <see cref="StartDetachedWithHandle"/> has exited.
        /// Returns <c>true</c> with <paramref name="exitCode"/> when exited; <c>false</c> if still running.
        /// </summary>
        internal static bool TryGetProcessExitCode(IntPtr hProcess, out int exitCode)
        {
            exitCode = 0;
            if (hProcess == IntPtr.Zero) return false;
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return false;
            uint code;
            if (!GetExitCodeProcess(hProcess, out code))
                return false;
            if (code == StillActive)
                return false;
            exitCode = unchecked((int)code);
            return true;
        }

        internal static void CloseProcessHandle(IntPtr hProcess)
        {
            if (hProcess != IntPtr.Zero && RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                try { CloseHandle(hProcess); } catch { }
            }
        }

        /// <summary>
        /// Spawns <paramref name="exePath"/> detached with no console window and
        /// <c>bInheritHandles = false</c>. Returns the child PID, or <c>0</c> on failure.
        /// </summary>
        public static int StartDetached(
            string exePath,
            string arguments,
            string workingDirectory = null,
            IDictionary<string, string> environmentOverrides = null)
        {
            int pid;
            var hProc = StartDetachedWithHandle(exePath, arguments, out pid, workingDirectory, environmentOverrides);
            CloseProcessHandle(hProc);
            return pid;
        }

        /// <summary>
        /// Same as <see cref="StartDetached"/>, but retains the native process handle on Windows
        /// so callers can detect immediate non-zero exits via <see cref="TryGetProcessExitCode"/>.
        /// Callers MUST close the returned handle via <see cref="CloseProcessHandle"/>.
        /// </summary>
        internal static IntPtr StartDetachedWithHandle(
            string exePath,
            string arguments,
            out int pid,
            string workingDirectory = null,
            IDictionary<string, string> environmentOverrides = null)
        {
            pid = 0;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                return IntPtr.Zero;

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
                    {
                        pid = proc != null ? proc.Id : 0;
                        return IntPtr.Zero;
                    }
                }
                catch
                {
                    pid = 0;
                    return IntPtr.Zero;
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
                    pid = 0;
                    return IntPtr.Zero;
                }

                pid = pi.dwProcessId;
                if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
                return pi.hProcess;
            }
            catch
            {
                pid = 0;
                return IntPtr.Zero;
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
        public string RequestId { get; set; }
        public int ConnectTimeoutMs { get; set; }
        public int QueueTimeoutMs { get; set; }
        public int ExecTimeoutMs { get; set; }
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
            if (!string.IsNullOrWhiteSpace(RequestId))
            {
                sb.Append(",\"requestId\":");
                CliDaemonJson.AppendString(sb, RequestId);
            }
            if (ConnectTimeoutMs > 0)
                sb.Append(",\"connectTimeoutMs\":").Append(ConnectTimeoutMs.ToString(CultureInfo.InvariantCulture));
            if (QueueTimeoutMs > 0)
                sb.Append(",\"queueTimeoutMs\":").Append(QueueTimeoutMs.ToString(CultureInfo.InvariantCulture));
            if (ExecTimeoutMs > 0)
                sb.Append(",\"execTimeoutMs\":").Append(ExecTimeoutMs.ToString(CultureInfo.InvariantCulture));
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
                RequestId = CliDaemonJson.GetString(obj, "requestId"),
                ConnectTimeoutMs = CliDaemonJson.GetInt(obj, "connectTimeoutMs", 0),
                QueueTimeoutMs = CliDaemonJson.GetInt(obj, "queueTimeoutMs", 0),
                ExecTimeoutMs = CliDaemonJson.GetInt(obj, "execTimeoutMs", 0),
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
        public string RequestId { get; set; }
        public string OpStatus { get; set; }
        public long QueueMs { get; set; } = -1;
        public long ExecMs { get; set; } = -1;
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
            if (!string.IsNullOrWhiteSpace(RequestId))
            {
                sb.Append(",\"requestId\":");
                CliDaemonJson.AppendString(sb, RequestId);
            }
            if (!string.IsNullOrWhiteSpace(OpStatus))
            {
                sb.Append(",\"opStatus\":");
                CliDaemonJson.AppendString(sb, OpStatus);
            }
            if (QueueMs >= 0)
                sb.Append(",\"queueMs\":").Append(QueueMs.ToString(CultureInfo.InvariantCulture));
            if (ExecMs >= 0)
                sb.Append(",\"execMs\":").Append(ExecMs.ToString(CultureInfo.InvariantCulture));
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
                Warm = CliDaemonJson.GetBool(obj, "warm", true),
                RequestId = CliDaemonJson.GetString(obj, "requestId"),
                OpStatus = CliDaemonJson.GetString(obj, "opStatus"),
                QueueMs = CliDaemonJson.GetLong(obj, "queueMs", -1),
                ExecMs = CliDaemonJson.GetLong(obj, "execMs", -1)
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
        private readonly object _recordsLock = new object();
        private readonly Dictionary<string, RequestRecord> _records = new Dictionary<string, RequestRecord>(StringComparer.Ordinal);
        private readonly Queue<string> _recordOrder = new Queue<string>();
        private const int MaxTrackedRecords = 128;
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

        private sealed class RequestRecord
        {
            public string RequestId;
            public string Status;
            public long EnqueuedStamp;
            public long StartedStamp;
            public long FinishedStamp;
            public long QueueMs = -1;
            public long ExecMs = -1;
            public int? ExitCode;
            public bool? Ok;
            public string Stdout;
            public string Stderr;
        }

        private sealed class WorkItem
        {
            public CliDaemonRequest Request;
            public CliDaemonResponse Response;
            public RequestRecord Record;
            public long EnqueuedStamp;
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

                    var reqOp = !string.IsNullOrWhiteSpace(req.Op) ? req.Op.Trim().ToLowerInvariant() : "run";

                    // Fast-path non-blocking status lookup for a specific requestId so callers can query
                    // in-flight / completed operations even while the STA thread is busy executing a request.
                    if (reqOp == "status" && !string.IsNullOrWhiteSpace(req.RequestId))
                    {
                        var lookupResp = BuildRequestStatusResponse(req.RequestId.Trim());
                        writer.WriteLine(lookupResp.ToJson());
                        return;
                    }

                    RequestRecord rec = null;
                    var nowStamp = Stopwatch.GetTimestamp();
                    if (reqOp == "run")
                    {
                        if (string.IsNullOrWhiteSpace(req.RequestId))
                            req.RequestId = Guid.NewGuid().ToString("N").Substring(0, 12);
                        rec = RegisterRequestRecord(req.RequestId.Trim(), nowStamp);
                    }

                    var item = new WorkItem { Request = req, Record = rec, EnqueuedStamp = nowStamp };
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
                        if (rec != null) UpdateRecordStatus(rec, "cancelled", -1, -1, false, 1, string.Empty, "Daemon is shutting down.");
                        var stopping = BuildMetaResponse(false, 1, string.Empty, "Daemon is shutting down.");
                        stopping.RequestId = req.RequestId;
                        stopping.OpStatus = "cancelled";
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
                        var queueMs = ElapsedMsSince(item.EnqueuedStamp);
                        try
                        {
                                if (item.Request != null && item.Request.QueueTimeoutMs > 0 && queueMs > item.Request.QueueTimeoutMs)
                            {
                                var qErr = "Daemon queue timeout (" + item.Request.QueueTimeoutMs + " ms) exceeded after " + queueMs + " ms.";
                                var qResp = BuildMetaResponse(false, 124, string.Empty, qErr);
                                qResp.RequestId = item.Request.RequestId;
                                qResp.OpStatus = "cancelled";
                                qResp.QueueMs = queueMs;
                                qResp.ExecMs = 0;
                                if (item.Record != null) UpdateRecordStatus(item.Record, "cancelled", queueMs, 0, false, 124, string.Empty, qErr);
                                item.Response = qResp;
                            }
                            else
                            {
                                var startStamp = Stopwatch.GetTimestamp();
                                if (item.Record != null)
                                {
                                    lock (_recordsLock)
                                    {
                                        item.Record.Status = "running";
                                        item.Record.StartedStamp = startStamp;
                                        item.Record.QueueMs = queueMs;
                                    }
                                }
                                var resp = ExecuteOnSta(item.Request);
                                var execMs = ElapsedMsSince(startStamp);
                                if (resp != null && item.Request != null)
                                {
                                    resp.RequestId = item.Request.RequestId;
                                    resp.QueueMs = queueMs;
                                    resp.ExecMs = execMs;
                                    if (string.IsNullOrWhiteSpace(resp.OpStatus))
                                        resp.OpStatus = "completed";
                                }
                                if (item.Record != null)
                                {
                                    UpdateRecordStatus(
                                        item.Record,
                                        "completed",
                                        queueMs,
                                        execMs,
                                        resp != null && resp.Ok,
                                        resp != null ? resp.ExitCode : 1,
                                        resp != null ? resp.Stdout : string.Empty,
                                        resp != null ? resp.Stderr : string.Empty);
                                }
                                item.Response = resp;
                            }
                        }
                        catch (Exception ex)
                        {
                            var errResp = BuildMetaResponse(false, 1, string.Empty, ex.Message);
                            if (item.Request != null) errResp.RequestId = item.Request.RequestId;
                            errResp.OpStatus = "completed";
                            errResp.QueueMs = queueMs;
                            if (item.Record != null) UpdateRecordStatus(item.Record, "completed", queueMs, -1, false, 1, string.Empty, ex.Message);
                            item.Response = errResp;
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
                IDictionary<string, object> extra = null;
                if (_onStatus != null)
                {
                    try { extra = _onStatus(); }
                    catch (Exception ex)
                    {
                        extra = new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "statusError", ex.Message }
                        };
                    }
                }
                if (extra == null)
                    extra = new Dictionary<string, object>(StringComparer.Ordinal);
                extra["retentionWindowSec"] = CliDaemon.DefaultRequestRetentionSeconds;
                status.Extra = extra;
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

        private RequestRecord RegisterRequestRecord(string requestId, long enqueuedStamp)
        {
            var rec = new RequestRecord
            {
                RequestId = requestId,
                Status = "queued",
                EnqueuedStamp = enqueuedStamp
            };
            lock (_recordsLock)
            {
                PruneExpiredRecordsLocked();
                _records[requestId] = rec;
                _recordOrder.Enqueue(requestId);
                while (_recordOrder.Count > MaxTrackedRecords)
                {
                    var oldest = _recordOrder.Dequeue();
                    RequestRecord oldRec;
                    if (_records.TryGetValue(oldest, out oldRec) &&
                        (oldRec.Status == "completed" || oldRec.Status == "cancelled"))
                    {
                        _records.Remove(oldest);
                    }
                }
            }
            return rec;
        }

        private void UpdateRecordStatus(RequestRecord rec, string status, long queueMs, long execMs, bool ok, int exitCode, string stdout = null, string stderr = null)
        {
            lock (_recordsLock)
            {
                rec.Status = status;
                rec.FinishedStamp = Stopwatch.GetTimestamp();
                if (queueMs >= 0) rec.QueueMs = queueMs;
                if (execMs >= 0) rec.ExecMs = execMs;
                rec.Ok = ok;
                rec.ExitCode = exitCode;
                if (stdout != null) rec.Stdout = stdout;
                if (stderr != null) rec.Stderr = stderr;
            }
        }

        private void PruneExpiredRecordsLocked()
        {
            var retentionMs = CliDaemon.DefaultRequestRetentionSeconds * 1000L;
            if (_records.Count == 0 || retentionMs <= 0) return;

            var expired = new List<string>();
            foreach (var kv in _records)
            {
                var r = kv.Value;
                if (r != null &&
                    (r.Status == "completed" || r.Status == "cancelled") &&
                    r.FinishedStamp > 0 &&
                    ElapsedMsSince(r.FinishedStamp) > retentionMs)
                {
                    expired.Add(kv.Key);
                }
            }
            for (var i = 0; i < expired.Count; i++)
                _records.Remove(expired[i]);
        }

        private CliDaemonResponse BuildRequestStatusResponse(string requestId)
        {
            RequestRecord rec;
            var found = false;
            var status = "unknown";
            long queueMs = -1;
            long execMs = -1;
            int? exitCode = null;
            bool? ok = null;
            string stdout = string.Empty;
            string stderr = string.Empty;

            lock (_recordsLock)
            {
                PruneExpiredRecordsLocked();
                if (_records.TryGetValue(requestId, out rec))
                {
                    found = true;
                    status = rec.Status;
                    queueMs = rec.QueueMs >= 0 ? rec.QueueMs : ElapsedMsSince(rec.EnqueuedStamp);
                    if (rec.ExecMs >= 0)
                        execMs = rec.ExecMs;
                    else if (rec.StartedStamp > 0)
                        execMs = ElapsedMsSince(rec.StartedStamp);
                    exitCode = rec.ExitCode;
                    ok = rec.Ok;
                    stdout = rec.Stdout ?? string.Empty;
                    stderr = rec.Stderr ?? string.Empty;
                }
            }

            if (!found)
            {
                var notFoundResp = BuildMetaResponse(false, 1, string.Empty, "Unknown or expired requestId: " + requestId);
                notFoundResp.RequestId = requestId;
                notFoundResp.OpStatus = "unknown";
                notFoundResp.Extra = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "requestId", requestId },
                    { "opStatus", "unknown" },
                    { "code", "UNKNOWN_REQUEST" },
                    { "retentionWindowSec", CliDaemon.DefaultRequestRetentionSeconds }
                };
                return notFoundResp;
            }

            var resp = BuildMetaResponse(true, 0, stdout, stderr);
            resp.RequestId = requestId;
            resp.OpStatus = status;
            resp.QueueMs = queueMs;
            resp.ExecMs = execMs;
            var extra = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "requestId", requestId },
                { "opStatus", status },
                { "retentionWindowSec", CliDaemon.DefaultRequestRetentionSeconds }
            };
            if (queueMs >= 0) extra["queueMs"] = queueMs;
            if (execMs >= 0) extra["execMs"] = execMs;
            if (ok.HasValue) extra["completedOk"] = ok.Value;
            if (exitCode.HasValue) extra["completedExitCode"] = exitCode.Value;
            resp.Extra = extra;
            return resp;
        }

        private void DrainPendingQueue()
        {
            lock (_queueLock)
            {
                while (_queue.Count > 0)
                {
                    var item = _queue.Dequeue();
                    if (item.Record != null) UpdateRecordStatus(item.Record, "cancelled", -1, -1, false, 1, string.Empty, "Daemon stopped before executing request.");
                    item.Response = BuildMetaResponse(false, 1, string.Empty, "Daemon stopped before executing request.");
                    if (item.Request != null) item.Response.RequestId = item.Request.RequestId;
                    item.Response.OpStatus = "cancelled";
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

    internal enum CliDaemonSendStatus
    {
        NotAvailable,
        Completed,
        ExecTimeout,
        Error
    }

    internal sealed class CliDaemonSendResult
    {
        public CliDaemonSendStatus Status { get; set; }
        public bool Dispatched { get; set; }
        public string RequestId { get; set; }
        public string OpStatus { get; set; }
        public long ConnectMs { get; set; }
        public long QueueMs { get; set; } = -1;
        public long ExecMs { get; set; }
        public CliDaemonResponse Response { get; set; }
        public string Error { get; set; }
    }

    internal sealed class CliDaemonStartResult
    {
        public bool Started { get; set; }
        public int SpawnedPid { get; set; }
        public bool ExitedEarly { get; set; }
        public int? EarlyExitCode { get; set; }
        public bool IncompatibleDaemonServe { get; set; }
        public string FallbackReason { get; set; }
        public CliDaemonSendResult SendResult { get; set; }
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
            var res = TrySendDetailed(pipeName, req, connectTimeoutMs, 0, 0);
            resp = res.Response;
            return res.Status == CliDaemonSendStatus.Completed && resp != null;
        }

        /// <summary>
        /// Sends a request to a running daemon pipe with separate connect, queue, and execution deadlines.
        /// Tracks whether the request was dispatched so callers never auto-retry an in-flight operation.
        /// </summary>
        public static CliDaemonSendResult TrySendDetailed(
            string pipeName,
            CliDaemonRequest req,
            int connectTimeoutMs,
            int queueTimeoutMs = 0,
            int execTimeoutMs = 0,
            Action<string, CliDaemonResponse> onLateCompletion = null)
        {
            if (string.IsNullOrWhiteSpace(pipeName) || req == null)
            {
                return new CliDaemonSendResult
                {
                    Status = CliDaemonSendStatus.NotAvailable,
                    Dispatched = false,
                    Error = "Invalid pipeName or request."
                };
            }

            if (string.IsNullOrWhiteSpace(req.RequestId))
                req.RequestId = Guid.NewGuid().ToString("N").Substring(0, 12);

            var trimmedPipe = pipeName.Trim();
            if (!IsPipeAvailable(trimmedPipe))
            {
                return new CliDaemonSendResult
                {
                    Status = CliDaemonSendStatus.NotAvailable,
                    Dispatched = false,
                    RequestId = req.RequestId
                };
            }

            var connectTimeout = connectTimeoutMs > 0 ? connectTimeoutMs : CliDaemon.DefaultConnectTimeoutMs;
            req.ConnectTimeoutMs = connectTimeout;
            if (queueTimeoutMs > 0) req.QueueTimeoutMs = queueTimeoutMs;
            if (execTimeoutMs > 0) req.ExecTimeoutMs = execTimeoutMs;

            var dispatched = false;
            var timedOut = false;
            var transferredOwnership = false;
            var connectSw = Stopwatch.StartNew();
            var execSw = new Stopwatch();
            NamedPipeClientStream client = null;
            StreamWriter writer = null;
            StreamReader reader = null;
            try
            {
#if NETFRAMEWORK
                var clientOptions = PipeOptions.Asynchronous;
#else
                var clientOptions = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
#endif
                string line = null;
                client = new NamedPipeClientStream(".", trimmedPipe, PipeDirection.InOut, clientOptions);
                client.Connect(connectTimeout);
                connectSw.Stop();

                writer = new StreamWriter(client, CliDaemon.Utf8NoBom, 4096, true) { AutoFlush = true, NewLine = "\n" };
                reader = new StreamReader(client, CliDaemon.Utf8NoBom, false, 4096, true);
                writer.WriteLine(req.ToJson());
                dispatched = true;
                execSw.Start();

                if (execTimeoutMs > 0)
                {
                    var readTask = reader.ReadLineAsync();
                    if (!readTask.Wait(execTimeoutMs))
                    {
                        timedOut = true;
                        execSw.Stop();
                        if (onLateCompletion != null)
                        {
                            transferredOwnership = true;
                            TrackLateCompletionAsync(client, writer, reader, readTask, req.RequestId, onLateCompletion);
                        }
                    }
                    else
                    {
                        line = readTask.GetAwaiter().GetResult();
                        execSw.Stop();
                    }
                }
                else
                {
                    line = reader.ReadLine();
                    execSw.Stop();
                }

                if (timedOut)
                {
                    var probedStatus = ProbeRequestOpStatus(trimmedPipe, req.RequestId, 150);
                    return new CliDaemonSendResult
                    {
                        Status = CliDaemonSendStatus.ExecTimeout,
                        Dispatched = true,
                        RequestId = req.RequestId,
                        OpStatus = probedStatus,
                        ConnectMs = connectSw.ElapsedMilliseconds,
                        ExecMs = execSw.ElapsedMilliseconds,
                        Error = "Daemon execution deadline (" + execTimeoutMs + " ms) expired after request was dispatched. Do not auto-retry; query cli_daemon status with requestId."
                    };
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    return new CliDaemonSendResult
                    {
                        Status = CliDaemonSendStatus.Error,
                        Dispatched = dispatched,
                        RequestId = req.RequestId,
                        OpStatus = "unknown",
                        ConnectMs = connectSw.ElapsedMilliseconds,
                        ExecMs = execSw.ElapsedMilliseconds,
                        Error = "Daemon closed pipe without returning a response."
                    };
                }

                var parsed = CliDaemonResponse.FromJson(line);
                if (parsed == null)
                {
                    return new CliDaemonSendResult
                    {
                        Status = CliDaemonSendStatus.Error,
                        Dispatched = dispatched,
                        RequestId = req.RequestId,
                        OpStatus = "unknown",
                        ConnectMs = connectSw.ElapsedMilliseconds,
                        ExecMs = execSw.ElapsedMilliseconds,
                        Error = "Failed to parse daemon response JSON."
                    };
                }

                return new CliDaemonSendResult
                {
                    Status = CliDaemonSendStatus.Completed,
                    Dispatched = true,
                    RequestId = !string.IsNullOrWhiteSpace(parsed.RequestId) ? parsed.RequestId : req.RequestId,
                    OpStatus = !string.IsNullOrWhiteSpace(parsed.OpStatus) ? parsed.OpStatus : "completed",
                    ConnectMs = connectSw.ElapsedMilliseconds,
                    QueueMs = parsed.QueueMs,
                    ExecMs = parsed.ExecMs >= 0 ? parsed.ExecMs : execSw.ElapsedMilliseconds,
                    Response = parsed
                };
            }
            catch (Exception ex)
            {
                connectSw.Stop();
                execSw.Stop();
                if (timedOut)
                {
                    var probedStatus = ProbeRequestOpStatus(trimmedPipe, req.RequestId, 150);
                    return new CliDaemonSendResult
                    {
                        Status = CliDaemonSendStatus.ExecTimeout,
                        Dispatched = true,
                        RequestId = req.RequestId,
                        OpStatus = probedStatus,
                        ConnectMs = connectSw.ElapsedMilliseconds,
                        ExecMs = execSw.ElapsedMilliseconds,
                        Error = "Daemon execution deadline (" + execTimeoutMs + " ms) expired after request was dispatched. Do not auto-retry; query cli_daemon status with requestId."
                    };
                }
                return new CliDaemonSendResult
                {
                    Status = dispatched ? CliDaemonSendStatus.Error : CliDaemonSendStatus.NotAvailable,
                    Dispatched = dispatched,
                    RequestId = req.RequestId,
                    OpStatus = dispatched ? "unknown" : null,
                    ConnectMs = connectSw.ElapsedMilliseconds,
                    ExecMs = execSw.ElapsedMilliseconds,
                    Error = ex.Message
                };
            }
            finally
            {
                if (!transferredOwnership)
                {
                    try { if (reader != null) reader.Dispose(); } catch { }
                    try { if (writer != null) writer.Dispose(); } catch { }
                    try { if (client != null) client.Dispose(); } catch { }
                }
            }
        }

        private static void TrackLateCompletionAsync(
            NamedPipeClientStream client,
            StreamWriter writer,
            StreamReader reader,
            Task<string> readTask,
            string requestId,
            Action<string, CliDaemonResponse> onLateCompletion)
        {
            Task.Run(async () =>
            {
                try
                {
                    var maxWaitMs = CliDaemon.DefaultRequestRetentionSeconds * 1000;
                    var finished = await Task.WhenAny(readTask, Task.Delay(maxWaitMs)).ConfigureAwait(false);
                    if (finished == readTask)
                    {
                        var lateLine = await readTask.ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(lateLine))
                        {
                            var resp = CliDaemonResponse.FromJson(lateLine);
                            if (resp != null)
                            {
                                if (string.IsNullOrWhiteSpace(resp.RequestId))
                                    resp.RequestId = requestId;
                                if (string.IsNullOrWhiteSpace(resp.OpStatus))
                                    resp.OpStatus = "completed";
                                onLateCompletion(requestId, resp);
                                return;
                            }
                        }
                    }
                    onLateCompletion(requestId, new CliDaemonResponse
                    {
                        Ok = false,
                        ExitCode = 1,
                        RequestId = requestId,
                        OpStatus = "unknown",
                        Stderr = "Daemon pipe closed without terminal payload after caller timeout."
                    });
                }
                catch (Exception ex)
                {
                    try
                    {
                        onLateCompletion(requestId, new CliDaemonResponse
                        {
                            Ok = false,
                            ExitCode = 1,
                            RequestId = requestId,
                            OpStatus = "unknown",
                            Stderr = ex.Message
                        });
                    }
                    catch { }
                }
                finally
                {
                    try { if (reader != null) reader.Dispose(); } catch { }
                    try { if (writer != null) writer.Dispose(); } catch { }
                    try { if (client != null) client.Dispose(); } catch { }
                }
            });
        }

        private static string ProbeRequestOpStatus(string pipeName, string requestId, int probeTimeoutMs)
        {
            if (string.IsNullOrWhiteSpace(requestId)) return "running";
            try
            {
                var statusReq = new CliDaemonRequest
                {
                    Version = CliDaemon.ProtocolVersion,
                    Op = "status",
                    RequestId = requestId
                };
#if NETFRAMEWORK
                var clientOptions = PipeOptions.Asynchronous;
#else
                var clientOptions = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
#endif
                using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, clientOptions))
                {
                    client.Connect(probeTimeoutMs);
                    using (var writer = new StreamWriter(client, CliDaemon.Utf8NoBom, 4096, true) { AutoFlush = true, NewLine = "\n" })
                    using (var reader = new StreamReader(client, CliDaemon.Utf8NoBom, false, 4096, true))
                    {
                        writer.WriteLine(statusReq.ToJson());
                        var readTask = reader.ReadLineAsync();
                        if (readTask.Wait(probeTimeoutMs))
                        {
                            var line = readTask.GetAwaiter().GetResult();
                            if (!string.IsNullOrWhiteSpace(line))
                            {
                                var resp = CliDaemonResponse.FromJson(line);
                                if (resp != null && !string.IsNullOrWhiteSpace(resp.OpStatus))
                                    return resp.OpStatus;
                            }
                        }
                    }
                }
            }
            catch { }
            return "running";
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
            var startRes = EnsureStartedAndSendDetailed(
                pipeName, workerExePath, daemonServeArgs, req,
                startupTimeoutMs, connectTimeoutMs, 0, 0,
                workingDirectory, spawnEnv);
            resp = startRes.SendResult != null ? startRes.SendResult.Response : null;
            return startRes.SendResult != null && startRes.SendResult.Status == CliDaemonSendStatus.Completed && resp != null;
        }

        /// <summary>
        /// Detailed variant of <see cref="EnsureStartedAndSend"/> that detects immediate non-zero worker exits
        /// (incompatible <c>--daemon-serve</c>) without waiting the full startup timeout, and preserves
        /// <see cref="CliDaemonSendResult.Dispatched"/> on execution timeouts.
        /// </summary>
        public static CliDaemonStartResult EnsureStartedAndSendDetailed(
            string pipeName,
            string workerExePath,
            string daemonServeArgs,
            CliDaemonRequest req,
            int startupTimeoutMs,
            int connectTimeoutMs,
            int queueTimeoutMs = 0,
            int execTimeoutMs = 0,
            string workingDirectory = null,
            IDictionary<string, string> spawnEnv = null,
            Action<string, CliDaemonResponse> onLateCompletion = null)
        {
            var existing = TrySendDetailed(pipeName, req, connectTimeoutMs, queueTimeoutMs, execTimeoutMs, onLateCompletion);
            if (existing.Status == CliDaemonSendStatus.Completed || existing.Dispatched)
            {
                return new CliDaemonStartResult
                {
                    Started = existing.Status == CliDaemonSendStatus.Completed,
                    SendResult = existing
                };
            }

            if (string.IsNullOrWhiteSpace(workerExePath) || !File.Exists(workerExePath))
            {
                return new CliDaemonStartResult
                {
                    Started = false,
                    FallbackReason = "worker-exe-not-found"
                };
            }

            var maxWaitMs = startupTimeoutMs > 0 ? startupTimeoutMs : CliDaemon.DefaultStartupTimeoutMs;
            IntPtr hProc = IntPtr.Zero;
            try
            {
                var serveArgs = string.IsNullOrWhiteSpace(daemonServeArgs) ? "--daemon-serve" : daemonServeArgs;
                int pid;
                hProc = CliDaemon.StartDetachedWithHandle(workerExePath, serveArgs, out pid, workingDirectory, spawnEnv);
                if (pid <= 0)
                {
                    return new CliDaemonStartResult
                    {
                        Started = false,
                        FallbackReason = "daemon-spawn-failed"
                    };
                }

                var sw = Stopwatch.StartNew();
                var delayMs = 10;
                while (sw.ElapsedMilliseconds < maxWaitMs)
                {
                    if (IsPipeAvailable(pipeName))
                    {
                        var sent = TrySendDetailed(pipeName, req, connectTimeoutMs, queueTimeoutMs, execTimeoutMs, onLateCompletion);
                        if (sent.Status == CliDaemonSendStatus.Completed || sent.Dispatched)
                        {
                            return new CliDaemonStartResult
                            {
                                Started = true,
                                SpawnedPid = pid,
                                SendResult = sent
                            };
                        }
                    }

                    int earlyCode;
                    var exited = CliDaemon.TryGetProcessExitCode(hProc, out earlyCode);
                    if (!exited && hProc == IntPtr.Zero && !IsPidRunning(pid))
                    {
                        exited = true;
                        earlyCode = 1;
                    }

                    if (exited)
                    {
                        // Another worker may have bound the pipe before this spawned process exited.
                        var raceSent = TrySendDetailed(pipeName, req, connectTimeoutMs, queueTimeoutMs, execTimeoutMs, onLateCompletion);
                        if (raceSent.Status == CliDaemonSendStatus.Completed || raceSent.Dispatched)
                        {
                            return new CliDaemonStartResult
                            {
                                Started = true,
                                SpawnedPid = pid,
                                SendResult = raceSent
                            };
                        }

                        return new CliDaemonStartResult
                        {
                            Started = false,
                            SpawnedPid = pid,
                            ExitedEarly = true,
                            EarlyExitCode = earlyCode,
                            IncompatibleDaemonServe = earlyCode != 0,
                            FallbackReason = earlyCode != 0
                                ? "daemon-serve-incompatible-exit-" + earlyCode.ToString(CultureInfo.InvariantCulture)
                                : "daemon-serve-exited-0"
                        };
                    }

                    var remaining = (int)(maxWaitMs - sw.ElapsedMilliseconds);
                    if (remaining <= 0) break;
                    Thread.Sleep(Math.Min(delayMs, remaining));
                    if (delayMs < 100)
                        delayMs = Math.Min(100, delayMs * 2);
                }

                var finalSent = TrySendDetailed(pipeName, req, connectTimeoutMs, queueTimeoutMs, execTimeoutMs, onLateCompletion);
                return new CliDaemonStartResult
                {
                    Started = finalSent.Status == CliDaemonSendStatus.Completed,
                    SpawnedPid = pid,
                    FallbackReason = finalSent.Status == CliDaemonSendStatus.Completed ? null : "daemon-startup-timeout",
                    SendResult = finalSent
                };
            }
            catch (Exception ex)
            {
                return new CliDaemonStartResult
                {
                    Started = false,
                    FallbackReason = "daemon-start-exception: " + ex.Message
                };
            }
            finally
            {
                CliDaemon.CloseProcessHandle(hProc);
            }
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
