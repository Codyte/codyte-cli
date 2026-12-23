using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Start.Cli.Commands
{
    internal static class AuditCommand
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private static readonly JsonSerializerOptions PrettyJsonOpts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };

        public static CommandOutput Audit(HubEnvironment env, string[] args)
        {
            var safeArgs = args ?? Array.Empty<string>();
            var baselineOpt = HubCommands.GetOption(safeArgs, "--baseline");
            var manifestOpt = HubCommands.GetOption(safeArgs, "--manifest");
            var compareOpts = HubCommands.GetOptions(safeArgs, "--compare");
            var dirOpt = HubCommands.GetOption(safeArgs, "--dir");
            var outOpt = HubCommands.GetOption(safeArgs, "--out");
            var htmlOpt = HubCommands.GetOption(safeArgs, "--html");
            var xlsxOpt = HubCommands.GetOption(safeArgs, "--xlsx");
            var maxFindingsOpt = HubCommands.GetOption(safeArgs, "--max-findings");
            var strict = HubCommands.HasFlag(safeArgs, "--strict");
            var dryRun = HubCommands.HasFlag(safeArgs, "--dry-run");

            var comparePaths = new List<string>();
            foreach (var raw in compareOpts)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                foreach (var part in raw.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var trimmed = part.Trim();
                    if (trimmed.Length > 0)
                        comparePaths.Add(trimmed);
                }
            }

            var hasEngineFlags = !string.IsNullOrWhiteSpace(baselineOpt)
                || comparePaths.Count > 0
                || !string.IsNullOrWhiteSpace(dirOpt)
                || !string.IsNullOrWhiteSpace(outOpt)
                || !string.IsNullOrWhiteSpace(htmlOpt)
                || !string.IsNullOrWhiteSpace(xlsxOpt)
                || strict
                || dryRun
                || !string.IsNullOrWhiteSpace(maxFindingsOpt);

            // Preserve 100% backward compatibility when invoked bare (or with --manifest alone when file is not present)
            if (!hasEngineFlags)
            {
                if (string.IsNullOrWhiteSpace(manifestOpt) || !File.Exists(Path.GetFullPath(manifestOpt)))
                {
                    return BuildLegacyOrchestrationResponse(env, manifestOpt);
                }
            }

            var maxFindings = AuditEngine.DefaultMaxFindings;
            if (!string.IsNullOrWhiteSpace(maxFindingsOpt))
            {
                if (!int.TryParse(maxFindingsOpt.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out maxFindings) || maxFindings < 0)
                {
                    return HubCommands.Error(2, "audit", "Invalid --max-findings value: " + maxFindingsOpt + " (must be an integer >= 0).",
                        new[] { "codyte audit --baseline plc.json --compare eplan.json --max-findings 50" });
                }
            }

            var effectiveBaselinePath = !string.IsNullOrWhiteSpace(baselineOpt) ? baselineOpt : manifestOpt;
            LoadedManifest baseline = null;
            var targets = new List<LoadedManifest>();
            var loadedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Load explicit baseline if provided
            if (!string.IsNullOrWhiteSpace(effectiveBaselinePath))
            {
                if (!AuditEngine.TryLoadManifest(effectiveBaselinePath, out baseline, out var err))
                {
                    return HubCommands.Error(1, "audit", err,
                        new[] { "codyte audit --baseline <plc.io-manifest.json> --compare <eplan.io-manifest.json>" });
                }
                loadedPaths.Add(baseline.FilePath);
            }

            // 2. Auto-discover from --dir if provided
            if (!string.IsNullOrWhiteSpace(dirOpt))
            {
                var fullDir = Path.GetFullPath(dirOpt);
                if (!Directory.Exists(fullDir))
                {
                    return HubCommands.Error(1, "audit", "Directory not found: " + fullDir,
                        new[] { "codyte audit --dir ./manifests" });
                }

                var discovered = AuditEngine.DiscoverManifests(fullDir, out _);
                if (discovered.Count == 0 && baseline == null)
                {
                    return HubCommands.Error(1, "audit", "No io-manifest/v1 JSON files found in: " + fullDir,
                        new[] { "tia io-manifest --out tia.io-manifest.json", "eplan io-manifest project.elk --out eplan.io-manifest.json --apply" });
                }

                if (baseline == null)
                {
                    baseline = AuditEngine.SelectDefaultBaseline(discovered);
                    loadedPaths.Add(baseline.FilePath);
                }

                foreach (var m in discovered)
                {
                    if (loadedPaths.Add(m.FilePath))
                        targets.Add(m);
                }
            }

            // 3. Load explicit --compare targets
            foreach (var cmpPath in comparePaths)
            {
                if (!AuditEngine.TryLoadManifest(cmpPath, out var m, out var err))
                {
                    return HubCommands.Error(1, "audit", err,
                        new[] { "codyte audit --baseline <plc.io-manifest.json> --compare <target.io-manifest.json>" });
                }
                if (loadedPaths.Add(m.FilePath))
                    targets.Add(m);
            }

            if (baseline == null)
            {
                return HubCommands.Error(2, "audit", "Missing baseline manifest. Pass --baseline <file.json> (or --manifest <file.json>) or --dir <folder>.",
                    new[] { "codyte audit --baseline plc.io-manifest.json --compare eplan.io-manifest.json", "codyte audit --dir ./manifests --html report.html" });
            }

            var resolvedOut = !string.IsNullOrWhiteSpace(outOpt) ? Path.GetFullPath(outOpt) : null;
            var resolvedHtml = !string.IsNullOrWhiteSpace(htmlOpt) ? Path.GetFullPath(htmlOpt) : null;
            var resolvedXlsx = !string.IsNullOrWhiteSpace(xlsxOpt) ? Path.GetFullPath(xlsxOpt) : null;

            var fullReport = AuditEngine.Compare(baseline, targets, strict, dryRun, resolvedOut, resolvedHtml, resolvedXlsx);

            if (!dryRun)
            {
                if (!string.IsNullOrWhiteSpace(resolvedOut))
                {
                    try
                    {
                        var outDir = Path.GetDirectoryName(resolvedOut);
                        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
                        File.WriteAllText(resolvedOut, JsonSerializer.Serialize(fullReport, PrettyJsonOpts) + Environment.NewLine, Utf8NoBom);
                    }
                    catch (Exception ex)
                    {
                        return HubCommands.Error(1, "audit", "Failed to write --out file '" + resolvedOut + "': " + ex.Message,
                            new[] { "Check write permissions and retry." });
                    }
                }

                if (!string.IsNullOrWhiteSpace(resolvedHtml))
                {
                    try
                    {
                        var htmlDir = Path.GetDirectoryName(resolvedHtml);
                        if (!string.IsNullOrEmpty(htmlDir)) Directory.CreateDirectory(htmlDir);
                        var html = AuditHtmlReport.Render(fullReport);
                        File.WriteAllText(resolvedHtml, html, Utf8NoBom);
                    }
                    catch (Exception ex)
                    {
                        return HubCommands.Error(1, "audit", "Failed to write --html report '" + resolvedHtml + "': " + ex.Message,
                            new[] { "Check write permissions and retry." });
                    }
                }

                if (!string.IsNullOrWhiteSpace(resolvedXlsx))
                {
                    try
                    {
                        AuditXlsxReport.WriteFile(resolvedXlsx, fullReport, baseline, targets);
                    }
                    catch (Exception ex)
                    {
                        return HubCommands.Error(1, "audit", "Failed to write --xlsx workbook '" + resolvedXlsx + "': " + ex.Message,
                            new[] { "Check write permissions and retry." });
                    }
                }
            }

            var inlineReport = AuditEngine.BoundForInline(fullReport, maxFindings, AuditEngine.InlineMaxUtf8Bytes);
            var exitCode = (strict && !fullReport.Passed) ? 1 : 0;

            return new CommandOutput
            {
                ExitCode = exitCode,
                Payload = inlineReport
            };
        }

        private static CommandOutput BuildLegacyOrchestrationResponse(HubEnvironment env, string manifest)
        {
            var installed = Catalog.Products
                .Where(p => p.Id == "proj" || p.Id == "cad" || p.Id == "tia" || p.Id == "codesys" || p.Id == "twincat" || p.Id == "elipse" || p.Id == "ignition" || p.Id == "eplan")
                .Select(p => new
                {
                    id = p.Id,
                    command = HubCommands.FindInstalledCommand(env, p, env.ResolveProductInstallDir(p))
                })
                .ToArray();

            return new CommandOutput
            {
                ExitCode = 0,
                Payload = new
                {
                    ok = true,
                    verb = "audit",
                    contract = AuditEngine.ContractId,
                    manifest = manifest,
                    disciplines = installed,
                    next = string.IsNullOrWhiteSpace(manifest)
                        ? new[]
                        {
                            "tia io-manifest --out io.json",
                            "twincat io-manifest --out twincat.io.json",
                            "cad io-audit --manifest io.json --dxf ./panel.dxf",
                            "elipse io-audit --manifest io.json --domain ./project.dom",
                            "ignition io-audit --manifest io.json --path ./project",
                            "eplan io-manifest plc.csv --audit io.json",
                            "codyte proj io-audit --manifest io.json --db ./proj.db",
                            "codyte audit --dir ./manifests --html fat-audit.html"
                        }
                        : new[] { "codyte proj io-audit --manifest \"" + manifest + "\"" }
                }
            };
        }
    }
}
