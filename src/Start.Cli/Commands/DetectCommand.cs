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
    internal static class DetectCommand
    {
        // ------------------------------------------------------------------
        // 1. detect
        // ------------------------------------------------------------------
        public static CommandOutput Detect(HubEnvironment env)
        {
            var suites = new List<object>();
            var clis = new List<object>();

            foreach (var p in Catalog.Products)
            {
                var suiteInstalled = DetectSuiteInstalled(env, p);
                var installDir = env.ResolveProductInstallDir(p);
                var dirExists = Directory.Exists(installDir);
                var binCmd = FindInstalledCommand(env, p, installDir);
                var licPath = env.ResolveLicensePath(p);
                var hasLic = licPath != null && File.Exists(licPath);

                if (p.Commercial)
                {
                    suites.Add(new
                    {
                        id = p.Id,
                        suite = p.SuiteDisplayName,
                        detected = suiteInstalled
                    });
                }

                clis.Add(new
                {
                    id = p.Id,
                    name = p.Name,
                    command = p.Command,
                    commercial = p.Commercial,
                    installed = dirExists && !string.IsNullOrEmpty(binCmd),
                    installDir = dirExists ? installDir : null,
                    executable = binCmd,
                    licensed = p.Commercial ? (bool?)hasLic : null,
                    licensePath = hasLic ? licPath : null
                });
            }

            var hosts = env.DetectAgentSkillRoots();
            var skillsStatus = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in Catalog.CompanionSkills)
            {
                skillsStatus[s.Id] = hosts.Values.Any(root => File.Exists(Path.Combine(root, s.Id, "SKILL.md")));
            }

            var trialSuggestions = new List<object>();
            foreach (var p in Catalog.Products)
            {
                if (p.Id != "tia" || !DetectSuiteInstalled(env, p)) continue;
                var licPath = env.ResolveLicensePath(p);
                var licensed = licPath != null && File.Exists(licPath);
                if (licensed) continue;
                var tiaInstalled = clis.Any(c => (string)c.GetType().GetProperty("id").GetValue(c) == "tia"
                    && (bool)c.GetType().GetProperty("installed").GetValue(c));
                trialSuggestions.Add(new
                {
                    id = p.Id,
                    product = p.Name,
                    suite = p.SuiteDisplayName,
                    trialDays = 14,
                    installed = tiaInstalled,
                    licensed = false,
                    url = "https://startautomation.com.br/tia-portal-cli/?utm_source=codyte&utm_medium=cli&utm_campaign=detect",
                    hint = tiaInstalled ? "codyte trial tia --apply" : "codyte install tia --apply"
                });
            }

            var next = new List<string>();
            if (!skillsStatus.Values.All(v => v))
                next.Add("codyte skills install --apply");
            if (!clis.Any(c => (bool)c.GetType().GetProperty("installed").GetValue(c)))
                next.Add("codyte install proj --apply");

            return new CommandOutput
            {
                ExitCode = 0,
                Payload = new
                {
                    ok = true,
                    verb = "detect",
                    hubVersion = Catalog.HubVersion,
                    installRoot = env.InstallRoot,
                    localBin = env.LocalBinDir,
                    suites,
                    clis,
                    agentHosts = hosts.Keys.OrderBy(x => x).ToArray(),
                    companionSkills = skillsStatus,
                    trialSuggestions,
                    next
                }
            };
        }

        private static bool DetectSuiteInstalled(HubEnvironment env, ProductSpec p)
        {
            if (p.SuiteProgramHints != null && p.SuiteProgramHints.Length > 0 && env.ProgramFilesRoots != null)
            {
                foreach (var root in env.ProgramFilesRoots)
                {
                    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
                    foreach (var hint in p.SuiteProgramHints)
                    {
                        var full = Path.Combine(root, hint);
                        if (Directory.Exists(full)) return true;
                        var parent = Path.GetDirectoryName(full);
                        var leaf = Path.GetFileName(full);
                        if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
                        {
                            try
                            {
                                if (Directory.GetDirectories(parent, leaf + "*").Length > 0)
                                    return true;
                            }
                            catch { }
                        }
                    }
                }
            }

            if (p.SuitePathHints != null && p.SuitePathHints.Length > 0 && env.PathExists != null)
            {
                foreach (var pathHint in p.SuitePathHints)
                {
                    if (!string.IsNullOrWhiteSpace(pathHint) && env.PathExists(pathHint))
                        return true;
                }
            }

            if (p.SuiteEnvDirHints != null && p.SuiteEnvDirHints.Length > 0 && env.GetEnv != null && env.PathExists != null)
            {
                foreach (var envVar in p.SuiteEnvDirHints)
                {
                    if (string.IsNullOrWhiteSpace(envVar)) continue;
                    var val = env.GetEnv(envVar);
                    if (!string.IsNullOrWhiteSpace(val) && env.PathExists(val.Trim()))
                        return true;
                }
            }

            if (p.SuiteRegistryHints != null && p.SuiteRegistryHints.Length > 0 && env.RegistryKeyExists != null)
            {
                foreach (var regHint in p.SuiteRegistryHints)
                {
                    if (!string.IsNullOrWhiteSpace(regHint) && env.RegistryKeyExists(regHint))
                        return true;
                }
            }

            return false;
        }

        internal static string FindInstalledCommand(HubEnvironment env, ProductSpec p, string installDir)
        {
            var candidates = new[]
            {
                Path.Combine(env.LocalBinDir, p.Command + ".exe"),
                Path.Combine(env.LocalBinDir, p.Command + ".cmd"),
                Path.Combine(installDir, "scripts", p.Command + ".exe"),
                Path.Combine(installDir, "runtime", p.Command + ".exe"),
                Path.Combine(installDir, p.Command + ".exe"),
                Path.Combine(installDir, p.Command + ".cmd"),
                Path.Combine(installDir, "scripts", p.Command + ".ps1"),
                Path.Combine(installDir, p.Command + ".py")
            };
            foreach (var c in candidates)
            {
                if (File.Exists(c)) return c;
            }
            return null;
        }
    }
}
