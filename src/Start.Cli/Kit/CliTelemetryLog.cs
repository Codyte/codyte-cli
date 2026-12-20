// AUTO-SYNCED FROM ~/.agents/skills/cli — DO NOT EDIT DIRECTLY (run cli/scripts/sync.ps1)

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Start.Cli.Kit
{
    /// <summary>
    /// Normalized telemetry row parsed from either <c>workspace\telemetry\YYYY-MM-DD.jsonl</c>
    /// or legacy <c>workspace\telemetry.tsv</c>.
    /// </summary>
    internal sealed class CliTelemetryRecord
    {
        public string Timestamp { get; set; } = string.Empty;
        public DateTimeOffset ParsedTimestamp { get; set; }
        public string Verb { get; set; } = string.Empty;
        public string Args { get; set; } = string.Empty;
        public int ExitCode { get; set; }
        public long DurationMs { get; set; }
        public string Error { get; set; } = string.Empty;
        public string Known { get; set; } = string.Empty;
        public bool Internal { get; set; }
        public int Major { get; set; }
        public string Session { get; set; } = string.Empty;
        public string SourceFormat { get; set; } = "jsonl";
        public List<CliTelemetryStepError> StepErrors { get; set; } = new List<CliTelemetryStepError>();
    }

    internal sealed class CliTelemetryStepError
    {
        public int Step { get; set; }
        public string Verb { get; set; } = string.Empty;
        public string Error { get; set; } = string.Empty;
        public bool Internal { get; set; }
    }

    /// <summary>
    /// Best-effort (never throws), lock/mutex-safe daily JSONL writer (<c>workspace\telemetry\YYYY-MM-DD.jsonl</c>)
    /// plus unified reader across both <c>telemetry\*.jsonl</c> and legacy <c>telemetry.tsv</c>.
    /// </summary>
    internal static class CliTelemetryLog
    {
        private static readonly object InProcLock = new object();
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly string[] SecretMarkers = { "pass", "secret", "token", "apikey", "api-key", "api_key" };

        public static string ResolveTelemetryDirectory(string workspaceDir)
        {
            var baseDir = string.IsNullOrWhiteSpace(workspaceDir) ? "workspace" : workspaceDir.Trim();
            var full = Path.GetFullPath(baseDir);
            var leaf = Path.GetFileName(full.TrimEnd('\\', '/'));
            if (string.Equals(leaf, "telemetry", StringComparison.OrdinalIgnoreCase))
                return full;
            return Path.Combine(full, "telemetry");
        }

        public static void Append(
            string workspaceDir,
            string verb,
            string args,
            int exitCode,
            long ms,
            string err = null,
            DateTimeOffset? timestamp = null,
            bool isInternal = false,
            string known = null,
            int major = 0,
            string session = null)
        {
            try
            {
                var at = timestamp ?? DateTimeOffset.Now;
                var telemetryDir = ResolveTelemetryDirectory(workspaceDir);
                var safeVerb = (verb ?? string.Empty).Trim();
                var safeArgs = Clip(RedactRawArgsString(args ?? string.Empty), 240);
                var safeErr = Clip(err ?? string.Empty, 240);

                var pairs = new List<KeyValuePair<string, object>>(10)
                {
                    new KeyValuePair<string, object>("t", at.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)),
                    new KeyValuePair<string, object>("verb", safeVerb),
                    new KeyValuePair<string, object>("args", safeArgs),
                    new KeyValuePair<string, object>("exit", exitCode),
                    new KeyValuePair<string, object>("ms", ms),
                    new KeyValuePair<string, object>("err", safeErr)
                };
                if (major > 0) pairs.Add(new KeyValuePair<string, object>("major", major));
                if (!string.IsNullOrEmpty(session)) pairs.Add(new KeyValuePair<string, object>("session", session));
                if (!string.IsNullOrEmpty(known)) pairs.Add(new KeyValuePair<string, object>("known", known));
                if (isInternal) pairs.Add(new KeyValuePair<string, object>("internal", true));

                var line = CliJson.SerializePairs(pairs) + "\n";
                var filePath = Path.Combine(telemetryDir, at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".jsonl");
                WriteLineSafe(telemetryDir, filePath, line);
            }
            catch
            {
                // Telemetry logging is strictly best-effort and must never throw.
            }
        }

        public static void AppendArgv(
            string workspaceDir,
            string[] argv,
            int exitCode,
            long ms,
            string err = null,
            DateTimeOffset? timestamp = null,
            string envDisableVar = null)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(envDisableVar)
                    && string.Equals(Environment.GetEnvironmentVariable(envDisableVar), "0", StringComparison.Ordinal))
                {
                    return;
                }

                var safeArgv = argv ?? new string[0];
                var verb = safeArgv.Length > 0 ? (safeArgv[0] ?? string.Empty) : string.Empty;
                var tail = safeArgv.Length > 1 ? RedactArgvTokens(safeArgv.Skip(1).ToArray()) : string.Empty;
                Append(workspaceDir, verb, tail, exitCode, ms, err, timestamp);
            }
            catch
            {
                // Best-effort: never throws.
            }
        }

        public static string RedactArgvTokens(string[] args)
        {
            if (args == null || args.Length == 0) return string.Empty;
            var copy = (string[])args.Clone();
            for (var i = 0; i < copy.Length; i++)
            {
                var token = copy[i] ?? string.Empty;
                var eq = token.IndexOf('=');
                var opt = eq > 2 ? token.Substring(0, eq) : token;
                if (!opt.StartsWith("--", StringComparison.Ordinal) || opt.EndsWith("-env", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!ContainsSecretMarker(opt)) continue;

                if (eq > 2) copy[i] = opt + "=***";
                else if (i + 1 < copy.Length) copy[i + 1] = "***";
            }
            return Clip(string.Join(" ", copy), 240);
        }

        /// <summary>
        /// Reads telemetry rows from both <c>&lt;workspaceDir&gt;\telemetry\*.jsonl</c> and
        /// legacy <c>&lt;workspaceDir&gt;\telemetry.tsv</c>, optionally filtering rows strictly newer
        /// than <paramref name="sinceUtcOrLocal"/>, ordered chronologically.
        /// </summary>
        public static List<CliTelemetryRecord> ReadRecords(string workspaceDir, DateTimeOffset? sinceUtcOrLocal = null)
        {
            var results = new List<CliTelemetryRecord>();
            if (string.IsNullOrWhiteSpace(workspaceDir)) return results;

            string fullWs;
            try { fullWs = Path.GetFullPath(workspaceDir); }
            catch { return results; }

            if (!Directory.Exists(fullWs)) return results;

            // 1. Legacy telemetry.tsv (either inside workspaceDir, or parent workspace if telemetryDir was passed)
            var tsvPath = Path.Combine(fullWs, "telemetry.tsv");
            if (File.Exists(tsvPath))
                ReadTsvFile(tsvPath, sinceUtcOrLocal, results);

            // 2. Daily JSONL files in telemetry\*.jsonl (or directly in fullWs if fullWs is already the telemetry folder)
            var jsonlDir = Path.Combine(fullWs, "telemetry");
            if (Directory.Exists(jsonlDir))
            {
                ReadJsonlDirectory(jsonlDir, sinceUtcOrLocal, results);
            }
            else if (string.Equals(Path.GetFileName(fullWs.TrimEnd('\\', '/')), "telemetry", StringComparison.OrdinalIgnoreCase))
            {
                ReadJsonlDirectory(fullWs, sinceUtcOrLocal, results);
                var parent = Directory.GetParent(fullWs.TrimEnd('\\', '/'));
                if (parent != null)
                {
                    var parentTsv = Path.Combine(parent.FullName, "telemetry.tsv");
                    if (File.Exists(parentTsv))
                        ReadTsvFile(parentTsv, sinceUtcOrLocal, results);
                }
            }

            return results
                .Select((rec, idx) => new KeyValuePair<int, CliTelemetryRecord>(idx, rec))
                .OrderBy(kv => kv.Value.ParsedTimestamp)
                .ThenBy(kv => kv.Key)
                .Select(kv => kv.Value)
                .ToList();
        }

        private static void ReadJsonlDirectory(string dir, DateTimeOffset? since, List<CliTelemetryRecord> into)
        {
            string[] files;
            try
            {
                files = Directory.GetFiles(dir, "*.jsonl")
                    .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch { return; }

            for (var i = 0; i < files.Length; i++)
            {
                var file = files[i];
                var stem = Path.GetFileNameWithoutExtension(file);
                DateTime stemDate;
                if (since.HasValue && DateTime.TryParseExact(
                        stem,
                        "yyyy-MM-dd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out stemDate))
                {
                    if (stemDate.Date < since.Value.LocalDateTime.Date && stemDate.Date < since.Value.UtcDateTime.Date)
                        continue;
                }

                ReadJsonlFile(file, since, into);
            }
        }

        private static void ReadJsonlFile(string path, DateTimeOffset? since, List<CliTelemetryRecord> into)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs, Encoding.UTF8))
                {
                    string rawLine;
                    while ((rawLine = sr.ReadLine()) != null)
                    {
                        if (string.IsNullOrWhiteSpace(rawLine)) continue;
                        try
                        {
                            var obj = CliJson.ParseObject(rawLine);
                            if (obj == null) continue;

                            var rawTs = CliJson.GetString(obj, "t");
                            if (string.IsNullOrEmpty(rawTs)) rawTs = CliJson.GetString(obj, "ts");
                            if (string.IsNullOrWhiteSpace(rawTs)) continue;

                            DateTimeOffset parsedTs;
                            if (!TryParseTelemetryTimestamp(rawTs, out parsedTs)) continue;
                            if (since.HasValue && parsedTs <= since.Value) continue;

                            var err = CliJson.GetString(obj, "err");
                            if (string.IsNullOrEmpty(err)) err = CliJson.GetString(obj, "error");

                            var rec = new CliTelemetryRecord
                            {
                                Timestamp = rawTs,
                                ParsedTimestamp = parsedTs,
                                Verb = CliJson.GetString(obj, "verb") ?? string.Empty,
                                Args = CliJson.GetString(obj, "args") ?? string.Empty,
                                ExitCode = CliJson.GetInt(obj, "exit", CliJson.GetInt(obj, "exitCode", 0)),
                                DurationMs = CliJson.GetLong(obj, "ms", 0L),
                                Error = err ?? string.Empty,
                                Known = CliJson.GetString(obj, "known") ?? string.Empty,
                                Internal = CliJson.GetBool(obj, "internal", false),
                                Major = CliJson.GetInt(obj, "major", 0),
                                Session = CliJson.GetString(obj, "session") ?? string.Empty,
                                SourceFormat = "jsonl"
                            };

                            object rawSteps;
                            if (obj.TryGetValue("stepErrors", out rawSteps) && rawSteps is IList)
                            {
                                var list = (IList)rawSteps;
                                for (var s = 0; s < list.Count; s++)
                                {
                                    var se = list[s] as IDictionary<string, object>;
                                    if (se == null) continue;
                                    var seErr = CliJson.GetString(se, "err");
                                    if (string.IsNullOrEmpty(seErr)) seErr = CliJson.GetString(se, "error");
                                    rec.StepErrors.Add(new CliTelemetryStepError
                                    {
                                        Step = CliJson.GetInt(se, "step", 0),
                                        Verb = CliJson.GetString(se, "verb") ?? string.Empty,
                                        Error = seErr ?? string.Empty,
                                        Internal = CliJson.GetBool(se, "internal", false)
                                    });
                                }
                            }

                            into.Add(rec);
                        }
                        catch
                        {
                            // Ignore malformed JSONL line.
                        }
                    }
                }
            }
            catch
            {
                // Best-effort read.
            }
        }

        private static void ReadTsvFile(string path, DateTimeOffset? since, List<CliTelemetryRecord> into)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs, Encoding.UTF8))
                {
                    string line;
                    while ((line = sr.ReadLine()) != null)
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var fields = line.Split(new[] { '\t' }, 6);
                        if (fields.Length < 4) continue;

                        DateTimeOffset parsedTs;
                        if (!TryParseTelemetryTimestamp(fields[0], out parsedTs)) continue;
                        if (since.HasValue && parsedTs <= since.Value) continue;

                        var verb = (fields[1] ?? string.Empty).Trim();
                        var codeRaw = (fields[2] ?? string.Empty).Trim();
                        if (string.Equals(codeRaw, "start", StringComparison.OrdinalIgnoreCase))
                            continue;

                        int exitCode;
                        if (!int.TryParse(codeRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out exitCode))
                            continue;

                        long ms = 0;
                        long.TryParse((fields[3] ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out ms);

                        var rawArgs = fields.Length > 4 ? (fields[4] ?? string.Empty).Trim() : string.Empty;
                        rawArgs = StripLeadingDuplicateVerb(verb, rawArgs);

                        var explicitErr = fields.Length > 5 ? (fields[5] ?? string.Empty).Trim() : string.Empty;
                        if (exitCode != 0 && string.IsNullOrEmpty(explicitErr))
                            explicitErr = verb + ": exit " + exitCode.ToString(CultureInfo.InvariantCulture) + " (telemetry.tsv)";

                        into.Add(new CliTelemetryRecord
                        {
                            Timestamp = fields[0].Trim(),
                            ParsedTimestamp = parsedTs,
                            Verb = verb,
                            Args = rawArgs,
                            ExitCode = exitCode,
                            DurationMs = ms,
                            Error = explicitErr,
                            SourceFormat = "tsv"
                        });
                    }
                }
            }
            catch
            {
                // Best-effort read.
            }
        }

        internal static bool TryParseTelemetryTimestamp(string raw, out DateTimeOffset result)
        {
            result = default(DateTimeOffset);
            if (string.IsNullOrWhiteSpace(raw)) return false;
            return DateTimeOffset.TryParse(
                raw.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal | DateTimeStyles.AllowWhiteSpaces,
                out result);
        }

        private static string StripLeadingDuplicateVerb(string verb, string rawArgs)
        {
            if (string.IsNullOrEmpty(verb) || string.IsNullOrEmpty(rawArgs))
                return rawArgs ?? string.Empty;
            if (string.Equals(rawArgs, verb, StringComparison.OrdinalIgnoreCase))
                return string.Empty;
            if (rawArgs.Length > verb.Length
                && rawArgs.StartsWith(verb, StringComparison.OrdinalIgnoreCase)
                && char.IsWhiteSpace(rawArgs[verb.Length]))
            {
                return rawArgs.Substring(verb.Length).TrimStart();
            }
            return rawArgs;
        }

        private static void WriteLineSafe(string telemetryDir, string filePath, string line)
        {
            var bytes = Utf8NoBom.GetBytes(line);
            lock (InProcLock)
            {
                Mutex mutex = null;
                var acquired = false;
                try
                {
                    mutex = new Mutex(false, BuildMutexName(telemetryDir));
                    try
                    {
                        acquired = mutex.WaitOne(2000);
                    }
                    catch (AbandonedMutexException)
                    {
                        acquired = true;
                    }

                    Directory.CreateDirectory(telemetryDir);
                    using (var fs = new FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                    {
                        fs.Write(bytes, 0, bytes.Length);
                        fs.Flush();
                    }
                }
                finally
                {
                    if (mutex != null)
                    {
                        if (acquired)
                        {
                            try { mutex.ReleaseMutex(); } catch { }
                        }
                        mutex.Dispose();
                    }
                }
            }
        }

        private static string BuildMutexName(string telemetryDir)
        {
            using (var sha = SHA256.Create())
            {
                var norm = (telemetryDir ?? string.Empty).Replace('/', '\\').TrimEnd('\\').ToLowerInvariant();
                var hash = sha.ComputeHash(Utf8NoBom.GetBytes(norm));
                var sb = new StringBuilder("Local\\StartCliKit.Telemetry.", 48);
                for (var i = 0; i < 8; i++)
                    sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        private static string RedactRawArgsString(string rawArgs)
        {
            if (string.IsNullOrEmpty(rawArgs)) return string.Empty;
            var tokens = rawArgs.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return RedactArgvTokens(tokens);
        }

        private static bool ContainsSecretMarker(string option)
        {
            for (var i = 0; i < SecretMarkers.Length; i++)
            {
                if (option.IndexOf(SecretMarkers[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static string Clip(string value, int maxLen)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            if (value.Length <= maxLen) return value;
            var len = maxLen;
            if (len > 0 && char.IsHighSurrogate(value[len - 1]))
                len--;
            return value.Substring(0, len);
        }
    }

    /// <summary>
    /// Pure-BCL RFC 8259 JSON mini-serializer and parser shared across CliKit modules
    /// so <c>net48</c> and <c>net8.0</c> builds need zero external JSON packages.
    /// </summary>
    internal static class CliJson
    {
        public static string SerializePairs(IList<KeyValuePair<string, object>> pairs)
        {
            var sb = new StringBuilder(128);
            sb.Append('{');
            if (pairs != null)
            {
                for (var i = 0; i < pairs.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    AppendString(sb, pairs[i].Key);
                    sb.Append(':');
                    AppendValue(sb, pairs[i].Value);
                }
            }
            sb.Append('}');
            return sb.ToString();
        }

        public static string SerializeObject(object value)
        {
            var sb = new StringBuilder(128);
            AppendValue(sb, value);
            return sb.ToString();
        }

        public static void AppendValue(StringBuilder sb, object value)
        {
            if (value == null)
            {
                sb.Append("null");
                return;
            }
            var s = value as string;
            if (s != null)
            {
                AppendString(sb, s);
                return;
            }
            if (value is bool)
            {
                sb.Append(((bool)value) ? "true" : "false");
                return;
            }
            if (value is int)
            {
                sb.Append(((int)value).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (value is long)
            {
                sb.Append(((long)value).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (value is double)
            {
                sb.Append(((double)value).ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            var dict = value as IDictionary<string, object>;
            if (dict != null)
            {
                sb.Append('{');
                var first = true;
                foreach (var kv in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    AppendString(sb, kv.Key);
                    sb.Append(':');
                    AppendValue(sb, kv.Value);
                }
                sb.Append('}');
                return;
            }
            var list = value as IEnumerable;
            if (list != null)
            {
                sb.Append('[');
                var first = true;
                foreach (var item in list)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    AppendValue(sb, item);
                }
                sb.Append(']');
                return;
            }

            AppendString(sb, Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        public static void AppendString(StringBuilder sb, string value)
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

        public static Dictionary<string, object> ParseObject(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new FormatException("Empty JSON input.");
            var index = 0;
            var root = ParseValue(json, ref index);
            SkipWhitespace(json, ref index);
            if (index != json.Length)
                throw new FormatException("Unexpected trailing characters in JSON.");
            var obj = root as Dictionary<string, object>;
            if (obj == null)
                throw new FormatException("Root JSON value is not an object.");
            return obj;
        }

        public static string GetString(IDictionary<string, object> obj, string key)
        {
            object val;
            if (obj == null || !obj.TryGetValue(key, out val) || val == null)
                return null;
            return val as string ?? Convert.ToString(val, CultureInfo.InvariantCulture);
        }

        public static int GetInt(IDictionary<string, object> obj, string key, int fallback)
        {
            object val;
            if (obj == null || !obj.TryGetValue(key, out val) || val == null)
                return fallback;
            if (val is long) return (int)(long)val;
            if (val is int) return (int)val;
            int parsed;
            return int.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)
                ? parsed
                : fallback;
        }

        public static long GetLong(IDictionary<string, object> obj, string key, long fallback)
        {
            object val;
            if (obj == null || !obj.TryGetValue(key, out val) || val == null)
                return fallback;
            if (val is long) return (long)val;
            if (val is int) return (int)val;
            long parsed;
            return long.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)
                ? parsed
                : fallback;
        }

        public static bool GetBool(IDictionary<string, object> obj, string key, bool fallback)
        {
            object val;
            if (obj == null || !obj.TryGetValue(key, out val) || val == null)
                return fallback;
            if (val is bool) return (bool)val;
            bool parsed;
            return bool.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), out parsed) ? parsed : fallback;
        }

        private static object ParseValue(string s, ref int i)
        {
            SkipWhitespace(s, ref i);
            if (i >= s.Length) throw new FormatException("Unexpected end of JSON.");
            var c = s[i];
            if (c == '{') return ParseDict(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == '"') return ParseString(s, ref i);
            if (c == 't') { ExpectLiteral(s, ref i, "true"); return true; }
            if (c == 'f') { ExpectLiteral(s, ref i, "false"); return false; }
            if (c == 'n') { ExpectLiteral(s, ref i, "null"); return null; }
            if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber(s, ref i);
            throw new FormatException("Unexpected character '" + c + "' in JSON.");
        }

        private static Dictionary<string, object> ParseDict(string s, ref int i)
        {
            var dict = new Dictionary<string, object>(StringComparer.Ordinal);
            i++; // '{'
            SkipWhitespace(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return dict; }

            while (true)
            {
                SkipWhitespace(s, ref i);
                if (i >= s.Length || s[i] != '"')
                    throw new FormatException("Expected string property name in JSON object.");
                var key = ParseString(s, ref i);
                SkipWhitespace(s, ref i);
                if (i >= s.Length || s[i] != ':')
                    throw new FormatException("Expected ':' after property name in JSON object.");
                i++;
                var val = ParseValue(s, ref i);
                dict[key] = val;
                SkipWhitespace(s, ref i);
                if (i >= s.Length) throw new FormatException("Unterminated JSON object.");
                if (s[i] == '}') { i++; return dict; }
                if (s[i] != ',') throw new FormatException("Expected ',' or '}' in JSON object.");
                i++;
            }
        }

        private static List<object> ParseArray(string s, ref int i)
        {
            var list = new List<object>();
            i++; // '['
            SkipWhitespace(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return list; }

            while (true)
            {
                list.Add(ParseValue(s, ref i));
                SkipWhitespace(s, ref i);
                if (i >= s.Length) throw new FormatException("Unterminated JSON array.");
                if (s[i] == ']') { i++; return list; }
                if (s[i] != ',') throw new FormatException("Expected ',' or ']' in JSON array.");
                i++;
            }
        }

        private static string ParseString(string s, ref int i)
        {
            i++; // opening '"'
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                var c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\')
                {
                    if (c < 0x20) throw new FormatException("Unescaped control character in JSON string.");
                    sb.Append(c);
                    continue;
                }
                if (i >= s.Length) throw new FormatException("Unterminated escape in JSON string.");
                var esc = s[i++];
                switch (esc)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new FormatException("Short \\uXXXX escape in JSON string.");
                        int codeUnit;
                        if (!int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out codeUnit))
                            throw new FormatException("Invalid \\uXXXX hex in JSON string.");
                        i += 4;
                        sb.Append((char)codeUnit);
                        break;
                    default:
                        throw new FormatException("Invalid escape '\\" + esc + "' in JSON string.");
                }
            }
            throw new FormatException("Unterminated JSON string.");
        }

        private static object ParseNumber(string s, ref int i)
        {
            var start = i;
            if (s[i] == '-') i++;
            if (i >= s.Length || s[i] < '0' || s[i] > '9')
                throw new FormatException("Invalid number in JSON.");
            while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;

            var isFloat = false;
            if (i < s.Length && s[i] == '.')
            {
                isFloat = true;
                i++;
                if (i >= s.Length || s[i] < '0' || s[i] > '9')
                    throw new FormatException("Invalid fraction in JSON number.");
                while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
            }
            if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
            {
                isFloat = true;
                i++;
                if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
                if (i >= s.Length || s[i] < '0' || s[i] > '9')
                    throw new FormatException("Invalid exponent in JSON number.");
                while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
            }

            var token = s.Substring(start, i - start);
            if (!isFloat)
            {
                long l;
                if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out l))
                    return l;
            }
            double d;
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                return d;
            throw new FormatException("Numeric overflow in JSON.");
        }

        private static void ExpectLiteral(string s, ref int i, string literal)
        {
            if (i + literal.Length > s.Length || string.CompareOrdinal(s, i, literal, 0, literal.Length) != 0)
                throw new FormatException("Invalid JSON literal.");
            i += literal.Length;
        }

        private static void SkipWhitespace(string s, ref int i)
        {
            while (i < s.Length)
            {
                var c = s[i];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') i++;
                else break;
            }
        }
    }
}
