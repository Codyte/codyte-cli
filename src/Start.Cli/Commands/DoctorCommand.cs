// ====================== BEGIN NAV INDEX ======================
// NAV INDEX — auto-generated symbol map (refresh via the navindex skill: https://github.com/Codyte/navindex)
//   L35     279B  class DoctorCommand
//   L42     157B  .Doctor
//   L45      19K  .DoctorWithVersion
//   L477    815B  .BuildUnverifiedLicenseNextHint
//   L492    2.5K  .FetchLatestHubVersionAsync
//   L548    1.1K  .IsNewerVersion
//   L576    1.5K  .TryParseSemVer
//   L621    6.3K  .FeedbackAsync
//   L752    3.4K  .RedactFeedbackText
//   L822    864B  .ReplaceCaseInsensitiveCount
// ======================= END NAV INDEX =======================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Start.Cli.Kit;

namespace Start.Cli.Commands
{
    internal static class DoctorCommand
    {
        private const int LatestCheckTimeoutMs = 1500;

        // ------------------------------------------------------------------
        // 6. doctor
        // ------------------------------------------------------------------
        public static CommandOutput Doctor(HubEnvironment env, string[] args)
            => DoctorWithVersion(env, args, currentHubVersionOverride: null);

        internal static CommandOutput DoctorWithVersion(HubEnvironment env, string[] args, string currentHubVersionOverride)
        {
            var fixMode = HubCommands.HasFlag(args, "--fix");
            var apply = HubCommands.HasFlag(args, "--apply");
            var dryRun = fixMode ? (!apply || HubCommands.HasFlag(args, "--dry-run")) : HubCommands.HasFlag(args, "--dry-run");
            var offline = HubCommands.HasFlag(args, "--offline");
            var currentHubVersion = string.IsNullOrWhiteSpace(currentHubVersionOverride)
                ? Catalog.HubVersion
                : currentHubVersionOverride.Trim();
            var filter = HubCommands.FirstPositional(args);
            var targets = string.IsNullOrWhiteSpace(filter) || filter == "--all"
                ? Catalog.Products
                : new[] { Catalog.FindProduct(filter) }.Where(x => x != null).ToArray();

            if (targets.Length == 0)
                return HubCommands.Error(2, "doctor", "Unknown CLI: " + filter, new[] { "codyte doctor --all" });

            var processPathVar = env.GetEnv("PATH") ?? string.Empty;
            var userPathVar = env.GetUserPath != null
                ? (env.GetUserPath() ?? string.Empty)
                : (env.IsDefaultLocalBin && OperatingSystem.IsWindows()
                    ? (Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? string.Empty)
                    : processPathVar);

            var pathSegments = processPathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(seg => seg.Trim())
                .Where(seg => seg.Length > 0)
                .ToArray();
            var normalizedLocalBin = env.LocalBinDir.TrimEnd('\\', '/');
            var localBinIndex = Array.FindIndex(pathSegments, seg =>
                string.Equals(seg.TrimEnd('\\', '/'), normalizedLocalBin, StringComparison.OrdinalIgnoreCase));
            var binOnPath = localBinIndex >= 0;

            var processShadowedEntries = InstallCommand.FindPathShadowEntries(processPathVar, env.LocalBinDir);
            var persistedShadowedEntries = InstallCommand.FindPathShadowEntries(userPathVar, env.LocalBinDir);

            var fixedList = new List<object>();
            var issues = new List<object>();
            var next = new List<string>();
            var pathFixed = false;
            var pathShadowReordered = false;

            if (fixMode)
            {
                // 1. User PATH repair (prioritize .local\bin before legacy .agents\skills\*\scripts, or add if missing)
                if (persistedShadowedEntries.Length > 0)
                {
                    if (dryRun)
                    {
                        fixedList.Add(new
                        {
                            kind = "path",
                            target = env.LocalBinDir,
                            status = "planned",
                            action = "reorder-user-path",
                            moveBefore = persistedShadowedEntries
                        });
                    }
                    else
                    {
                        var reordered = InstallCommand.EnsureLocalBinPrioritizedOnUserPath(env, out var reorderErr);
                        if (reordered)
                        {
                            pathFixed = true;
                            pathShadowReordered = true;
                            binOnPath = true;
                            var updatedUserPath = env.GetUserPath != null
                                ? (env.GetUserPath() ?? string.Empty)
                                : (env.IsDefaultLocalBin && OperatingSystem.IsWindows()
                                    ? (Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? string.Empty)
                                    : string.Empty);
                            persistedShadowedEntries = InstallCommand.FindPathShadowEntries(updatedUserPath, env.LocalBinDir);
                            fixedList.Add(new
                            {
                                kind = "path",
                                target = env.LocalBinDir,
                                status = "fixed",
                                action = "reorder-user-path",
                                movedBefore = processShadowedEntries.Length > 0 ? processShadowedEntries : persistedShadowedEntries,
                                restartTerminalRequired = true
                            });
                        }
                        else
                        {
                            issues.Add(new
                            {
                                kind = "path-shadow",
                                target = env.LocalBinDir,
                                entries = persistedShadowedEntries,
                                detail = "Failed to reorder User PATH so " + env.LocalBinDir + " precedes legacy .agents\\skills\\*\\scripts entries: " + (reorderErr ?? "unknown error")
                            });
                        }
                    }
                }
                else if (!binOnPath)
                {
                    if (dryRun)
                    {
                        fixedList.Add(new
                        {
                            kind = "path",
                            target = env.LocalBinDir,
                            status = "planned",
                            action = "add-user-path"
                        });
                    }
                    else
                    {
                        pathFixed = InstallCommand.EnsureLocalBinOnUserPath(env);
                        if (pathFixed)
                        {
                            binOnPath = true;
                            fixedList.Add(new
                            {
                                kind = "path",
                                target = env.LocalBinDir,
                                status = "fixed",
                                action = "add-user-path",
                                restartTerminalRequired = true
                            });
                        }
                        else
                        {
                            issues.Add(new
                            {
                                kind = "path",
                                target = env.LocalBinDir,
                                detail = "localBin is not on current PATH (open a new terminal or add it to User PATH)"
                            });
                        }
                    }
                }

                // 2. Missing, broken, or exit-code-masking shim repair for installed CLIs
                foreach (var p in targets)
                {
                    var dir = env.ResolveProductInstallDir(p);
                    if (!Directory.Exists(dir))
                    {
                        var stdDir = Path.Combine(env.InstallRoot, p.InstallFolder);
                        if (Directory.Exists(stdDir))
                            dir = stdDir;
                    }

                    if (!Directory.Exists(dir) || !InstallCommand.HasRunnableTarget(p, dir))
                        continue;

                    var existingBinExe = Path.Combine(env.LocalBinDir, p.Command + ".exe");
                    if (File.Exists(existingBinExe))
                        continue;

                    var shimCmd = Path.Combine(env.LocalBinDir, p.Command + ".cmd");
                    var missing = !File.Exists(shimCmd);
                    var broken = !missing && InstallCommand.IsShimBroken(shimCmd);
                    var staleExitCode = !missing && !broken && InstallCommand.HasExitCodeMaskingBug(shimCmd);
                    if (!missing && !broken && !staleExitCode)
                        continue;

                    var reason = missing
                        ? "missing-shim"
                        : (broken ? "broken-shim" : "stale-shim-exit-code");
                    if (dryRun)
                    {
                        fixedList.Add(new
                        {
                            kind = "shim",
                            id = p.Id,
                            target = shimCmd,
                            status = "planned",
                            reason
                        });
                    }
                    else
                    {
                        var created = InstallCommand.EnsureShim(env, p, dir);
                        if (!string.IsNullOrEmpty(created))
                        {
                            fixedList.Add(new
                            {
                                kind = "shim",
                                id = p.Id,
                                target = created,
                                status = "fixed",
                                reason
                            });
                        }
                        else
                        {
                            issues.Add(new
                            {
                                kind = "shim",
                                id = p.Id,
                                detail = "Failed to regenerate shim for " + p.Id
                            });
                        }
                    }
                }
            }

            var persistedShadow = persistedShadowedEntries.Length > 0;
            var processShadow = processShadowedEntries.Length > 0;
            var mergedShadowEntries = persistedShadowedEntries
                .Concat(processShadowedEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var shadowDetected = persistedShadow || (!pathShadowReordered && processShadow);

            object pathShadow = shadowDetected
                ? (object)new
                {
                    detected = true,
                    persistedShadow,
                    processShadow,
                    warning = "Legacy .agents\\skills\\*\\scripts PATH entries appear before " + env.LocalBinDir + " and may shadow codyte shims.",
                    entries = mergedShadowEntries
                }
                : (pathShadowReordered && processShadow
                    ? (object)new
                    {
                        detected = false,
                        persistedShadow = false,
                        processShadow = true,
                        note = "User PATH reordered cleanly; restart your terminal so the current process PATH picks up the new order.",
                        entries = Array.Empty<string>()
                    }
                    : new
                    {
                        detected = false,
                        persistedShadow = false,
                        processShadow = false,
                        entries = Array.Empty<string>()
                    });

            var hosts = env.DetectAgentSkillRoots();

            // Run latest hub version check concurrently with bounded-parallel CLI license probes
            var hubLatestTask = offline
                ? Task.FromResult<string>(null)
                : Task.Run(() => FetchLatestHubVersionAsync(env));

            var probeResults = new (ProductSpec Product, bool Installed, string Executable, LicenseProbeResult Lic, string Status)[targets.Length];
            var maxConcurrency = Math.Min(6, Math.Max(2, Environment.ProcessorCount));
            using (var gate = new SemaphoreSlim(maxConcurrency, maxConcurrency))
            {
                var probeTasks = new Task[targets.Length];
                for (var i = 0; i < targets.Length; i++)
                {
                    var idx = i;
                    var p = targets[idx];
                    probeTasks[idx] = Task.Run(async () =>
                    {
                        await gate.WaitAsync().ConfigureAwait(false);
                        try
                        {
                            var dir = env.ResolveProductInstallDir(p);
                            var cmd = HubCommands.FindInstalledCommand(env, p, dir);
                            var installed = Directory.Exists(dir) && !string.IsNullOrEmpty(cmd);
                            var lic = LicenseProbe.Inspect(env, p, dir, cmd);
                            var status = lic.ToDoctorStatus(installed);
                            probeResults[idx] = (p, installed, cmd, lic, status);
                        }
                        finally
                        {
                            gate.Release();
                        }
                    });
                }
                Task.WhenAll(probeTasks).GetAwaiter().GetResult();
            }

            var checks = new object[targets.Length];
            for (var i = 0; i < targets.Length; i++)
            {
                var r = probeResults[i];
                var p = r.Product;
                var lic = r.Lic;

                if (r.Installed && p.Commercial)
                {
                    if (fixMode && (lic.State == "missing" || lic.State == "expired"))
                    {
                        issues.Add(new
                        {
                            kind = "license",
                            id = p.Id,
                            state = lic.State,
                            detail = lic.Reason ?? ("License " + lic.State)
                        });
                        next.Add(lic.State == "missing"
                            ? "codyte trial " + p.Id
                            : "codyte license " + p.Id + " --file <path> --apply");
                    }
                    else if (lic.State == "unverified")
                    {
                        if (fixMode)
                        {
                            issues.Add(new
                            {
                                kind = "license",
                                id = p.Id,
                                state = lic.State,
                                detail = lic.Reason ?? "License file present; run a licensed command while online to complete first-run activation."
                            });
                        }
                        next.Add(BuildUnverifiedLicenseNextHint(p));
                    }
                }

                checks[i] = new
                {
                    id = p.Id,
                    installed = r.Installed,
                    executable = r.Executable,
                    licensed = p.Commercial ? lic.Licensed : null,
                    licenseState = p.Commercial ? lic.State : "not-required",
                    licenseSource = p.Commercial ? lic.Source : null,
                    licenseExpiresAt = p.Commercial ? lic.ExpiresAt : null,
                    licenseReason = p.Commercial ? lic.Reason : null,
                    status = r.Status
                };
            }

            var skillsPresent = Catalog.CompanionSkills.ToDictionary(
                s => s.Id,
                s => hosts.Values.Any(r => File.Exists(Path.Combine(r, s.Id, "SKILL.md"))));

            var hubLatestVersion = hubLatestTask.GetAwaiter().GetResult();
            var hubUpdateAvailable = IsNewerVersion(currentHubVersion, hubLatestVersion);
            if (hubUpdateAvailable)
                next.Add("codyte update --all --apply");

            if (!fixMode)
            {
                return new CommandOutput
                {
                    ExitCode = 0,
                    Payload = new
                    {
                        ok = true,
                        verb = "doctor",
                        hubVersion = currentHubVersion,
                        hubLatestVersion,
                        hubUpdateAvailable,
                        localBin = env.LocalBinDir,
                        localBinOnPath = binOnPath,
                        pathShadow,
                        clis = checks,
                        companionSkills = skillsPresent,
                        agentHosts = hosts.Keys.OrderBy(x => x).ToArray(),
                        next = next.Distinct(StringComparer.Ordinal).ToArray()
                    }
                };
            }

            // 3. Companion skills & codyte skill diagnostics
            var agentTargets = env.DetectAgentHostTargets(includeAgentsShared: false);
            var missingCodyteHosts = new List<string>();
            foreach (var h in agentTargets)
            {
                if (string.IsNullOrWhiteSpace(h.SkillsDir)) continue;
                var hasCodyte = File.Exists(Path.Combine(h.SkillsDir, "codyte-cli", "SKILL.md")) ||
                                File.Exists(Path.Combine(h.SkillsDir, "codyte", "SKILL.md"));
                if (!hasCodyte)
                    missingCodyteHosts.Add(h.Host);
            }

            if (missingCodyteHosts.Count > 0)
            {
                issues.Add(new
                {
                    kind = "skills",
                    target = "codyte",
                    hosts = missingCodyteHosts.OrderBy(x => x).ToArray(),
                    detail = "Missing codyte skill in host(s): " + string.Join(", ", missingCodyteHosts.OrderBy(x => x))
                });
                next.Add("codyte skills sync --apply");
            }

            var missingCompanion = Catalog.CompanionSkills.Where(s => !skillsPresent[s.Id]).Select(s => s.Id).ToArray();
            if (missingCompanion.Length > 0)
            {
                issues.Add(new
                {
                    kind = "companion-skills",
                    missing = missingCompanion,
                    detail = "Missing companion skill(s): " + string.Join(", ", missingCompanion)
                });
                next.Add("codyte skills install --apply");
            }

            if (persistedShadow && !issues.Any(i => i.ToString().Contains("path-shadow", StringComparison.OrdinalIgnoreCase)))
            {
                issues.Add(new
                {
                    kind = "path-shadow",
                    entries = persistedShadowedEntries,
                    detail = "Legacy .agents\\skills\\*\\scripts entries appear before " + env.LocalBinDir + " on PATH."
                });
            }

            if (dryRun && fixedList.Count > 0)
            {
                next.Insert(0, "codyte doctor --fix --apply");
            }

            return new CommandOutput
            {
                ExitCode = 0,
                Payload = new
                {
                    ok = true,
                    verb = "doctor",
                    fix = true,
                    dryRun,
                    hubVersion = currentHubVersion,
                    hubLatestVersion,
                    hubUpdateAvailable,
                    localBin = env.LocalBinDir,
                    localBinOnPath = binOnPath,
                    pathShadow,
                    pathFixed,
                    restartTerminalRequired = pathFixed,
                    @fixed = fixedList,
                    issues,
                    clis = checks,
                    companionSkills = skillsPresent,
                    agentHosts = hosts.Keys.OrderBy(x => x).ToArray(),
                    next = next.Distinct(StringComparer.Ordinal).ToArray()
                }
            };
        }

        internal static string BuildUnverifiedLicenseNextHint(ProductSpec p)
        {
            if (p == null)
                return "Run a licensed command while online to complete first-run activation";

            if (string.Equals(p.Id, "revit", StringComparison.OrdinalIgnoreCase))
                return "revit env (run while online to complete first-run license activation)";

            if (string.Equals(p.Id, "eplan", StringComparison.OrdinalIgnoreCase))
                return "eplan diag --brief (or eplan archive-inspect <file> while online to complete first-run license activation)";

            var bootVerb = string.IsNullOrWhiteSpace(p.BootVerb) ? "env" : p.BootVerb;
            return p.Command + " " + bootVerb + " (run while online to complete first-run license activation)";
        }

        internal static async Task<string> FetchLatestHubVersionAsync(HubEnvironment env)
        {
            if (env?.Http == null || string.IsNullOrWhiteSpace(env.SiteBaseUrl))
                return null;

            var latestUrl = env.SiteBaseUrl.TrimEnd('/') + Catalog.HubProduct.LatestPath;
            try
            {
                using (var cts = new CancellationTokenSource(LatestCheckTimeoutMs))
                {
                    var requestTask = env.Http.GetAsync(latestUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                    var completed = await Task.WhenAny(requestTask, Task.Delay(LatestCheckTimeoutMs)).ConfigureAwait(false);
                    if (completed != requestTask)
                    {
                        cts.Cancel();
                        _ = requestTask.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                        return null;
                    }

                    using (var resp = await requestTask.ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode)
                            return null;

                        var readTask = resp.Content.ReadAsStringAsync(cts.Token);
                        var readDone = await Task.WhenAny(readTask, Task.Delay(LatestCheckTimeoutMs)).ConfigureAwait(false);
                        if (readDone != readTask)
                        {
                            cts.Cancel();
                            _ = readTask.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                            return null;
                        }

                        var json = await readTask.ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(json))
                            return null;

                        using (var doc = JsonDocument.Parse(json))
                        {
                            if (doc.RootElement.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String)
                            {
                                var ver = v.GetString()?.Trim();
                                return string.IsNullOrWhiteSpace(ver) ? null : ver;
                            }
                        }
                    }
                }
            }
            catch
            {
                // 100% silent fallback when offline, timed out, HTTP error, or malformed JSON
            }

            return null;
        }

