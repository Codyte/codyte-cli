using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Start.Cli
{
    internal sealed class ProjectProfileModel
    {
        public const string CurrentSchema = "codyte-profile/v1";

        [JsonPropertyName("schema")]
        public string Schema { get; set; } = CurrentSchema;

        [JsonPropertyName("projectName")]
        public string ProjectName { get; set; } = string.Empty;

        [JsonPropertyName("workerMajor")]
        public int? WorkerMajor { get; set; }

        [JsonPropertyName("portalPid")]
        public int? PortalPid { get; set; }

        [JsonPropertyName("docRoots")]
        public string[] DocRoots { get; set; } = Array.Empty<string>();

        [JsonPropertyName("approvedSources")]
        public string[] ApprovedSources { get; set; } = Array.Empty<string>();

        [JsonPropertyName("aliasesFile")]
        public string AliasesFile { get; set; } = string.Empty;

        [JsonPropertyName("readOnly")]
        public bool ReadOnly { get; set; } = true;

        [JsonPropertyName("allowedClis")]
        public string[] AllowedClis { get; set; } = Array.Empty<string>();

        [JsonPropertyName("projectFile")]
        public string ProjectFile { get; set; } = string.Empty;

        [JsonPropertyName("defaultTargets")]
        public Dictionary<string, string> DefaultTargets { get; set; } = null;
    }

    internal sealed class ProfileIssue
    {
        public string Severity { get; set; } // "error" | "warning"
        public string Field { get; set; }
        public string Value { get; set; }
        public string Message { get; set; }
    }

    internal sealed class ProfileLoadResult
    {
        public bool Found { get; set; }
        public string Path { get; set; }
        public ProjectProfileModel Profile { get; set; }
        public string ParseError { get; set; }
    }

    internal static class ProjectProfile
    {
        public const string FileName = ".codyte.json";

        private static readonly JsonSerializerOptions ReadOpts = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        private static readonly JsonSerializerOptions WriteOpts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };

        private static readonly HashSet<string> MutatingVerbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "import", "write", "delete", "remove", "rm", "del",
            "create", "update", "install", "uninstall", "set",
            "edit", "patch", "modify", "add", "rename", "move",
            "deploy", "compile", "build", "save", "sync", "reset",
            "clean", "purge", "apply", "push", "upload", "publish",
            "download", "restore", "replace", "insert", "upsert",
            "generate", "gen", "scaffold", "init", "format", "fix"
        };

        private static readonly string[] MutatingVerbTokens = new[]
        {
            "-import", "-write", "-delete", "-remove", "-create",
            "-update", "-set", "-edit", "-patch", "-modify",
            "-add", "-rename", "-move", "-compile", "-save",
            "-sync", "-reset", "-clean", "-purge", "-apply",
            "import-", "write-", "delete-", "remove-", "create-",
            "update-", "set-", "edit-", "add-"
        };

        public static string FindProfilePath(string startDir)
        {
            try
            {
                var current = string.IsNullOrWhiteSpace(startDir)
                    ? Directory.GetCurrentDirectory()
                    : Path.GetFullPath(startDir);

                if (File.Exists(current))
                    current = Path.GetDirectoryName(current);

                while (!string.IsNullOrWhiteSpace(current))
                {
                    var candidate = Path.Combine(current, FileName);
                    if (File.Exists(candidate))
                        return candidate;

                    var parent = Directory.GetParent(current);
                    if (parent == null)
                        break;
                    current = parent.FullName;
                }
            }
            catch { }
            return null;
        }

        public static ProfileLoadResult LoadFromDir(string startDir)
        {
            var path = FindProfilePath(startDir);
            if (string.IsNullOrWhiteSpace(path))
                return new ProfileLoadResult { Found = false };

            try
            {
                var raw = File.ReadAllText(path, Encoding.UTF8);
                var model = JsonSerializer.Deserialize<ProjectProfileModel>(raw, ReadOpts);
                if (model == null)
                {
                    return new ProfileLoadResult
                    {
                        Found = true,
                        Path = path,
                        ParseError = "Empty or null JSON document in " + FileName
                    };
                }
                model.DocRoots ??= Array.Empty<string>();
                model.ApprovedSources ??= Array.Empty<string>();
                model.AllowedClis ??= Array.Empty<string>();
                return new ProfileLoadResult
                {
                    Found = true,
                    Path = path,
                    Profile = model
                };
            }
            catch (Exception ex)
            {
                return new ProfileLoadResult
                {
                    Found = true,
                    Path = path,
                    ParseError = ex.Message
                };
            }
        }

        public static ProjectProfileModel CreateTemplate(HubEnvironment env, string targetDir)
        {
            var fullDir = Path.GetFullPath(string.IsNullOrWhiteSpace(targetDir) ? Directory.GetCurrentDirectory() : targetDir);
            var projectName = Path.GetFileName(fullDir.TrimEnd('\\', '/'));
            if (string.IsNullOrWhiteSpace(projectName))
                projectName = "engineering-project";

            var docsSub = Path.Combine(fullDir, "docs");
            var docRoots = Directory.Exists(docsSub) ? new[] { "./docs" } : new[] { "." };
            var detectedMajor = McpServer.ResolveWorkerMajor(env, "tia");

            return new ProjectProfileModel
            {
                Schema = ProjectProfileModel.CurrentSchema,
                ProjectName = projectName,
                WorkerMajor = detectedMajor,
                PortalPid = null,
                DocRoots = docRoots,
                ApprovedSources = Array.Empty<string>(),
                AliasesFile = string.Empty,
                ReadOnly = true,
                AllowedClis = new[] { "proj", "tia", "cad", "elipse", "eplan" }
            };
        }

        public static string SerializeTemplate(ProjectProfileModel model)
        {
            return JsonSerializer.Serialize(model, WriteOpts) + "\n";
        }

        public static List<ProfileIssue> Validate(string profilePath, ProjectProfileModel model)
        {
            var issues = new List<ProfileIssue>();
            var baseDir = Path.GetDirectoryName(Path.GetFullPath(profilePath)) ?? Directory.GetCurrentDirectory();

            if (!string.Equals(model.Schema, ProjectProfileModel.CurrentSchema, StringComparison.Ordinal))
            {
                issues.Add(new ProfileIssue
                {
                    Severity = "error",
                    Field = "schema",
                    Value = model.Schema,
                    Message = "Expected schema '" + ProjectProfileModel.CurrentSchema + "'."
                });
            }

            if (string.IsNullOrWhiteSpace(model.ProjectName))
            {
                issues.Add(new ProfileIssue
                {
                    Severity = "error",
                    Field = "projectName",
                    Value = model.ProjectName,
                    Message = "projectName must be a non-empty string."
                });
            }

            if (model.WorkerMajor.HasValue && model.WorkerMajor.Value <= 0)
            {
                issues.Add(new ProfileIssue
                {
                    Severity = "error",
                    Field = "workerMajor",
                    Value = model.WorkerMajor.Value.ToString(),
                    Message = "workerMajor must be a positive integer."
                });
            }

            if (model.PortalPid.HasValue && model.PortalPid.Value <= 0)
            {
                issues.Add(new ProfileIssue
                {
                    Severity = "error",
                    Field = "portalPid",
                    Value = model.PortalPid.Value.ToString(),
                    Message = "portalPid must be a positive integer."
                });
            }

            if (model.DocRoots != null)
            {
                foreach (var root in model.DocRoots)
                {
                    if (string.IsNullOrWhiteSpace(root))
                    {
                        issues.Add(new ProfileIssue
                        {
                            Severity = "warning",
                            Field = "docRoots",
                            Value = root,
                            Message = "Empty entry in docRoots."
                        });
                        continue;
                    }

                    var resolved = Path.IsPathRooted(root)
                        ? root
                        : Path.GetFullPath(Path.Combine(baseDir, root));
                    if (!Directory.Exists(resolved))
                    {
                        issues.Add(new ProfileIssue
                        {
                            Severity = "error",
                            Field = "docRoots",
                            Value = root,
                            Message = "Document root directory not found: " + resolved
                        });
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(model.AliasesFile))
            {
                var resolved = Path.IsPathRooted(model.AliasesFile)
                    ? model.AliasesFile
                    : Path.GetFullPath(Path.Combine(baseDir, model.AliasesFile));
                if (!File.Exists(resolved))
                {
                    issues.Add(new ProfileIssue
                    {
                        Severity = "error",
                        Field = "aliasesFile",
                        Value = model.AliasesFile,
                        Message = "Aliases file not found: " + resolved
                    });
                }
            }

            if (model.AllowedClis != null)
            {
                foreach (var cli in model.AllowedClis)
                {
                    if (string.IsNullOrWhiteSpace(cli)) continue;
                    var trimmed = cli.Trim().ToLowerInvariant();
                    if (trimmed != "codyte" && Catalog.FindProduct(trimmed) == null)
                    {
                        issues.Add(new ProfileIssue
                        {
                            Severity = "warning",
                            Field = "allowedClis",
                            Value = cli,
                            Message = "Unknown CLI in allowedClis: " + cli
                        });
                    }
                }
            }

            return issues;
        }

        public static bool IsMutatingInvocation(string canonicalCli, string[] args, out string reason)
        {
            reason = null;
            if (args == null || args.Length == 0)
                return false;

            // 1. Explicit --apply flag always mutates.
            foreach (var raw in args)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var a = raw.Trim();
                if (string.Equals(a, "--apply", StringComparison.OrdinalIgnoreCase) ||
                    a.StartsWith("--apply=", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.Equals(a, "--apply=false", StringComparison.OrdinalIgnoreCase))
                    {
                        reason = "Argument '--apply' is blocked while .codyte.json readOnly is true.";
                        return true;
                    }
                }
            }

            // 2. Check positional verbs (first two non-flag tokens) for mutating verbs.
            var checkedPositionals = 0;
            for (var i = 0; i < args.Length && checkedPositionals < 2; i++)
            {
                var a = args[i]?.Trim();
                if (string.IsNullOrEmpty(a)) continue;
                if (a.StartsWith("-"))
                {
                    // Skip value for common flag=value or two-token option
                    continue;
                }

                checkedPositionals++;
                var lower = a.ToLowerInvariant();
                if (MutatingVerbs.Contains(lower))
                {
                    reason = "Mutating verb '" + a + "' on '" + canonicalCli + "' is blocked while .codyte.json readOnly is true.";
                    return true;
                }

                foreach (var tok in MutatingVerbTokens)
                {
                    if (lower.Contains(tok, StringComparison.Ordinal))
                    {
                        reason = "Mutating verb '" + a + "' on '" + canonicalCli + "' is blocked while .codyte.json readOnly is true.";
                        return true;
                    }
                }
            }

            return false;
        }

        public static string NormalizeCliId(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var trimmed = raw.Trim().ToLowerInvariant();
            if (trimmed == "codyte" || trimmed == "hub" || trimmed == "codyte-cli")
                return "codyte";
            var product = Catalog.FindProduct(trimmed);
            return product != null ? product.Command : trimmed;
        }

        public static bool IsCliAllowed(ProjectProfileModel profile, string canonicalCli, out string reason)
        {
            reason = null;
            if (profile == null || profile.AllowedClis == null)
                return true;

            var allowed = new List<string>();
            foreach (var entry in profile.AllowedClis)
            {
                var norm = NormalizeCliId(entry);
                if (!string.IsNullOrEmpty(norm) && !allowed.Contains(norm, StringComparer.OrdinalIgnoreCase))
                    allowed.Add(norm);
            }

            // Empty allowedClis means no allowlist restriction is configured.
            if (allowed.Count == 0)
                return true;

            var target = NormalizeCliId(canonicalCli);
            if (allowed.Contains(target, StringComparer.OrdinalIgnoreCase))
                return true;

            reason = "CLI '" + target + "' is not allowed by .codyte.json allowedClis [" + string.Join(", ", allowed) + "].";
            return false;
        }

        public static object BuildAppliedProfileSummary(ProfileLoadResult load)
        {
            if (load == null || !load.Found)
                return null;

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
                parseError = string.IsNullOrWhiteSpace(load.ParseError) ? null : load.ParseError
            };
        }
    }
}
