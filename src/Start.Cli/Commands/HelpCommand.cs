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
    internal static class HelpCommand
    {
        // ------------------------------------------------------------------
        // 11. help & 12. version
        // ------------------------------------------------------------------
        public static CommandOutput Version()
        {
            return new CommandOutput
            {
                ExitCode = 0,
                Payload = new
                {
                    ok = true,
                    name = "codyte",
                    product = "Codyte CLI Hub (START Automacao)",
                    version = Catalog.HubVersion,
                    license = "MIT",
                    site = Catalog.DefaultSiteBase + "/codyte/"
                }
            };
        }

        public static CommandOutput Help(string[] args)
        {
            var wantSchema = HubCommands.HasFlag(args, "--schema");
            var verb = HubCommands.FirstPositional(args);

            var verbs = new Dictionary<string, (string Mode, string Summary, string Usage, string[] Flags)>(StringComparer.OrdinalIgnoreCase)
            {
                ["detect"]  = ("read-only", "Detect installed engineering suites, START CLIs, licenses, and AI agent hosts.", "codyte detect", Array.Empty<string>()),
                ["menu"]    = ("interactive", "Open interactive arrow-key tree menu to detect, install, update, uninstall CLIs and manage skills.", "codyte menu", Array.Empty<string>()),
                ["install"] = ("dry-run/--apply", "Download, SHA-256 verify, install a START CLI or Proj-CLI, and auto-sync agent skills/rules.", "codyte install <cad|tia|revit|solid|codesys|elipse|eplan|ignition|twincat|proj|all> [--apply] [--no-skill-sync]", new[] { "--apply", "--no-skill-sync" }),
                ["trial"]   = ("interactive/loopback", "Launch Turnstile-protected 14-day browser trial with RFC 8252 loopback or pickup code.", "codyte trial <cli> [--email <addr>] [--headless] [--dry-run]", new[] { "--email", "--headless", "--dry-run", "--timeout" }),
                ["license"] = ("dry-run/--apply", "Install a local .lic file or redeem a one-time START-XXXX-XXXX pickup code.", "codyte license <cli> (--file <path> | --pickup <code>) [--apply]", new[] { "--file", "--pickup", "--apply" }),
                ["update"]  = ("dry-run/--apply", "Universal 1-command update across codyte, Proj-CLI, and all installed START CLIs (PATH & .lic safe).", "codyte update [cli|--all] [--apply]", new[] { "--all", "--apply" }),
                ["bench"]   = ("read-only/--dry-run", "Show telemetry p50/p95 table or benchmark direct-exe vs shim-ps1 vs daemon with parity check.", "codyte bench [<cli>|summary] [--cli <id>] [--runs <N>] [--args \"<...>\"] [--compare ...] [--format table|json] [--dry-run]", new[] { "--summary", "--cli", "--runs", "--args", "--compare", "--format", "--dry-run" }),
                ["doctor"]  = ("read-only/--fix/--dry-run", "Unified 1-call diagnostic across PATH, binaries, licenses, and companion skills, with --fix safe self-repair.", "codyte doctor [cli|--all] [--fix] [--dry-run] [--offline]", new[] { "--all", "--fix", "--dry-run", "--offline" }),
                ["skills"]  = ("read-only/dry-run/--apply", "Inspect ROI proof or install/sync onecall, navindex, handoff + CLI skills.", "codyte skills <info|install|sync> [--apply] [--host <name>]", new[] { "--apply", "--host" }),
                ["proj"]    = ("forwarding", "Forward PDF/Excel/DOCX/DWG/.zip indexing & audit commands to Proj-CLI.", "codyte proj <verb ...>", Array.Empty<string>()),
                ["audit"]   = ("read-only/--dry-run", "Cross-discipline io-manifest/v1 auditor across START CLIs with offline FAT HTML & 4-tab XLSX reports.", "codyte audit [--baseline <file>|--manifest <file>] [--compare <f1,f2>] [--dir <folder>] [--strict] [--out <audit.json>] [--html <report.html>] [--xlsx <report.xlsx>] [--max-findings <N>] [--dry-run]", new[] { "--baseline", "--manifest", "--compare", "--dir", "--strict", "--out", "--html", "--xlsx", "--max-findings", "--dry-run" }),
                ["convert"] = ("dry-run/--apply", "Convert io-manifest/v1 JSON into TwinCAT .TcGVL, Ignition tags.json, CODESYS TC6 XML, TIA CSV, or Elipse CSV.", "codyte convert --from <io-manifest.json> --to <twincat|ignition|codesys|tia|elipse> --out <dir> [--apply]", new[] { "--from", "--to", "--out", "--gvl", "--folder", "--provider", "--apply" }),
                ["recipe"]  = ("read-only", "List or load curated engineer & AI agent workflow recipes (each <= 2 KB UTF-8).", "codyte recipe [list|<id>] [--json]", new[] { "--json" }),
                ["fat"]     = ("dry-run/--mock/--apply", "Run declarative Contract 2 FAT scenarios via fat-runner.ps1.", "codyte fat --scenario <path> [--mock|--apply]", new[] { "--scenario", "--mock", "--apply" }),
                ["profile"] = ("read-only/dry-run/--apply", "Init, show, or validate .codyte.json project profile (codyte-profile/v1, readOnly guard).", "codyte profile <init|show|validate> [--dir <path>] [--apply] [--force]", new[] { "--dir", "--apply", "--force" }),
                ["trace"]   = ("read-only/--dry-run", "Trace a tag across docs (proj/cad), PLC (tia trace-index), and HMI (wincc-classic/elipse).", "codyte trace <tag> [--dir <path>] [--db <path>] [--dry-run]", new[] { "--dir", "--db", "--dry-run" }),
                ["feedback"]= ("dry-run/--apply", "Generate a locally redacted Markdown feedback draft (never auto-uploads).", "codyte feedback [--out <path>] [--dir <path>] [--bench <cli>] [--apply]", new[] { "--out", "--dir", "--bench", "--apply" }),
                ["mcp"]     = ("stdio/json-rpc", "Run resident MCP JSON-RPC 2.0 gateway (cli_run, cli_batch, cli_daemon, cli_detect).", "codyte mcp", Array.Empty<string>()),
                ["version"] = ("read-only", "Show Codyte CLI Hub version and metadata.", "codyte version", Array.Empty<string>()),
                ["help"]    = ("read-only", "Show JSON verb catalog or per-verb schema (< 2 KB).", "codyte help [--json] [<verb> --schema]", new[] { "--json", "--schema" })
            };

            if (!string.IsNullOrWhiteSpace(verb))
            {
                if (!verbs.TryGetValue(verb, out var info))
                    return HubCommands.Error(2, "help", "Unknown verb: " + verb, new[] { "codyte help --json" });

                return new CommandOutput
                {
                    ExitCode = 0,
                    Payload = new
                    {
                        ok = true,
                        verb,
                        schema = wantSchema ? "start-cli/verb-schema/v1" : null,
                        mode = info.Mode,
                        summary = info.Summary,
                        usage = info.Usage,
                        flags = info.Flags
                    }
                };
            }

            return new CommandOutput
            {
                ExitCode = 0,
                Payload = new
                {
                    ok = true,
                    hub = "codyte",
                    version = Catalog.HubVersion,
                    verbCount = verbs.Count,
                    verbs = verbs.Select(kv => new { verb = kv.Key, mode = kv.Value.Mode, summary = kv.Value.Summary }).ToArray()
                }
            };
        }
    }
}
