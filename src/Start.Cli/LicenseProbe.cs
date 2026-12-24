// ====================== BEGIN NAV INDEX ======================
// NAV INDEX — auto-generated symbol map (refresh via the navindex skill: https://github.com/Codyte/navindex)
//   L40      51B  class LicenseProbeResult
//   L42     112B  .State
//   L43      44B  .Licensed
//   L44      48B  .LicensePath
//   L45      46B  .ExpiresAt
//   L46     113B  .Source
//   L47      44B  .Reason
//   L49     156B  .ToDoctorStatus
//   L54      37B  case "not-required"
//   L55      66B  case "valid"
//   L57      78B  case "expired"
//   L59     181B  case "missing"
//   L67      95B  class LicenseProbe
//   L71     3.4K  .Inspect
//   L154    609B  .TryGetFallbackLicenseVerb
//   L171    560B  .ResolveEffectiveLicensePath
//   L183    822B  .ProbeCliVerb
//   L208    2.5K  .ParseCliLicenseJson
//   L260    2.8K  .NormalizeLicenseVerdict
//   L334    6.1K  .InspectLocalLicenseFile
//   L481    645B  .ParseKeyValueFields
//   L496    415B  .IsExpiredDate
//   L508    726B  .TryParseLicenseDate
//   L523    384B  .TryGetObject
// ======================= END NAV INDEX =======================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Start.Cli.Mcp;

namespace Start.Cli
{
    internal sealed class LicenseProbeResult
    {
        public string State { get; set; } = "missing"; // valid | expired | missing | unverified | not-required
        public bool? Licensed { get; set; }
        public string LicensePath { get; set; }
        public string ExpiresAt { get; set; }
        public string Source { get; set; } = "none"; // cli-diag | cli-license | cli-version | local-file | none
        public string Reason { get; set; }

        public string ToDoctorStatus(bool installed)
        {
            if (!installed) return "not-installed";
            switch (State)
            {
                case "not-required":
                case "valid":
                    return "ready";
                case "expired":
                    return "license-expired";
                case "missing":
                    return "needs-license";
                default:
                    return "license-unverified";
            }
        }
    }

    internal static class LicenseProbe
    {
        private const int ProbeTimeoutMs = 5000;

        public static LicenseProbeResult Inspect(
            HubEnvironment env,
            ProductSpec product,
            string installDir,
            string executable,
            DateTime? nowUtcOverride = null)
        {
            var nowUtc = nowUtcOverride ?? DateTime.UtcNow;
            if (!product.Commercial)
            {
                return new LicenseProbeResult
                {
                    State = "not-required",
                    Licensed = null,
                    Source = "none"
                };
            }

            var installed = Directory.Exists(installDir) && !string.IsNullOrEmpty(executable);
            var licPath = ResolveEffectiveLicensePath(env, product);
            var hasFile = !string.IsNullOrWhiteSpace(licPath) && File.Exists(licPath);

            // 1. Query installed CLI (`diag --brief` first; known fast offline license verb as fallback).
            LicenseProbeResult cliResult = null;
            if (installed)
            {
                var launch = McpTransport.ResolveCliLaunch(env, product);
                if (launch != null)
                {
                    cliResult = ProbeCliVerb(env, launch, installDir, new[] { "diag", "--brief" }, "cli-diag", nowUtc);
                    if (cliResult == null && TryGetFallbackLicenseVerb(product.Id, out var licVerb))
                    {
                        cliResult = ProbeCliVerb(env, launch, installDir, new[] { licVerb }, "cli-license", nowUtc);
                    }
                    if (cliResult == null)
                    {
                        cliResult = ProbeCliVerb(env, launch, installDir, new[] { "--version" }, "cli-version", nowUtc);
                    }
                }
            }

            // 2. Inspect local .lic file (never claims "valid" without CLI cryptographic verification).
            LicenseProbeResult fileResult = hasFile
                ? InspectLocalLicenseFile(licPath, nowUtc)
                : new LicenseProbeResult
                {
                    State = "missing",
                    Licensed = false,
                    LicensePath = null,
                    Source = "none",
                    Reason = "License file not found."
                };

            if (cliResult != null)
            {
                cliResult.LicensePath = hasFile ? licPath : cliResult.LicensePath;

                // Never allow a CLI verdict to mask an expired date or an expired local file.
                if (cliResult.State == "valid" && fileResult.State == "expired")
                {
                    return new LicenseProbeResult
                    {
                        State = "expired",
                        Licensed = false,
                        LicensePath = licPath,
                        ExpiresAt = fileResult.ExpiresAt ?? cliResult.ExpiresAt,
                        Source = fileResult.Source,
                        Reason = fileResult.Reason ?? "License file expiration date has passed."
                    };
                }

                // If CLI reported missing/unverified only because it lacks a license check, preserve local expiry detection.
                if (cliResult.State == "unverified" && fileResult.State == "expired")
                {
                    return fileResult;
                }

                return cliResult;
            }

            return fileResult;
        }

