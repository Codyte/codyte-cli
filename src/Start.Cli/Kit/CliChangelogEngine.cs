// AUTO-SYNCED FROM ~/.agents/skills/cli — DO NOT EDIT DIRECTLY (run cli/scripts/sync.ps1)

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Start.Cli.Kit
{
    /// <summary>
    /// Single parsed bullet or paragraph entry from a Keep a Changelog <c>CHANGELOG.md</c>.
    /// </summary>
    internal sealed class CliChangelogEntry
    {
        public string Version { get; set; } = string.Empty;
        public string Date { get; set; } = string.Empty;
        public string Section { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
    }

    /// <summary>
    /// Product-specific parameters driving <see cref="CliChangelogEngine"/> across START CLIs.
    /// </summary>
    internal sealed class CliChangelogConfig
    {
        public string CliCommand { get; set; } = string.Empty;
        public IList<string> CommandAliases { get; set; } = new List<string>();
        public IList<string> WrapperVerbs { get; set; } = new List<string> { "run", "batch" };
        public string EnvHomeVar { get; set; } = string.Empty;
        public int DefaultMaxBytes { get; set; } = CliChangelogEngine.DefaultMaxBytes;
    }

    /// <summary>
    /// Result of <see cref="CliChangelogEngine.Query"/> with deterministic byte-cap metadata.
    /// </summary>
    internal sealed class CliChangelogQueryResult
    {
        public bool Ok { get; set; }
        public string Current { get; set; } = string.Empty;
        public int Count { get; set; }
        public int Shown { get; set; }
        public bool Truncated { get; set; }
        public List<CliChangelogEntry> Items { get; set; } = new List<CliChangelogEntry>();
        public string ErrorCode { get; set; }
        public string Error { get; set; }

        /// <summary>
        /// Converts a successful query result into the standard JSON payload dictionary.
        /// Use <paramref name="itemsKey"/> = <c>"items"</c> or <c>"entries"</c> to match each CLI's existing contract.
        /// </summary>
        public Dictionary<string, object> ToDictionary(string itemsKey = "items")
        {
            var key = string.IsNullOrWhiteSpace(itemsKey) ? "items" : itemsKey;
            var rows = new List<object>(Items.Count);
            for (var i = 0; i < Items.Count; i++)
                rows.Add(CliChangelogEngine.EntryToDictionary(Items[i]));

            return new Dictionary<string, object>
            {
                { "current", Current ?? string.Empty },
                { "count", Count },
                { "shown", Shown },
                { "truncated", Truncated },
                { key, rows }
            };
        }
    }

    /// <summary>
    /// Single feedback-section match produced by <see cref="CliChangelogEngine.PossiblyFixed"/>.
    /// </summary>
    internal sealed class CliChangelogFixMatch
    {
        public string Item { get; set; } = string.Empty;
        public string ReportedOn { get; set; } = string.Empty;
        public List<string> Fixes { get; set; } = new List<string>();

        public Dictionary<string, object> ToDictionary()
        {
            return new Dictionary<string, object>
            {
                { "item", Item ?? string.Empty },
                { "reportedOn", ReportedOn ?? string.Empty },
                { "fixes", new List<string>(Fixes ?? new List<string>()) }
            };
        }
    }

    /// <summary>
    /// Canonical Ring-0 Keep a Changelog reader, filter, byte-bounded query engine, and
    /// feedback <c>PossiblyFixed</c> matcher shared across all START engineering CLIs.
    /// C# 7.3 compatible across <c>net48</c> and <c>net8.0+</c> with zero third-party dependencies.
    /// </summary>
    internal static class CliChangelogEngine
    {
        public const int DefaultMaxBytes = 8900;
        public const int DefaultPreviewCharLimit = 400;
        public const int DefaultFixPreviewCharLimit = 200;

        private const int EnvelopeHeadroomBytes = 256;

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private static readonly Regex VersionHead = new Regex(
            @"^## \[?(Unreleased|\d+\.\d+\.\d+(?:-[A-Za-z0-9.]+)?)\]?\s*(?:[-—]\s*(\S+))?$",
            RegexOptions.CultureInvariant);

        private static readonly Regex BracketedVersionHead = new Regex(
            @"^## \[([^\]]+)\]\s*(?:[-—]\s*(\S+))?",
            RegexOptions.CultureInvariant);

        private static readonly Regex SemVer = new Regex(
            @"^\d+\.\d+\.\d+$",
            RegexOptions.CultureInvariant);

        private static readonly Regex LinkRefLine = new Regex(
            @"^\[[^\]]+\]:\s",
            RegexOptions.CultureInvariant);

        private static readonly Regex MultiSpace = new Regex(
            @"\s+",
            RegexOptions.CultureInvariant);

        private static readonly Regex ReportHeaderVersion = new Regex(
            @"\*\*CLI version:\*\*\s*v?(\d+\.\d+\.\d+)",
            RegexOptions.CultureInvariant);

        private static readonly Regex SectionSplit = new Regex(
            @"(?m)^(?=#{2,3} )",
            RegexOptions.CultureInvariant);

        private static readonly Regex SectionTitle = new Regex(
            @"^#{2,3} (.+)",
            RegexOptions.CultureInvariant);

        private static readonly Regex AnySemVer = new Regex(
            @"\b(\d+\.\d+\.\d+)\b",
            RegexOptions.CultureInvariant);

        /// <summary>
        /// Resolves the most likely <c>CHANGELOG.md</c> location using an optional home env var,
        /// walking up from <see cref="AppDomain.BaseDirectory"/> (6 levels) and the current directory (4 levels).
        /// </summary>
        public static string ResolveDefaultPath(string envHomeVar = null)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(envHomeVar))
            {
                var cliHome = Environment.GetEnvironmentVariable(envHomeVar.Trim());
                if (!string.IsNullOrWhiteSpace(cliHome))
                    candidates.Add(Path.Combine(Path.GetFullPath(cliHome), "CHANGELOG.md"));
            }

            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            if (!string.IsNullOrWhiteSpace(baseDir))
            {
                var dir = new DirectoryInfo(baseDir);
                for (var i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
                    candidates.Add(Path.Combine(dir.FullName, "CHANGELOG.md"));
            }

            var cwd = new DirectoryInfo(Directory.GetCurrentDirectory());
            for (var i = 0; i < 4 && cwd != null; i++, cwd = cwd.Parent)
                candidates.Add(Path.Combine(cwd.FullName, "CHANGELOG.md"));

            for (var i = 0; i < candidates.Count; i++)
            {
                if (File.Exists(candidates[i]))
                    return candidates[i];
            }
            return candidates.Count > 0 ? candidates[0] : Path.GetFullPath("CHANGELOG.md");
        }

        /// <summary>
        /// Parses Keep a Changelog Markdown into entries (one bullet or one paragraph per entry).
        /// Supports <c>## [Unreleased]</c>, <c>## [X.Y.Z] - YYYY-MM-DD</c>, em-dash separators,
        /// bracketless version headers, and pre-release labels while skipping HTML comments and link refs.
        /// </summary>
        public static List<CliChangelogEntry> Parse(string markdown)
        {
            var list = new List<CliChangelogEntry>();
            string ver = null;
            var date = string.Empty;
            var section = string.Empty;
            var buf = new List<string>();

            Action flush = () =>
            {
                if (ver != null && buf.Count > 0)
                {
                    list.Add(new CliChangelogEntry
                    {
                        Version = ver,
                        Date = date,
                        Section = section,
                        Text = MultiSpace.Replace(string.Join(" ", buf), " ").Trim()
                    });
                }
                buf.Clear();
            };

            var lines = (markdown ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimEnd();
                if (line.StartsWith("<!--", StringComparison.Ordinal))
                    continue;

                var m = VersionHead.Match(line);
                if (!m.Success)
                    m = BracketedVersionHead.Match(line);

                if (m.Success)
                {
                    flush();
                    ver = m.Groups[1].Value;
                    date = m.Groups[2].Value;
                    section = string.Empty;
                    continue;
                }
                if (line.StartsWith("## ", StringComparison.Ordinal))
                {
                    flush();
                    ver = null;
                    continue;
                }
                if (line.StartsWith("### ", StringComparison.Ordinal))
                {
                    flush();
                    section = line.Substring(4).Trim();
                    continue;
                }

                var isBullet = line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal);
                if (line.Length == 0 || isBullet)
                    flush();

                if (line.Length > 0 && !LinkRefLine.IsMatch(line))
                    buf.Add(isBullet ? line.Substring(2) : line);
            }
            flush();
            return list;
        }

        /// <summary>
        /// Compares version labels: <c>Unreleased</c> ranks above every release; non-semver labels rank below.
        /// Return sign matches <see cref="Version.CompareTo(Version)"/>.
        /// </summary>
        public static int CompareVersions(string a, string b)
        {
            return Rank(a).CompareTo(Rank(b));
        }

        /// <summary>
        /// Returns true when <paramref name="version"/> is a valid <c>X.Y.Z</c> semver token
        /// (allowing an optional leading <c>v</c>/<c>V</c> and trailing <c>+build</c> metadata).
        /// </summary>
        public static bool IsValidSemVer(string version)
        {
            if (string.IsNullOrWhiteSpace(version)) return false;
            var core = version.Split('+')[0].Trim().TrimStart('v', 'V');
            return SemVer.IsMatch(core);
        }

        /// <summary>
        /// Returns true when <paramref name="text"/> mentions <paramref name="verb"/> in backticks,
        /// optionally prefixed by the CLI command or any configured alias.
        /// </summary>
        public static bool MentionsVerb(string text, string verb, CliChangelogConfig cfg = null)
        {
            if (string.IsNullOrEmpty(verb)) return true;
            var prefixes = BuildCommandPrefixes(cfg);
            return MentionsVerbCore(text, verb, prefixes);
        }

        /// <summary>
        /// Filters changelog entries by optional <paramref name="since"/> version (strictly greater),
        /// optional <paramref name="verb"/> mention, and whitespace-separated case-insensitive <paramref name="search"/> terms.
        /// </summary>
        public static IEnumerable<CliChangelogEntry> Filter(
            IEnumerable<CliChangelogEntry> entries,
            string since = null,
            string search = null,
            string verb = null,
            CliChangelogConfig cfg = null)
        {
            if (entries == null)
                return Enumerable.Empty<CliChangelogEntry>();

            var terms = (search ?? string.Empty).Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            var hasSince = !string.IsNullOrEmpty(since);
            var prefixes = BuildCommandPrefixes(cfg);

            return entries.Where(e =>
                e != null
                && (!hasSince || CompareVersions(e.Version, since) > 0)
                && MentionsVerbCore(e.Text, verb, prefixes)
                && terms.All(t => (e.Text ?? string.Empty).IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0));
        }

        /// <summary>
        /// Reads, filters, and bounds a <c>CHANGELOG.md</c> query within <paramref name="maxBytes"/>
        /// (defaults to <see cref="CliChangelogConfig.DefaultMaxBytes"/> or <see cref="DefaultMaxBytes"/> = 8900 B).
        /// </summary>
        public static CliChangelogQueryResult Query(
            string path,
            string currentVersion,
            string since = null,
            string search = null,
            string verb = null,
            int max = 20,
            bool full = false,
            CliChangelogConfig cfg = null,
            int maxBytes = 0)
        {
            var effectiveCfg = cfg ?? new CliChangelogConfig();
            var cmdLabel = string.IsNullOrWhiteSpace(effectiveCfg.CliCommand) ? "cli" : effectiveCfg.CliCommand.Trim();

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return new CliChangelogQueryResult
                {
                    Ok = false,
                    ErrorCode = "file-not-found",
                    Error = "changelog: " + (path ?? string.Empty) + " not found; this install predates `" + cmdLabel + " changelog` (run `" + cmdLabel + " update --check`)."
                };
            }

            if (!string.IsNullOrEmpty(since) && !IsValidSemVer(since))
            {
                return new CliChangelogQueryResult
                {
                    Ok = false,
                    ErrorCode = "option-invalid",
                    Error = "changelog: --since takes X.Y.Z (got '" + since + "')."
                };
            }

            if (max < 1)
            {
                return new CliChangelogQueryResult
                {
                    Ok = false,
                    ErrorCode = "option-invalid",
                    Error = "changelog: --max must be >= 1."
                };
            }

            var markdown = File.ReadAllText(path, Encoding.UTF8);
            var hits = Filter(Parse(markdown), since, search, verb, effectiveCfg).ToList();
            var budget = maxBytes > 0
                ? maxBytes
                : (effectiveCfg.DefaultMaxBytes > 0 ? effectiveCfg.DefaultMaxBytes : DefaultMaxBytes);

            var items = new List<CliChangelogEntry>();
            var usedBytes = EnvelopeHeadroomBytes;
            var byteTruncated = false;

            for (var i = 0; i < hits.Count && items.Count < max; i++)
            {
                var e = hits[i];
                var body = full || e.Text.Length <= DefaultPreviewCharLimit
                    ? e.Text
                    : TruncateText(e.Text, DefaultPreviewCharLimit) + " ...";

                var candidate = new CliChangelogEntry
                {
                    Version = e.Version,
                    Date = e.Date,
                    Section = e.Section,
                    Text = body
                };

                var rowBytes = Utf8NoBom.GetByteCount(CliJson.SerializeObject(EntryToDictionary(candidate))) + 2;
                if (usedBytes + rowBytes > budget)
                {
                    if (items.Count == 0)
                    {
                        var room = Math.Max(16, budget - usedBytes - 140);
                        candidate.Text = ClampEntryTextToBytes(candidate, room);
                        items.Add(candidate);
                    }
                    byteTruncated = true;
                    break;
                }

                items.Add(candidate);
                usedBytes += rowBytes;
            }

            var cleanCurrent = (currentVersion ?? string.Empty).Split('+')[0];
            return new CliChangelogQueryResult
            {
                Ok = true,
                Current = cleanCurrent,
                Count = hits.Count,
                Shown = items.Count,
                Truncated = byteTruncated || hits.Count > items.Count,
                Items = items
            };
        }

        /// <summary>
        /// For each <c>##</c>/<c>###</c> section of a feedback report, finds <c>Fixed</c> changelog entries
        /// released strictly after the version cited in the section (or header <c>**CLI version:**</c>)
        /// that mention any CLI verb used in that section (oldest fix first).
        /// </summary>
        public static List<CliChangelogFixMatch> PossiblyFixed(
            string reportMarkdown,
            IList<CliChangelogEntry> entries,
            CliChangelogConfig cfg = null,
            int perItem = 3)
        {
            var results = new List<CliChangelogFixMatch>();
            if (entries == null || entries.Count == 0 || perItem < 1 || string.IsNullOrWhiteSpace(reportMarkdown))
                return results;

            var effectiveCfg = cfg ?? new CliChangelogConfig();
            var prefixes = BuildCommandPrefixes(effectiveCfg);
            if (prefixes.Count == 0)
                return results;

            var prefixPattern = string.Join("|", prefixes.Select(Regex.Escape).ToArray());
            var verbCallRegex = new Regex(@"\b(?:" + prefixPattern + @") ([a-z][a-z0-9-]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            var wrappers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (effectiveCfg.WrapperVerbs != null)
            {
                for (var i = 0; i < effectiveCfg.WrapperVerbs.Count; i++)
                {
                    var w = effectiveCfg.WrapperVerbs[i];
                    if (!string.IsNullOrWhiteSpace(w))
                        wrappers.Add(w.Trim());
                }
            }

            var text = reportMarkdown.Replace("\r\n", "\n").Replace('\r', '\n');
            var head = ReportHeaderVersion.Match(text);
            var parts = SectionSplit.Split(text);

            for (var p = 0; p < parts.Length; p++)
            {
                var part = parts[p];
                var title = SectionTitle.Match(part);
                if (!title.Success) continue;

                var v = AnySemVer.Match(part);
                var ver = v.Success ? v.Groups[1].Value : (head.Success ? head.Groups[1].Value : null);
                if (ver == null) continue;

                var verbMatches = verbCallRegex.Matches(part);
                var verbs = new List<string>();
                var seenVerbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (var m = 0; m < verbMatches.Count; m++)
                {
                    var vb = verbMatches[m].Groups[1].Value;
                    if (seenVerbs.Add(vb))
                        verbs.Add(vb);
                }
                if (verbs.Count == 0) continue;

                if (verbs.Count > 1 && wrappers.Count > 0)
                {
                    var specific = verbs.Where(vb => !wrappers.Contains(vb)).ToList();
                    if (specific.Count > 0)
                        verbs = specific;
                }

                var matched = new List<CliChangelogEntry>();
                for (var i = entries.Count - 1; i >= 0 && matched.Count < perItem; i--)
                {
                    var e = entries[i];
                    if (e == null) continue;
                    if (!(e.Section ?? string.Empty).StartsWith("Fixed", StringComparison.OrdinalIgnoreCase)) continue;
                    if (CompareVersions(e.Version, ver) <= 0) continue;

                    var mentions = false;
                    for (var k = 0; k < verbs.Count; k++)
                    {
                        if (MentionsVerbCore(e.Text, verbs[k], prefixes))
                        {
                            mentions = true;
                            break;
                        }
                    }
                    if (mentions)
                        matched.Add(e);
                }

                if (matched.Count > 0)
                {
                    var fixes = new List<string>(matched.Count);
                    for (var i = 0; i < matched.Count; i++)
                    {
                        var e = matched[i];
                        var snippet = e.Text.Length <= DefaultFixPreviewCharLimit
                            ? e.Text
                            : TruncateText(e.Text, DefaultFixPreviewCharLimit) + " ...";
                        fixes.Add(e.Version + ": " + snippet);
                    }
                    results.Add(new CliChangelogFixMatch
                    {
                        Item = title.Groups[1].Value.Trim(),
                        ReportedOn = ver,
                        Fixes = fixes
                    });
                }
            }

            return results;
        }

        internal static Dictionary<string, object> EntryToDictionary(CliChangelogEntry e)
        {
            return new Dictionary<string, object>
            {
                { "version", e.Version ?? string.Empty },
                { "date", e.Date ?? string.Empty },
                { "section", e.Section ?? string.Empty },
                { "text", e.Text ?? string.Empty }
            };
        }

        private static Version Rank(string v)
        {
            if (string.Equals(v, "Unreleased", StringComparison.OrdinalIgnoreCase))
                return new Version(int.MaxValue, 0, 0);
            var core = (v ?? string.Empty).Split('+', '-')[0].Trim().TrimStart('v', 'V');
            return SemVer.IsMatch(core) ? new Version(core) : new Version(0, 0, 0);
        }

        private static List<string> BuildCommandPrefixes(CliChangelogConfig cfg)
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (cfg != null)
            {
                if (!string.IsNullOrWhiteSpace(cfg.CliCommand))
                {
                    var cmd = cfg.CliCommand.Trim();
                    if (seen.Add(cmd)) list.Add(cmd);
                }
                if (cfg.CommandAliases != null)
                {
                    for (var i = 0; i < cfg.CommandAliases.Count; i++)
                    {
                        var alias = cfg.CommandAliases[i];
                        if (!string.IsNullOrWhiteSpace(alias))
                        {
                            var trimmed = alias.Trim();
                            if (seen.Add(trimmed)) list.Add(trimmed);
                        }
                    }
                }
            }
            return list;
        }

        private static bool MentionsVerbCore(string text, string verb, IList<string> prefixes)
        {
            if (string.IsNullOrEmpty(verb)) return true;
            var escapedVerb = Regex.Escape(verb);
            string pattern;
            if (prefixes != null && prefixes.Count > 0)
            {
                var joined = string.Join("|", prefixes.Select(Regex.Escape).ToArray());
                pattern = "`(?:(?:" + joined + ") )?" + escapedVerb + "(?:[` ])";
            }
            else
            {
                pattern = "`" + escapedVerb + "(?:[` ])";
            }
            return Regex.IsMatch(text ?? string.Empty, pattern, RegexOptions.CultureInvariant);
        }

        private static string ClampEntryTextToBytes(CliChangelogEntry entry, int targetUtf8Bytes)
        {
            var text = entry.Text ?? string.Empty;
            if (targetUtf8Bytes <= 0) return string.Empty;
            var len = Math.Min(text.Length, targetUtf8Bytes);
            var clamped = TruncateText(text, len) + " ...";
            while (len > 0 && Utf8NoBom.GetByteCount(clamped) > targetUtf8Bytes)
            {
                len = len > 16 ? (len * 2) / 3 : len - 1;
                clamped = len > 0 ? TruncateText(text, len) + " ..." : "...";
            }
            return clamped;
        }

        private static string TruncateText(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text) || maxChars <= 0) return string.Empty;
            if (text.Length <= maxChars) return text;
            var len = maxChars;
            if (len > 0 && char.IsHighSurrogate(text[len - 1]))
                len--;
            return len <= 0 ? string.Empty : text.Substring(0, len);
        }
    }
}
