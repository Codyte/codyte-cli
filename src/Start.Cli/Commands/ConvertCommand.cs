using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Start.Cli.Commands
{
    /// <summary>
    /// Converts an io-manifest/v1 JSON document into vendor-ready scaffolding for
    /// TwinCAT 3 (.TcGVL), Ignition 8.1/8.3 (tags.json), CODESYS PLCopen TC6 (.xml),
    /// Siemens TIA Portal PLC Tag Table (.csv), or Elipse E3 (.csv).
    /// Safe --dry-run by default; requires --apply to write files.
    /// </summary>
    internal static class ConvertCommand
    {
        public const int InlineMaxUtf8Bytes = 9000;
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly XNamespace Tc6Ns = "http://www.plcopen.org/xml/tc6_0200";
        private static readonly XNamespace XhtmlNs = "http://www.w3.org/1999/xhtml";
        private static readonly Regex NonIdentChars = new Regex(@"[^A-Za-z0-9_]+", RegexOptions.Compiled);
        private static readonly Regex MultiUnderscore = new Regex(@"_+", RegexOptions.Compiled);

        private static readonly string[] SupportedTargets = new[] { "twincat", "ignition", "codesys", "tia", "elipse" };

        private static readonly HashSet<string> IecReserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "IF", "THEN", "ELSE", "ELSIF", "END_IF", "CASE", "OF", "END_CASE",
            "FOR", "TO", "BY", "DO", "END_FOR", "WHILE", "END_WHILE", "REPEAT", "UNTIL", "END_REPEAT",
            "VAR", "VAR_INPUT", "VAR_OUTPUT", "VAR_IN_OUT", "VAR_GLOBAL", "VAR_TEMP", "END_VAR",
            "AT", "AND", "OR", "XOR", "NOT", "MOD", "TRUE", "FALSE", "RETURN", "EXIT",
            "BOOL", "BYTE", "WORD", "DWORD", "SINT", "INT", "DINT", "LINT", "USINT", "UINT", "UDINT", "ULINT", "REAL", "LREAL", "STRING", "WSTRING", "TIME"
        };

        private sealed class PreparedSignal
        {
            public string OriginalTag { get; set; }
            public string Ident { get; set; }
            public string CanonicalType { get; set; }
            public string Direction { get; set; }
            public string Address { get; set; }
            public string Description { get; set; }
        }

        private sealed class GeneratedArtifact
        {
            public string FileName { get; set; }
            public string FullPath { get; set; }
            public string Format { get; set; }
            public string Content { get; set; }
            public int Bytes { get; set; }
            public int SignalCount { get; set; }
        }

        public static CommandOutput Convert(HubEnvironment env, string[] args)
        {
            var safeArgs = args ?? Array.Empty<string>();
            var fromOpt = HubCommands.GetOption(safeArgs, "--from") ?? HubCommands.GetOption(safeArgs, "--manifest");
            var toOpt = HubCommands.GetOption(safeArgs, "--to");
            var outOpt = HubCommands.GetOption(safeArgs, "--out");
            var gvlOpt = HubCommands.GetOption(safeArgs, "--gvl");
            var folderOpt = HubCommands.GetOption(safeArgs, "--folder");
            var providerOpt = HubCommands.GetOption(safeArgs, "--provider");
            var apply = HubCommands.HasFlag(safeArgs, "--apply");

            if (string.IsNullOrWhiteSpace(fromOpt))
            {
                return HubCommands.Error(2, "convert", "Missing required --from <io-manifest.json> option.",
                    new[] { "codyte convert --from io-manifest.json --to twincat --out ./out" });
            }

            if (string.IsNullOrWhiteSpace(toOpt))
            {
                return HubCommands.Error(2, "convert", "Missing required --to <" + string.Join("|", SupportedTargets) + "> option.",
                    new[] { "codyte convert --from " + fromOpt + " --to twincat --out ./out" });
            }

            var target = toOpt.Trim().ToLowerInvariant();
            if (!SupportedTargets.Contains(target))
            {
                return HubCommands.Error(2, "convert", "Unsupported --to target '" + toOpt + "'. Supported targets: " + string.Join(", ", SupportedTargets) + ".",
                    new[] { "codyte convert --from " + fromOpt + " --to twincat --out ./out" });
            }

            if (string.IsNullOrWhiteSpace(outOpt))
            {
                return HubCommands.Error(2, "convert", "Missing required --out <dir> option.",
                    new[] { "codyte convert --from " + fromOpt + " --to " + target + " --out ./out" });
            }

            if (!AuditEngine.TryLoadManifest(fromOpt, out var manifest, out var loadErr))
            {
                return HubCommands.Error(1, "convert", loadErr,
                    new[] { "Verify --from points to a valid io-manifest/v1 JSON file." });
            }

            var outDir = Path.GetFullPath(outOpt);
            var warnings = new List<string>();
            var prepared = PrepareSignals(manifest.Signals, warnings);

            var gvlName = SanitizeIdentifier(string.IsNullOrWhiteSpace(gvlOpt) ? "GVL_IO" : gvlOpt, "GVL_IO");
            var folderName = string.IsNullOrWhiteSpace(folderOpt)
                ? SanitizeIdentifier(string.IsNullOrWhiteSpace(manifest.Project) ? "PlantIO" : manifest.Project, "PlantIO")
                : folderOpt.Trim();
            var providerName = string.IsNullOrWhiteSpace(providerOpt) ? "default" : providerOpt.Trim();

            var artifact = GenerateTargetArtifact(target, manifest, prepared, outDir, gvlName, folderName, providerName);

            if (apply)
            {
                try
                {
                    Directory.CreateDirectory(outDir);
                    File.WriteAllText(artifact.FullPath, artifact.Content, Utf8NoBom);
                }
                catch (Exception ex)
                {
                    return HubCommands.Error(1, "convert", "Failed to write converted file '" + artifact.FullPath + "': " + ex.Message,
                        new[] { "Check write permissions for --out directory and retry." });
                }
            }

            var typeSummary = prepared
                .GroupBy(s => MapTypeForTarget(target, s.CanonicalType), StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count());

            var nextHints = apply
                ? BuildPostApplyHints(target, artifact.FullPath)
                : new[] { "Re-run with --apply to write " + artifact.FileName + " into " + outDir + "." };

            var payload = BuildBoundedPayload(manifest, target, outDir, apply, artifact, prepared.Count, typeSummary, warnings, nextHints);

            return new CommandOutput
            {
                ExitCode = 0,
                Payload = payload
            };
        }

        private static List<PreparedSignal> PrepareSignals(List<AuditSignal> rawSignals, List<string> warnings)
        {
            var result = new List<PreparedSignal>();
            var usedIdents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var sig in rawSignals ?? new List<AuditSignal>())
            {
                var baseName = !string.IsNullOrEmpty(sig.StrippedTag) ? sig.StrippedTag : sig.Tag;
                var ident = SanitizeIdentifier(baseName, "SIG");
                if (!string.Equals(ident, baseName, StringComparison.OrdinalIgnoreCase))
                    warnings.Add("Sanitized tag '" + sig.Tag + "' -> '" + ident + "'.");

                var unique = ident;
                var suffix = 2;
                while (!usedIdents.Add(unique))
                {
                    unique = ident + "_" + suffix.ToString(CultureInfo.InvariantCulture);
                    suffix++;
                }
                if (!string.Equals(unique, ident, StringComparison.Ordinal))
                    warnings.Add("Resolved colliding identifier '" + sig.Tag + "' -> '" + unique + "'.");

                var dir = string.IsNullOrEmpty(sig.NormalizedDirection)
                    ? InferDirectionFromAddress(sig.NormalizedAddress)
                    : sig.NormalizedDirection;

                var canonicalType = sig.NormalizedDataType;
                if (string.IsNullOrEmpty(canonicalType))
                {
                    canonicalType = (dir == "AI" || dir == "AO") ? "REAL" : "BOOL";
                    warnings.Add("Inferred dataType '" + canonicalType + "' for '" + unique + "' (missing in source manifest).");
                }

                result.Add(new PreparedSignal
                {
                    OriginalTag = sig.Tag,
                    Ident = unique,
                    CanonicalType = canonicalType,
                    Direction = dir,
                    Address = FormatIecAddress(sig.Address, sig.NormalizedAddress),
                    Description = sig.Description ?? string.Empty
                });
            }

            return result;
        }

        private static GeneratedArtifact GenerateTargetArtifact(
            string target,
            LoadedManifest manifest,
            List<PreparedSignal> signals,
            string outDir,
            string gvlName,
            string folderName,
            string providerName)
        {
            string fileName;
            string format;
            string content;

            switch (target)
            {
                case "twincat":
                    fileName = gvlName + ".TcGVL";
                    format = "twincat-tcgvl-xml";
                    content = GenerateTwinCatGvl(gvlName, manifest.Project, signals);
                    break;
                case "ignition":
                    fileName = "tags.json";
                    format = "ignition-tags-json";
                    content = GenerateIgnitionTagsJson(providerName, folderName, manifest.Project, signals);
                    break;
                case "codesys":
                    fileName = gvlName + ".xml";
                    format = "plcopen-tc6-xml";
                    content = GenerateCodesysPlcOpenXml(gvlName, manifest.Project, signals);
                    break;
                case "tia":
                    fileName = "PLC_Tags.csv";
                    format = "tia-tag-table-csv";
                    content = GenerateTiaCsv(signals);
                    break;
                case "elipse":
                    fileName = "Elipse_Tags.csv";
                    format = "elipse-e3-csv";
                    content = GenerateElipseCsv(signals);
                    break;
                default:
                    throw new InvalidOperationException("Unsupported target: " + target);
            }

            return new GeneratedArtifact
            {
                FileName = fileName,
                FullPath = Path.Combine(outDir, fileName),
                Format = format,
                Content = content,
                Bytes = Utf8NoBom.GetByteCount(content),
                SignalCount = signals.Count
            };
        }

        // ------------------------------------------------------------------
        // Target 1: TwinCAT 3 (.TcGVL XML)
        // ------------------------------------------------------------------
        private static string GenerateTwinCatGvl(string gvlName, string projectName, List<PreparedSignal> signals)
        {
            var gvlId = "{" + DeterministicGuid(projectName + "|" + gvlName).ToString("D").ToUpperInvariant() + "}";
            var sb = new StringBuilder();
            sb.AppendLine("{attribute 'qualified_only'}");
            sb.AppendLine("VAR_GLOBAL");

            foreach (var sig in signals)
            {
                var tcType = MapTypeForTarget("twincat", sig.CanonicalType);
                var atClause = ResolveTwinCatAtClause(sig.Direction, sig.Address);
                sb.Append("    ").Append(sig.Ident);
                if (!string.IsNullOrEmpty(atClause))
                    sb.Append(" AT ").Append(atClause);
                sb.Append(" : ").Append(tcType).Append(';');

                var commentParts = new List<string>(2);
                if (!string.IsNullOrEmpty(sig.Address) && !string.Equals(atClause, sig.Address, StringComparison.OrdinalIgnoreCase))
                    commentParts.Add("[src: " + sig.Address + "]");
                if (!string.IsNullOrEmpty(sig.Description))
                    commentParts.Add(SanitizeSingleLineComment(sig.Description));
                if (commentParts.Count > 0)
                    sb.Append(" // ").Append(string.Join(" ", commentParts));
                sb.AppendLine();
            }

            sb.Append("END_VAR");

            var doc = new XDocument(
                new XDeclaration("1.0", "utf-8", null),
                new XElement("TcPlcObject",
                    new XAttribute("Version", "1.1.0.1"),
                    new XAttribute("ProductVersion", "3.1.4024.55"),
                    new XElement("GVL",
                        new XAttribute("Name", gvlName),
                        new XAttribute("Id", gvlId),
                        new XElement("Declaration", new XCData(sb.ToString())))));

            return FormatXml(doc);
        }

        private static string ResolveTwinCatAtClause(string direction, string address)
        {
            if (direction == "DI" || direction == "AI" || direction == "IN") return "%I*";
            if (direction == "DO" || direction == "AO" || direction == "OUT") return "%Q*";
            if (!string.IsNullOrEmpty(address))
            {
                var upper = address.ToUpperInvariant();
                if (upper.StartsWith("%I", StringComparison.Ordinal) || upper.StartsWith("I", StringComparison.Ordinal)) return "%I*";
                if (upper.StartsWith("%Q", StringComparison.Ordinal) || upper.StartsWith("Q", StringComparison.Ordinal)) return "%Q*";
            }
            return string.Empty;
        }

        // ------------------------------------------------------------------
        // Target 2: Ignition 8.1 / 8.3 (tags.json)
        // ------------------------------------------------------------------
        private static string GenerateIgnitionTagsJson(string providerName, string folderName, string projectName, List<PreparedSignal> signals)
        {
            var deviceName = SanitizeIdentifier(string.IsNullOrWhiteSpace(projectName) ? "PLC_Main" : projectName, "PLC_Main");
            var atomicTags = new List<Dictionary<string, object>>(signals.Count);

            foreach (var sig in signals)
            {
                var ignType = MapTypeForTarget("ignition", sig.CanonicalType);
                var isInput = sig.Direction == "DI" || sig.Direction == "AI" || sig.Direction == "IN";
                var isMemory = sig.Direction == "MEM" && string.IsNullOrEmpty(sig.Address);

                var tagObj = new Dictionary<string, object>
                {
                    ["name"] = sig.Ident,
                    ["tagType"] = "AtomicTag",
                    ["valueSource"] = isMemory ? "memory" : "opc",
                    ["dataType"] = ignType
                };

                if (!isMemory)
                {
                    var itemTarget = !string.IsNullOrEmpty(sig.Address) ? sig.Address : sig.OriginalTag;
                    tagObj["opcServer"] = "Ignition OPC UA Server";
                    tagObj["opcItemPath"] = "ns=1;s=[" + deviceName + "]" + itemTarget;
                    tagObj["readOnly"] = isInput;
                }

                if (!string.IsNullOrEmpty(sig.Description))
                    tagObj["documentation"] = sig.Description;

                atomicTags.Add(tagObj);
            }

            var root = new Dictionary<string, object>
            {
                ["name"] = providerName,
                ["tagType"] = "Provider",
                ["tags"] = new object[]
                {
                    new Dictionary<string, object>
                    {
                        ["name"] = folderName,
                        ["tagType"] = "Folder",
                        ["tags"] = atomicTags
                    }
                }
            };

            return JsonSerializer.Serialize(root, new JsonSerializerOptions { WriteIndented = true }) + "\n";
        }

        // ------------------------------------------------------------------
        // Target 3: CODESYS PLCopen TC6 XML (GVL_IO.xml)
        // ------------------------------------------------------------------
        private static string GenerateCodesysPlcOpenXml(string gvlName, string projectName, List<PreparedSignal> signals)
        {
            var contentName = string.IsNullOrWhiteSpace(projectName) ? gvlName : projectName;
            var gvlEl = new XElement(Tc6Ns + "globalVars", new XAttribute("name", gvlName));

            foreach (var sig in signals)
            {
                var varEl = new XElement(Tc6Ns + "variable", new XAttribute("name", sig.Ident));
                if (!string.IsNullOrEmpty(sig.Address))
                    varEl.Add(new XAttribute("address", sig.Address));

                varEl.Add(new XElement(Tc6Ns + "type", BuildTc6TypeElement(sig.CanonicalType)));

                if (!string.IsNullOrEmpty(sig.Description))
                {
                    varEl.Add(new XElement(Tc6Ns + "documentation",
                        new XElement(XhtmlNs + "xhtml", sig.Description)));
                }

                gvlEl.Add(varEl);
            }

            var projectEl = new XElement(Tc6Ns + "project",
                new XElement(Tc6Ns + "fileHeader",
                    new XAttribute("companyName", "START Automacao"),
                    new XAttribute("productName", "Codyte-CLI"),
                    new XAttribute("productVersion", Catalog.HubVersion),
                    new XAttribute("creationDateTime", "2026-01-01T00:00:00")),
                new XElement(Tc6Ns + "contentHeader",
                    new XAttribute("name", contentName),
                    new XElement(Tc6Ns + "coordinateInfo",
                        new XElement(Tc6Ns + "fbd", new XElement(Tc6Ns + "scaling", new XAttribute("x", "1"), new XAttribute("y", "1"))),
                        new XElement(Tc6Ns + "ld", new XElement(Tc6Ns + "scaling", new XAttribute("x", "1"), new XAttribute("y", "1"))),
                        new XElement(Tc6Ns + "sfc", new XElement(Tc6Ns + "scaling", new XAttribute("x", "1"), new XAttribute("y", "1"))))),
                new XElement(Tc6Ns + "types",
                    new XElement(Tc6Ns + "dataTypes"),
                    new XElement(Tc6Ns + "pous")),
                new XElement(Tc6Ns + "instances",
                    new XElement(Tc6Ns + "configurations",
                        new XElement(Tc6Ns + "configuration", new XAttribute("name", "Config")))),
                new XElement(Tc6Ns + "addData",
                    new XElement(Tc6Ns + "data",
                        new XAttribute("name", "http://www.3s-software.com/plcopenxml/globalvars"),
                        new XAttribute("handleUnknown", "implementation"),
                        gvlEl)));

            var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), projectEl);
            return FormatXml(doc);
        }

        private static XElement BuildTc6TypeElement(string canonicalType)
        {
            switch (canonicalType)
            {
                case "BOOL": return new XElement(Tc6Ns + "BOOL");
                case "BYTE": return new XElement(Tc6Ns + "BYTE");
                case "INT": return new XElement(Tc6Ns + "INT");
                case "DINT": return new XElement(Tc6Ns + "DINT");
                case "REAL": return new XElement(Tc6Ns + "REAL");
                case "WORD": return new XElement(Tc6Ns + "WORD");
                case "DWORD": return new XElement(Tc6Ns + "DWORD");
                case "STRING": return new XElement(Tc6Ns + "string");
                default: return new XElement(Tc6Ns + "derived", new XAttribute("name", canonicalType));
            }
        }

        // ------------------------------------------------------------------
        // Target 4: Siemens TIA Portal PLC Tag Table CSV
        // ------------------------------------------------------------------
        private static string GenerateTiaCsv(List<PreparedSignal> signals)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Name,Path,Data Type,Logical Address,Comment,Hmi Visible,Hmi Accessible,Hmi Writeable");
            foreach (var sig in signals)
            {
                var tiaType = MapTypeForTarget("tia", sig.CanonicalType);
                var hmiWriteable = (sig.Direction == "DI" || sig.Direction == "AI" || sig.Direction == "IN") ? "False" : "True";
                sb.Append(Csv(sig.Ident)).Append(',')
                  .Append(Csv("Default tag table")).Append(',')
                  .Append(Csv(tiaType)).Append(',')
                  .Append(Csv(sig.Address)).Append(',')
                  .Append(Csv(sig.Description)).Append(',')
                  .Append("True,True,").AppendLine(hmiWriteable);
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------
        // Target 5: Elipse E3 Tag Import CSV
        // ------------------------------------------------------------------
        private static string GenerateElipseCsv(List<PreparedSignal> signals)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Name,Type,Address,Direction,Description");
            foreach (var sig in signals)
            {
                var elipseType = MapTypeForTarget("elipse", sig.CanonicalType);
                var dir = string.IsNullOrEmpty(sig.Direction) ? "MEM" : sig.Direction;
                sb.Append(Csv(sig.Ident)).Append(',')
                  .Append(Csv(elipseType)).Append(',')
                  .Append(Csv(sig.Address)).Append(',')
                  .Append(Csv(dir)).Append(',')
                  .AppendLine(Csv(sig.Description));
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------
        // Type Mapping, Sanitization & Helpers
        // ------------------------------------------------------------------
        internal static string MapTypeForTarget(string target, string canonicalType)
        {
            switch (target)
            {
                case "ignition":
                    switch (canonicalType)
                    {
                        case "BOOL": return "Boolean";
                        case "BYTE": return "Int2";
                        case "INT": return "Int2";
                        case "WORD": return "Int4";
                        case "DINT": return "Int4";
                        case "DWORD": return "Int4";
                        case "REAL": return "Float4";
                        case "STRING": return "String";
                        default: return "String";
                    }
                case "tia":
                    switch (canonicalType)
                    {
                        case "BOOL": return "Bool";
                        case "BYTE": return "Byte";
                        case "INT": return "Int";
                        case "DINT": return "DInt";
                        case "REAL": return "Real";
                        case "WORD": return "Word";
                        case "DWORD": return "DWord";
                        case "STRING": return "String";
                        default: return canonicalType;
                    }
                case "elipse":
                    switch (canonicalType)
                    {
                        case "BOOL": return "Bit";
                        case "BYTE": return "Byte";
                        case "INT": return "SignedWord";
                        case "WORD": return "Word";
                        case "DINT": return "SignedDWord";
                        case "DWORD": return "DWord";
                        case "REAL": return "Float";
                        case "STRING": return "String";
                        default: return "String";
                    }
                default: // twincat, codesys (IEC 61131-3)
                    return canonicalType;
            }
        }

        internal static string SanitizeIdentifier(string raw, string fallback)
        {
            var s = (raw ?? string.Empty).Trim();
            if (s.Length == 0) return fallback;

            s = NonIdentChars.Replace(s, "_");
            s = MultiUnderscore.Replace(s, "_").Trim('_');
            if (s.Length == 0) return fallback;
            if (char.IsDigit(s[0])) s = "SIG_" + s;
            if (IecReserved.Contains(s)) s = s + "_SIG";
            return s;
        }

        private static string InferDirectionFromAddress(string normAddr)
        {
            if (string.IsNullOrEmpty(normAddr)) return "MEM";
            if (normAddr.StartsWith("I", StringComparison.OrdinalIgnoreCase) || normAddr.StartsWith("PI", StringComparison.OrdinalIgnoreCase))
                return normAddr.Contains(".") ? "DI" : "AI";
            if (normAddr.StartsWith("Q", StringComparison.OrdinalIgnoreCase) || normAddr.StartsWith("PQ", StringComparison.OrdinalIgnoreCase))
                return normAddr.Contains(".") ? "DO" : "AO";
            return "MEM";
        }

        private static string FormatIecAddress(string rawAddress, string normAddress)
        {
            var raw = (rawAddress ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            if (raw.StartsWith("%", StringComparison.Ordinal)) return raw.ToUpperInvariant();
            if (!string.IsNullOrEmpty(normAddress) &&
                (normAddress.StartsWith("I", StringComparison.Ordinal) ||
                 normAddress.StartsWith("Q", StringComparison.Ordinal) ||
                 normAddress.StartsWith("M", StringComparison.Ordinal)))
            {
                return "%" + normAddress;
            }
            return raw;
        }

        private static string SanitizeSingleLineComment(string raw)
        {
            return (raw ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
        }

        private static string Csv(string value)
        {
            var s = value ?? string.Empty;
            if (s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0)
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }

        private static Guid DeterministicGuid(string seed)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Utf8NoBom.GetBytes(seed ?? string.Empty));
                var bytes = new byte[16];
                Array.Copy(hash, 0, bytes, 0, 16);
                bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
                bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
                return new Guid(bytes);
            }
        }

        private static string FormatXml(XDocument doc)
        {
            var sb = new StringBuilder();
            var settings = new XmlWriterSettings
            {
                Encoding = Utf8NoBom,
                Indent = true,
                IndentChars = "  ",
                NewLineChars = "\n",
                NewLineHandling = NewLineHandling.Replace,
                OmitXmlDeclaration = false
            };
            using (var ms = new MemoryStream())
            {
                using (var writer = XmlWriter.Create(ms, settings))
                    doc.Save(writer);
                sb.Append(Utf8NoBom.GetString(ms.ToArray()));
            }
            if (sb.Length == 0 || sb[sb.Length - 1] != '\n') sb.Append('\n');
            return sb.ToString();
        }

        private static string[] BuildPostApplyHints(string target, string fullPath)
        {
            switch (target)
            {
                case "twincat": return new[] { "twincat io-manifest --project \"" + Path.GetDirectoryName(fullPath) + "\" --out twincat.io-manifest.json" };
                case "ignition": return new[] { "ignition io-manifest --path \"" + fullPath + "\" --out ignition.io-manifest.json" };
                case "codesys": return new[] { "codesys io-manifest \"" + fullPath + "\" --out codesys.io-manifest.json" };
                case "tia": return new[] { "Import PLC_Tags.csv in TIA Portal PLC Tags or run 'codyte audit' after export." };
                case "elipse": return new[] { "Import Elipse_Tags.csv into Elipse E3 Studio or run 'codyte audit' after export." };
                default: return Array.Empty<string>();
            }
        }

        private static object BuildBoundedPayload(
            LoadedManifest manifest,
            string target,
            string outDir,
            bool apply,
            GeneratedArtifact artifact,
            int signalCount,
            Dictionary<string, int> typeSummary,
            List<string> warnings,
            string[] nextHints)
        {
            var maxWarn = Math.Min(warnings.Count, 15);
            var previewBudget = 1200;

            while (true)
            {
                var preview = BuildPreview(artifact.Content, previewBudget);
                var payload = new
                {
                    ok = true,
                    verb = "convert",
                    contract = AuditEngine.ContractId,
                    dryRun = !apply,
                    written = apply,
                    source = new
                    {
                        file = manifest.FileName,
                        discipline = manifest.Discipline,
                        project = manifest.Project,
                        signalCount
                    },
                    target,
                    outDir,
                    files = new[]
                    {
                        new
                        {
                            fileName = artifact.FileName,
                            path = artifact.FullPath,
                            format = artifact.Format,
                            bytes = artifact.Bytes,
                            signalCount = artifact.SignalCount
                        }
                    },
                    typeSummary,
                    warningCount = warnings.Count,
                    warnings = warnings.Take(maxWarn).ToArray(),
                    preview,
                    next = nextHints
                };

                if (Utf8NoBom.GetByteCount(HubCommands.Serialize(payload)) <= InlineMaxUtf8Bytes)
                    return payload;

                if (previewBudget > 200)
                {
                    previewBudget /= 2;
                }
                else if (maxWarn > 0)
                {
                    maxWarn = maxWarn > 3 ? maxWarn / 2 : 0;
                }
                else
                {
                    return payload;
                }
            }
        }

        private static string BuildPreview(string content, int maxChars)
        {
            if (string.IsNullOrEmpty(content)) return string.Empty;
            var lines = content.Replace("\r\n", "\n").Split('\n');
            var sb = new StringBuilder();
            var limitLines = Math.Min(lines.Length, 18);
            for (var i = 0; i < limitLines; i++)
            {
                if (sb.Length + lines[i].Length + 1 > maxChars)
                {
                    sb.Append("... (truncated preview)");
                    break;
                }
                if (i > 0) sb.Append('\n');
                sb.Append(lines[i]);
            }
            if (lines.Length > limitLines && !sb.ToString().EndsWith("(truncated preview)", StringComparison.Ordinal))
                sb.Append("\n... (").Append(lines.Length - limitLines).Append(" more lines)");
            return sb.ToString();
        }
    }
}
