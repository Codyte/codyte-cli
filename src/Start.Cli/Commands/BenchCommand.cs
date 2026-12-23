// ====================== BEGIN NAV INDEX ======================
// NAV INDEX — auto-generated symbol map (refresh via the navindex skill: https://github.com/Codyte/navindex)
//   L43     259B  class BenchCommand
//   L48      16K  .BenchAsync
//   L403    1.7K  .BuildTelemetrySummary
//   L450    182B  .NormalizeBenchTransport
//   L455     35B  case "direct-exe"
//   L456     31B  case "direct"
//   L457     69B  case "exe"
//   L459     33B  case "shim-ps1"
//   L460     67B  case "ps1"
//   L462     64B  case "shim"
//   L464    151B  case "daemon"
//   L471    610B  .ResolveTransportKind
//   L482    954B  class BenchParityDigest
//   L503    1.7K  .InspectBenchOutputParity
//   L541    1.5K  .ExtractBenchTargetIdentity
//   L572    1.4K  .WriteCanonicalJsonForParity
//   L610    616B  .static
//   L622    783B  .SplitCommandArgs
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
    internal static class BenchCommand
    {
        // ------------------------------------------------------------------
        // 7b. bench (A5 · shim vs daemon A/B benchmark)
        // ------------------------------------------------------------------
        public static Task<CommandOutput> BenchAsync(HubEnvironment env, string[] args)
        {
            var benchSw = Stopwatch.StartNew();
            var targetArg = HubCommands.FirstPositional(args);
            var format = (HubCommands.GetOption(args, "--format") ?? "json").Trim().ToLowerInvariant();
            var wantSummary = HubCommands.HasFlag(args, "--summary") ||
                HubCommands.HasFlag(args, "--telemetry") ||
                string.IsNullOrWhiteSpace(targetArg) ||
                string.Equals(targetArg, "summary", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(targetArg, "telemetry", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(targetArg, "stats", StringComparison.OrdinalIgnoreCase);

            if (wantSummary)
            {
                var cliFilter = HubCommands.GetOption(args, "--cli");
                return Task.FromResult(BuildTelemetrySummary(env, cliFilter, format));
            }

            var product = Catalog.FindProduct(targetArg);
            if (product == null)
            {
                return Task.FromResult(HubCommands.Error(2, "bench",
                    "Specify a valid CLI: cad, tia, revit, solid, codesys, elipse, eplan, ignition, twincat, or proj (or omit for telemetry p50/p95 summary).",
                    new[] { "codyte bench", "codyte bench tia --runs 3 --args \"info\" --compare direct-exe,shim-ps1,daemon" }));
            }

            var dryRun = HubCommands.HasFlag(args, "--dry-run");
            var runs = 3;
            var runsRaw = HubCommands.GetOption(args, "--runs");
            if (!string.IsNullOrWhiteSpace(runsRaw) && int.TryParse(runsRaw.Trim(), out var parsedRuns))
                runs = Math.Max(1, Math.Min(50, parsedRuns));

            var rawArgsOpt = HubCommands.GetOption(args, "--args");
            var cliArgs = !string.IsNullOrWhiteSpace(rawArgsOpt)
                ? SplitCommandArgs(rawArgsOpt)
                : SplitCommandArgs(string.IsNullOrWhiteSpace(product.BootVerb) ? "env" : product.BootVerb);

            var compareRaw = HubCommands.GetOption(args, "--compare") ?? "direct-exe,shim-ps1,daemon";
            var transports = compareRaw
                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(NormalizeBenchTransport)
                .Where(t => t != null)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (transports.Length == 0)
                transports = new[] { "direct-exe", "shim-ps1", "daemon" };

            var directLaunch = McpServer.ResolveDirectExeLaunch(env, product);
            var ps1Launch = McpServer.ResolvePs1ShimLaunch(env, product);
            var autoLaunch = McpServer.ResolveCliLaunch(env, product);
            var pipeName = CliDaemon.ResolvePipeName(product.Command, env.GetEnv);

            if (dryRun)
            {
                return Task.FromResult(new CommandOutput
                {
                    ExitCode = 0,
                    Payload = new
                    {
                        ok = true,
                        verb = "bench",
                        dryRun = true,
                        cli = product.Id,
                        runs,
                        args = cliArgs,
                        compare = transports,
                        directExeTarget = directLaunch?.FileName,
                        shimPs1Target = ps1Launch != null ? string.Join(" ", new[] { ps1Launch.FileName }.Concat(ps1Launch.PrefixArgs)) : null,
                        shimTarget = autoLaunch?.FileName,
                        daemonPipe = pipeName,
                        daemonAvailable = CliDaemonClient.IsPipeAvailable(pipeName)
                    }
                });
            }

            var report = new Dictionary<string, object>(StringComparer.Ordinal);
            double? directMedian = null;
            double? ps1Median = null;
            double? shimMedian = null;
            double? daemonMedian = null;
            var exitCodesSeen = new HashSet<int>();
            var semanticHashesSeen = new HashSet<string>(StringComparer.Ordinal);
            var semanticModesSeen = new HashSet<string>(StringComparer.Ordinal);
            var targetIdentitiesSeen = new HashSet<string>(StringComparer.Ordinal);
            var transportIdentities = new Dictionary<string, object>(StringComparer.Ordinal);
            var tableRows = new List<HubTelemetryGroupSummary>();

            foreach (var transport in transports)
            {
                if (transport == "direct-exe" || transport == "shim-ps1" || transport == "shim")
                {
                    var spec = transport == "direct-exe"
                        ? directLaunch
                        : (transport == "shim-ps1" ? ps1Launch : autoLaunch);
                    var kind = ResolveTransportKind(transport, spec);
                    if (spec == null)
                    {
                        report[transport] = new
                        {
                            available = false,
                            transportKind = kind,
                            reason = transport == "direct-exe"
                                ? "No direct native .exe found for " + product.Name + "."
                                : (transport == "shim-ps1"
                                    ? "No PowerShell .ps1 shim found for " + product.Name + "."
                                    : product.Name + " is not installed.")
                        };
                        continue;
                    }

                    var tSw = Stopwatch.StartNew();
                    var samples = new List<object>();
                    var totals = new List<double>();
                    var succeeded = 0;
                    var failed = 0;
                    var fullArgs = spec.PrefixArgs.Concat(cliArgs).ToArray();
                    string transportIdSig = null;
                    Dictionary<string, string> lastTargetId = null;

                    for (var i = 1; i <= runs; i++)
                    {
                        var sw = Stopwatch.StartNew();
                        var pr = env.RunProcess(spec.FileName, fullArgs, Environment.CurrentDirectory);
                        sw.Stop();
                        var totalMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2);
                        totals.Add(totalMs);
                        if (pr.ExitCode == 0) succeeded++; else failed++;
                        exitCodesSeen.Add(pr.ExitCode);

                        var parityInfo = InspectBenchOutputParity(pr.StdOut);
                        semanticModesSeen.Add(parityInfo.IsJson ? "json" : "text");
                        semanticHashesSeen.Add(parityInfo.SemanticHash);
                        if (!string.IsNullOrEmpty(parityInfo.TargetIdentitySignature))
                        {
                            targetIdentitiesSeen.Add(parityInfo.TargetIdentitySignature);
                            transportIdSig = parityInfo.TargetIdentitySignature;
                            lastTargetId = parityInfo.TargetIdentity;
                        }

                        samples.Add(new
                        {
                            run = i,
                            ok = pr.ExitCode == 0,
                            exitCode = pr.ExitCode,
                            connectMs = 0.0,
                            execMs = totalMs,
                            durationMs = totalMs,
                            totalMs,
                            semanticHash = parityInfo.SemanticHash,
                            targetIdentity = parityInfo.TargetIdentity
                        });
                    }
                    tSw.Stop();

                    var stats = ComputeStats(totals);
                    if (transport == "direct-exe") directMedian = stats.Median;
                    else if (transport == "shim-ps1") ps1Median = stats.Median;
                    else shimMedian = stats.Median;

                    if (lastTargetId != null)
                        transportIdentities[transport] = lastTargetId;

                    report[transport] = new
                    {
                        available = true,
                        transportKind = kind,
                        executable = spec.FileName,
                        runs,
                        succeeded,
                        failed,
                        durationMs = Math.Round(tSw.Elapsed.TotalMilliseconds, 2),
                        minMs = stats.Min,
                        medianMs = stats.Median,
                        p50Ms = stats.P50,
                        p95Ms = stats.P95,
                        maxMs = stats.Max,
                        meanMs = stats.Mean,
                        targetIdentitySignature = transportIdSig,
                        samples
                    };
                    tableRows.Add(new HubTelemetryGroupSummary
                    {
                        Cli = product.Id,
                        Verb = HubTelemetry.ExtractVerb(cliArgs),
                        Transport = transport,
                        Count = runs,
                        OkPct = runs > 0 ? Math.Round((succeeded * 100.0) / runs, 1) : 0.0,
                        P50Ms = stats.P50,
                        P95Ms = stats.P95
                    });
                }
                else if (transport == "daemon")
                {
                    if (!CliDaemonClient.IsPipeAvailable(pipeName))
                    {
                        report["daemon"] = new { available = false, transportKind = "daemon", pipe = pipeName, reason = "Daemon pipe not running." };
                        continue;
                    }

                    var tSw = Stopwatch.StartNew();
                    var samples = new List<object>();
                    var totals = new List<double>();
                    var succeeded = 0;
                    var failed = 0;
                    int? daemonPid = null;
                    var hostEnv = CliDaemon.CaptureHostEnv(product.Command, env.GetEnv);
                    string transportIdSig = null;
                    Dictionary<string, string> lastTargetId = null;

                    for (var i = 1; i <= runs; i++)
                    {
                        var req = new CliDaemonRequest
                        {
                            Version = CliDaemon.ProtocolVersion,
                            Op = "run",
                            RequestId = Guid.NewGuid().ToString("N").Substring(0, 12),
                            Args = cliArgs,
                            Cwd = Environment.CurrentDirectory,
                            Env = hostEnv
                        };
                        var sw = Stopwatch.StartNew();
                        var sr = CliDaemonClient.TrySendDetailed(pipeName, req, CliDaemon.DefaultConnectTimeoutMs, 0, 30000);
                        sw.Stop();
                        var totalMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2);
                        var ok = sr.Status == CliDaemonSendStatus.Completed && sr.Response != null && sr.Response.Ok && sr.Response.ExitCode == 0;
                        var exitCode = sr.Response != null ? sr.Response.ExitCode : (sr.Status == CliDaemonSendStatus.ExecTimeout ? 124 : 1);
                        if (sr.Response != null && sr.Response.DaemonPid > 0)
                            daemonPid = sr.Response.DaemonPid;
                        totals.Add(totalMs);
                        if (ok) succeeded++; else failed++;
                        exitCodesSeen.Add(exitCode);

                        var parityInfo = InspectBenchOutputParity(sr.Response?.Stdout);
                        semanticModesSeen.Add(parityInfo.IsJson ? "json" : "text");
                        semanticHashesSeen.Add(parityInfo.SemanticHash);
                        if (!string.IsNullOrEmpty(parityInfo.TargetIdentitySignature))
                        {
                            targetIdentitiesSeen.Add(parityInfo.TargetIdentitySignature);
                            transportIdSig = parityInfo.TargetIdentitySignature;
                            lastTargetId = parityInfo.TargetIdentity;
                        }

                        samples.Add(new
                        {
                            run = i,
                            ok,
                            exitCode,
                            connectMs = (double)sr.ConnectMs,
                            queueMs = sr.QueueMs >= 0 ? (double?)sr.QueueMs : null,
                            execMs = (double)sr.ExecMs,
                            durationMs = totalMs,
                            totalMs,
                            semanticHash = parityInfo.SemanticHash,
                            targetIdentity = parityInfo.TargetIdentity
                        });
                    }
                    tSw.Stop();

                    var stats = ComputeStats(totals);
                    daemonMedian = stats.Median;
                    if (lastTargetId != null)
                        transportIdentities["daemon"] = lastTargetId;

                    report["daemon"] = new
                    {
                        available = true,
                        transportKind = "daemon",
                        pipe = pipeName,
                        daemonPid,
                        runs,
                        succeeded,
                        failed,
                        durationMs = Math.Round(tSw.Elapsed.TotalMilliseconds, 2),
                        minMs = stats.Min,
                        medianMs = stats.Median,
                        p50Ms = stats.P50,
                        p95Ms = stats.P95,
                        maxMs = stats.Max,
                        meanMs = stats.Mean,
                        targetIdentitySignature = transportIdSig,
                        samples
                    };
                    tableRows.Add(new HubTelemetryGroupSummary
                    {
                        Cli = product.Id,
                        Verb = HubTelemetry.ExtractVerb(cliArgs),
                        Transport = "daemon",
                        Count = runs,
                        OkPct = runs > 0 ? Math.Round((succeeded * 100.0) / runs, 1) : 0.0,
                        P50Ms = stats.P50,
                        P95Ms = stats.P95
                    });
                }
            }
            benchSw.Stop();

            var baselineMedian = ps1Median ?? shimMedian ?? directMedian;
            double? speedup = (baselineMedian.HasValue && daemonMedian.HasValue && daemonMedian.Value > 0)
                ? (double?)Math.Round(baselineMedian.Value / daemonMedian.Value, 2)
                : null;
            double? speedupVsDirect = (directMedian.HasValue && daemonMedian.HasValue && daemonMedian.Value > 0)
                ? (double?)Math.Round(directMedian.Value / daemonMedian.Value, 2)
                : null;

            var exitCodeOk = exitCodesSeen.Count <= 1;
            var semanticJsonOk = semanticModesSeen.Count <= 1 && semanticHashesSeen.Count <= 1;
            var targetIdentityOk = targetIdentitiesSeen.Count <= 1;
            var parityOk = exitCodeOk && semanticJsonOk && targetIdentityOk;

            var mismatchReasons = new List<string>();
            if (!exitCodeOk) mismatchReasons.Add("exitCode differs across samples (" + string.Join(",", exitCodesSeen) + ")");
            if (!semanticJsonOk) mismatchReasons.Add("semantic JSON payload differs across transports/samples");
            if (!targetIdentityOk) mismatchReasons.Add("target identity differs across transports (" + string.Join(" vs ", targetIdentitiesSeen) + ")");

            var table = HubTelemetry.FormatSummaryTable(tableRows, 4096);
            if (format == "table")
            {
                return Task.FromResult(new CommandOutput
                {
                    ExitCode = 0,
                    RawOutput = CliOutputGuard.EnforceForCurrentHost(table, env.ScratchDir, "bench", "START_CLI_OUTPUT_LIMIT", env.GetEnv)
                });
            }

            return Task.FromResult(new CommandOutput
            {
                ExitCode = 0,
                Payload = new
                {
                    ok = true,
                    verb = "bench",
                    dryRun = false,
                    cli = product.Id,
                    runs,
                    args = cliArgs,
                    compare = transports,
                    durationMs = Math.Round(benchSw.Elapsed.TotalMilliseconds, 2),
                    speedup,
                    speedupVsDirect,
                    parityOk,
                    parity = new
                    {
                        ok = parityOk,
                        exitCodeOk,
                        semanticJsonOk,
                        targetIdentityOk,
                        targetIdentities = transportIdentities,
                        mismatchReason = mismatchReasons.Count > 0 ? string.Join("; ", mismatchReasons) : null
                    },
                    table,
                    results = report
                }
            });
        }

        private static CommandOutput BuildTelemetrySummary(HubEnvironment env, string cliFilter, string format)
        {
            var entries = HubTelemetry.ReadEntries(env, cliFilter);
            var rows = HubTelemetry.Summarize(entries);
            var table = HubTelemetry.FormatSummaryTable(rows, 7000);

            if (format == "table")
            {
                return new CommandOutput
                {
                    ExitCode = 0,
                    RawOutput = CliOutputGuard.EnforceForCurrentHost(table, env.ScratchDir, "bench", "START_CLI_OUTPUT_LIMIT", env.GetEnv)
                };
            }

            var cappedRows = rows.Take(40).Select(r => new
            {
                cli = r.Cli,
                verb = r.Verb,
                transport = r.Transport,
                count = r.Count,
                okPct = r.OkPct,
                p50Ms = r.P50Ms,
                p95Ms = r.P95Ms,
                avgConnectMs = r.AvgConnectMs,
                avgQueueMs = r.AvgQueueMs,
                avgExecMs = r.AvgExecMs
            }).ToArray();

            return new CommandOutput
            {
                ExitCode = 0,
                Payload = new
                {
                    ok = true,
                    verb = "bench",
                    mode = "telemetry",
                    cliFilter = string.IsNullOrWhiteSpace(cliFilter) ? null : cliFilter,
                    logFiles = HubTelemetry.ListLogFiles(env).Length,
                    totalCalls = entries.Count,
                    groupCount = rows.Count,
                    rows = cappedRows,
                    table
                }
            };
        }

        private static string NormalizeBenchTransport(string raw)
        {
            var t = (raw ?? string.Empty).Trim().ToLowerInvariant();
            switch (t)
            {
                case "direct-exe":
                case "direct":
                case "exe":
                    return "direct-exe";
                case "shim-ps1":
                case "ps1":
                    return "shim-ps1";
                case "shim":
                    return "shim";
                case "daemon":
                    return "daemon";
                default:
                    return null;
            }
        }

        private static string ResolveTransportKind(string requestedKey, McpServer.CliLaunchSpec spec)
        {
            if (requestedKey == "direct-exe") return "direct-exe";
            if (requestedKey == "shim-ps1") return "shim-ps1";
            if (spec == null) return requestedKey;
            if (spec.IsDirectExe) return "direct-exe";
            if (string.Equals(spec.FileName, "pwsh", StringComparison.OrdinalIgnoreCase)) return "shim-ps1";
            if (string.Equals(spec.FileName, "cmd.exe", StringComparison.OrdinalIgnoreCase)) return "shim-cmd";
            return "process";
        }

        private sealed class BenchParityDigest
        {
            public bool IsJson { get; set; }
            public string SemanticHash { get; set; }
            public Dictionary<string, string> TargetIdentity { get; set; }
            public string TargetIdentitySignature { get; set; }
        }

        private static readonly HashSet<string> BenchVolatileJsonKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "durationMs", "elapsedMs", "uptimeMs", "idleRemainingMs", "requestsServed",
            "requestId", "timestamp", "generatedAt", "connectMs", "queueMs", "execMs",
            "totalMs", "warm", "transport", "daemonPid", "cliPid", "pid", "from"
        };

        private static readonly string[] BenchTargetIdentityKeys = new[]
        {
            "workerMajor", "portalPid", "project", "projectPath", "document",
            "drawing", "domain", "version", "session", "target", "pipe"
        };

        private static BenchParityDigest InspectBenchOutputParity(string stdout)
        {
            var trimmed = (stdout ?? string.Empty).Trim();
            var identity = new Dictionary<string, string>(StringComparer.Ordinal);
            if ((trimmed.StartsWith("{") && trimmed.EndsWith("}")) || (trimmed.StartsWith("[") && trimmed.EndsWith("]")))
            {
                try
                {
                    using (var doc = JsonDocument.Parse(trimmed))
                    {
                        ExtractBenchTargetIdentity(doc.RootElement, identity);
                        var sb = new StringBuilder(256);
                        WriteCanonicalJsonForParity(doc.RootElement, sb);
                        var hash = HubCommands.ComputeSha256Hex(Encoding.UTF8.GetBytes(sb.ToString())).Substring(0, 12);
                        var sig = identity.Count == 0
                            ? string.Empty
                            : string.Join("|", identity.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value));
                        return new BenchParityDigest
                        {
                            IsJson = true,
                            SemanticHash = hash,
                            TargetIdentity = identity,
                            TargetIdentitySignature = sig
                        };
                    }
                }
                catch { }
            }

            return new BenchParityDigest
            {
                IsJson = false,
                SemanticHash = HubCommands.ComputeSha256Hex(Encoding.UTF8.GetBytes(trimmed)).Substring(0, 12),
                TargetIdentity = identity,
                TargetIdentitySignature = string.Empty
            };
        }

        private static void ExtractBenchTargetIdentity(JsonElement elem, Dictionary<string, string> identity)
        {
            if (elem.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in elem.EnumerateObject())
                {
                    foreach (var key in BenchTargetIdentityKeys)
                    {
                        if (string.Equals(prop.Name, key, StringComparison.OrdinalIgnoreCase) &&
                            prop.Value.ValueKind != JsonValueKind.Null &&
                            prop.Value.ValueKind != JsonValueKind.Undefined)
                        {
                            var valStr = prop.Value.ValueKind == JsonValueKind.String
                                ? prop.Value.GetString()
                                : prop.Value.GetRawText();
                            if (!string.IsNullOrWhiteSpace(valStr) && !identity.ContainsKey(key))
                                identity[key] = valStr.Trim();
                        }
                    }

                    if (prop.Value.ValueKind == JsonValueKind.Object || prop.Value.ValueKind == JsonValueKind.Array)
                        ExtractBenchTargetIdentity(prop.Value, identity);
                }
            }
            else if (elem.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in elem.EnumerateArray())
                    ExtractBenchTargetIdentity(item, identity);
            }
        }

        private static void WriteCanonicalJsonForParity(JsonElement elem, StringBuilder sb)
        {
            switch (elem.ValueKind)
            {
                case JsonValueKind.Object:
                    sb.Append('{');
                    var props = elem.EnumerateObject()
                        .Where(p => !BenchVolatileJsonKeys.Contains(p.Name))
                        .OrderBy(p => p.Name, StringComparer.Ordinal)
                        .ToArray();
                    for (var i = 0; i < props.Length; i++)
                    {
                        if (i > 0) sb.Append(',');
                        sb.Append(JsonSerializer.Serialize(props[i].Name));
                        sb.Append(':');
                        WriteCanonicalJsonForParity(props[i].Value, sb);
                    }
                    sb.Append('}');
                    break;

                case JsonValueKind.Array:
                    sb.Append('[');
                    var idx = 0;
                    foreach (var item in elem.EnumerateArray())
                    {
                        if (idx > 0) sb.Append(',');
                        WriteCanonicalJsonForParity(item, sb);
                        idx++;
                    }
                    sb.Append(']');
                    break;

                default:
                    sb.Append(elem.GetRawText());
                    break;
            }
        }

        private static (double Min, double Median, double P50, double P95, double Max, double Mean) ComputeStats(List<double> values)
        {
            if (values == null || values.Count == 0) return (0, 0, 0, 0, 0, 0);
            var sorted = values.OrderBy(v => v).ToArray();
            var min = sorted[0];
            var max = sorted[sorted.Length - 1];
            var p50 = HubTelemetry.ComputePercentile(sorted, 50);
            var p95 = HubTelemetry.ComputePercentile(sorted, 95);
            var mean = Math.Round(sorted.Average(), 2);
            return (min, p50, p50, p95, max, mean);
        }

        private static string[] SplitCommandArgs(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<string>();
            var list = new List<string>();
            var sb = new StringBuilder();
            var inQuotes = false;
            for (var i = 0; i < raw.Length; i++)
            {
                var c = raw[i];
                if (c == '"') { inQuotes = !inQuotes; continue; }
                if (char.IsWhiteSpace(c) && !inQuotes)
                {
                    if (sb.Length > 0) { list.Add(sb.ToString()); sb.Clear(); }
                    continue;
                }
                sb.Append(c);
            }
            if (sb.Length > 0) list.Add(sb.ToString());
            return list.ToArray();
        }
    }
}