        private static bool TryGetFallbackLicenseVerb(string productId, out string verb)
        {
            verb = null;
            if (string.Equals(productId, "codesys", StringComparison.OrdinalIgnoreCase))
            {
                verb = "license";
                return true;
            }
            if (string.Equals(productId, "eplan", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(productId, "revit", StringComparison.OrdinalIgnoreCase))
            {
                verb = "licenses";
                return true;
            }
            return false;
        }

        private static string ResolveEffectiveLicensePath(HubEnvironment env, ProductSpec product)
        {
            var envPrefix = product.Id.ToUpperInvariant();
            foreach (var varName in new[] { envPrefix + "_LICENSE_FILE", envPrefix + "_LICENSE" })
            {
                var overridePath = env.GetEnv(varName);
                if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath.Trim()))
                    return overridePath.Trim();
            }
            return env.ResolveLicensePath(product);
        }

        private static LicenseProbeResult ProbeCliVerb(
            HubEnvironment env,
            McpServer.CliLaunchSpec launch,
            string workingDir,
            string[] verbArgs,
            string source,
            DateTime nowUtc)
        {
            try
            {
                var fullArgs = (launch.PrefixArgs ?? Array.Empty<string>()).Concat(verbArgs).ToArray();
                var res = McpTransport.RunProcessAsync(env, launch.FileName, fullArgs, workingDir, ProbeTimeoutMs)
                    .GetAwaiter().GetResult();

                if (string.IsNullOrWhiteSpace(res.StdOut))
                    return null;

                return ParseCliLicenseJson(res.StdOut, source, nowUtc);
            }
            catch
            {
                return null;
            }
        }

