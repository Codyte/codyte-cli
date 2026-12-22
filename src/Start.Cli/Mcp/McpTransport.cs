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
            var bounded = CliOutputGuard.EnforceForCurrentHost(json, env.ScratchDir, "mcp-" + canonicalCli, "START_CLI_OUTPUT_LIMIT", env.GetEnv);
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

            McpDaemonPool.RecordHubDispatched(daemonReq.RequestId, canonicalCli, pipeName, detectedWorkerMajor);
            Action<string, CliDaemonResponse> onLateCompletion = (rid, lateResp) =>
                McpDaemonPool.RecordHubCompleted(rid, lateResp);

            var sendRes = CliDaemonClient.TrySendDetailed(
                pipeName, daemonReq, effectiveConnectMs, effectiveQueueMs, effectiveExecMs, onLateCompletion);
            if (sendRes.Status == CliDaemonSendStatus.Completed && sendRes.Response != null)
            {
                sw.Stop();
                McpDaemonPool.RecordHubCompleted(sendRes.RequestId, sendRes.Response, sendRes.ExecMs, sendRes.QueueMs);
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

            McpDaemonPool.RemoveHubRequestIfUndispatched(daemonReq.RequestId);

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
                McpDaemonPool.RecordHubDispatched(daemonReq.RequestId, canonicalCli, pipeName, detectedWorkerMajor);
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
                    McpDaemonPool.RecordHubCompleted(startRes.SendResult.RequestId, startRes.SendResult.Response, startRes.SendResult.ExecMs, startRes.SendResult.QueueMs);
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

                McpDaemonPool.RemoveHubRequestIfUndispatched(daemonReq.RequestId);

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

        public static string ResolveExecutablePath(string fileName)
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

        public static string QuoteCliArg(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return "\"\"";
            if (arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
            return "\"" + arg.Replace("\"", "\\\"") + "\"";
        }

        public static bool IsProcessAlive(int pid)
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

        public static McpServer.CliLaunchSpec ResolveDirectExeLaunch(HubEnvironment env, ProductSpec p)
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
                        return new McpServer.CliLaunchSpec { FileName = exe, IsDirectExe = true, InstallDir = dir };
                }
            }

            var binExe = Path.Combine(env.LocalBinDir, p.Command + ".exe");
            if (File.Exists(binExe))
                return new McpServer.CliLaunchSpec { FileName = binExe, IsDirectExe = true, InstallDir = env.LocalBinDir };

            return null;
        }

        public static McpServer.CliLaunchSpec ResolvePs1ShimLaunch(HubEnvironment env, ProductSpec p)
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
                        return new McpServer.CliLaunchSpec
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

        public static McpServer.CliLaunchSpec ResolveCliLaunch(HubEnvironment env, ProductSpec p)
        {
            var directExe = ResolveDirectExeLaunch(env, p);
            if (directExe != null)
                return directExe;

            var candidateDirs = ResolveCandidateDirs(env, p);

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
                        return new McpServer.CliLaunchSpec
                        {
                            FileName = pyBin,
                            PrefixArgs = new[] { py },
                            IsDirectExe = false,
                            InstallDir = dir
                        };
                    }
                }
            }

            var ps1Shim = ResolvePs1ShimLaunch(env, p);
            if (ps1Shim != null)
                return ps1Shim;

            foreach (var dir in candidateDirs)
            {
                var cmdInDir = Path.Combine(dir, p.Command + ".cmd");
                if (File.Exists(cmdInDir))
                {
                    return new McpServer.CliLaunchSpec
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
                return new McpServer.CliLaunchSpec
                {
                    FileName = "cmd.exe",
                    PrefixArgs = new[] { "/c", binCmd },
                    IsDirectExe = false,
                    InstallDir = env.LocalBinDir
                };
            }

            return null;
        }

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
