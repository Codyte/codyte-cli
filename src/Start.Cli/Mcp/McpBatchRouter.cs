using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Start.Cli.Kit;

namespace Start.Cli.Mcp
{
    internal static class McpBatchRouter
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static async Task<(string Text, bool IsError)> CallCliBatchAsync(HubEnvironment env, JsonElement argsElem)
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
                var cliRaw = McpCatalog.GetJsonString(item, "cli");
                var args = McpCatalog.GetJsonStringArray(item, "args");
                var cwd = McpCatalog.GetJsonString(item, "cwd");

                if (!McpCatalog.TryResolveCliTarget(cliRaw, out var canonical, out var product))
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

            var parallel = McpCatalog.GetJsonBool(argsElem, "parallel", true);
            var explicitAutoDaemon = McpCatalog.GetJsonNullableBool(argsElem, "autoDaemon");
            var explicitMax = McpCatalog.GetJsonInt(argsElem, "maxBytes", 0);
            var maxBytes = explicitMax > 0
                ? explicitMax
                : McpCatalog.ResolveMcpHostMaxBytes(env, McpCatalog.DefaultAntigravityBatchMaxBytes);

            var cliCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in specs)
            {
                cliCounts.TryGetValue(s.CanonicalCli, out var count);
                cliCounts[s.CanonicalCli] = count + 1;
            }

            bool ShouldAutoDaemon(string canonicalCli)
            {
                if (explicitAutoDaemon.HasValue)
                    return explicitAutoDaemon.Value;
                return cliCounts.TryGetValue(canonicalCli, out var c) && c >= 2;
            }

            var rawResults = new RawCallResult[totalCalls];
            foreach (var kv in invalidErrors)
                rawResults[kv.Key] = kv.Value;

            if (parallel)
            {
                // Distinct CLIs execute in parallel on thread-pool workers; same-CLI calls run sequentially in order (COM/Openness safe).
                var groups = specs.GroupBy(s => s.CanonicalCli, StringComparer.OrdinalIgnoreCase).ToArray();
                var tasks = groups.Select(grp => Task.Run(async () =>
                {
                    var autoDaemon = ShouldAutoDaemon(grp.Key);
                    foreach (var s in grp)
                    {
                        var r = await McpTransport.ExecuteSingleCliAsync(
                            env, s.CanonicalCli, s.Product, s.Args, s.Cwd, autoDaemon, McpTransport.DefaultTimeoutMs).ConfigureAwait(false);
                        r.Index = s.Index;
                        rawResults[s.Index] = r;
                    }
                })).ToArray();
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            else
            {
                foreach (var s in specs)
                {
                    var autoDaemon = ShouldAutoDaemon(s.CanonicalCli);
                    var r = await McpTransport.ExecuteSingleCliAsync(
                        env, s.CanonicalCli, s.Product, s.Args, s.Cwd, autoDaemon, McpTransport.DefaultTimeoutMs).ConfigureAwait(false);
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

            for (var pass = 0; pass < 8 && Utf8NoBom.GetByteCount(json) > maxBytes; pass++)
            {
                var excess = Utf8NoBom.GetByteCount(json) - maxBytes + 32;
                var largestIdx = -1;
                var largestShown = 0;
                for (var i = 0; i < n; i++)
                {
                    var shownJsonBytes = CountJsonStringBytes(views[i].Text);
                    if (shownJsonBytes > largestShown && shownJsonBytes > 96)
                    {
                        largestShown = shownJsonBytes;
                        largestIdx = i;
                    }
                }
                if (largestIdx < 0) break;

                var nextBudget = Math.Max(64, allocs[largestIdx] - excess);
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

        internal static TruncatedItemView BuildTruncatedView(HubEnvironment env, int index, string rawText, int jsonEscapedBudget, string existingSpillPath = null)
        {
            var safeText = rawText ?? string.Empty;
            var totalRawBytes = Utf8NoBom.GetByteCount(safeText);
            var totalJsonBytes = CountJsonStringBytes(safeText);

            if (totalJsonBytes <= jsonEscapedBudget)
            {
                return new TruncatedItemView
                {
                    Text = safeText,
                    ShownBytes = totalRawBytes,
                    TotalBytes = totalRawBytes,
                    Truncated = false
                };
            }

            var spillPath = existingSpillPath ?? SpillToScratch(env.ScratchDir, "mcp-batch-" + index.ToString(CultureInfo.InvariantCulture), safeText);
            var markerProbe = string.Format(CultureInfo.InvariantCulture, "\n...[{0}/{0} B | full: {1}]...\n", totalRawBytes, spillPath);
            var markerJsonOverhead = CountJsonStringBytes(markerProbe) + 8;
            var escapeRatio = totalRawBytes > 0 && totalJsonBytes > totalRawBytes
                ? (double)totalRawBytes / totalJsonBytes
                : 1.0;
            var availableJsonBytes = Math.Max(0, jsonEscapedBudget - markerJsonOverhead);
            var maxTruncatedRaw = Math.Max(0, totalRawBytes - 1);
            var scaledRawBudget = (int)(availableJsonBytes * escapeRatio * 0.92);
            var minRawBudget = Math.Min(48, maxTruncatedRaw);
            var rawBudget = Math.Min(maxTruncatedRaw, Math.Max(minRawBudget, scaledRawBudget));

            var truncated = TruncateHeadTail(safeText, rawBudget, totalRawBytes, spillPath, out var shownBytes);
            if (shownBytes > totalRawBytes) shownBytes = totalRawBytes;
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
            var effectiveBudget = Math.Min(Math.Max(0, rawBudget), Math.Max(0, totalBytes - 1));
            var lines = text.Split('\n');
            if (lines.Length > 2 && effectiveBudget > 0)
            {
                var headLines = new List<string>();
                var tailLines = new List<string>();
                var tailCap = effectiveBudget / 3;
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

                var headCap = Math.Max(0, effectiveBudget - tailUsed);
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
                    shownBytes = Math.Min(totalBytes, Utf8NoBom.GetByteCount(headStr) + Utf8NoBom.GetByteCount(tailStr));
                    var marker = string.Format(CultureInfo.InvariantCulture, "\n...[{0}/{1} B | full: {2}]...\n", shownBytes, totalBytes, spillPath);
                    return string.IsNullOrEmpty(tailStr) ? headStr + marker : headStr + marker + tailStr;
                }
            }

            var headBudget = (effectiveBudget * 2) / 3;
            var tailBudget = Math.Max(0, effectiveBudget - headBudget);
            var head = SliceUtf8Prefix(text, headBudget);
            var remainder = head.Length < text.Length ? text.Substring(head.Length) : string.Empty;
            var tail = SliceUtf8Suffix(remainder, tailBudget);
            shownBytes = Math.Min(totalBytes, Utf8NoBom.GetByteCount(head) + Utf8NoBom.GetByteCount(tail));
            var singleMarker = string.Format(CultureInfo.InvariantCulture, "\n...[{0}/{1} B | full: {2}]...\n", shownBytes, totalBytes, spillPath);
            return head + singleMarker + tail;
        }

        public static int[] Waterfill(int[] needs, int budget)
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
    }
}
