using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Start.Cli.Commands
{
    internal sealed class AuditSignal
    {
        public string Tag { get; set; }
        public string NormalizedTag { get; set; }
        public string StrippedTag { get; set; }
        public string CanonicalTag { get; set; }
        public string CanonicalLeafTag { get; set; }
        public string Address { get; set; }
        public string NormalizedAddress { get; set; }
        public string Direction { get; set; }
        public string NormalizedDirection { get; set; }
        public string DataType { get; set; }
        public string NormalizedDataType { get; set; }
        public string Description { get; set; }
        public string DeviceId { get; set; }
        public string Panel { get; set; }
        public string Sheet { get; set; }
        public string Terminal { get; set; }
        public string ScadaPath { get; set; }

        public string FormatSummary()
        {
            var parts = new List<string>(3);
            if (!string.IsNullOrEmpty(Direction)) parts.Add(Direction);
            if (!string.IsNullOrEmpty(DataType)) parts.Add(DataType);
            if (!string.IsNullOrEmpty(Address)) parts.Add(Address);
            return parts.Count > 0 ? string.Join(" ", parts) : Tag;
        }
    }

    internal sealed class LoadedManifest
    {
        public string FilePath { get; set; }
        public string FileName { get; set; }
        public string Discipline { get; set; }
        public string Project { get; set; }
        public string Schema { get; set; }
        public string CliVersion { get; set; }
        public List<AuditSignal> Signals { get; } = new List<AuditSignal>();
    }

    internal sealed class AuditFinding
    {
        public string Rule { get; set; }
        public string Severity { get; set; }
        public string Discipline { get; set; }
        public string Tag { get; set; }
        public string Baseline { get; set; }
        public string Actual { get; set; }
        public string Message { get; set; }
    }

    internal sealed class DisciplineAuditSummary
    {
        public string Discipline { get; set; }
        public string SourceFile { get; set; }
        public string Project { get; set; }
        public int SignalCount { get; set; }
        public int UniqueTagCount { get; set; }
        public int MatchedCount { get; set; }
        public int MissingCount { get; set; }
        public int OrphanCount { get; set; }
        public int MismatchCount { get; set; }
        public int DuplicateTagCount { get; set; }
        public int DuplicateAddressCount { get; set; }
        public int ErrorCount { get; set; }
        public int WarningCount { get; set; }
        public double CoveragePct { get; set; }
    }

    internal sealed class AuditSummary
    {
        public string BaselineDiscipline { get; set; }
        public string BaselineFile { get; set; }
        public string BaselineProject { get; set; }
        public int BaselineSignals { get; set; }
        public int BaselineUniqueTags { get; set; }
        public int DisciplinesCompared { get; set; }
        public int TotalTargetSignals { get; set; }
        public int MatchedSignals { get; set; }
        public double OverallMatchPct { get; set; }
        public int ErrorCount { get; set; }
        public int WarningCount { get; set; }
        public int TotalFindings { get; set; }
        public Dictionary<string, int> RuleCounts { get; set; }
    }

    internal sealed class AuditReport
    {
        public bool Ok { get; set; }
        public string Verb { get; set; }
        public string Contract { get; set; }
        public bool Passed { get; set; }
        public bool Strict { get; set; }
        public bool DryRun { get; set; }
        public AuditSummary Summary { get; set; }
        public List<DisciplineAuditSummary> Disciplines { get; set; }
        public List<AuditFinding> Findings { get; set; }
        public int TotalFindings { get; set; }
        public int ShownFindings { get; set; }
        public bool Truncated { get; set; }
        public string OutFile { get; set; }
        public string HtmlFile { get; set; }
        public string XlsxFile { get; set; }
        public string[] Next { get; set; }
    }

    internal static class AuditEngine
    {
        public const string ContractId = "io-manifest/v1";
        public const int InlineMaxUtf8Bytes = 9000;
        public const int DefaultMaxFindings = 50;

        private static readonly Regex IecAddressRegex = new Regex(
            @"^%?(P?)([IQM])([XBWDL]?)(\d+(?:\.\d+)?)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex WildcardAddressRegex = new Regex(
            @"^%?[IQM][XBWDL]?\*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex TagSeparatorRegex = new Regex(@"[\s\-\._]+", RegexOptions.Compiled);

        private static readonly Regex WhitespaceRegex = new Regex(@"\s+", RegexOptions.Compiled);

        private static readonly string[] KnownTagPrefixes = new[]
        {
            "GVL_IO.", "GVL.", "IO_TAGS.", "PLC_TAGS.", "TAGS.", "IO.", "GLOBAL.", "PLC.", "HMI.", "SCADA."
        };

        private static readonly HashSet<string> SkippedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".vs", "bin", "obj", "node_modules", ".handoff", "dist"
        };

        private static readonly string[] BaselinePriority = new[] { "proj", "eplan", "tia", "codesys", "twincat", "elipse", "ignition", "cad" };

        private static readonly Dictionary<string, int> RuleOrder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["missing-in-discipline"] = 1,
            ["address-mismatch"] = 2,
            ["direction-mismatch"] = 3,
            ["duplicate-tag"] = 4,
            ["datatype-mismatch"] = 5,
            ["duplicate-address"] = 6,
            ["orphan-in-discipline"] = 7
        };

        public static bool TryLoadManifest(string filePath, out LoadedManifest manifest, out string error)
        {
            manifest = null;
            error = null;

            if (string.IsNullOrWhiteSpace(filePath))
            {
                error = "Manifest path is empty.";
                return false;
            }

            var fullPath = Path.GetFullPath(filePath);
            if (!File.Exists(fullPath))
            {
                error = "Manifest file not found: " + fullPath;
                return false;
            }

            string raw;
            try
            {
                raw = File.ReadAllText(fullPath, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                error = "Failed to read manifest '" + fullPath + "': " + ex.Message;
                return false;
            }

            try
            {
                using (var doc = JsonDocument.Parse(raw))
                {
                    if (!TryUnwrapManifestElement(doc.RootElement, out var root))
                    {
                        error = "File is not an io-manifest/v1 document (missing 'schema': 'io-manifest/...' or 'signals' array): " + fullPath;
                        return false;
                    }

                    var schema = GetString(root, "schema") ?? ContractId;
                    string cli = null;
                    string project = null;
                    string cliVersion = null;

                    if (TryGetObject(root, "source", out var sourceObj))
                    {
                        cli = GetString(sourceObj, "cli")
                            ?? GetString(sourceObj, "tool")
                            ?? GetString(sourceObj, "discipline");
                        project = GetString(sourceObj, "project")
                            ?? GetString(sourceObj, "file")
                            ?? GetString(sourceObj, "name");
                        cliVersion = GetString(sourceObj, "version");
                    }

                    if (string.IsNullOrWhiteSpace(cli))
                        cli = GetString(root, "discipline") ?? GetString(root, "cli") ?? InferDisciplineFromPath(fullPath);

                    if (string.IsNullOrWhiteSpace(project))
                        project = GetString(root, "project") ?? Path.GetFileNameWithoutExtension(fullPath);

                    var loaded = new LoadedManifest
                    {
                        FilePath = fullPath,
                        FileName = Path.GetFileName(fullPath),
                        Discipline = cli.Trim().ToLowerInvariant(),
                        Project = project.Trim(),
                        Schema = schema.Trim(),
                        CliVersion = cliVersion ?? string.Empty
                    };

                    if (TryGetPropertyIgnoreCase(root, "signals", out var signalsEl) && signalsEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in signalsEl.EnumerateArray())
                        {
                            if (item.ValueKind != JsonValueKind.Object) continue;
                            var sig = ParseSignal(item);
                            if (sig != null)
                                loaded.Signals.Add(sig);
                        }
                    }

                    manifest = loaded;
                    return true;
                }
            }
            catch (JsonException jex)
            {
                error = "Invalid JSON in '" + fullPath + "': " + jex.Message;
                return false;
            }
        }

        public static List<LoadedManifest> DiscoverManifests(string dirPath, out List<string> skipped)
        {
            skipped = new List<string>();
            var found = new List<LoadedManifest>();
            var fullDir = Path.GetFullPath(dirPath);
            if (!Directory.Exists(fullDir))
                return found;

            var candidates = new List<string>();
            CollectCandidateJsonFiles(fullDir, 0, 3, candidates);
            candidates.Sort(StringComparer.OrdinalIgnoreCase);

            foreach (var file in candidates)
            {
                if (TryLoadManifest(file, out var m, out _)
                    && !string.IsNullOrWhiteSpace(m.Schema)
                    && m.Schema.StartsWith("io-manifest/", StringComparison.OrdinalIgnoreCase))
                {
                    found.Add(m);
                }
                else
                {
                    skipped.Add(file);
                }
            }

            return found;
        }

        public static LoadedManifest SelectDefaultBaseline(List<LoadedManifest> manifests)
        {
            if (manifests == null || manifests.Count == 0)
                return null;

            foreach (var preferred in BaselinePriority)
            {
                var match = manifests
                    .Where(m => string.Equals(m.Discipline, preferred, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(m => m.FileName, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
                if (match != null)
                    return match;
            }

            return manifests.OrderBy(m => m.FileName, StringComparer.OrdinalIgnoreCase).First();
        }

        public static AuditReport Compare(
            LoadedManifest baseline,
            IList<LoadedManifest> targets,
            bool strict,
            bool dryRun,
            string outFile,
            string htmlFile,
            string xlsxFile = null)
        {
            var safeTargets = targets ?? new List<LoadedManifest>();
            var allFindings = new List<AuditFinding>();
            var disciplineSummaries = new List<DisciplineAuditSummary>();

            // Assign unique display discipline labels if multiple targets share the same CLI id
            var labelCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var targetLabels = new string[safeTargets.Count];
            for (var i = 0; i < safeTargets.Count; i++)
            {
                var d = string.IsNullOrWhiteSpace(safeTargets[i].Discipline) ? "target" : safeTargets[i].Discipline;
                labelCounts.TryGetValue(d, out var cnt);
                labelCounts[d] = cnt + 1;
            }
            var seenLabels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < safeTargets.Count; i++)
            {
                var d = string.IsNullOrWhiteSpace(safeTargets[i].Discipline) ? "target" : safeTargets[i].Discipline;
                if (labelCounts[d] > 1)
                {
                    seenLabels.TryGetValue(d, out var idx);
                    idx++;
                    seenLabels[d] = idx;
                    var stem = Path.GetFileNameWithoutExtension(safeTargets[i].FileName);
                    targetLabels[i] = string.IsNullOrWhiteSpace(stem) ? (d + "#" + idx.ToString(CultureInfo.InvariantCulture)) : (d + ":" + stem);
                }
                else
                {
                    targetLabels[i] = d;
                }
            }

            // Index baseline & check internal baseline duplicates
            var baseIndex = IndexManifest(baseline, baseline.Discipline, allFindings, out _, out _);

            var totalTargetSignals = 0;
            var totalMatchedAcrossDisciplines = 0;

            for (var i = 0; i < safeTargets.Count; i++)
            {
                var target = safeTargets[i];
                var label = targetLabels[i];
                var discFindings = new List<AuditFinding>();

                var targetIndex = IndexManifest(target, label, discFindings, out var dupTags, out var dupAddrs);
                totalTargetSignals += target.Signals.Count;

                var matchedBaselineTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var matchedTargetTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var missingCount = 0;
                var mismatchCount = 0;
                var cleanMatchCount = 0;

                foreach (var bSig in baseIndex.PrimaryByTag.Values.OrderBy(s => s.Tag, StringComparer.OrdinalIgnoreCase))
                {
                    AuditSignal tSig = null;
                    if (targetIndex.PrimaryByTag.TryGetValue(bSig.NormalizedTag, out var exact))
                    {
                        tSig = exact;
                    }
                    else if (!string.IsNullOrEmpty(bSig.StrippedTag) &&
                             targetIndex.UniqueStrippedByTag.TryGetValue(bSig.StrippedTag, out var stripped))
                    {
                        tSig = stripped;
                    }
                    else if (!string.IsNullOrEmpty(bSig.CanonicalTag) &&
                             targetIndex.UniqueCanonicalByTag.TryGetValue(bSig.CanonicalTag, out var canon))
                    {
                        tSig = canon;
                    }
                    else if (!string.IsNullOrEmpty(bSig.CanonicalLeafTag) &&
                             targetIndex.UniqueCanonicalLeafByTag.TryGetValue(bSig.CanonicalLeafTag, out var leaf))
                    {
                        tSig = leaf;
                    }

                    if (tSig == null)
                    {
                        missingCount++;
                        discFindings.Add(new AuditFinding
                        {
                            Rule = "missing-in-discipline",
                            Severity = "error",
                            Discipline = label,
                            Tag = bSig.Tag,
                            Baseline = bSig.FormatSummary(),
                            Actual = null,
                            Message = "Signal '" + bSig.Tag + "' present in baseline (" + baseline.Discipline + ") is missing in " + label + "."
                        });
                        continue;
                    }

                    matchedBaselineTags.Add(bSig.NormalizedTag);
                    matchedTargetTags.Add(tSig.NormalizedTag);

                    var signalHadMismatch = false;

                    // Direction check
                    if (!string.IsNullOrEmpty(bSig.NormalizedDirection) &&
                        !string.IsNullOrEmpty(tSig.NormalizedDirection) &&
                        !AreDirectionsCompatible(bSig.NormalizedDirection, tSig.NormalizedDirection))
                    {
                        signalHadMismatch = true;
                        discFindings.Add(new AuditFinding
                        {
                            Rule = "direction-mismatch",
                            Severity = "error",
                            Discipline = label,
                            Tag = bSig.Tag,
                            Baseline = bSig.NormalizedDirection,
                            Actual = tSig.NormalizedDirection,
                            Message = "Direction mismatch for '" + bSig.Tag + "' in " + label + ": baseline=" + bSig.NormalizedDirection + ", actual=" + tSig.NormalizedDirection + "."
                        });
                    }

                    // DataType check
                    if (!string.IsNullOrEmpty(bSig.NormalizedDataType) &&
                        !string.IsNullOrEmpty(tSig.NormalizedDataType) &&
                        !string.Equals(bSig.NormalizedDataType, tSig.NormalizedDataType, StringComparison.Ordinal))
                    {
                        signalHadMismatch = true;
                        discFindings.Add(new AuditFinding
                        {
                            Rule = "datatype-mismatch",
                            Severity = "warning",
                            Discipline = label,
                            Tag = bSig.Tag,
                            Baseline = bSig.NormalizedDataType,
                            Actual = tSig.NormalizedDataType,
                            Message = "DataType mismatch for '" + bSig.Tag + "' in " + label + ": baseline=" + bSig.NormalizedDataType + ", actual=" + tSig.NormalizedDataType + "."
                        });
                    }

                    // Address check (only flag when BOTH sides declare concrete non-wildcard addresses)
                    if (!string.IsNullOrEmpty(bSig.NormalizedAddress) &&
                        !string.IsNullOrEmpty(tSig.NormalizedAddress) &&
                        !IsWildcardAddress(bSig.NormalizedAddress) &&
                        !IsWildcardAddress(tSig.NormalizedAddress) &&
                        !string.Equals(bSig.NormalizedAddress, tSig.NormalizedAddress, StringComparison.Ordinal))
                    {
                        signalHadMismatch = true;
                        discFindings.Add(new AuditFinding
                        {
                            Rule = "address-mismatch",
                            Severity = "error",
                            Discipline = label,
                            Tag = bSig.Tag,
                            Baseline = bSig.Address,
                            Actual = tSig.Address,
                            Message = "Address mismatch for '" + bSig.Tag + "' in " + label + ": baseline='" + bSig.Address + "' (" + bSig.NormalizedAddress + "), actual='" + tSig.Address + "' (" + tSig.NormalizedAddress + ")."
                        });
                    }

                    if (signalHadMismatch)
                        mismatchCount++;
                    else
                        cleanMatchCount++;
                }

                // Orphans in target discipline
                var orphanCount = 0;
                foreach (var tSig in targetIndex.PrimaryByTag.Values.OrderBy(s => s.Tag, StringComparer.OrdinalIgnoreCase))
                {
                    if (matchedTargetTags.Contains(tSig.NormalizedTag))
                        continue;

                    orphanCount++;
                    discFindings.Add(new AuditFinding
                    {
                        Rule = "orphan-in-discipline",
                        Severity = "warning",
                        Discipline = label,
                        Tag = tSig.Tag,
                        Baseline = null,
                        Actual = tSig.FormatSummary(),
                        Message = "Signal '" + tSig.Tag + "' in " + label + " does not exist in baseline (" + baseline.Discipline + ")."
                    });
                }

                allFindings.AddRange(discFindings);
                totalMatchedAcrossDisciplines += cleanMatchCount;

                var discErrors = discFindings.Count(f => string.Equals(f.Severity, "error", StringComparison.OrdinalIgnoreCase));
                var discWarnings = discFindings.Count(f => string.Equals(f.Severity, "warning", StringComparison.OrdinalIgnoreCase));
                var coverage = baseIndex.PrimaryByTag.Count > 0
                    ? Math.Round((double)cleanMatchCount * 100.0 / baseIndex.PrimaryByTag.Count, 1)
                    : 100.0;

                disciplineSummaries.Add(new DisciplineAuditSummary
                {
                    Discipline = label,
                    SourceFile = target.FileName,
                    Project = target.Project,
                    SignalCount = target.Signals.Count,
                    UniqueTagCount = targetIndex.PrimaryByTag.Count,
                    MatchedCount = cleanMatchCount,
                    MissingCount = missingCount,
                    OrphanCount = orphanCount,
                    MismatchCount = mismatchCount,
                    DuplicateTagCount = dupTags,
                    DuplicateAddressCount = dupAddrs,
                    ErrorCount = discErrors,
                    WarningCount = discWarnings,
                    CoveragePct = coverage
                });
            }

            // Deterministic finding ordering: error before warning, then rule priority, discipline, tag
            allFindings.Sort((a, b) =>
            {
                var sevA = string.Equals(a.Severity, "error", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                var sevB = string.Equals(b.Severity, "error", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                if (sevA != sevB) return sevA.CompareTo(sevB);

                RuleOrder.TryGetValue(a.Rule ?? string.Empty, out var rA);
                RuleOrder.TryGetValue(b.Rule ?? string.Empty, out var rB);
                if (rA != rB) return rA.CompareTo(rB);

                var cmp = string.Compare(a.Discipline, b.Discipline, StringComparison.OrdinalIgnoreCase);
                if (cmp != 0) return cmp;
                return string.Compare(a.Tag, b.Tag, StringComparison.OrdinalIgnoreCase);
            });

            var errorCount = allFindings.Count(f => string.Equals(f.Severity, "error", StringComparison.OrdinalIgnoreCase));
            var warningCount = allFindings.Count(f => string.Equals(f.Severity, "warning", StringComparison.OrdinalIgnoreCase));

            var ruleCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in allFindings)
            {
                ruleCounts.TryGetValue(f.Rule, out var c);
                ruleCounts[f.Rule] = c + 1;
            }

            double overallMatchPct;
            if (safeTargets.Count == 0)
            {
                overallMatchPct = errorCount == 0 ? 100.0 : 0.0;
            }
            else if (baseIndex.PrimaryByTag.Count == 0)
            {
                overallMatchPct = 100.0;
            }
            else
            {
                overallMatchPct = Math.Round((double)totalMatchedAcrossDisciplines * 100.0 / (baseIndex.PrimaryByTag.Count * safeTargets.Count), 1);
            }

            var nextHints = new List<string>();
            if (string.IsNullOrWhiteSpace(htmlFile) && allFindings.Count > 0)
                nextHints.Add("Re-run with --html audit-report.html to generate an offline FAT report.");
            if (string.IsNullOrWhiteSpace(xlsxFile) && allFindings.Count > 0)
                nextHints.Add("Re-run with --xlsx fat-audit.xlsx to export the 4-tab FAT & Loop-Test workbook.");
            if (string.IsNullOrWhiteSpace(outFile) && allFindings.Count > 0)
                nextHints.Add("Re-run with --out audit-full.json to export untruncated JSON findings.");
            if (!strict && errorCount > 0)
                nextHints.Add("Add --strict in CI/FAT gates to exit 1 when error findings exist.");

            return new AuditReport
            {
                Ok = true,
                Verb = "audit",
                Contract = ContractId,
                Passed = errorCount == 0,
                Strict = strict,
                DryRun = dryRun,
                Summary = new AuditSummary
                {
                    BaselineDiscipline = baseline.Discipline,
                    BaselineFile = baseline.FileName,
                    BaselineProject = baseline.Project,
                    BaselineSignals = baseline.Signals.Count,
                    BaselineUniqueTags = baseIndex.PrimaryByTag.Count,
                    DisciplinesCompared = safeTargets.Count,
                    TotalTargetSignals = totalTargetSignals,
                    MatchedSignals = totalMatchedAcrossDisciplines,
                    OverallMatchPct = overallMatchPct,
                    ErrorCount = errorCount,
                    WarningCount = warningCount,
                    TotalFindings = allFindings.Count,
                    RuleCounts = ruleCounts
                },
                Disciplines = disciplineSummaries,
                Findings = allFindings,
                TotalFindings = allFindings.Count,
                ShownFindings = allFindings.Count,
                Truncated = false,
                OutFile = outFile,
                HtmlFile = htmlFile,
                XlsxFile = xlsxFile,
                Next = nextHints.ToArray()
            };
        }

        public static AuditReport BoundForInline(AuditReport fullReport, int maxFindings, int maxUtf8Bytes = InlineMaxUtf8Bytes)
        {
            if (maxFindings < 0) maxFindings = 0;
            if (maxUtf8Bytes <= 0) maxUtf8Bytes = InlineMaxUtf8Bytes;

            var utf8 = new UTF8Encoding(false);
            var take = Math.Min(fullReport.Findings.Count, maxFindings);
            var bounded = CloneWithFindings(fullReport, take);

            // Shrink findings count until serialized JSON fits strictly within maxUtf8Bytes
            while (take > 0 && utf8.GetByteCount(HubCommands.Serialize(bounded)) > maxUtf8Bytes)
            {
                take = take > 10 ? (take * 2) / 3 : take - 1;
                bounded = CloneWithFindings(fullReport, take);
            }

            if (bounded.Truncated)
            {
                var hints = new List<string>(bounded.Next ?? Array.Empty<string>());
                var capHint = "Inline findings capped (" + bounded.ShownFindings + "/" + bounded.TotalFindings + "); pass --out audit.json or --html report.html for full results.";
                if (!hints.Any(h => h.IndexOf("Inline findings capped", StringComparison.OrdinalIgnoreCase) >= 0))
                    hints.Insert(0, capHint);
                bounded.Next = hints.ToArray();

                // Re-check byte budget after adding hint; trim 1 more finding if needed
                while (take > 0 && utf8.GetByteCount(HubCommands.Serialize(bounded)) > maxUtf8Bytes)
                {
                    take--;
                    bounded = CloneWithFindings(fullReport, take);
                    bounded.Next = new[] { "Inline findings capped (" + bounded.ShownFindings + "/" + bounded.TotalFindings + "); pass --out audit.json or --html report.html." };
                }
            }

            return bounded;
        }

        private static AuditReport CloneWithFindings(AuditReport source, int take)
        {
            var sliced = source.Findings.Take(take).ToList();
            return new AuditReport
            {
                Ok = source.Ok,
                Verb = source.Verb,
                Contract = source.Contract,
                Passed = source.Passed,
                Strict = source.Strict,
                DryRun = source.DryRun,
                Summary = source.Summary,
                Disciplines = source.Disciplines,
                Findings = sliced,
                TotalFindings = source.Findings.Count,
                ShownFindings = sliced.Count,
                Truncated = sliced.Count < source.Findings.Count,
                OutFile = source.OutFile,
                HtmlFile = source.HtmlFile,
                XlsxFile = source.XlsxFile,
                Next = source.Next
            };
        }

        private sealed class ManifestIndex
        {
            public Dictionary<string, AuditSignal> PrimaryByTag { get; } = new Dictionary<string, AuditSignal>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, AuditSignal> UniqueStrippedByTag { get; } = new Dictionary<string, AuditSignal>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, AuditSignal> UniqueCanonicalByTag { get; } = new Dictionary<string, AuditSignal>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, AuditSignal> UniqueCanonicalLeafByTag { get; } = new Dictionary<string, AuditSignal>(StringComparer.OrdinalIgnoreCase);
        }

        private static void RegisterUniqueKey(
            Dictionary<string, AuditSignal> map,
            HashSet<string> collisions,
            string key,
            AuditSignal sig)
        {
            if (string.IsNullOrEmpty(key) || collisions.Contains(key))
                return;

            if (map.ContainsKey(key))
            {
                map.Remove(key);
                collisions.Add(key);
            }
            else
            {
                map[key] = sig;
            }
        }

        private static ManifestIndex IndexManifest(
            LoadedManifest manifest,
            string disciplineLabel,
            List<AuditFinding> findings,
            out int duplicateTagCount,
            out int duplicateAddressCount)
        {
            var index = new ManifestIndex();
            var seenAddresses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var strippedCollisions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var canonicalCollisions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var leafCollisions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            duplicateTagCount = 0;
            duplicateAddressCount = 0;

            foreach (var sig in manifest.Signals)
            {
                if (string.IsNullOrEmpty(sig.NormalizedTag))
                    continue;

                if (index.PrimaryByTag.TryGetValue(sig.NormalizedTag, out var existing))
                {
                    duplicateTagCount++;
                    findings.Add(new AuditFinding
                    {
                        Rule = "duplicate-tag",
                        Severity = "error",
                        Discipline = disciplineLabel,
                        Tag = sig.Tag,
                        Baseline = existing.FormatSummary(),
                        Actual = sig.FormatSummary(),
                        Message = "Duplicate tag '" + sig.Tag + "' in " + disciplineLabel + " (" + manifest.FileName + ")."
                    });
                    continue;
                }

                index.PrimaryByTag[sig.NormalizedTag] = sig;
                RegisterUniqueKey(index.UniqueStrippedByTag, strippedCollisions, sig.StrippedTag, sig);
                RegisterUniqueKey(index.UniqueCanonicalByTag, canonicalCollisions, sig.CanonicalTag, sig);
                RegisterUniqueKey(index.UniqueCanonicalLeafByTag, leafCollisions, sig.CanonicalLeafTag, sig);

                if (!string.IsNullOrEmpty(sig.NormalizedAddress) && !IsWildcardAddress(sig.NormalizedAddress))
                {
                    if (seenAddresses.TryGetValue(sig.NormalizedAddress, out var firstTag))
                    {
                        duplicateAddressCount++;
                        findings.Add(new AuditFinding
                        {
                            Rule = "duplicate-address",
                            Severity = "warning",
                            Discipline = disciplineLabel,
                            Tag = sig.Tag,
                            Baseline = firstTag + " @ " + sig.NormalizedAddress,
                            Actual = sig.Tag + " @ " + sig.Address,
                            Message = "Address '" + sig.Address + "' (" + sig.NormalizedAddress + ") in " + disciplineLabel + " is shared by tags '" + firstTag + "' and '" + sig.Tag + "'."
                        });
                    }
                    else
                    {
                        seenAddresses[sig.NormalizedAddress] = sig.Tag;
                    }
                }
            }

            return index;
        }

        // ------------------------------------------------------------------
        // Canonical Normalizers
        // ------------------------------------------------------------------

        internal static string NormalizeTag(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            return WhitespaceRegex.Replace(raw.Trim(), " ").ToUpperInvariant();
        }

        internal static string StripKnownTagPrefix(string normalizedTag)
        {
            if (string.IsNullOrEmpty(normalizedTag)) return string.Empty;
            var s = normalizedTag;

            // Strip SCADA provider prefix (e.g. [default]Area1/FIT_101 -> Area1/FIT_101)
            if (s.StartsWith("[", StringComparison.Ordinal))
            {
                var close = s.IndexOf(']');
                if (close > 0 && close + 1 < s.Length)
                    s = s.Substring(close + 1);
            }

            // Strip SCADA path hierarchy (e.g. DRIVER1/IO/FIT_101 -> FIT_101)
            var slash = s.LastIndexOfAny(new[] { '/', '\\' });
            if (slash >= 0 && slash + 1 < s.Length)
                s = s.Substring(slash + 1);

            foreach (var pfx in KnownTagPrefixes)
            {
                if (s.StartsWith(pfx, StringComparison.OrdinalIgnoreCase) && s.Length > pfx.Length)
                {
                    s = s.Substring(pfx.Length);
                    break;
                }
            }

            return s;
        }

        internal static string CanonicalizeTagKey(string rawTag)
        {
            var stripped = StripKnownTagPrefix(NormalizeTag(rawTag));
            if (string.IsNullOrEmpty(stripped)) return string.Empty;
            return TagSeparatorRegex.Replace(stripped, "_").Trim('_');
        }

        internal static string CanonicalizeLeafTagKey(string rawTag)
        {
            var s = StripKnownTagPrefix(NormalizeTag(rawTag));
            if (string.IsNullOrEmpty(s)) return string.Empty;

            // Strip arbitrary PLC/GVL/Program qualifiers (e.g. GVL_CUSTOM.FIT_102, Program:Main.FIT_102 -> FIT_102)
            var sep = s.LastIndexOfAny(new[] { '.', ':' });
            if (sep >= 0 && sep + 1 < s.Length)
                s = s.Substring(sep + 1);

            return TagSeparatorRegex.Replace(s, "_").Trim('_');
        }

        internal static bool IsWildcardAddress(string address)
        {
            if (string.IsNullOrWhiteSpace(address)) return false;
            return WildcardAddressRegex.IsMatch(address.Trim());
        }

        internal static string NormalizeDirection(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var s = raw.Trim().ToUpperInvariant().Replace("-", "_").Replace(" ", "_");
            switch (s)
            {
                case "DI":
                case "DIGITAL_IN":
                case "DIGITALIN":
                case "DIGITAL_INPUT":
                case "DIGITALINPUT":
                case "DIN":
                case "E":
                    return "DI";
                case "DO":
                case "DIGITAL_OUT":
                case "DIGITALOUT":
                case "DIGITAL_OUTPUT":
                case "DIGITALOUTPUT":
                case "DOUT":
                case "A":
                    return "DO";
                case "AI":
                case "ANALOG_IN":
                case "ANALOGIN":
                case "ANALOG_INPUT":
                case "ANALOGINPUT":
                case "AIN":
                    return "AI";
                case "AO":
                case "ANALOG_OUT":
                case "ANALOGOUT":
                case "ANALOG_OUTPUT":
                case "ANALOGOUTPUT":
                case "AOUT":
                    return "AO";
                case "IN":
                case "INPUT":
                case "I":
                case "R":
                case "READ":
                    return "IN";
                case "OUT":
                case "OUTPUT":
                case "Q":
                case "O":
                case "W":
                case "WRITE":
                    return "OUT";
                case "MEM":
                case "MEMORY":
                case "M":
                case "IO":
                case "INOUT":
                case "IN_OUT":
                case "RW":
                case "READWRITE":
                case "READ_WRITE":
                case "BIDIR":
                    return "MEM";
                default:
                    return s;
            }
        }

        internal static bool AreDirectionsCompatible(string baselineDir, string actualDir)
        {
            if (string.Equals(baselineDir, actualDir, StringComparison.Ordinal))
                return true;

            // Generic IN/OUT from SCADA or CAD drawings is compatible with specific DI/AI or DO/AO
            if ((baselineDir == "DI" || baselineDir == "AI") && actualDir == "IN") return true;
            if ((actualDir == "DI" || actualDir == "AI") && baselineDir == "IN") return true;
            if ((baselineDir == "DO" || baselineDir == "AO") && actualDir == "OUT") return true;
            if ((actualDir == "DO" || actualDir == "AO") && baselineDir == "OUT") return true;

            return false;
        }

        internal static string NormalizeDataType(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var s = raw.Trim().ToUpperInvariant();

            // Strip length qualifiers like STRING[32] or WSTRING(80)
            var bracket = s.IndexOfAny(new[] { '[', '(' });
            if (bracket > 0)
                s = s.Substring(0, bracket).Trim();

            switch (s)
            {
                case "BOOL":
                case "BOOLEAN":
                case "BIT":
                    return "BOOL";
                case "BYTE":
                case "SINT":
                case "USINT":
                case "INT1":
                case "INT8":
                case "UINT8":
                    return "BYTE";
                case "INT":
                case "INT2":
                case "INT16":
                case "SHORT":
                case "SIGNED16":
                    return "INT";
                case "DINT":
                case "INT4":
                case "INT32":
                case "LONG":
                case "LINT":
                case "INT8_64":
                case "INT64":
                case "SIGNED32":
                    return "DINT";
                case "REAL":
                case "LREAL":
                case "FLOAT":
                case "FLOAT4":
                case "FLOAT8":
                case "FLOAT32":
                case "FLOAT64":
                case "DOUBLE":
                case "SINGLE":
                    return "REAL";
                case "WORD":
                case "UINT":
                case "UINT16":
                case "USHORT":
                case "UNSIGNED16":
                    return "WORD";
                case "DWORD":
                case "UDINT":
                case "UINT32":
                case "ULONG":
                case "UNSIGNED32":
                    return "DWORD";
                case "STRING":
                case "WSTRING":
                case "STR":
                case "TEXT":
                case "CHAR":
                case "WCHAR":
                    return "STRING";
                default:
                    return s;
            }
        }

        internal static string NormalizeAddress(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var trimmed = WhitespaceRegex.Replace(raw.Trim(), string.Empty).ToUpperInvariant();
            var iec = IecAddressRegex.Match(trimmed);
            if (iec.Success)
            {
                var periph = iec.Groups[1].Value.ToUpperInvariant();
                var area = iec.Groups[2].Value.ToUpperInvariant();
                var width = iec.Groups[3].Value.ToUpperInvariant();
                var num = iec.Groups[4].Value;
                // Treat %IX0.0, IX0.0, %I0.0, and I0.0 identically
                if (width == "X" && num.Contains("."))
                    width = string.Empty;
                return periph + area + width + num;
            }

            if (trimmed.StartsWith("%", StringComparison.Ordinal) && trimmed.Length > 1)
                return trimmed.Substring(1);

            return trimmed;
        }

        // ------------------------------------------------------------------
        // JSON Helpers & File Discovery
        // ------------------------------------------------------------------

        private static bool TryUnwrapManifestElement(JsonElement root, out JsonElement manifest)
        {
            manifest = default;
            if (root.ValueKind != JsonValueKind.Object)
                return false;

            if (LooksLikeManifest(root))
            {
                manifest = root;
                return true;
            }

            // Unwrap standard CLI envelopes: { ok: true, data: { ... } }, { result: { ... } }, { manifest: { ... } }
            foreach (var wrapperKey in new[] { "data", "result", "manifest", "payload" })
            {
                if (TryGetObject(root, wrapperKey, out var inner))
                {
                    if (LooksLikeManifest(inner))
                    {
                        manifest = inner;
                        return true;
                    }
                    if (TryGetObject(inner, "manifest", out var nested) && LooksLikeManifest(nested))
                    {
                        manifest = nested;
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool LooksLikeManifest(JsonElement obj)
        {
            var schema = GetString(obj, "schema");
            if (!string.IsNullOrWhiteSpace(schema) && schema.StartsWith("io-manifest/", StringComparison.OrdinalIgnoreCase))
                return true;

            if (TryGetPropertyIgnoreCase(obj, "signals", out var sigs) && sigs.ValueKind == JsonValueKind.Array)
                return true;

            return false;
        }

        private static AuditSignal ParseSignal(JsonElement item)
        {
            var scadaPath = GetString(item, "scadaPath") ?? GetString(item, "path") ?? string.Empty;
            var tag = GetString(item, "tag")
                ?? GetString(item, "name")
                ?? GetString(item, "signal")
                ?? GetString(item, "symbol");

            if (string.IsNullOrWhiteSpace(tag) && !string.IsNullOrWhiteSpace(scadaPath))
            {
                var idx = scadaPath.LastIndexOfAny(new[] { '/', '\\', '.' });
                tag = idx >= 0 && idx + 1 < scadaPath.Length ? scadaPath.Substring(idx + 1) : scadaPath;
            }

            if (string.IsNullOrWhiteSpace(tag))
                return null;

            var address = GetString(item, "address")
                ?? GetString(item, "plcAddress")
                ?? GetString(item, "ioAddress")
                ?? GetString(item, "hwAddress")
                ?? string.Empty;

            var direction = GetString(item, "direction")
                ?? GetString(item, "dir")
                ?? GetString(item, "ioType")
                ?? string.Empty;

            var dataType = GetString(item, "dataType")
                ?? GetString(item, "datatype")
                ?? GetString(item, "type")
                ?? string.Empty;

            var normTag = NormalizeTag(tag);
            return new AuditSignal
            {
                Tag = tag.Trim(),
                NormalizedTag = normTag,
                StrippedTag = StripKnownTagPrefix(normTag),
                CanonicalTag = CanonicalizeTagKey(normTag),
                CanonicalLeafTag = CanonicalizeLeafTagKey(normTag),
                Address = address.Trim(),
                NormalizedAddress = NormalizeAddress(address),
                Direction = direction.Trim(),
                NormalizedDirection = NormalizeDirection(direction),
                DataType = dataType.Trim(),
                NormalizedDataType = NormalizeDataType(dataType),
                Description = (GetString(item, "description") ?? GetString(item, "comment") ?? string.Empty).Trim(),
                DeviceId = (GetString(item, "deviceId") ?? GetString(item, "device") ?? string.Empty).Trim(),
                Panel = (GetString(item, "panel") ?? string.Empty).Trim(),
                Sheet = (GetString(item, "sheet") ?? string.Empty).Trim(),
                Terminal = (GetString(item, "terminal") ?? string.Empty).Trim(),
                ScadaPath = scadaPath.Trim()
            };
        }

        private static void CollectCandidateJsonFiles(string dir, int depth, int maxDepth, List<string> acc)
        {
            try
            {
                foreach (var file in Directory.GetFiles(dir, "*.json"))
                {
                    var name = Path.GetFileName(file);
                    if (name.IndexOf("manifest", StringComparison.OrdinalIgnoreCase) >= 0)
                        acc.Add(file);
                }
            }
            catch
            {
                return;
            }

            if (depth >= maxDepth) return;

            try
            {
                foreach (var sub in Directory.GetDirectories(dir))
                {
                    var name = Path.GetFileName(sub);
                    if (SkippedDirs.Contains(name)) continue;
                    CollectCandidateJsonFiles(sub, depth + 1, maxDepth, acc);
                }
            }
            catch
            {
                // ignore unreadable subdirectories
            }
        }

        private static string InferDisciplineFromPath(string fullPath)
        {
            var stem = Path.GetFileNameWithoutExtension(fullPath) ?? "manifest";
            var lower = stem.ToLowerInvariant();
            foreach (var known in new[] { "tia", "codesys", "twincat", "eplan", "elipse", "ignition", "cad", "revit", "proj", "solid" })
            {
                if (lower == known || lower.StartsWith(known + "-", StringComparison.Ordinal) || lower.StartsWith(known + "_", StringComparison.Ordinal) || lower.StartsWith(known + ".", StringComparison.Ordinal))
                    return known;
            }
            return lower.Replace(".io-manifest", string.Empty).Replace("io-manifest", string.Empty).Trim('-', '_', '.') is var cleaned && cleaned.Length > 0
                ? cleaned
                : "manifest";
        }

        private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
        {
            if (obj.ValueKind == JsonValueKind.Object)
            {
                if (obj.TryGetProperty(name, out value))
                    return true;
                foreach (var prop in obj.EnumerateObject())
                {
                    if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = prop.Value;
                        return true;
                    }
                }
            }
            value = default;
            return false;
        }

        private static bool TryGetObject(JsonElement obj, string name, out JsonElement child)
        {
            if (TryGetPropertyIgnoreCase(obj, name, out child) && child.ValueKind == JsonValueKind.Object)
                return true;
            child = default;
            return false;
        }

        private static string GetString(JsonElement obj, string name)
        {
            if (!TryGetPropertyIgnoreCase(obj, name, out var v))
                return null;
            if (v.ValueKind == JsonValueKind.String)
                return v.GetString();
            if (v.ValueKind == JsonValueKind.Number || v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False)
                return v.ToString();
            return null;
        }
    }
}
