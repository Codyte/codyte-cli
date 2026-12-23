using System;
using System.Collections.Generic;
using System.Linq;

namespace Start.Cli.Commands
{
    /// <summary>
    /// Curated engineer + AI agent workflow recipes.
    /// Contract: `recipe list` <= 2,500 B UTF-8; every individual `recipe <id>` <= 2,000 B UTF-8.
    /// </summary>
    internal static class RecipeCommand
    {
        public const int MaxListUtf8Bytes = 2500;
        public const int MaxRecipeUtf8Bytes = 2000;

        internal sealed class RecipeSpec
        {
            public string Id { get; set; }
            public string Title { get; set; }
            public string[] Clis { get; set; }
            public string[] Steps { get; set; }
            public string[] Deliverables { get; set; }
            public string[] Pitfalls { get; set; }
        }

        internal static readonly RecipeSpec[] Recipes = new[]
        {
            new RecipeSpec
            {
                Id = "pre-fat-audit",
                Title = "Pre-FAT Cross-Discipline I/O Audit",
                Clis = new[] { "codyte", "proj", "eplan", "tia", "elipse" },
                Steps = new[]
                {
                    "codyte proj io-manifest ./io-list.xlsx --out ./manifests/proj.io-manifest.json --apply",
                    "eplan io-manifest ./panel.elk --out ./manifests/eplan.io-manifest.json --apply",
                    "tia io-manifest --project ./plc.ap21 --out ./manifests/tia.io-manifest.json",
                    "elipse io-manifest --domain ./scada.dom --out ./manifests/elipse.io-manifest.json",
                    "codyte audit --dir ./manifests --html ./fat/audit.html --xlsx ./fat/audit.xlsx --strict"
                },
                Deliverables = new[] { "fat/audit.html (offline FAT report)", "fat/audit.xlsx (4-tab workbook)", "CI exit code 0/1 (--strict)" },
                Pitfalls = new[] { "Baseline priority is proj > eplan > PLC > SCADA; pass --baseline to override.", "Always re-export stale manifests before signing FAT." }
            },
            new RecipeSpec
            {
                Id = "loop-test-pack",
                Title = "Field Commissioning & Loop-Test Pack",
                Clis = new[] { "codyte", "eplan", "tia", "twincat" },
                Steps = new[]
                {
                    "eplan io-manifest ./panel.elk --out ./io/eplan.io-manifest.json --apply",
                    "tia io-manifest --project ./plc.ap21 --out ./io/tia.io-manifest.json",
                    "codyte audit --dir ./io --xlsx ./commissioning/loop-test.xlsx --html ./commissioning/fat.html"
                },
                Deliverables = new[] { "commissioning/loop-test.xlsx (Checklist Loop Test + Matriz IO)", "commissioning/fat.html" },
                Pitfalls = new[] { "Fix address-mismatch and direction-mismatch errors before printing field sheets.", "Keep tags normalized (no duplicate addresses)." }
            },
            new RecipeSpec
            {
                Id = "rev-diff-report",
                Title = "Engineering Revision Diff Report",
                Clis = new[] { "codyte", "tia", "codesys", "cad" },
                Steps = new[]
                {
                    "tia io-manifest --project ./revA/plc.ap21 --out ./diff/revA.io-manifest.json",
                    "tia io-manifest --project ./revB/plc.ap21 --out ./diff/revB.io-manifest.json",
                    "codyte audit --baseline ./diff/revA.io-manifest.json --compare ./diff/revB.io-manifest.json --html ./diff/rev-diff.html --xlsx ./diff/rev-diff.xlsx"
                },
                Deliverables = new[] { "diff/rev-diff.html", "diff/rev-diff.xlsx (added/removed/changed I/O)" },
                Pitfalls = new[] { "Pass explicit --baseline for Rev A so removals appear as missing-in-discipline and additions as orphan-in-discipline." }
            },
            new RecipeSpec
            {
                Id = "plc-to-scada-sync",
                Title = "PLC to SCADA Tag Scaffolding & Sync",
                Clis = new[] { "codyte", "tia", "twincat", "ignition", "elipse" },
                Steps = new[]
                {
                    "tia io-manifest --project ./plc.ap21 --out ./sync/plc.io-manifest.json",
                    "codyte convert --from ./sync/plc.io-manifest.json --to ignition --out ./sync/ign",
                    "codyte convert --from ./sync/plc.io-manifest.json --to ignition --out ./sync/ign --apply",
                    "ignition io-manifest --path ./sync/ign/tags.json --out ./sync/ign.io-manifest.json",
                    "codyte audit --baseline ./sync/plc.io-manifest.json --compare ./sync/ign.io-manifest.json --strict"
                },
                Deliverables = new[] { "sync/ign/tags.json (or Elipse_Tags.csv via --to elipse)", "100% match audit proof" },
                Pitfalls = new[] { "Inspect dry-run warnings for sanitized tags before running --apply.", "Verify OPC device name matches Gateway config." }
            },
            new RecipeSpec
            {
                Id = "cross-vendor-migrate",
                Title = "Cross-Vendor PLC I/O Migration",
                Clis = new[] { "codyte", "tia", "codesys", "twincat" },
                Steps = new[]
                {
                    "tia io-manifest --project ./legacy.ap21 --out ./mig/source.io-manifest.json",
                    "codyte convert --from ./mig/source.io-manifest.json --to twincat --out ./mig/tc3 --apply",
                    "codyte convert --from ./mig/source.io-manifest.json --to codesys --out ./mig/cs3 --apply",
                    "twincat qa --project ./mig/tc3",
                    "codesys io-manifest ./mig/cs3/GVL_IO.xml --out ./mig/cs3.io-manifest.json"
                },
                Deliverables = new[] { "mig/tc3/GVL_IO.TcGVL", "mig/cs3/GVL_IO.xml", "QA & parity report" },
                Pitfalls = new[] { "TwinCAT maps hardware I/O to symbolic AT %I*/%Q* for EtherCAT linking.", "Review IEC reserved-word renames in warnings[]." }
            },
            new RecipeSpec
            {
                Id = "alarm-safety-audit",
                Title = "Alarm & Safety Interlock Audit",
                Clis = new[] { "codyte", "tia", "twincat", "ignition", "elipse" },
                Steps = new[]
                {
                    "twincat qa --project ./plc",
                    "ignition qa --path ./scada",
                    "codyte trace ESTOP_01 --dir . --db ./proj.db",
                    "codyte audit --dir ./manifests --strict --html ./safety/io-audit.html"
                },
                Deliverables = new[] { "PLC + SCADA QA findings JSON", "End-to-end safety tag trace", "safety/io-audit.html" },
                Pitfalls = new[] { "Run static QA offline (Ring-0) before attaching to live PLCs.", "Confirm every safety DI/DO has an active SCADA alarm." }
            },
            new RecipeSpec
            {
                Id = "bom-consolidate",
                Title = "Multi-Discipline BOM Consolidation",
                Clis = new[] { "codyte", "proj", "eplan", "cad", "revit" },
                Steps = new[]
                {
                    "codyte proj index ./docs --db ./proj.db",
                    "codyte proj bom audit ./bom.xlsx",
                    "eplan bom ./panel.elk --out ./bom/eplan-bom.json",
                    "cad bom ./layout.dwg --out ./bom/cad-bom.json"
                },
                Deliverables = new[] { "proj.db FTS5 index", "Cross-checked electrical & CAD BOM JSON" },
                Pitfalls = new[] { "Re-index proj.db after new transmittals arrive.", "Normalize manufacturer part numbers before comparing quantities." }
            },
            new RecipeSpec
            {
                Id = "spec-to-plc-verify",
                Title = "Client Spec to PLC Compliance Gate",
                Clis = new[] { "codyte", "proj", "tia", "codesys", "twincat" },
                Steps = new[]
                {
                    "codyte proj index ./spec-pdfs --db ./proj.db",
                    "codyte proj io-manifest ./io-list.xlsx --out ./gate/proj.io-manifest.json --apply",
                    "tia io-manifest --project ./plc.ap21 --out ./gate/tia.io-manifest.json",
                    "codyte audit --dir ./gate --strict --xlsx ./gate/compliance.xlsx"
                },
                Deliverables = new[] { "gate/compliance.xlsx (Spec baseline vs PLC)", "Strict exit code 0/1" },
                Pitfalls = new[] { "proj automatically takes baseline priority over eplan/PLC in --dir mode.", "OCR scanned spec PDFs with proj before exporting." }
            },
            new RecipeSpec
            {
                Id = "as-built-pack",
                Title = "As-Built Handover Documentation Pack",
                Clis = new[] { "codyte", "proj", "cad", "eplan", "tia" },
                Steps = new[]
                {
                    "codyte profile init --dir . --apply",
                    "codyte audit --dir ./manifests --html ./asbuilt/fat-final.html --xlsx ./asbuilt/io-asbuilt.xlsx --out ./asbuilt/audit.json",
                    "codyte doctor --all"
                },
                Deliverables = new[] { ".codyte.json profile", "asbuilt/fat-final.html", "asbuilt/io-asbuilt.xlsx", "asbuilt/audit.json" },
                Pitfalls = new[] { "HTML & XLSX reports are 100% offline/zero-CDN for plant archives.", "Commit .codyte.json without local secrets or .lic files." }
            },
            new RecipeSpec
            {
                Id = "airgapped-install",
                Title = "Air-Gapped Plant Workstation Install",
                Clis = new[] { "codyte" },
                Steps = new[]
                {
                    "certutil -hashfile codyte-cli-win-x64.zip SHA256",
                    "Expand-Archive codyte-cli-win-x64.zip $env:LOCALAPPDATA\\START\\codyte-cli -Force",
                    "codyte license tia --file D:\\licenses\\tia.lic --apply",
                    "codyte detect",
                    "codyte doctor --all"
                },
                Deliverables = new[] { "Verified offline CLI install", "Activated local .lic", "Healthy doctor --all JSON" },
                Pitfalls = new[] { "Compare SHA-256 against the accompanying .zip.sha256 file.", "Never copy .lic files into git repositories." }
            }
        };

