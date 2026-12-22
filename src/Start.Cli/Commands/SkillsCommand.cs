// ====================== BEGIN NAV INDEX ======================
// NAV INDEX — auto-generated symbol map (refresh via the navindex skill: https://github.com/Codyte/navindex)
//   L36     247B  class SkillsCommand
//   L41     8.1K  .SkillsAsync
//   L226    885B  .IsUnderTempDir
//   L245    316B  .ShouldBlockTempSync
//   L254    277B  .GetAgentRuleMarker
//   L260    2.3K  .GetAgentRuleContent
//   L304    7.7K  .SyncProductToAgentHosts
//   L497    1.2K  .IsDanglingReparsePoint
//   L529    1.1K  .TryCreateDirectoryJunction
//   L560    720B  .CopyDirectoryNonDestructive
//   L577    1.3K  .ExtractGitHubArchiveTo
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
    internal static class SkillsCommand
    {
        // ------------------------------------------------------------------
        // 5. skills (info | install | sync)
        // ------------------------------------------------------------------
        public static async Task<CommandOutput> SkillsAsync(HubEnvironment env, string[] args)
        {
            var sub = HubCommands.FirstPositional(args) ?? "info";
            var apply = HubCommands.HasFlag(args, "--apply");
            var hostFilter = HubCommands.GetOption(args, "--host");

            if (string.Equals(sub, "info", StringComparison.OrdinalIgnoreCase))
            {
                return new CommandOutput
                {
                    ExitCode = 0,
                    Payload = new
                    {
                        ok = true,
                        verb = "skills",
                        subcommand = "info",
                        pack = Catalog.CompanionSkills.Select(s => new
                        {
                            id = s.Id,
                            repo = s.Repo,
                            summary = s.Summary,
                            measuredImpact = s.MeasuredImpact
                        }).ToArray(),
                        empiricalRoi = Catalog.EmpiricalRoiProof(),
                        detectedHosts = env.DetectAgentSkillRoots().Keys.OrderBy(x => x).ToArray(),
                        next = new[] { "codyte skills install --apply", "codyte skills sync --apply" }
                    }
                };
            }

            var hosts = env.DetectAgentSkillRoots();
            if (!string.IsNullOrWhiteSpace(hostFilter))
            {
                hosts = hosts
                    .Where(kv => string.Equals(kv.Key, hostFilter, StringComparison.OrdinalIgnoreCase))
                    .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            }

            if (hosts.Count == 0)
            {
                var fallbackRoot = Path.Combine(env.UserProfileDir, ".agents", "skills");
                hosts["agents-shared"] = fallbackRoot;
            }

            if (string.Equals(sub, "install", StringComparison.OrdinalIgnoreCase))
            {
                var actions = new List<object>();
                var anyErr = false;

                foreach (var skill in Catalog.CompanionSkills)
                {
                    foreach (var kv in hosts)
                    {
                        var destDir = Path.Combine(kv.Value, skill.Id);
                        var destSkillMd = Path.Combine(destDir, "SKILL.md");
                        var exists = File.Exists(destSkillMd);

                        if (exists)
                        {
                            actions.Add(new { skill = skill.Id, host = kv.Key, status = "already-present", path = destDir });
                            continue;
                        }

                        if (!apply)
                        {
                            actions.Add(new { skill = skill.Id, host = kv.Key, status = "would-install", path = destDir, source = skill.Repo });
                            continue;
                        }

                        try
                        {
                            if (!string.IsNullOrWhiteSpace(env.LocalSkillsSourceDir))
                            {
                                var localSrc = Path.Combine(env.LocalSkillsSourceDir, skill.Id);
                                if (!Directory.Exists(localSrc))
                                    throw new DirectoryNotFoundException("Local skill source not found: " + localSrc);
                                CopyDirectoryNonDestructive(localSrc, destDir);
                            }
                            else
                            {
                                var bytes = await env.Http.GetByteArrayAsync(skill.ZipUrl).ConfigureAwait(false);
                                Directory.CreateDirectory(env.ScratchDir);
                                var tmpZip = Path.Combine(env.ScratchDir, "skill-" + skill.Id + ".zip");
                                File.WriteAllBytes(tmpZip, bytes);
                                try
                                {
                                    ExtractGitHubArchiveTo(tmpZip, destDir);
                                }
                                finally
                                {
                                    try { File.Delete(tmpZip); } catch { }
                                }
                            }

                            actions.Add(new { skill = skill.Id, host = kv.Key, status = "installed", path = destDir });
                        }
                        catch (Exception ex)
                        {
                            anyErr = true;
                            actions.Add(new { skill = skill.Id, host = kv.Key, status = "error", error = ex.Message });
                        }
                    }
                }

                return new CommandOutput
                {
                    ExitCode = anyErr ? 1 : 0,
                    Payload = new
                    {
                        ok = !anyErr,
                        verb = "skills",
                        subcommand = "install",
                        dryRun = !apply,
                        actions,
                        roiSummary = "Audited 837 sessions (36,679 requests): -31.8% to -46.9% tokens, -9x overflows, 0% file:line hallucination.",
                        next = !apply ? new[] { "codyte skills install --apply" } : new[] { "codyte skills sync --apply" }
                    }
                };
            }

            if (string.Equals(sub, "sync", StringComparison.OrdinalIgnoreCase))
            {
                var synced = new List<object>();

                // 1. Sync codyte itself from its own install dir (where codyte's SKILL.md lives)
                var hubDir = env.ResolveHubInstallDir();
                if (File.Exists(Path.Combine(hubDir, "SKILL.md")))
                {
                    foreach (var r in SyncProductToAgentHosts(env, Catalog.HubProduct, hubDir, apply, hostFilter))
                    {
                        synced.Add(new
                        {
                            product = Catalog.HubProduct.Id,
                            host = r.Host,
                            present = r.Present,
                            skill = r.Skill,
                            skillPath = r.SkillPath,
                            rule = r.Rule,
                            rulePath = r.RulePath
                        });
                    }
                }

                // 2. Sync all installed Catalog.Products (never register if product binary is not installed)
                foreach (var p in Catalog.Products)
                {
                    var prodDir = env.ResolveProductInstallDir(p);
                    var binCmd = HubCommands.FindInstalledCommand(env, p, prodDir);
                    if (string.IsNullOrEmpty(binCmd)) continue;
                    if (!File.Exists(Path.Combine(prodDir, "SKILL.md"))) continue;

                    foreach (var r in SyncProductToAgentHosts(env, p, prodDir, apply, hostFilter))
                    {
                        synced.Add(new
                        {
                            product = p.Id,
                            host = r.Host,
                            present = r.Present,
                            skill = r.Skill,
                            skillPath = r.SkillPath,
                            rule = r.Rule,
                            rulePath = r.RulePath
                        });
                    }
                }

                return new CommandOutput
                {
                    ExitCode = 0,
                    Payload = new
                    {
                        ok = true,
                        verb = "skills",
                        subcommand = "sync",
                        dryRun = !apply,
                        items = synced,
                        next = !apply ? new[] { "codyte skills sync --apply" } : new[] { "codyte doctor" }
                    }
                };
            }

            return HubCommands.Error(2, "skills", "Unknown skills subcommand: " + sub + " (use info, install, or sync).",
                new[] { "codyte skills info", "codyte skills install --apply", "codyte skills sync --apply" });
        }

        internal static bool IsUnderTempDir(string path, HubEnvironment env)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            var full = Path.GetFullPath(path).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            var tempCandidates = new List<string>();
            var sysTemp = Path.GetTempPath();
            if (!string.IsNullOrWhiteSpace(sysTemp)) tempCandidates.Add(sysTemp);
            var envTemp = env?.GetEnv("TEMP");
            if (!string.IsNullOrWhiteSpace(envTemp)) tempCandidates.Add(envTemp);

            foreach (var t in tempCandidates)
            {
                var fullTemp = Path.GetFullPath(t).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                if (full.StartsWith(fullTemp, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        internal static bool ShouldBlockTempSync(string productDir, HubEnvironment env)
        {
            if (!IsUnderTempDir(productDir, env))
                return false;
            if (env != null && IsUnderTempDir(env.UserProfileDir, env))
                return false;
            return true;
        }

        internal static string GetAgentRuleMarker(ProductSpec product)
        {
            var slug = Regex.Replace((product.Name ?? product.Id ?? "CLI").ToUpperInvariant(), "[^A-Z0-9-]", "-");
            return "<!-- AUTO-MANAGED BY " + slug + " INSTALLER -->";
        }

        internal static string GetAgentRuleContent(ProductSpec product, string productDir, string hostName, string format)
        {
            var marker = GetAgentRuleMarker(product);
            var productName = product.Name ?? product.Id;
            var cliCmd = product.Command ?? product.Id;
            var envHomeVar = product.EnvHomeVar ?? (cliCmd.ToUpperInvariant() + "_CLI_HOME");
            var bootVerb = string.IsNullOrWhiteSpace(product.BootVerb) ? "env" : product.BootVerb;
            var exts = (product.ProjectExtensions ?? Array.Empty<string>())
                .Where(e => !string.IsNullOrWhiteSpace(e))
                .ToArray();
            var extText = exts.Length > 0
                ? string.Join(", ", exts.Select(e => "." + e.TrimStart('.')))
                : productName;
            var capHint = string.Equals(hostName, "antigravity", StringComparison.OrdinalIgnoreCase)
                ? "9.5 KB (Antigravity 10 KiB shell cap)"
                : "25 KB (agent stdout cap)";

            var body = string.Join("\n", new[]
            {
                marker,
                "# " + productName + " (`" + cliCmd + "`)",
                "",
                "- **When to activate:** Whenever the task involves " + productName + " or files (" + extText + "), read `SKILL.md` / `AGENTS.md` under `" + productDir + "` (`" + envHomeVar + "`).",
                "- **Ring-0 boot first:** Start with `" + cliCmd + " " + bootVerb + "` before attaching or writing.",
                "- **Dry-run by default:** Write verbs preview safely until `--apply` is passed explicitly.",
                "- **Agent optimization:** Batch discovery calls (one bounded command per layer), never run concurrent single-session calls, and use `--out-file` for payloads over " + capHint + " (`CliOutputGuard` auto-caps stdout for this host)."
            });

            if (string.Equals(format, "mdc", StringComparison.OrdinalIgnoreCase))
            {
                var front = string.Join("\n", new[]
                {
                    "---",
                    "description: Operating and optimization rules for " + productName + " (" + cliCmd + ")",
                    "alwaysApply: false",
                    "---",
                    ""
                });
                return front + body + "\n";
            }

            return body + "\n";
        }

        internal static List<HubCommands.HostSyncResult> SyncProductToAgentHosts(
            HubEnvironment env,
            ProductSpec product,
            string productDir,
            bool apply,
            string hostFilter)
        {
            var results = new List<HubCommands.HostSyncResult>();
            var repo = Path.GetFullPath(productDir).TrimEnd('\\', '/');

            if (ShouldBlockTempSync(repo, env))
            {
                results.Add(new HubCommands.HostSyncResult
                {
                    Host = "all",
                    Present = false,
                    Skill = "skipped-temp",
                    SkillPath = string.Empty,
                    Rule = "skipped-temp",
                    RulePath = string.Empty
                });
                return results;
            }

            var installFld = !string.IsNullOrWhiteSpace(product.InstallFolder) ? product.InstallFolder : product.Id;
            var aliases = (product.SkillAliases ?? Array.Empty<string>())
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (aliases.Length == 0)
                aliases = new[] { installFld, product.Id }.Where(a => !string.IsNullOrWhiteSpace(a)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

            var targets = env.DetectAgentHostTargets(includeAgentsShared: true);
            if (!string.IsNullOrWhiteSpace(hostFilter))
            {
                targets = targets
                    .Where(h => string.Equals(h.Host, hostFilter, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
            }

            var utf8NoBom = new UTF8Encoding(false);
            var srcSkillMd = Path.Combine(repo, "SKILL.md");

            foreach (var h in targets)
            {
                // Per-host temp guard (e.g. if CODEX_HOME points outside %TEMP% while productDir is under %TEMP%)
                if (IsUnderTempDir(repo, env) && !IsUnderTempDir(h.BaseDir, env))
                {
                    results.Add(new HubCommands.HostSyncResult
                    {
                        Host = h.Host,
                        Present = true,
                        Skill = "skipped-temp",
                        SkillPath = string.Empty,
                        Rule = "skipped-temp",
                        RulePath = string.Empty
                    });
                    continue;
                }

                // 1. Skill wiring (non-destructive; cleans dangling junctions; junction with SKILL.md copy fallback)
                var skillStatus = "skipped";
                var skillPath = string.Empty;
                if (!string.IsNullOrWhiteSpace(h.SkillsDir))
                {
                    if (apply && !Directory.Exists(h.SkillsDir))
                    {
                        try { Directory.CreateDirectory(h.SkillsDir); } catch { }
                    }

                    var anyExisting = false;
                    if (Directory.Exists(h.SkillsDir))
                    {
                        foreach (var al in aliases)
                        {
                            var cand = Path.Combine(h.SkillsDir, al);
                            if (IsDanglingReparsePoint(cand))
                            {
                                if (apply)
                                {
                                    try { Directory.Delete(cand, false); } catch { }
                                }
                                continue;
                            }

                            if (Directory.Exists(cand) || File.Exists(cand))
                            {
                                anyExisting = true;
                                if (string.IsNullOrEmpty(skillPath))
                                    skillPath = cand;
                            }
                        }
                    }

                    if (anyExisting)
                    {
                        skillStatus = "present";
                    }
                    else if (!apply)
                    {
                        skillStatus = "missing";
                        skillPath = Path.Combine(h.SkillsDir, aliases[0]);
                    }
                    else
                    {
                        skillPath = Path.Combine(h.SkillsDir, aliases[0]);
                        if (TryCreateDirectoryJunction(skillPath, repo))
                        {
                            skillStatus = "created";
                        }
                        else
                        {
                            try
                            {
                                Directory.CreateDirectory(skillPath);
                                var destSkillMd = Path.Combine(skillPath, "SKILL.md");
                                if (File.Exists(srcSkillMd) && !File.Exists(destSkillMd))
                                    File.Copy(srcSkillMd, destSkillMd, overwrite: false);
                                skillStatus = "copied";
                            }
                            catch
                            {
                                skillStatus = "error";
                            }
                        }
                    }
                }

                // 2. Managed routing & optimization rule
                var ruleStatus = "n/a";
                var rulePath = string.Empty;
                if (!string.IsNullOrWhiteSpace(h.RulesDir) && !string.IsNullOrWhiteSpace(h.RuleExt))
                {
                    rulePath = Path.Combine(h.RulesDir, installFld + h.RuleExt);
                    var wanted = GetAgentRuleContent(product, repo, h.Host, h.Format).Replace("\r\n", "\n");
                    if (File.Exists(rulePath))
                    {
                        var existing = File.ReadAllText(rulePath, utf8NoBom).Replace("\r\n", "\n");
                        if (string.Equals(existing, wanted, StringComparison.Ordinal))
                        {
                            ruleStatus = "up-to-date";
                        }
                        else if (!apply)
                        {
                            ruleStatus = "outdated";
                        }
                        else
                        {
                            try
                            {
                                File.WriteAllText(rulePath, wanted, utf8NoBom);
                                ruleStatus = "updated";
                            }
                            catch
                            {
                                ruleStatus = "error";
                            }
                        }
                    }
                    else if (!apply)
                    {
                        ruleStatus = "missing";
                    }
                    else
                    {
                        try
                        {
                            if (!Directory.Exists(h.RulesDir))
                                Directory.CreateDirectory(h.RulesDir);
                            File.WriteAllText(rulePath, wanted, utf8NoBom);
                            ruleStatus = "created";
                        }
                        catch
                        {
                            ruleStatus = "error";
                        }
                    }
                }

                results.Add(new HubCommands.HostSyncResult
                {
                    Host = h.Host,
                    Present = true,
                    Skill = skillStatus,
                    SkillPath = skillPath,
                    Rule = ruleStatus,
                    RulePath = rulePath
                });
            }

            return results;
        }

        private static bool IsDanglingReparsePoint(string path)
        {
            try
            {
                var attrs = File.GetAttributes(path);
                if ((attrs & FileAttributes.ReparsePoint) == 0)
                    return false;

                var di = new DirectoryInfo(path);
                if (!string.IsNullOrEmpty(di.LinkTarget))
                {
                    var resolved = Path.IsPathRooted(di.LinkTarget)
                        ? di.LinkTarget
                        : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, di.LinkTarget));
                    if (!Directory.Exists(resolved))
                        return true;
                }

                try
                {
                    using (var e = Directory.EnumerateFileSystemEntries(path).GetEnumerator())
                        e.MoveNext();
                    return false;
                }
                catch (DirectoryNotFoundException) { return true; }
                catch (IOException) { return true; }
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
            catch { return false; }
        }

        private static bool TryCreateDirectoryJunction(string linkPath, string targetDir)
        {
            try
            {
                if (!OperatingSystem.IsWindows())
                    return false;

                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c mklink /J \"" + linkPath + "\" \"" + targetDir + "\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    CreateNoWindow = true
                };
                using (var p = System.Diagnostics.Process.Start(psi))
                {
                    if (p == null) return false;
                    p.WaitForExit(5000);
                    return p.ExitCode == 0 && Directory.Exists(linkPath);
                }
            }
            catch
            {
                return false;
            }
        }

        private static void CopyDirectoryNonDestructive(string srcDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (var file in Directory.GetFiles(srcDir))
            {
                var target = Path.Combine(destDir, Path.GetFileName(file));
                if (!File.Exists(target))
                    File.Copy(file, target, overwrite: false);
            }
            foreach (var sub in Directory.GetDirectories(srcDir))
            {
                var name = Path.GetFileName(sub);
                if (name == ".git" || name == "__pycache__") continue;
                CopyDirectoryNonDestructive(sub, Path.Combine(destDir, name));
            }
        }

        private static void ExtractGitHubArchiveTo(string zipPath, string destDir)
        {
            Directory.CreateDirectory(destDir);
            var fullDest = Path.GetFullPath(destDir);
            if (!fullDest.EndsWith(Path.DirectorySeparatorChar.ToString()))
                fullDest += Path.DirectorySeparatorChar;

            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    var slashIdx = entry.FullName.IndexOf('/');
                    var rel = slashIdx >= 0 ? entry.FullName.Substring(slashIdx + 1) : entry.FullName;
                    if (string.IsNullOrWhiteSpace(rel)) continue;
                    var target = Path.GetFullPath(Path.Combine(destDir, rel));
                    if (!target.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Zip-slip path rejected: " + entry.FullName);
                    if (File.Exists(target)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    entry.ExtractToFile(target, overwrite: false);
                }
            }
        }
    }
}
