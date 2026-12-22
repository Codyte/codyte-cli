using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Start.Cli
{
    internal sealed class HubTelemetryEntry
    {
        [JsonPropertyName("ts")]
        public string Ts { get; set; }

        [JsonPropertyName("cli")]
        public string Cli { get; set; }

        [JsonPropertyName("verb")]
        public string Verb { get; set; }

        [JsonPropertyName("transport")]
        public string Transport { get; set; }

        [JsonPropertyName("connectMs")]
        public long ConnectMs { get; set; }

        [JsonPropertyName("queueMs")]
        public long QueueMs { get; set; }

        [JsonPropertyName("execMs")]
        public long ExecMs { get; set; }

        [JsonPropertyName("ok")]
        public bool Ok { get; set; }

        [JsonPropertyName("errorCode")]
        public string ErrorCode { get; set; }
    }

    internal sealed class HubTelemetryGroupSummary
    {
        public string Cli { get; set; }
        public string Verb { get; set; }
        public string Transport { get; set; }
        public int Count { get; set; }
        public double OkPct { get; set; }
        public double P50Ms { get; set; }
        public double P95Ms { get; set; }
        public double AvgConnectMs { get; set; }
        public double AvgQueueMs { get; set; }
        public double AvgExecMs { get; set; }
    }

    internal static class HubTelemetry
    {
        public const long DefaultMaxFileBytes = 2L * 1024L * 1024L;
        public const int DefaultMaxFiles = 3;
        private const string ActiveFileName = "codyte-calls.jsonl";
        private static readonly object WriteLock = new object();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };

        public static string ResolveTelemetryDir(HubEnvironment env)
        {
            var root = (env != null && !string.IsNullOrWhiteSpace(env.InstallRoot))
                ? env.InstallRoot
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "START-CLI");
            return Path.Combine(root, "telemetry");
        }

        public static string ResolveActiveLogPath(HubEnvironment env)
        {
            return Path.Combine(ResolveTelemetryDir(env), ActiveFileName);
        }

        public static string ResolveArchiveLogPath(string dir, int index)
        {
            return Path.Combine(dir, "codyte-calls." + index.ToString(CultureInfo.InvariantCulture) + ".jsonl");
        }

        public static string ExtractVerb(string[] args)
        {
            if (args == null || args.Length == 0) return "(none)";
            foreach (var raw in args)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var tok = raw.Trim();
                if (tok.StartsWith("-", StringComparison.Ordinal)) continue;
                return tok.Length > 64 ? tok.Substring(0, 64) : tok;
            }
            var first = args[0]?.Trim();
            if (string.IsNullOrEmpty(first)) return "(none)";
            return first.Length > 64 ? first.Substring(0, 64) : first;
        }

        public static void AppendFromCall(
            HubEnvironment env,
            string cli,
            string[] cliArgs,
            string transport,
            long? connectMs,
            long? queueMs,
            long? execMs,
            long fallbackDurationMs,
            bool ok,
            int exitCode,
            bool timedOut,
            string errorCode)
        {
            if (transport != "daemon" && transport != "process")
                return;

            var code = ok
                ? null
                : (!string.IsNullOrWhiteSpace(errorCode)
                    ? errorCode
                    : (timedOut ? "TIMEOUT" : "EXIT_" + exitCode.ToString(CultureInfo.InvariantCulture)));

            Append(
                env,
                new HubTelemetryEntry
                {
                    Ts = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                    Cli = cli ?? string.Empty,
                    Verb = ExtractVerb(cliArgs),
                    Transport = transport,
                    ConnectMs = Math.Max(0L, connectMs ?? 0L),
                    QueueMs = Math.Max(0L, queueMs ?? 0L),
                    ExecMs = Math.Max(0L, execMs ?? fallbackDurationMs),
                    Ok = ok,
                    ErrorCode = code
                });
        }

        public static void Append(
            HubEnvironment env,
            HubTelemetryEntry entry,
            long maxFileBytes = DefaultMaxFileBytes,
            int maxFiles = DefaultMaxFiles)
        {
            if (entry == null) return;
            try
            {
                if (maxFileBytes <= 0) maxFileBytes = DefaultMaxFileBytes;
                if (maxFiles < 1) maxFiles = 1;

                var dir = ResolveTelemetryDir(env);
                var activePath = Path.Combine(dir, ActiveFileName);
                var line = JsonSerializer.Serialize(entry, JsonOpts) + "\n";
                var lineBytes = Utf8NoBom.GetBytes(line);

                lock (WriteLock)
                {
                    Directory.CreateDirectory(dir);
                    if (File.Exists(activePath))
                    {
                        var info = new FileInfo(activePath);
                        if (info.Length > 0 && info.Length + lineBytes.Length > maxFileBytes)
                        {
                            RotateLocked(dir, activePath, maxFiles);
                        }
                    }

                    using (var fs = new FileStream(activePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                    {
                        fs.Write(lineBytes, 0, lineBytes.Length);
                        fs.Flush();
                    }
                }
            }
            catch
            {
                // Telemetry is strictly best-effort and must never fail CLI invocations.
            }
        }

        private static void RotateLocked(string dir, string activePath, int maxFiles)
        {
            if (maxFiles <= 1)
            {
                File.WriteAllBytes(activePath, Array.Empty<byte>());
                return;
            }

            var maxArchive = maxFiles - 1;
            var oldest = ResolveArchiveLogPath(dir, maxArchive);
            if (File.Exists(oldest))
                File.Delete(oldest);

            for (var i = maxArchive - 1; i >= 1; i--)
            {
                var src = ResolveArchiveLogPath(dir, i);
                var dst = ResolveArchiveLogPath(dir, i + 1);
                if (File.Exists(src))
                    File.Move(src, dst, overwrite: true);
            }

            if (File.Exists(activePath))
                File.Move(activePath, ResolveArchiveLogPath(dir, 1), overwrite: true);
        }

        public static string[] ListLogFiles(HubEnvironment env, int maxFiles = DefaultMaxFiles)
        {
            var dir = ResolveTelemetryDir(env);
            if (!Directory.Exists(dir)) return Array.Empty<string>();
            var files = new List<string>();
            for (var i = Math.Max(0, maxFiles - 1); i >= 1; i--)
            {
                var arch = ResolveArchiveLogPath(dir, i);
                if (File.Exists(arch)) files.Add(arch);
            }
            var active = Path.Combine(dir, ActiveFileName);
            if (File.Exists(active)) files.Add(active);
            return files.ToArray();
        }

        public static List<HubTelemetryEntry> ReadEntries(HubEnvironment env, string cliFilter = null, int maxEntries = 10000)
        {
            var result = new List<HubTelemetryEntry>();
            var files = ListLogFiles(env);
            foreach (var file in files)
            {
                try
                {
                    using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var sr = new StreamReader(fs, Encoding.UTF8))
                    {
                        string line;
                        while ((line = sr.ReadLine()) != null)
                        {
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            try
                            {
                                var entry = JsonSerializer.Deserialize<HubTelemetryEntry>(line, JsonOpts);
                                if (entry == null) continue;
                                if (!string.IsNullOrWhiteSpace(cliFilter) &&
                                    !string.Equals(entry.Cli, cliFilter, StringComparison.OrdinalIgnoreCase))
                                {
                                    continue;
                                }
                                result.Add(entry);
                            }
                            catch { }
                        }
                    }
                }
                catch { }
            }

            if (maxEntries > 0 && result.Count > maxEntries)
                result = result.Skip(result.Count - maxEntries).ToList();
            return result;
        }

        public static double ComputePercentile(IList<double> sortedValues, double percentile)
        {
            if (sortedValues == null || sortedValues.Count == 0) return 0.0;
            if (sortedValues.Count == 1) return Math.Round(sortedValues[0], 2);
            var rank = (percentile / 100.0) * (sortedValues.Count - 1);
            var lower = (int)Math.Floor(rank);
            var upper = (int)Math.Ceiling(rank);
            if (lower == upper) return Math.Round(sortedValues[lower], 2);
            var weight = rank - lower;
            return Math.Round(sortedValues[lower] + weight * (sortedValues[upper] - sortedValues[lower]), 2);
        }

        public static List<HubTelemetryGroupSummary> Summarize(IEnumerable<HubTelemetryEntry> entries)
        {
            return (entries ?? Enumerable.Empty<HubTelemetryEntry>())
                .GroupBy(e => (
                    Cli: (e.Cli ?? string.Empty).ToLowerInvariant(),
                    Verb: (e.Verb ?? "(none)").ToLowerInvariant(),
                    Transport: (e.Transport ?? "unknown").ToLowerInvariant()))
                .Select(g =>
                {
                    var items = g.ToList();
                    var totals = items
                        .Select(x => (double)(x.ConnectMs + x.QueueMs + x.ExecMs))
                        .OrderBy(v => v)
                        .ToList();
                    var okCount = items.Count(x => x.Ok);
                    return new HubTelemetryGroupSummary
                    {
                        Cli = g.Key.Cli,
                        Verb = g.Key.Verb,
                        Transport = g.Key.Transport,
                        Count = items.Count,
                        OkPct = Math.Round((okCount * 100.0) / items.Count, 1),
                        P50Ms = ComputePercentile(totals, 50),
                        P95Ms = ComputePercentile(totals, 95),
                        AvgConnectMs = Math.Round(items.Average(x => x.ConnectMs), 1),
                        AvgQueueMs = Math.Round(items.Average(x => x.QueueMs), 1),
                        AvgExecMs = Math.Round(items.Average(x => x.ExecMs), 1)
                    };
                })
                .OrderByDescending(s => s.Count)
                .ThenBy(s => s.Cli, StringComparer.Ordinal)
                .ThenBy(s => s.Verb, StringComparer.Ordinal)
                .ToList();
        }

        public static string FormatSummaryTable(IList<HubTelemetryGroupSummary> rows, int maxBytes = 8192)
        {
            var sb = new StringBuilder();
            sb.AppendLine("CLI      | VERB                 | TRANSPORT |   N |   OK% |  p50 ms |  p95 ms");
            sb.AppendLine("---------+----------------------+-----------+-----+-------+---------+--------");
            if (rows == null || rows.Count == 0)
            {
                sb.AppendLine("(no telemetry entries recorded yet)");
                return sb.ToString().TrimEnd();
            }

            foreach (var r in rows)
            {
                var cli = Trunc(r.Cli, 8).PadRight(8);
                var verb = Trunc(r.Verb, 20).PadRight(20);
                var tr = Trunc(r.Transport, 9).PadRight(9);
                var line = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} | {1} | {2} | {3,3} | {4,5:0.0} | {5,7:0.0} | {6,7:0.0}",
                    cli, verb, tr, r.Count, r.OkPct, r.P50Ms, r.P95Ms);
                if (Utf8NoBom.GetByteCount(sb.ToString()) + Utf8NoBom.GetByteCount(line) + 32 > maxBytes)
                {
                    sb.AppendLine("... (truncated to fit output cap)");
                    break;
                }
                sb.AppendLine(line);
            }
            return sb.ToString().TrimEnd();
        }

        private static string Trunc(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Length <= max ? s : s.Substring(0, max - 1) + "~";
        }
    }
}
