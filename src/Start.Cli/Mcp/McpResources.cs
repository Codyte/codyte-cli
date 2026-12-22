// ====================== BEGIN NAV INDEX ======================
// NAV INDEX — auto-generated symbol map (refresh via the navindex skill: https://github.com/Codyte/navindex)
//   L42      52B  class ResourceFingerprint
//   L44      44B  .Version
//   L45      48B  .MtimeUtcTicks
//   L46      39B  .Size
//   L47      44B  .Sha256
//   L49     469B  .Matches
//   L59      52B  class CachedResourceEntry
//   L61      40B  .Uri
//   L62      67B  .MimeType
//   L63      41B  .Text
//   L64      68B  .Fingerprint
//   L67     442B  class McpResources
//   L75     1.4K  .BuildResourcesList
//   L113    963B  .BuildResourceTemplatesList
//   L137    3.5K  .HandleReadAsync
//   L207    1.3K  .TryParseUri
//   L241    2.6K  .SerializeResourceResult
//   L319    1.0K  .ComputeCliFingerprint
//   L345    924B  .ComputeCatalogFingerprint
//   L366    1.1K  .ComputeFileFingerprint
//   L395    933B  .ReadInstalledVersion
//   L417    1.1K  .BuildCatalogJson
//   L447    368B  .GetCacheRootKey
//   L455   1002B  .GetOrLoadStoreLocked
//   L481    501B  .SaveStoreBestEffortLocked
// ======================= END NAV INDEX =======================

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Start.Cli.Kit;

namespace Start.Cli.Mcp
{
    internal sealed class ResourceFingerprint
    {
        public string Version { get; set; }
        public long MtimeUtcTicks { get; set; }
        public long Size { get; set; }
        public string Sha256 { get; set; }

