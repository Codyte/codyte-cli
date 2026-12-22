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
    internal static class TraceCommand
    {
        public static CommandOutput Trace(HubEnvironment env, string[] args)
        {
            var tag = HubCommands.FirstPositional(args);
            if (string.IsNullOrWhiteSpace(tag))
            {
                return HubCommands.Error(2, "trace", "Missing required <tag> argument.",
                    new[] { "codyte trace FT-101 --dir ." });
            }

            var dirOpt = HubCommands.GetOption(args, "--dir");
            var workDir = string.IsNullOrWhiteSpace(dirOpt)
                ? Directory.GetCurrentDirectory()
                : Path.GetFullPath(dirOpt);
            var dbOpt = HubCommands.GetOption(args, "--db");
            var dryRun = HubCommands.HasFlag(args, "--dry-run");

            var profileLoad = ProjectProfile.LoadFromDir(workDir);
            var profile = (profileLoad.Found && string.IsNullOrEmpty(profileLoad.ParseError)) ? profileLoad.Profile : null;
            var appliedProfile = ProjectProfile.BuildAppliedProfileSummary(profileLoad);
            var workerMajor = profile?.WorkerMajor ?? McpServer.ResolveWorkerMajor(env, "tia");
            var approvedSources = (profile?.ApprovedSources ?? Array.Empty<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .ToArray();

            var searchRoots = TraceRunner.CollectTraceRoots(workDir, profileLoad.Path, profile?.DocRoots);
            string resolvedDb = dbOpt;
            if (string.IsNullOrWhiteSpace(resolvedDb))
            {
                resolvedDb = searchRoots
                    .Select(r => Path.Combine(r, "proj.db"))
                    .FirstOrDefault(File.Exists);
            }

            var tiaIndexFile = TraceRunner.FindFirstMatchingFile(searchRoots, new[] { "tia-index.json", "project-index.json", "matrix-index.json" });
            var cadDrawingFile = TraceRunner.FindFirstExtensionFile(searchRoots, new[] { ".dwg", ".dxf" });
            var elipseDomFile = TraceRunner.FindFirstExtensionFile(searchRoots, new[] { ".dom", ".prj" });
            var winccXmlDir = TraceRunner.FindWinccXmlDir(searchRoots);

            var projSpec = Catalog.FindProduct("proj");
            var tiaSpec = Catalog.FindProduct("tia");
            var cadSpec = Catalog.FindProduct("cad");
            var elipseSpec = Catalog.FindProduct("elipse");

            var projLaunch = McpServer.ResolveCliLaunch(env, projSpec);
            var tiaLaunch = McpServer.ResolveCliLaunch(env, tiaSpec);
            var cadLaunch = McpServer.ResolveCliLaunch(env, cadSpec);
            var elipseLaunch = McpServer.ResolveCliLaunch(env, elipseSpec);

            var projAllowed = ProjectProfile.IsCliAllowed(profile, "proj", out var projBlockReason);
            var cadAllowed = ProjectProfile.IsCliAllowed(profile, "cad", out var cadBlockReason);
            var tiaAllowed = ProjectProfile.IsCliAllowed(profile, "tia", out var tiaBlockReason);
            var elipseAllowed = ProjectProfile.IsCliAllowed(profile, "elipse", out var elipseBlockReason);

            var projCaps = TraceRunner.DetectTraceCapabilities(env, "proj", projLaunch, !dryRun && projAllowed);
            var cadCaps = TraceRunner.DetectTraceCapabilities(env, "cad", cadLaunch, false);
            var tiaCaps = TraceRunner.DetectTraceCapabilities(env, "tia", tiaLaunch, !dryRun && tiaAllowed);
            var elipseCaps = TraceRunner.DetectTraceCapabilities(env, "elipse", elipseLaunch, false);

            var effectiveTarget = new
            {
                tag,
                workDir,
                db = resolvedDb,
                workerMajor,
                portalPid = profile?.PortalPid,
                approvedSources,
                cadDrawing = cadDrawingFile,
                elipseDomain = elipseDomFile,
                winccXmlDir
            };

            // 1. Plan docs (proj)
            var projArgList = new List<string>();
            var projVerb = (!projCaps.Probed || projCaps.Verbs.Contains("tag"))
                ? "tag"
                : (projCaps.Verbs.Contains("search") ? "search" : null);
            string projUnavailableReason = null;
            if (projVerb == null)
            {
                projUnavailableReason = "Proj capabilities lack 'tag' and 'search'.";
            }
            else
            {
                projArgList.Add(projVerb);
                projArgList.Add(tag);
                if (!string.IsNullOrWhiteSpace(resolvedDb))
                {
                    projArgList.Add("--db");
                    projArgList.Add(resolvedDb);
                }
                if (approvedSources.Length > 0 && projVerb == "tag")
                {
                    projArgList.Add("--sources");
                    projArgList.Add(string.Join(",", approvedSources));
                }
            }
            var projArgs = projArgList.ToArray();

            // 2. Plan CAD (cad) — never `cad search`
            string[] cadArgs = Array.Empty<string>();
            string cadVerb = null;
            string cadUnavailableReason = null;
            if (cadLaunch != null && cadAllowed)
            {
                if (string.IsNullOrWhiteSpace(cadDrawingFile))
                {
                    cadUnavailableReason = "No .dwg/.dxf drawing found in workDir/docRoots for index-query.";
                }
                else if (!cadCaps.Probed || cadCaps.Verbs.Contains("index-query"))
                {
                    cadVerb = "index-query";
                    cadArgs = new[] { "index-query", "--file", cadDrawingFile, "--text", tag };
                }
                else
                {
                    cadUnavailableReason = "CAD capabilities lack 'index-query'.";
                }
            }

            // 3. Plan PLC (tia) — capability-selected `trace-index`, NEVER `tia search`
            string[] tiaArgs = Array.Empty<string>();
            string tiaVerb = null;
            string tiaUnavailableReason = null;
            if (tiaLaunch != null && tiaAllowed)
            {
                if (!tiaCaps.Probed || tiaCaps.Verbs.Contains("trace-index"))
                {
                    tiaVerb = "trace-index";
                    tiaArgs = string.IsNullOrWhiteSpace(tiaIndexFile)
                        ? new[] { "trace-index", "--query", tag }
                        : new[] { "trace-index", "--query", tag, "--index", tiaIndexFile };
                }
                else if (tiaCaps.Verbs.Contains("xref"))
                {
                    tiaVerb = "xref";
                    tiaArgs = new[] { "xref", tag };
                }
                else
                {
                    tiaUnavailableReason = "TIA capabilities lack 'trace-index' and 'xref'.";
                }
            }

            // 4. Plan HMI (WinCC Classic via `tia hmi-property-report` and/or Elipse via `elipse trace`)
            var hasWinccClassic = tiaLaunch != null && tiaAllowed &&
                (!string.IsNullOrWhiteSpace(winccXmlDir) || tiaCaps.Verbs.Contains("hmi-property-report"));
            string[] winccArgs = Array.Empty<string>();
            if (hasWinccClassic)
            {
                winccArgs = string.IsNullOrWhiteSpace(winccXmlDir)
                    ? new[] { "hmi-property-report" }
                    : new[] { "hmi-property-report", "--xml-dir", winccXmlDir };
            }

            string[] elipseArgs = Array.Empty<string>();
            string elipseVerb = null;
            string elipseUnavailableReason = null;
            if (elipseLaunch != null && elipseAllowed)
            {
                if (string.IsNullOrWhiteSpace(elipseDomFile))
                {
                    elipseUnavailableReason = "No .dom/.prj domain file found in workDir/docRoots for Elipse trace.";
                }
                else if (!elipseCaps.Probed || elipseCaps.Verbs.Contains("trace"))
                {
                    elipseVerb = "trace";
                    elipseArgs = new[] { "trace", elipseDomFile, tag };
                }
                else if (elipseCaps.Verbs.Contains("index-query"))
                {
                    elipseVerb = "index-query";
                    elipseArgs = new[] { "index-query", elipseDomFile, tag };
                }
                else
                {
                    elipseUnavailableReason = "Elipse capabilities lack 'trace' and 'index-query'.";
                }
            }

            if (dryRun)
            {
                var hmiPlanCli = hasWinccClassic ? "tia" : "elipse";
                var hmiPlanAdapter = hasWinccClassic ? "wincc-classic" : "elipse";
                var hmiPlanArgs = hasWinccClassic ? winccArgs : elipseArgs;
                var hmiPlanInstalled = hasWinccClassic ? true : (elipseLaunch != null);
                var hmiPlanAllowed = hasWinccClassic ? tiaAllowed : elipseAllowed;
                var hmiPlanUnavailable = hasWinccClassic ? null : elipseUnavailableReason;

                return new CommandOutput
                {
                    ExitCode = 0,
                    Payload = new
                    {
                        ok = true,
                        verb = "trace",
                        dryRun = true,
                        tag,
                        workDir,
                        profilePath = profileLoad.Found ? profileLoad.Path : null,
                        appliedProfile,
                        effectiveTarget,
                        workerMajor,
                        db = resolvedDb,
                        docRoots = profile?.DocRoots ?? Array.Empty<string>(),
                        approvedSources,
                        plan = new object[]
                        {
                            new
                            {
                                discipline = "docs",
                                cli = "proj",
                                adapter = "proj",
                                installed = projLaunch != null,
                                allowed = projAllowed,
                                code = projAllowed ? null : "PROFILE_CLI_NOT_ALLOWED",
                                available = projLaunch != null && projAllowed && projUnavailableReason == null,
                                unavailableReason = projUnavailableReason,
                                args = projArgs
                            },
                            new
                            {
                                discipline = "cad",
                                cli = "cad",
                                adapter = "cad",
                                installed = cadLaunch != null,
                                allowed = cadAllowed,
                                code = cadAllowed ? null : "PROFILE_CLI_NOT_ALLOWED",
                                available = cadLaunch != null && cadAllowed && cadUnavailableReason == null,
                                unavailableReason = cadUnavailableReason,
                                args = cadArgs
                            },
                            new
                            {
                                discipline = "plc",
                                cli = "tia",
                                adapter = "tia",
                                installed = tiaLaunch != null,
                                allowed = tiaAllowed,
                                code = tiaAllowed ? null : "PROFILE_CLI_NOT_ALLOWED",
                                available = tiaLaunch != null && tiaAllowed && tiaUnavailableReason == null,
                                unavailableReason = tiaUnavailableReason,
                                args = tiaArgs
                            },
                            new
                            {
                                discipline = "hmi",
                                cli = hmiPlanCli,
                                adapter = hmiPlanAdapter,
                                installed = hmiPlanInstalled,
                                allowed = hmiPlanAllowed,
                                code = hmiPlanAllowed ? null : "PROFILE_CLI_NOT_ALLOWED",
                                available = hmiPlanInstalled && hmiPlanAllowed && hmiPlanUnavailable == null,
                                unavailableReason = hmiPlanUnavailable,
                                args = hmiPlanArgs
                            }
                        }
                    }
                };
            }

            var approvedSourcesMode = approvedSources.Length == 0 ? "none" : "cli-flag";
            var docsRes = TraceRunner.ExecuteProjTrace(
                env, projLaunch, projAllowed, projBlockReason, projVerb, projUnavailableReason,
                projArgs, workDir, tag, resolvedDb, approvedSources, ref approvedSourcesMode);
            var cadRes = TraceRunner.ExecuteSimpleTraceDiscipline(
                env, "cad", "cad", "cad", cadLaunch, cadAllowed, cadBlockReason, cadVerb, cadUnavailableReason, cadArgs, workDir, null);
            var plcRes = TraceRunner.ExecuteSimpleTraceDiscipline(
                env, "plc", "tia", "tia", tiaLaunch, tiaAllowed, tiaBlockReason, tiaVerb, tiaUnavailableReason, tiaArgs, workDir, null);

            TraceRunner.DisciplineTraceResult hmiRes;
            if (hasWinccClassic)
            {
                hmiRes = TraceRunner.ExecuteSimpleTraceDiscipline(
                    env, "hmi", "tia", "wincc-classic", tiaLaunch, tiaAllowed, tiaBlockReason,
                    "hmi-property-report", null, winccArgs, workDir, tag);
            }
            else if (elipseLaunch != null)
            {
                hmiRes = TraceRunner.ExecuteSimpleTraceDiscipline(
                    env, "hmi", "elipse", "elipse", elipseLaunch, elipseAllowed, elipseBlockReason,
                    elipseVerb, elipseUnavailableReason, elipseArgs, workDir, null);
            }
            else
            {
                hmiRes = new TraceRunner.DisciplineTraceResult
                {
                    Discipline = "hmi",
                    Cli = "elipse",
                    Adapter = "elipse",
                    Available = false,
                    Status = "not-installed"
                };
            }

            var brokenLinks = new List<object>();

            var docsReachable = docsRes.Status == "ok";
            var plcReachable = plcRes.Status == "ok";
            var hmiReachable = hmiRes.Status == "ok";
            var cadReachable = cadRes.Status == "ok";

            var totalDocsHits = docsRes.MatchCount + cadRes.MatchCount;

            if (docsReachable && plcReachable)
            {
                if (totalDocsHits > 0 && plcRes.MatchCount == 0)
                    brokenLinks.Add(new { from = "docs", to = "plc", tag, reason = "Tag found in docs but missing in PLC (tia)." });
                else if (plcRes.MatchCount > 0 && totalDocsHits == 0)
                    brokenLinks.Add(new { from = "plc", to = "docs", tag, reason = "Tag found in PLC (tia) but missing in docs (proj)." });
            }

            if (plcReachable && hmiReachable)
            {
                if (plcRes.MatchCount > 0 && hmiRes.MatchCount == 0)
                    brokenLinks.Add(new { from = "plc", to = "hmi", tag, reason = "Tag found in PLC (tia) but missing in HMI (" + hmiRes.Adapter + ")." });
                else if (hmiRes.MatchCount > 0 && plcRes.MatchCount == 0)
                    brokenLinks.Add(new { from = "hmi", to = "plc", tag, reason = "Tag found in HMI (" + hmiRes.Adapter + ") but missing in PLC (tia)." });
            }

            if (docsReachable && hmiReachable && !plcReachable)
            {
                if (totalDocsHits > 0 && hmiRes.MatchCount == 0)
                    brokenLinks.Add(new { from = "docs", to = "hmi", tag, reason = "Tag found in docs but missing in HMI (" + hmiRes.Adapter + ")." });
            }

            foreach (var d in new[] { docsRes, cadRes, plcRes, hmiRes })
            {
                foreach (var u in d.Unresolved.Take(5))
                    brokenLinks.Add(new { from = d.Discipline, to = "unresolved", tag, reason = u });
            }

            var allDisciplines = new[] { docsRes, cadRes, plcRes, hmiRes };
            var checkedCount = allDisciplines.Count(d => d.Status == "ok");
            var hitDisciplines = allDisciplines.Count(d => d.Status == "ok" && d.MatchCount > 0);
            var offlineOrMissing = allDisciplines
                .Where(d => d.Status != "ok")
                .Select(d => d.Discipline + ":" + d.Status)
                .ToArray();
            var unavailableAdapters = allDisciplines
                .Where(d => d.Status == "unavailable" || d.Status == "blocked" || d.Status == "offline")
                .Select(d => new { discipline = d.Discipline, cli = d.Cli, adapter = d.Adapter, status = d.Status, reason = d.Error })
                .ToArray();

            return new CommandOutput
            {
                ExitCode = 0,
                Payload = new
                {
                    ok = true,
                    verb = "trace",
                    tag,
                    profilePath = profileLoad.Found ? profileLoad.Path : null,
                    appliedProfile,
                    effectiveTarget,
                    approvedSources,
                    approvedSourcesMode,
                    chain = new
                    {
                        docs = new
                        {
                            status = docsRes.Status,
                            available = docsRes.Available,
                            cli = docsRes.Cli,
                            adapter = docsRes.Adapter,
                            verb = docsRes.Verb,
                            code = docsRes.ErrorCode,
                            db = resolvedDb,
                            matchCount = docsRes.MatchCount,
                            matches = docsRes.Matches,
                            error = docsRes.Error,
                            cad = new
                            {
                                status = cadRes.Status,
                                available = cadRes.Available,
                                cli = cadRes.Cli,
                                adapter = cadRes.Adapter,
                                verb = cadRes.Verb,
                                code = cadRes.ErrorCode,
                                matchCount = cadRes.MatchCount,
                                matches = cadRes.Matches,
                                error = cadRes.Error
                            }
                        },
                        plc = new
                        {
                            status = plcRes.Status,
                            available = plcRes.Available,
                            cli = plcRes.Cli,
                            adapter = plcRes.Adapter,
                            verb = plcRes.Verb,
                            code = plcRes.ErrorCode,
                            workerMajor,
                            matchCount = plcRes.MatchCount,
                            matches = plcRes.Matches,
                            error = plcRes.Error
                        },
                        hmi = new
                        {
                            status = hmiRes.Status,
                            available = hmiRes.Available,
                            cli = hmiRes.Cli,
                            adapter = hmiRes.Adapter,
                            verb = hmiRes.Verb,
                            code = hmiRes.ErrorCode,
                            matchCount = hmiRes.MatchCount,
                            matches = hmiRes.Matches,
                            error = hmiRes.Error
                        },
                        brokenLinks,
                        unavailableAdapters,
                        coverage = new
                        {
                            disciplinesChecked = checkedCount,
                            disciplinesWithHits = hitDisciplines,
                            disciplinesOfflineOrMissing = offlineOrMissing,
                            ratio = checkedCount > 0 ? Math.Round((double)hitDisciplines / checkedCount, 2) : 0.0,
                            complete = checkedCount > 0 && brokenLinks.Count == 0 && hitDisciplines == checkedCount
                        }
                    }
                }
            };
        }
    }
}
