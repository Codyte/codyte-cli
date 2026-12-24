// ====================== BEGIN NAV INDEX ======================
// NAV INDEX — auto-generated symbol map (refresh via the navindex skill: https://github.com/Codyte/navindex)
//   L35     382B  class TrialCommand
//   L42     8.2K  .TrialAsync
//   L211    6.5K  .LicenseAsync
//   L357    446B  .ResolveLicenseDestination
//   L366    439B  .WriteLicenseFile
//   L376    333B  .GenerateNonce
//   L386    288B  .AllocateLoopbackPort
//   L395    303B  .FixedTimeEquals
//   L403    1.5K  .ResolveAllowedOrigin
//   L435    410B  .WriteHttpJson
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
    internal static class TrialCommand
    {
        private static readonly Regex PickupCodeRx = new Regex(@"^START-[A-Z0-9]{4}-[A-Z0-9]{4}$", RegexOptions.Compiled);

        // ------------------------------------------------------------------
        // 3. trial (RFC 8252 loopback + Turnstile-safe)
        // ------------------------------------------------------------------
        public static async Task<CommandOutput> TrialAsync(HubEnvironment env, string[] args, Action<int, string> onListenerReady = null)
        {
            var targetArg = HubCommands.FirstPositional(args);
            var product = Catalog.FindProduct(targetArg);
            if (product == null || !product.Commercial)
            {
                return HubCommands.Error(2, "trial", "Specify a commercial CLI: cad, tia, revit, solid, codesys, elipse, eplan, ignition, or twincat.",
                    new[] { "codyte trial cad --email engineer@company.com" });
            }

            var email = HubCommands.GetOption(args, "--email");
            var headless = HubCommands.HasFlag(args, "--headless");
            var dryRun = HubCommands.HasFlag(args, "--dry-run");
            var timeoutSec = 300;
            var timeoutRaw = HubCommands.GetOption(args, "--timeout");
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

                if (!headless && onListenerReady == null)
                    Console.Error.WriteLine("Aguardando ativacao no navegador (127.0.0.1:" + port + ") \u2014 clique em Permitir se o navegador pedir acesso a rede local, ou use o comando --pickup.");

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

                        res.Headers.Add("Access-Control-Allow-Origin", ResolveAllowedOrigin(env.SiteBaseUrl, req.Headers["Origin"]));
                        res.Headers.Add("Access-Control-Allow-Private-Network", "true");
                        res.Headers.Add("Access-Control-Allow-Methods", "POST, OPTIONS");
                        res.Headers.Add("Access-Control-Allow-Headers", "Content-Type");
                        res.Headers.Add("Vary", "Origin");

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
                                var actualSha = HubCommands.ComputeSha256Hex(licBytes);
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

            return HubCommands.Error(1, "trial",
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
            var apply = HubCommands.HasFlag(args, "--apply");
            var targetArg = HubCommands.FirstPositional(args);
            var product = Catalog.FindProduct(targetArg);
            if (product == null || !product.Commercial)
            {
                return HubCommands.Error(2, "license", "Specify a commercial CLI: cad, tia, revit, solid, codesys, elipse, eplan, ignition, or twincat.",
                    new[] { "codyte license cad --file ./cad.lic --apply" });
            }

            var fileArg = HubCommands.GetOption(args, "--file");
            var pickupArg = HubCommands.GetOption(args, "--pickup");

            if (string.IsNullOrWhiteSpace(fileArg) && string.IsNullOrWhiteSpace(pickupArg))
            {
                return HubCommands.Error(2, "license", "Provide --file <path> or --pickup <START-XXXX-XXXX>.",
                    new[]
                    {
                        "codyte license " + product.Id + " --file ./" + product.LicFileName + " --apply",
                        "codyte license " + product.Id + " --pickup START-XXXX-XXXX --apply"
                    });
            }

            var destPath = ResolveLicenseDestination(env, product);

            if (!string.IsNullOrWhiteSpace(fileArg))
            {
                if (!File.Exists(fileArg))
                    return HubCommands.Error(1, "license", "License file not found: " + fileArg, Array.Empty<string>());

                var content = File.ReadAllText(fileArg, Encoding.UTF8);
                var sha = HubCommands.ComputeSha256Hex(Encoding.UTF8.GetBytes(content));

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
                return HubCommands.Error(2, "license", "Invalid pickup code format (expected START-XXXX-XXXX).", Array.Empty<string>());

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
                        return HubCommands.Error(1, "license", "Pickup rejected (" + (int)resp.StatusCode + "): " + respText, Array.Empty<string>());

                    using (var doc = JsonDocument.Parse(respText))
                    {
                        var root = doc.RootElement;
                        var lic = root.TryGetProperty("lic", out var lc) ? lc.GetString() : null;
                        var expectedSha = root.TryGetProperty("sha256", out var sh) ? sh.GetString() : null;
                        if (string.IsNullOrWhiteSpace(lic))
                            return HubCommands.Error(1, "license", "Pickup response missing lic payload.", Array.Empty<string>());

                        var actualSha = HubCommands.ComputeSha256Hex(Encoding.UTF8.GetBytes(lic));
                        if (!string.IsNullOrWhiteSpace(expectedSha) &&
                            !string.Equals(actualSha, expectedSha.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            return HubCommands.Error(1, "license", "Pickup SHA-256 mismatch.", Array.Empty<string>());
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
                return HubCommands.Error(1, "license", "Pickup request failed: " + ex.Message, Array.Empty<string>());
            }
        }

        internal static string ResolveLicenseDestination(HubEnvironment env, ProductSpec product)
        {
            var detectedDir = env.ResolveProductInstallDir(product);
            var dir = (!string.IsNullOrWhiteSpace(detectedDir) && Directory.Exists(detectedDir))
                ? detectedDir
                : Path.Combine(env.InstallRoot, product.InstallFolder);
            return Path.Combine(dir, product.LicFileName);
        }

        private static string WriteLicenseFile(HubEnvironment env, ProductSpec product, string licContent)
        {
            var path = ResolveLicenseDestination(env, product);
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(path, licContent, new UTF8Encoding(false));
            return path;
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

        private static string ResolveAllowedOrigin(string siteBaseUrl, string requestOrigin)
        {
            var fallback = (siteBaseUrl ?? Catalog.DefaultSiteBase).Trim().TrimEnd('/');
            if (string.IsNullOrWhiteSpace(requestOrigin))
                return fallback;

            var trimmedOrigin = requestOrigin.Trim();
            if (!trimmedOrigin.EndsWith("/", StringComparison.Ordinal) &&
                Uri.TryCreate(fallback, UriKind.Absolute, out var baseUri) &&
                Uri.TryCreate(trimmedOrigin, UriKind.Absolute, out var reqUri) &&
                string.IsNullOrEmpty(reqUri.UserInfo) &&
                reqUri.AbsolutePath == "/" &&
                string.IsNullOrEmpty(reqUri.Query) &&
                string.IsNullOrEmpty(reqUri.Fragment) &&
                string.Equals(reqUri.Scheme, baseUri.Scheme, StringComparison.OrdinalIgnoreCase) &&
                reqUri.Port == baseUri.Port)
            {
                var baseHost = baseUri.Host;
                var counterpartHost = baseHost.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                    ? baseHost.Substring(4)
                    : "www." + baseHost;

                if (string.Equals(reqUri.Host, baseHost, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(reqUri.Host, counterpartHost, StringComparison.OrdinalIgnoreCase))
                {
                    return trimmedOrigin;
                }
            }

            return fallback;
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
    }
}