        public bool Matches(ResourceFingerprint other)
        {
            if (other == null) return false;
            return string.Equals(Version ?? string.Empty, other.Version ?? string.Empty, StringComparison.Ordinal) &&
                   MtimeUtcTicks == other.MtimeUtcTicks &&
                   Size == other.Size &&
                   string.Equals(Sha256 ?? string.Empty, other.Sha256 ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal sealed class CachedResourceEntry
    {
        public string Uri { get; set; }
        public string MimeType { get; set; } = "application/json";
        public string Text { get; set; }
        public ResourceFingerprint Fingerprint { get; set; }
    }

    internal static class McpResources
    {
        private const long MaxHashBytes = 16L * 1024L * 1024L;
        private const int ProbeTimeoutMs = 15000;
        private static readonly object CacheLock = new object();
        private static readonly Dictionary<string, Dictionary<string, CachedResourceEntry>> MemoryCaches =
            new Dictionary<string, Dictionary<string, CachedResourceEntry>>(StringComparer.OrdinalIgnoreCase);

        public static object BuildResourcesList(HubEnvironment env)
        {
            var items = new List<object>
            {
                new
                {
                    uri = "codyte://catalog",
                    name = "Codyte CLI Catalog",
                    description = "Catalog of registered START engineering CLIs, installation status, versions, and companion skills.",
                    mimeType = "application/json"
                },
                new
                {
                    uri = "codyte://codyte/verbs",
                    name = "Codyte Hub Verbs",
                    description = "Cached help --json verb catalog for Codyte CLI Hub.",
                    mimeType = "application/json"
                }
            };

            foreach (var p in Catalog.Products)
            {
                var launch = McpLauncher.ResolveCliLaunch(env, p);
                if (launch != null)
                {
                    items.Add(new
                    {
                        uri = "codyte://" + p.Id + "/verbs",
                        name = p.Name + " Verbs",
                        description = "Cached help --json verb catalog for " + p.Name + " (invalidated by binary version/mtime/sha256).",
                        mimeType = "application/json"
                    });
                }
            }

            return new { resources = items };
        }

        public static object BuildResourceTemplatesList()
        {
            return new
            {
                resourceTemplates = new object[]
                {
                    new
                    {
                        uriTemplate = "codyte://{cli}/verbs",
                        name = "CLI Verb Catalog",
                        description = "Verb catalog (help --json) for any registered START CLI, cached by binary fingerprint.",
                        mimeType = "application/json"
                    },
                    new
                    {
                        uriTemplate = "codyte://{cli}/schema/{verb}",
                        name = "CLI Verb Schema",
                        description = "Verb JSON schema (help <verb> --schema) for any registered START CLI, cached by binary fingerprint.",
                        mimeType = "application/json"
                    }
                }
            };
        }

        public static async Task<string> HandleReadAsync(HubEnvironment env, JsonElement? idClone, JsonElement paramsProp)
        {
            var uri = McpCatalog.GetJsonString(paramsProp, "uri");
            if (string.IsNullOrWhiteSpace(uri))
                return McpCatalog.SerializeRpcError(idClone, -32602, "Invalid params: missing resource uri.");

            uri = uri.Trim();
            if (!TryParseUri(uri, out var kind, out var cliRaw, out var verb))
                return McpCatalog.SerializeRpcError(idClone, -32002, "Resource not found: " + uri);

            if (kind == "catalog")
            {
                var catalogFp = ComputeCatalogFingerprint(env);
                var (entry, cacheHit) = await GetOrBuild(env, uri, catalogFp, () =>
                {
                    var text = BuildCatalogJson(env);
                    return Task.FromResult((Ok: true, Text: text, Error: (string)null));
                }).ConfigureAwait(false);

                return SerializeResourceResult(idClone, entry, cacheHit, env);
            }

            if (!McpCatalog.TryResolveCliTarget(cliRaw, out var canonicalCli, out var product))
                return McpCatalog.SerializeRpcError(idClone, -32002, "Unknown CLI in resource URI: " + cliRaw);

            var canonicalUri = kind == "verbs"
                ? "codyte://" + (product != null ? product.Id : "codyte") + "/verbs"
                : "codyte://" + (product != null ? product.Id : "codyte") + "/schema/" + verb;

            McpServer.CliLaunchSpec launch = null;
            if (product != null)
            {
                launch = McpLauncher.ResolveCliLaunch(env, product);
                if (launch == null)
                    return McpCatalog.SerializeRpcError(idClone, -32002, product.Name + " is not installed.");
            }

            var fp = ComputeCliFingerprint(canonicalCli, launch);
            var (resEntry, hit) = await GetOrBuild(env, canonicalUri, fp, async () =>
            {
                var cliArgs = kind == "verbs"
                    ? new[] { "help", "--json" }
                    : new[] { "help", verb, "--schema" };

                if (product == null)
                {
                    var cmdOut = HubCommands.Help(kind == "verbs" ? new[] { "--json" } : new[] { verb, "--schema" });
                    var text = cmdOut.RawOutput ?? HubCommands.Serialize(cmdOut.Payload);
                    return (cmdOut.ExitCode == 0, text, cmdOut.ExitCode == 0 ? null : text);
                }

                var fullArgs = (launch.PrefixArgs ?? Array.Empty<string>()).Concat(cliArgs).ToArray();
                var hostEnv = CliDaemon.CaptureHostEnv(canonicalCli, env.GetEnv);
                var pr = await McpTransport.RunProcessAsync(env, launch.FileName, fullArgs, launch.InstallDir, ProbeTimeoutMs, hostEnv)
                    .ConfigureAwait(false);
                if (pr.ExitCode != 0)
                {
                    var errMsg = string.IsNullOrWhiteSpace(pr.StdErr) ? pr.StdOut : pr.StdErr;
                    return (false, null, "CLI returned exit " + pr.ExitCode + ": " + (errMsg ?? string.Empty).Trim());
                }
                return (true, pr.StdOut ?? string.Empty, null);
            }).ConfigureAwait(false);

            if (resEntry == null)
                return McpCatalog.SerializeRpcError(idClone, -32603, "Failed to read resource " + uri);

            resEntry.Uri = uri;
            return SerializeResourceResult(idClone, resEntry, hit, env);
        }

        internal static bool TryParseUri(string uri, out string kind, out string cli, out string verb)
        {
            kind = null;
            cli = null;
            verb = null;
            if (string.IsNullOrWhiteSpace(uri)) return false;
            if (!uri.StartsWith("codyte://", StringComparison.OrdinalIgnoreCase)) return false;

            var rest = uri.Substring("codyte://".Length).Trim('/');
            if (string.IsNullOrWhiteSpace(rest)) return false;
            var parts = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length == 1 && string.Equals(parts[0], "catalog", StringComparison.OrdinalIgnoreCase))
            {
                kind = "catalog";
                return true;
            }
            if (parts.Length == 2 && string.Equals(parts[1], "verbs", StringComparison.OrdinalIgnoreCase))
            {
                kind = "verbs";
                cli = parts[0];
                return true;
            }
            if (parts.Length == 3 && string.Equals(parts[1], "schema", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(parts[2]))
            {
                kind = "schema";
                cli = parts[0];
                verb = parts[2];
                return true;
            }
            return false;
        }

        private static string SerializeResourceResult(JsonElement? idClone, CachedResourceEntry entry, bool cacheHit, HubEnvironment env)
        {
            var bounded = CliOutputGuard.EnforceForCurrentHost(
                entry.Text ?? string.Empty,
                env.ScratchDir,
                "mcp-resource",
                "START_CLI_OUTPUT_LIMIT",
                env.GetEnv);

            return McpCatalog.SerializeRpcResult(idClone, new
            {
                contents = new object[]
                {
                    new
                    {
                        uri = entry.Uri,
                        mimeType = entry.MimeType ?? "application/json",
                        text = bounded
                    }
                },
                _meta = new
                {
                    cacheHit,
                    fingerprint = entry.Fingerprint
                }
            });
        }

        private static async Task<(CachedResourceEntry Entry, bool Hit)> GetOrBuild(
            HubEnvironment env,
            string uri,
            ResourceFingerprint fp,
            Func<Task<(bool Ok, string Text, string Error)>> factory)
        {
            var cacheRoot = GetCacheRootKey(env);
            lock (CacheLock)
            {
                var store = GetOrLoadStoreLocked(cacheRoot, env);
                if (store.TryGetValue(uri, out var existing) && existing.Fingerprint != null && existing.Fingerprint.Matches(fp))
                {
                    return (new CachedResourceEntry
                    {
                        Uri = uri,
                        MimeType = existing.MimeType,
                        Text = existing.Text,
                        Fingerprint = existing.Fingerprint
                    }, true);
                }
            }

            var built = await factory().ConfigureAwait(false);
            if (!built.Ok)
                throw new InvalidOperationException(built.Error ?? ("Resource build failed: " + uri));

            var entry = new CachedResourceEntry
            {
                Uri = uri,
                MimeType = "application/json",
                Text = built.Text,
                Fingerprint = fp
            };

            lock (CacheLock)
            {
                var store = GetOrLoadStoreLocked(cacheRoot, env);
                store[uri] = entry;
                SaveStoreBestEffortLocked(env, store);
            }

            return (new CachedResourceEntry
            {
                Uri = uri,
                MimeType = entry.MimeType,
                Text = entry.Text,
                Fingerprint = entry.Fingerprint
            }, false);
        }

        internal static ResourceFingerprint ComputeCliFingerprint(string canonicalCli, McpServer.CliLaunchSpec launch)
        {
            if (launch == null || string.Equals(canonicalCli, "codyte", StringComparison.OrdinalIgnoreCase))
            {
                var selfPath = Environment.ProcessPath;
                return ComputeFileFingerprint(selfPath, Catalog.HubVersion);
            }

            var version = ReadInstalledVersion(launch.InstallDir);
            string targetFile = launch.FileName;
            if (!launch.IsDirectExe && launch.PrefixArgs != null)
            {
                for (var i = launch.PrefixArgs.Length - 1; i >= 0; i--)
                {
                    var candidate = launch.PrefixArgs[i];
                    if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                    {
                        targetFile = candidate;
                        break;
                    }
                }
            }

            return ComputeFileFingerprint(targetFile, version);
        }

        private static ResourceFingerprint ComputeCatalogFingerprint(HubEnvironment env)
        {
            var sb = new StringBuilder();
            sb.Append(Catalog.HubVersion).Append('|');
            foreach (var p in Catalog.Products)
            {
                var dir = env.ResolveProductInstallDir(p);
                var cmd = HubCommands.FindInstalledCommand(env, p, dir);
                var ver = Directory.Exists(dir) ? ReadInstalledVersion(dir) : string.Empty;
                sb.Append(p.Id).Append('=').Append(cmd ?? string.Empty).Append('@').Append(ver).Append(';');
            }
            var raw = Encoding.UTF8.GetBytes(sb.ToString());
            return new ResourceFingerprint
            {
                Version = Catalog.HubVersion,
                MtimeUtcTicks = 0,
                Size = raw.Length,
                Sha256 = HubCommands.ComputeSha256Hex(raw)
            };
        }

        private static ResourceFingerprint ComputeFileFingerprint(string path, string version)
        {
            var fp = new ResourceFingerprint { Version = version ?? string.Empty };
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return fp;

            try
            {
                var fi = new FileInfo(path);
                fp.MtimeUtcTicks = fi.LastWriteTimeUtc.Ticks;
                fp.Size = fi.Length;
                if (fi.Length <= MaxHashBytes)
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var sha = SHA256.Create())
                    {
                        var hash = sha.ComputeHash(fs);
                        fp.Sha256 = Convert.ToHexString(hash).ToLowerInvariant();
                    }
                }
                else
                {
                    fp.Sha256 = "size:" + fi.Length + ":mtime:" + fi.LastWriteTimeUtc.Ticks;
                }
            }
            catch { }
            return fp;
        }

        private static string ReadInstalledVersion(string installDir)
        {
            if (string.IsNullOrWhiteSpace(installDir)) return string.Empty;
            try
            {
                var meta = Path.Combine(installDir, ".codyte-installed.json");
                if (File.Exists(meta))
                {
                    using (var doc = JsonDocument.Parse(File.ReadAllText(meta, Encoding.UTF8)))
                    {
                        if (doc.RootElement.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String)
                            return v.GetString() ?? string.Empty;
                    }
                }
                var verTxt = Path.Combine(installDir, "version.txt");
                if (File.Exists(verTxt))
                    return File.ReadAllText(verTxt, Encoding.UTF8).Trim();
            }
            catch { }
            return string.Empty;
        }

        private static string BuildCatalogJson(HubEnvironment env)
        {
            var clis = Catalog.Products.Select(p =>
            {
                var dir = env.ResolveProductInstallDir(p);
                var cmd = HubCommands.FindInstalledCommand(env, p, dir);
                var installed = Directory.Exists(dir) && !string.IsNullOrEmpty(cmd);
                return new
                {
                    id = p.Id,
                    name = p.Name,
                    command = p.Command,
                    slug = p.Slug,
                    commercial = p.Commercial,
                    bootVerb = p.BootVerb,
                    extensions = p.ProjectExtensions,
                    installed,
                    version = installed ? ReadInstalledVersion(dir) : null
                };
            }).ToArray();

            return HubCommands.Serialize(new
            {
                ok = true,
                hubVersion = Catalog.HubVersion,
                clis,
                companionSkills = Catalog.CompanionSkills.Select(s => new { id = s.Id, repo = s.Repo }).ToArray()
            });
        }

        private static string GetCacheRootKey(HubEnvironment env)
        {
            var root = (env != null && !string.IsNullOrWhiteSpace(env.InstallRoot))
                ? env.InstallRoot
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "START-CLI");
            return Path.GetFullPath(root);
        }

