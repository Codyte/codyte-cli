// ====================== BEGIN NAV INDEX ======================
// NAV INDEX — auto-generated symbol map (refresh via the navindex skill: https://github.com/Codyte/navindex)
//   L38      44B  class TraceRunner
//   L40     800B  class DisciplineTraceResult
//   L56     269B  class TraceCapabilitySet
//   L63     4.4K  .ExecuteProjTrace
//   L179    3.6K  .ExecuteSimpleTraceDiscipline
//   L281    5.2K  .DetectTraceCapabilities
//   L395    1.1K  .CollectTraceRoots
//   L424    420B  .FindFirstMatchingFile
//   L437    655B  .FindFirstExtensionFile
//   L455    719B  .FindWinccXmlDir
//   L476    8.6K  .ParseTraceMatches
//   L624    974B  .FormatMatchItem
//   L644    290B  .TruncateInline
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
    internal static class TraceRunner
    {
        internal sealed class DisciplineTraceResult
        {
            public string Discipline { get; set; }
            public string Cli { get; set; }
            public string Adapter { get; set; }
            public string Verb { get; set; }
            public string[] PlannedArgs { get; set; } = Array.Empty<string>();
            public bool Available { get; set; }
            public string Status { get; set; } // "ok" | "not-installed" | "unavailable" | "offline" | "blocked"
            public string ErrorCode { get; set; }
            public int MatchCount { get; set; }
            public List<string> Matches { get; set; } = new List<string>();
            public List<string> Unresolved { get; set; } = new List<string>();
            public string Error { get; set; }
        }

        internal sealed class TraceCapabilitySet
        {
            public bool Probed { get; set; }
            public HashSet<string> Verbs { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public string Source { get; set; }
        }

        internal static DisciplineTraceResult ExecuteProjTrace(
            HubEnvironment env,
            McpServer.CliLaunchSpec launch,
            bool allowed,
            string blockReason,
            string verb,
            string unavailableReason,
            string[] cliArgs,
            string workDir,
            string tag,
            string resolvedDb,
            string[] approvedSources,
            ref string approvedSourcesMode)
        {
            if (!allowed)
            {
                return new DisciplineTraceResult
                {
                    Discipline = "docs",
                    Cli = "proj",
                    Adapter = "proj",
                    Verb = verb,
                    Available = launch != null,
                    Status = "blocked",
                    ErrorCode = "PROFILE_CLI_NOT_ALLOWED",
                    Error = blockReason
                };
            }
            if (launch == null)
            {
                return new DisciplineTraceResult
                {
                    Discipline = "docs",
                    Cli = "proj",
                    Adapter = "proj",
                    Available = false,
                    Status = "not-installed"
                };
            }
            if (!string.IsNullOrWhiteSpace(unavailableReason) || cliArgs == null || cliArgs.Length == 0)
            {
                return new DisciplineTraceResult
                {
                    Discipline = "docs",
                    Cli = "proj",
                    Adapter = "proj",
                    Verb = verb,
                    Available = false,
                    Status = "unavailable",
                    Error = unavailableReason ?? "Proj trace adapter unavailable."
                };
            }

            try
            {
                var fullArgs = launch.PrefixArgs.Concat(cliArgs).ToArray();
                var pr = env.RunProcess(launch.FileName, fullArgs, workDir);

                if (pr != null && pr.ExitCode != 0 && approvedSources != null && approvedSources.Length > 0 &&
                    ((pr.StdErr ?? string.Empty).Contains("unrecognized arguments", StringComparison.OrdinalIgnoreCase) ||
                     (pr.StdErr ?? string.Empty).Contains("--sources", StringComparison.OrdinalIgnoreCase)))
                {
                    var fallbackList = new List<string> { verb ?? "tag", tag };
                    if (!string.IsNullOrWhiteSpace(resolvedDb))
                    {
                        fallbackList.Add("--db");
                        fallbackList.Add(resolvedDb);
                    }
                    pr = env.RunProcess(launch.FileName, launch.PrefixArgs.Concat(fallbackList).ToArray(), workDir);
                    approvedSourcesMode = "hub-filtered";
                }

                if (pr == null || pr.ExitCode != 0)
                {
                    var errText = string.IsNullOrWhiteSpace(pr?.StdErr)
                        ? (string.IsNullOrWhiteSpace(pr?.StdOut) ? "exit code " + (pr?.ExitCode ?? -1) : TruncateInline(pr.StdOut.Trim(), 160))
                        : TruncateInline(pr.StdErr.Trim(), 160);
                    return new DisciplineTraceResult
                    {
                        Discipline = "docs",
                        Cli = "proj",
                        Adapter = "proj",
                        Verb = verb,
                        Available = true,
                        Status = "offline",
                        Error = errText
                    };
                }

                var result = new DisciplineTraceResult
                {
                    Discipline = "docs",
                    Cli = "proj",
                    Adapter = "proj",
                    Verb = verb,
                    Available = true,
                    Status = "ok"
                };
                ParseTraceMatches(pr.StdOut, result, tagFilter: null, approvedSources: approvedSourcesMode == "hub-filtered" ? approvedSources : null);
                return result;
            }
            catch (Exception ex)
            {
                return new DisciplineTraceResult
                {
                    Discipline = "docs",
                    Cli = "proj",
                    Adapter = "proj",
                    Verb = verb,
                    Available = true,
                    Status = "offline",
                    Error = TruncateInline(ex.Message, 160)
                };
            }
        }

        internal static DisciplineTraceResult ExecuteSimpleTraceDiscipline(
            HubEnvironment env,
            string discipline,
            string cli,
            string adapter,
            McpServer.CliLaunchSpec launch,
            bool allowed,
            string blockReason,
            string verb,
            string unavailableReason,
            string[] cliArgs,
            string workDir,
            string tagFilter)
        {
            if (!allowed)
            {
                return new DisciplineTraceResult
                {
                    Discipline = discipline,
                    Cli = cli,
                    Adapter = adapter,
                    Verb = verb,
                    Available = launch != null,
                    Status = "blocked",
                    ErrorCode = "PROFILE_CLI_NOT_ALLOWED",
                    Error = blockReason
                };
            }
            if (launch == null)
            {
                return new DisciplineTraceResult
                {
                    Discipline = discipline,
                    Cli = cli,
                    Adapter = adapter,
                    Available = false,
                    Status = "not-installed"
                };
            }
            if (!string.IsNullOrWhiteSpace(unavailableReason) || cliArgs == null || cliArgs.Length == 0)
            {
                return new DisciplineTraceResult
                {
                    Discipline = discipline,
                    Cli = cli,
                    Adapter = adapter,
                    Verb = verb,
                    Available = false,
                    Status = "unavailable",
                    Error = unavailableReason ?? "Adapter unavailable."
                };
            }

            try
            {
                var fullArgs = launch.PrefixArgs.Concat(cliArgs).ToArray();
                var pr = env.RunProcess(launch.FileName, fullArgs, workDir);
                if (pr == null || pr.ExitCode != 0)
                {
                    var errText = string.IsNullOrWhiteSpace(pr?.StdErr)
                        ? (string.IsNullOrWhiteSpace(pr?.StdOut) ? "exit code " + (pr?.ExitCode ?? -1) : TruncateInline(pr.StdOut.Trim(), 160))
                        : TruncateInline(pr.StdErr.Trim(), 160);
                    return new DisciplineTraceResult
                    {
                        Discipline = discipline,
                        Cli = cli,
                        Adapter = adapter,
                        Verb = verb,
                        Available = true,
                        Status = "offline",
                        Error = errText
                    };
                }

                var result = new DisciplineTraceResult
                {
                    Discipline = discipline,
                    Cli = cli,
                    Adapter = adapter,
                    Verb = verb,
                    Available = true,
                    Status = "ok"
                };

                ParseTraceMatches(pr.StdOut, result, tagFilter: tagFilter, approvedSources: null);
                return result;
            }
            catch (Exception ex)
            {
                return new DisciplineTraceResult
                {
                    Discipline = discipline,
                    Cli = cli,
                    Adapter = adapter,
                    Verb = verb,
                    Available = true,
                    Status = "offline",
                    Error = TruncateInline(ex.Message, 160)
                };
            }
        }

        internal static TraceCapabilitySet DetectTraceCapabilities(
            HubEnvironment env,
            string cli,
            McpServer.CliLaunchSpec launch,
            bool allowProcessProbe)
        {
            var caps = new TraceCapabilitySet();
            if (launch == null) return caps;

            // 1. Static disk inspection (zero process spawn, safe in --dry-run).
            if (!string.IsNullOrWhiteSpace(launch.InstallDir))
            {
                var verbsMd = Path.Combine(launch.InstallDir, "docs", "VERBS.md");
                if (File.Exists(verbsMd))
                {
                    try
                    {
                        var text = File.ReadAllText(verbsMd, Encoding.UTF8);
                        foreach (Match m in Regex.Matches(text, @"(?m)^(?:#+\s*|- )`([a-z0-9\-]+)\b"))
                            caps.Verbs.Add(m.Groups[1].Value);
                        if (caps.Verbs.Count > 0)
                        {
                            caps.Probed = true;
                            caps.Source = "docs/VERBS.md";
                            return caps;
                        }
                    }
                    catch { }
                }

                var skillMd = Path.Combine(launch.InstallDir, "SKILL.md");
                if (File.Exists(skillMd))
                {
                    try
                    {
                        var text = File.ReadAllText(skillMd, Encoding.UTF8);
                        foreach (var known in new[] { "trace-index", "hmi-property-report", "xref", "index-query", "tag", "search", "trace", "where" })
                        {
                            if (text.Contains(known, StringComparison.OrdinalIgnoreCase))
                                caps.Verbs.Add(known);
                        }
                        if (caps.Verbs.Count > 0)
                        {
                            caps.Probed = true;
                            caps.Source = "SKILL.md";
                            return caps;
                        }
                    }
                    catch { }
                }
            }

            if (!allowProcessProbe)
                return caps;

            // 2. Live capability probe (`capabilities` for tia/elipse, `help --json` for proj/cad).
            try
            {
                var probeArgs = (cli == "tia" || cli == "elipse")
                    ? new[] { "capabilities", "--json" }
                    : new[] { "help", "--json" };
                var pr = env.RunProcess(launch.FileName, launch.PrefixArgs.Concat(probeArgs).ToArray(), Directory.GetCurrentDirectory());
                if (pr != null && pr.ExitCode == 0 && !string.IsNullOrWhiteSpace(pr.StdOut))
                {
                    var trimmed = pr.StdOut.Trim();
                    if (trimmed.StartsWith("{"))
                    {
                        using (var doc = JsonDocument.Parse(trimmed))
                        {
                            var root = doc.RootElement;
                            if (root.TryGetProperty("verbs", out var verbsProp) && verbsProp.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var item in verbsProp.EnumerateArray())
                                {
                                    if (item.ValueKind == JsonValueKind.String)
                                    {
                                        var v = item.GetString();
                                        if (!string.IsNullOrWhiteSpace(v)) caps.Verbs.Add(v.Trim());
                                    }
                                    else if (item.ValueKind == JsonValueKind.Object)
                                    {
                                        foreach (var k in new[] { "verb", "name", "id" })
                                        {
                                            if (item.TryGetProperty(k, out var vp) && vp.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(vp.GetString()))
                                            {
                                                caps.Verbs.Add(vp.GetString().Trim());
                                                break;
                                            }
                                        }
                                    }
                                }
                            }
                            if (root.TryGetProperty("ring0Verbs", out var r0Prop) && r0Prop.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var item in r0Prop.EnumerateArray())
                                {
                                    if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                                        caps.Verbs.Add(item.GetString().Trim());
                                }
                            }
                            if (caps.Verbs.Count > 0)
                            {
                                caps.Probed = true;
                                caps.Source = string.Join(" ", probeArgs);
                            }
                        }
                    }
                }
            }
            catch { }

            return caps;
        }

        internal static List<string> CollectTraceRoots(string workDir, string profilePath, string[] docRoots)
        {
            var roots = new List<string>();
            void AddRoot(string d)
            {
                if (string.IsNullOrWhiteSpace(d)) return;
                try
                {
                    var full = Path.GetFullPath(d);
                    if (Directory.Exists(full) && !roots.Any(x => string.Equals(x, full, StringComparison.OrdinalIgnoreCase)))
                        roots.Add(full);
                }
                catch { }
            }

            AddRoot(workDir);
            if (docRoots != null && !string.IsNullOrWhiteSpace(profilePath))
            {
                var profileBase = Path.GetDirectoryName(profilePath) ?? workDir;
                foreach (var dr in docRoots)
                {
                    if (string.IsNullOrWhiteSpace(dr)) continue;
                    var resolved = Path.IsPathRooted(dr) ? dr : Path.Combine(profileBase, dr);
                    AddRoot(resolved);
                }
            }
            return roots;
        }

        internal static string FindFirstMatchingFile(IEnumerable<string> roots, string[] fileNames)
        {
            foreach (var r in roots)
            {
                foreach (var name in fileNames)
                {
                    var candidate = Path.Combine(r, name);
                    if (File.Exists(candidate)) return candidate;
                }
            }
            return null;
        }

        internal static string FindFirstExtensionFile(IEnumerable<string> roots, string[] extensions)
        {
            foreach (var r in roots)
            {
                try
                {
                    foreach (var file in Directory.EnumerateFiles(r, "*.*", SearchOption.TopDirectoryOnly))
                    {
                        var ext = Path.GetExtension(file);
                        if (extensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase)))
                            return file;
                    }
                }
                catch { }
            }
            return null;
        }

        internal static string FindWinccXmlDir(IEnumerable<string> roots)
        {
            foreach (var r in roots)
            {
                foreach (var subName in new[] { "screens", "hmi", "wincc", "xml" })
                {
                    var sub = Path.Combine(r, subName);
                    if (Directory.Exists(sub))
                    {
                        try
                        {
                            if (Directory.EnumerateFiles(sub, "*.xml", SearchOption.TopDirectoryOnly).Any())
                                return sub;
                        }
                        catch { }
                    }
                }
            }
            return null;
        }

        private static void ParseTraceMatches(string stdout, DisciplineTraceResult result, string tagFilter = null, string[] approvedSources = null)
        {
            var trimmed = (stdout ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(trimmed))
                return;

            const int MaxMatches = 6;
            const int MaxItemChars = 160;

            bool MatchesApprovedSources(string candidateText)
            {
                if (approvedSources == null || approvedSources.Length == 0) return true;
                if (string.IsNullOrWhiteSpace(candidateText)) return false;
                return approvedSources.Any(src => candidateText.Contains(src, StringComparison.OrdinalIgnoreCase));
            }

            bool MatchesTagFilter(JsonElement item)
            {
                if (string.IsNullOrWhiteSpace(tagFilter)) return true;
                return item.GetRawText().Contains(tagFilter, StringComparison.OrdinalIgnoreCase);
            }

            if ((trimmed.StartsWith("{") && trimmed.EndsWith("}")) || (trimmed.StartsWith("[") && trimmed.EndsWith("]")))
            {
                try
                {
                    using (var doc = JsonDocument.Parse(trimmed))
                    {
                        var root = doc.RootElement;
                        if (root.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in root.EnumerateArray())
                            {
                                if (!MatchesTagFilter(item) || !MatchesApprovedSources(item.GetRawText())) continue;
                                result.MatchCount++;
                                if (result.Matches.Count < MaxMatches)
                                    result.Matches.Add(TruncateInline(FormatMatchItem(item), MaxItemChars));
                            }
                            return;
                        }

                        if (root.ValueKind == JsonValueKind.Object)
                        {
                            // Unwrap Proj-CLI emit_json("tag", data) envelope if present
                            var body = (root.TryGetProperty("data", out var dataProp) && dataProp.ValueKind == JsonValueKind.Object)
                                ? dataProp
                                : root;

                            if (body.TryGetProperty("unresolved", out var unres) && unres.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var u in unres.EnumerateArray().Take(5))
                                {
                                    var rawU = u.ValueKind == JsonValueKind.String ? u.GetString() : u.GetRawText();
                                    if (string.IsNullOrWhiteSpace(tagFilter) || (rawU != null && rawU.Contains(tagFilter, StringComparison.OrdinalIgnoreCase)))
                                        result.Unresolved.Add(TruncateInline(rawU, MaxItemChars));
                                }
                            }
                            if (body.TryGetProperty("unresolvedRefs", out var unresRefs) && unresRefs.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var u in unresRefs.EnumerateArray().Take(5))
                                {
                                    var rawU = u.ValueKind == JsonValueKind.String ? u.GetString() : u.GetRawText();
                                    if (string.IsNullOrWhiteSpace(tagFilter) || (rawU != null && rawU.Contains(tagFilter, StringComparison.OrdinalIgnoreCase)))
                                        result.Unresolved.Add(TruncateInline(rawU, MaxItemChars));
                                }
                            }
                            if (body.TryGetProperty("brokenLinks", out var bl) && bl.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var b in bl.EnumerateArray().Take(5))
                                    result.Unresolved.Add(TruncateInline(b.ValueKind == JsonValueKind.String ? b.GetString() : b.GetRawText(), MaxItemChars));
                            }

                            // Proj `tag` shape: data.documents[].matches
                            if (body.TryGetProperty("documents", out var docsArr) && docsArr.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var docItem in docsArr.EnumerateArray())
                                {
                                    var docPath = docItem.TryGetProperty("rel_path", out var rp) && rp.ValueKind == JsonValueKind.String ? rp.GetString() : string.Empty;
                                    var docCode = docItem.TryGetProperty("doc_code", out var dc) && dc.ValueKind == JsonValueKind.String ? dc.GetString() : string.Empty;
                                    if (!MatchesApprovedSources(docPath + " " + docCode)) continue;

                                    if (docItem.TryGetProperty("matches", out var mArr) && mArr.ValueKind == JsonValueKind.Array && mArr.GetArrayLength() > 0)
                                    {
                                        foreach (var m in mArr.EnumerateArray())
                                        {
                                            result.MatchCount++;
                                            if (result.Matches.Count < MaxMatches)
                                                result.Matches.Add(TruncateInline((string.IsNullOrEmpty(docPath) ? docCode : docPath) + " | " + FormatMatchItem(m), MaxItemChars));
                                        }
                                    }
                                    else
                                    {
                                        result.MatchCount++;
                                        if (result.Matches.Count < MaxMatches)
                                            result.Matches.Add(TruncateInline(FormatMatchItem(docItem), MaxItemChars));
                                    }
                                }
                                return;
                            }

                            var arrayKeys = new[] { "matches", "hits", "bindings", "nodes", "items", "results", "records", "evidence", "tags", "blocks", "entities" };
                            foreach (var key in arrayKeys)
                            {
                                if (body.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                                {
                                    foreach (var item in arr.EnumerateArray())
                                    {
                                        if (!MatchesTagFilter(item) || !MatchesApprovedSources(item.GetRawText())) continue;
                                        result.MatchCount++;
                                        if (result.Matches.Count < MaxMatches)
                                            result.Matches.Add(TruncateInline(FormatMatchItem(item), MaxItemChars));
                                    }
                                    return;
                                }
                            }

                            if (body.TryGetProperty("count", out var cnt) && cnt.ValueKind == JsonValueKind.Number && cnt.TryGetInt32(out var n))
                            {
                                result.MatchCount = n;
                                if (n > 0)
                                    result.Matches.Add(TruncateInline(trimmed, MaxItemChars));
                                return;
                            }

                            if (body.TryGetProperty("found", out var foundProp) && foundProp.ValueKind == JsonValueKind.True)
                            {
                                result.MatchCount = 1;
                                result.Matches.Add(TruncateInline(trimmed, MaxItemChars));
                            }
                            return;
                        }
                    }
                }
                catch { }
            }

            // Plain text fallback: each non-empty line is a match.
            var lines = trimmed.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var l in lines)
            {
                if (!string.IsNullOrWhiteSpace(tagFilter) && !l.Contains(tagFilter, StringComparison.OrdinalIgnoreCase)) continue;
                if (!MatchesApprovedSources(l)) continue;
                result.MatchCount++;
                if (result.Matches.Count < MaxMatches)
                    result.Matches.Add(TruncateInline(l.Trim(), MaxItemChars));
            }
        }

        private static string FormatMatchItem(JsonElement item)
        {
            if (item.ValueKind == JsonValueKind.String)
                return item.GetString() ?? string.Empty;
            if (item.ValueKind != JsonValueKind.Object)
                return item.GetRawText();

            var parts = new List<string>();
            foreach (var propName in new[] { "file", "source", "block", "tag", "name", "address", "page", "sheet", "line", "snippet" })
            {
                if (item.TryGetProperty(propName, out var v) && v.ValueKind != JsonValueKind.Null && v.ValueKind != JsonValueKind.Undefined)
                {
                    var s = v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText();
                    if (!string.IsNullOrWhiteSpace(s))
                        parts.Add(propName + "=" + s);
                }
            }
            return parts.Count > 0 ? string.Join(" | ", parts) : item.GetRawText();
        }

        internal static string TruncateInline(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= maxChars)
                return text ?? string.Empty;
            return text.Substring(0, Math.Max(0, maxChars - 3)) + "...";
        }
    }
}
