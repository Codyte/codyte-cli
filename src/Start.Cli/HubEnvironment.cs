// ====================== BEGIN NAV INDEX ======================
// NAV INDEX — auto-generated symbol map (refresh via the navindex skill: https://github.com/Codyte/navindex)
//   L56      46B  class ProcessResult
//   L58      42B  .ExitCode
//   L59      59B  .StdOut
//   L60      66B  .StdErr
//   L63      48B  class AgentHostTarget
//   L65      41B  .Host
//   L66      44B  .BaseDir
//   L67      46B  .SkillsDir
//   L68      45B  .RulesDir
//   L69      44B  .RuleExt
//   L70      73B  .Format
//   L73      47B  class HubEnvironment
//   L75      75B  .SiteBaseUrl
//   L76      48B  .InstallRoot
//   L77      50B  .HubInstallDir
//   L78      48B  .LocalBinDir
//   L79      52B  .IsDefaultLocalBin
//   L80      63B  .EnsureUserPath
//   L81      54B  .GetUserPath
//   L82      56B  .SetUserPath
//   L83      56B  .BroadcastPathChange
//   L84      51B  .UserProfileDir
//   L85      47B  .ScratchDir
//   L86      57B  .LocalSkillsSourceDir
//   L87      95B  .GetEnv
//   L88      45B  .Http
//   L89      56B  .OpenBrowser
//   L90      86B  .RunProcess
//   L91     105B  .PathExists
//   L92      94B  .RegistryKeyExists
//   L93      57B  .ProgramFilesRoots
//   L95     517B  .DefaultRegistryKeyExists
//   L112    2.9K  .CreateDefault
//   L172    1.6K  .DefaultRunProcess
//   L213    977B  .ResolveProductInstallDir
//   L236    433B  .ResolveLicensePath
//   L245    761B  .ResolveHubInstallDir
//   L265    2.9K  .GetAgentHostTargets
//   L337    432B  .DetectAgentHostTargets
//   L348    423B  .DetectAgentSkillRoots
// ======================= END NAV INDEX =======================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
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

    internal sealed class AgentHostTarget
    {
        public string Host { get; set; }
        public string BaseDir { get; set; }
        public string SkillsDir { get; set; }
        public string RulesDir { get; set; }
        public string RuleExt { get; set; }
        public string Format { get; set; } // "md", "mdc", "none"
    }

    internal sealed class HubEnvironment
    {
        public string SiteBaseUrl { get; set; } = Catalog.DefaultSiteBase;
        public string InstallRoot { get; set; }
        public string HubInstallDir { get; set; }
        public string LocalBinDir { get; set; }
        public bool IsDefaultLocalBin { get; set; }
        public Func<string, bool> EnsureUserPath { get; set; }
        public Func<string> GetUserPath { get; set; }
        public Action<string> SetUserPath { get; set; }
        public Action BroadcastPathChange { get; set; }
        public string UserProfileDir { get; set; }
        public string ScratchDir { get; set; }
        public string LocalSkillsSourceDir { get; set; }
        public Func<string, string> GetEnv { get; set; } = Environment.GetEnvironmentVariable;
        public HttpClient Http { get; set; }
        public Action<string> OpenBrowser { get; set; }
        public Func<string, string[], string, ProcessResult> RunProcess { get; set; }
        public Func<string, bool> PathExists { get; set; } = p => Directory.Exists(p) || File.Exists(p);
        public Func<string, bool> RegistryKeyExists { get; set; } = DefaultRegistryKeyExists;
        public string[] ProgramFilesRoots { get; set; }

        public static bool DefaultRegistryKeyExists(string subKeyPath)
        {
            if (string.IsNullOrWhiteSpace(subKeyPath) || !OperatingSystem.IsWindows())
                return false;
            try
            {
                using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(subKeyPath, writable: false))
                {
                    return key != null;
                }
            }
            catch
            {
                return false;
            }
        }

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

            var appBase = AppContext.BaseDirectory?.TrimEnd('\\', '/');
            var hubDir = (!string.IsNullOrWhiteSpace(appBase) && File.Exists(Path.Combine(appBase, "SKILL.md")))
                ? appBase
                : null;

            return new HubEnvironment
            {
                SiteBaseUrl = string.IsNullOrWhiteSpace(siteOverride)
                    ? Catalog.DefaultSiteBase
                    : siteOverride.Trim().TrimEnd('/'),
                InstallRoot = installRoot,
                HubInstallDir = hubDir,
                LocalBinDir = localBin,
                IsDefaultLocalBin = string.IsNullOrWhiteSpace(binOverride),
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
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true
            };
            psi.Environment["PYTHONUTF8"] = "1";
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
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

            if (!string.IsNullOrWhiteSpace(product.InstallFolder))
            {
                var devInstallFolderDir = Path.Combine(UserProfileDir, ".agents", "skills", product.InstallFolder);
                if (Directory.Exists(devInstallFolderDir)) return devInstallFolderDir;
            }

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

        public string ResolveHubInstallDir()
        {
            var envVal = GetEnv(Catalog.HubProduct.EnvHomeVar);
            if (!string.IsNullOrWhiteSpace(envVal) && Directory.Exists(envVal))
                return envVal;

            var stdDir = Path.Combine(InstallRoot, Catalog.HubProduct.InstallFolder);
            if (Directory.Exists(stdDir))
                return stdDir;

            var devSkillDir = Path.Combine(UserProfileDir, ".agents", "skills", Catalog.HubProduct.InstallFolder);
            if (Directory.Exists(devSkillDir))
                return devSkillDir;

            if (!string.IsNullOrWhiteSpace(HubInstallDir) && Directory.Exists(HubInstallDir))
                return HubInstallDir;

            return stdDir;
        }

        public AgentHostTarget[] GetAgentHostTargets(bool includeAgentsShared = true)
        {
            var codexEnv = GetEnv("CODEX_HOME");
            var codexHome = !string.IsNullOrWhiteSpace(codexEnv)
                ? codexEnv.Trim()
                : Path.Combine(UserProfileDir, ".codex");

            var list = new List<AgentHostTarget>
            {
                new AgentHostTarget
                {
                    Host = "claude",
                    BaseDir = Path.Combine(UserProfileDir, ".claude"),
                    SkillsDir = Path.Combine(UserProfileDir, ".claude", "skills"),
                    RulesDir = Path.Combine(UserProfileDir, ".claude", "rules"),
                    RuleExt = ".md",
                    Format = "md"
                },
                new AgentHostTarget
                {
                    Host = "codex",
                    BaseDir = codexHome,
                    SkillsDir = Path.Combine(codexHome, "skills"),
                    RulesDir = Path.Combine(codexHome, "rules"),
                    RuleExt = ".md",
                    Format = "md"
                },
                new AgentHostTarget
                {
                    Host = "antigravity",
                    BaseDir = Path.Combine(UserProfileDir, ".gemini", "config"),
                    SkillsDir = Path.Combine(UserProfileDir, ".gemini", "config", "skills"),
                    RulesDir = Path.Combine(UserProfileDir, ".gemini", "config", "rules"),
                    RuleExt = ".md",
                    Format = "md"
                },
                new AgentHostTarget
                {
                    Host = "gemini-cli",
                    BaseDir = Path.Combine(UserProfileDir, ".gemini"),
                    SkillsDir = Path.Combine(UserProfileDir, ".gemini", "skills"),
                    RulesDir = string.Empty,
                    RuleExt = string.Empty,
                    Format = "none"
                },
                new AgentHostTarget
                {
                    Host = "cursor",
                    BaseDir = Path.Combine(UserProfileDir, ".cursor"),
                    SkillsDir = Path.Combine(UserProfileDir, ".cursor", "skills"),
                    RulesDir = Path.Combine(UserProfileDir, ".cursor", "rules"),
                    RuleExt = ".mdc",
                    Format = "mdc"
                }
            };

            if (includeAgentsShared)
            {
                list.Add(new AgentHostTarget
                {
                    Host = "agents-shared",
                    BaseDir = Path.Combine(UserProfileDir, ".agents"),
                    SkillsDir = Path.Combine(UserProfileDir, ".agents", "skills"),
                    RulesDir = string.Empty,
                    RuleExt = string.Empty,
                    Format = "none"
                });
            }

            return list.ToArray();
        }

        public AgentHostTarget[] DetectAgentHostTargets(bool includeAgentsShared = true)
        {
            var detected = new List<AgentHostTarget>();
            foreach (var h in GetAgentHostTargets(includeAgentsShared))
            {
                if (!string.IsNullOrWhiteSpace(h.BaseDir) && Directory.Exists(h.BaseDir))
                    detected.Add(h);
            }
            return detected.ToArray();
        }

        public Dictionary<string, string> DetectAgentSkillRoots()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in DetectAgentHostTargets(includeAgentsShared: true))
            {
                if (!string.IsNullOrWhiteSpace(h.SkillsDir))
                    map[h.Host] = h.SkillsDir;
            }
            return map;
        }
    }
}
