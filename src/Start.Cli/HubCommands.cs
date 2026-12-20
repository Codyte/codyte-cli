using System;
using System.Collections.Generic;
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
            if (p.SuiteProgramHints == null || p.SuiteProgramHints.Length == 0 || env.ProgramFilesRoots == null)
                return false;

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
            var targetArg = FirstPositional(args);
            if (string.IsNullOrWhiteSpace(targetArg))
            {
                return Error(2, "install", "Missing target (<cad|tia|revit|solid|codesys|elipse|proj|all>).",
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

                    var shimCreated = EnsureShim(env, p, destDir);

                    results.Add(new
                    {
                        id = p.Id,
                        action = "installed",
                        version = version ?? "unknown",
                        sha256 = actualSha,
                        installDir = destDir,
                        shim = shimCreated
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

        private static string EnsureShim(HubEnvironment env, ProductSpec p, string destDir)
        {
            Directory.CreateDirectory(env.LocalBinDir);
            var exeInDest = Path.Combine(destDir, p.Command + ".exe");
            var cmdInDest = Path.Combine(destDir, p.Command + ".cmd");
            var pyInDest = Path.Combine(destDir, p.Command + ".py");

            var shimPath = Path.Combine(env.LocalBinDir, p.Command + ".cmd");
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
                return Error(2, "trial", "Specify a commercial CLI: cad, tia, revit, solid, codesys, or elipse.",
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
                return Error(2, "license", "Specify a commercial CLI: cad, tia, revit, solid, codesys, or elipse.",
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
                foreach (var p in Catalog.Products)
                {
                    var prodDir = env.ResolveProductInstallDir(p);
                    var srcSkill = Path.Combine(prodDir, "SKILL.md");
                    if (!File.Exists(srcSkill)) continue;

                    foreach (var kv in hosts)
                    {
                        var destDir = Path.Combine(kv.Value, p.Id);
                        var destSkill = Path.Combine(destDir, "SKILL.md");
                        if (string.Equals(Path.GetFullPath(srcSkill), Path.GetFullPath(destSkill), StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (File.Exists(destSkill))
                        {
                            synced.Add(new { product = p.Id, host = kv.Key, status = "already-present", path = destSkill });
                            continue;
                        }

                        if (!apply)
                        {
                            synced.Add(new { product = p.Id, host = kv.Key, status = "would-sync", path = destSkill });
                            continue;
                        }

                        Directory.CreateDirectory(destDir);
                        File.Copy(srcSkill, destSkill, overwrite: false);
                        synced.Add(new { product = p.Id, host = kv.Key, status = "synced", path = destSkill });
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
        // 7. update
        // ------------------------------------------------------------------
        public static CommandOutput Update(HubEnvironment env, string[] args)
        {
            var apply = HasFlag(args, "--apply");
            var filter = FirstPositional(args);
            var targets = string.IsNullOrWhiteSpace(filter) || filter == "--all"
                ? Catalog.Products
                : new[] { Catalog.FindProduct(filter) }.Where(x => x != null).ToArray();

            if (targets.Length == 0)
                return Error(2, "update", "Unknown CLI: " + filter, new[] { "codyte update --all" });

            var results = new List<object>();
            var anyFail = false;

            foreach (var p in targets)
            {
                var dir = env.ResolveProductInstallDir(p);
                var updater = Path.Combine(dir, "scripts", "cli-update.ps1");
                if (!File.Exists(updater))
                {
                    results.Add(new { id = p.Id, status = "skipped", reason = "cli-update.ps1 not found" });
                    continue;
                }

                var psArgs = apply
                    ? new[] { "-NoProfile", "-File", updater, "--apply" }
                    : new[] { "-NoProfile", "-File", updater };

                var r = env.RunProcess("pwsh", psArgs, dir);
                if (r.ExitCode != 0) anyFail = true;
                results.Add(new
                {
                    id = p.Id,
                    status = r.ExitCode == 0 ? (apply ? "updated" : "checked") : "error",
                    exitCode = r.ExitCode
                });
            }

            return new CommandOutput
            {
                ExitCode = anyFail ? 1 : 0,
                Payload = new
                {
                    ok = !anyFail,
                    verb = "update",
                    dryRun = !apply,
                    items = results
                }
            };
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
                .Where(p => p.Id == "proj" || p.Id == "cad" || p.Id == "tia" || p.Id == "codesys" || p.Id == "elipse")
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
                ["install"] = ("dry-run/--apply", "Download, SHA-256 verify, and install a START CLI or Proj-CLI into user-space.", "codyte install <cad|tia|revit|solid|codesys|elipse|proj|all> [--apply]", new[] { "--apply" }),
                ["trial"]   = ("interactive/loopback", "Launch Turnstile-protected 14-day browser trial with RFC 8252 loopback or pickup code.", "codyte trial <cli> [--email <addr>] [--headless] [--dry-run]", new[] { "--email", "--headless", "--dry-run", "--timeout" }),
                ["license"] = ("dry-run/--apply", "Install a local .lic file or redeem a one-time START-XXXX-XXXX pickup code.", "codyte license <cli> (--file <path> | --pickup <code>) [--apply]", new[] { "--file", "--pickup", "--apply" }),
                ["update"]  = ("dry-run/--apply", "Check or apply updates across installed START CLIs.", "codyte update [cli|--all] [--apply]", new[] { "--all", "--apply" }),
                ["doctor"]  = ("read-only", "Unified 1-call diagnostic across PATH, binaries, licenses, and companion skills.", "codyte doctor [cli|--all]", new[] { "--all" }),
                ["skills"]  = ("read-only/dry-run/--apply", "Inspect ROI proof or install/sync onecall, navindex, handoff + CLI skills.", "codyte skills <info|install|sync> [--apply] [--host <name>]", new[] { "--apply", "--host" }),
                ["proj"]    = ("forwarding", "Forward PDF/Excel/DOCX/DWG/.zip indexing & audit commands to Proj-CLI.", "codyte proj <verb ...>", Array.Empty<string>()),
                ["audit"]   = ("read-only", "Cross-discipline io-manifest/v1 orchestration across installed CLIs.", "codyte audit [--manifest <path>]", new[] { "--manifest" }),
                ["fat"]     = ("dry-run/--mock/--apply", "Run declarative Contract 2 FAT scenarios via fat-runner.ps1.", "codyte fat --scenario <path> [--mock|--apply]", new[] { "--scenario", "--mock", "--apply" }),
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
                if (a == "--email" || a == "--timeout" || a == "--file" || a == "--pickup" || a == "--host" || a == "--manifest" || a == "--scenario")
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
