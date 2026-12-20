using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Start.Cli
{
    internal sealed class ProcessResult
    {
        public int ExitCode { get; set; }
        public string StdOut { get; set; } = string.Empty;
        public string StdErr { get; set; } = string.Empty;
    }

    internal sealed class HubEnvironment
    {
        public string SiteBaseUrl { get; set; } = Catalog.DefaultSiteBase;
        public string InstallRoot { get; set; }
        public string LocalBinDir { get; set; }
        public string UserProfileDir { get; set; }
        public string ScratchDir { get; set; }
        public string LocalSkillsSourceDir { get; set; }
        public Func<string, string> GetEnv { get; set; } = Environment.GetEnvironmentVariable;
        public HttpClient Http { get; set; }
        public Action<string> OpenBrowser { get; set; }
        public Func<string, string[], string, ProcessResult> RunProcess { get; set; }
        public Func<string, bool> PathExists { get; set; } = p => Directory.Exists(p) || File.Exists(p);
        public string[] ProgramFilesRoots { get; set; }

        public static HubEnvironment CreateDefault()
        {
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var siteOverride = Environment.GetEnvironmentVariable("START_HUB_SITE_URL");
            var installOverride = Environment.GetEnvironmentVariable("START_HUB_INSTALL_ROOT");
            var binOverride = Environment.GetEnvironmentVariable("START_HUB_BIN_DIR");
            var skillsSrcOverride = Environment.GetEnvironmentVariable("START_HUB_SKILLS_SOURCE");

            var installRoot = !string.IsNullOrWhiteSpace(installOverride)
                ? installOverride.Trim()
                : Path.Combine(localAppData, "START-CLI");

            var localBin = !string.IsNullOrWhiteSpace(binOverride)
                ? binOverride.Trim()
                : Path.Combine(userProfile, ".local", "bin");

            var scratchDir = Path.Combine(installRoot, "scratch");

            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var roots = new List<string>();
            if (!string.IsNullOrWhiteSpace(pf)) roots.Add(pf);
            if (!string.IsNullOrWhiteSpace(pf86) && !string.Equals(pf, pf86, StringComparison.OrdinalIgnoreCase))
                roots.Add(pf86);

            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Codyte-CLI/" + Catalog.HubVersion);

            return new HubEnvironment
            {
                SiteBaseUrl = string.IsNullOrWhiteSpace(siteOverride)
                    ? Catalog.DefaultSiteBase
                    : siteOverride.Trim().TrimEnd('/'),
                InstallRoot = installRoot,
                LocalBinDir = localBin,
                UserProfileDir = userProfile,
                ScratchDir = scratchDir,
                LocalSkillsSourceDir = string.IsNullOrWhiteSpace(skillsSrcOverride) ? null : skillsSrcOverride.Trim(),
                Http = client,
                ProgramFilesRoots = roots.ToArray(),
                OpenBrowser = url =>
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
                    }
                    catch { /* headless fallback prints url */ }
                },
                RunProcess = DefaultRunProcess
            };
        }

        public static ProcessResult DefaultRunProcess(string fileName, string[] args, string workingDir)
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            if (!string.IsNullOrWhiteSpace(workingDir) && Directory.Exists(workingDir))
                psi.WorkingDirectory = workingDir;

            if (args != null)
            {
                foreach (var a in args)
                    psi.ArgumentList.Add(a ?? string.Empty);
            }

            using (var p = Process.Start(psi))
            {
                if (p == null)
                    return new ProcessResult { ExitCode = 1, StdErr = "Failed to start process: " + fileName };

                var outTask = p.StandardOutput.ReadToEndAsync();
                var errTask = p.StandardError.ReadToEndAsync();
                p.WaitForExit();
                Task.WaitAll(outTask, errTask);
                return new ProcessResult
                {
                    ExitCode = p.ExitCode,
                    StdOut = outTask.Result ?? string.Empty,
                    StdErr = errTask.Result ?? string.Empty
                };
            }
        }

        public string ResolveProductInstallDir(ProductSpec product)
        {
            if (!string.IsNullOrWhiteSpace(product.EnvHomeVar))
            {
                var envVal = GetEnv(product.EnvHomeVar);
                if (!string.IsNullOrWhiteSpace(envVal) && Directory.Exists(envVal))
                    return envVal;
            }
            var stdDir = Path.Combine(InstallRoot, product.InstallFolder);
            if (Directory.Exists(stdDir)) return stdDir;

            var devSkillDir = Path.Combine(UserProfileDir, ".agents", "skills", product.Id);
            if (Directory.Exists(devSkillDir)) return devSkillDir;

            return stdDir;
        }

        public string ResolveLicensePath(ProductSpec product)
        {
            if (string.IsNullOrWhiteSpace(product.LicFileName)) return null;
            var dir = ResolveProductInstallDir(product);
            var candidate = Path.Combine(dir, product.LicFileName);
            if (File.Exists(candidate)) return candidate;
            return Path.Combine(InstallRoot, product.InstallFolder, product.LicFileName);
        }

        public Dictionary<string, string> DetectAgentSkillRoots()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var candidates = new (string Host, string ProbeDir, string SkillsDir)[]
            {
                ("antigravity", Path.Combine(UserProfileDir, ".gemini"), Path.Combine(UserProfileDir, ".gemini", "config", "skills")),
                ("agents-shared", Path.Combine(UserProfileDir, ".agents"), Path.Combine(UserProfileDir, ".agents", "skills")),
                ("claude", Path.Combine(UserProfileDir, ".claude"), Path.Combine(UserProfileDir, ".claude", "skills")),
                ("codex", Path.Combine(UserProfileDir, ".codex"), Path.Combine(UserProfileDir, ".codex", "skills")),
                ("cursor", Path.Combine(UserProfileDir, ".cursor"), Path.Combine(UserProfileDir, ".cursor", "skills"))
            };

            foreach (var c in candidates)
            {
                if (Directory.Exists(c.ProbeDir))
                    map[c.Host] = c.SkillsDir;
            }
            return map;
        }
    }
}
