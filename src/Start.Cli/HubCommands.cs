using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Start.Cli.Commands;

namespace Start.Cli
{
    internal sealed class CommandOutput
    {
        public int ExitCode { get; set; }
        public object Payload { get; set; }
        public string RawOutput { get; set; }
        public bool SuppressOutput { get; set; }
    }

    internal static class HubCommands
    {
        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };

        internal sealed class HostSyncResult
        {
            public string Host { get; set; }
            public bool Present { get; set; }
            public string Skill { get; set; }
            public string SkillPath { get; set; }
            public string Rule { get; set; }
            public string RulePath { get; set; }
        }

        public static string Serialize(object payload) => JsonSerializer.Serialize(payload, JsonOpts);

        public static CommandOutput Detect(HubEnvironment env) => DetectCommand.Detect(env);
        public static Task<CommandOutput> MenuAsync(HubEnvironment env, string[] args) => MenuCommand.MenuAsync(env, args);
        internal static string FindInstalledCommand(HubEnvironment env, ProductSpec p, string installDir) => DetectCommand.FindInstalledCommand(env, p, installDir);

        public static Task<CommandOutput> InstallAsync(HubEnvironment env, string[] args) => InstallCommand.InstallAsync(env, args);
        internal static string EnsureShim(HubEnvironment env, ProductSpec p, string destDir) => InstallCommand.EnsureShim(env, p, destDir);
        internal static void ExtractZipSafe(string zipPath, string destDir) => InstallCommand.ExtractZipSafe(zipPath, destDir);

        public static Task<CommandOutput> TrialAsync(HubEnvironment env, string[] args, Action<int, string> onListenerReady = null) => TrialCommand.TrialAsync(env, args, onListenerReady);
        public static Task<CommandOutput> LicenseAsync(HubEnvironment env, string[] args) => TrialCommand.LicenseAsync(env, args);

        public static Task<CommandOutput> SkillsAsync(HubEnvironment env, string[] args) => SkillsCommand.SkillsAsync(env, args);
        internal static bool IsUnderTempDir(string path, HubEnvironment env) => SkillsCommand.IsUnderTempDir(path, env);
        internal static bool ShouldBlockTempSync(string productDir, HubEnvironment env) => SkillsCommand.ShouldBlockTempSync(productDir, env);
        internal static string GetAgentRuleMarker(ProductSpec product) => SkillsCommand.GetAgentRuleMarker(product);
        internal static string GetAgentRuleContent(ProductSpec product, string productDir, string hostName, string format) => SkillsCommand.GetAgentRuleContent(product, productDir, hostName, format);
        internal static List<HostSyncResult> SyncProductToAgentHosts(HubEnvironment env, ProductSpec product, string productDir, bool apply, string hostFilter) => SkillsCommand.SyncProductToAgentHosts(env, product, productDir, apply, hostFilter);

        public static CommandOutput Doctor(HubEnvironment env, string[] args) => DoctorCommand.Doctor(env, args);
        public static Task<CommandOutput> FeedbackAsync(HubEnvironment env, string[] args) => DoctorCommand.FeedbackAsync(env, args);
        internal static string RedactFeedbackText(string text, HubEnvironment env, string projectDir, out int redactionsApplied) => DoctorCommand.RedactFeedbackText(text, env, projectDir, out redactionsApplied);

        public static Task<CommandOutput> UpdateAsync(HubEnvironment env, string[] args) => UpdateCommand.UpdateAsync(env, args);
        internal static void WriteInstalledMeta(string dir, string version, string sha256) => UpdateCommand.WriteInstalledMeta(dir, version, sha256);
        internal static (string Version, string Sha256) ReadInstalledMeta(string dir) => UpdateCommand.ReadInstalledMeta(dir);

        public static Task<CommandOutput> BenchAsync(HubEnvironment env, string[] args) => BenchCommand.BenchAsync(env, args);

        public static CommandOutput Proj(HubEnvironment env, string[] args) => ProfileCommand.Proj(env, args);
        public static CommandOutput Audit(HubEnvironment env, string[] args) => AuditCommand.Audit(env, args);
        public static CommandOutput Convert(HubEnvironment env, string[] args) => ConvertCommand.Convert(env, args);
        public static CommandOutput Recipe(string[] args) => RecipeCommand.Recipe(args);
        public static CommandOutput Fat(HubEnvironment env, string[] args) => ProfileCommand.Fat(env, args);
        public static CommandOutput Profile(HubEnvironment env, string[] args) => ProfileCommand.Profile(env, args);

        public static CommandOutput Trace(HubEnvironment env, string[] args) => TraceCommand.Trace(env, args);

        public static CommandOutput Version() => HelpCommand.Version();
        public static CommandOutput Help(string[] args) => HelpCommand.Help(args);

        internal static CommandOutput Error(int code, string verb, string message, string[] next)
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

        internal static bool HasFlag(string[] args, string flag)
        {
            if (args == null) return false;
            return Array.Exists(args, a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
        }

        internal static string GetOption(string[] args, string name)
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

        internal static List<string> GetOptions(string[] args, string name)
        {
            var values = new List<string>();
            if (args == null) return values;
            for (var i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    values.Add(args[i + 1]);
                    i++;
                }
                else if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                {
                    values.Add(args[i].Substring(name.Length + 1));
                }
            }
            return values;
        }

        internal static string FirstPositional(string[] args)
        {
            if (args == null) return null;
            for (var i = 0; i < args.Length; i++)
            {
                var a = args[i];
                if (string.IsNullOrEmpty(a)) continue;
                if (a == "--email" || a == "--timeout" || a == "--file" || a == "--pickup" || a == "--host" || a == "--manifest" || a == "--baseline" || a == "--scenario" || a == "--runs" || a == "--args" || a == "--compare" || a == "--dir" || a == "--db" || a == "--out" || a == "--html" || a == "--xlsx" || a == "--max-findings" || a == "--bench" || a == "--cli" || a == "--format" || a == "--from" || a == "--to" || a == "--gvl" || a == "--folder" || a == "--provider")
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
