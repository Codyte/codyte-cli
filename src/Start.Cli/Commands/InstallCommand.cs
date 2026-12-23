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
    internal static class InstallCommand
    {
        // ------------------------------------------------------------------
        // 2. install
        // ------------------------------------------------------------------
        public static async Task<CommandOutput> InstallAsync(HubEnvironment env, string[] args)
        {
            var apply = HubCommands.HasFlag(args, "--apply");
            var noSkillSync = HubCommands.HasFlag(args, "--no-skill-sync");
            var targetArg = HubCommands.FirstPositional(args);
            if (string.IsNullOrWhiteSpace(targetArg))
            {
                return HubCommands.Error(2, "install", "Missing target (<cad|tia|revit|solid|codesys|elipse|eplan|ignition|twincat|proj|all>).",
                    new[] { "codyte install proj --apply", "codyte detect" });
            }

            ProductSpec[] targets;
            if (string.Equals(targetArg, "all", StringComparison.OrdinalIgnoreCase))
            {
                targets = Catalog.Products;
            }
            else
            {
                var single = Catalog.FindProduct(targetArg);
                if (single == null)
                {
                    return HubCommands.Error(2, "install", "Unknown target: " + targetArg,
                        new[] { "codyte help install --schema" });
                }
                targets = new[] { single };
            }

            var results = new List<object>();
            var anyFailed = false;

            foreach (var p in targets)
            {
                var latestUrl = env.SiteBaseUrl + p.LatestPath;
                var pkgUrl = env.SiteBaseUrl + p.PackagePath;
                var destDir = Path.Combine(env.InstallRoot, p.InstallFolder);

                if (!apply)
                {
                    results.Add(new
                    {
                        id = p.Id,
                        action = "dry-run",
                        latestUrl,
                        packageUrl = pkgUrl,
                        installDir = destDir,
                        shimDir = env.LocalBinDir
                    });
                    continue;
                }

                try
                {
                    var latestJson = await env.Http.GetStringAsync(latestUrl).ConfigureAwait(false);
                    string expectedSha = null;
                    string version = null;
                    using (var doc = JsonDocument.Parse(latestJson))
                    {
                        if (doc.RootElement.TryGetProperty("sha256", out var s)) expectedSha = s.GetString();
                        if (doc.RootElement.TryGetProperty("version", out var v)) version = v.GetString();
                        if (doc.RootElement.TryGetProperty("zipUrl", out var zu) && !string.IsNullOrWhiteSpace(zu.GetString()))
                            pkgUrl = zu.GetString();
                        else if (doc.RootElement.TryGetProperty("url", out var u) && !string.IsNullOrWhiteSpace(u.GetString()))
                            pkgUrl = u.GetString();
                    }

                    if (string.IsNullOrWhiteSpace(expectedSha))
                        throw new InvalidOperationException("latest.json missing required sha256 field");

                    var zipBytes = await env.Http.GetByteArrayAsync(pkgUrl).ConfigureAwait(false);
                    var actualSha = HubCommands.ComputeSha256Hex(zipBytes);
                    if (!string.Equals(actualSha, expectedSha.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(
                            string.Format("SHA-256 mismatch for {0}: expected {1}, got {2}", p.Id, expectedSha, actualSha));
                    }

                    Directory.CreateDirectory(env.ScratchDir);
                    var tmpZip = Path.Combine(env.ScratchDir, p.Id + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".zip");
                    File.WriteAllBytes(tmpZip, zipBytes);

                    try
                    {
                        Directory.CreateDirectory(destDir);
                        ExtractZipSafe(tmpZip, destDir);
                    }
                    finally
                    {
                        try { File.Delete(tmpZip); } catch { }
                    }

                    HubCommands.WriteInstalledMeta(destDir, version ?? "unknown", actualSha);
                    var shimCreated = EnsureShim(env, p, destDir);
                    var userPathAdded = false;
                    if (!string.IsNullOrEmpty(shimCreated))
                    {
                        userPathAdded = EnsureLocalBinOnUserPath(env);
                    }
                    var installedBin = HubCommands.FindInstalledCommand(env, p, destDir);
                    object skillSyncSummary;
                    if (noSkillSync)
                    {
                        skillSyncSummary = new { skipped = "no-skill-sync" };
                    }
                    else if (string.IsNullOrEmpty(installedBin))
                    {
                        skillSyncSummary = new { skipped = "binary-not-installed" };
                    }
                    else if (!File.Exists(Path.Combine(destDir, "SKILL.md")))
                    {
                        skillSyncSummary = new { skipped = "skill-md-not-found" };
                    }
                    else
                    {
                        var syncRows = HubCommands.SyncProductToAgentHosts(env, p, destDir, apply: true, hostFilter: null);
                        skillSyncSummary = new
                        {
                            hosts = syncRows.Select(r => new { host = r.Host, skill = r.Skill, rule = r.Rule }).ToArray()
                        };
                    }

                    results.Add(new
                    {
                        id = p.Id,
                        action = "installed",
                        version = version ?? "unknown",
                        sha256 = actualSha,
                        installDir = destDir,
                        shim = shimCreated,
                        userPathUpdated = userPathAdded,
                        skillSync = skillSyncSummary
                    });
                }
                catch (Exception ex)
                {
                    anyFailed = true;
                    results.Add(new
                    {
                        id = p.Id,
                        action = "error",
                        error = ex.Message
                    });
                }
            }

            return new CommandOutput
            {
                ExitCode = anyFailed ? 1 : 0,
                Payload = new
                {
                    ok = !anyFailed,
                    verb = "install",
                    dryRun = !apply,
                    items = results,
                    next = !apply
                        ? new[] { "codyte install " + targetArg + " --apply" }
                        : new[] { "codyte doctor" }
                }
            };
        }

        internal static string EnsureShim(HubEnvironment env, ProductSpec p, string destDir)
        {
            Directory.CreateDirectory(env.LocalBinDir);
            var existingBinExe = Path.Combine(env.LocalBinDir, p.Command + ".exe");
            if (File.Exists(existingBinExe))
            {
                // Preserve existing native binary/shim in LocalBinDir (never shadow with .cmd).
                return existingBinExe;
            }

            var shimPath = Path.Combine(env.LocalBinDir, p.Command + ".cmd");
            if (File.Exists(shimPath) && IsExternalManagedShim(shimPath, destDir))
            {
                // Preserve existing shim pointing to a valid externally managed install (e.g. *_CLI_HOME or ~/.agents/skills).
                return shimPath;
            }

            var exeCandidates = new[]
            {
                Path.Combine(destDir, "scripts", p.Command + ".exe"),
                Path.Combine(destDir, "runtime", p.Command + ".exe"),
                Path.Combine(destDir, p.Command + ".exe")
            };
            foreach (var exePath in exeCandidates)
            {
                if (File.Exists(exePath))
                {
                    File.WriteAllText(shimPath, "@echo off\r\n\"" + exePath + "\" %*\r\n", Encoding.ASCII);
                    return shimPath;
                }
            }

            var cmdInDest = Path.Combine(destDir, p.Command + ".cmd");
            if (File.Exists(cmdInDest))
            {
                File.WriteAllText(shimPath, "@echo off\r\ncall \"" + cmdInDest + "\" %*\r\n", Encoding.ASCII);
                return shimPath;
            }

            var ps1InScripts = Path.Combine(destDir, "scripts", p.Command + ".ps1");
            if (File.Exists(ps1InScripts))
            {
                File.WriteAllText(shimPath, "@echo off\r\npwsh -NoProfile -ExecutionPolicy Bypass -File \"" + ps1InScripts + "\" %*\r\n", Encoding.ASCII);
                return shimPath;
            }

            var pyInDest = Path.Combine(destDir, p.Command + ".py");
            if (File.Exists(pyInDest))
            {
                var bundledPy = Path.Combine(destDir, "python", "python.exe");
                var pyBin = File.Exists(bundledPy) ? "\"" + bundledPy + "\"" : "python";
                File.WriteAllText(shimPath, "@echo off\r\n" + pyBin + " \"" + pyInDest + "\" %*\r\n", Encoding.ASCII);
                return shimPath;
            }
            return null;
        }

        internal static bool HasRunnableTarget(ProductSpec p, string destDir)
        {
            if (p == null || string.IsNullOrWhiteSpace(destDir) || !Directory.Exists(destDir))
                return false;

            var candidates = new[]
            {
                Path.Combine(destDir, "scripts", p.Command + ".exe"),
                Path.Combine(destDir, "runtime", p.Command + ".exe"),
                Path.Combine(destDir, p.Command + ".exe"),
                Path.Combine(destDir, p.Command + ".cmd"),
                Path.Combine(destDir, "scripts", p.Command + ".ps1"),
                Path.Combine(destDir, p.Command + ".py")
            };
            foreach (var c in candidates)
            {
                if (File.Exists(c))
                    return true;
            }
            return false;
        }

        internal static bool IsShimBroken(string shimPath)
        {
            if (string.IsNullOrWhiteSpace(shimPath) || !File.Exists(shimPath))
                return false;

            try
            {
                var content = File.ReadAllText(shimPath, Encoding.UTF8);
                var matches = Regex.Matches(content, "\"([^\"]+)\"");
                var rootedCount = 0;
                var existingCount = 0;
                foreach (Match m in matches)
                {
                    var candidate = m.Groups[1].Value;
                    if (string.IsNullOrWhiteSpace(candidate) || !Path.IsPathRooted(candidate))
                        continue;
                    rootedCount++;
                    if (File.Exists(candidate))
                        existingCount++;
                }
                return rootedCount > 0 && existingCount == 0;
            }
            catch
            {
                return true;
            }
        }

        internal static bool EnsureLocalBinOnUserPath(HubEnvironment env)
        {
            if (env == null || string.IsNullOrWhiteSpace(env.LocalBinDir))
                return false;
            try
            {
                if (env.EnsureUserPath != null)
                    return env.EnsureUserPath(env.LocalBinDir);
                if (env.IsDefaultLocalBin && OperatingSystem.IsWindows())
                    return EnsureUserPath(env.LocalBinDir);
            }
            catch { }
            return false;
        }

        internal static bool EnsureUserPath(
            string binDir,
            Func<string> getUserPath = null,
            Action<string> setUserPath = null,
            Func<string> getProcessPath = null,
            Action<string> setProcessPath = null)
        {
            if (string.IsNullOrWhiteSpace(binDir))
                return false;

            var trimmedBin = binDir.Trim();
            var normBin = trimmedBin.TrimEnd('\\', '/');
            if (string.IsNullOrEmpty(normBin))
                return false;

            var readUser = getUserPath ?? (() => Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User));
            var writeUser = setUserPath ?? (v => Environment.SetEnvironmentVariable("Path", v, EnvironmentVariableTarget.User));
            var readProc = getProcessPath ?? (() => Environment.GetEnvironmentVariable("Path"));
            var writeProc = setProcessPath ?? (v => Environment.SetEnvironmentVariable("Path", v));

            var userAdded = false;
            var userPath = readUser() ?? string.Empty;
            if (!PathListContains(userPath, normBin))
            {
                var updated = string.IsNullOrWhiteSpace(userPath)
                    ? trimmedBin
                    : userPath.TrimEnd(';') + ";" + trimmedBin;
                writeUser(updated);
                userAdded = true;
            }

            var procPath = readProc() ?? string.Empty;
            if (!PathListContains(procPath, normBin))
            {
                var updatedProc = string.IsNullOrWhiteSpace(procPath)
                    ? trimmedBin
                    : procPath.TrimEnd(';') + ";" + trimmedBin;
                writeProc(updatedProc);
            }

            return userAdded;
        }

        private static bool PathListContains(string pathValue, string normalizedDir)
        {
            if (string.IsNullOrWhiteSpace(pathValue))
                return false;
            foreach (var part in pathValue.Split(';'))
            {
                var p = part.Trim().TrimEnd('\\', '/');
                if (string.Equals(p, normalizedDir, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool IsExternalManagedShim(string shimPath, string destDir)
        {
            try
            {
                var content = File.ReadAllText(shimPath, Encoding.UTF8);
                var fullDest = Path.GetFullPath(destDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                var matches = Regex.Matches(content, "\"([^\"]+)\"");
                foreach (Match m in matches)
                {
                    var candidate = m.Groups[1].Value;
                    if (string.IsNullOrWhiteSpace(candidate) || !Path.IsPathRooted(candidate))
                        continue;
                    if (!File.Exists(candidate))
                        continue;
                    var fullCand = Path.GetFullPath(candidate);
                    if (!fullCand.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch { }
            return false;
        }

        internal static void ExtractZipSafe(string zipPath, string destDir)
        {
            var fullDest = Path.GetFullPath(destDir);
            if (!fullDest.EndsWith(Path.DirectorySeparatorChar.ToString()))
                fullDest += Path.DirectorySeparatorChar;

            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        var dirPath = Path.GetFullPath(Path.Combine(destDir, entry.FullName));
                        if (!dirPath.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Zip-slip path rejected: " + entry.FullName);
                        Directory.CreateDirectory(dirPath);
                        continue;
                    }

                    var targetPath = Path.GetFullPath(Path.Combine(destDir, entry.FullName));
                    if (!targetPath.StartsWith(fullDest, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Zip-slip path rejected: " + entry.FullName);

                    var parent = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    entry.ExtractToFile(targetPath, overwrite: true);
                }
            }
        }
    }
}
