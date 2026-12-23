using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Start.Cli;
using Start.Cli.Commands;

namespace Start.Cli.Tests
{
    internal static class AuditTests
    {
        private static void Assert(bool cond, string msg)
        {
            if (!cond) throw new Exception("Assertion failed: " + msg);
        }

        private static string CreateTempDir(string prefix)
        {
            var dir = Path.Combine(Path.GetTempPath(), "codyte-audit-test-" + prefix + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void SafeDelete(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }

        private static HubEnvironment MakeSandboxEnv(string root)
        {
            var envVars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["LOCALAPPDATA"] = Path.Combine(root, "local"),
                ["USERPROFILE"] = Path.Combine(root, "user"),
                ["PATH"] = ""
            };
            return new HubEnvironment
            {
                SiteBaseUrl = "https://mock.start.test",
                InstallRoot = Path.Combine(root, "local", "START"),
                LocalBinDir = Path.Combine(root, "bin"),
                UserProfileDir = Path.Combine(root, "user"),
                ScratchDir = Path.Combine(root, "scratch"),
                ProgramFilesRoots = new[] { Path.Combine(root, "pf") },
                PathExists = _ => false,
                RegistryKeyExists = _ => false,
                GetEnv = k => envVars.TryGetValue(k, out var v) ? v : null,
                OpenBrowser = _ => { },
                RunProcess = (exe, a, wd) => new ProcessResult { ExitCode = 0, StdOut = "{\"ok\":true}" }
            };
        }

        public static Task TestBareModeBackwardCompatAsync()
        {
            var root = CreateTempDir("bare");
            try
            {
                var env = MakeSandboxEnv(root);
                var bare = HubCommands.Audit(env, Array.Empty<string>());
                Assert(bare.ExitCode == 0, "bare audit exit 0");
                var json = HubCommands.Serialize(bare.Payload);
                using (var doc = JsonDocument.Parse(json))
                {
                    var r = doc.RootElement;
                    Assert(r.GetProperty("ok").GetBoolean(), "bare ok=true");
                    Assert(r.GetProperty("verb").GetString() == "audit", "verb=audit");
                    Assert(r.GetProperty("contract").GetString() == "io-manifest/v1", "contract=io-manifest/v1");
                    var discs = r.GetProperty("disciplines").EnumerateArray().Select(d => d.GetProperty("id").GetString()).ToList();
                    foreach (var req in new[] { "proj", "cad", "tia", "codesys", "twincat", "elipse", "ignition", "eplan" })
                        Assert(discs.Contains(req), "bare disciplines contains " + req);
                    var nextList = r.GetProperty("next").EnumerateArray().Select(n => n.GetString()).ToList();
                    Assert(nextList.Count >= 7, "bare next hints present");
                    Assert(nextList.Contains("twincat io-manifest --out twincat.io.json"), "bare next includes twincat hint");
                    Assert(nextList.Contains("ignition io-audit --manifest io.json --path ./project"), "bare next includes ignition hint");
                }

                // Nominal nonexistent --manifest alone preserves legacy orchestration behavior
                var legacyManifest = HubCommands.Audit(env, new[] { "--manifest", "nominal-io.json" });
                Assert(legacyManifest.ExitCode == 0, "legacy --manifest exit 0");
                Assert(HubCommands.Serialize(legacyManifest.Payload).Contains("nominal-io.json"), "legacy manifest echoed");
            }
            finally { SafeDelete(root); }
            return Task.CompletedTask;
        }

        public static Task TestMultiManifestAll7RulesAndEnvelopeUnwrapAsync()
        {
            var root = CreateTempDir("rules");
            try
            {
                var env = MakeSandboxEnv(root);

                var tiaPath = Path.Combine(root, "tia.io-manifest.json");
                File.WriteAllText(tiaPath, JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "tia", version = "3.22.0", project = "PLC_MAIN", deterministic = true },
                    signals = new object[]
                    {
                        new { tag = "FIT_101", address = "%IX0.0", direction = "DI", dataType = "BOOL", description = "Flow switch" },
                        new { tag = "PUMP_01_CMD", address = "%QX0.1", direction = "DO", dataType = "BOOL" },
                        new { tag = "TT_201", address = "%IW64", direction = "AI", dataType = "INT" },
                        new { tag = "LV_301", address = "%QW66", direction = "AO", dataType = "REAL" },
                        new { tag = "MISSING_SIG", address = "%I1.0", direction = "DI", dataType = "BOOL" },
                        new { tag = "DUP_TAG", address = "%I2.0", direction = "DI", dataType = "BOOL" },
                        new { tag = "dup_tag", address = "%I2.1", direction = "DI", dataType = "BOOL" },
                        new { tag = "SHARED_A", address = "%I3.0", direction = "DI", dataType = "BOOL" },
                        new { tag = "SHARED_B", address = "I3.0", direction = "DI", dataType = "BOOL" }
                    }
                }), new UTF8Encoding(false));

