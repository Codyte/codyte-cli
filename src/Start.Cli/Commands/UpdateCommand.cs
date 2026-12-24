// ====================== BEGIN NAV INDEX ======================
// NAV INDEX — auto-generated symbol map (refresh via the navindex skill: https://github.com/Codyte/navindex)
//   L37     276B  class UpdateCommand
//   L42      15K  .UpdateAsync
//   L370    329B  .CleanupStaleExeBackups
//   L382    6.5K  .TryMoveLockedExeAside
//   L534    528B  .NormalizeVersion
//   L550    635B  .IsUpToDate
//   L566    1.2K  .DetectInstalledVersion
//   L599    747B  .static
//   L611    1.4K  .ParseVersionFromCliOutput
//   L642    1.1K  .BuildBoundedErrorDetail
//   L673    473B  .WriteInstalledMeta
//   L684    1.2K  .static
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
                        ? new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", updater, "--json", "--apply" }
                        : new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", updater, "--json" };

                    var r = env.RunProcess("pwsh", psArgs, dir);
                    if (r.ExitCode != 0) anyFail = true;

                    string scriptCurrentVer = null;
                    string latestVer = null;
                    string scriptStatus = null;
                    string scriptError = null;
                    bool? scriptUpToDate = null;
                    bool? scriptUpdateAvailable = null;
                    bool? scriptUpdated = null;

                    if (!string.IsNullOrWhiteSpace(r.StdOut))
                    {
                        try
                        {
                            using (var doc = JsonDocument.Parse(r.StdOut.Trim()))
                            {
                                var root = doc.RootElement;
                                if (root.ValueKind == JsonValueKind.Object)
                                {
                                    if (root.TryGetProperty("currentVersion", out var cv) && cv.ValueKind == JsonValueKind.String)
                                        scriptCurrentVer = cv.GetString();
                                    else if (root.TryGetProperty("fromVersion", out var fv) && fv.ValueKind == JsonValueKind.String)
                                        scriptCurrentVer = fv.GetString();

                                    if (root.TryGetProperty("latestVersion", out var lv) && lv.ValueKind == JsonValueKind.String)
                                        latestVer = lv.GetString();
                                    else if (root.TryGetProperty("toVersion", out var tv) && tv.ValueKind == JsonValueKind.String)
                                        latestVer = tv.GetString();
                                    else if (root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String)
                                        latestVer = v.GetString();

                                    if (root.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String)
                                        scriptStatus = st.GetString();
                                    if (root.TryGetProperty("error", out var errProp) && errProp.ValueKind == JsonValueKind.String)
                                        scriptError = errProp.GetString();
                                    if (root.TryGetProperty("upToDate", out var utd) && (utd.ValueKind == JsonValueKind.True || utd.ValueKind == JsonValueKind.False))
                                        scriptUpToDate = utd.GetBoolean();
                                    if (root.TryGetProperty("updateAvailable", out var ua) && (ua.ValueKind == JsonValueKind.True || ua.ValueKind == JsonValueKind.False))
                                        scriptUpdateAvailable = ua.GetBoolean();
                                    if (root.TryGetProperty("updated", out var upd) && (upd.ValueKind == JsonValueKind.True || upd.ValueKind == JsonValueKind.False))
                                        scriptUpdated = upd.GetBoolean();
                                }
                            }
                        }
                        catch { }
                    }

                    var currentVer = NormalizeVersion(scriptCurrentVer)
                        ?? NormalizeVersion(localMeta.Version)
                        ?? DetectInstalledVersion(env, p, dir, cmd);
                    latestVer = NormalizeVersion(latestVer);

                    string status;
                    if (r.ExitCode != 0)
                    {
                        status = "error";
                    }
                    else if (scriptStatus == "up-to-date" || scriptStatus == "update-available" || scriptStatus == "updated")
                    {
                        status = scriptStatus;
                    }
                    else if (scriptUpdated == true)
                    {
                        status = "updated";
                    }
                    else if (scriptUpToDate == true || scriptUpdateAvailable == false || IsUpToDate(currentVer, latestVer))
                    {
                        status = "up-to-date";
                    }
                    else
                    {
                        status = apply ? "updated" : "update-available";
                    }

                    if (r.ExitCode != 0)
                    {
                        var detail = BuildBoundedErrorDetail(scriptError, r.StdErr, r.StdOut, r.ExitCode);
                        results.Add(new
                        {
                            id = p.Id,
                            currentVersion = currentVer,
                            latestVersion = latestVer,
                            status,
                            exitCode = r.ExitCode,
                            via = "cli-update.ps1",
                            error = detail,
                            pathPreserved = true
                        });
                    }
                    else
                    {
                        if (apply)
                        {
                            var shimCmd = Path.Combine(env.LocalBinDir, p.Command + ".cmd");
                            if (InstallCommand.HasExitCodeMaskingBug(shimCmd))
                                HubCommands.EnsureShim(env, p, dir);
                        }
                        results.Add(new
                        {
                            id = p.Id,
                            currentVersion = currentVer,
                            latestVersion = latestVer,
                            status,
                            exitCode = r.ExitCode,
                            via = "cli-update.ps1",
                            pathPreserved = true
                        });
                    }
                    continue;
                }

                // Fallback for commercial CLIs without cli-update.ps1 AND free Proj-CLI:
                // check latest.json SHA-256, download/extract preserving .lic files, and sync skills/rules.
                var prodRes = await UpdateProductViaManifestAsync(env, p, dir, cmd, apply).ConfigureAwait(false);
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

                if (IsUpToDate(currentVer, latestVer))
                {
                    return (new
                    {
                        id = "codyte",
                        currentVersion = currentVer,
                        latestVersion = NormalizeVersion(latestVer),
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
            string cmd,
            bool apply)
        {
            var localMeta = ReadInstalledMeta(dir);
            var currentVer = NormalizeVersion(localMeta.Version) ?? DetectInstalledVersion(env, p, dir, cmd);
            var latestUrl = env.SiteBaseUrl + p.LatestPath;
            var pkgUrl = env.SiteBaseUrl + p.PackagePath;

            try
            {
                var latestJson = await env.Http.GetStringAsync(latestUrl).ConfigureAwait(false);
                string latestVer = null;
                string expectedSha = null;
                using (var doc = JsonDocument.Parse(latestJson))
                {
                    if (doc.RootElement.TryGetProperty("version", out var v)) latestVer = NormalizeVersion(v.GetString());
                    if (doc.RootElement.TryGetProperty("sha256", out var s)) expectedSha = s.GetString()?.Trim();
                    if (doc.RootElement.TryGetProperty("zipUrl", out var zu) && !string.IsNullOrWhiteSpace(zu.GetString()))
                        pkgUrl = zu.GetString();
                    else if (doc.RootElement.TryGetProperty("url", out var u) && !string.IsNullOrWhiteSpace(u.GetString()))
                        pkgUrl = u.GetString();
                }

                var shaMatches = !string.IsNullOrWhiteSpace(localMeta.Sha256) &&
                    !string.IsNullOrWhiteSpace(expectedSha) &&
                    string.Equals(localMeta.Sha256, expectedSha, StringComparison.OrdinalIgnoreCase);

                if (IsUpToDate(currentVer, latestVer) || (string.IsNullOrWhiteSpace(currentVer) && shaMatches))
                {
                    if (apply)
                    {
                        var shimCmd = Path.Combine(env.LocalBinDir, p.Command + ".cmd");
                        if (InstallCommand.HasExitCodeMaskingBug(shimCmd))
                            HubCommands.EnsureShim(env, p, dir);
                    }
                    return (new
                    {
                        id = p.Id,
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
                        id = p.Id,
                        currentVersion = currentVer,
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
                    currentVersion = currentVer,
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
                    currentVersion = currentVer,
                    latestVersion = (string)null,
                    status = "error",
                    error = ex.Message,
                    pathPreserved = true
                }, true);
            }
        }

        internal static string NormalizeVersion(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            var s = raw.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase) && s.Length > 1 && char.IsDigit(s[1]))
                s = s.Substring(1).Trim();

            var plusIdx = s.IndexOf('+');
            if (plusIdx > 0)
                s = s.Substring(0, plusIdx).Trim();

            return string.IsNullOrWhiteSpace(s) ? null : s;
        }

        internal static bool IsUpToDate(string currentVersion, string latestVersion)
        {
            var cur = NormalizeVersion(currentVersion);
            var lat = NormalizeVersion(latestVersion);
            if (string.IsNullOrWhiteSpace(cur) || string.IsNullOrWhiteSpace(lat))
                return false;

            if (DoctorCommand.TryParseSemVer(cur, out _, out _) &&
                DoctorCommand.TryParseSemVer(lat, out _, out _))
            {
                return !DoctorCommand.IsNewerVersion(cur, lat);
            }

            return string.Equals(cur, lat, StringComparison.OrdinalIgnoreCase);
        }

        internal static string DetectInstalledVersion(HubEnvironment env, ProductSpec p, string dir, string cmd)
        {
            var meta = ReadInstalledMeta(dir);
            var fromMeta = NormalizeVersion(meta.Version);
            if (!string.IsNullOrWhiteSpace(fromMeta))
                return fromMeta;

            if (env?.RunProcess == null || string.IsNullOrWhiteSpace(cmd))
                return null;

            var probes = string.Equals(p?.Id, "revit", StringComparison.OrdinalIgnoreCase)
                ? new[] { "--version", "version" }
                : new[] { "--version" };

            foreach (var verb in probes)
            {
                try
                {
                    var (fileName, procArgs) = BuildCliVersionInvocation(cmd, verb);
                    var res = env.RunProcess(fileName, procArgs, dir);
                    if (res != null && !string.IsNullOrWhiteSpace(res.StdOut))
                    {
                        var parsed = ParseVersionFromCliOutput(res.StdOut);
                        if (!string.IsNullOrWhiteSpace(parsed))
                            return parsed;
                    }
                }
                catch { }
            }

            return null;
        }

        private static (string FileName, string[] Args) BuildCliVersionInvocation(string cmd, string verb)
        {
            var ext = Path.GetExtension(cmd);
            if (string.Equals(ext, ".ps1", StringComparison.OrdinalIgnoreCase))
                return ("pwsh", new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", cmd, verb });
            if (string.Equals(ext, ".py", StringComparison.OrdinalIgnoreCase))
                return ("python", new[] { cmd, verb });
            if (string.Equals(ext, ".cmd", StringComparison.OrdinalIgnoreCase) || string.Equals(ext, ".bat", StringComparison.OrdinalIgnoreCase))
                return ("cmd.exe", new[] { "/c", cmd, verb });
            return (cmd, new[] { verb });
        }

        internal static string ParseVersionFromCliOutput(string rawOutput)
        {
            if (string.IsNullOrWhiteSpace(rawOutput))
                return null;

            var trimmed = rawOutput.Trim();
            try
            {
                using (var doc = JsonDocument.Parse(trimmed))
                {
                    var root = doc.RootElement;
                    if (root.ValueKind == JsonValueKind.Object)
                    {
                        if (root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String)
                            return NormalizeVersion(v.GetString());
                        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
                        {
                            if (data.TryGetProperty("version", out var dv) && dv.ValueKind == JsonValueKind.String)
                                return NormalizeVersion(dv.GetString());
                            if (data.TryGetProperty("cliVersion", out var cv) && cv.ValueKind == JsonValueKind.String)
                                return NormalizeVersion(cv.GetString());
                        }
                    }
                }
            }
            catch { }

            var m = Regex.Match(trimmed, @"\bv?(\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?)\b");
            return m.Success ? NormalizeVersion(m.Groups[1].Value) : null;
        }

        internal static string BuildBoundedErrorDetail(string scriptError, string stdErr, string stdOut, int exitCode)
        {
            const int MaxChars = 400;
            string raw = null;
            if (!string.IsNullOrWhiteSpace(scriptError))
            {
                raw = scriptError.Trim();
            }
            else if (!string.IsNullOrWhiteSpace(stdErr))
            {
                raw = stdErr.Trim();
                if (raw.Length > MaxChars)
                    raw = "..." + raw.Substring(raw.Length - (MaxChars - 3));
            }
            else if (!string.IsNullOrWhiteSpace(stdOut))
            {
                raw = stdOut.Trim();
                if (raw.Length > MaxChars)
                    raw = "..." + raw.Substring(raw.Length - (MaxChars - 3));
            }
            else
            {
                raw = "cli-update.ps1 exited with code " + exitCode;
            }

            raw = Regex.Replace(raw, @"\s+", " ").Trim();
            if (raw.Length > MaxChars)
                raw = raw.Substring(0, MaxChars - 3) + "...";
            return raw;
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
                        var ver = doc.RootElement.TryGetProperty("version", out var v) ? NormalizeVersion(v.GetString()) : null;
                        var sha = doc.RootElement.TryGetProperty("sha256", out var s) ? s.GetString() : null;
                        return (ver, sha);
                    }
                }
                foreach (var name in new[] { "VERSION", "version.txt" })
                {
                    var verFile = Path.Combine(dir, name);
                    if (File.Exists(verFile))
                    {
                        var text = NormalizeVersion(File.ReadAllText(verFile, Encoding.UTF8));
                        if (!string.IsNullOrWhiteSpace(text))
                            return (text, null);
                    }
                }
            }
            catch { }
            return (null, null);
        }
    }
}
