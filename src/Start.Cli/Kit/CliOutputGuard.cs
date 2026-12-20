// AUTO-SYNCED FROM ~/.agents/skills/cli — DO NOT EDIT DIRECTLY (run cli/scripts/sync.ps1)

using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace Start.Cli.Kit
{
    /// <summary>
    /// Host-aware inline stdout byte guard (<c>/onecall</c> compatible across Antigravity, Claude Code, Codex, Cursor, and human shells):
    /// <list type="bullet">
    ///   <item><description>Antigravity (<c>ANTIGRAVITY_*</c>): <c>9,500</c> UTF-8 bytes (hard ceiling is 10,240 B).</description></item>
    ///   <item><description>Claude Code (<c>CLAUDECODE</c>) &amp; Codex / Cursor / Windsurf / OpenCode / Aider: <c>25,000</c> UTF-8 bytes (Claude hard ceiling is 30,000 B).</description></item>
    ///   <item><description>Human terminal / unconstrained scripts: <c>100,000</c> UTF-8 bytes.</description></item>
    ///   <item><description>Explicit overrides: <c>&lt;PRODUCT&gt;_OUTPUT_LIMIT</c>, <c>START_CLI_OUTPUT_LIMIT</c>, or <c>OC_BUDGET</c>.</description></item>
    /// </list>
    /// Payloads within budget pass through untouched; larger payloads are spilled in full (UTF-8, no BOM)
    /// to <c>&lt;scratchDir&gt;\&lt;verb&gt;-&lt;yyyyMMdd-HHmmss-fff&gt;.txt</c> and replaced with a compact (&lt; 1.5 KB) JSON envelope.
    /// </summary>
    internal static class CliOutputGuard
    {
        public const int AntigravityMaxBytes = 9500;
        public const int ClaudeAgentMaxBytes = 25000;
        public const int HumanDefaultMaxBytes = 100000;
        public const int DefaultMaxBytes = AntigravityMaxBytes;
        public const int MaxEnvelopeTargetBytes = 1400;

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private static readonly string[] AntigravityVars = new[]
        {
            "ANTIGRAVITY_AGENT",
            "ANTIGRAVITY_CONVERSATION_ID",
            "ANTIGRAVITY_SESSION_ID",
            "ANTIGRAVITY_APP_DATA_DIR"
        };

        private static readonly string[] ClaudeVars = new[]
        {
            "CLAUDECODE",
            "CLAUDE_CODE_ENTRYPOINT"
        };

        private static readonly string[] OtherAgentVars = new[]
        {
            "CODEX_CI",
            "CODEX_SANDBOX",
            "CODEX_THREAD_ID",
            "CURSOR_AGENT",
            "WINDSURF_AGENT",
            "OPENCODE",
            "AIDER"
        };

        public static string DetectHostKind(Func<string, string> envGetter = null)
        {
            var get = envGetter ?? Environment.GetEnvironmentVariable;
            for (var i = 0; i < AntigravityVars.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(get(AntigravityVars[i])))
                    return "antigravity";
            }
            for (var i = 0; i < ClaudeVars.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(get(ClaudeVars[i])))
                    return "claude";
            }
            for (var i = 0; i < OtherAgentVars.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(get(OtherAgentVars[i])))
                    return "agent";
            }
            return "human";
        }

        public static int ResolveHostMaxBytes(string productLimitEnvVar = null, Func<string, string> envGetter = null)
        {
            var get = envGetter ?? Environment.GetEnvironmentVariable;
            int parsed;

            if (!string.IsNullOrWhiteSpace(productLimitEnvVar))
            {
                var prodRaw = get(productLimitEnvVar);
                if (!string.IsNullOrWhiteSpace(prodRaw) && int.TryParse(prodRaw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) && parsed > 0)
                    return parsed;
            }

            var globalRaw = get("START_CLI_OUTPUT_LIMIT");
            if (!string.IsNullOrWhiteSpace(globalRaw) && int.TryParse(globalRaw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) && parsed > 0)
                return parsed;

            var ocRaw = get("OC_BUDGET");
            if (!string.IsNullOrWhiteSpace(ocRaw) && int.TryParse(ocRaw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) && parsed > 0)
                return parsed;

            var host = DetectHostKind(get);
            if (host == "antigravity") return AntigravityMaxBytes;
            if (host == "claude" || host == "agent") return ClaudeAgentMaxBytes;
            return HumanDefaultMaxBytes;
        }

        public static string EnforceForCurrentHost(
            string jsonOrText,
            string scratchDir,
            string verbName,
            string productLimitEnvVar = null,
            Func<string, string> envGetter = null)
        {
            var budget = ResolveHostMaxBytes(productLimitEnvVar, envGetter);
            return Enforce(jsonOrText, scratchDir, verbName, budget);
        }

        public static string Enforce(string jsonOrText, string scratchDir, string verbName, int maxUtf8Bytes = DefaultMaxBytes)
        {
            var content = jsonOrText ?? string.Empty;
            if (maxUtf8Bytes <= 0) maxUtf8Bytes = DefaultMaxBytes;

            var totalBytes = Utf8NoBom.GetByteCount(content);
            if (totalBytes <= maxUtf8Bytes)
                return content;

            var safeVerb = SanitizeVerb(verbName);
            var effectiveDir = string.IsNullOrWhiteSpace(scratchDir)
                ? Path.GetFullPath(Path.Combine("workspace", "scratch"))
                : Path.GetFullPath(scratchDir);
            Directory.CreateDirectory(effectiveDir);

            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            var fullPath = AllocateSpillPath(effectiveDir, safeVerb, stamp);
            File.WriteAllText(fullPath, content, Utf8NoBom);

            var targetCap = Math.Min(MaxEnvelopeTargetBytes, maxUtf8Bytes);
            var maxPreviewChars = Math.Min(content.Length, 480);
            var preview = SliceSafeScalarPrefix(content, maxPreviewChars);
            var envelope = BuildEnvelope(safeVerb, totalBytes, maxUtf8Bytes, fullPath, preview);

            while (preview.Length > 0 && Utf8NoBom.GetByteCount(envelope) > targetCap)
            {
                var nextLen = preview.Length > 16 ? (preview.Length * 2) / 3 : preview.Length - 1;
                preview = SliceSafeScalarPrefix(content, nextLen);
                envelope = BuildEnvelope(safeVerb, totalBytes, maxUtf8Bytes, fullPath, preview);
            }

            return envelope;
        }

        private static string AllocateSpillPath(string dir, string safeVerb, string stamp)
        {
            var baseName = safeVerb + "-" + stamp;
            var candidate = Path.Combine(dir, baseName + ".txt");
            if (!File.Exists(candidate)) return candidate;

            for (var seq = 2; seq < 10000; seq++)
            {
                candidate = Path.Combine(dir, baseName + "-" + seq.ToString(CultureInfo.InvariantCulture) + ".txt");
                if (!File.Exists(candidate)) return candidate;
            }
            return Path.Combine(dir, baseName + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".txt");
        }

        private static string SanitizeVerb(string verbName)
        {
            if (string.IsNullOrWhiteSpace(verbName)) return "output";
            var trimmed = verbName.Trim();
            var sb = new StringBuilder(trimmed.Length);
            for (var i = 0; i < trimmed.Length; i++)
            {
                var c = trimmed[i];
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.')
                    sb.Append(c);
                else
                    sb.Append('-');
            }
            return sb.Length == 0 ? "output" : sb.ToString();
        }

        private static string SliceSafeScalarPrefix(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text) || maxChars <= 0) return string.Empty;
            var len = Math.Min(text.Length, maxChars);
            if (len > 0 && char.IsHighSurrogate(text[len - 1]))
                len--;
            return len <= 0 ? string.Empty : text.Substring(0, len);
        }

        private static string BuildEnvelope(string verb, int totalBytes, int maxBytes, string fullPath, string preview)
        {
            var sb = new StringBuilder(256 + preview.Length);
            sb.Append("{\"ok\":true,\"truncated\":true,\"verb\":");
            AppendJsonString(sb, verb);
            sb.Append(",\"totalBytes\":").Append(totalBytes.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"maxBytes\":").Append(maxBytes.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"fullOutputPath\":");
            AppendJsonString(sb, fullPath);
            sb.Append(",\"preview\":");
            AppendJsonString(sb, preview);
            sb.Append('}');
            return sb.ToString();
        }

        private static void AppendJsonString(StringBuilder sb, string value)
        {
            var s = value ?? string.Empty;
            sb.Append('"');
            for (var i = 0; i < s.Length; i++)
            {
                var ch = s[i];
                switch (ch)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20)
                            sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(ch);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
