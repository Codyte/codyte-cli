// ====================== BEGIN NAV INDEX ======================
// NAV INDEX — auto-generated symbol map (refresh via the navindex skill: https://github.com/Codyte/navindex)
//   L34     2.1K  class McpTransport
//   L77      12K  .ExecuteSingleCliAsync
//   L323    1.3K  .BuildRunPayload
//   L355    383B  .BuildEffectiveTarget
//   L367    1.7K  .BuildDaemonRawResult
//   L404    1.4K  .BuildDispatchedFailureResult
//   L436    1.6K  .ResolveWorkerMajor
//   L472    116B  .ResolveExecutablePath
//   L473     86B  .QuoteCliArg
//   L474     87B  .IsProcessAlive
//   L475    151B  .ResolveDirectExeLaunch
//   L476    147B  .ResolvePs1ShimLaunch
//   L477    140B  .ResolveCliLaunch
//   L479    3.6K  .RunProcessAsync
//   L568    423B  .SafeReadCompletedAsync
// ======================= END NAV INDEX =======================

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

namespace Start.Cli.Mcp
{
    internal static class McpTransport
    {
        public const int DefaultTimeoutMs = 30000;

        private static readonly HashSet<string> ShimOnlyVerbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "init", "--init",
            "update", "--update",
            "uninstall", "--uninstall",
            "daemon", "--daemon-serve",
            "retrieve-project", "--script-ps1"
        };

        internal static bool IsShimOnlyVerb(string[] cliArgs)
        {
            if (cliArgs == null || cliArgs.Length == 0) return false;
            for (var i = 0; i < cliArgs.Length; i++)
            {
                var arg = cliArgs[i];
                if (string.IsNullOrWhiteSpace(arg)) continue;
                return ShimOnlyVerbs.Contains(arg.Trim());
            }
            return false;
        }

        public static async Task<(string Text, bool IsError)> CallCliRunAsync(HubEnvironment env, JsonElement argsElem)
        {
            var cliRaw = McpCatalog.GetJsonString(argsElem, "cli");
            if (string.IsNullOrWhiteSpace(cliRaw))
            {
                var err = HubCommands.Serialize(new { ok = false, error = "Missing required parameter: cli" });
                return (err, true);
            }

            if (!McpCatalog.TryResolveCliTarget(cliRaw, out var canonicalCli, out var product))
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

            var cliArgs = McpCatalog.GetJsonStringArray(argsElem, "args");
            var cwd = McpCatalog.GetJsonString(argsElem, "cwd");
            var autoDaemon = McpCatalog.GetJsonBool(argsElem, "autoDaemon", false);
            var timeoutMs = McpCatalog.GetJsonInt(argsElem, "timeoutMs", DefaultTimeoutMs);
            if (timeoutMs <= 0) timeoutMs = DefaultTimeoutMs;
            var connectTimeoutMs = McpCatalog.GetJsonInt(argsElem, "connectTimeoutMs", 0);
            var queueTimeoutMs = McpCatalog.GetJsonInt(argsElem, "queueTimeoutMs", 0);
            var execTimeoutMs = McpCatalog.GetJsonInt(argsElem, "execTimeoutMs", 0);

            var raw = await ExecuteSingleCliAsync(
                env, canonicalCli, product, cliArgs, cwd, autoDaemon,
                timeoutMs, connectTimeoutMs, queueTimeoutMs, execTimeoutMs).ConfigureAwait(false);
            var payload = BuildRunPayload(raw);
            var json = HubCommands.Serialize(payload);
            var bounded = McpCatalog.EnforceMcpOutputGuard(env, json, "mcp-" + canonicalCli);
            return (bounded, !raw.Ok);
        }

