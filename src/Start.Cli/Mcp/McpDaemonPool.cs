// ====================== BEGIN NAV INDEX ======================
// NAV INDEX — auto-generated symbol map (refresh via the navindex skill: https://github.com/Codyte/navindex)
//   L32     406B  class McpDaemonPool
//   L39     729B  .ExtractDiagnostics
//   L58     1.2K  .RecordHubDispatched
//   L86     268B  .RemoveHubRequestIfUndispatched
//   L95     1.5K  .RecordHubCompleted
//   L120    1.2K  .TryGetHubRequest
//   L151    603B  .PruneExpiredHubRequestsLocked
//   L166    1.8K  .ElapsedStampMs
//   L205    131B  case "status"
//   L207     96B  case "stop"
//   L209    523B  case "start"
//   L222    8.3K  .static
//   L397    5.2K  .static
//   L531    4.1K  .StartDaemonAndPingAsync
// ======================= END NAV INDEX =======================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Start.Cli.Kit;

namespace Start.Cli.Mcp
{
    internal static class McpDaemonPool
    {
        private const int MaxTrackedHubRequests = 256;
        private static readonly object HubRecordsLock = new object();
        private static readonly Dictionary<string, HubRequestRecord> HubRequests = new Dictionary<string, HubRequestRecord>(StringComparer.Ordinal);
        private static readonly Queue<string> HubRequestOrder = new Queue<string>();

        public static void ExtractDiagnostics(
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

        public static void RecordHubDispatched(string requestId, string cli, string pipeName, int? workerMajor)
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

        public static void RemoveHubRequestIfUndispatched(string requestId)
        {
            if (string.IsNullOrWhiteSpace(requestId)) return;
            lock (HubRecordsLock)
            {
                HubRequests.Remove(requestId);
            }
        }

        public static void RecordHubCompleted(string requestId, CliDaemonResponse resp, long? execMsOverride = null, long? queueMsOverride = null)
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

        public static bool TryGetHubRequest(string requestId, out HubRequestRecord snapshot)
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

        public static async Task<(string Text, bool IsError)> CallCliDaemonAsync(HubEnvironment env, System.Text.Json.JsonElement argsElem)
        {
            var cliRaw = McpCatalog.GetJsonString(argsElem, "cli");
            var action = (McpCatalog.GetJsonString(argsElem, "action") ?? string.Empty).Trim().ToLowerInvariant();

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
                    error = "Unknown daemon CLI: " + cliRaw + " (valid: " + McpCatalog.SupportedDaemonCliIds() + ")."
                }), true);
            }

            var pipeName = CliDaemon.ResolvePipeName(product.Command, env.GetEnv);
            var hostEnv = CliDaemon.CaptureHostEnv(product.Command, env.GetEnv);
            var requestId = McpCatalog.GetJsonString(argsElem, "requestId");
            var detectedMajor = McpTransport.ResolveWorkerMajor(env, product.Command);
            if (detectedMajor.HasValue && string.Equals(product.Command, "tia", StringComparison.OrdinalIgnoreCase) &&
                !hostEnv.ContainsKey("TIA_WORKER_MAJOR"))
            {
                hostEnv["TIA_WORKER_MAJOR"] = detectedMajor.Value.ToString(CultureInfo.InvariantCulture);
            }

            switch (action)
            {
                case "status":
                    return HandleStatus(env, product, pipeName, hostEnv, requestId, detectedMajor);
                case "stop":
                    return HandleStop(product, pipeName, hostEnv);
                case "start":
                    return await HandleStartAsync(env, product, pipeName, hostEnv, detectedMajor).ConfigureAwait(false);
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

        private static (string Text, bool IsError) HandleStatus(
            HubEnvironment env,
            ProductSpec product,
            string pipeName,
            IDictionary<string, string> hostEnv,
            string requestId,
            int? detectedMajor)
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
                var hasJsonOut = McpCatalog.TryParseJsonElement(termOut, out var parsedTerm);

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
                return (CliOutputGuard.EnforceForCurrentHost(payloadJson, env.ScratchDir, "mcp-daemon-status", "START_CLI_OUTPUT_LIMIT", env.GetEnv), false);
            }

            if (hubRec != null)
            {
                var hasJsonOut = McpCatalog.TryParseJsonElement(hubRec.Stdout, out var parsedTerm);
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
                return (CliOutputGuard.EnforceForCurrentHost(payloadJson, env.ScratchDir, "mcp-daemon-status", "START_CLI_OUTPUT_LIMIT", env.GetEnv), false);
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

        private static (string Text, bool IsError) HandleStop(
            ProductSpec product,
            string pipeName,
            IDictionary<string, string> hostEnv)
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

        private static async Task<(string Text, bool IsError)> HandleStartAsync(
            HubEnvironment env,
            ProductSpec product,
            string pipeName,
            IDictionary<string, string> hostEnv,
            int? detectedMajor)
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

            var launch = McpTransport.ResolveCliLaunch(env, product);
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

        private static async Task<CliDaemonStartResult> StartDaemonAndPingAsync(
            McpServer.CliLaunchSpec launch,
            string pipeName,
            CliDaemonRequest pingReq,
            IDictionary<string, string> spawnEnv,
            int startupTimeoutMs)
        {
            var exePath = McpTransport.ResolveExecutablePath(launch.FileName);
            if (string.IsNullOrWhiteSpace(exePath))
                return new CliDaemonStartResult { Started = false, FallbackReason = "worker-exe-not-found" };

            var argParts = new List<string>();
            if (launch.PrefixArgs != null)
            {
                foreach (var a in launch.PrefixArgs)
                    argParts.Add(McpTransport.QuoteCliArg(a));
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
                    if (!exited && hProc == IntPtr.Zero && !McpTransport.IsProcessAlive(pid))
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
    }
}
