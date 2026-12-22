using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Start.Cli.Mcp
{
    internal static class McpLauncher
    {
        public static string ResolveExecutablePath(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return null;
            if (Path.IsPathRooted(fileName))
                return File.Exists(fileName) ? fileName : null;

            var candidateName = fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? fileName
                : fileName + ".exe";

            var sysDir = Environment.SystemDirectory;
            if (!string.IsNullOrWhiteSpace(sysDir))
            {
                var sysCandidate = Path.Combine(sysDir, candidateName);
                if (File.Exists(sysCandidate)) return sysCandidate;
            }

            var pathVar = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (var dir in pathVar.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                var full = Path.Combine(dir.Trim(), candidateName);
                if (File.Exists(full)) return full;
            }
            return null;
        }

        public static string QuoteCliArg(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return "\"\"";
            if (arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
            return "\"" + arg.Replace("\"", "\\\"") + "\"";
        }

        public static bool IsProcessAlive(int pid)
        {
            if (pid <= 0) return false;
            try
            {
                using (var p = Process.GetProcessById(pid))
                    return !p.HasExited;
            }
            catch
            {
                return false;
            }
        }

        public static List<string> ResolveCandidateDirs(HubEnvironment env, ProductSpec p)
        {
            var candidateDirs = new List<string>();
            void AddDir(string d)
            {
                if (!string.IsNullOrWhiteSpace(d) && Directory.Exists(d) &&
                    !candidateDirs.Any(x => string.Equals(x, d, StringComparison.OrdinalIgnoreCase)))
                {
                    candidateDirs.Add(d);
                }
            }

            AddDir(env.ResolveProductInstallDir(p));
            if (!string.IsNullOrWhiteSpace(p.Slug))
                AddDir(Path.Combine(env.UserProfileDir, ".agents", "skills", p.Slug));
            AddDir(Path.Combine(env.InstallRoot, p.InstallFolder));
            return candidateDirs;
        }

        public static McpServer.CliLaunchSpec ResolveDirectExeLaunch(HubEnvironment env, ProductSpec p)
        {
            var candidateDirs = ResolveCandidateDirs(env, p);
            foreach (var dir in candidateDirs)
            {
                var exeCandidates = new List<string>
                {
                    Path.Combine(dir, "scripts", p.Command + ".exe"),
                    Path.Combine(dir, p.Command + ".exe"),
                    Path.Combine(dir, "runtime", p.Command + ".exe"),
                    Path.Combine(dir, "bin", p.Command + ".exe")
                };
                if (string.Equals(p.Id, "revit", StringComparison.OrdinalIgnoreCase))
                    exeCandidates.Insert(0, Path.Combine(dir, "scripts", "rvt.exe"));

                foreach (var exe in exeCandidates)
                {
                    if (File.Exists(exe))
                        return new McpServer.CliLaunchSpec { FileName = exe, IsDirectExe = true, InstallDir = dir };
                }
            }

            var binExe = Path.Combine(env.LocalBinDir, p.Command + ".exe");
            if (File.Exists(binExe))
                return new McpServer.CliLaunchSpec { FileName = binExe, IsDirectExe = true, InstallDir = env.LocalBinDir };

            return null;
        }

        public static McpServer.CliLaunchSpec ResolvePs1ShimLaunch(HubEnvironment env, ProductSpec p)
        {
            var candidateDirs = ResolveCandidateDirs(env, p);
            foreach (var dir in candidateDirs)
            {
                var ps1Candidates = new List<string>
                {
                    Path.Combine(dir, "scripts", p.Command + ".ps1"),
                    Path.Combine(dir, p.Command + ".ps1")
                };
                if (string.Equals(p.Id, "revit", StringComparison.OrdinalIgnoreCase))
                    ps1Candidates.Add(Path.Combine(dir, "scripts", "rvt.ps1"));

                foreach (var ps1 in ps1Candidates)
                {
                    if (File.Exists(ps1))
                    {
                        return new McpServer.CliLaunchSpec
                        {
                            FileName = "pwsh",
                            PrefixArgs = new[] { "-NoProfile", "-File", ps1 },
                            IsDirectExe = false,
                            InstallDir = dir
                        };
                    }
                }
            }
            return null;
        }

        public static McpServer.CliLaunchSpec ResolveShimOnlyLaunch(HubEnvironment env, ProductSpec p)
        {
            var directExe = ResolveDirectExeLaunch(env, p);
            if (directExe != null)
            {
                // Native shims under scripts\<cmd>.exe delegate meta-verbs (init/update/etc.) to scripts\<cmd>.ps1.
                // If directExe points to a worker binary under runtime\ or bin\, prefer the .ps1 shim instead.
                var parentDirName = Path.GetFileName(Path.GetDirectoryName(directExe.FileName) ?? string.Empty);
                var isWorkerDir = string.Equals(parentDirName, "runtime", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(parentDirName, "bin", StringComparison.OrdinalIgnoreCase);
                if (!isWorkerDir)
                    return directExe;

                var ps1Fallback = ResolvePs1ShimLaunch(env, p);
                if (ps1Fallback != null)
                    return ps1Fallback;

                return directExe;
            }

            var ps1 = ResolvePs1ShimLaunch(env, p);
            if (ps1 != null)
                return ps1;

            return ResolveCliLaunch(env, p);
        }

        public static McpServer.CliLaunchSpec ResolveCliLaunch(HubEnvironment env, ProductSpec p)
        {
            var directExe = ResolveDirectExeLaunch(env, p);
            if (directExe != null)
                return directExe;

            var candidateDirs = ResolveCandidateDirs(env, p);

            foreach (var dir in candidateDirs)
            {
                var pyCandidates = new[]
                {
                    Path.Combine(dir, p.Command + ".py"),
                    Path.Combine(dir, "scripts", p.Command + ".py")
                };
                foreach (var py in pyCandidates)
                {
                    if (File.Exists(py))
                    {
                        var bundledPy = Path.Combine(dir, "python", "python.exe");
                        var pyBin = File.Exists(bundledPy) ? bundledPy : "python";
                        return new McpServer.CliLaunchSpec
                        {
                            FileName = pyBin,
                            PrefixArgs = new[] { py },
                            IsDirectExe = false,
                            InstallDir = dir
                        };
                    }
                }
            }

            var ps1Shim = ResolvePs1ShimLaunch(env, p);
            if (ps1Shim != null)
                return ps1Shim;

            foreach (var dir in candidateDirs)
            {
                var cmdInDir = Path.Combine(dir, p.Command + ".cmd");
                if (File.Exists(cmdInDir))
                {
                    return new McpServer.CliLaunchSpec
                    {
                        FileName = "cmd.exe",
                        PrefixArgs = new[] { "/c", cmdInDir },
                        IsDirectExe = false,
                        InstallDir = dir
                    };
                }
            }

            var binCmd = Path.Combine(env.LocalBinDir, p.Command + ".cmd");
            if (File.Exists(binCmd))
            {
                return new McpServer.CliLaunchSpec
                {
                    FileName = "cmd.exe",
                    PrefixArgs = new[] { "/c", binCmd },
                    IsDirectExe = false,
                    InstallDir = env.LocalBinDir
                };
            }

            return null;
        }
    }
}