        public static CommandOutput Recipe(string[] args)
        {
            var safeArgs = args ?? Array.Empty<string>();
            var target = HubCommands.FirstPositional(safeArgs);

            if (string.IsNullOrWhiteSpace(target) || string.Equals(target, "list", StringComparison.OrdinalIgnoreCase))
            {
                return new CommandOutput
                {
                    ExitCode = 0,
                    Payload = new
                    {
                        ok = true,
                        verb = "recipe",
                        count = Recipes.Length,
                        recipes = Recipes.Select(r => new
                        {
                            id = r.Id,
                            title = r.Title,
                            clis = r.Clis
                        }).ToArray(),
                        next = new[] { "codyte recipe <id>" }
                    }
                };
            }

            var match = Recipes.FirstOrDefault(r => string.Equals(r.Id, target.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match == null)
            {
                return HubCommands.Error(2, "recipe",
                    "Unknown recipe '" + target + "'. Available: " + string.Join(", ", Recipes.Select(r => r.Id)) + ".",
                    new[] { "codyte recipe list" });
            }

            return new CommandOutput
            {
                ExitCode = 0,
                Payload = new
                {
                    ok = true,
                    verb = "recipe",
                    id = match.Id,
                    title = match.Title,
                    clis = match.Clis,
                    steps = match.Steps,
                    deliverables = match.Deliverables,
                    pitfalls = match.Pitfalls
                }
            };
        }
    }
}