                var eplanPath = Path.Combine(root, "eplan.io-manifest.json");
                File.WriteAllText(eplanPath, JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "eplan", version = "0.3.0", project = "PANEL_A" },
                    signals = new object[]
                    {
                        // Exact match via normalization (%IX0.0 == I0.0, DIGITAL_IN == DI, Boolean == BOOL)
                        new { tag = " fit_101 ", address = "I0.0", direction = "DIGITAL_IN", dataType = "Boolean" },
                        // Prefix-stripped match + direction-mismatch (DO vs DI)
                        new { tag = "GVL.PUMP_01_CMD", address = "%Q0.1", direction = "DI", dataType = "BOOL" },
                        // datatype-mismatch (INT vs REAL)
                        new { tag = "TT_201", address = "IW64", direction = "AI", dataType = "FLOAT32" },
                        // address-mismatch (%QW66 vs %QW99)
                        new { tag = "LV_301", address = "%QW99", direction = "AO", dataType = "REAL" },
                        // MISSING_SIG omitted -> missing-in-discipline
                        new { tag = "DUP_TAG", address = "%I2.0", direction = "DI", dataType = "BOOL" },
                        new { tag = "SHARED_A", address = "%I3.0", direction = "DI", dataType = "BOOL" },
                        new { tag = "SHARED_B", address = "%I3.1", direction = "DI", dataType = "BOOL" },
                        // orphan-in-discipline
                        new { tag = "ORPHAN_EPLAN", address = "%Q5.0", direction = "DO", dataType = "BOOL" }
                    }
                }), new UTF8Encoding(false));

                // Wrapped CLI response envelope for Elipse
                var elipsePath = Path.Combine(root, "elipse.io-manifest.json");
                File.WriteAllText(elipsePath, JsonSerializer.Serialize(new
                {
                    ok = true,
                    verb = "io-manifest",
                    data = new
                    {
                        schema = "io-manifest/v1",
                        source = new { cli = "elipse", version = "0.6.0", project = "SCADA_PLANT" },
                        signals = new object[]
                        {
                            // SCADA path leaf match + R -> IN compatible with DI
                            new { tag = "Driver1/IO/FIT_101", scadaPath = "Driver1/IO/FIT_101", direction = "R", dataType = "BOOL", address = "" },
                            new { tag = "PUMP_01_CMD", direction = "W", dataType = "BOOL", address = "" },
                            new { tag = "TT_201", direction = "AI", dataType = "INT", address = "%IW64" },
                            new { tag = "LV_301", direction = "AO", dataType = "REAL", address = "%QW66" },
                            new { tag = "MISSING_SIG", direction = "DI", dataType = "BOOL", address = "%I1.0" },
                            new { tag = "DUP_TAG", direction = "DI", dataType = "BOOL", address = "%I2.0" },
                            new { tag = "SHARED_A", direction = "DI", dataType = "BOOL", address = "%I3.0" },
                            new { tag = "SHARED_B", direction = "DI", dataType = "BOOL", address = "%I3.0" }
                        }
                    }
                }), new UTF8Encoding(false));

                // Test repeatable --compare + --manifest alias
                var res = HubCommands.Audit(env, new[] { "--manifest", tiaPath, "--compare", eplanPath, "--compare", elipsePath });
                Assert(res.ExitCode == 0, "default non-strict returns exit 0 even with errors");

                var json = HubCommands.Serialize(res.Payload);
                using (var doc = JsonDocument.Parse(json))
                {
                    var r = doc.RootElement;
                    Assert(r.GetProperty("ok").GetBoolean(), "ok=true");
                    Assert(!r.GetProperty("passed").GetBoolean(), "passed=false when errors exist");
                    var sum = r.GetProperty("summary");
                    Assert(sum.GetProperty("baselineDiscipline").GetString() == "tia", "baseline=tia");
                    Assert(sum.GetProperty("disciplinesCompared").GetInt32() == 2, "2 target disciplines");
                    Assert(sum.GetProperty("errorCount").GetInt32() >= 4, "errors >= 4");
                    Assert(sum.GetProperty("warningCount").GetInt32() >= 3, "warnings >= 3");

                    var rules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var f in r.GetProperty("findings").EnumerateArray())
                        rules.Add(f.GetProperty("rule").GetString());

                    foreach (var expectedRule in new[]
                    {
                        "missing-in-discipline",
                        "orphan-in-discipline",
                        "direction-mismatch",
                        "datatype-mismatch",
                        "address-mismatch",
                        "duplicate-tag",
                        "duplicate-address"
                    })
                    {
                        Assert(rules.Contains(expectedRule), "expected rule '" + expectedRule + "' in findings: " + string.Join(", ", rules));
                    }

                    // Elipse should have 100% coverage of all 8 unique baseline tags (envelope unwrapped + R/W compatible + path stripped)
                    var elipseDisc = r.GetProperty("disciplines").EnumerateArray()
                        .First(d => d.GetProperty("discipline").GetString() == "elipse");
                    Assert(elipseDisc.GetProperty("matchedCount").GetInt32() == 8, "elipse matched all 8 unique baseline tags, got " + elipseDisc.GetProperty("matchedCount").GetInt32());
                    Assert(elipseDisc.GetProperty("coveragePct").GetDouble() == 100.0, "elipse coverage 100%");
                }
            }
            finally { SafeDelete(root); }
            return Task.CompletedTask;
        }

        public static Task TestStrictModeAndCommaCompareAsync()
        {
            var root = CreateTempDir("strict");
            try
            {
                var env = MakeSandboxEnv(root);
                var basePath = Path.Combine(root, "plc.io-manifest.json");
                var warnPath = Path.Combine(root, "hmi.io-manifest.json");
                var errPath = Path.Combine(root, "cad.io-manifest.json");

                File.WriteAllText(basePath, JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "codesys", project = "SKID_01" },
                    signals = new object[]
                    {
                        new { tag = "M1_RUN", address = "%QX0.0", direction = "DO", dataType = "BOOL" }
                    }
                }), new UTF8Encoding(false));

                // Warning only (orphan) -> --strict must pass with exit 0
                File.WriteAllText(warnPath, JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "elipse", project = "SKID_HMI" },
                    signals = new object[]
                    {
                        new { tag = "M1_RUN", address = "Q0.0", direction = "OUT", dataType = "BOOL" },
                        new { tag = "HMI_SPARE", address = "", direction = "MEM", dataType = "INT" }
                    }
                }), new UTF8Encoding(false));

                // Missing signal -> error -> --strict must return exit 1 with valid JSON
                File.WriteAllText(errPath, JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "cad", project = "SKID_DWG" },
                    signals = Array.Empty<object>()
                }), new UTF8Encoding(false));

                var warnRes = HubCommands.Audit(env, new[] { "--baseline", basePath, "--compare", warnPath, "--strict" });
                Assert(warnRes.ExitCode == 0, "strict exit 0 when only warnings exist");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(warnRes.Payload)))
                {
                    Assert(doc.RootElement.GetProperty("passed").GetBoolean(), "passed=true for warning-only");
                    Assert(doc.RootElement.GetProperty("summary").GetProperty("warningCount").GetInt32() == 1, "1 orphan warning");
                }

                // Comma-separated --compare with error + --strict
                var errRes = HubCommands.Audit(env, new[] { "--baseline", basePath, "--compare", warnPath + "," + errPath, "--strict" });
                Assert(errRes.ExitCode == 1, "strict exit 1 when errors exist");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(errRes.Payload)))
                {
                    Assert(doc.RootElement.GetProperty("ok").GetBoolean(), "valid JSON with ok=true");
                    Assert(!doc.RootElement.GetProperty("passed").GetBoolean(), "passed=false");
                    Assert(doc.RootElement.GetProperty("strict").GetBoolean(), "strict=true");
                    Assert(doc.RootElement.GetProperty("summary").GetProperty("disciplinesCompared").GetInt32() == 2, "comma-separated compare loaded 2 targets");
                }
            }
            finally { SafeDelete(root); }
            return Task.CompletedTask;
        }

        public static Task TestDirAutoDiscoveryAsync()
        {
            var root = CreateTempDir("discover");
            try
            {
                var env = MakeSandboxEnv(root);
                var sub = Path.Combine(root, "cad-sub");
                Directory.CreateDirectory(sub);

                // Unrelated JSON without io-manifest schema should be ignored
                File.WriteAllText(Path.Combine(root, "package-manifest.json"), "{\"schema\":\"other/v1\",\"name\":\"ignore\"}", new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(root, "elipse.io-manifest.json"), JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "elipse", project = "P1" },
                    signals = new[] { new { tag = "S1", address = "%I0.0", direction = "DI", dataType = "BOOL" } }
                }), new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(root, "tia.io-manifest.json"), JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "tia", project = "P1" },
                    signals = new[] { new { tag = "S1", address = "%IX0.0", direction = "DI", dataType = "BOOL" } }
                }), new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(sub, "cad.io-manifest.json"), JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "cad", project = "P1" },
                    signals = new[] { new { tag = "S1", address = "I0.0", direction = "IN", dataType = "BOOL" } }
                }), new UTF8Encoding(false));

                var res = HubCommands.Audit(env, new[] { "--dir", root, "--strict" });
                Assert(res.ExitCode == 0, "--dir clean auto-discovery exit 0");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(res.Payload)))
                {
                    var sum = doc.RootElement.GetProperty("summary");
                    Assert(sum.GetProperty("baselineDiscipline").GetString() == "tia", "auto-selected tia as PLC baseline");
                    Assert(sum.GetProperty("disciplinesCompared").GetInt32() == 2, "compared elipse + cad (ignored other/v1)");
                    Assert(sum.GetProperty("overallMatchPct").GetDouble() == 100.0, "100% match across discovered manifests");
                }
            }
            finally { SafeDelete(root); }
            return Task.CompletedTask;
        }

        public static Task TestHtmlOfflineReportZeroCdnAndXssEscapingAsync()
        {
            var root = CreateTempDir("html");
            try
            {
                var env = MakeSandboxEnv(root);
                var basePath = Path.Combine(root, "tia.io-manifest.json");
                var targetPath = Path.Combine(root, "eplan.io-manifest.json");
                var htmlPath = Path.Combine(root, "reports", "fat-audit.html");
                var outPath = Path.Combine(root, "reports", "fat-audit.json");

                File.WriteAllText(basePath, JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "tia", project = "PLANT_<script>alert(1)</script>" },
                    signals = new object[]
                    {
                        new { tag = "TAG_<script>alert('xss')</script>", address = "%IX0.0", direction = "DI", dataType = "BOOL" },
                        new { tag = "PUMP_02", address = "\"><img src=x onerror=alert(2)>", direction = "DO", dataType = "BOOL" }
                    }
                }), new UTF8Encoding(false));

                File.WriteAllText(targetPath, JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "eplan", project = "PANEL_X" },
                    signals = new object[]
                    {
                        new { tag = "PUMP_02", address = "%Q0.5", direction = "DO", dataType = "BOOL" }
                    }
                }), new UTF8Encoding(false));

                var res = HubCommands.Audit(env, new[] { "--baseline", basePath, "--compare", targetPath, "--html", htmlPath, "--out", outPath });
                Assert(res.ExitCode == 0, "html+out exit 0");
                Assert(File.Exists(htmlPath), "HTML report written");
                Assert(File.Exists(outPath), "JSON out written");

                var html = File.ReadAllText(htmlPath, Encoding.UTF8);
                Assert(html.StartsWith("<!DOCTYPE html>", StringComparison.Ordinal), "valid HTML5 doctype");
                Assert(html.Contains("START Automacao"), "branding present");
                Assert(html.Contains("Discipline Coverage"), "coverage section present");
                Assert(html.Contains("id=\"findings-table\""), "filterable findings table present");
                Assert(html.Contains("bar-fill"), "progress bar present");

                // Zero external CDN / http(s) script or link tags
                Assert(!Regex.IsMatch(html, @"<(script|link)\b[^>]*\b(src|href)\s*=\s*[""']?\s*https?://", RegexOptions.IgnoreCase),
                    "HTML report must not reference any external http(s) script/link CDN");
                Assert(!Regex.IsMatch(html, @"https?://", RegexOptions.IgnoreCase),
                    "HTML report must be 100% offline with zero external http(s) URLs");

                // XSS payloads strictly escaped
                Assert(!html.Contains("<script>alert("), "raw <script> payload must be HTML-escaped");
                Assert(!html.Contains("<img src=x onerror="), "raw <img> XSS payload must be HTML-escaped");
                Assert(html.Contains("&lt;script&gt;alert("), "escaped script tag present in rendered HTML");
                Assert(html.Contains("&quot;&gt;&lt;img src=x onerror=alert(2)&gt;"), "escaped img tag present in rendered HTML");
            }
            finally { SafeDelete(root); }
            return Task.CompletedTask;
        }

        public static Task TestDryRunDoesNotWriteFilesAsync()
        {
            var root = CreateTempDir("dryrun");
            try
            {
                var env = MakeSandboxEnv(root);
                var basePath = Path.Combine(root, "base.io-manifest.json");
                var outPath = Path.Combine(root, "out.json");
                var htmlPath = Path.Combine(root, "out.html");

                File.WriteAllText(basePath, JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "tia", project = "DRY_TEST" },
                    signals = new[] { new { tag = "T1", address = "%I0.0", direction = "DI", dataType = "BOOL" } }
                }), new UTF8Encoding(false));

                var res = HubCommands.Audit(env, new[] { "--baseline", basePath, "--out", outPath, "--html", htmlPath, "--dry-run" });
                Assert(res.ExitCode == 0, "dry-run exit 0");
                Assert(!File.Exists(outPath), "dry-run must NOT write --out file");
                Assert(!File.Exists(htmlPath), "dry-run must NOT write --html file");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(res.Payload)))
                {
                    Assert(doc.RootElement.GetProperty("dryRun").GetBoolean(), "dryRun=true in payload");
                    Assert(doc.RootElement.GetProperty("outFile").GetString() == Path.GetFullPath(outPath), "planned outFile reported");
                    Assert(doc.RootElement.GetProperty("htmlFile").GetString() == Path.GetFullPath(htmlPath), "planned htmlFile reported");
                }
            }
            finally { SafeDelete(root); }
            return Task.CompletedTask;
        }

        public static Task TestInlineCapStrictlyUnder9000BytesAsync()
        {
            var root = CreateTempDir("cap");
            try
            {
                var env = MakeSandboxEnv(root);
                var basePath = Path.Combine(root, "big-tia.io-manifest.json");
                var emptyPath = Path.Combine(root, "empty-eplan.io-manifest.json");
                var outPath = Path.Combine(root, "full-audit.json");

                var signals = new List<object>();
                for (var i = 1; i <= 200; i++)
                {
                    signals.Add(new
                    {
                        tag = string.Format("PLANT_AREA01_CONVEYOR_MOTOR_SIGNAL_{0:D4}", i),
                        address = string.Format("%IX{0}.{1}", i / 8, i % 8),
                        direction = "DI",
                        dataType = "BOOL"
                    });
                }

                File.WriteAllText(basePath, JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "tia", project = "BIG_PLANT" },
                    signals
                }), new UTF8Encoding(false));

                File.WriteAllText(emptyPath, JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "eplan", project = "BIG_PLANT" },
                    signals = Array.Empty<object>()
                }), new UTF8Encoding(false));

                // Even if caller requests --max-findings 200, inline stdout MUST remain strictly <= 9000 UTF-8 bytes
                var res = HubCommands.Audit(env, new[] { "--baseline", basePath, "--compare", emptyPath, "--max-findings", "200", "--out", outPath });
                Assert(res.ExitCode == 0, "large audit exit 0");

                var inlineJson = HubCommands.Serialize(res.Payload);
                var inlineBytes = Encoding.UTF8.GetByteCount(inlineJson);
                Assert(inlineBytes <= 9000, "inline audit JSON must be <= 9000 B, got " + inlineBytes);

                using (var doc = JsonDocument.Parse(inlineJson))
                {
                    var r = doc.RootElement;
                    Assert(r.GetProperty("truncated").GetBoolean(), "inline output flagged truncated=true");
                    Assert(r.GetProperty("totalFindings").GetInt32() == 200, "totalFindings=200");
                    var shown = r.GetProperty("shownFindings").GetInt32();
                    Assert(shown > 0 && shown < 200, "shownFindings trimmed cleanly: " + shown);
                }

                // Meanwhile --out file has ALL 200 untruncated findings
                Assert(File.Exists(outPath), "full --out JSON created");
                using (var fullDoc = JsonDocument.Parse(File.ReadAllText(outPath, Encoding.UTF8)))
                {
                    Assert(!fullDoc.RootElement.GetProperty("truncated").GetBoolean(), "--out file truncated=false");
                    Assert(fullDoc.RootElement.GetProperty("findings").GetArrayLength() == 200, "--out file contains all 200 findings");
                }
            }
            finally { SafeDelete(root); }
            return Task.CompletedTask;
        }

        public static Task TestTwincatBaselinePriorityAndIgnitionAuditAsync()
        {
            var root = CreateTempDir("twincat-ignition");
            try
            {
                var env = MakeSandboxEnv(root);

                // Omit source.cli on twincat & ignition to verify both filename inference and BaselinePriority
                File.WriteAllText(Path.Combine(root, "twincat-plc.io-manifest.json"), JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    project = "TC3_LINE1",
                    signals = new object[]
                    {
                        new { tag = "GVL_IO.FIT_101", address = "%IX0.0", direction = "DI", dataType = "BOOL" },
                        new { tag = "GVL_IO.PUMP_01", address = "%QX0.1", direction = "DO", dataType = "BOOL" }
                    }
                }), new UTF8Encoding(false));

                File.WriteAllText(Path.Combine(root, "eplan.io-manifest.json"), JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "eplan", project = "PANEL_1" },
                    signals = new object[]
                    {
                        new { tag = "FIT_101", address = "I0.0", direction = "DI", dataType = "BOOL" },
                        new { tag = "PUMP_01", address = "Q0.1", direction = "DO", dataType = "BOOL" }
                    }
                }), new UTF8Encoding(false));

                File.WriteAllText(Path.Combine(root, "ignition-scada.io-manifest.json"), JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    project = "IGN_SCADA",
                    signals = new object[]
                    {
                        new { tag = "[default]Plant/FIT_101", scadaPath = "[default]Plant/FIT_101", direction = "IN", dataType = "Boolean" },
                        new { tag = "[default]Plant/PUMP_01", scadaPath = "[default]Plant/PUMP_01", direction = "OUT", dataType = "Boolean" }
                    }
                }), new UTF8Encoding(false));

                // 1. With eplan present (and no proj), eplan takes baseline priority ahead of twincat and ignition (proj > eplan > PLC > SCADA)
                var res0 = HubCommands.Audit(env, new[] { "--dir", root, "--strict" });
                Assert(res0.ExitCode == 0, "eplan baseline audit exit 0");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(res0.Payload)))
                {
                    var sum = doc.RootElement.GetProperty("summary");
                    Assert(sum.GetProperty("baselineDiscipline").GetString() == "eplan",
                        "expected eplan baseline ahead of twincat/ignition, got " + sum.GetProperty("baselineDiscipline").GetString());
                    Assert(sum.GetProperty("disciplinesCompared").GetInt32() == 2, "compared twincat + ignition");
                    Assert(sum.GetProperty("overallMatchPct").GetDouble() == 100.0, "100% match across twincat + ignition");
                    var discNames = doc.RootElement.GetProperty("disciplines").EnumerateArray()
                        .Select(d => d.GetProperty("discipline").GetString()).ToList();
                    Assert(discNames.Contains("twincat") && discNames.Contains("ignition"), "disciplines contain twincat and ignition");
                }

                // 2. Without proj/eplan/tia/codesys, twincat must beat ignition as PLC baseline
                File.Delete(Path.Combine(root, "eplan.io-manifest.json"));
                var res1 = HubCommands.Audit(env, new[] { "--dir", root, "--strict" });
                Assert(res1.ExitCode == 0, "twincat baseline audit exit 0");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(res1.Payload)))
                {
                    var sum = doc.RootElement.GetProperty("summary");
                    Assert(sum.GetProperty("baselineDiscipline").GetString() == "twincat",
                        "expected twincat baseline ahead of ignition, got " + sum.GetProperty("baselineDiscipline").GetString());
                    Assert(sum.GetProperty("disciplinesCompared").GetInt32() == 1, "compared ignition");
                    Assert(sum.GetProperty("overallMatchPct").GetDouble() == 100.0, "100% match across ignition");
                }

                // 3. Adding codesys must outrank twincat (proj > eplan > tia > codesys > twincat > elipse > ignition > cad)
                File.WriteAllText(Path.Combine(root, "codesys.io-manifest.json"), JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "codesys", project = "CS_LINE1" },
                    signals = new object[]
                    {
                        new { tag = "FIT_101", address = "%IX0.0", direction = "DI", dataType = "BOOL" },
                        new { tag = "PUMP_01", address = "%QX0.1", direction = "DO", dataType = "BOOL" }
                    }
                }), new UTF8Encoding(false));

                var res2 = HubCommands.Audit(env, new[] { "--dir", root, "--strict" });
                Assert(res2.ExitCode == 0, "codesys > twincat audit exit 0");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(res2.Payload)))
                {
                    var sum = doc.RootElement.GetProperty("summary");
                    Assert(sum.GetProperty("baselineDiscipline").GetString() == "codesys", "codesys outranks twincat");
                    Assert(sum.GetProperty("disciplinesCompared").GetInt32() == 2, "compared twincat + ignition");
                }
            }
            finally { SafeDelete(root); }
            return Task.CompletedTask;
        }
    }
}
