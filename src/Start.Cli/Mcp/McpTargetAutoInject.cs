using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Start.Cli.Mcp
{
    internal sealed class AutoInjectResult
    {
        public string[] Args { get; set; }
        public bool Injected { get; set; }
        public string Flag { get; set; }
        public string TargetPath { get; set; }
        public string Source { get; set; }
        public object AppliedProfile { get; set; }
    }

    internal static class McpTargetAutoInject
    {
        private static readonly HashSet<string> SkipVerbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "help", "--help", "-h", "version", "--version", "-v",
            "env", "diag", "info", "capabilities", "license", "licenses",
            "init", "daemon", "--daemon-serve", "install", "update", "doctor", "feedback"
        };

        private static readonly Dictionary<string, (string Flag, string[] Extensions)> CliTargetRules =
            new Dictionary<string, (string Flag, string[] Extensions)>(StringComparer.OrdinalIgnoreCase)
            {
                ["tia"]     = ("--project", new[] { ".ap20", ".ap21", ".ap19", ".al21" }),
                ["cad"]     = ("--file",    new[] { ".dwg", ".dxf" }),
                ["eplan"]   = ("--project", new[] { ".elk", ".edb", ".zw1" }),
                ["elipse"]  = ("--file",    new[] { ".e3", ".dom", ".prj" }),
                ["revit"]   = ("--file",    new[] { ".rvt", ".rfa", ".rte", ".ifc" }),
                ["solid"]   = ("--file",    new[] { ".sldasm", ".sldprt", ".slddrw" }),
                ["codesys"]  = ("--project", new[] { ".project" }),
                ["ignition"] = ("--file",    new[] { ".gwbk" }),
                ["twincat"]  = ("--project", new[] { ".tsproj", ".plcproj" })
            };

        private static readonly HashSet<string> AllTargetExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".ap20", ".ap21", ".ap19", ".al21", ".dwg", ".dxf", ".e3",
            ".dom", ".prj", ".rvt", ".rfa", ".rte", ".ifc", ".elk",
            ".edb", ".zw1", ".sldasm", ".sldprt", ".slddrw", ".project",
            ".gwbk", ".tsproj", ".plcproj"
        };

        public static AutoInjectResult Resolve(
            string canonicalCli,
            string[] cliArgs,
            string effectiveCwd,
            ProfileLoadResult profileLoad)
        {
            var safeArgs = cliArgs ?? Array.Empty<string>();
            var baseSummary = ProjectProfile.BuildAppliedProfileSummary(profileLoad);

            if (string.IsNullOrWhiteSpace(canonicalCli) ||
                string.Equals(canonicalCli, "codyte", StringComparison.OrdinalIgnoreCase) ||
                !CliTargetRules.TryGetValue(canonicalCli, out var rule) ||
                safeArgs.Length == 0)
            {
                return NoInject(safeArgs, baseSummary);
            }

            if (SkipVerbs.Contains(safeArgs[0].Trim()) || HasExplicitTarget(safeArgs))
                return NoInject(safeArgs, baseSummary);

            string chosenPath = null;
            string source = null;

            // 1. Explicit target declared in .codyte.json (defaultTargets[cli] or projectFile)
            if (profileLoad != null && profileLoad.Found && profileLoad.Profile != null && string.IsNullOrEmpty(profileLoad.ParseError))
            {
                var profileDir = Path.GetDirectoryName(Path.GetFullPath(profileLoad.Path)) ?? effectiveCwd;
                if (profileLoad.Profile.DefaultTargets != null)
                {
                    foreach (var kv in profileLoad.Profile.DefaultTargets)
                    {
                        if (string.Equals(ProjectProfile.NormalizeCliId(kv.Key), canonicalCli, StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrWhiteSpace(kv.Value))
                        {
                            var cand = Path.IsPathRooted(kv.Value)
                                ? kv.Value
                                : Path.GetFullPath(Path.Combine(profileDir, kv.Value));
                            if (File.Exists(cand))
                            {
                                chosenPath = cand;
                                source = "profile-default-target";
                                break;
                            }
                        }
                    }
                }

                if (chosenPath == null && !string.IsNullOrWhiteSpace(profileLoad.Profile.ProjectFile))
                {
                    var cand = Path.IsPathRooted(profileLoad.Profile.ProjectFile)
                        ? profileLoad.Profile.ProjectFile
                        : Path.GetFullPath(Path.Combine(profileDir, profileLoad.Profile.ProjectFile));
                    if (File.Exists(cand) && rule.Extensions.Contains(Path.GetExtension(cand), StringComparer.OrdinalIgnoreCase))
                    {
                        chosenPath = cand;
                        source = "profile-project-file";
                    }
                }
            }

            // 2. Exactly 1 matching target file in effectiveCwd
            if (chosenPath == null && !string.IsNullOrWhiteSpace(effectiveCwd) && Directory.Exists(effectiveCwd))
            {
                try
                {
                    var matches = Directory.EnumerateFiles(effectiveCwd, "*.*", SearchOption.TopDirectoryOnly)
                        .Where(f => rule.Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                        .Take(2)
                        .ToList();
                    if (matches.Count == 1)
                    {
                        chosenPath = Path.GetFullPath(matches[0]);
                        source = "cwd-single-target";
                    }
                }
                catch { }
            }

            if (string.IsNullOrWhiteSpace(chosenPath))
                return NoInject(safeArgs, baseSummary);

            var updated = new string[safeArgs.Length + 2];
            Array.Copy(safeArgs, updated, safeArgs.Length);
            updated[safeArgs.Length] = rule.Flag;
            updated[safeArgs.Length + 1] = chosenPath;

            var summary = BuildEnrichedSummary(profileLoad, rule.Flag, chosenPath, source);
            return new AutoInjectResult
            {
                Args = updated,
                Injected = true,
                Flag = rule.Flag,
                TargetPath = chosenPath,
                Source = source,
                AppliedProfile = summary
            };
        }

        private static bool HasExplicitTarget(string[] args)
        {
            foreach (var raw in args)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var a = raw.Trim();
                if (string.Equals(a, "--project", StringComparison.OrdinalIgnoreCase) ||
                    a.StartsWith("--project=", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, "--file", StringComparison.OrdinalIgnoreCase) ||
                    a.StartsWith("--file=", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, "--drawing", StringComparison.OrdinalIgnoreCase) ||
                    a.StartsWith("--drawing=", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, "--domain", StringComparison.OrdinalIgnoreCase) ||
                    a.StartsWith("--domain=", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, "--db", StringComparison.OrdinalIgnoreCase) ||
                    a.StartsWith("--db=", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (!a.StartsWith("-", StringComparison.Ordinal))
                {
                    var ext = Path.GetExtension(a);
                    if (!string.IsNullOrEmpty(ext) && AllTargetExtensions.Contains(ext))
                        return true;
                }
            }
            return false;
        }

        private static AutoInjectResult NoInject(string[] args, object baseSummary)
        {
            return new AutoInjectResult
            {
                Args = args,
                Injected = false,
                AppliedProfile = baseSummary
            };
        }

        private static object BuildEnrichedSummary(ProfileLoadResult load, string flag, string targetPath, string source)
        {
            if (load != null && load.Found)
            {
                return new
                {
                    found = true,
                    path = load.Path,
                    projectName = load.Profile?.ProjectName,
                    readOnly = load.Profile?.ReadOnly ?? false,
                    allowedClis = load.Profile?.AllowedClis ?? Array.Empty<string>(),
                    workerMajor = load.Profile?.WorkerMajor,
                    portalPid = load.Profile?.PortalPid,
                    approvedSources = load.Profile?.ApprovedSources ?? Array.Empty<string>(),
                    parseError = string.IsNullOrWhiteSpace(load.ParseError) ? null : load.ParseError,
                    autoInjected = true,
                    injectedFlag = flag,
                    injectedValue = targetPath,
                    injectedSource = source
                };
            }

            return new
            {
                found = false,
                autoInjected = true,
                injectedFlag = flag,
                injectedValue = targetPath,
                injectedSource = source
            };
        }
    }
}
