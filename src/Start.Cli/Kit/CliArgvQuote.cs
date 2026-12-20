// AUTO-SYNCED FROM ~/.agents/skills/cli — DO NOT EDIT DIRECTLY (run cli/scripts/sync.ps1)

using System.Collections.Generic;
using System.Text;

namespace Start.Cli.Kit
{
    /// <summary>
    /// Encodes command-line arguments using exact Windows CommandLineToArgvW rules so
    /// whitespace, embedded quotes, trailing backslashes, and shell metacharacters
    /// round-trip verbatim when spawning child processes with UseShellExecute = false.
    /// </summary>
    internal static class CliArgvQuote
    {
        public static string JoinArgs(IEnumerable<string> args)
        {
            if (args == null) return string.Empty;

            var sb = new StringBuilder();
            var first = true;
            foreach (var arg in args)
            {
                if (!first) sb.Append(' ');
                first = false;
                sb.Append(Quote(arg));
            }
            return sb.ToString();
        }

        public static string Quote(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return "\"\"";

            var needsQuotes = false;
            for (var i = 0; i < arg.Length; i++)
            {
                var c = arg[i];
                if (c == ' ' || c == '\t' || c == '\n' || c == '\v' || c == '\r' || c == '"')
                {
                    needsQuotes = true;
                    break;
                }
            }
            if (!needsQuotes) return arg;

            var sb = new StringBuilder(arg.Length + 4);
            sb.Append('"');
            var backslashes = 0;
            for (var i = 0; i < arg.Length; i++)
            {
                var c = arg[i];
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }
            if (backslashes > 0)
                sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }
    }
}