        internal static bool IsNewerVersion(string currentVersion, string latestVersion)
        {
            if (string.IsNullOrWhiteSpace(currentVersion) || string.IsNullOrWhiteSpace(latestVersion))
                return false;

            if (!TryParseSemVer(currentVersion, out var curNums, out var curPre) ||
                !TryParseSemVer(latestVersion, out var latNums, out var latPre))
                return false;

            var len = Math.Max(curNums.Length, latNums.Length);
            for (var i = 0; i < len; i++)
            {
                var c = i < curNums.Length ? curNums[i] : 0;
                var l = i < latNums.Length ? latNums[i] : 0;
                if (l > c) return true;
                if (l < c) return false;
            }

            var curHasPre = !string.IsNullOrEmpty(curPre);
            var latHasPre = !string.IsNullOrEmpty(latPre);
            if (curHasPre && !latHasPre) return true;
            if (!curHasPre && latHasPre) return false;
            if (curHasPre && latHasPre)
                return string.Compare(latPre, curPre, StringComparison.OrdinalIgnoreCase) > 0;

            return false;
        }

        internal static bool TryParseSemVer(string raw, out int[] numbers, out string prerelease)
        {
            numbers = null;
            prerelease = null;
            if (string.IsNullOrWhiteSpace(raw))
                return false;

            var s = raw.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(1).Trim();

            var plusIdx = s.IndexOf('+');
            if (plusIdx >= 0)
                s = s.Substring(0, plusIdx);

            var dashIdx = s.IndexOf('-');
            string core;
            if (dashIdx >= 0)
            {
                core = s.Substring(0, dashIdx);
                prerelease = s.Substring(dashIdx + 1).Trim();
            }
            else
            {
                core = s;
            }

            if (string.IsNullOrWhiteSpace(core))
                return false;

            var parts = core.Split('.');
            var nums = new int[parts.Length];
            for (var i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out nums[i]))
                    return false;
            }

