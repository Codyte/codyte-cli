using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Start.Cli.Kit;

namespace Start.Cli
{
    internal static class Program
    {
        public static async Task<int> Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            var env = HubEnvironment.CreateDefault();
            if (args != null && args.Length > 0 &&
                string.Equals(args[0].Trim(), "mcp", StringComparison.OrdinalIgnoreCase) &&
                !HubCommands.HasFlag(args, "--help") && !HubCommands.HasFlag(args, "-h"))
            {
                Console.InputEncoding = new UTF8Encoding(false);
                return await McpServer.RunStdioAsync(env, Console.In, Console.Out).ConfigureAwait(false);
            }

            var result = await RunAsync(env, args).ConfigureAwait(false);
            if (!result.SuppressOutput)
            {
                var raw = result.RawOutput ?? HubCommands.Serialize(result.Payload);
                var verb = (args != null && args.Length > 0) ? args[0] : "help";
                var bounded = CliOutputGuard.EnforceForCurrentHost(raw, env.ScratchDir, verb, "START_CLI_OUTPUT_LIMIT", env.GetEnv);
                Console.WriteLine(bounded);
            }
            return result.ExitCode;
        }

        internal static async Task<CommandOutput> RunAsync(HubEnvironment env, string[] args)
        {
            if (args == null || args.Length == 0)
                return HubCommands.Help(Array.Empty<string>());

            var verb = args[0].Trim().ToLowerInvariant();
            var rest = args.Skip(1).ToArray();

            if (verb != "help" && verb != "--help" && verb != "-h" &&
                (verb != "proj" || rest.Length == 1) &&
                (HubCommands.HasFlag(rest, "--help") || HubCommands.HasFlag(rest, "-h")))
            {
                return HubCommands.Help(new[] { verb, "--schema" });
            }

            switch (verb)
            {
                case "detect":  return HubCommands.Detect(env);
                case "menu":    return await HubCommands.MenuAsync(env, rest).ConfigureAwait(false);
                case "install": return await HubCommands.InstallAsync(env, rest).ConfigureAwait(false);
                case "trial":   return await HubCommands.TrialAsync(env, rest).ConfigureAwait(false);
                case "license": return await HubCommands.LicenseAsync(env, rest).ConfigureAwait(false);
                case "update":  return await HubCommands.UpdateAsync(env, rest).ConfigureAwait(false);
                case "bench":   return await HubCommands.BenchAsync(env, rest).ConfigureAwait(false);
                case "doctor":  return HubCommands.Doctor(env, rest);
                case "skills":  return await HubCommands.SkillsAsync(env, rest).ConfigureAwait(false);
                case "proj":    return HubCommands.Proj(env, rest);
                case "audit":   return HubCommands.Audit(env, rest);
                case "convert": return HubCommands.Convert(env, rest);
                case "recipe":  return HubCommands.Recipe(rest);
                case "fat":     return HubCommands.Fat(env, rest);
                case "profile": return HubCommands.Profile(env, rest);
                case "trace":   return HubCommands.Trace(env, rest);
                case "feedback": return await HubCommands.FeedbackAsync(env, rest).ConfigureAwait(false);
                case "version":
                case "--version":
                case "-v":      return HubCommands.Version();
                case "help":
                case "--help":
                case "-h":      return HubCommands.Help(rest);
                default:
                    return new CommandOutput
                    {
                        ExitCode = 2,
                        Payload = new
                        {
                            ok = false,
                            verb,
                            error = "Unknown verb: " + verb,
                            next = new[] { "codyte help --json" }
                        }
                    };
            }
        }
    }
}