        internal static LicenseProbeResult ParseCliLicenseJson(string rawJson, string source, DateTime nowUtc)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(rawJson.Trim());
            }
            catch
            {
                return null;
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return null;

                JsonElement data = root;
                if (root.TryGetProperty("data", out var dataProp) && dataProp.ValueKind == JsonValueKind.Object)
                    data = dataProp;

                // Preferred canonical contract: `license: { state, expiresAt, reason }` at root or under `data`.
                if (TryGetObject(root, "license", out var licObj) || TryGetObject(data, "license", out licObj))
                {
                    var stateRaw = McpCatalog.GetJsonString(licObj, "state") ?? McpCatalog.GetJsonString(licObj, "status");
                    var expiresAt = McpCatalog.GetJsonString(licObj, "expiresAt")
                        ?? McpCatalog.GetJsonString(licObj, "expires_at")
                        ?? McpCatalog.GetJsonString(licObj, "expires");
                    var reason = McpCatalog.GetJsonString(licObj, "reason") ?? McpCatalog.GetJsonString(licObj, "message");
                    var licFlag = McpCatalog.GetJsonNullableBool(licObj, "valid") ?? McpCatalog.GetJsonNullableBool(licObj, "licensed");

                    return NormalizeLicenseVerdict(stateRaw, licFlag, expiresAt, reason, source, nowUtc);
                }

                // Legacy `license` / `licenses` verb shape: `data.licensed`, `data.status`, `data.reason`, `data.expires`.
                if (source == "cli-license")
                {
                    var licFlag = McpCatalog.GetJsonNullableBool(data, "licensed");
                    var statusText = McpCatalog.GetJsonString(data, "status");
                    var reasonText = McpCatalog.GetJsonString(data, "reason");
                    var expiresAt = McpCatalog.GetJsonString(data, "expires") ?? McpCatalog.GetJsonString(data, "expiresAt");
                    if (licFlag.HasValue || !string.IsNullOrWhiteSpace(statusText) || !string.IsNullOrWhiteSpace(reasonText))
                    {
                        return NormalizeLicenseVerdict(statusText, licFlag, expiresAt, reasonText ?? statusText, source, nowUtc);
                    }
                }

                return null;
            }
        }

        private static LicenseProbeResult NormalizeLicenseVerdict(
            string rawState,
            bool? licensedFlag,
            string expiresAt,
            string reason,
            string source,
            DateTime nowUtc)
        {
            var combined = ((rawState ?? string.Empty) + " " + (reason ?? string.Empty)).ToLowerInvariant();
            var expExpired = IsExpiredDate(expiresAt, nowUtc);

            if (expExpired || combined.Contains("expired") || combined.Contains("expirad"))
            {
                return new LicenseProbeResult
                {
                    State = "expired",
                    Licensed = false,
                    ExpiresAt = expiresAt,
                    Source = source,
                    Reason = reason ?? (expExpired ? "License expired on " + expiresAt + "." : "License expired.")
                };
            }

            if (combined.Contains("not found") || combined.Contains("missing") || string.Equals(rawState, "none", StringComparison.OrdinalIgnoreCase))
            {
                return new LicenseProbeResult
                {
                    State = "missing",
                    Licensed = false,
                    ExpiresAt = expiresAt,
                    Source = source,
                    Reason = reason ?? "License file not found."
                };
            }

            if (string.Equals(rawState, "valid", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rawState, "active", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rawState, "trial", StringComparison.OrdinalIgnoreCase) ||
                licensedFlag == true)
            {
                return new LicenseProbeResult
                {
                    State = "valid",
                    Licensed = true,
                    ExpiresAt = expiresAt,
                    Source = source,
                    Reason = reason
                };
            }

            if (string.Equals(rawState, "invalid", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rawState, "revoked", StringComparison.OrdinalIgnoreCase) ||
                licensedFlag == false)
            {
                return new LicenseProbeResult
                {
                    State = "unverified",
                    Licensed = false,
                    ExpiresAt = expiresAt,
                    Source = source,
                    Reason = reason ?? "License rejected or could not be verified by CLI."
                };
            }

            return new LicenseProbeResult
            {
                State = "unverified",
                Licensed = null,
                ExpiresAt = expiresAt,
                Source = source,
                Reason = reason ?? "License state unverified."
            };
        }

        internal static LicenseProbeResult InspectLocalLicenseFile(string licPath, DateTime nowUtc)
        {
            string raw;
            try
            {
                raw = File.ReadAllText(licPath, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                return new LicenseProbeResult
                {
                    State = "unverified",
                    Licensed = null,
                    LicensePath = licPath,
                    Source = "local-file",
                    Reason = "Could not read license file: " + ex.Message
                };
            }

            if (string.IsNullOrWhiteSpace(raw))
            {
                return new LicenseProbeResult
                {
                    State = "unverified",
                    Licensed = null,
                    LicensePath = licPath,
                    Source = "local-file",
                    Reason = "License file is empty."
                };
            }

            var trimmed = raw.Trim();
            string expiresAt = null;
            string reason = null;

            // 1. Standard START 2-line base64 envelope (payload line + signature line).
            var lines = trimmed.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 2)
            {
                try
                {
                    var payloadBytes = Convert.FromBase64String(lines[0].Trim());
                    var payloadText = Encoding.UTF8.GetString(payloadBytes);
                    var fields = ParseKeyValueFields(payloadText);
                    if (fields.Count > 0)
                    {
                        fields.TryGetValue("expires", out expiresAt);
                        if (string.IsNullOrWhiteSpace(expiresAt))
                            fields.TryGetValue("expiresAt", out expiresAt);

                        if (IsExpiredDate(expiresAt, nowUtc))
                        {
                            return new LicenseProbeResult
                            {
                                State = "expired",
                                Licensed = false,
                                LicensePath = licPath,
                                ExpiresAt = expiresAt,
                                Source = "local-file",
                                Reason = "License expired on " + expiresAt + "."
                            };
                        }

                        if (fields.TryGetValue("trial", out var trialDaysStr) &&
                            fields.TryGetValue("activated", out var activatedStr) &&
                            int.TryParse(trialDaysStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var trialDays) &&
                            TryParseLicenseDate(activatedStr, out var activatedDate))
                        {
                            var trialExp = activatedDate.Date.AddDays(trialDays);
                            var trialExpStr = trialExp.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                            if (nowUtc.Date > trialExp)
                            {
                                return new LicenseProbeResult
                                {
                                    State = "expired",
                                    Licensed = false,
                                    LicensePath = licPath,
                                    ExpiresAt = trialExpStr,
                                    Source = "local-file",
                                    Reason = "Trial expired on " + trialExpStr + "."
                                };
                            }
                            expiresAt = trialExpStr;
                        }

                        return new LicenseProbeResult
                        {
                            State = "unverified",
                            Licensed = null,
                            LicensePath = licPath,
                            ExpiresAt = expiresAt,
                            Source = "local-file",
                            Reason = "License file present; signature/machine binding not verified by CLI."
                        };
                    }
                }
                catch { }
            }

            // 2. JSON license file fallback.
            if (trimmed.StartsWith("{") && trimmed.EndsWith("}"))
            {
                var parsed = ParseCliLicenseJson(trimmed, "local-file", nowUtc);
                if (parsed != null)
                {
                    // Never promote local unverified JSON file to valid/licensed=true.
                    if (parsed.State == "valid")
                    {
                        parsed.State = "unverified";
                        parsed.Licensed = null;
                        parsed.Reason = "License file present; signature/machine binding not verified by CLI.";
                    }
                    parsed.LicensePath = licPath;
                    return parsed;
                }
            }

            // 3. Plain key=value text fallback.
            var kv = ParseKeyValueFields(trimmed);
            if (kv.TryGetValue("expires", out expiresAt) || kv.TryGetValue("expiresAt", out expiresAt))
            {
                if (IsExpiredDate(expiresAt, nowUtc))
                {
                    return new LicenseProbeResult
                    {
                        State = "expired",
                        Licensed = false,
                        LicensePath = licPath,
                        ExpiresAt = expiresAt,
                        Source = "local-file",
                        Reason = "License expired on " + expiresAt + "."
                    };
                }
                reason = "License file present; signature/machine binding not verified by CLI.";
            }

            return new LicenseProbeResult
            {
                State = "unverified",
                Licensed = null,
                LicensePath = licPath,
                ExpiresAt = expiresAt,
                Source = "local-file",
                Reason = reason ?? "License file present but could not be verified by CLI."
            };
        }

        private static Dictionary<string, string> ParseKeyValueFields(string text)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawLine in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = rawLine.IndexOf('=');
                if (eq <= 0) continue;
                var key = rawLine.Substring(0, eq).Trim();
                var val = rawLine.Substring(eq + 1).Trim();
                if (!string.IsNullOrEmpty(key))
                    dict[key] = val;
            }
            return dict;
        }

        private static bool IsExpiredDate(string rawDate, DateTime nowUtc)
        {
            if (string.IsNullOrWhiteSpace(rawDate) ||
                string.Equals(rawDate.Trim(), "never", StringComparison.OrdinalIgnoreCase))
                return false;

            if (!TryParseLicenseDate(rawDate, out var expDate))
                return false;

            return nowUtc.Date > expDate.Date;
        }

        private static bool TryParseLicenseDate(string rawDate, out DateTime dateUtc)
        {
            dateUtc = DateTime.MinValue;
            if (string.IsNullOrWhiteSpace(rawDate)) return false;
            var s = rawDate.Trim();
            if (DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dateUtc))
                return true;
            if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
            {
                dateUtc = dto.UtcDateTime;
                return true;
            }
            return false;
        }

        private static bool TryGetObject(JsonElement parent, string prop, out JsonElement obj)
        {
            obj = default;
            if (parent.ValueKind != JsonValueKind.Object) return false;
            if (!parent.TryGetProperty(prop, out var val) || val.ValueKind != JsonValueKind.Object) return false;
            obj = val;
            return true;
        }
    }
}