        public static async Task<RawCallResult> ExecuteSingleCliAsync(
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

            var autoInject = McpTargetAutoInject.Resolve(canonicalCli, cliArgs, effectiveCwd, profileLoad);
            var effectiveArgs = autoInject.Args;
            appliedProfile = autoInject.AppliedProfile;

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
            var bypassDaemon = IsShimOnlyVerb(effectiveArgs);

            if (!bypassDaemon)
            {
                var daemonReq = new CliDaemonRequest
                {
                    Version = CliDaemon.ProtocolVersion,
                    Op = "run",
                    RequestId = Guid.NewGuid().ToString("N").Substring(0, 12),
                    ConnectTimeoutMs = effectiveConnectMs,
                    QueueTimeoutMs = effectiveQueueMs,
                    ExecTimeoutMs = effectiveExecMs,
                    Args = effectiveArgs,
                    Cwd = effectiveCwd,
                    Env = hostEnv
                };

                McpDaemonPool.RecordHubDispatched(daemonReq.RequestId, canonicalCli, pipeName, detectedWorkerMajor);
                Action<string, CliDaemonResponse> onLateCompletion = (rid, lateResp) =>
                    McpDaemonPool.RecordHubCompleted(rid, lateResp);

                var sendRes = CliDaemonClient.TrySendDetailed(
                    pipeName, daemonReq, effectiveConnectMs, effectiveQueueMs, effectiveExecMs, onLateCompletion);
                if (sendRes.Status == CliDaemonSendStatus.Completed && sendRes.Response != null)
                {
                    sw.Stop();
                    McpDaemonPool.RecordHubCompleted(sendRes.RequestId, sendRes.Response, sendRes.ExecMs, sendRes.QueueMs);
                    var daemonRaw = BuildDaemonRawResult(
                        canonicalCli, pipeName, effectiveCwd, sendRes, sw.ElapsedMilliseconds,
                        detectedWorkerMajor, profileLoad.Path, appliedProfile);
                    HubTelemetry.AppendFromCall(env, canonicalCli, effectiveArgs, daemonRaw.Transport,
                        daemonRaw.ConnectMs, daemonRaw.QueueMs, daemonRaw.ExecMs, daemonRaw.DurationMs,
                        daemonRaw.Ok, daemonRaw.ExitCode, daemonRaw.TimedOut, daemonRaw.ErrorCode);
                    return daemonRaw;
                }

                // CRITICAL: Once the daemon accepted/dispatched the request, NEVER auto-retry or fall back to standalone process.
                if (sendRes.Dispatched)
                {
                    sw.Stop();
                    var dispFail = BuildDispatchedFailureResult(
                        canonicalCli, pipeName, effectiveCwd, sendRes, sw.ElapsedMilliseconds,
                        detectedWorkerMajor, profileLoad.Path, appliedProfile);
                    HubTelemetry.AppendFromCall(env, canonicalCli, effectiveArgs, dispFail.Transport,
                        dispFail.ConnectMs, dispFail.QueueMs, dispFail.ExecMs, dispFail.DurationMs,
                        dispFail.Ok, dispFail.ExitCode, dispFail.TimedOut, dispFail.ErrorCode);
                    return dispFail;
                }

                McpDaemonPool.RemoveHubRequestIfUndispatched(daemonReq.RequestId);

                var launchForAuto = ResolveCliLaunch(env, product);
                if (launchForAuto == null)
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

                if (autoDaemon && launchForAuto.IsDirectExe)
                {
                    McpDaemonPool.RecordHubDispatched(daemonReq.RequestId, canonicalCli, pipeName, detectedWorkerMajor);
                    var startRes = CliDaemonClient.EnsureStartedAndSendDetailed(
                        pipeName,
                        launchForAuto.FileName,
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
                        McpDaemonPool.RecordHubCompleted(startRes.SendResult.RequestId, startRes.SendResult.Response, startRes.SendResult.ExecMs, startRes.SendResult.QueueMs);
                        var startedRaw = BuildDaemonRawResult(
                            canonicalCli, pipeName, effectiveCwd, startRes.SendResult, sw.ElapsedMilliseconds,
                            detectedWorkerMajor, profileLoad.Path, appliedProfile);
                        HubTelemetry.AppendFromCall(env, canonicalCli, effectiveArgs, startedRaw.Transport,
                            startedRaw.ConnectMs, startedRaw.QueueMs, startedRaw.ExecMs, startedRaw.DurationMs,
                            startedRaw.Ok, startedRaw.ExitCode, startedRaw.TimedOut, startedRaw.ErrorCode);
                        return startedRaw;
                    }

                    if (startRes.SendResult != null && startRes.SendResult.Dispatched)
                    {
                        sw.Stop();
                        var startDispFail = BuildDispatchedFailureResult(
                            canonicalCli, pipeName, effectiveCwd, startRes.SendResult, sw.ElapsedMilliseconds,
                            detectedWorkerMajor, profileLoad.Path, appliedProfile);
                        HubTelemetry.AppendFromCall(env, canonicalCli, effectiveArgs, startDispFail.Transport,
                            startDispFail.ConnectMs, startDispFail.QueueMs, startDispFail.ExecMs, startDispFail.DurationMs,
                            startDispFail.Ok, startDispFail.ExitCode, startDispFail.TimedOut, startDispFail.ErrorCode);
                        return startDispFail;
                    }

                    McpDaemonPool.RemoveHubRequestIfUndispatched(daemonReq.RequestId);

                    fallbackReason = startRes.FallbackReason;
                    if (startRes.IncompatibleDaemonServe)
                        runtimeCompatible = false;
                }

                return await ExecuteProcessFallbackAsync(
                    env, canonicalCli, launchForAuto, effectiveArgs, effectiveCwd, effectiveExecMs,
                    hostEnv, sw, detectedWorkerMajor, profilePortalPid, runtimeCompatible, fallbackReason,
                    profileLoad, appliedProfile).ConfigureAwait(false);
            }

            var shimLaunch = McpLauncher.ResolveShimOnlyLaunch(env, product);
            if (shimLaunch == null)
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

            return await ExecuteProcessFallbackAsync(
                env, canonicalCli, shimLaunch, effectiveArgs, effectiveCwd, effectiveExecMs,
                hostEnv, sw, detectedWorkerMajor, profilePortalPid,
                detectedWorkerMajor.HasValue ? (bool?)true : null, "shim-only-verb",
                profileLoad, appliedProfile).ConfigureAwait(false);
        }

