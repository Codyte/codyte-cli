using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Start.Cli.Kit;

namespace Start.Cli
{
    internal static class McpServer
    {
        private const string DefaultProtocolVersion = "2024-11-05";
        private const int DefaultTimeoutMs = 30000;
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        internal sealed class CliLaunchSpec
        {
            public string FileName { get; set; }
            public string[] PrefixArgs { get; set; } = Array.Empty<string>();
            public bool IsDirectExe { get; set; }
            public string InstallDir { get; set; }
        }

        private sealed class BatchCallSpec
        {
            public int Index { get; set; }
            public string CliRaw { get; set; }
            public string CanonicalCli { get; set; }
            public ProductSpec Product { get; set; }
            public string[] Args { get; set; }
            public string Cwd { get; set; }
        }

        private sealed class RawCallResult
        {
            public int Index { get; set; }
            public string Cli { get; set; }
            public bool Ok { get; set; }
            public int ExitCode { get; set; }
            public string Transport { get; set; }
            public long DurationMs { get; set; }
            public int? DaemonPid { get; set; }
            public string RequestId { get; set; }
            public string OpStatus { get; set; }
            public bool TimedOut { get; set; }
            public long? ConnectMs { get; set; }
            public long? QueueMs { get; set; }
            public long? ExecMs { get; set; }
            public int? WorkerMajor { get; set; }
            public int? PortalPid { get; set; }
            public bool? RuntimeCompatible { get; set; }
            public string FallbackReason { get; set; }
            public string ErrorCode { get; set; }
            public string ProfilePath { get; set; }
            public object AppliedProfile { get; set; }
            public object EffectiveTarget { get; set; }
            public string StdOut { get; set; } = string.Empty;
            public string StdErr { get; set; } = string.Empty;
        }

        private sealed class HubRequestRecord
        {
            public string RequestId { get; set; }
            public string Cli { get; set; }
            public string PipeName { get; set; }
            public string OpStatus { get; set; }
            public long DispatchedStamp { get; set; }
            public long FinishedStamp { get; set; }
            public int? DaemonPid { get; set; }
            public long QueueMs { get; set; } = -1;
            public long ExecMs { get; set; } = -1;
            public bool? Ok { get; set; }
            public int? ExitCode { get; set; }
            public int? WorkerMajor { get; set; }
            public int? PortalPid { get; set; }
            public string Stdout { get; set; } = string.Empty;
            public string Stderr { get; set; } = string.Empty;
        }

        private const int MaxTrackedHubRequests = 256;
        private static readonly object HubRecordsLock = new object();
        private static readonly Dictionary<string, HubRequestRecord> HubRequests = new Dictionary<string, HubRequestRecord>(StringComparer.Ordinal);
        private static readonly Queue<string> HubRequestOrder = new Queue<string>();

        private sealed class TruncatedItemView
        {
            public string Text { get; set; }
            public int ShownBytes { get; set; }
            public int TotalBytes { get; set; }
            public bool Truncated { get; set; }
            public string FullOutputPath { get; set; }
            public string BudgetNote { get; set; }
        }

        public static async Task<int> RunStdioAsync(HubEnvironment env, TextReader input, TextWriter output, CancellationToken cancellationToken = default)
        {
            if (env == null) env = HubEnvironment.CreateDefault();
            var writeLock = new object();

            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await input.ReadLineAsync().ConfigureAwait(false);
                if (line == null)
                    break;

                if (string.IsNullOrWhiteSpace(line))
                    continue;

                var responseJson = await HandleLineAsync(env, line).ConfigureAwait(false);
                if (responseJson != null)
                {
                    lock (writeLock)
                    {
                        output.WriteLine(responseJson);
                        output.Flush();
                    }
                }
            }

            return 0;
        }

