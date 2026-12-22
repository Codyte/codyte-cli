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

namespace Start.Cli
{
    internal sealed class CommandOutput
    {
        public int ExitCode { get; set; }
        public object Payload { get; set; }
        public string RawOutput { get; set; }
    }

    internal static class HubCommands
    {
        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };

        private static readonly Regex PickupCodeRx = new Regex(@"^START-[A-Z0-9]{4}-[A-Z0-9]{4}$", RegexOptions.Compiled);

        public static string Serialize(object payload) => JsonSerializer.Serialize(payload, JsonOpts);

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
                Path.Combine(installDir, p.Command + ".exe"),
                Path.Combine(installDir, p.Command + ".cmd"),
                Path.Combine(installDir, p.Command + ".py")
            };
            foreach (var c in candidates)
            {
                if (File.Exists(c)) return c;
            }
            return null;
        }

        // ------------------------------------------------------------------
        // 2. install
        // ------------------------------------------------------------------
        public static async Task<CommandOutput> InstallAsync(HubEnvironment env, string[] args)
        {
            var apply = HasFlag(args, "--apply");
            var noSkillSync = HasFlag(args, "--no-skill-sync");
            var targetArg = FirstPositional(args);
            if (string.IsNullOrWhiteSpace(targetArg))
            {
                return Error(2, "install", "Missing target (<cad|tia|revit|solid|codesys|elipse|eplan|proj|all>).",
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
                    return Error(2, "install", "Unknown target: " + targetArg,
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
                    var actualSha = ComputeSha256Hex(zipBytes);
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

                    WriteInstalledMeta(destDir, version ?? "unknown", actualSha);
                    var shimCreated = EnsureShim(env, p, destDir);
                    var installedBin = FindInstalledCommand(env, p, destDir);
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
                        var syncRows = SyncProductToAgentHosts(env, p, destDir, apply: true, hostFilter: null);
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

            var exeInDest = Path.Combine(destDir, p.Command + ".exe");
            var cmdInDest = Path.Combine(destDir, p.Command + ".cmd");
            var pyInDest = Path.Combine(destDir, p.Command + ".py");

            if (File.Exists(exeInDest))
            {
                File.WriteAllText(shimPath, "@echo off\r\n\"" + exeInDest + "\" %*\r\n", Encoding.ASCII);
                return shimPath;
            }
            if (File.Exists(cmdInDest))
            {
                File.WriteAllText(shimPath, "@echo off\r\ncall \"" + cmdInDest + "\" %*\r\n", Encoding.ASCII);
                return shimPath;
            }
            if (File.Exists(pyInDest))
            {
                var bundledPy = Path.Combine(destDir, "python", "python.exe");
                var pyBin = File.Exists(bundledPy) ? "\"" + bundledPy + "\"" : "python";
                File.WriteAllText(shimPath, "@echo off\r\n" + pyBin + " \"" + pyInDest + "\" %*\r\n", Encoding.ASCII);
                return shimPath;
            }
            return null;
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

        // ------------------------------------------------------------------
        // 3. trial (RFC 8252 loopback + Turnstile-safe)
        // ------------------------------------------------------------------
        public static async Task<CommandOutput> TrialAsync(HubEnvironment env, string[] args, Action<int, string> onListenerReady = null)
        {
            var targetArg = FirstPositional(args);
            var product = Catalog.FindProduct(targetArg);
            if (product == null || !product.Commercial)
            {
                return Error(2, "trial", "Specify a commercial CLI: cad, tia, revit, solid, codesys, elipse, or eplan.",
                    new[] { "codyte trial cad --email engineer@company.com" });
            }

            var email = GetOption(args, "--email");
            var headless = HasFlag(args, "--headless");
            var dryRun = HasFlag(args, "--dry-run");
            var timeoutSec = 300;
            var timeoutRaw = GetOption(args, "--timeout");
            if (!string.IsNullOrWhiteSpace(timeoutRaw) && int.TryParse(timeoutRaw, out var parsedTimeout) && parsedTimeout > 0 && parsedTimeout <= 600)
                timeoutSec = parsedTimeout;

            var state = GenerateNonce();
            var port = AllocateLoopbackPort();
            var query = new List<string>
            {
                "port=" + port,
                "state=" + Uri.EscapeDataString(state)
            };
            if (!string.IsNullOrWhiteSpace(email))
                query.Add("email=" + Uri.EscapeDataString(email.Trim()));

            var trialUrl = env.SiteBaseUrl + "/" + product.Slug + "/cli-trial?" + string.Join("&", query);

            if (dryRun)
            {
                return new CommandOutput
                {
                    ExitCode = 0,
                    Payload = new
                    {
                        ok = true,
                        verb = "trial",
                        dryRun = true,
                        product = product.Id,
                        trialUrl,
                        callbackUrl = "http://127.0.0.1:" + port + "/callback",
                        pickupFallback = "codyte license " + product.Id + " --pickup START-XXXX-XXXX --apply"
                    }
                };
            }

            using (var listener = new HttpListener())
            {
                listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
                listener.Start();
                onListenerReady?.Invoke(port, state);

                if (!headless)
                    env.OpenBrowser?.Invoke(trialUrl);

                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec)))
                {
                    while (!cts.IsCancellationRequested)
                    {
                        var ctxTask = listener.GetContextAsync();
                        var completed = await Task.WhenAny(ctxTask, Task.Delay(Timeout.Infinite, cts.Token)).ConfigureAwait(false);
                        if (completed != ctxTask)
                            break;

                        var ctx = await ctxTask.ConfigureAwait(false);
                        var req = ctx.Request;
                        var res = ctx.Response;

                        res.Headers.Add("Access-Control-Allow-Origin", env.SiteBaseUrl);
                        res.Headers.Add("Access-Control-Allow-Methods", "POST, OPTIONS");
                        res.Headers.Add("Access-Control-Allow-Headers", "Content-Type");

                        if (string.Equals(req.HttpMethod, "OPTIONS", StringComparison.OrdinalIgnoreCase))
                        {
                            res.StatusCode = 204;
                            res.Close();
                            continue;
                        }

                        if (!string.Equals(req.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(req.Url.AbsolutePath, "/callback", StringComparison.OrdinalIgnoreCase))
                        {
                            WriteHttpJson(res, 404, "{\"ok\":false,\"error\":\"not_found\"}");
                            continue;
                        }

                        string body;
                        using (var sr = new StreamReader(req.InputStream, Encoding.UTF8))
                            body = await sr.ReadToEndAsync().ConfigureAwait(false);

                        try
                        {
                            using (var doc = JsonDocument.Parse(body))
                            {
                                var root = doc.RootElement;
                                var cbState = root.TryGetProperty("state", out var st) ? st.GetString() : null;
                                var cbLic = root.TryGetProperty("lic", out var lc) ? lc.GetString() : null;
                                var cbSha = root.TryGetProperty("sha256", out var sh) ? sh.GetString() : null;

                                if (!FixedTimeEquals(cbState, state))
                                {
                                    WriteHttpJson(res, 403, "{\"ok\":false,\"error\":\"invalid_state\"}");
                                    continue;
                                }

                                if (string.IsNullOrWhiteSpace(cbLic))
                                {
                                    WriteHttpJson(res, 400, "{\"ok\":false,\"error\":\"missing_lic\"}");
                                    continue;
                                }

                                var licBytes = Encoding.UTF8.GetBytes(cbLic);
                                var actualSha = ComputeSha256Hex(licBytes);
                                if (!string.IsNullOrWhiteSpace(cbSha) &&
                                    !string.Equals(actualSha, cbSha.Trim(), StringComparison.OrdinalIgnoreCase))
                                {
                                    WriteHttpJson(res, 400, "{\"ok\":false,\"error\":\"sha256_mismatch\"}");
                                    continue;
                                }

                                var licDest = WriteLicenseFile(env, product, cbLic);
                                WriteHttpJson(res, 200, "{\"ok\":true}");

                                return new CommandOutput
                                {
                                    ExitCode = 0,
                                    Payload = new
                                    {
                                        ok = true,
                                        verb = "trial",
                                        product = product.Id,
                                        licensePath = licDest,
                                        sha256 = actualSha,
                                        next = new[]
                                        {
                                            "codyte install " + product.Id + " --apply",
                                            "codyte doctor " + product.Id
                                        }
                                    }
                                };
                            }
                        }
                        catch (JsonException)
                        {
                            WriteHttpJson(res, 400, "{\"ok\":false,\"error\":\"invalid_json\"}");
                        }
                    }
                }
            }

            return Error(1, "trial",
                "Timed out waiting for browser callback. Complete in browser and use the pickup code shown on screen.",
                new[]
                {
                    "Open: " + trialUrl,
                    "codyte license " + product.Id + " --pickup START-XXXX-XXXX --apply"
                });
        }

        // ------------------------------------------------------------------
        // 4. license (--file | --pickup)
        // ------------------------------------------------------------------
        public static async Task<CommandOutput> LicenseAsync(HubEnvironment env, string[] args)
        {
            var apply = HasFlag(args, "--apply");
            var targetArg = FirstPositional(args);
            var product = Catalog.FindProduct(targetArg);
            if (product == null || !product.Commercial)
            {
                return Error(2, "license", "Specify a commercial CLI: cad, tia, revit, solid, codesys, elipse, or eplan.",
                    new[] { "codyte license cad --file ./cad.lic --apply" });
            }

            var fileArg = GetOption(args, "--file");
            var pickupArg = GetOption(args, "--pickup");

            if (string.IsNullOrWhiteSpace(fileArg) && string.IsNullOrWhiteSpace(pickupArg))
            {
                return Error(2, "license", "Provide --file <path> or --pickup <START-XXXX-XXXX>.",
                    new[]
                    {
                        "codyte license " + product.Id + " --file ./" + product.LicFileName + " --apply",
                        "codyte license " + product.Id + " --pickup START-XXXX-XXXX --apply"
                    });
            }

            var destPath = Path.Combine(env.InstallRoot, product.InstallFolder, product.LicFileName);

            if (!string.IsNullOrWhiteSpace(fileArg))
            {
                if (!File.Exists(fileArg))
                    return Error(1, "license", "License file not found: " + fileArg, Array.Empty<string>());

                var content = File.ReadAllText(fileArg, Encoding.UTF8);
                var sha = ComputeSha256Hex(Encoding.UTF8.GetBytes(content));

                if (!apply)
                {
                    return new CommandOutput
                    {
                        ExitCode = 0,
                        Payload = new
                        {
                            ok = true,
                            verb = "license",
                            dryRun = true,
                            mode = "file",
                            product = product.Id,
                            source = Path.GetFullPath(fileArg),
                            destination = destPath,
                            sha256 = sha,
                            next = new[] { "codyte license " + product.Id + " --file \"" + fileArg + "\" --apply" }
                        }
                    };
                }

                var written = WriteLicenseFile(env, product, content);
                return new CommandOutput
                {
                    ExitCode = 0,
                    Payload = new
                    {
                        ok = true,
                        verb = "license",
                        dryRun = false,
                        mode = "file",
                        product = product.Id,
                        licensePath = written,
                        sha256 = sha,
                        next = new[] { "codyte doctor " + product.Id }
                    }
                };
            }

            var code = pickupArg.Trim().ToUpperInvariant();
            if (!PickupCodeRx.IsMatch(code))
                return Error(2, "license", "Invalid pickup code format (expected START-XXXX-XXXX).", Array.Empty<string>());

            var pickupUrl = env.SiteBaseUrl + "/" + product.Slug + "/cli-trial/pickup";
            if (!apply)
            {
                return new CommandOutput
                {
                    ExitCode = 0,
                    Payload = new
                    {
                        ok = true,
                        verb = "license",
                        dryRun = true,
                        mode = "pickup",
                        product = product.Id,
                        pickupUrl,
                        destination = destPath,
                        next = new[] { "codyte license " + product.Id + " --pickup " + code + " --apply" }
                    }
                };
            }

            try
            {
                var reqBody = JsonSerializer.Serialize(new { code });
                using (var content = new StringContent(reqBody, Encoding.UTF8, "application/json"))
                using (var resp = await env.Http.PostAsync(pickupUrl, content).ConfigureAwait(false))
                {
                    var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                        return Error(1, "license", "Pickup rejected (" + (int)resp.StatusCode + "): " + respText, Array.Empty<string>());

                    using (var doc = JsonDocument.Parse(respText))
                    {
                        var root = doc.RootElement;
                        var lic = root.TryGetProperty("lic", out var lc) ? lc.GetString() : null;
                        var expectedSha = root.TryGetProperty("sha256", out var sh) ? sh.GetString() : null;
                        if (string.IsNullOrWhiteSpace(lic))
                            return Error(1, "license", "Pickup response missing lic payload.", Array.Empty<string>());

                        var actualSha = ComputeSha256Hex(Encoding.UTF8.GetBytes(lic));
                        if (!string.IsNullOrWhiteSpace(expectedSha) &&
                            !string.Equals(actualSha, expectedSha.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            return Error(1, "license", "Pickup SHA-256 mismatch.", Array.Empty<string>());
                        }

                        var written = WriteLicenseFile(env, product, lic);
                        return new CommandOutput
                        {
                            ExitCode = 0,
                            Payload = new
                            {
                                ok = true,
                                verb = "license",
                                dryRun = false,
                                mode = "pickup",
                                product = product.Id,
                                licensePath = written,
                                sha256 = actualSha,
                                next = new[] { "codyte doctor " + product.Id }
                            }
                        };
                    }
                }
            }
            catch (Exception ex)
            {
                return Error(1, "license", "Pickup request failed: " + ex.Message, Array.Empty<string>());
            }
        }

        private static string WriteLicenseFile(HubEnvironment env, ProductSpec product, string licContent)
        {
            var dir = Path.Combine(env.InstallRoot, product.InstallFolder);
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, product.LicFileName);
            File.WriteAllText(path, licContent, new UTF8Encoding(false));
            return path;
        }

        // ------------------------------------------------------------------
        // 5. skills (info | install | sync)
        // ------------------------------------------------------------------
        public static async Task<CommandOutput> SkillsAsync(HubEnvironment env, string[] args)
        {
            var sub = FirstPositional(args) ?? "info";
            var apply = HasFlag(args, "--apply");
            var hostFilter = GetOption(args, "--host");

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
                    var binCmd = FindInstalledCommand(env, p, prodDir);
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

            return Error(2, "skills", "Unknown skills subcommand: " + sub + " (use info, install, or sync).",
                new[] { "codyte skills info", "codyte skills install --apply", "codyte skills sync --apply" });
        }

        internal sealed class HostSyncResult
        {
            public string Host { get; set; }
            public bool Present { get; set; }
            public string Skill { get; set; }
            public string SkillPath { get; set; }
            public string Rule { get; set; }
            public string RulePath { get; set; }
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

        internal static List<HostSyncResult> SyncProductToAgentHosts(
            HubEnvironment env,
            ProductSpec product,
            string productDir,
            bool apply,
            string hostFilter)
        {
            var results = new List<HostSyncResult>();
            var repo = Path.GetFullPath(productDir).TrimEnd('\\', '/');

            if (ShouldBlockTempSync(repo, env))
            {
                results.Add(new HostSyncResult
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
                    results.Add(new HostSyncResult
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

                results.Add(new HostSyncResult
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

        // ------------------------------------------------------------------
        // 6. doctor
        // ------------------------------------------------------------------
        public static CommandOutput Doctor(HubEnvironment env, string[] args)
        {
            var filter = FirstPositional(args);
            var targets = string.IsNullOrWhiteSpace(filter) || filter == "--all"
                ? Catalog.Products
                : new[] { Catalog.FindProduct(filter) }.Where(x => x != null).ToArray();

            if (targets.Length == 0)
                return Error(2, "doctor", "Unknown CLI: " + filter, new[] { "codyte doctor --all" });

            var pathVar = env.GetEnv("PATH") ?? string.Empty;
            var binOnPath = pathVar.Split(Path.PathSeparator)
                .Any(seg => string.Equals(seg.Trim().TrimEnd('\\'), env.LocalBinDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

            var hosts = env.DetectAgentSkillRoots();
            var checks = targets.Select(p =>
            {
                var dir = env.ResolveProductInstallDir(p);
                var cmd = FindInstalledCommand(env, p, dir);
                var licPath = env.ResolveLicensePath(p);
                var hasLic = licPath != null && File.Exists(licPath);
                return new
                {
                    id = p.Id,
                    installed = Directory.Exists(dir) && !string.IsNullOrEmpty(cmd),
                    executable = cmd,
                    licensed = p.Commercial ? (bool?)hasLic : null,
                    status = (Directory.Exists(dir) && !string.IsNullOrEmpty(cmd))
                        ? (!p.Commercial || hasLic ? "ready" : "needs-license")
                        : "not-installed"
                };
            }).ToArray();

            var skillsPresent = Catalog.CompanionSkills.ToDictionary(
                s => s.Id,
                s => hosts.Values.Any(r => File.Exists(Path.Combine(r, s.Id, "SKILL.md"))));

            return new CommandOutput
            {
                ExitCode = 0,
                Payload = new
                {
                    ok = true,
                    verb = "doctor",
                    hubVersion = Catalog.HubVersion,
                    localBin = env.LocalBinDir,
                    localBinOnPath = binOnPath,
                    clis = checks,
                    companionSkills = skillsPresent,
                    agentHosts = hosts.Keys.OrderBy(x => x).ToArray()
                }
            };
        }

        // ------------------------------------------------------------------
        // 7. update (universal 1-command update with PATH & .lic safety)
        // ------------------------------------------------------------------
        public static async Task<CommandOutput> UpdateAsync(HubEnvironment env, string[] args)
        {
            var apply = HasFlag(args, "--apply");
            var filter = FirstPositional(args);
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
                    return Error(2, "update", "Unknown CLI: " + filter, new[] { "codyte update --all" });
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
                var cmd = FindInstalledCommand(env, p, dir);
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
                var actualSha = ComputeSha256Hex(zipBytes);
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
                        ExtractZipSafe(tmpZip, hubDir);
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
                                ExtractZipSafe(tmpZip, hubDir);
                                WriteInstalledMeta(hubDir, latestVer ?? "unknown", actualSha);
                            }
                            catch (Exception ex2) when (ex2 is IOException || ex2 is UnauthorizedAccessException)
                            {
                                staged = true;
                                stagedDir = Path.Combine(hubDir, ".pending-update");
                                Directory.CreateDirectory(stagedDir);
                                ExtractZipSafe(tmpZip, stagedDir);
                            }
                        }
                        else
                        {
                            staged = true;
                            stagedDir = Path.Combine(hubDir, ".pending-update");
                            Directory.CreateDirectory(stagedDir);
                            ExtractZipSafe(tmpZip, stagedDir);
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
                var actualSha = ComputeSha256Hex(zipBytes);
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
                    ExtractZipSafe(tmpZip, dir);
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
                EnsureShim(env, p, dir);

                if (File.Exists(Path.Combine(dir, "SKILL.md")))
                    SyncProductToAgentHosts(env, p, dir, apply: true, hostFilter: null);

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

        private static void WriteInstalledMeta(string dir, string version, string sha256)
        {
            try
            {
                var path = Path.Combine(dir, ".codyte-installed.json");
                var json = Serialize(new { version, sha256, updatedAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture) });
                File.WriteAllText(path, json, new UTF8Encoding(false));
            }
            catch { }
        }

        private static (string Version, string Sha256) ReadInstalledMeta(string dir)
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

        // ------------------------------------------------------------------
        // 7b. bench (A5 · shim vs daemon A/B benchmark)
        // ------------------------------------------------------------------
        public static Task<CommandOutput> BenchAsync(HubEnvironment env, string[] args)
        {
            var benchSw = Stopwatch.StartNew();
            var targetArg = FirstPositional(args);
            var product = Catalog.FindProduct(targetArg);
            if (product == null)
            {
                return Task.FromResult(Error(2, "bench",
                    "Specify a valid CLI: cad, tia, revit, solid, codesys, elipse, eplan, or proj.",
                    new[] { "codyte bench tia --runs 3 --args \"info\" --compare direct-exe,shim-ps1,daemon" }));
            }

            var dryRun = HasFlag(args, "--dry-run");
            var runs = 3;
            var runsRaw = GetOption(args, "--runs");
            if (!string.IsNullOrWhiteSpace(runsRaw) && int.TryParse(runsRaw.Trim(), out var parsedRuns))
                runs = Math.Max(1, Math.Min(50, parsedRuns));

            var rawArgsOpt = GetOption(args, "--args");
            var cliArgs = !string.IsNullOrWhiteSpace(rawArgsOpt)
                ? SplitCommandArgs(rawArgsOpt)
                : SplitCommandArgs(string.IsNullOrWhiteSpace(product.BootVerb) ? "env" : product.BootVerb);

            var compareRaw = GetOption(args, "--compare") ?? "direct-exe,shim-ps1,daemon";
            var transports = compareRaw
                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(NormalizeBenchTransport)
                .Where(t => t != null)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (transports.Length == 0)
                transports = new[] { "direct-exe", "shim-ps1", "daemon" };

            var directLaunch = McpServer.ResolveDirectExeLaunch(env, product);
            var ps1Launch = McpServer.ResolvePs1ShimLaunch(env, product);
            var autoLaunch = McpServer.ResolveCliLaunch(env, product);
            var pipeName = CliDaemon.ResolvePipeName(product.Command, env.GetEnv);

            if (dryRun)
            {
                return Task.FromResult(new CommandOutput
                {
                    ExitCode = 0,
                    Payload = new
                    {
                        ok = true,
                        verb = "bench",
                        dryRun = true,
                        cli = product.Id,
                        runs,
                        args = cliArgs,
                        compare = transports,
                        directExeTarget = directLaunch?.FileName,
                        shimPs1Target = ps1Launch != null ? string.Join(" ", new[] { ps1Launch.FileName }.Concat(ps1Launch.PrefixArgs)) : null,
                        shimTarget = autoLaunch?.FileName,
                        daemonPipe = pipeName,
                        daemonAvailable = CliDaemonClient.IsPipeAvailable(pipeName)
                    }
                });
            }

            var report = new Dictionary<string, object>(StringComparer.Ordinal);
            double? directMedian = null;
            double? ps1Median = null;
            double? shimMedian = null;
            double? daemonMedian = null;
            var exitCodesSeen = new HashSet<int>();
            var semanticHashesSeen = new HashSet<string>(StringComparer.Ordinal);
            var semanticModesSeen = new HashSet<string>(StringComparer.Ordinal);
            var targetIdentitiesSeen = new HashSet<string>(StringComparer.Ordinal);
            var transportIdentities = new Dictionary<string, object>(StringComparer.Ordinal);

            foreach (var transport in transports)
            {
                if (transport == "direct-exe" || transport == "shim-ps1" || transport == "shim")
                {
                    var spec = transport == "direct-exe"
                        ? directLaunch
                        : (transport == "shim-ps1" ? ps1Launch : autoLaunch);
                    var kind = ResolveTransportKind(transport, spec);
                    if (spec == null)
                    {
                        report[transport] = new
                        {
                            available = false,
                            transportKind = kind,
                            reason = transport == "direct-exe"
                                ? "No direct native .exe found for " + product.Name + "."
                                : (transport == "shim-ps1"
                                    ? "No PowerShell .ps1 shim found for " + product.Name + "."
                                    : product.Name + " is not installed.")
                        };
                        continue;
                    }

                    var tSw = Stopwatch.StartNew();
                    var samples = new List<object>();
                    var totals = new List<double>();
                    var succeeded = 0;
                    var failed = 0;
                    var fullArgs = spec.PrefixArgs.Concat(cliArgs).ToArray();
                    string transportIdSig = null;
                    Dictionary<string, string> lastTargetId = null;

                    for (var i = 1; i <= runs; i++)
                    {
                        var sw = Stopwatch.StartNew();
                        var pr = env.RunProcess(spec.FileName, fullArgs, Environment.CurrentDirectory);
                        sw.Stop();
                        var totalMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2);
                        totals.Add(totalMs);
                        if (pr.ExitCode == 0) succeeded++; else failed++;
                        exitCodesSeen.Add(pr.ExitCode);

                        var parityInfo = InspectBenchOutputParity(pr.StdOut);
                        semanticModesSeen.Add(parityInfo.IsJson ? "json" : "text");
                        semanticHashesSeen.Add(parityInfo.SemanticHash);
                        if (!string.IsNullOrEmpty(parityInfo.TargetIdentitySignature))
                        {
                            targetIdentitiesSeen.Add(parityInfo.TargetIdentitySignature);
                            transportIdSig = parityInfo.TargetIdentitySignature;
                            lastTargetId = parityInfo.TargetIdentity;
                        }

                        samples.Add(new
                        {
                            run = i,
                            ok = pr.ExitCode == 0,
                            exitCode = pr.ExitCode,
                            connectMs = 0.0,
                            execMs = totalMs,
                            durationMs = totalMs,
                            totalMs,
                            semanticHash = parityInfo.SemanticHash,
                            targetIdentity = parityInfo.TargetIdentity
                        });
                    }
                    tSw.Stop();

                    var stats = ComputeStats(totals);
                    if (transport == "direct-exe") directMedian = stats.Median;
                    else if (transport == "shim-ps1") ps1Median = stats.Median;
                    else shimMedian = stats.Median;

                    if (lastTargetId != null)
                        transportIdentities[transport] = lastTargetId;

                    report[transport] = new
                    {
                        available = true,
                        transportKind = kind,
                        executable = spec.FileName,
                        runs,
                        succeeded,
                        failed,
                        durationMs = Math.Round(tSw.Elapsed.TotalMilliseconds, 2),
                        minMs = stats.Min,
                        medianMs = stats.Median,
                        maxMs = stats.Max,
                        meanMs = stats.Mean,
                        targetIdentitySignature = transportIdSig,
                        samples
                    };
                }
                else if (transport == "daemon")
                {
                    if (!CliDaemonClient.IsPipeAvailable(pipeName))
                    {
                        report["daemon"] = new { available = false, transportKind = "daemon", pipe = pipeName, reason = "Daemon pipe not running." };
                        continue;
                    }

                    var tSw = Stopwatch.StartNew();
                    var samples = new List<object>();
                    var totals = new List<double>();
                    var succeeded = 0;
                    var failed = 0;
                    int? daemonPid = null;
                    var hostEnv = CliDaemon.CaptureHostEnv(product.Command, env.GetEnv);
                    string transportIdSig = null;
                    Dictionary<string, string> lastTargetId = null;

                    for (var i = 1; i <= runs; i++)
                    {
                        var req = new CliDaemonRequest
                        {
                            Version = CliDaemon.ProtocolVersion,
                            Op = "run",
                            RequestId = Guid.NewGuid().ToString("N").Substring(0, 12),
                            Args = cliArgs,
                            Cwd = Environment.CurrentDirectory,
                            Env = hostEnv
                        };
                        var sw = Stopwatch.StartNew();
                        var sr = CliDaemonClient.TrySendDetailed(pipeName, req, CliDaemon.DefaultConnectTimeoutMs, 0, 30000);
                        sw.Stop();
                        var totalMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2);
                        var ok = sr.Status == CliDaemonSendStatus.Completed && sr.Response != null && sr.Response.Ok && sr.Response.ExitCode == 0;
                        var exitCode = sr.Response != null ? sr.Response.ExitCode : (sr.Status == CliDaemonSendStatus.ExecTimeout ? 124 : 1);
                        if (sr.Response != null && sr.Response.DaemonPid > 0)
                            daemonPid = sr.Response.DaemonPid;
                        totals.Add(totalMs);
                        if (ok) succeeded++; else failed++;
                        exitCodesSeen.Add(exitCode);

                        var parityInfo = InspectBenchOutputParity(sr.Response?.Stdout);
                        semanticModesSeen.Add(parityInfo.IsJson ? "json" : "text");
                        semanticHashesSeen.Add(parityInfo.SemanticHash);
                        if (!string.IsNullOrEmpty(parityInfo.TargetIdentitySignature))
                        {
                            targetIdentitiesSeen.Add(parityInfo.TargetIdentitySignature);
                            transportIdSig = parityInfo.TargetIdentitySignature;
                            lastTargetId = parityInfo.TargetIdentity;
                        }

                        samples.Add(new
                        {
                            run = i,
                            ok,
                            exitCode,
                            connectMs = (double)sr.ConnectMs,
                            queueMs = sr.QueueMs >= 0 ? (double?)sr.QueueMs : null,
                            execMs = (double)sr.ExecMs,
                            durationMs = totalMs,
                            totalMs,
                            semanticHash = parityInfo.SemanticHash,
                            targetIdentity = parityInfo.TargetIdentity
                        });
                    }
                    tSw.Stop();

                    var stats = ComputeStats(totals);
                    daemonMedian = stats.Median;
                    if (lastTargetId != null)
                        transportIdentities["daemon"] = lastTargetId;

                    report["daemon"] = new
                    {
                        available = true,
                        transportKind = "daemon",
                        pipe = pipeName,
                        daemonPid,
                        runs,
                        succeeded,
                        failed,
                        durationMs = Math.Round(tSw.Elapsed.TotalMilliseconds, 2),
                        minMs = stats.Min,
                        medianMs = stats.Median,
                        maxMs = stats.Max,
                        meanMs = stats.Mean,
                        targetIdentitySignature = transportIdSig,
                        samples
                    };
                }
            }
            benchSw.Stop();

            var baselineMedian = ps1Median ?? shimMedian ?? directMedian;
            double? speedup = (baselineMedian.HasValue && daemonMedian.HasValue && daemonMedian.Value > 0)
                ? (double?)Math.Round(baselineMedian.Value / daemonMedian.Value, 2)
                : null;
            double? speedupVsDirect = (directMedian.HasValue && daemonMedian.HasValue && daemonMedian.Value > 0)
                ? (double?)Math.Round(directMedian.Value / daemonMedian.Value, 2)
                : null;

            var exitCodeOk = exitCodesSeen.Count <= 1;
            var semanticJsonOk = semanticModesSeen.Count <= 1 && semanticHashesSeen.Count <= 1;
            var targetIdentityOk = targetIdentitiesSeen.Count <= 1;
            var parityOk = exitCodeOk && semanticJsonOk && targetIdentityOk;

            var mismatchReasons = new List<string>();
            if (!exitCodeOk) mismatchReasons.Add("exitCode differs across samples (" + string.Join(",", exitCodesSeen) + ")");
            if (!semanticJsonOk) mismatchReasons.Add("semantic JSON payload differs across transports/samples");
            if (!targetIdentityOk) mismatchReasons.Add("target identity differs across transports (" + string.Join(" vs ", targetIdentitiesSeen) + ")");

            return Task.FromResult(new CommandOutput
            {
                ExitCode = 0,
                Payload = new
                {
                    ok = true,
                    verb = "bench",
                    dryRun = false,
                    cli = product.Id,
                    runs,
                    args = cliArgs,
                    compare = transports,
                    durationMs = Math.Round(benchSw.Elapsed.TotalMilliseconds, 2),
                    speedup,
                    speedupVsDirect,
                    parityOk,
                    parity = new
                    {
                        ok = parityOk,
                        exitCodeOk,
                        semanticJsonOk,
                        targetIdentityOk,
                        targetIdentities = transportIdentities,
                        mismatchReason = mismatchReasons.Count > 0 ? string.Join("; ", mismatchReasons) : null
                    },
                    results = report
                }
            });
        }

        private static string NormalizeBenchTransport(string raw)
        {
            var t = (raw ?? string.Empty).Trim().ToLowerInvariant();
            switch (t)
            {
                case "direct-exe":
                case "direct":
                case "exe":
                    return "direct-exe";
                case "shim-ps1":
                case "ps1":
                    return "shim-ps1";
                case "shim":
                    return "shim";
                case "daemon":
                    return "daemon";
                default:
                    return null;
            }
        }

        private static string ResolveTransportKind(string requestedKey, McpServer.CliLaunchSpec spec)
        {
            if (requestedKey == "direct-exe") return "direct-exe";
            if (requestedKey == "shim-ps1") return "shim-ps1";
            if (spec == null) return requestedKey;
            if (spec.IsDirectExe) return "direct-exe";
            if (string.Equals(spec.FileName, "pwsh", StringComparison.OrdinalIgnoreCase)) return "shim-ps1";
            if (string.Equals(spec.FileName, "cmd.exe", StringComparison.OrdinalIgnoreCase)) return "shim-cmd";
            return "process";
        }

        private sealed class BenchParityDigest
        {
            public bool IsJson { get; set; }
            public string SemanticHash { get; set; }
            public Dictionary<string, string> TargetIdentity { get; set; }
            public string TargetIdentitySignature { get; set; }
        }

        private static readonly HashSet<string> BenchVolatileJsonKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "durationMs", "elapsedMs", "uptimeMs", "idleRemainingMs", "requestsServed",
            "requestId", "timestamp", "generatedAt", "connectMs", "queueMs", "execMs",
            "totalMs", "warm", "transport", "daemonPid", "cliPid", "pid", "from"
        };

        private static readonly string[] BenchTargetIdentityKeys = new[]
        {
            "workerMajor", "portalPid", "project", "projectPath", "document",
            "drawing", "domain", "version", "session", "target", "pipe"
        };

        private static BenchParityDigest InspectBenchOutputParity(string stdout)
        {
            var trimmed = (stdout ?? string.Empty).Trim();
            var identity = new Dictionary<string, string>(StringComparer.Ordinal);
            if ((trimmed.StartsWith("{") && trimmed.EndsWith("}")) || (trimmed.StartsWith("[") && trimmed.EndsWith("]")))
            {
                try
                {
                    using (var doc = JsonDocument.Parse(trimmed))
                    {
                        ExtractBenchTargetIdentity(doc.RootElement, identity);
                        var sb = new StringBuilder(256);
                        WriteCanonicalJsonForParity(doc.RootElement, sb);
                        var hash = ComputeSha256Hex(Encoding.UTF8.GetBytes(sb.ToString())).Substring(0, 12);
                        var sig = identity.Count == 0
                            ? string.Empty
                            : string.Join("|", identity.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "=" + kv.Value));
                        return new BenchParityDigest
                        {
                            IsJson = true,
                            SemanticHash = hash,
                            TargetIdentity = identity,
                            TargetIdentitySignature = sig
                        };
                    }
                }
                catch { }
            }

            return new BenchParityDigest
            {
                IsJson = false,
                SemanticHash = ComputeSha256Hex(Encoding.UTF8.GetBytes(trimmed)).Substring(0, 12),
                TargetIdentity = identity,
                TargetIdentitySignature = string.Empty
            };
        }

        private static void ExtractBenchTargetIdentity(JsonElement elem, Dictionary<string, string> identity)
        {
            if (elem.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in elem.EnumerateObject())
                {
                    foreach (var key in BenchTargetIdentityKeys)
                    {
                        if (string.Equals(prop.Name, key, StringComparison.OrdinalIgnoreCase) &&
                            prop.Value.ValueKind != JsonValueKind.Null &&
                            prop.Value.ValueKind != JsonValueKind.Undefined)
                        {
                            var valStr = prop.Value.ValueKind == JsonValueKind.String
                                ? prop.Value.GetString()
                                : prop.Value.GetRawText();
                            if (!string.IsNullOrWhiteSpace(valStr) && !identity.ContainsKey(key))
                                identity[key] = valStr.Trim();
                        }
                    }

                    if (prop.Value.ValueKind == JsonValueKind.Object || prop.Value.ValueKind == JsonValueKind.Array)
                        ExtractBenchTargetIdentity(prop.Value, identity);
                }
            }
            else if (elem.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in elem.EnumerateArray())
                    ExtractBenchTargetIdentity(item, identity);
            }
        }

        private static void WriteCanonicalJsonForParity(JsonElement elem, StringBuilder sb)
        {
            switch (elem.ValueKind)
            {
                case JsonValueKind.Object:
                    sb.Append('{');
                    var props = elem.EnumerateObject()
                        .Where(p => !BenchVolatileJsonKeys.Contains(p.Name))
                        .OrderBy(p => p.Name, StringComparer.Ordinal)
                        .ToArray();
                    for (var i = 0; i < props.Length; i++)
                    {
                        if (i > 0) sb.Append(',');
                        sb.Append(JsonSerializer.Serialize(props[i].Name));
                        sb.Append(':');
                        WriteCanonicalJsonForParity(props[i].Value, sb);
                    }
                    sb.Append('}');
                    break;

                case JsonValueKind.Array:
                    sb.Append('[');
                    var idx = 0;
                    foreach (var item in elem.EnumerateArray())
                    {
                        if (idx > 0) sb.Append(',');
                        WriteCanonicalJsonForParity(item, sb);
                        idx++;
                    }
                    sb.Append(']');
                    break;

                default:
                    sb.Append(elem.GetRawText());
                    break;
            }
        }

        private static (double Min, double Median, double Max, double Mean) ComputeStats(List<double> values)
        {
            if (values == null || values.Count == 0) return (0, 0, 0, 0);
            var sorted = values.OrderBy(v => v).ToArray();
            var min = sorted[0];
            var max = sorted[sorted.Length - 1];
            var median = (sorted.Length % 2 == 1)
                ? sorted[sorted.Length / 2]
                : Math.Round((sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2.0, 2);
            var mean = Math.Round(sorted.Average(), 2);
            return (min, median, max, mean);
        }

        private static string[] SplitCommandArgs(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<string>();
            var list = new List<string>();
            var sb = new StringBuilder();
            var inQuotes = false;
            for (var i = 0; i < raw.Length; i++)
            {
                var c = raw[i];
                if (c == '"') { inQuotes = !inQuotes; continue; }
                if (char.IsWhiteSpace(c) && !inQuotes)
                {
                    if (sb.Length > 0) { list.Add(sb.ToString()); sb.Clear(); }
                    continue;
                }
                sb.Append(c);
            }
            if (sb.Length > 0) list.Add(sb.ToString());
            return list.ToArray();
        }

        // ------------------------------------------------------------------
        // 8. proj (forwarder)
        // ------------------------------------------------------------------
        public static CommandOutput Proj(HubEnvironment env, string[] args)
        {
            var projSpec = Catalog.FindProduct("proj");
            var dir = env.ResolveProductInstallDir(projSpec);
            var cmd = FindInstalledCommand(env, projSpec, dir);

            if (string.IsNullOrEmpty(cmd))
            {
                return Error(1, "proj", "Proj-CLI is not installed yet.",
                    new[] { "codyte install proj --apply" });
            }

            ProcessResult r;
            if (cmd.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
            {
                var bundledPy = Path.Combine(dir, "python", "python.exe");
                var pyExe = File.Exists(bundledPy) ? bundledPy : "python";
                var fullArgs = new[] { cmd }.Concat(args ?? Array.Empty<string>()).ToArray();
                r = env.RunProcess(pyExe, fullArgs, Environment.CurrentDirectory);
            }
            else if (cmd.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
            {
                var fullArgs = new[] { "/c", cmd }.Concat(args ?? Array.Empty<string>()).ToArray();
                r = env.RunProcess("cmd.exe", fullArgs, Environment.CurrentDirectory);
            }
            else
            {
                r = env.RunProcess(cmd, args ?? Array.Empty<string>(), Environment.CurrentDirectory);
            }

            if (!string.IsNullOrWhiteSpace(r.StdOut))
            {
                return new CommandOutput { ExitCode = r.ExitCode, RawOutput = r.StdOut };
            }

            return new CommandOutput
            {
                ExitCode = r.ExitCode,
                Payload = new
                {
                    ok = r.ExitCode == 0,
                    verb = "proj",
                    exitCode = r.ExitCode,
                    stderr = r.StdErr
                }
            };
        }

        // ------------------------------------------------------------------
        // 9. audit & 10. fat
        // ------------------------------------------------------------------
        public static CommandOutput Audit(HubEnvironment env, string[] args)
        {
            var manifest = GetOption(args, "--manifest");
            var installed = Catalog.Products
                .Where(p => p.Id == "proj" || p.Id == "cad" || p.Id == "tia" || p.Id == "codesys" || p.Id == "elipse" || p.Id == "eplan")
                .Select(p => new
                {
                    id = p.Id,
                    command = FindInstalledCommand(env, p, env.ResolveProductInstallDir(p))
                })
                .ToArray();

            return new CommandOutput
            {
                ExitCode = 0,
                Payload = new
                {
                    ok = true,
                    verb = "audit",
                    contract = "io-manifest/v1",
                    manifest = manifest,
                    disciplines = installed,
                    next = string.IsNullOrWhiteSpace(manifest)
                        ? new[]
                        {
                            "tia io-manifest --out io.json",
                            "cad io-audit --manifest io.json --dxf ./panel.dxf",
                            "elipse io-audit --manifest io.json --domain ./project.dom",
                            "eplan io-manifest plc.csv --audit io.json",
                            "codyte proj io-audit --manifest io.json --db ./proj.db"
                        }
                        : new[] { "codyte proj io-audit --manifest \"" + manifest + "\"" }
                }
            };
        }

        public static CommandOutput Fat(HubEnvironment env, string[] args)
        {
            var runner = Path.Combine(env.UserProfileDir, ".agents", "skills", "cli", "scripts", "fat-runner.ps1");
            if (!File.Exists(runner))
            {
                return Error(1, "fat", "fat-runner.ps1 not found on this machine.",
                    new[] { "codyte doctor" });
            }
            var psArgs = new[] { "-NoProfile", "-File", runner }.Concat(args ?? Array.Empty<string>()).ToArray();
            var r = env.RunProcess("pwsh", psArgs, Environment.CurrentDirectory);
            if (!string.IsNullOrWhiteSpace(r.StdOut))
                return new CommandOutput { ExitCode = r.ExitCode, RawOutput = r.StdOut };
            return new CommandOutput
            {
                ExitCode = r.ExitCode,
                Payload = new { ok = r.ExitCode == 0, verb = "fat", exitCode = r.ExitCode, stderr = r.StdErr }
            };
        }

        // ------------------------------------------------------------------
        // 10b. profile (.codyte.json project session profile)
        // ------------------------------------------------------------------
        public static CommandOutput Profile(HubEnvironment env, string[] args)
        {
            var sub = FirstPositional(args) ?? "show";
            var dirOpt = GetOption(args, "--dir");
            var targetDir = string.IsNullOrWhiteSpace(dirOpt)
                ? Directory.GetCurrentDirectory()
                : Path.GetFullPath(dirOpt);
            var apply = HasFlag(args, "--apply");
            var force = HasFlag(args, "--force");

            if (string.Equals(sub, "show", StringComparison.OrdinalIgnoreCase))
            {
                var loaded = ProjectProfile.LoadFromDir(targetDir);
                if (!loaded.Found)
                {
                    return new CommandOutput
                    {
                        ExitCode = 0,
                        Payload = new
                        {
                            ok = true,
                            verb = "profile",
                            subcommand = "show",
                            found = false,
                            searchDir = targetDir,
                            next = new[] { "codyte profile init --dir \"" + targetDir + "\" --apply" }
                        }
                    };
                }

                if (!string.IsNullOrEmpty(loaded.ParseError))
                {
                    return new CommandOutput
                    {
                        ExitCode = 1,
                        Payload = new
                        {
                            ok = false,
                            verb = "profile",
                            subcommand = "show",
                            found = true,
                            path = loaded.Path,
                            error = "Invalid .codyte.json: " + loaded.ParseError
                        }
                    };
                }

                return new CommandOutput
                {
                    ExitCode = 0,
                    Payload = new
                    {
                        ok = true,
                        verb = "profile",
                        subcommand = "show",
                        found = true,
                        path = loaded.Path,
                        profile = loaded.Profile
                    }
                };
            }

            if (string.Equals(sub, "init", StringComparison.OrdinalIgnoreCase))
            {
                var outPath = Path.Combine(targetDir, ProjectProfile.FileName);
                var exists = File.Exists(outPath);
                var template = ProjectProfile.CreateTemplate(env, targetDir);

                if (exists && !force)
                {
                    return new CommandOutput
                    {
                        ExitCode = 0,
                        Payload = new
                        {
                            ok = true,
                            verb = "profile",
                            subcommand = "init",
                            dryRun = !apply,
                            exists = true,
                            action = apply ? "skipped-exists" : "already-exists",
                            path = outPath,
                            message = ".codyte.json already exists; pass --force to overwrite.",
                            next = new[] { "codyte profile show --dir \"" + targetDir + "\"", "codyte profile init --dir \"" + targetDir + "\" --apply --force" }
                        }
                    };
                }

                if (!apply)
                {
                    return new CommandOutput
                    {
                        ExitCode = 0,
                        Payload = new
                        {
                            ok = true,
                            verb = "profile",
                            subcommand = "init",
                            dryRun = true,
                            exists,
                            path = outPath,
                            template,
                            next = new[] { "codyte profile init --dir \"" + targetDir + "\" --apply" }
                        }
                    };
                }

                Directory.CreateDirectory(targetDir);
                File.WriteAllText(outPath, ProjectProfile.SerializeTemplate(template), new UTF8Encoding(false));
                return new CommandOutput
                {
                    ExitCode = 0,
                    Payload = new
                    {
                        ok = true,
                        verb = "profile",
                        subcommand = "init",
                        dryRun = false,
                        action = exists ? "overwritten" : "created",
                        path = outPath,
                        profile = template,
                        next = new[] { "codyte profile validate --dir \"" + targetDir + "\"" }
                    }
                };
            }

            if (string.Equals(sub, "validate", StringComparison.OrdinalIgnoreCase))
            {
                var loaded = ProjectProfile.LoadFromDir(targetDir);
                if (!loaded.Found)
                {
                    return new CommandOutput
                    {
                        ExitCode = 1,
                        Payload = new
                        {
                            ok = false,
                            verb = "profile",
                            subcommand = "validate",
                            found = false,
                            valid = false,
                            issues = new[]
                            {
                                new { severity = "error", field = "file", value = ProjectProfile.FileName, message = ".codyte.json not found walking up from " + targetDir }
                            },
                            next = new[] { "codyte profile init --dir \"" + targetDir + "\" --apply" }
                        }
                    };
                }

                if (!string.IsNullOrEmpty(loaded.ParseError))
                {
                    return new CommandOutput
                    {
                        ExitCode = 1,
                        Payload = new
                        {
                            ok = false,
                            verb = "profile",
                            subcommand = "validate",
                            found = true,
                            path = loaded.Path,
                            valid = false,
                            issues = new[]
                            {
                                new { severity = "error", field = "json", value = (string)null, message = loaded.ParseError }
                            }
                        }
                    };
                }

                var issues = ProjectProfile.Validate(loaded.Path, loaded.Profile);
                var valid = !issues.Any(i => string.Equals(i.Severity, "error", StringComparison.OrdinalIgnoreCase));
                return new CommandOutput
                {
                    ExitCode = valid ? 0 : 1,
                    Payload = new
                    {
                        ok = valid,
                        verb = "profile",
                        subcommand = "validate",
                        found = true,
                        path = loaded.Path,
                        valid,
                        issueCount = issues.Count,
                        issues = issues.Select(i => new { severity = i.Severity, field = i.Field, value = i.Value, message = i.Message }).ToArray()
                    }
                };
            }

            return Error(2, "profile", "Unknown profile subcommand: " + sub + " (use init, show, or validate).",
                new[] { "codyte profile show", "codyte profile init --apply", "codyte profile validate" });
        }

        // ------------------------------------------------------------------
        // 10c. trace (cross-discipline end-to-end tag tracer)
        // ------------------------------------------------------------------
        private sealed class DisciplineTraceResult
        {
            public string Discipline { get; set; }
            public string Cli { get; set; }
            public string Adapter { get; set; }
            public string Verb { get; set; }
            public string[] PlannedArgs { get; set; } = Array.Empty<string>();
            public bool Available { get; set; }
            public string Status { get; set; } // "ok" | "not-installed" | "unavailable" | "offline" | "blocked"
            public string ErrorCode { get; set; }
            public int MatchCount { get; set; }
            public List<string> Matches { get; set; } = new List<string>();
            public List<string> Unresolved { get; set; } = new List<string>();
            public string Error { get; set; }
        }

        private sealed class TraceCapabilitySet
        {
            public bool Probed { get; set; }
            public HashSet<string> Verbs { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public string Source { get; set; }
        }

        public static CommandOutput Trace(HubEnvironment env, string[] args)
        {
            var tag = FirstPositional(args);
            if (string.IsNullOrWhiteSpace(tag))
            {
                return Error(2, "trace", "Missing required <tag> argument.",
                    new[] { "codyte trace FT-101 --dir ." });
            }

            var dirOpt = GetOption(args, "--dir");
            var workDir = string.IsNullOrWhiteSpace(dirOpt)
                ? Directory.GetCurrentDirectory()
                : Path.GetFullPath(dirOpt);
            var dbOpt = GetOption(args, "--db");
            var dryRun = HasFlag(args, "--dry-run");

            var profileLoad = ProjectProfile.LoadFromDir(workDir);
            var profile = (profileLoad.Found && string.IsNullOrEmpty(profileLoad.ParseError)) ? profileLoad.Profile : null;
            var appliedProfile = ProjectProfile.BuildAppliedProfileSummary(profileLoad);
            var workerMajor = profile?.WorkerMajor ?? McpServer.ResolveWorkerMajor(env, "tia");
            var approvedSources = (profile?.ApprovedSources ?? Array.Empty<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .ToArray();

            var searchRoots = CollectTraceRoots(workDir, profileLoad.Path, profile?.DocRoots);
            string resolvedDb = dbOpt;
            if (string.IsNullOrWhiteSpace(resolvedDb))
            {
                resolvedDb = searchRoots
                    .Select(r => Path.Combine(r, "proj.db"))
                    .FirstOrDefault(File.Exists);
            }

            var tiaIndexFile = FindFirstMatchingFile(searchRoots, new[] { "tia-index.json", "project-index.json", "matrix-index.json" });
            var cadDrawingFile = FindFirstExtensionFile(searchRoots, new[] { ".dwg", ".dxf" });
            var elipseDomFile = FindFirstExtensionFile(searchRoots, new[] { ".dom", ".prj" });
            var winccXmlDir = FindWinccXmlDir(searchRoots);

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

            var projCaps = DetectTraceCapabilities(env, "proj", projLaunch, !dryRun && projAllowed);
            var cadCaps = DetectTraceCapabilities(env, "cad", cadLaunch, false);
            var tiaCaps = DetectTraceCapabilities(env, "tia", tiaLaunch, !dryRun && tiaAllowed);
            var elipseCaps = DetectTraceCapabilities(env, "elipse", elipseLaunch, false);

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
            var docsRes = ExecuteProjTrace(
                env, projLaunch, projAllowed, projBlockReason, projVerb, projUnavailableReason,
                projArgs, workDir, tag, resolvedDb, approvedSources, ref approvedSourcesMode);
            var cadRes = ExecuteSimpleTraceDiscipline(
                env, "cad", "cad", "cad", cadLaunch, cadAllowed, cadBlockReason, cadVerb, cadUnavailableReason, cadArgs, workDir, null);
            var plcRes = ExecuteSimpleTraceDiscipline(
                env, "plc", "tia", "tia", tiaLaunch, tiaAllowed, tiaBlockReason, tiaVerb, tiaUnavailableReason, tiaArgs, workDir, null);

            DisciplineTraceResult hmiRes;
            if (hasWinccClassic)
            {
                hmiRes = ExecuteSimpleTraceDiscipline(
                    env, "hmi", "tia", "wincc-classic", tiaLaunch, tiaAllowed, tiaBlockReason,
                    "hmi-property-report", null, winccArgs, workDir, tag);
            }
            else if (elipseLaunch != null)
            {
                hmiRes = ExecuteSimpleTraceDiscipline(
                    env, "hmi", "elipse", "elipse", elipseLaunch, elipseAllowed, elipseBlockReason,
                    elipseVerb, elipseUnavailableReason, elipseArgs, workDir, null);
            }
            else
            {
                hmiRes = new DisciplineTraceResult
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

        private static DisciplineTraceResult ExecuteProjTrace(
            HubEnvironment env,
            McpServer.CliLaunchSpec launch,
            bool allowed,
            string blockReason,
            string verb,
            string unavailableReason,
            string[] cliArgs,
            string workDir,
            string tag,
            string resolvedDb,
            string[] approvedSources,
            ref string approvedSourcesMode)
        {
            if (!allowed)
            {
                return new DisciplineTraceResult
                {
                    Discipline = "docs",
                    Cli = "proj",
                    Adapter = "proj",
                    Verb = verb,
                    Available = launch != null,
                    Status = "blocked",
                    ErrorCode = "PROFILE_CLI_NOT_ALLOWED",
                    Error = blockReason
                };
            }
            if (launch == null)
            {
                return new DisciplineTraceResult
                {
                    Discipline = "docs",
                    Cli = "proj",
                    Adapter = "proj",
                    Available = false,
                    Status = "not-installed"
                };
            }
            if (!string.IsNullOrWhiteSpace(unavailableReason) || cliArgs == null || cliArgs.Length == 0)
            {
                return new DisciplineTraceResult
                {
                    Discipline = "docs",
                    Cli = "proj",
                    Adapter = "proj",
                    Verb = verb,
                    Available = false,
                    Status = "unavailable",
                    Error = unavailableReason ?? "Proj trace adapter unavailable."
                };
            }

            try
            {
                var fullArgs = launch.PrefixArgs.Concat(cliArgs).ToArray();
                var pr = env.RunProcess(launch.FileName, fullArgs, workDir);

                if (pr != null && pr.ExitCode != 0 && approvedSources != null && approvedSources.Length > 0 &&
                    ((pr.StdErr ?? string.Empty).Contains("unrecognized arguments", StringComparison.OrdinalIgnoreCase) ||
                     (pr.StdErr ?? string.Empty).Contains("--sources", StringComparison.OrdinalIgnoreCase)))
                {
                    var fallbackList = new List<string> { verb ?? "tag", tag };
                    if (!string.IsNullOrWhiteSpace(resolvedDb))
                    {
                        fallbackList.Add("--db");
                        fallbackList.Add(resolvedDb);
                    }
                    pr = env.RunProcess(launch.FileName, launch.PrefixArgs.Concat(fallbackList).ToArray(), workDir);
                    approvedSourcesMode = "hub-filtered";
                }

                if (pr == null || pr.ExitCode != 0)
                {
                    var errText = string.IsNullOrWhiteSpace(pr?.StdErr)
                        ? (string.IsNullOrWhiteSpace(pr?.StdOut) ? "exit code " + (pr?.ExitCode ?? -1) : TruncateInline(pr.StdOut.Trim(), 160))
                        : TruncateInline(pr.StdErr.Trim(), 160);
                    return new DisciplineTraceResult
                    {
                        Discipline = "docs",
                        Cli = "proj",
                        Adapter = "proj",
                        Verb = verb,
                        Available = true,
                        Status = "offline",
                        Error = errText
                    };
                }

                var result = new DisciplineTraceResult
                {
                    Discipline = "docs",
                    Cli = "proj",
                    Adapter = "proj",
                    Verb = verb,
                    Available = true,
                    Status = "ok"
                };
                ParseTraceMatches(pr.StdOut, result, tagFilter: null, approvedSources: approvedSourcesMode == "hub-filtered" ? approvedSources : null);
                return result;
            }
            catch (Exception ex)
            {
                return new DisciplineTraceResult
                {
                    Discipline = "docs",
                    Cli = "proj",
                    Adapter = "proj",
                    Verb = verb,
                    Available = true,
                    Status = "offline",
                    Error = TruncateInline(ex.Message, 160)
                };
            }
        }

        private static DisciplineTraceResult ExecuteSimpleTraceDiscipline(
            HubEnvironment env,
            string discipline,
            string cli,
            string adapter,
            McpServer.CliLaunchSpec launch,
            bool allowed,
            string blockReason,
            string verb,
            string unavailableReason,
            string[] cliArgs,
            string workDir,
            string tagFilter)
        {
            if (!allowed)
            {
                return new DisciplineTraceResult
                {
                    Discipline = discipline,
                    Cli = cli,
                    Adapter = adapter,
                    Verb = verb,
                    Available = launch != null,
                    Status = "blocked",
                    ErrorCode = "PROFILE_CLI_NOT_ALLOWED",
                    Error = blockReason
                };
            }
            if (launch == null)
            {
                return new DisciplineTraceResult
                {
                    Discipline = discipline,
                    Cli = cli,
                    Adapter = adapter,
                    Available = false,
                    Status = "not-installed"
                };
            }
            if (!string.IsNullOrWhiteSpace(unavailableReason) || cliArgs == null || cliArgs.Length == 0)
            {
                return new DisciplineTraceResult
                {
                    Discipline = discipline,
                    Cli = cli,
                    Adapter = adapter,
                    Verb = verb,
                    Available = false,
                    Status = "unavailable",
                    Error = unavailableReason ?? "Adapter unavailable."
                };
            }

            try
            {
                var fullArgs = launch.PrefixArgs.Concat(cliArgs).ToArray();
                var pr = env.RunProcess(launch.FileName, fullArgs, workDir);
                if (pr == null || pr.ExitCode != 0)
                {
                    var errText = string.IsNullOrWhiteSpace(pr?.StdErr)
                        ? (string.IsNullOrWhiteSpace(pr?.StdOut) ? "exit code " + (pr?.ExitCode ?? -1) : TruncateInline(pr.StdOut.Trim(), 160))
                        : TruncateInline(pr.StdErr.Trim(), 160);
                    return new DisciplineTraceResult
                    {
                        Discipline = discipline,
                        Cli = cli,
                        Adapter = adapter,
                        Verb = verb,
                        Available = true,
                        Status = "offline",
                        Error = errText
                    };
                }

                var result = new DisciplineTraceResult
                {
                    Discipline = discipline,
                    Cli = cli,
                    Adapter = adapter,
                    Verb = verb,
                    Available = true,
                    Status = "ok"
                };

                ParseTraceMatches(pr.StdOut, result, tagFilter: tagFilter, approvedSources: null);
                return result;
            }
            catch (Exception ex)
            {
                return new DisciplineTraceResult
                {
                    Discipline = discipline,
                    Cli = cli,
                    Adapter = adapter,
                    Verb = verb,
                    Available = true,
                    Status = "offline",
                    Error = TruncateInline(ex.Message, 160)
                };
            }
        }

        private static TraceCapabilitySet DetectTraceCapabilities(
            HubEnvironment env,
            string cli,
            McpServer.CliLaunchSpec launch,
            bool allowProcessProbe)
        {
            var caps = new TraceCapabilitySet();
            if (launch == null) return caps;

            // 1. Static disk inspection (zero process spawn, safe in --dry-run).
            if (!string.IsNullOrWhiteSpace(launch.InstallDir))
            {
                var verbsMd = Path.Combine(launch.InstallDir, "docs", "VERBS.md");
                if (File.Exists(verbsMd))
                {
                    try
                    {
                        var text = File.ReadAllText(verbsMd, Encoding.UTF8);
                        foreach (Match m in Regex.Matches(text, @"(?m)^(?:#+\s*|- )`([a-z0-9\-]+)\b"))
                            caps.Verbs.Add(m.Groups[1].Value);
                        if (caps.Verbs.Count > 0)
                        {
                            caps.Probed = true;
                            caps.Source = "docs/VERBS.md";
                            return caps;
                        }
                    }
                    catch { }
                }

                var skillMd = Path.Combine(launch.InstallDir, "SKILL.md");
                if (File.Exists(skillMd))
                {
                    try
                    {
                        var text = File.ReadAllText(skillMd, Encoding.UTF8);
                        foreach (var known in new[] { "trace-index", "hmi-property-report", "xref", "index-query", "tag", "search", "trace", "where" })
                        {
                            if (text.Contains(known, StringComparison.OrdinalIgnoreCase))
                                caps.Verbs.Add(known);
                        }
                        if (caps.Verbs.Count > 0)
                        {
                            caps.Probed = true;
                            caps.Source = "SKILL.md";
                            return caps;
                        }
                    }
                    catch { }
                }
            }

            if (!allowProcessProbe)
                return caps;

            // 2. Live capability probe (`capabilities` for tia/elipse, `help --json` for proj/cad).
            try
            {
                var probeArgs = (cli == "tia" || cli == "elipse")
                    ? new[] { "capabilities", "--json" }
                    : new[] { "help", "--json" };
                var pr = env.RunProcess(launch.FileName, launch.PrefixArgs.Concat(probeArgs).ToArray(), Directory.GetCurrentDirectory());
                if (pr != null && pr.ExitCode == 0 && !string.IsNullOrWhiteSpace(pr.StdOut))
                {
                    var trimmed = pr.StdOut.Trim();
                    if (trimmed.StartsWith("{"))
                    {
                        using (var doc = JsonDocument.Parse(trimmed))
                        {
                            var root = doc.RootElement;
                            if (root.TryGetProperty("verbs", out var verbsProp) && verbsProp.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var item in verbsProp.EnumerateArray())
                                {
                                    if (item.ValueKind == JsonValueKind.String)
                                    {
                                        var v = item.GetString();
                                        if (!string.IsNullOrWhiteSpace(v)) caps.Verbs.Add(v.Trim());
                                    }
                                    else if (item.ValueKind == JsonValueKind.Object)
                                    {
                                        foreach (var k in new[] { "verb", "name", "id" })
                                        {
                                            if (item.TryGetProperty(k, out var vp) && vp.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(vp.GetString()))
                                            {
                                                caps.Verbs.Add(vp.GetString().Trim());
                                                break;
                                            }
                                        }
                                    }
                                }
                            }
                            if (root.TryGetProperty("ring0Verbs", out var r0Prop) && r0Prop.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var item in r0Prop.EnumerateArray())
                                {
                                    if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                                        caps.Verbs.Add(item.GetString().Trim());
                                }
                            }
                            if (caps.Verbs.Count > 0)
                            {
                                caps.Probed = true;
                                caps.Source = string.Join(" ", probeArgs);
                            }
                        }
                    }
                }
            }
            catch { }

            return caps;
        }

        private static List<string> CollectTraceRoots(string workDir, string profilePath, string[] docRoots)
        {
            var roots = new List<string>();
            void AddRoot(string d)
            {
                if (string.IsNullOrWhiteSpace(d)) return;
                try
                {
                    var full = Path.GetFullPath(d);
                    if (Directory.Exists(full) && !roots.Any(x => string.Equals(x, full, StringComparison.OrdinalIgnoreCase)))
                        roots.Add(full);
                }
                catch { }
            }

            AddRoot(workDir);
            if (docRoots != null && !string.IsNullOrWhiteSpace(profilePath))
            {
                var profileBase = Path.GetDirectoryName(profilePath) ?? workDir;
                foreach (var dr in docRoots)
                {
                    if (string.IsNullOrWhiteSpace(dr)) continue;
                    var resolved = Path.IsPathRooted(dr) ? dr : Path.Combine(profileBase, dr);
                    AddRoot(resolved);
                }
            }
            return roots;
        }

        private static string FindFirstMatchingFile(IEnumerable<string> roots, string[] fileNames)
        {
            foreach (var r in roots)
            {
                foreach (var name in fileNames)
                {
                    var candidate = Path.Combine(r, name);
                    if (File.Exists(candidate)) return candidate;
                }
            }
            return null;
        }

        private static string FindFirstExtensionFile(IEnumerable<string> roots, string[] extensions)
        {
            foreach (var r in roots)
            {
                try
                {
                    foreach (var file in Directory.EnumerateFiles(r, "*.*", SearchOption.TopDirectoryOnly))
                    {
                        var ext = Path.GetExtension(file);
                        if (extensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase)))
                            return file;
                    }
                }
                catch { }
            }
            return null;
        }

        private static string FindWinccXmlDir(IEnumerable<string> roots)
        {
            foreach (var r in roots)
            {
                foreach (var subName in new[] { "screens", "hmi", "wincc", "xml" })
                {
                    var sub = Path.Combine(r, subName);
                    if (Directory.Exists(sub))
                    {
                        try
                        {
                            if (Directory.EnumerateFiles(sub, "*.xml", SearchOption.TopDirectoryOnly).Any())
                                return sub;
                        }
                        catch { }
                    }
                }
            }
            return null;
        }

        private static void ParseTraceMatches(string stdout, DisciplineTraceResult result, string tagFilter = null, string[] approvedSources = null)
        {
            var trimmed = (stdout ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(trimmed))
                return;

            const int MaxMatches = 6;
            const int MaxItemChars = 160;

            bool MatchesApprovedSources(string candidateText)
            {
                if (approvedSources == null || approvedSources.Length == 0) return true;
                if (string.IsNullOrWhiteSpace(candidateText)) return false;
                return approvedSources.Any(src => candidateText.Contains(src, StringComparison.OrdinalIgnoreCase));
            }

            bool MatchesTagFilter(JsonElement item)
            {
                if (string.IsNullOrWhiteSpace(tagFilter)) return true;
                return item.GetRawText().Contains(tagFilter, StringComparison.OrdinalIgnoreCase);
            }

            if ((trimmed.StartsWith("{") && trimmed.EndsWith("}")) || (trimmed.StartsWith("[") && trimmed.EndsWith("]")))
            {
                try
                {
                    using (var doc = JsonDocument.Parse(trimmed))
                    {
                        var root = doc.RootElement;
                        if (root.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in root.EnumerateArray())
                            {
                                if (!MatchesTagFilter(item) || !MatchesApprovedSources(item.GetRawText())) continue;
                                result.MatchCount++;
                                if (result.Matches.Count < MaxMatches)
                                    result.Matches.Add(TruncateInline(FormatMatchItem(item), MaxItemChars));
                            }
                            return;
                        }

                        if (root.ValueKind == JsonValueKind.Object)
                        {
                            // Unwrap Proj-CLI emit_json("tag", data) envelope if present
                            var body = (root.TryGetProperty("data", out var dataProp) && dataProp.ValueKind == JsonValueKind.Object)
                                ? dataProp
                                : root;

                            if (body.TryGetProperty("unresolved", out var unres) && unres.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var u in unres.EnumerateArray().Take(5))
                                {
                                    var rawU = u.ValueKind == JsonValueKind.String ? u.GetString() : u.GetRawText();
                                    if (string.IsNullOrWhiteSpace(tagFilter) || (rawU != null && rawU.Contains(tagFilter, StringComparison.OrdinalIgnoreCase)))
                                        result.Unresolved.Add(TruncateInline(rawU, MaxItemChars));
                                }
                            }
                            if (body.TryGetProperty("unresolvedRefs", out var unresRefs) && unresRefs.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var u in unresRefs.EnumerateArray().Take(5))
                                {
                                    var rawU = u.ValueKind == JsonValueKind.String ? u.GetString() : u.GetRawText();
                                    if (string.IsNullOrWhiteSpace(tagFilter) || (rawU != null && rawU.Contains(tagFilter, StringComparison.OrdinalIgnoreCase)))
                                        result.Unresolved.Add(TruncateInline(rawU, MaxItemChars));
                                }
                            }
                            if (body.TryGetProperty("brokenLinks", out var bl) && bl.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var b in bl.EnumerateArray().Take(5))
                                    result.Unresolved.Add(TruncateInline(b.ValueKind == JsonValueKind.String ? b.GetString() : b.GetRawText(), MaxItemChars));
                            }

                            // Proj `tag` shape: data.documents[].matches
                            if (body.TryGetProperty("documents", out var docsArr) && docsArr.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var docItem in docsArr.EnumerateArray())
                                {
                                    var docPath = docItem.TryGetProperty("rel_path", out var rp) && rp.ValueKind == JsonValueKind.String ? rp.GetString() : string.Empty;
                                    var docCode = docItem.TryGetProperty("doc_code", out var dc) && dc.ValueKind == JsonValueKind.String ? dc.GetString() : string.Empty;
                                    if (!MatchesApprovedSources(docPath + " " + docCode)) continue;

                                    if (docItem.TryGetProperty("matches", out var mArr) && mArr.ValueKind == JsonValueKind.Array && mArr.GetArrayLength() > 0)
                                    {
                                        foreach (var m in mArr.EnumerateArray())
                                        {
                                            result.MatchCount++;
                                            if (result.Matches.Count < MaxMatches)
                                                result.Matches.Add(TruncateInline((string.IsNullOrEmpty(docPath) ? docCode : docPath) + " | " + FormatMatchItem(m), MaxItemChars));
                                        }
                                    }
                                    else
                                    {
                                        result.MatchCount++;
                                        if (result.Matches.Count < MaxMatches)
                                            result.Matches.Add(TruncateInline(FormatMatchItem(docItem), MaxItemChars));
                                    }
                                }
                                return;
                            }

                            var arrayKeys = new[] { "matches", "hits", "bindings", "nodes", "items", "results", "records", "evidence", "tags", "blocks", "entities" };
                            foreach (var key in arrayKeys)
                            {
                                if (body.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
                                {
                                    foreach (var item in arr.EnumerateArray())
                                    {
                                        if (!MatchesTagFilter(item) || !MatchesApprovedSources(item.GetRawText())) continue;
                                        result.MatchCount++;
                                        if (result.Matches.Count < MaxMatches)
                                            result.Matches.Add(TruncateInline(FormatMatchItem(item), MaxItemChars));
                                    }
                                    return;
                                }
                            }

                            if (body.TryGetProperty("count", out var cnt) && cnt.ValueKind == JsonValueKind.Number && cnt.TryGetInt32(out var n))
                            {
                                result.MatchCount = n;
                                if (n > 0)
                                    result.Matches.Add(TruncateInline(trimmed, MaxItemChars));
                                return;
                            }

                            if (body.TryGetProperty("found", out var foundProp) && foundProp.ValueKind == JsonValueKind.True)
                            {
                                result.MatchCount = 1;
                                result.Matches.Add(TruncateInline(trimmed, MaxItemChars));
                            }
                            return;
                        }
                    }
                }
                catch { }
            }

            // Plain text fallback: each non-empty line is a match.
            var lines = trimmed.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var l in lines)
            {
                if (!string.IsNullOrWhiteSpace(tagFilter) && !l.Contains(tagFilter, StringComparison.OrdinalIgnoreCase)) continue;
                if (!MatchesApprovedSources(l)) continue;
                result.MatchCount++;
                if (result.Matches.Count < MaxMatches)
                    result.Matches.Add(TruncateInline(l.Trim(), MaxItemChars));
            }
        }

        private static string FormatMatchItem(JsonElement item)
        {
            if (item.ValueKind == JsonValueKind.String)
                return item.GetString() ?? string.Empty;
            if (item.ValueKind != JsonValueKind.Object)
                return item.GetRawText();

            var parts = new List<string>();
            foreach (var propName in new[] { "file", "source", "block", "tag", "name", "address", "page", "sheet", "line", "snippet" })
            {
                if (item.TryGetProperty(propName, out var v) && v.ValueKind != JsonValueKind.Null && v.ValueKind != JsonValueKind.Undefined)
                {
                    var s = v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText();
                    if (!string.IsNullOrWhiteSpace(s))
                        parts.Add(propName + "=" + s);
                }
            }
            return parts.Count > 0 ? string.Join(" | ", parts) : item.GetRawText();
        }

        private static string TruncateInline(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= maxChars)
                return text ?? string.Empty;
            return text.Substring(0, Math.Max(0, maxChars - 3)) + "...";
        }

        // ------------------------------------------------------------------
        // 10d. feedback (locally redacted feedback bundle, never auto-uploads)
        // ------------------------------------------------------------------
        public static async Task<CommandOutput> FeedbackAsync(HubEnvironment env, string[] args)
        {
            var apply = HasFlag(args, "--apply");
            var dirOpt = GetOption(args, "--dir");
            var workDir = string.IsNullOrWhiteSpace(dirOpt)
                ? Directory.GetCurrentDirectory()
                : Path.GetFullPath(dirOpt);
            var outOpt = GetOption(args, "--out");
            var outPath = string.IsNullOrWhiteSpace(outOpt)
                ? Path.Combine(workDir, "codyte-feedback-draft.md")
                : Path.GetFullPath(outOpt);
            var benchCli = GetOption(args, "--bench");

            var doctorOut = Doctor(env, Array.Empty<string>());
            var profileLoad = ProjectProfile.LoadFromDir(workDir);
            var profile = (profileLoad.Found && string.IsNullOrEmpty(profileLoad.ParseError)) ? profileLoad.Profile : null;
            var workerMajor = profile?.WorkerMajor ?? McpServer.ResolveWorkerMajor(env, "tia");
            var hosts = env.DetectAgentSkillRoots().Keys.OrderBy(x => x).ToArray();

            var cliRows = new List<string>();
            foreach (var p in Catalog.Products)
            {
                var dir = env.ResolveProductInstallDir(p);
                var cmd = FindInstalledCommand(env, p, dir);
                var installed = Directory.Exists(dir) && !string.IsNullOrEmpty(cmd);
                var meta = installed ? ReadInstalledMeta(dir) : (Version: (string)null, Sha256: (string)null);
                var licPath = env.ResolveLicensePath(p);
                var hasLic = licPath != null && File.Exists(licPath);
                var status = installed ? (!p.Commercial || hasLic ? "ready" : "needs-license") : "not-installed";
                cliRows.Add(string.Format(CultureInfo.InvariantCulture,
                    "| {0} | {1} | {2} | {3} |",
                    p.Id,
                    installed ? (meta.Version ?? "installed") : "-",
                    status,
                    p.Commercial ? (hasLic ? "yes" : "no") : "free"));
            }

            string benchSection = null;
            if (!string.IsNullOrWhiteSpace(benchCli))
            {
                var benchOut = await BenchAsync(env, new[] { benchCli, "--runs", "3" }).ConfigureAwait(false);
                var benchJson = Serialize(benchOut.Payload);
                benchSection = "```json\n" + TruncateInline(benchJson, 1200) + "\n```";
            }

            var sb = new StringBuilder();
            sb.AppendLine("# Codyte Hub Feedback Draft (Locally Redacted)");
            sb.AppendLine();
            sb.AppendLine("> Generated locally for human review. Codyte never auto-uploads feedback.");
            sb.AppendLine();
            sb.AppendLine("## Environment");
            sb.AppendLine("- **Hub Version:** " + Catalog.HubVersion);
            sb.AppendLine("- **OS:** " + Environment.OSVersion.VersionString);
            sb.AppendLine("- **Runtime:** .NET " + Environment.Version);
            sb.AppendLine("- **Timestamp (UTC):** " + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
            sb.AppendLine("- **TIA Worker Major:** " + (workerMajor.HasValue ? "V" + workerMajor.Value.ToString(CultureInfo.InvariantCulture) : "auto/none"));
            sb.AppendLine("- **Agent Hosts:** " + (hosts.Length > 0 ? string.Join(", ", hosts) : "none"));
            sb.AppendLine("- **Project Dir:** " + workDir);
            sb.AppendLine("- **Install Root:** " + env.InstallRoot);
            if (profile != null)
            {
                sb.AppendLine("- **Profile Schema:** " + profile.Schema + " (`readOnly`: " + (profile.ReadOnly ? "true" : "false") + ")");
            }
            sb.AppendLine();
            sb.AppendLine("## Installed CLIs");
            sb.AppendLine("| CLI | Version | Status | Licensed |");
            sb.AppendLine("|---|---|---|---|");
            foreach (var row in cliRows)
                sb.AppendLine(row);
            sb.AppendLine();
            sb.AppendLine("## Doctor Summary");
            sb.AppendLine("```json");
            sb.AppendLine(TruncateInline(Serialize(doctorOut.Payload), 2000));
            sb.AppendLine("```");

            if (!string.IsNullOrEmpty(benchSection))
            {
                sb.AppendLine();
                sb.AppendLine("## Benchmark Summary (`" + benchCli + "`)");
                sb.AppendLine(benchSection);
            }

            sb.AppendLine();
            sb.AppendLine("## Reproduction & Notes");
            sb.AppendLine("- Describe observed behavior, expected behavior, and minimal steps.");

            var redacted = RedactFeedbackText(sb.ToString(), env, workDir, out var redactionsApplied);
            var preview = TruncateInline(redacted, 4500);

            if (!apply)
            {
                return new CommandOutput
                {
                    ExitCode = 0,
                    Payload = new
                    {
                        ok = true,
                        verb = "feedback",
                        dryRun = true,
                        outPath,
                        redactionsApplied,
                        bytes = Encoding.UTF8.GetByteCount(redacted),
                        preview,
                        note = "Dry-run preview only. Pass --apply to write draft locally (never auto-uploads).",
                        next = new[] { "codyte feedback --dir \"" + workDir + "\" --out \"" + outPath + "\" --apply" }
                    }
                };
            }

            var outDir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrWhiteSpace(outDir))
                Directory.CreateDirectory(outDir);
            File.WriteAllText(outPath, redacted, new UTF8Encoding(false));

            return new CommandOutput
            {
                ExitCode = 0,
                Payload = new
                {
                    ok = true,
                    verb = "feedback",
                    dryRun = false,
                    written = true,
                    outPath,
                    redactionsApplied,
                    bytes = Encoding.UTF8.GetByteCount(redacted),
                    preview,
                    note = "Draft written locally for human review. Codyte never auto-uploads feedback."
                }
            };
        }

        internal static string RedactFeedbackText(string text, HubEnvironment env, string projectDir, out int redactionsApplied)
        {
            redactionsApplied = 0;
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            var result = text;

            // Collect path replacements sorted by length descending so more specific paths match first.
            var pathPairs = new List<(string Raw, string Token)>();
            void AddPathVariants(string path, string token)
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                var full = Path.GetFullPath(path).TrimEnd('\\', '/');
                if (full.Length < 3) return;
                pathPairs.Add((full, token));
                var fwd = full.Replace('\\', '/');
                if (!string.Equals(fwd, full, StringComparison.Ordinal))
                    pathPairs.Add((fwd, token));
                var jsonEsc = full.Replace("\\", "\\\\");
                if (!string.Equals(jsonEsc, full, StringComparison.Ordinal))
                    pathPairs.Add((jsonEsc, token));
            }

            AddPathVariants(projectDir, "<PROJECT_DIR>");
            if (!string.IsNullOrWhiteSpace(env?.UserProfileDir))
                AddPathVariants(env.UserProfileDir, "<USER_HOME>");
            var sysProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(sysProfile))
                AddPathVariants(sysProfile, "<USER_HOME>");

            foreach (var pair in pathPairs
                .GroupBy(p => p.Raw, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderByDescending(p => p.Raw.Length))
            {
                result = ReplaceCaseInsensitiveCount(result, pair.Raw, pair.Token, ref redactionsApplied);
            }

            // Generic Windows user profile path catch-all: C:\Users\<name> or C:/Users/<name> or C:\\Users\\<name>
            var userPathRx = new Regex(@"(?i)[A-Z]:(?:\\\\|\\|/)Users(?:\\\\|\\|/)[^\\/\s""'`<>|,;}\]]+", RegexOptions.CultureInvariant);
            var rxHits = 0;
            result = userPathRx.Replace(result, m =>
            {
                rxHits++;
                return "<USER_HOME>";
            });
            redactionsApplied += rxHits;

            // Redact machine name and usernames (skip very short tokens < 3 chars).
            var machine = Environment.MachineName;
            if (!string.IsNullOrWhiteSpace(machine) && machine.Length >= 3)
                result = ReplaceCaseInsensitiveCount(result, machine, "<MACHINE>", ref redactionsApplied);

            var userNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(Environment.UserName) && Environment.UserName.Length >= 3)
                userNames.Add(Environment.UserName);
            if (!string.IsNullOrWhiteSpace(env?.UserProfileDir))
            {
                var leaf = Path.GetFileName(env.UserProfileDir.TrimEnd('\\', '/'));
                if (!string.IsNullOrWhiteSpace(leaf) && leaf.Length >= 3 && !string.Equals(leaf, "profile", StringComparison.OrdinalIgnoreCase))
                    userNames.Add(leaf);
            }

            foreach (var u in userNames.OrderByDescending(x => x.Length))
                result = ReplaceCaseInsensitiveCount(result, u, "<USER>", ref redactionsApplied);

            return result;
        }

        private static string ReplaceCaseInsensitiveCount(string input, string target, string replacement, ref int count)
        {
            if (string.IsNullOrEmpty(input) || string.IsNullOrEmpty(target))
                return input;

            var idx = input.IndexOf(target, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return input;

            var sb = new StringBuilder(input.Length);
            var pos = 0;
            while (idx >= 0)
            {
                sb.Append(input, pos, idx - pos);
                sb.Append(replacement);
                count++;
                pos = idx + target.Length;
                idx = input.IndexOf(target, pos, StringComparison.OrdinalIgnoreCase);
            }
            sb.Append(input, pos, input.Length - pos);
            return sb.ToString();
        }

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
            var wantSchema = HasFlag(args, "--schema");
            var verb = FirstPositional(args);

            var verbs = new Dictionary<string, (string Mode, string Summary, string Usage, string[] Flags)>(StringComparer.OrdinalIgnoreCase)
            {
                ["detect"]  = ("read-only", "Detect installed engineering suites, START CLIs, licenses, and AI agent hosts.", "codyte detect", Array.Empty<string>()),
                ["install"] = ("dry-run/--apply", "Download, SHA-256 verify, install a START CLI or Proj-CLI, and auto-sync agent skills/rules.", "codyte install <cad|tia|revit|solid|codesys|elipse|eplan|proj|all> [--apply] [--no-skill-sync]", new[] { "--apply", "--no-skill-sync" }),
                ["trial"]   = ("interactive/loopback", "Launch Turnstile-protected 14-day browser trial with RFC 8252 loopback or pickup code.", "codyte trial <cli> [--email <addr>] [--headless] [--dry-run]", new[] { "--email", "--headless", "--dry-run", "--timeout" }),
                ["license"] = ("dry-run/--apply", "Install a local .lic file or redeem a one-time START-XXXX-XXXX pickup code.", "codyte license <cli> (--file <path> | --pickup <code>) [--apply]", new[] { "--file", "--pickup", "--apply" }),
                ["update"]  = ("dry-run/--apply", "Universal 1-command update across codyte, Proj-CLI, and all installed START CLIs (PATH & .lic safe).", "codyte update [cli|--all] [--apply]", new[] { "--all", "--apply" }),
                ["bench"]   = ("read-only/--dry-run", "Benchmark direct-exe vs shim-ps1 vs daemon with semantic JSON and target identity parity.", "codyte bench <cli> [--runs <N>] [--args \"<...>\"] [--compare direct-exe,shim-ps1,daemon] [--dry-run]", new[] { "--runs", "--args", "--compare", "--dry-run" }),
                ["doctor"]  = ("read-only", "Unified 1-call diagnostic across PATH, binaries, licenses, and companion skills.", "codyte doctor [cli|--all]", new[] { "--all" }),
                ["skills"]  = ("read-only/dry-run/--apply", "Inspect ROI proof or install/sync onecall, navindex, handoff + CLI skills.", "codyte skills <info|install|sync> [--apply] [--host <name>]", new[] { "--apply", "--host" }),
                ["proj"]    = ("forwarding", "Forward PDF/Excel/DOCX/DWG/.zip indexing & audit commands to Proj-CLI.", "codyte proj <verb ...>", Array.Empty<string>()),
                ["audit"]   = ("read-only", "Cross-discipline io-manifest/v1 orchestration across installed CLIs.", "codyte audit [--manifest <path>]", new[] { "--manifest" }),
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
                    return Error(2, "help", "Unknown verb: " + verb, new[] { "codyte help --json" });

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

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------
        private static CommandOutput Error(int code, string verb, string message, string[] next)
        {
            return new CommandOutput
            {
                ExitCode = code,
                Payload = new { ok = false, verb, error = message, next = next ?? Array.Empty<string>() }
            };
        }

        internal static string ComputeSha256Hex(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(bytes);
                var sb = new StringBuilder(hash.Length * 2);
                for (var i = 0; i < hash.Length; i++)
                    sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static string GenerateNonce()
        {
            var bytes = new byte[16];
            RandomNumberGenerator.Fill(bytes);
            var sb = new StringBuilder(32);
            for (var i = 0; i < bytes.Length; i++)
                sb.Append(bytes[i].ToString("x2"));
            return sb.ToString();
        }

        private static int AllocateLoopbackPort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            if (a == null || b == null) return false;
            var ba = Encoding.UTF8.GetBytes(a);
            var bb = Encoding.UTF8.GetBytes(b);
            return CryptographicOperations.FixedTimeEquals(ba, bb);
        }

        private static void WriteHttpJson(HttpListenerResponse res, int status, string json)
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            res.StatusCode = status;
            res.ContentType = "application/json; charset=utf-8";
            res.ContentLength64 = bytes.Length;
            res.OutputStream.Write(bytes, 0, bytes.Length);
            res.Close();
        }

        private static bool HasFlag(string[] args, string flag)
        {
            if (args == null) return false;
            return args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
        }

        private static string GetOption(string[] args, string name)
        {
            if (args == null) return null;
            for (var i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    return args[i + 1];
                if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                    return args[i].Substring(name.Length + 1);
            }
            return null;
        }

        private static string FirstPositional(string[] args)
        {
            if (args == null) return null;
            for (var i = 0; i < args.Length; i++)
            {
                var a = args[i];
                if (string.IsNullOrEmpty(a)) continue;
                if (a == "--email" || a == "--timeout" || a == "--file" || a == "--pickup" || a == "--host" || a == "--manifest" || a == "--scenario" || a == "--runs" || a == "--args" || a == "--compare" || a == "--dir" || a == "--db" || a == "--out" || a == "--bench")
                {
                    i++;
                    continue;
                }
                if (a.StartsWith("-")) continue;
                return a;
            }
            return null;
        }
    }
}