        private static async Task<RawCallResult> ExecuteProcessFallbackAsync(
            HubEnvironment env,
            string canonicalCli,
            McpServer.CliLaunchSpec launch,
            string[] effectiveArgs,
            string effectiveCwd,
            int effectiveExecMs,
            IDictionary<string, string> hostEnv,
            Stopwatch sw,
            int? detectedWorkerMajor,
            int? profilePortalPid,
            bool? runtimeCompatible,
            string fallbackReason,
            ProfileLoadResult profileLoad,
            object appliedProfile)
        {
            var fullArgs = launch.PrefixArgs.Concat(effectiveArgs).ToArray();
            var procRes = await RunProcessAsync(env, launch.FileName, fullArgs, effectiveCwd, effectiveExecMs, hostEnv).ConfigureAwait(false);
            sw.Stop();

            var procRaw = new RawCallResult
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
            HubTelemetry.AppendFromCall(env, canonicalCli, effectiveArgs, procRaw.Transport,
                procRaw.ConnectMs, procRaw.QueueMs, procRaw.ExecMs, procRaw.DurationMs,
                procRaw.Ok, procRaw.ExitCode, procRaw.TimedOut, procRaw.ErrorCode);
            return procRaw;
        }

        private static object BuildRunPayload(RawCallResult r)
        {
            var hasJsonOutput = McpCatalog.TryParseJsonElement(r.StdOut, out var parsedOutput);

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
            return new { cli, cwd, transport, executable, pipe, workerMajor, portalPid };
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
            McpDaemonPool.ExtractDiagnostics(resp.Extra, out var extraMajor, out var portalPid, out var extraCompat);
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

        public static int? ResolveWorkerMajor(HubEnvironment env, string canonicalCli)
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

        public static string ResolveExecutablePath(string fileName) => McpLauncher.ResolveExecutablePath(fileName);
        public static string QuoteCliArg(string arg) => McpLauncher.QuoteCliArg(arg);
        public static bool IsProcessAlive(int pid) => McpLauncher.IsProcessAlive(pid);
        public static McpServer.CliLaunchSpec ResolveDirectExeLaunch(HubEnvironment env, ProductSpec p) => McpLauncher.ResolveDirectExeLaunch(env, p);
        public static McpServer.CliLaunchSpec ResolvePs1ShimLaunch(HubEnvironment env, ProductSpec p) => McpLauncher.ResolvePs1ShimLaunch(env, p);
        public static McpServer.CliLaunchSpec ResolveCliLaunch(HubEnvironment env, ProductSpec p) => McpLauncher.ResolveCliLaunch(env, p);

        public static async Task<ProcessResult> RunProcessAsync(
            HubEnvironment env,
            string fileName,
            string[] args,
            string workingDir,
            int timeoutMs,
            IDictionary<string, string> envOverrides = null)
        {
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
    }
}
