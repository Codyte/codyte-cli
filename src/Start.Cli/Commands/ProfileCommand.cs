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
    internal static class ProfileCommand
    {
        // ------------------------------------------------------------------
        // 8. proj (forwarder)
        // ------------------------------------------------------------------
        public static CommandOutput Proj(HubEnvironment env, string[] args)
        {
            var projSpec = Catalog.FindProduct("proj");
            var dir = env.ResolveProductInstallDir(projSpec);
            var cmd = HubCommands.FindInstalledCommand(env, projSpec, dir);

            if (string.IsNullOrEmpty(cmd))
            {
                return HubCommands.Error(1, "proj", "Proj-CLI is not installed yet.",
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
            var manifest = HubCommands.GetOption(args, "--manifest");
            var installed = Catalog.Products
                .Where(p => p.Id == "proj" || p.Id == "cad" || p.Id == "tia" || p.Id == "codesys" || p.Id == "elipse" || p.Id == "eplan")
                .Select(p => new
                {
                    id = p.Id,
                    command = HubCommands.FindInstalledCommand(env, p, env.ResolveProductInstallDir(p))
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
                return HubCommands.Error(1, "fat", "fat-runner.ps1 not found on this machine.",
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
            var sub = HubCommands.FirstPositional(args) ?? "show";
            var dirOpt = HubCommands.GetOption(args, "--dir");
            var targetDir = string.IsNullOrWhiteSpace(dirOpt)
                ? Directory.GetCurrentDirectory()
                : Path.GetFullPath(dirOpt);
            var apply = HubCommands.HasFlag(args, "--apply");
            var force = HubCommands.HasFlag(args, "--force");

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

            return HubCommands.Error(2, "profile", "Unknown profile subcommand: " + sub + " (use init, show, or validate).",
                new[] { "codyte profile show", "codyte profile init --apply", "codyte profile validate" });
        }
    }
}