        private static Dictionary<string, CachedResourceEntry> GetOrLoadStoreLocked(string cacheRoot, HubEnvironment env)
        {
            if (MemoryCaches.TryGetValue(cacheRoot, out var store))
                return store;

            store = new Dictionary<string, CachedResourceEntry>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var file = Path.Combine(cacheRoot, "cache", "mcp-resources.json");
                if (File.Exists(file))
                {
                    var raw = File.ReadAllText(file, Encoding.UTF8);
                    var loaded = JsonSerializer.Deserialize<Dictionary<string, CachedResourceEntry>>(raw);
                    if (loaded != null)
                    {
                        foreach (var kv in loaded)
                            store[kv.Key] = kv.Value;
                    }
                }
            }
            catch { }

            MemoryCaches[cacheRoot] = store;
            return store;
        }

        private static void SaveStoreBestEffortLocked(HubEnvironment env, Dictionary<string, CachedResourceEntry> store)
        {
            try
            {
                var dir = Path.Combine(GetCacheRootKey(env), "cache");
                Directory.CreateDirectory(dir);
                var file = Path.Combine(dir, "mcp-resources.json");
                File.WriteAllText(file, JsonSerializer.Serialize(store), new UTF8Encoding(false));
            }
            catch { }
        }
    }
}