            numbers = nums;
            return true;
        }

        // ------------------------------------------------------------------
        // 10d. feedback (locally redacted feedback bundle, never auto-uploads)
        // ------------------------------------------------------------------
        public static async Task<CommandOutput> FeedbackAsync(HubEnvironment env, string[] args)
        {
            var apply = HubCommands.HasFlag(args, "--apply");
            var dirOpt = HubCommands.GetOption(args, "--dir");
            var workDir = string.IsNullOrWhiteSpace(dirOpt)
                ? Directory.GetCurrentDirectory()
                : Path.GetFullPath(dirOpt);
            var outOpt = HubCommands.GetOption(args, "--out");
            var outPath = string.IsNullOrWhiteSpace(outOpt)
                ? Path.Combine(workDir, "codyte-feedback-draft.md")
                : Path.GetFullPath(outOpt);
            var benchCli = HubCommands.GetOption(args, "--bench");

            var doctorOut = Doctor(env, new[] { "--offline" });
            var profileLoad = ProjectProfile.LoadFromDir(workDir);
            var profile = (profileLoad.Found && string.IsNullOrEmpty(profileLoad.ParseError)) ? profileLoad.Profile : null;
            var workerMajor = profile?.WorkerMajor ?? McpServer.ResolveWorkerMajor(env, "tia");
            var hosts = env.DetectAgentSkillRoots().Keys.OrderBy(x => x).ToArray();

            var cliRows = new List<string>();
            foreach (var p in Catalog.Products)
            {
                var dir = env.ResolveProductInstallDir(p);
                var cmd = HubCommands.FindInstalledCommand(env, p, dir);
                var installed = Directory.Exists(dir) && !string.IsNullOrEmpty(cmd);
                var meta = installed ? HubCommands.ReadInstalledMeta(dir) : (Version: (string)null, Sha256: (string)null);
                var lic = LicenseProbe.Inspect(env, p, dir, cmd);
                var status = lic.ToDoctorStatus(installed);
                cliRows.Add(string.Format(CultureInfo.InvariantCulture,
                    "| {0} | {1} | {2} | {3} |",
                    p.Id,
                    installed ? (meta.Version ?? "installed") : "-",
                    status,
                    p.Commercial ? lic.State : "free"));
            }

            string benchSection = null;
            if (!string.IsNullOrWhiteSpace(benchCli))
            {
                var benchOut = await HubCommands.BenchAsync(env, new[] { benchCli, "--runs", "3" }).ConfigureAwait(false);
                var benchJson = HubCommands.Serialize(benchOut.Payload);
                benchSection = "```json\n" + TraceRunner.TruncateInline(benchJson, 1200) + "\n```";
            }

            var sb = new StringBuilder();
            sb.AppendLine("# Codyte Hub Feedback Draft (Locally Redacted)");
            sb.AppendLine();
            sb.AppendLine("> Generated locally for human review. Codyte never auto-uploads feedback.");
            sb.AppendLine();
            sb.AppendLine("## Environment");
            sb.AppendLine("- **Hub Version:** " + Catalog.HubVersion);
            sb.AppendLine("- **OS:** " + Environment.OSVersion.VersionString);
            sb.AppendLine("- **Runtime:** .NET " + Environment.Version);
            sb.AppendLine("- **Timestamp (UTC):** " + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
            sb.AppendLine("- **TIA Worker Major:** " + (workerMajor.HasValue ? "V" + workerMajor.Value.ToString(CultureInfo.InvariantCulture) : "auto/none"));
            sb.AppendLine("- **Agent Hosts:** " + (hosts.Length > 0 ? string.Join(", ", hosts) : "none"));
            sb.AppendLine("- **Project Dir:** " + workDir);
            sb.AppendLine("- **Install Root:** " + env.InstallRoot);
            if (profile != null)
            {
                sb.AppendLine("- **Profile Schema:** " + profile.Schema + " (`readOnly`: " + (profile.ReadOnly ? "true" : "false") + ")");
            }
            sb.AppendLine();
            sb.AppendLine("## Installed CLIs");
            sb.AppendLine("| CLI | Version | Status | Licensed |");
            sb.AppendLine("|---|---|---|---|");
            foreach (var row in cliRows)
                sb.AppendLine(row);
            sb.AppendLine();
            sb.AppendLine("## Doctor Summary");
            sb.AppendLine("```json");
            sb.AppendLine(TraceRunner.TruncateInline(HubCommands.Serialize(doctorOut.Payload), 2000));
            sb.AppendLine("```");

            if (!string.IsNullOrEmpty(benchSection))
            {
                sb.AppendLine();
                sb.AppendLine("## Benchmark Summary (`" + benchCli + "`)");
                sb.AppendLine(benchSection);
            }

            sb.AppendLine();
            sb.AppendLine("## Reproduction & Notes");
            sb.AppendLine("- Describe observed behavior, expected behavior, and minimal steps.");

            var redacted = RedactFeedbackText(sb.ToString(), env, workDir, out var redactionsApplied);
            var preview = TraceRunner.TruncateInline(redacted, 4500);

            if (!apply)
            {
                return new CommandOutput
                {
                    ExitCode = 0,
                    Payload = new
                    {
                        ok = true,
                        verb = "feedback",
                        dryRun = true,
                        outPath,
                        redactionsApplied,
                        bytes = Encoding.UTF8.GetByteCount(redacted),
                        preview,
                        note = "Dry-run preview only. Pass --apply to write draft locally (never auto-uploads).",
                        next = new[] { "codyte feedback --dir \"" + workDir + "\" --out \"" + outPath + "\" --apply" }
                    }
                };
            }

            var outDir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrWhiteSpace(outDir))
                Directory.CreateDirectory(outDir);
            File.WriteAllText(outPath, redacted, new UTF8Encoding(false));

            return new CommandOutput
            {
                ExitCode = 0,
                Payload = new
                {
                    ok = true,
                    verb = "feedback",
                    dryRun = false,
                    written = true,
                    outPath,
                    redactionsApplied,
                    bytes = Encoding.UTF8.GetByteCount(redacted),
                    preview,
                    note = "Draft written locally for human review. Codyte never auto-uploads feedback."
                }
            };
        }

        internal static string RedactFeedbackText(string text, HubEnvironment env, string projectDir, out int redactionsApplied)
        {
            redactionsApplied = 0;
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            var result = text;

            // Collect path replacements sorted by length descending so more specific paths match first.
            var pathPairs = new List<(string Raw, string Token)>();
            void AddPathVariants(string path, string token)
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                var full = Path.GetFullPath(path).TrimEnd('\\', '/');
                if (full.Length < 3) return;
                pathPairs.Add((full, token));
                var fwd = full.Replace('\\', '/');
                if (!string.Equals(fwd, full, StringComparison.Ordinal))
                    pathPairs.Add((fwd, token));
                var jsonEsc = full.Replace("\\", "\\\\");
                if (!string.Equals(jsonEsc, full, StringComparison.Ordinal))
                    pathPairs.Add((jsonEsc, token));
            }

            AddPathVariants(projectDir, "<PROJECT_DIR>");
            if (!string.IsNullOrWhiteSpace(env?.UserProfileDir))
                AddPathVariants(env.UserProfileDir, "<USER_HOME>");
            var sysProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(sysProfile))
                AddPathVariants(sysProfile, "<USER_HOME>");

            foreach (var pair in pathPairs
                .GroupBy(p => p.Raw, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderByDescending(p => p.Raw.Length))
            {
                result = ReplaceCaseInsensitiveCount(result, pair.Raw, pair.Token, ref redactionsApplied);
            }

            // Generic Windows user profile path catch-all: C:\Users\<name> or C:/Users/<name> or C:\\Users\\<name>
            var userPathRx = new Regex(@"(?i)[A-Z]:(?:\\\\|\\|/)Users(?:\\\\|\\|/)[^\\/\s""'`<>|,;}\]]+", RegexOptions.CultureInvariant);
            var rxHits = 0;
            result = userPathRx.Replace(result, m =>
            {
                rxHits++;
                return "<USER_HOME>";
            });
            redactionsApplied += rxHits;

            // Redact machine name and usernames (skip very short tokens < 3 chars).
            var machine = Environment.MachineName;
            if (!string.IsNullOrWhiteSpace(machine) && machine.Length >= 3)
                result = ReplaceCaseInsensitiveCount(result, machine, "<MACHINE>", ref redactionsApplied);

            var userNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(Environment.UserName) && Environment.UserName.Length >= 3)
                userNames.Add(Environment.UserName);
            if (!string.IsNullOrWhiteSpace(env?.UserProfileDir))
            {
                var leaf = Path.GetFileName(env.UserProfileDir.TrimEnd('\\', '/'));
                if (!string.IsNullOrWhiteSpace(leaf) && leaf.Length >= 3 && !string.Equals(leaf, "profile", StringComparison.OrdinalIgnoreCase))
                    userNames.Add(leaf);
            }

            foreach (var u in userNames.OrderByDescending(x => x.Length))
                result = ReplaceCaseInsensitiveCount(result, u, "<USER>", ref redactionsApplied);

            return result;
        }

        private static string ReplaceCaseInsensitiveCount(string input, string target, string replacement, ref int count)
        {
            if (string.IsNullOrEmpty(input) || string.IsNullOrEmpty(target))
                return input;

            var idx = input.IndexOf(target, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return input;

            var sb = new StringBuilder(input.Length);
            var pos = 0;
            while (idx >= 0)
            {
                sb.Append(input, pos, idx - pos);
                sb.Append(replacement);
                count++;
                pos = idx + target.Length;
                idx = input.IndexOf(target, pos, StringComparison.OrdinalIgnoreCase);
            }
            sb.Append(input, pos, input.Length - pos);
            return sb.ToString();
        }
    }
}