        internal static async Task<string> HandleLineAsync(HubEnvironment env, string line)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(line);
            }
            catch (JsonException ex)
            {
                return SerializeRpcError(null, -32700, "Parse error: " + ex.Message);
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return SerializeRpcError(null, -32600, "Invalid Request: expected JSON object.");

                var hasId = root.TryGetProperty("id", out var idProp) && idProp.ValueKind != JsonValueKind.Undefined;
                JsonElement? idClone = hasId ? idProp.Clone() : (JsonElement?)null;

                if (!root.TryGetProperty("method", out var methodProp) || methodProp.ValueKind != JsonValueKind.String)
                {
                    return hasId ? SerializeRpcError(idClone, -32600, "Invalid Request: missing string method.") : null;
                }

                var method = methodProp.GetString() ?? string.Empty;

                // JSON-RPC notifications have no id and must not produce a response.
                if (!hasId || string.Equals(method, "notifications/initialized", StringComparison.Ordinal))
                {
                    if (!hasId) return null;
                }

                root.TryGetProperty("params", out var paramsProp);

                try
                {
                    switch (method)
                    {
                        case "initialize":
                            return SerializeRpcResult(idClone, HandleInitialize(paramsProp));

                        case "notifications/initialized":
                            return null;

                        case "ping":
                            return SerializeRpcResult(idClone, new { });

                        case "tools/list":
                            return SerializeRpcResult(idClone, HandleToolsList());

                        case "tools/call":
                            return await HandleToolsCallAsync(env, idClone, paramsProp).ConfigureAwait(false);

                        default:
                            return SerializeRpcError(idClone, -32601, "Method not found: " + method);
                    }
                }
                catch (Exception ex)
                {
                    return SerializeRpcError(idClone, -32603, "Internal error: " + ex.Message);
                }
            }
        }

        private static object HandleInitialize(JsonElement paramsProp)
        {
            var protocol = DefaultProtocolVersion;
            if (paramsProp.ValueKind == JsonValueKind.Object &&
                paramsProp.TryGetProperty("protocolVersion", out var pv) &&
                pv.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(pv.GetString()))
            {
                protocol = pv.GetString().Trim();
            }

            return new
            {
                protocolVersion = protocol,
                capabilities = new
                {
                    tools = new { listChanged = false }
                },
                serverInfo = new
                {
                    name = "codyte",
                    version = Catalog.HubVersion
                }
            };
        }

        private static object HandleToolsList()
        {
            var tools = new object[]
            {
                new
                {
                    name = "cli_run",
                    description = "Run a START engineering CLI (cad, tia, revit, solid, codesys, elipse, eplan, proj, codyte). Uses warm Named Pipe daemon (~1-10ms) when available, else spawns native binary directly with host-aware stdout guard.",
                    inputSchema = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["cli"] = new { type = "string", description = "CLI id or command: cad, tia, revit, solid, codesys, elipse, eplan, proj, or codyte." },
                            ["args"] = new { type = "array", items = new { type = "string" }, description = "Arguments passed to the CLI." },
                            ["cwd"] = new { type = "string", description = "Optional working directory." },
                            ["autoDaemon"] = new { type = "boolean", description = "Start daemon automatically if not running before executing (default false)." },
                            ["timeoutMs"] = new { type = "integer", description = "Overall execution timeout in milliseconds (default 30000)." },
                            ["connectTimeoutMs"] = new { type = "integer", description = "Optional daemon pipe connect timeout in milliseconds (default min(timeoutMs, 1500))." },
                            ["queueTimeoutMs"] = new { type = "integer", description = "Optional daemon queue wait timeout in milliseconds." },
                            ["execTimeoutMs"] = new { type = "integer", description = "Optional daemon execution deadline in milliseconds (defaults to timeoutMs)." }
                        },
                        required = new[] { "cli" }
                    }
                },
                new
                {
                    name = "cli_batch",
                    description = "Execute multiple START CLI calls in 1 MCP round-trip (parallel across distinct CLIs, serialized per-CLI for Ring-1 COM/Openness safety) with proportional byte budget and scratch spill.",
                    inputSchema = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["calls"] = new
                            {
                                type = "array",
                                description = "Ordered list of CLI calls to execute.",
                                items = new
                                {
                                    type = "object",
                                    properties = new Dictionary<string, object>
                                    {
                                        ["cli"] = new { type = "string" },
                                        ["args"] = new { type = "array", items = new { type = "string" } },
                                        ["cwd"] = new { type = "string" }
                                    },
                                    required = new[] { "cli" }
                                }
                            },
                            ["parallel"] = new { type = "boolean", description = "Run distinct CLIs concurrently while serializing calls to the same CLI (default true)." },
                            ["maxBytes"] = new { type = "integer", description = "Total UTF-8 byte budget for the batch response (defaults to host cap: 9500 in Antigravity, 25000 in Claude)." }
                        },
                        required = new[] { "calls" }
                    }
                },
                new
                {
                    name = "cli_daemon",
                    description = "Check status, start, or stop a persistent START CLI Named Pipe daemon.",
                    inputSchema = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["cli"] = new { type = "string", description = "CLI id or command: cad, tia, revit, solid, codesys, elipse, eplan, or proj." },
                            ["action"] = new { type = "string", @enum = new[] { "status", "start", "stop" }, description = "Daemon lifecycle action." },
                            ["requestId"] = new { type = "string", description = "Optional requestId for action='status' to query an in-flight or completed daemon operation." }
                        },
                        required = new[] { "cli", "action" }
                    }
                },
                new
                {
                    name = "cli_detect",
                    description = "Detect installed engineering suites, START CLIs, licenses, companion skills, and AI agent hosts in-process (< 5 ms).",
                    inputSchema = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>(),
                        required = Array.Empty<string>()
                    }
                }
            };

            return new { tools };
        }

        private static async Task<string> HandleToolsCallAsync(HubEnvironment env, JsonElement? idClone, JsonElement paramsProp)
        {
            if (paramsProp.ValueKind != JsonValueKind.Object)
                return SerializeRpcError(idClone, -32602, "Invalid params: expected object.");

            if (!paramsProp.TryGetProperty("name", out var nameProp) || nameProp.ValueKind != JsonValueKind.String)
                return SerializeRpcError(idClone, -32602, "Invalid params: missing tool name.");

            var toolName = nameProp.GetString();
            JsonElement argsProp = default;
            var hasArgs = paramsProp.TryGetProperty("arguments", out argsProp) && argsProp.ValueKind == JsonValueKind.Object;
            if (!hasArgs) argsProp = default;

            switch (toolName)
            {
                case "cli_detect":
                {
                    var res = HubCommands.Detect(env);
                    var json = res.RawOutput ?? HubCommands.Serialize(res.Payload);
                    var bounded = CliOutputGuard.EnforceForCurrentHost(json, env.ScratchDir, "mcp-detect", "START_CLI_OUTPUT_LIMIT", env.GetEnv);
                    return SerializeToolResult(idClone, bounded, res.ExitCode != 0);
                }

                case "cli_run":
                {
                    var (text, isError) = await CallCliRunAsync(env, argsProp).ConfigureAwait(false);
                    return SerializeToolResult(idClone, text, isError);
                }

                case "cli_batch":
                {
                    var (text, isError) = await CallCliBatchAsync(env, argsProp).ConfigureAwait(false);
                    return SerializeToolResult(idClone, text, isError);
                }

                case "cli_daemon":
                {
                    var (text, isError) = await CallCliDaemonAsync(env, argsProp).ConfigureAwait(false);
                    return SerializeToolResult(idClone, text, isError);
                }

                default:
                    return SerializeRpcError(idClone, -32602, "Unknown tool: " + toolName);
            }
        }

        // ------------------------------------------------------------------
        // Tool: cli_run
        // ------------------------------------------------------------------
        private static async Task<(string Text, bool IsError)> CallCliRunAsync(HubEnvironment env, JsonElement argsElem)
        {
            var cliRaw = GetJsonString(argsElem, "cli");
            if (string.IsNullOrWhiteSpace(cliRaw))
            {
                var err = HubCommands.Serialize(new { ok = false, error = "Missing required parameter: cli" });
                return (err, true);
            }

            if (!TryResolveCliTarget(cliRaw, out var canonicalCli, out var product))
            {
                var err = HubCommands.Serialize(new
                {
                    ok = false,
                    cli = cliRaw,
                    error = "Unknown CLI: " + cliRaw,
                    valid = Catalog.Products.Select(p => p.Id).Concat(new[] { "codyte" }).ToArray()
                });
                return (err, true);
            }

            var cliArgs = GetJsonStringArray(argsElem, "args");
            var cwd = GetJsonString(argsElem, "cwd");
            var autoDaemon = GetJsonBool(argsElem, "autoDaemon", false);
            var timeoutMs = GetJsonInt(argsElem, "timeoutMs", DefaultTimeoutMs);
            if (timeoutMs <= 0) timeoutMs = DefaultTimeoutMs;
            var connectTimeoutMs = GetJsonInt(argsElem, "connectTimeoutMs", 0);
            var queueTimeoutMs = GetJsonInt(argsElem, "queueTimeoutMs", 0);
            var execTimeoutMs = GetJsonInt(argsElem, "execTimeoutMs", 0);

            var raw = await ExecuteSingleCliAsync(
                env, canonicalCli, product, cliArgs, cwd, autoDaemon,
                timeoutMs, connectTimeoutMs, queueTimeoutMs, execTimeoutMs).ConfigureAwait(false);
            var payload = BuildRunPayload(raw);
            var json = HubCommands.Serialize(payload);
            var bounded = CliOutputGuard.EnforceForCurrentHost(json, env.ScratchDir, "mcp-" + canonicalCli, "START_CLI_OUTPUT_LIMIT", env.GetEnv);
            return (bounded, !raw.Ok);
        }

        private static bool TryParseJsonElement(string raw, out JsonElement parsed)
        {
            parsed = default;
            var trimmed = (raw ?? string.Empty).Trim();
            if ((trimmed.StartsWith("{") && trimmed.EndsWith("}")) || (trimmed.StartsWith("[") && trimmed.EndsWith("]")))
            {
                try
                {
                    using (var d = JsonDocument.Parse(trimmed))
                    {
                        parsed = d.RootElement.Clone();
                        return true;
                    }
                }
                catch { }
            }
            return false;
        }

        private static object BuildRunPayload(RawCallResult r)
        {
            var hasJsonOutput = TryParseJsonElement(r.StdOut, out var parsedOutput);

            return new
            {
                ok = r.Ok,
                cli = r.Cli,
                transport = r.Transport,
                exitCode = r.ExitCode,
                durationMs = r.DurationMs,
                daemonPid = r.DaemonPid,
                requestId = r.RequestId,
                opStatus = r.OpStatus,
                timedOut = r.TimedOut ? (bool?)true : null,
                connectMs = r.ConnectMs,
                queueMs = r.QueueMs,
                execMs = r.ExecMs,
                workerMajor = r.WorkerMajor,
                portalPid = r.PortalPid,
                runtimeCompatible = r.RuntimeCompatible,
                fallbackReason = r.FallbackReason,
                code = r.ErrorCode,
                profilePath = r.ProfilePath,
                appliedProfile = r.AppliedProfile,
                effectiveTarget = r.EffectiveTarget,
                output = hasJsonOutput ? (object)parsedOutput : null,
                stdout = hasJsonOutput ? null : r.StdOut,
                stderr = string.IsNullOrEmpty(r.StdErr) ? null : r.StdErr
            };
        }

        private static object BuildEffectiveTarget(
            string cli,
            string cwd,
            string transport,
            string executable = null,
            string pipe = null,
            int? workerMajor = null,
            int? portalPid = null)
        {
            return new
            {
                cli,
                cwd,
                transport,
                executable,
                pipe,
                workerMajor,
                portalPid
            };
        }

        private static void RecordHubDispatched(string requestId, string cli, string pipeName, int? workerMajor)
        {
            if (string.IsNullOrWhiteSpace(requestId)) return;
            lock (HubRecordsLock)
            {
                PruneExpiredHubRequestsLocked();
                HubRequests[requestId] = new HubRequestRecord
                {
                    RequestId = requestId,
                    Cli = cli,
                    PipeName = pipeName,
                    OpStatus = "running",
                    DispatchedStamp = Stopwatch.GetTimestamp(),
                    WorkerMajor = workerMajor
                };
                HubRequestOrder.Enqueue(requestId);
                while (HubRequestOrder.Count > MaxTrackedHubRequests)
                {
                    var oldest = HubRequestOrder.Dequeue();
                    if (HubRequests.TryGetValue(oldest, out var oldRec) &&
                        (oldRec.OpStatus == "completed" || oldRec.OpStatus == "cancelled" || oldRec.OpStatus == "unknown"))
                    {
                        HubRequests.Remove(oldest);
                    }
                }
            }
        }

        private static void RemoveHubRequestIfUndispatched(string requestId)
        {
            if (string.IsNullOrWhiteSpace(requestId)) return;
            lock (HubRecordsLock)
            {
                HubRequests.Remove(requestId);
            }
        }

        private static void RecordHubCompleted(string requestId, CliDaemonResponse resp, long? execMsOverride = null, long? queueMsOverride = null)
        {
            if (string.IsNullOrWhiteSpace(requestId) || resp == null) return;
            ExtractDiagnostics(resp.Extra, out var extraMajor, out var portalPid, out _);
            lock (HubRecordsLock)
            {
                if (!HubRequests.TryGetValue(requestId, out var rec))
                {
                    rec = new HubRequestRecord { RequestId = requestId };
                    HubRequests[requestId] = rec;
                }
                rec.OpStatus = string.IsNullOrWhiteSpace(resp.OpStatus) ? "completed" : resp.OpStatus;
                rec.FinishedStamp = Stopwatch.GetTimestamp();
                rec.DaemonPid = resp.DaemonPid > 0 ? (int?)resp.DaemonPid : rec.DaemonPid;
                rec.QueueMs = queueMsOverride.HasValue && queueMsOverride.Value >= 0 ? queueMsOverride.Value : (resp.QueueMs >= 0 ? resp.QueueMs : rec.QueueMs);
                rec.ExecMs = execMsOverride.HasValue && execMsOverride.Value >= 0 ? execMsOverride.Value : (resp.ExecMs >= 0 ? resp.ExecMs : ElapsedStampMs(rec.DispatchedStamp));
                rec.Ok = resp.Ok && resp.ExitCode == 0;
                rec.ExitCode = resp.ExitCode;
                if (extraMajor.HasValue) rec.WorkerMajor = extraMajor;
                if (portalPid.HasValue) rec.PortalPid = portalPid;
                rec.Stdout = resp.Stdout ?? string.Empty;
                rec.Stderr = resp.Stderr ?? string.Empty;
            }
        }

        private static bool TryGetHubRequest(string requestId, out HubRequestRecord snapshot)
        {
            snapshot = null;
            if (string.IsNullOrWhiteSpace(requestId)) return false;
            lock (HubRecordsLock)
            {
                PruneExpiredHubRequestsLocked();
                if (!HubRequests.TryGetValue(requestId, out var rec))
                    return false;
                snapshot = new HubRequestRecord
                {
                    RequestId = rec.RequestId,
                    Cli = rec.Cli,
                    PipeName = rec.PipeName,
                    OpStatus = rec.OpStatus,
                    DispatchedStamp = rec.DispatchedStamp,
                    FinishedStamp = rec.FinishedStamp,
                    DaemonPid = rec.DaemonPid,
                    QueueMs = rec.QueueMs,
                    ExecMs = rec.ExecMs >= 0 ? rec.ExecMs : ElapsedStampMs(rec.DispatchedStamp),
                    Ok = rec.Ok,
                    ExitCode = rec.ExitCode,
                    WorkerMajor = rec.WorkerMajor,
                    PortalPid = rec.PortalPid,
                    Stdout = rec.Stdout,
                    Stderr = rec.Stderr
                };
                return true;
            }
        }

        private static void PruneExpiredHubRequestsLocked()
        {
            var retentionMs = CliDaemon.DefaultRequestRetentionSeconds * 1000L;
            if (HubRequests.Count == 0 || retentionMs <= 0) return;
            var expired = new List<string>();
            foreach (var kv in HubRequests)
            {
                var r = kv.Value;
                if (r != null && r.FinishedStamp > 0 && ElapsedStampMs(r.FinishedStamp) > retentionMs)
                    expired.Add(kv.Key);
            }
            foreach (var k in expired)
                HubRequests.Remove(k);
        }

        private static long ElapsedStampMs(long stamp)
        {
            if (stamp <= 0) return -1;
            var delta = Stopwatch.GetTimestamp() - stamp;
            return delta <= 0 ? 0 : (delta * 1000L) / Stopwatch.Frequency;
        }

        private static async Task<RawCallResult> ExecuteSingleCliAsync(
            HubEnvironment env,
            string canonicalCli,
            ProductSpec product,
            string[] cliArgs,
            string cwd,
            bool autoDaemon,
            int timeoutMs,
            int connectTimeoutMs = 0,
            int queueTimeoutMs = 0,
            int execTimeoutMs = 0)
        {
            var sw = Stopwatch.StartNew();
            var effectiveCwd = !string.IsNullOrWhiteSpace(cwd) && Directory.Exists(cwd)
                ? cwd
                : Directory.GetCurrentDirectory();

            var profileLoad = ProjectProfile.LoadFromDir(effectiveCwd);
            var appliedProfile = ProjectProfile.BuildAppliedProfileSummary(profileLoad);
            var profilePortalPid = profileLoad.Found ? profileLoad.Profile?.PortalPid : null;

            if (profileLoad.Found && profileLoad.Profile != null &&
                !ProjectProfile.IsCliAllowed(profileLoad.Profile, canonicalCli, out var cliBlockReason))
            {
                sw.Stop();
                return new RawCallResult
                {
                    Cli = canonicalCli,
                    Ok = false,
                    ExitCode = 3,
                    Transport = "policy",
                    DurationMs = sw.ElapsedMilliseconds,
                    ErrorCode = "PROFILE_CLI_NOT_ALLOWED",
                    ProfilePath = profileLoad.Path,
                    AppliedProfile = appliedProfile,
                    EffectiveTarget = BuildEffectiveTarget(canonicalCli, effectiveCwd, "policy", portalPid: profilePortalPid),
                    StdErr = cliBlockReason
                };
            }

            if (profileLoad.Found && profileLoad.Profile != null && profileLoad.Profile.ReadOnly &&
                ProjectProfile.IsMutatingInvocation(canonicalCli, cliArgs, out var blockReason))
            {
                sw.Stop();
                return new RawCallResult
                {
                    Cli = canonicalCli,
                    Ok = false,
                    ExitCode = 3,
                    Transport = "policy",
                    DurationMs = sw.ElapsedMilliseconds,
                    ErrorCode = "PROFILE_READ_ONLY_BLOCKED",
                    ProfilePath = profileLoad.Path,
                    AppliedProfile = appliedProfile,
                    EffectiveTarget = BuildEffectiveTarget(canonicalCli, effectiveCwd, "policy", portalPid: profilePortalPid),
                    StdErr = blockReason
                };
            }

            if (string.Equals(canonicalCli, "codyte", StringComparison.OrdinalIgnoreCase))
            {
                var cmdOut = await Program.RunAsync(env, cliArgs).ConfigureAwait(false);
                sw.Stop();
                var text = cmdOut.RawOutput ?? HubCommands.Serialize(cmdOut.Payload);
                return new RawCallResult
                {
                    Cli = "codyte",
                    Ok = cmdOut.ExitCode == 0,
                    ExitCode = cmdOut.ExitCode,
                    Transport = "in-process",
                    DurationMs = sw.ElapsedMilliseconds,
                    ProfilePath = profileLoad.Found ? profileLoad.Path : null,
                    AppliedProfile = appliedProfile,
                    EffectiveTarget = BuildEffectiveTarget("codyte", effectiveCwd, "in-process"),
                    StdOut = text ?? string.Empty
                };
            }

            var effectiveConnectMs = connectTimeoutMs > 0 ? connectTimeoutMs : Math.Min(timeoutMs, CliDaemon.DefaultConnectTimeoutMs);
            var effectiveExecMs = execTimeoutMs > 0 ? execTimeoutMs : timeoutMs;
            var effectiveQueueMs = queueTimeoutMs > 0 ? queueTimeoutMs : 0;

            int? detectedWorkerMajor = ResolveWorkerMajor(env, canonicalCli);
            if (!detectedWorkerMajor.HasValue &&
                string.Equals(canonicalCli, "tia", StringComparison.OrdinalIgnoreCase) &&
                profileLoad.Found && profileLoad.Profile?.WorkerMajor > 0)
            {
                detectedWorkerMajor = profileLoad.Profile.WorkerMajor;
            }
            var hostEnv = CliDaemon.CaptureHostEnv(canonicalCli, env.GetEnv);
            if (detectedWorkerMajor.HasValue && string.Equals(canonicalCli, "tia", StringComparison.OrdinalIgnoreCase) &&
                !hostEnv.ContainsKey("TIA_WORKER_MAJOR"))
            {
                hostEnv["TIA_WORKER_MAJOR"] = detectedWorkerMajor.Value.ToString(CultureInfo.InvariantCulture);
            }

            var pipeName = CliDaemon.ResolvePipeName(canonicalCli, env.GetEnv);
            var daemonReq = new CliDaemonRequest
            {
                Version = CliDaemon.ProtocolVersion,
                Op = "run",
                RequestId = Guid.NewGuid().ToString("N").Substring(0, 12),
                ConnectTimeoutMs = effectiveConnectMs,
                QueueTimeoutMs = effectiveQueueMs,
                ExecTimeoutMs = effectiveExecMs,
                Args = cliArgs ?? Array.Empty<string>(),
                Cwd = effectiveCwd,
                Env = hostEnv
            };

            RecordHubDispatched(daemonReq.RequestId, canonicalCli, pipeName, detectedWorkerMajor);
            Action<string, CliDaemonResponse> onLateCompletion = (rid, lateResp) =>
                RecordHubCompleted(rid, lateResp);

            var sendRes = CliDaemonClient.TrySendDetailed(
                pipeName, daemonReq, effectiveConnectMs, effectiveQueueMs, effectiveExecMs, onLateCompletion);
            if (sendRes.Status == CliDaemonSendStatus.Completed && sendRes.Response != null)
            {
                sw.Stop();
                RecordHubCompleted(sendRes.RequestId, sendRes.Response, sendRes.ExecMs, sendRes.QueueMs);
                return BuildDaemonRawResult(
                    canonicalCli, pipeName, effectiveCwd, sendRes, sw.ElapsedMilliseconds,
                    detectedWorkerMajor, profileLoad.Path, appliedProfile);
            }

            // CRITICAL: Once the daemon accepted/dispatched the request, NEVER auto-retry or fall back to standalone process.
            if (sendRes.Dispatched)
            {
                sw.Stop();
                return BuildDispatchedFailureResult(
                    canonicalCli, pipeName, effectiveCwd, sendRes, sw.ElapsedMilliseconds,
                    detectedWorkerMajor, profileLoad.Path, appliedProfile);
            }

            RemoveHubRequestIfUndispatched(daemonReq.RequestId);

            var launch = ResolveCliLaunch(env, product);
            if (launch == null)
            {
                sw.Stop();
                return new RawCallResult
                {
                    Cli = canonicalCli,
                    Ok = false,
                    ExitCode = 1,
                    Transport = "none",
                    DurationMs = sw.ElapsedMilliseconds,
                    WorkerMajor = detectedWorkerMajor,
                    ProfilePath = profileLoad.Found ? profileLoad.Path : null,
                    AppliedProfile = appliedProfile,
                    EffectiveTarget = BuildEffectiveTarget(canonicalCli, effectiveCwd, "none", workerMajor: detectedWorkerMajor, portalPid: profilePortalPid),
                    StdErr = product.Name + " is not installed. Run: codyte install " + product.Id + " --apply"
                };
            }

            string fallbackReason = null;
            bool? runtimeCompatible = detectedWorkerMajor.HasValue ? (bool?)true : null;

            if (autoDaemon && launch.IsDirectExe)
            {
                RecordHubDispatched(daemonReq.RequestId, canonicalCli, pipeName, detectedWorkerMajor);
                var startRes = CliDaemonClient.EnsureStartedAndSendDetailed(
                    pipeName,
                    launch.FileName,
                    "--daemon-serve",
                    daemonReq,
                    Math.Min(timeoutMs, CliDaemon.DefaultStartupTimeoutMs),
                    effectiveConnectMs,
                    effectiveQueueMs,
                    effectiveExecMs,
                    effectiveCwd,
                    hostEnv,
                    onLateCompletion);

                if (startRes.SendResult != null && startRes.SendResult.Status == CliDaemonSendStatus.Completed && startRes.SendResult.Response != null)
                {
                    sw.Stop();
                    RecordHubCompleted(startRes.SendResult.RequestId, startRes.SendResult.Response, startRes.SendResult.ExecMs, startRes.SendResult.QueueMs);
                    return BuildDaemonRawResult(
                        canonicalCli, pipeName, effectiveCwd, startRes.SendResult, sw.ElapsedMilliseconds,
                        detectedWorkerMajor, profileLoad.Path, appliedProfile);
                }

                if (startRes.SendResult != null && startRes.SendResult.Dispatched)
                {
                    sw.Stop();
                    return BuildDispatchedFailureResult(
                        canonicalCli, pipeName, effectiveCwd, startRes.SendResult, sw.ElapsedMilliseconds,
                        detectedWorkerMajor, profileLoad.Path, appliedProfile);
                }

                RemoveHubRequestIfUndispatched(daemonReq.RequestId);

                fallbackReason = startRes.FallbackReason;
                if (startRes.IncompatibleDaemonServe)
                    runtimeCompatible = false;
            }

            var fullArgs = launch.PrefixArgs.Concat(cliArgs ?? Array.Empty<string>()).ToArray();
            var procRes = await RunProcessAsync(env, launch.FileName, fullArgs, effectiveCwd, effectiveExecMs, hostEnv).ConfigureAwait(false);
            sw.Stop();

            return new RawCallResult
            {
                Cli = canonicalCli,
                Ok = procRes.ExitCode == 0,
                ExitCode = procRes.ExitCode,
                Transport = "process",
                DurationMs = sw.ElapsedMilliseconds,
                ExecMs = sw.ElapsedMilliseconds,
                WorkerMajor = detectedWorkerMajor,
                PortalPid = profilePortalPid,
                RuntimeCompatible = runtimeCompatible,
                FallbackReason = fallbackReason,
                ProfilePath = profileLoad.Found ? profileLoad.Path : null,
                AppliedProfile = appliedProfile,
                EffectiveTarget = BuildEffectiveTarget(canonicalCli, effectiveCwd, "process", executable: launch.FileName, workerMajor: detectedWorkerMajor, portalPid: profilePortalPid),
                StdOut = procRes.StdOut ?? string.Empty,
                StdErr = procRes.StdErr ?? string.Empty
            };
        }

        private static RawCallResult BuildDaemonRawResult(
            string canonicalCli,
            string pipeName,
            string effectiveCwd,
            CliDaemonSendResult sendRes,
            long totalMs,
            int? detectedWorkerMajor,
            string profilePath,
            object appliedProfile)
        {
            var resp = sendRes.Response;
            ExtractDiagnostics(resp.Extra, out var extraMajor, out var portalPid, out var extraCompat);
            var effectiveMajor = extraMajor ?? detectedWorkerMajor;
            return new RawCallResult
            {
                Cli = canonicalCli,
                Ok = resp.Ok && resp.ExitCode == 0,
                ExitCode = resp.ExitCode,
                Transport = "daemon",
                DurationMs = totalMs,
                DaemonPid = resp.DaemonPid > 0 ? (int?)resp.DaemonPid : null,
                RequestId = sendRes.RequestId,
                OpStatus = sendRes.OpStatus ?? resp.OpStatus ?? "completed",
                ConnectMs = sendRes.ConnectMs,
                QueueMs = sendRes.QueueMs >= 0 ? (long?)sendRes.QueueMs : null,
                ExecMs = sendRes.ExecMs >= 0 ? (long?)sendRes.ExecMs : null,
                WorkerMajor = effectiveMajor,
                PortalPid = portalPid,
                RuntimeCompatible = extraCompat,
                ProfilePath = profilePath,
                AppliedProfile = appliedProfile,
                EffectiveTarget = BuildEffectiveTarget(canonicalCli, effectiveCwd, "daemon", pipe: pipeName, workerMajor: effectiveMajor, portalPid: portalPid),
                StdOut = resp.Stdout ?? string.Empty,
                StdErr = resp.Stderr ?? string.Empty
            };
        }

        private static RawCallResult BuildDispatchedFailureResult(
            string canonicalCli,
            string pipeName,
            string effectiveCwd,
            CliDaemonSendResult sendRes,
            long totalMs,
            int? detectedWorkerMajor,
            string profilePath,
            object appliedProfile)
        {
            var timedOut = sendRes.Status == CliDaemonSendStatus.ExecTimeout;
            return new RawCallResult
            {
                Cli = canonicalCli,
                Ok = false,
                ExitCode = timedOut ? 124 : 1,
                Transport = "daemon",
                DurationMs = totalMs,
                RequestId = sendRes.RequestId,
                OpStatus = string.IsNullOrWhiteSpace(sendRes.OpStatus) ? (timedOut ? "running" : "unknown") : sendRes.OpStatus,
                TimedOut = timedOut,
                ConnectMs = sendRes.ConnectMs,
                ExecMs = sendRes.ExecMs,
                WorkerMajor = detectedWorkerMajor,
                ProfilePath = profilePath,
                AppliedProfile = appliedProfile,
                EffectiveTarget = BuildEffectiveTarget(canonicalCli, effectiveCwd, "daemon", pipe: pipeName, workerMajor: detectedWorkerMajor),
                StdOut = string.Empty,
                StdErr = sendRes.Error ?? (timedOut ? "Daemon execution deadline expired." : "Daemon transport error after dispatch.")
            };
        }

        private static void ExtractDiagnostics(
            IDictionary<string, object> extra,
            out int? workerMajor,
            out int? portalPid,
            out bool? runtimeCompatible)
        {
            workerMajor = null;
            portalPid = null;
            runtimeCompatible = null;
            if (extra == null) return;

            var wm = CliDaemonJson.GetInt(extra, "workerMajor", -1);
            if (wm > 0) workerMajor = wm;
            var pp = CliDaemonJson.GetInt(extra, "portalPid", -1);
            if (pp > 0) portalPid = pp;
            if (extra.ContainsKey("runtimeCompatible"))
                runtimeCompatible = CliDaemonJson.GetBool(extra, "runtimeCompatible", true);
        }

        internal static int? ResolveWorkerMajor(HubEnvironment env, string canonicalCli)
        {
            if (!string.Equals(canonicalCli, "tia", StringComparison.OrdinalIgnoreCase))
                return null;

            var envMajor = env?.GetEnv("TIA_WORKER_MAJOR");
            if (!string.IsNullOrWhiteSpace(envMajor) && int.TryParse(envMajor.Trim(), out var parsed) && parsed > 0)
                return parsed;

            if (env?.ProgramFilesRoots == null) return null;
            var foundMajors = new HashSet<int>();
            foreach (var root in env.ProgramFilesRoots)
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                var automationDir = Path.Combine(root, "Siemens", "Automation");
                if (!Directory.Exists(automationDir)) continue;
                try
                {
                    foreach (var d in Directory.GetDirectories(automationDir, "Portal V*"))
                    {
                        var leaf = Path.GetFileName(d);
                        if (leaf != null && leaf.StartsWith("Portal V", StringComparison.OrdinalIgnoreCase))
                        {
                            var numStr = leaf.Substring("Portal V".Length).Trim();
                            var digits = new string(numStr.TakeWhile(char.IsDigit).ToArray());
                            if (int.TryParse(digits, out var m) && m > 0)
                                foundMajors.Add(m);
                        }
                    }
                }
                catch { }
            }

            return foundMajors.Count == 1 ? (int?)foundMajors.First() : null;
        }

        // ------------------------------------------------------------------
        // Tool: cli_batch (per-CLI serialized, water-fill byte budget)
        // ------------------------------------------------------------------
        private static async Task<(string Text, bool IsError)> CallCliBatchAsync(HubEnvironment env, JsonElement argsElem)
        {
            if (argsElem.ValueKind != JsonValueKind.Object ||
                !argsElem.TryGetProperty("calls", out var callsProp) ||
                callsProp.ValueKind != JsonValueKind.Array)
            {
                return (HubCommands.Serialize(new { ok = false, error = "Missing required array parameter: calls" }), true);
            }

            var specs = new List<BatchCallSpec>();
            var invalidErrors = new Dictionary<int, RawCallResult>();
            var idx = 0;

            foreach (var item in callsProp.EnumerateArray())
            {
                var cliRaw = GetJsonString(item, "cli");
                var args = GetJsonStringArray(item, "args");
                var cwd = GetJsonString(item, "cwd");

                if (!TryResolveCliTarget(cliRaw, out var canonical, out var product))
                {
                    invalidErrors[idx] = new RawCallResult
                    {
                        Index = idx,
                        Cli = cliRaw ?? string.Empty,
                        Ok = false,
                        ExitCode = 2,
                        Transport = "validation",
                        DurationMs = 0,
                        StdErr = "Unknown CLI: " + (cliRaw ?? "(empty)")
                    };
                }
                else
                {
                    specs.Add(new BatchCallSpec
                    {
                        Index = idx,
                        CliRaw = cliRaw,
                        CanonicalCli = canonical,
                        Product = product,
                        Args = args,
                        Cwd = cwd
                    });
                }
                idx++;
            }

            var totalCalls = idx;
            if (totalCalls == 0)
            {
                return (HubCommands.Serialize(new { ok = true, count = 0, results = Array.Empty<object>() }), false);
            }

            var parallel = GetJsonBool(argsElem, "parallel", true);
            var explicitMax = GetJsonInt(argsElem, "maxBytes", 0);
            var maxBytes = explicitMax > 0
                ? explicitMax
                : CliOutputGuard.ResolveHostMaxBytes("START_CLI_OUTPUT_LIMIT", env.GetEnv);

            var rawResults = new RawCallResult[totalCalls];
            foreach (var kv in invalidErrors)
                rawResults[kv.Key] = kv.Value;

            if (parallel)
            {
                // Distinct CLIs execute in parallel; same-CLI calls run sequentially in order (COM/Openness safe).
                var groups = specs.GroupBy(s => s.CanonicalCli, StringComparer.OrdinalIgnoreCase).ToArray();
                var tasks = groups.Select(async grp =>
                {
                    foreach (var s in grp)
                    {
                        var r = await ExecuteSingleCliAsync(env, s.CanonicalCli, s.Product, s.Args, s.Cwd, false, DefaultTimeoutMs).ConfigureAwait(false);
                        r.Index = s.Index;
                        rawResults[s.Index] = r;
                    }
                });
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            else
            {
                foreach (var s in specs)
                {
                    var r = await ExecuteSingleCliAsync(env, s.CanonicalCli, s.Product, s.Args, s.Cwd, false, DefaultTimeoutMs).ConfigureAwait(false);
                    r.Index = s.Index;
                    rawResults[s.Index] = r;
                }
            }

            var serialized = AssembleBudgetedBatch(env, rawResults, maxBytes);
            var anyFailed = rawResults.Any(r => !r.Ok);
            return (serialized, anyFailed);
        }

        private static string AssembleBudgetedBatch(HubEnvironment env, RawCallResult[] results, int maxBytes)
        {
            var n = results.Length;
            var texts = new string[n];
            var needs = new int[n];

            for (var i = 0; i < n; i++)
            {
                var r = results[i];
                var combined = CombineStdOutErr(r);
                texts[i] = combined;
                needs[i] = CountJsonStringBytes(combined);
            }

            var wrapperOverhead = 110;
            var perItemOverhead = 360;
            var contentBudget = Math.Max(64 * n, maxBytes - wrapperOverhead - n * perItemOverhead);
            var allocs = Waterfill(needs, contentBudget);

            var views = new TruncatedItemView[n];
            for (var i = 0; i < n; i++)
            {
                views[i] = BuildTruncatedView(env, i, texts[i], allocs[i]);
            }

            var json = SerializeBatchPayload(results, views, maxBytes);

            // Guarantee final JSON fits maxBytes if spill paths or JSON escapes pushed over.
            for (var pass = 0; pass < 4 && Utf8NoBom.GetByteCount(json) > maxBytes; pass++)
            {
                var excess = Utf8NoBom.GetByteCount(json) - maxBytes + 32;
                var largestIdx = -1;
                var largestShown = 0;
                for (var i = 0; i < n; i++)
                {
                    var shownJsonBytes = CountJsonStringBytes(views[i].Text);
                    if (shownJsonBytes > largestShown && shownJsonBytes > 128)
                    {
                        largestShown = shownJsonBytes;
                        largestIdx = i;
                    }
                }
                if (largestIdx < 0) break;

                var nextBudget = Math.Max(96, allocs[largestIdx] - excess);
                if (nextBudget >= allocs[largestIdx]) break;
                allocs[largestIdx] = nextBudget;
                views[largestIdx] = BuildTruncatedView(env, largestIdx, texts[largestIdx], nextBudget, views[largestIdx].FullOutputPath);
                json = SerializeBatchPayload(results, views, maxBytes);
            }

            return json;
        }

        private static string SerializeBatchPayload(RawCallResult[] results, TruncatedItemView[] views, int maxBytes)
        {
            var items = new object[results.Length];
            for (var i = 0; i < results.Length; i++)
            {
                var r = results[i];
                var v = views[i];
                items[i] = new
                {
                    index = i,
                    cli = r.Cli,
                    ok = r.Ok,
                    exitCode = r.ExitCode,
                    transport = r.Transport,
                    code = r.ErrorCode,
                    profilePath = r.ProfilePath,
                    appliedProfile = r.AppliedProfile,
                    effectiveTarget = r.EffectiveTarget,
                    durationMs = r.DurationMs,
                    truncated = v.Truncated,
                    shownBytes = v.ShownBytes,
                    totalBytes = v.TotalBytes,
                    budgetNote = v.BudgetNote,
                    fullOutputPath = v.FullOutputPath,
                    output = v.Text
                };
            }

            var payload = new
            {
                ok = results.All(r => r.Ok),
                count = results.Length,
                maxBytes,
                results = items
            };
            return HubCommands.Serialize(payload);
        }

        private static TruncatedItemView BuildTruncatedView(HubEnvironment env, int index, string rawText, int jsonEscapedBudget, string existingSpillPath = null)
        {
            var totalRawBytes = Utf8NoBom.GetByteCount(rawText ?? string.Empty);
            var totalJsonBytes = CountJsonStringBytes(rawText ?? string.Empty);

            if (totalJsonBytes <= jsonEscapedBudget)
            {
                return new TruncatedItemView
                {
                    Text = rawText ?? string.Empty,
                    ShownBytes = totalRawBytes,
                    TotalBytes = totalRawBytes,
                    Truncated = false
                };
            }

            var spillPath = existingSpillPath ?? SpillToScratch(env.ScratchDir, "mcp-batch-" + index.ToString(CultureInfo.InvariantCulture), rawText ?? string.Empty);

            // Account for JSON escaping overhead (~1.08x) and marker length.
            var markerOverhead = Utf8NoBom.GetByteCount(spillPath) + 80;
            var rawBudget = Math.Max(48, (int)((jsonEscapedBudget - markerOverhead) * 0.92));

            var truncated = TruncateHeadTail(rawText ?? string.Empty, rawBudget, totalRawBytes, spillPath, out var shownBytes);
            return new TruncatedItemView
            {
                Text = truncated,
                ShownBytes = shownBytes,
                TotalBytes = totalRawBytes,
                Truncated = true,
                FullOutputPath = spillPath,
                BudgetNote = string.Format(CultureInfo.InvariantCulture, "[{0}/{1} B]", shownBytes, totalRawBytes)
            };
        }

        private static string TruncateHeadTail(string text, int rawBudget, int totalBytes, string spillPath, out int shownBytes)
        {
            var lines = text.Split('\n');
            if (lines.Length > 2)
            {
                var headLines = new List<string>();
                var tailLines = new List<string>();
                var tailCap = Math.Max(24, rawBudget / 3);
                var tailUsed = 0;

                for (var i = lines.Length - 1; i >= 0 && tailLines.Count < 8; i--)
                {
                    var lineBytes = Utf8NoBom.GetByteCount(lines[i]) + 1;
                    if (tailUsed + lineBytes > tailCap && tailLines.Count > 0)
                        break;
                    if (lineBytes > tailCap)
                        break;
                    tailLines.Insert(0, lines[i]);
                    tailUsed += lineBytes;
                }

                var headCap = Math.Max(24, rawBudget - tailUsed);
                var headUsed = 0;
                var headLimit = lines.Length - tailLines.Count;
                for (var i = 0; i < headLimit; i++)
                {
                    var lineBytes = Utf8NoBom.GetByteCount(lines[i]) + 1;
                    if (headUsed + lineBytes > headCap)
                        break;
                    headLines.Add(lines[i]);
                    headUsed += lineBytes;
                }

                if (headLines.Count > 0)
                {
                    var headStr = string.Join("\n", headLines);
                    var tailStr = string.Join("\n", tailLines);
                    shownBytes = Utf8NoBom.GetByteCount(headStr) + Utf8NoBom.GetByteCount(tailStr);
                    var marker = string.Format(CultureInfo.InvariantCulture, "\n...[{0}/{1} B | full: {2}]...\n", shownBytes, totalBytes, spillPath);
                    return string.IsNullOrEmpty(tailStr) ? headStr + marker : headStr + marker + tailStr;
                }
            }

            // Single-line or oversized first line: head + tail UTF-8 scalar slice.
            var headBudget = Math.Max(24, (rawBudget * 2) / 3);
            var tailBudget = Math.Max(16, rawBudget - headBudget);
            var head = SliceUtf8Prefix(text, headBudget);
            var tail = SliceUtf8Suffix(text, tailBudget);
            shownBytes = Utf8NoBom.GetByteCount(head) + Utf8NoBom.GetByteCount(tail);
            var singleMarker = string.Format(CultureInfo.InvariantCulture, "\n...[{0}/{1} B | full: {2}]...\n", shownBytes, totalBytes, spillPath);
            return head + singleMarker + tail;
        }

        internal static int[] Waterfill(int[] needs, int budget)
        {
            var n = needs.Length;
            var allocs = new int[n];
            if (n == 0 || budget <= 0) return allocs;

            var order = Enumerable.Range(0, n).OrderBy(i => needs[i]).ToArray();
            var left = budget;
            for (var k = 0; k < n; k++)
            {
                var idx = order[k];
                var fairShare = left / (n - k);
                var give = Math.Min(needs[idx], fairShare);
                allocs[idx] = give;
                left -= give;
            }
            return allocs;
        }

        // ------------------------------------------------------------------
        // Tool: cli_daemon
        // ------------------------------------------------------------------
        private static async Task<(string Text, bool IsError)> CallCliDaemonAsync(HubEnvironment env, JsonElement argsElem)
        {
            var cliRaw = GetJsonString(argsElem, "cli");
            var action = (GetJsonString(argsElem, "action") ?? string.Empty).Trim().ToLowerInvariant();

            if (string.IsNullOrWhiteSpace(cliRaw))
                return (HubCommands.Serialize(new { ok = false, error = "Missing required parameter: cli" }), true);

            var product = Catalog.FindProduct(cliRaw);
            if (product == null)
            {
                return (HubCommands.Serialize(new
                {
                    ok = false,
                    cli = cliRaw,
                    action,
                    error = "Unknown daemon CLI: " + cliRaw + " (valid: cad, tia, revit, solid, codesys, elipse, eplan, proj)."
                }), true);
            }

            var pipeName = CliDaemon.ResolvePipeName(product.Command, env.GetEnv);
            var hostEnv = CliDaemon.CaptureHostEnv(product.Command, env.GetEnv);
            var requestId = GetJsonString(argsElem, "requestId");
            var detectedMajor = ResolveWorkerMajor(env, product.Command);
            if (detectedMajor.HasValue && string.Equals(product.Command, "tia", StringComparison.OrdinalIgnoreCase) &&
                !hostEnv.ContainsKey("TIA_WORKER_MAJOR"))
            {
                hostEnv["TIA_WORKER_MAJOR"] = detectedMajor.Value.ToString(CultureInfo.InvariantCulture);
            }

            switch (action)
            {
                case "status":
                {
                    var reqId = string.IsNullOrWhiteSpace(requestId) ? null : requestId.Trim();
                    var req = new CliDaemonRequest
                    {
                        Version = CliDaemon.ProtocolVersion,
                        Op = "status",
                        RequestId = reqId,
                        Args = Array.Empty<string>(),
                        Cwd = Directory.GetCurrentDirectory(),
                        Env = hostEnv
                    };

                    var daemonRunning = CliDaemonClient.TrySend(pipeName, req, CliDaemon.DefaultConnectTimeoutMs, out var resp);
                    var retentionSec = CliDaemon.DefaultRequestRetentionSeconds;

                    if (reqId == null)
                    {
                        if (daemonRunning)
                        {
                            ExtractDiagnostics(resp.Extra, out var extraMajor, out var portalPid, out var extraCompat);
                            return (HubCommands.Serialize(new
                            {
                                ok = true,
                                cli = product.Command,
                                action = "status",
                                running = true,
                                pipe = pipeName,
                                daemonPid = resp.DaemonPid,
                                uptimeMs = resp.UptimeMs,
                                idleRemainingMs = resp.IdleRemainingMs,
                                requestsServed = resp.RequestsServed,
                                warm = resp.Warm,
                                retentionWindowSec = retentionSec,
                                requestId = (string)null,
                                opStatus = (string)null,
                                workerMajor = extraMajor ?? detectedMajor,
                                portalPid,
                                runtimeCompatible = extraCompat,
                                extra = resp.Extra
                            }), false);
                        }

                        return (HubCommands.Serialize(new
                        {
                            ok = true,
                            cli = product.Command,
                            action = "status",
                            running = false,
                            pipe = pipeName,
                            retentionWindowSec = retentionSec,
                            requestId = (string)null,
                            opStatus = (string)null,
                            workerMajor = detectedMajor
                        }), false);
                    }

                    // Request-specific lookup: combine daemon record + Hub tracked records (never return requestId:null or opStatus:null).
                    var daemonHasStatus = daemonRunning && resp != null &&
                        !string.IsNullOrWhiteSpace(resp.OpStatus) &&
                        !string.Equals(resp.OpStatus, "unknown", StringComparison.OrdinalIgnoreCase);

                    TryGetHubRequest(reqId, out var hubRec);

                    if (daemonHasStatus)
                    {
                        ExtractDiagnostics(resp.Extra, out var extraMajor, out var portalPid, out var extraCompat);
                        var resolvedQueueMs = resp.QueueMs >= 0 ? (long?)resp.QueueMs : (hubRec != null && hubRec.QueueMs >= 0 ? (long?)hubRec.QueueMs : null);
                        var resolvedExecMs = resp.ExecMs >= 0 ? (long?)resp.ExecMs : (hubRec != null && hubRec.ExecMs >= 0 ? (long?)hubRec.ExecMs : null);
                        bool? completedOk = null;
                        int? completedExitCode = null;
                        if (resp.Extra != null)
                        {
                            if (resp.Extra.ContainsKey("completedOk"))
                                completedOk = CliDaemonJson.GetBool(resp.Extra, "completedOk", true);
                            if (resp.Extra.ContainsKey("completedExitCode"))
                                completedExitCode = CliDaemonJson.GetInt(resp.Extra, "completedExitCode", 0);
                            var extraRet = CliDaemonJson.GetInt(resp.Extra, "retentionWindowSec", -1);
                            if (extraRet > 0) retentionSec = extraRet;
                        }
                        if (!completedOk.HasValue && hubRec != null) completedOk = hubRec.Ok;
                        if (!completedExitCode.HasValue && hubRec != null) completedExitCode = hubRec.ExitCode;

                        var termOut = !string.IsNullOrEmpty(resp.Stdout) ? resp.Stdout : (hubRec?.Stdout ?? string.Empty);
                        var termErr = !string.IsNullOrEmpty(resp.Stderr) ? resp.Stderr : (hubRec?.Stderr ?? string.Empty);
                        var hasJsonOut = TryParseJsonElement(termOut, out var parsedTerm);

                        var payloadJson = HubCommands.Serialize(new
                        {
                            ok = true,
                            cli = product.Command,
                            action = "status",
                            running = true,
                            pipe = pipeName,
                            daemonPid = resp.DaemonPid,
                            uptimeMs = resp.UptimeMs,
                            idleRemainingMs = resp.IdleRemainingMs,
                            requestsServed = resp.RequestsServed,
                            warm = resp.Warm,
                            retentionWindowSec = retentionSec,
                            requestId = reqId,
                            opStatus = resp.OpStatus,
                            completedOk,
                            completedExitCode,
                            queueMs = resolvedQueueMs,
                            execMs = resolvedExecMs,
                            workerMajor = extraMajor ?? hubRec?.WorkerMajor ?? detectedMajor,
                            portalPid = portalPid ?? hubRec?.PortalPid,
                            runtimeCompatible = extraCompat,
                            output = hasJsonOut ? (object)parsedTerm : null,
                            stdout = !hasJsonOut && !string.IsNullOrEmpty(termOut) ? termOut : null,
                            stderr = string.IsNullOrEmpty(termErr) ? null : termErr,
                            extra = resp.Extra
                        });
                        var bounded = CliOutputGuard.EnforceForCurrentHost(payloadJson, env.ScratchDir, "mcp-daemon-status", "START_CLI_OUTPUT_LIMIT", env.GetEnv);
                        return (bounded, false);
                    }

                    if (hubRec != null)
                    {
                        var hasJsonOut = TryParseJsonElement(hubRec.Stdout, out var parsedTerm);
                        var payloadJson = HubCommands.Serialize(new
                        {
                            ok = true,
                            cli = product.Command,
                            action = "status",
                            running = daemonRunning,
                            pipe = pipeName,
                            daemonPid = hubRec.DaemonPid ?? (daemonRunning ? (int?)resp.DaemonPid : null),
                            uptimeMs = daemonRunning ? (long?)resp.UptimeMs : null,
                            retentionWindowSec = retentionSec,
                            source = "hub-tracker",
                            requestId = reqId,
                            opStatus = hubRec.OpStatus ?? "running",
                            completedOk = hubRec.Ok,
                            completedExitCode = hubRec.ExitCode,
                            queueMs = hubRec.QueueMs >= 0 ? (long?)hubRec.QueueMs : null,
                            execMs = hubRec.ExecMs >= 0 ? (long?)hubRec.ExecMs : null,
                            workerMajor = hubRec.WorkerMajor ?? detectedMajor,
                            portalPid = hubRec.PortalPid,
                            output = hasJsonOut ? (object)parsedTerm : null,
                            stdout = !hasJsonOut && !string.IsNullOrEmpty(hubRec.Stdout) ? hubRec.Stdout : null,
                            stderr = string.IsNullOrEmpty(hubRec.Stderr) ? null : hubRec.Stderr
                        });
                        var bounded = CliOutputGuard.EnforceForCurrentHost(payloadJson, env.ScratchDir, "mcp-daemon-status", "START_CLI_OUTPUT_LIMIT", env.GetEnv);
                        return (bounded, false);
                    }

                    if (daemonRunning && resp?.Extra != null)
                    {
                        var extraRet = CliDaemonJson.GetInt(resp.Extra, "retentionWindowSec", -1);
                        if (extraRet > 0) retentionSec = extraRet;
                    }

                    var unknownJson = HubCommands.Serialize(new
                    {
                        ok = false,
                        code = "UNKNOWN_REQUEST",
                        cli = product.Command,
                        action = "status",
                        running = daemonRunning,
                        pipe = pipeName,
                        daemonPid = daemonRunning ? (int?)resp.DaemonPid : null,
                        retentionWindowSec = retentionSec,
                        requestId = reqId,
                        opStatus = "unknown",
                        workerMajor = detectedMajor,
                        error = "Unknown or expired requestId '" + reqId + "' (retentionWindowSec=" + retentionSec + ")."
                    });
                    return (unknownJson, true);
                }

                case "stop":
                {
                    var req = new CliDaemonRequest
                    {
                        Version = CliDaemon.ProtocolVersion,
                        Op = "stop",
                        Args = Array.Empty<string>(),
                        Cwd = Directory.GetCurrentDirectory(),
                        Env = hostEnv
                    };

                    if (CliDaemonClient.TrySend(pipeName, req, CliDaemon.DefaultConnectTimeoutMs, out var resp))
                    {
                        return (HubCommands.Serialize(new
                        {
                            ok = true,
                            cli = product.Command,
                            action = "stop",
                            stopped = resp.Ok,
                            pipe = pipeName,
                            daemonPid = resp.DaemonPid
                        }), false);
                    }

                    return (HubCommands.Serialize(new
                    {
                        ok = true,
                        cli = product.Command,
                        action = "stop",
                        stopped = false,
                        alreadyStopped = true,
                        pipe = pipeName
                    }), false);
                }

                case "start":
                {
                    var pingReq = new CliDaemonRequest
                    {
                        Version = CliDaemon.ProtocolVersion,
                        Op = "ping",
                        Args = Array.Empty<string>(),
                        Cwd = Directory.GetCurrentDirectory(),
                        Env = hostEnv
                    };

                    if (CliDaemonClient.TrySend(pipeName, pingReq, CliDaemon.DefaultConnectTimeoutMs, out var warmResp))
                    {
                        return (HubCommands.Serialize(new
                        {
                            ok = true,
                            cli = product.Command,
                            action = "start",
                            alreadyRunning = true,
                            pipe = pipeName,
                            daemonPid = warmResp.DaemonPid,
                            uptimeMs = warmResp.UptimeMs,
                            warm = warmResp.Warm
                        }), false);
                    }

                    var launch = ResolveCliLaunch(env, product);
                    if (launch == null)
                    {
                        return (HubCommands.Serialize(new
                        {
                            ok = false,
                            cli = product.Command,
                            action = "start",
                            pipe = pipeName,
                            error = product.Name + " is not installed. Run: codyte install " + product.Id + " --apply"
                        }), true);
                    }

                    var startResult = await StartDaemonAndPingAsync(launch, pipeName, pingReq, hostEnv, CliDaemon.DefaultStartupTimeoutMs).ConfigureAwait(false);
                    var startedResp = startResult?.SendResult?.Response;
                    if (startedResp != null)
                    {
                        ExtractDiagnostics(startedResp.Extra, out var extraMajor, out var portalPid, out var extraCompat);
                        return (HubCommands.Serialize(new
                        {
                            ok = true,
                            cli = product.Command,
                            action = "start",
                            started = true,
                            pipe = pipeName,
                            daemonPid = startedResp.DaemonPid,
                            uptimeMs = startedResp.UptimeMs,
                            warm = startedResp.Warm,
                            workerMajor = extraMajor ?? detectedMajor,
                            portalPid,
                            runtimeCompatible = extraCompat ?? true
                        }), false);
                    }

                    if (startResult != null && startResult.ExitedEarly)
                    {
                        return (HubCommands.Serialize(new
                        {
                            ok = false,
                            cli = product.Command,
                            action = "start",
                            pipe = pipeName,
                            workerMajor = detectedMajor,
                            runtimeCompatible = !startResult.IncompatibleDaemonServe,
                            incompatibleDaemonServe = startResult.IncompatibleDaemonServe,
                            earlyExitCode = startResult.EarlyExitCode,
                            fallbackReason = startResult.FallbackReason,
                            error = startResult.IncompatibleDaemonServe
                                ? "Daemon worker exited immediately with exit code " + startResult.EarlyExitCode + " (--daemon-serve incompatible or runtime mismatch)."
                                : "Daemon worker exited immediately before binding pipe."
                        }), true);
                    }

                    return (HubCommands.Serialize(new
                    {
                        ok = false,
                        cli = product.Command,
                        action = "start",
                        pipe = pipeName,
                        workerMajor = detectedMajor,
                        fallbackReason = startResult?.FallbackReason ?? "daemon-startup-timeout",
                        error = "Daemon did not respond to ping within " + CliDaemon.DefaultStartupTimeoutMs + " ms."
                    }), true);
                }

                default:
                    return (HubCommands.Serialize(new
                    {
                        ok = false,
                        cli = product.Command,
                        action,
                        error = "Invalid action: " + action + " (expected status, start, or stop)."
                    }), true);
            }
        }

        private static async Task<CliDaemonStartResult> StartDaemonAndPingAsync(
            CliLaunchSpec launch,
            string pipeName,
            CliDaemonRequest pingReq,
            IDictionary<string, string> spawnEnv,
            int startupTimeoutMs)
        {
            var exePath = ResolveExecutablePath(launch.FileName);
            if (string.IsNullOrWhiteSpace(exePath))
                return new CliDaemonStartResult { Started = false, FallbackReason = "worker-exe-not-found" };

            var argParts = new List<string>();
            if (launch.PrefixArgs != null)
            {
                foreach (var a in launch.PrefixArgs)
                    argParts.Add(QuoteCliArg(a));
            }
            argParts.Add("--daemon-serve");
            var argsLine = string.Join(" ", argParts);

            int pid;
            var hProc = CliDaemon.StartDetachedWithHandle(exePath, argsLine, out pid, launch.InstallDir, spawnEnv);
            if (pid <= 0)
            {
                CliDaemon.CloseProcessHandle(hProc);
                return new CliDaemonStartResult { Started = false, FallbackReason = "daemon-spawn-failed" };
            }

            try
            {
                var sw = Stopwatch.StartNew();
                var delay = 15;
                while (sw.ElapsedMilliseconds < startupTimeoutMs)
                {
                    var sent = CliDaemonClient.TrySendDetailed(pipeName, pingReq, CliDaemon.DefaultConnectTimeoutMs, 0, CliDaemon.DefaultConnectTimeoutMs);
                    if (sent.Status == CliDaemonSendStatus.Completed && sent.Response != null)
                        return new CliDaemonStartResult { Started = true, SpawnedPid = pid, SendResult = sent };

                    int earlyCode;
                    var exited = CliDaemon.TryGetProcessExitCode(hProc, out earlyCode);
                    if (!exited && hProc == IntPtr.Zero && !IsProcessAlive(pid))
                    {
                        exited = true;
                        earlyCode = 1;
                    }

                    if (exited)
                    {
                        var raceSent = CliDaemonClient.TrySendDetailed(pipeName, pingReq, CliDaemon.DefaultConnectTimeoutMs, 0, CliDaemon.DefaultConnectTimeoutMs);
                        if (raceSent.Status == CliDaemonSendStatus.Completed && raceSent.Response != null)
                            return new CliDaemonStartResult { Started = true, SpawnedPid = pid, SendResult = raceSent };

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

                    var rem = (int)(startupTimeoutMs - sw.ElapsedMilliseconds);
                    if (rem <= 0) break;
                    await Task.Delay(Math.Min(delay, rem)).ConfigureAwait(false);
                    if (delay < 100) delay = Math.Min(100, delay * 2);
                }

                var finalSent = CliDaemonClient.TrySendDetailed(pipeName, pingReq, CliDaemon.DefaultConnectTimeoutMs, 0, CliDaemon.DefaultConnectTimeoutMs);
                return new CliDaemonStartResult
                {
                    Started = finalSent.Status == CliDaemonSendStatus.Completed && finalSent.Response != null,
                    SpawnedPid = pid,
                    FallbackReason = finalSent.Status == CliDaemonSendStatus.Completed ? null : "daemon-startup-timeout",
                    SendResult = finalSent
                };
            }
            finally
            {
                CliDaemon.CloseProcessHandle(hProc);
            }
        }

        private static string ResolveExecutablePath(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return null;
            if (Path.IsPathRooted(fileName))
                return File.Exists(fileName) ? fileName : null;

            var candidateName = fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? fileName
                : fileName + ".exe";

            var sysDir = Environment.SystemDirectory;
            if (!string.IsNullOrWhiteSpace(sysDir))
            {
                var sysCandidate = Path.Combine(sysDir, candidateName);
                if (File.Exists(sysCandidate)) return sysCandidate;
            }

            var pathVar = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (var dir in pathVar.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                var full = Path.Combine(dir.Trim(), candidateName);
                if (File.Exists(full)) return full;
            }
            return null;
        }

        private static string QuoteCliArg(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return "\"\"";
            if (arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
            return "\"" + arg.Replace("\"", "\\\"") + "\"";
        }

        private static bool IsProcessAlive(int pid)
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

        // ------------------------------------------------------------------
        // Executable & Process Helpers
        // ------------------------------------------------------------------
        private static bool TryResolveCliTarget(string cliRaw, out string canonical, out ProductSpec product)
        {
            canonical = null;
            product = null;
            if (string.IsNullOrWhiteSpace(cliRaw)) return false;

            var trimmed = cliRaw.Trim().ToLowerInvariant();
            if (trimmed == "codyte" || trimmed == "hub")
            {
                canonical = "codyte";
                return true;
            }

            product = Catalog.FindProduct(trimmed);
            if (product == null) return false;

            canonical = product.Command;
            return true;
        }

        private static List<string> ResolveCandidateDirs(HubEnvironment env, ProductSpec p)
        {
            var candidateDirs = new List<string>();
            void AddDir(string d)
            {
                if (!string.IsNullOrWhiteSpace(d) && Directory.Exists(d) &&
                    !candidateDirs.Any(x => string.Equals(x, d, StringComparison.OrdinalIgnoreCase)))
                {
                    candidateDirs.Add(d);
                }
            }

            AddDir(env.ResolveProductInstallDir(p));
            if (!string.IsNullOrWhiteSpace(p.Slug))
                AddDir(Path.Combine(env.UserProfileDir, ".agents", "skills", p.Slug));
            AddDir(Path.Combine(env.InstallRoot, p.InstallFolder));
            return candidateDirs;
        }

        internal static CliLaunchSpec ResolveDirectExeLaunch(HubEnvironment env, ProductSpec p)
        {
            var candidateDirs = ResolveCandidateDirs(env, p);
            foreach (var dir in candidateDirs)
            {
                var exeCandidates = new List<string>
                {
                    Path.Combine(dir, "scripts", p.Command + ".exe"),
                    Path.Combine(dir, p.Command + ".exe"),
                    Path.Combine(dir, "runtime", p.Command + ".exe"),
                    Path.Combine(dir, "bin", p.Command + ".exe")
                };
                if (string.Equals(p.Id, "revit", StringComparison.OrdinalIgnoreCase))
                    exeCandidates.Insert(0, Path.Combine(dir, "scripts", "rvt.exe"));

                foreach (var exe in exeCandidates)
                {
                    if (File.Exists(exe))
                        return new CliLaunchSpec { FileName = exe, IsDirectExe = true, InstallDir = dir };
                }
            }

            var binExe = Path.Combine(env.LocalBinDir, p.Command + ".exe");
            if (File.Exists(binExe))
                return new CliLaunchSpec { FileName = binExe, IsDirectExe = true, InstallDir = env.LocalBinDir };

            return null;
        }

        internal static CliLaunchSpec ResolvePs1ShimLaunch(HubEnvironment env, ProductSpec p)
        {
            var candidateDirs = ResolveCandidateDirs(env, p);
            foreach (var dir in candidateDirs)
            {
                var ps1Candidates = new List<string>
                {
                    Path.Combine(dir, "scripts", p.Command + ".ps1"),
                    Path.Combine(dir, p.Command + ".ps1")
                };
                if (string.Equals(p.Id, "revit", StringComparison.OrdinalIgnoreCase))
                    ps1Candidates.Add(Path.Combine(dir, "scripts", "rvt.ps1"));

                foreach (var ps1 in ps1Candidates)
                {
                    if (File.Exists(ps1))
                    {
                        return new CliLaunchSpec
                        {
                            FileName = "pwsh",
                            PrefixArgs = new[] { "-NoProfile", "-File", ps1 },
                            IsDirectExe = false,
                            InstallDir = dir
                        };
                    }
                }
            }
            return null;
        }

        internal static CliLaunchSpec ResolveCliLaunch(HubEnvironment env, ProductSpec p)
        {
            var directExe = ResolveDirectExeLaunch(env, p);
            if (directExe != null)
                return directExe;

            var candidateDirs = ResolveCandidateDirs(env, p);

            // 2. Python entrypoints (e.g. proj.py).
            foreach (var dir in candidateDirs)
            {
                var pyCandidates = new[]
                {
                    Path.Combine(dir, p.Command + ".py"),
                    Path.Combine(dir, "scripts", p.Command + ".py")
                };
                foreach (var py in pyCandidates)
                {
                    if (File.Exists(py))
                    {
                        var bundledPy = Path.Combine(dir, "python", "python.exe");
                        var pyBin = File.Exists(bundledPy) ? bundledPy : "python";
                        return new CliLaunchSpec
                        {
                            FileName = pyBin,
                            PrefixArgs = new[] { py },
                            IsDirectExe = false,
                            InstallDir = dir
                        };
                    }
                }
            }

            // 3. PowerShell scripts (.ps1).
            var ps1Shim = ResolvePs1ShimLaunch(env, p);
            if (ps1Shim != null)
                return ps1Shim;

            // 4. Fallback .cmd shims.
            foreach (var dir in candidateDirs)
            {
                var cmdInDir = Path.Combine(dir, p.Command + ".cmd");
                if (File.Exists(cmdInDir))
                {
                    return new CliLaunchSpec
                    {
                        FileName = "cmd.exe",
                        PrefixArgs = new[] { "/c", cmdInDir },
                        IsDirectExe = false,
                        InstallDir = dir
                    };
                }
            }

            var binCmd = Path.Combine(env.LocalBinDir, p.Command + ".cmd");
            if (File.Exists(binCmd))
            {
                return new CliLaunchSpec
                {
                    FileName = "cmd.exe",
                    PrefixArgs = new[] { "/c", binCmd },
                    IsDirectExe = false,
                    InstallDir = env.LocalBinDir
                };
            }

            return null;
        }

        private static async Task<ProcessResult> RunProcessAsync(
            HubEnvironment env,
            string fileName,
            string[] args,
            string workingDir,
            int timeoutMs,
            IDictionary<string, string> envOverrides = null)
        {
            // Respect test-injected RunProcess mocks.
            if (env.RunProcess != null && env.RunProcess != HubEnvironment.DefaultRunProcess)
            {
                return await Task.Run(() => env.RunProcess(fileName, args, workingDir)).ConfigureAwait(false);
            }

            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.Environment["PYTHONUTF8"] = "1";
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            if (envOverrides != null)
            {
                foreach (var kv in envOverrides)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
                        psi.Environment[kv.Key] = kv.Value;
                }
            }
            if (!string.IsNullOrWhiteSpace(workingDir) && Directory.Exists(workingDir))
                psi.WorkingDirectory = workingDir;

            if (args != null)
            {
                foreach (var a in args)
                    psi.ArgumentList.Add(a ?? string.Empty);
            }

            try
            {
                using (var p = Process.Start(psi))
                {
                    if (p == null)
                        return new ProcessResult { ExitCode = 1, StdErr = "Failed to start process: " + fileName };

                    var outTask = p.StandardOutput.ReadToEndAsync();
                    var errTask = p.StandardError.ReadToEndAsync();

                    using (var cts = new CancellationTokenSource(timeoutMs))
                    {
                        try
                        {
                            await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            try { p.Kill(entireProcessTree: true); } catch { }
                            var partialOut = await SafeReadCompletedAsync(outTask).ConfigureAwait(false);
                            var partialErr = await SafeReadCompletedAsync(errTask).ConfigureAwait(false);
                            var timeoutMsg = "Process timed out after " + timeoutMs + " ms.";
                            return new ProcessResult
                            {
                                ExitCode = 124,
                                StdOut = partialOut,
                                StdErr = string.IsNullOrEmpty(partialErr) ? timeoutMsg : partialErr + "\n" + timeoutMsg
                            };
                        }
                    }

                    await Task.WhenAll(outTask, errTask).ConfigureAwait(false);
                    return new ProcessResult
                    {
                        ExitCode = p.ExitCode,
                        StdOut = outTask.Result ?? string.Empty,
                        StdErr = errTask.Result ?? string.Empty
                    };
                }
            }
            catch (Exception ex)
            {
                return new ProcessResult { ExitCode = 1, StdErr = ex.Message };
            }
        }

        private static async Task<string> SafeReadCompletedAsync(Task<string> task)
        {
            try
            {
                var finished = await Task.WhenAny(task, Task.Delay(500)).ConfigureAwait(false);
                return finished == task ? (task.Result ?? string.Empty) : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        // ------------------------------------------------------------------
        // Text, Byte-Budget & JSON Helpers
        // ------------------------------------------------------------------
        private static string CombineStdOutErr(RawCallResult r)
        {
            if (string.IsNullOrEmpty(r.StdErr)) return r.StdOut ?? string.Empty;
            if (string.IsNullOrEmpty(r.StdOut)) return r.StdErr;
            return r.StdOut + "\n[stderr]\n" + r.StdErr;
        }

        private static string SpillToScratch(string scratchDir, string prefix, string content)
        {
            var dir = string.IsNullOrWhiteSpace(scratchDir)
                ? Path.GetFullPath(Path.Combine("workspace", "scratch"))
                : Path.GetFullPath(scratchDir);
            Directory.CreateDirectory(dir);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            var candidate = Path.Combine(dir, prefix + "-" + stamp + ".txt");
            if (File.Exists(candidate))
            {
                candidate = Path.Combine(dir, prefix + "-" + stamp + "-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".txt");
            }
            File.WriteAllText(candidate, content, Utf8NoBom);
            return candidate;
        }

        private static int CountJsonStringBytes(string value)
        {
            if (string.IsNullOrEmpty(value)) return 0;
            var json = JsonSerializer.Serialize(value);
            return Math.Max(0, Utf8NoBom.GetByteCount(json) - 2);
        }

        private static string SliceUtf8Prefix(string text, int maxUtf8Bytes)
        {
            if (string.IsNullOrEmpty(text) || maxUtf8Bytes <= 0) return string.Empty;
            var bytes = 0;
            var i = 0;
            while (i < text.Length)
            {
                var step = char.IsSurrogatePair(text, i) ? 2 : 1;
                var b = Utf8NoBom.GetByteCount(text, i, step);
                if (bytes + b > maxUtf8Bytes) break;
                bytes += b;
                i += step;
            }
            return text.Substring(0, i);
        }

        private static string SliceUtf8Suffix(string text, int maxUtf8Bytes)
        {
            if (string.IsNullOrEmpty(text) || maxUtf8Bytes <= 0) return string.Empty;
            var bytes = 0;
            var i = text.Length;
            while (i > 0)
            {
                var step = (i >= 2 && char.IsSurrogatePair(text, i - 2)) ? 2 : 1;
                var start = i - step;
                var b = Utf8NoBom.GetByteCount(text, start, step);
                if (bytes + b > maxUtf8Bytes) break;
                bytes += b;
                i = start;
            }
            return text.Substring(i);
        }

        private static string GetJsonString(JsonElement obj, string prop)
        {
            if (obj.ValueKind != JsonValueKind.Object) return null;
            if (!obj.TryGetProperty(prop, out var val)) return null;
            return val.ValueKind == JsonValueKind.String ? val.GetString() : null;
        }

        private static bool GetJsonBool(JsonElement obj, string prop, bool defaultVal)
        {
            if (obj.ValueKind != JsonValueKind.Object) return defaultVal;
            if (!obj.TryGetProperty(prop, out var val)) return defaultVal;
            if (val.ValueKind == JsonValueKind.True) return true;
            if (val.ValueKind == JsonValueKind.False) return false;
            return defaultVal;
        }

        private static int GetJsonInt(JsonElement obj, string prop, int defaultVal)
        {
            if (obj.ValueKind != JsonValueKind.Object) return defaultVal;
            if (!obj.TryGetProperty(prop, out var val)) return defaultVal;
            if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out var num)) return num;
            return defaultVal;
        }

        private static string[] GetJsonStringArray(JsonElement obj, string prop)
        {
            if (obj.ValueKind != JsonValueKind.Object) return Array.Empty<string>();
            if (!obj.TryGetProperty(prop, out var val) || val.ValueKind != JsonValueKind.Array)
                return Array.Empty<string>();

            var list = new List<string>();
            foreach (var item in val.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                    list.Add(item.GetString() ?? string.Empty);
                else if (item.ValueKind != JsonValueKind.Null && item.ValueKind != JsonValueKind.Undefined)
                    list.Add(item.ToString());
            }
            return list.ToArray();
        }

        private static string SerializeRpcResult(JsonElement? id, object result)
        {
            return HubCommands.Serialize(new
            {
                jsonrpc = "2.0",
                id,
                result
            });
        }

        private static string SerializeToolResult(JsonElement? id, string text, bool isError)
        {
            return SerializeRpcResult(id, new
            {
                content = new object[]
                {
                    new { type = "text", text = text ?? string.Empty }
                },
                isError
            });
        }

        private static string SerializeRpcError(JsonElement? id, int code, string message)
        {
            return HubCommands.Serialize(new
            {
                jsonrpc = "2.0",
                id,
                error = new { code, message }
            });
        }
    }
}
