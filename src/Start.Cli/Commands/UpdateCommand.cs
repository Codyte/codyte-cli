// ====================== BEGIN NAV INDEX ======================
// NAV INDEX — auto-generated symbol map (refresh via the navindex skill: https://github.com/Codyte/navindex)
//   L31     276B  class UpdateCommand
//   L36      11K  .UpdateAsync
//   L288    329B  .CleanupStaleExeBackups
//   L300    6.3K  .TryMoveLockedExeAside
//   L447    473B  .WriteInstalledMeta
//   L458    963B  .static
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
    internal static class UpdateCommand
    {
        // ------------------------------------------------------------------
        // 7. update (universal 1-command update with PATH & .lic safety)
        // ------------------------------------------------------------------
        public static async Task<CommandOutput> UpdateAsync(HubEnvironment env, string[] args)
        {
            var apply = HubCommands.HasFlag(args, "--apply");
            var filter = HubCommands.FirstPositional(args);
            var updateAll = string.IsNullOrWhiteSpace(filter) ||
                string.Equals(filter, "--all", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(filter, "all", StringComparison.OrdinalIgnoreCase);

            var targets = new List<ProductSpec>();
            if (updateAll)
            {
                targets.Add(Catalog.HubProduct);
                targets.AddRange(Catalog.Products);
            }
            else if (string.Equals(filter, "codyte", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(filter, "codyte-cli", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(filter, "hub", StringComparison.OrdinalIgnoreCase))
            {
                targets.Add(Catalog.HubProduct);
            }
            else
            {
                var single = Catalog.FindProduct(filter);
                if (single == null)
                    return HubCommands.Error(2, "update", "Unknown CLI: " + filter, new[] { "codyte update --all" });
                targets.Add(single);
            }

            var results = new List<object>();
            var anyFail = false;

            foreach (var p in targets)
            {
                if (string.Equals(p.Id, Catalog.HubProduct.Id, StringComparison.OrdinalIgnoreCase))
                {
                    var hubRes = await UpdateCodyteSelfAsync(env, apply).ConfigureAwait(false);
                    if (hubRes.Failed) anyFail = true;
                    results.Add(hubRes.Item);
                    continue;
                }

                var dir = env.ResolveProductInstallDir(p);
                var cmd = HubCommands.FindInstalledCommand(env, p, dir);
                if (!Directory.Exists(dir) || string.IsNullOrEmpty(cmd))
                {
                    results.Add(new
                    {
                        id = p.Id,
                        currentVersion = (string)null,
                        latestVersion = (string)null,
                        status = "skipped",
                        reason = "not-installed",
                        pathPreserved = true
                    });
                    continue;
                }

                var updater = Path.Combine(dir, "scripts", "cli-update.ps1");
                if (p.Commercial && File.Exists(updater))
                {
                    var localMeta = ReadInstalledMeta(dir);
                    var psArgs = apply
                        ? new[] { "-NoProfile", "-File", updater, "--apply" }
                        : new[] { "-NoProfile", "-File", updater };

                    var r = env.RunProcess("pwsh", psArgs, dir);
                    if (r.ExitCode != 0) anyFail = true;
                    string latestVer = null;
                    string status = r.ExitCode == 0 ? (apply ? "updated" : "update-available") : "error";
                    if (r.ExitCode == 0 && !string.IsNullOrWhiteSpace(r.StdOut))
                    {
                        try
                        {
                            using (var doc = JsonDocument.Parse(r.StdOut.Trim()))
                            {
                                if (doc.RootElement.TryGetProperty("latestVersion", out var lv)) latestVer = lv.GetString();
                                else if (doc.RootElement.TryGetProperty("version", out var v)) latestVer = v.GetString();
                                if (doc.RootElement.TryGetProperty("status", out var st))
                                {
                                    var stVal = st.GetString();
                                    if (stVal == "up-to-date" || stVal == "update-available" || stVal == "updated")
                                        status = stVal;
                                }
                            }
                        }
                        catch { }
                    }

                    results.Add(new
                    {
                        id = p.Id,
                        currentVersion = localMeta.Version,
                        latestVersion = latestVer,
                        status,
                        exitCode = r.ExitCode,
                        via = "cli-update.ps1",
                        pathPreserved = true
                    });
                    continue;
                }

                // Fallback for commercial CLIs without cli-update.ps1 AND free Proj-CLI:
                // check latest.json SHA-256, download/extract preserving .lic files, and sync skills/rules.
                var prodRes = await UpdateProductViaManifestAsync(env, p, dir, apply).ConfigureAwait(false);
                if (prodRes.Failed) anyFail = true;
                results.Add(prodRes.Item);
            }

            return new CommandOutput
            {
                ExitCode = anyFail ? 1 : 0,
                Payload = new
                {
                    ok = !anyFail,
                    verb = "update",
                    dryRun = !apply,
                    pathPreserved = true,
                    items = results
                }
            };
        }

        private static async Task<(object Item, bool Failed)> UpdateCodyteSelfAsync(HubEnvironment env, bool apply)
        {
            var currentVer = Catalog.HubVersion;
            var latestUrl = env.SiteBaseUrl + Catalog.HubProduct.LatestPath;
            var pkgUrl = env.SiteBaseUrl + Catalog.HubProduct.PackagePath;

            try
            {
                var latestJson = await env.Http.GetStringAsync(latestUrl).ConfigureAwait(false);
                string latestVer = null;
                string expectedSha = null;
                using (var doc = JsonDocument.Parse(latestJson))
                {
                    if (doc.RootElement.TryGetProperty("version", out var v)) latestVer = v.GetString()?.Trim();
                    if (doc.RootElement.TryGetProperty("sha256", out var s)) expectedSha = s.GetString()?.Trim();
                    if (doc.RootElement.TryGetProperty("zipUrl", out var zu) && !string.IsNullOrWhiteSpace(zu.GetString()))
                        pkgUrl = zu.GetString();
                    else if (doc.RootElement.TryGetProperty("url", out var u) && !string.IsNullOrWhiteSpace(u.GetString()))
                        pkgUrl = u.GetString();
                }

                if (!string.IsNullOrWhiteSpace(latestVer) && string.Equals(currentVer, latestVer, StringComparison.OrdinalIgnoreCase))
                {
                    return (new
                    {
                        id = "codyte",
                        currentVersion = currentVer,
                        latestVersion = latestVer,
                        status = "up-to-date",
                        pathPreserved = true
                    }, false);
                }

                if (!apply)
                {
                    return (new
                    {
                        id = "codyte",
                        currentVersion = currentVer,
                        latestVersion = latestVer ?? "unknown",
                        status = "update-available",
                        pathPreserved = true
                    }, false);
                }

                if (string.IsNullOrWhiteSpace(expectedSha))
                    throw new InvalidOperationException("codyte latest.json missing required sha256 field");

                var zipBytes = await env.Http.GetByteArrayAsync(pkgUrl).ConfigureAwait(false);
                var actualSha = HubCommands.ComputeSha256Hex(zipBytes);
                if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("SHA-256 mismatch for codyte");

                var hubDir = env.ResolveHubInstallDir();
                Directory.CreateDirectory(env.ScratchDir);
                var tmpZip = Path.Combine(env.ScratchDir, "codyte-update-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".zip");
                File.WriteAllBytes(tmpZip, zipBytes);

                var staged = false;
                string stagedDir = null;
                string backupExe = null;
                try
                {
                    Directory.CreateDirectory(hubDir);
                    CleanupStaleExeBackups(hubDir);
                    try
                    {
                        HubCommands.ExtractZipSafe(tmpZip, hubDir);
                        WriteInstalledMeta(hubDir, latestVer ?? "unknown", actualSha);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        // Running codyte.exe is locked on Windows: rename it aside in the same folder
                        // (Windows allows renaming a running exe) and install the new binary in place.
                        if (TryMoveLockedExeAside(hubDir, currentVer, out backupExe))
                        {
                            try
                            {
                                HubCommands.ExtractZipSafe(tmpZip, hubDir);
                                WriteInstalledMeta(hubDir, latestVer ?? "unknown", actualSha);
                            }
                            catch (Exception ex2) when (ex2 is IOException || ex2 is UnauthorizedAccessException)
                            {
                                staged = true;
                                stagedDir = Path.Combine(hubDir, ".pending-update");
                                Directory.CreateDirectory(stagedDir);
                                HubCommands.ExtractZipSafe(tmpZip, stagedDir);
                            }
                        }
                        else
                        {
                            staged = true;
                            stagedDir = Path.Combine(hubDir, ".pending-update");
                            Directory.CreateDirectory(stagedDir);
                            HubCommands.ExtractZipSafe(tmpZip, stagedDir);
                        }
                    }
                }
                finally
                {
                    try { File.Delete(tmpZip); } catch { }
                }

                return (new
                {
                    id = "codyte",
                    currentVersion = currentVer,
                    latestVersion = latestVer ?? "unknown",
                    status = "updated",
                    sha256 = actualSha,
                    staged,
                    stagedDir,
                    backupExe,
                    pathPreserved = true
                }, false);
            }
            catch (Exception ex)
            {
                return (new
                {
                    id = "codyte",
                    currentVersion = currentVer,
                    latestVersion = (string)null,
                    status = "error",
                    error = ex.Message,
                    pathPreserved = true
                }, true);
            }
        }

        private static void CleanupStaleExeBackups(string hubDir)
        {
            try
            {
                foreach (var old in Directory.GetFiles(hubDir, "codyte.exe.*.old"))
                {
                    try { File.Delete(old); } catch { }
                }
            }
            catch { }
        }

        private static bool TryMoveLockedExeAside(string hubDir, string currentVer, out string backupPath)
        {
            backupPath = null;
            var exePath = Path.Combine(hubDir, "codyte.exe");
            if (!File.Exists(exePath))
                return false;

            var safeVer = string.IsNullOrWhiteSpace(currentVer) ? "prev" : currentVer.Replace('/', '_').Replace('\\', '_');
            var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            var candidate = Path.Combine(hubDir, "codyte.exe." + safeVer + "-" + stamp + ".old");
            if (File.Exists(candidate))
                candidate = Path.Combine(hubDir, "codyte.exe." + safeVer + "-" + stamp + "-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".old");

            try
            {
                File.Move(exePath, candidate);
                backupPath = candidate;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static async Task<(object Item, bool Failed)> UpdateProductViaManifestAsync(
            HubEnvironment env,
            ProductSpec p,
            string dir,
            bool apply)
        {
            var localMeta = ReadInstalledMeta(dir);
            var latestUrl = env.SiteBaseUrl + p.LatestPath;
            var pkgUrl = env.SiteBaseUrl + p.PackagePath;

            try
            {
                var latestJson = await env.Http.GetStringAsync(latestUrl).ConfigureAwait(false);
                string latestVer = null;
                string expectedSha = null;
                using (var doc = JsonDocument.Parse(latestJson))
                {
                    if (doc.RootElement.TryGetProperty("version", out var v)) latestVer = v.GetString()?.Trim();
                    if (doc.RootElement.TryGetProperty("sha256", out var s)) expectedSha = s.GetString()?.Trim();
                    if (doc.RootElement.TryGetProperty("zipUrl", out var zu) && !string.IsNullOrWhiteSpace(zu.GetString()))
                        pkgUrl = zu.GetString();
                    else if (doc.RootElement.TryGetProperty("url", out var u) && !string.IsNullOrWhiteSpace(u.GetString()))
                        pkgUrl = u.GetString();
                }

                var shaMatches = !string.IsNullOrWhiteSpace(localMeta.Sha256) &&
                    !string.IsNullOrWhiteSpace(expectedSha) &&
                    string.Equals(localMeta.Sha256, expectedSha, StringComparison.OrdinalIgnoreCase);
                var verMatches = !string.IsNullOrWhiteSpace(localMeta.Version) &&
                    !string.IsNullOrWhiteSpace(latestVer) &&
                    string.Equals(localMeta.Version, latestVer, StringComparison.OrdinalIgnoreCase);

                if (shaMatches || (verMatches && string.IsNullOrWhiteSpace(localMeta.Sha256)))
                {
                    return (new
                    {
                        id = p.Id,
                        currentVersion = localMeta.Version,
                        latestVersion = latestVer,
                        status = "up-to-date",
                        pathPreserved = true
                    }, false);
                }

                if (!apply)
                {
                    return (new
                    {
                        id = p.Id,
                        currentVersion = localMeta.Version,
                        latestVersion = latestVer ?? "unknown",
                        status = "update-available",
                        pathPreserved = true
                    }, false);
                }

                if (string.IsNullOrWhiteSpace(expectedSha))
                    throw new InvalidOperationException("latest.json missing required sha256 field");

                var zipBytes = await env.Http.GetByteArrayAsync(pkgUrl).ConfigureAwait(false);
                var actualSha = HubCommands.ComputeSha256Hex(zipBytes);
                if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("SHA-256 mismatch for " + p.Id);

                // Preserve any .lic files in dir across extraction.
                var licBackups = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                if (Directory.Exists(dir))
                {
                    foreach (var licFile in Directory.GetFiles(dir, "*.lic"))
                    {
                        try { licBackups[licFile] = File.ReadAllBytes(licFile); } catch { }
                    }
                }

                Directory.CreateDirectory(env.ScratchDir);
                var tmpZip = Path.Combine(env.ScratchDir, p.Id + "-upd-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".zip");
                File.WriteAllBytes(tmpZip, zipBytes);
                try
                {
                    Directory.CreateDirectory(dir);
                    HubCommands.ExtractZipSafe(tmpZip, dir);
                }
                finally
                {
                    try { File.Delete(tmpZip); } catch { }
                    foreach (var kv in licBackups)
                    {
                        try { File.WriteAllBytes(kv.Key, kv.Value); } catch { }
                    }
                }

                WriteInstalledMeta(dir, latestVer ?? "unknown", actualSha);
                HubCommands.EnsureShim(env, p, dir);

                if (File.Exists(Path.Combine(dir, "SKILL.md")))
                    HubCommands.SyncProductToAgentHosts(env, p, dir, apply: true, hostFilter: null);

                return (new
                {
                    id = p.Id,
                    currentVersion = localMeta.Version,
                    latestVersion = latestVer ?? "unknown",
                    status = "updated",
                    sha256 = actualSha,
                    licensesPreserved = licBackups.Count,
                    pathPreserved = true
                }, false);
            }
            catch (Exception ex)
            {
                return (new
                {
                    id = p.Id,
                    currentVersion = localMeta.Version,
                    latestVersion = (string)null,
                    status = "error",
                    error = ex.Message,
                    pathPreserved = true
                }, true);
            }
        }

        internal static void WriteInstalledMeta(string dir, string version, string sha256)
        {
            try
            {
                var path = Path.Combine(dir, ".codyte-installed.json");
                var json = HubCommands.Serialize(new { version, sha256, updatedAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture) });
                File.WriteAllText(path, json, new UTF8Encoding(false));
            }
            catch { }
        }

        internal static (string Version, string Sha256) ReadInstalledMeta(string dir)
        {
            try
            {
                var metaPath = Path.Combine(dir, ".codyte-installed.json");
                if (File.Exists(metaPath))
                {
                    using (var doc = JsonDocument.Parse(File.ReadAllText(metaPath, Encoding.UTF8)))
                    {
                        var ver = doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() : null;
                        var sha = doc.RootElement.TryGetProperty("sha256", out var s) ? s.GetString() : null;
                        return (ver, sha);
                    }
                }
                var verTxt = Path.Combine(dir, "version.txt");
                if (File.Exists(verTxt))
                    return (File.ReadAllText(verTxt, Encoding.UTF8).Trim(), null);
            }
            catch { }
            return (null, null);
        }
    }
}
