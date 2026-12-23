using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml.Linq;
using Start.Cli;
using Start.Cli.Commands;

namespace Start.Cli.Tests
{
    internal static class Wave8Tests
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly XNamespace MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private static readonly XNamespace Tc6Ns = "http://www.plcopen.org/xml/tc6_0200";

        private static void Assert(bool cond, string msg)
        {
            if (!cond) throw new Exception("Assertion failed: " + msg);
        }

        private static string CreateTempDir(string prefix)
        {
            var dir = Path.Combine(Path.GetTempPath(), "codyte-w8-test-" + prefix + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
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

        public static Task TestAuditXlsxWorkbookAndProjBaselinePriorityAsync()
        {
            var root = CreateTempDir("xlsx");
            try
            {
                var env = MakeSandboxEnv(root);
                var xlsxPath = Path.Combine(root, "reports", "fat-audit.xlsx");

                // Seed proj (Client Spec), eplan, tia, and ignition manifests to prove proj > eplan > tia > ignition
                File.WriteAllText(Path.Combine(root, "proj.io-manifest.json"), JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "proj", version = "0.5.0", project = "PLANT_SPEC_REV3" },
                    signals = new object[]
                    {
                        new { tag = "FIT_101", address = "%IX0.0", direction = "DI", dataType = "BOOL", description = "Inlet flow switch\u0007 clean" },
                        new { tag = "PUMP_01_CMD", address = "%QX0.1", direction = "DO", dataType = "BOOL", description = "Main pump start" },
                        new { tag = "TT_201", address = "%IW64", direction = "AI", dataType = "REAL", description = "Reactor temp" }
                    }
                }), Utf8NoBom);

                File.WriteAllText(Path.Combine(root, "eplan.io-manifest.json"), JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "eplan", version = "0.4.0", project = "PANEL_01" },
                    signals = new object[]
                    {
                        new { tag = "FIT_101", address = "I0.0", direction = "DI", dataType = "BOOL", description = "Flow switch" },
                        new { tag = "PUMP_01_CMD", address = "%Q0.9", direction = "DO", dataType = "BOOL" }, // address-mismatch
                        new { tag = "ORPHAN_LAMP", address = "%Q2.0", direction = "DO", dataType = "BOOL", description = "Extra pilot lamp" } // orphan + TT_201 missing
                    }
                }), Utf8NoBom);

                File.WriteAllText(Path.Combine(root, "tia.io-manifest.json"), JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "tia", version = "3.22.0", project = "PLC_MAIN" },
                    signals = new object[]
                    {
                        new { tag = "FIT_101", address = "%IX0.0", direction = "DI", dataType = "BOOL" },
                        new { tag = "PUMP_01_CMD", address = "%QX0.1", direction = "DO", dataType = "BOOL" },
                        new { tag = "TT_201", address = "%IW64", direction = "AI", dataType = "REAL" }
                    }
                }), Utf8NoBom);

                // 1. Dry-run must NOT write --xlsx file
                var dryRes = HubCommands.Audit(env, new[] { "--dir", root, "--xlsx", xlsxPath, "--dry-run" });
                Assert(dryRes.ExitCode == 0, "audit --xlsx --dry-run exit 0");
                Assert(!File.Exists(xlsxPath), "dry-run must NOT write --xlsx file");
                var dryJson = HubCommands.Serialize(dryRes.Payload);
                Assert(Utf8NoBom.GetByteCount(dryJson) <= 9000, "audit --xlsx dry-run stdout <= 9000 B");
                using (var dryDoc = JsonDocument.Parse(dryJson))
                {
                    Assert(dryDoc.RootElement.GetProperty("summary").GetProperty("baselineDiscipline").GetString() == "proj",
                        "proj must take top baseline priority ahead of eplan and tia");
                    Assert(dryDoc.RootElement.GetProperty("xlsxFile").GetString() == Path.GetFullPath(xlsxPath),
                        "planned xlsxFile must be reported in dry-run");
                }

                // 2. Real run writes valid 4-tab OpenXML workbook
                var res = HubCommands.Audit(env, new[] { "--dir", root, "--xlsx", xlsxPath });
                Assert(res.ExitCode == 0, "audit --xlsx exit 0");
                Assert(File.Exists(xlsxPath), "XLSX file written");
                var inlineJson = HubCommands.Serialize(res.Payload);
                Assert(Utf8NoBom.GetByteCount(inlineJson) <= 9000, "audit --xlsx stdout <= 9000 B, got " + Utf8NoBom.GetByteCount(inlineJson));

                using (var zip = ZipFile.OpenRead(xlsxPath))
                {
                    var requiredEntries = new[]
                    {
                        "[Content_Types].xml",
                        "_rels/.rels",
                        "xl/workbook.xml",
                        "xl/_rels/workbook.xml.rels",
                        "xl/styles.xml",
                        "xl/worksheets/sheet1.xml",
                        "xl/worksheets/sheet2.xml",
                        "xl/worksheets/sheet3.xml",
                        "xl/worksheets/sheet4.xml"
                    };

                    foreach (var req in requiredEntries)
                    {
                        var entry = zip.GetEntry(req);
                        Assert(entry != null, "XLSX ZIP missing required OpenXML entry: " + req);
                        using (var s = entry.Open())
                        {
                            var doc = XDocument.Load(s);
                            Assert(doc.Root != null, "Invalid XML root in " + req);
                        }
                    }

                    // Verify workbook declares all 4 sheets with legal Excel names
                    XDocument wbDoc;
                    using (var s = zip.GetEntry("xl/workbook.xml").Open())
                        wbDoc = XDocument.Load(s);
                    var sheetNames = wbDoc.Descendants(MainNs + "sheet").Select(e => (string)e.Attribute("name")).ToList();
                    Assert(sheetNames.Count == 4, "expected 4 workbook sheets, got " + sheetNames.Count);
                    Assert(sheetNames[0] == "Resumo FAT", "sheet 1 must be Resumo FAT");
                    Assert(sheetNames[1] == "Divergências", "sheet 2 must be Divergências");
                    Assert(sheetNames[2] == "Matriz IO", "sheet 3 must be Matriz IO");
                    Assert(sheetNames[3] == "Checklist Loop Test", "sheet 4 must be Checklist Loop Test");
                    foreach (var name in sheetNames)
                    {
                        Assert(name.Length <= 31, "Excel sheet name <= 31 chars: " + name);
                        Assert(name.IndexOfAny(new[] { '/', '\\', '?', '*', ':', '[', ']' }) < 0, "Excel sheet name has no forbidden chars: " + name);
                    }

                    // Sheet 1: Resumo FAT
                    var s1Text = ReadSheetAllText(zip, "xl/worksheets/sheet1.xml");
                    Assert(s1Text.Contains("PLANT_SPEC_REV3") && s1Text.Contains("proj") && s1Text.Contains("eplan") && s1Text.Contains("tia"),
                        "Resumo FAT must contain project, baseline, and compared disciplines");

                    // Sheet 2: Divergências
                    var s2Text = ReadSheetAllText(zip, "xl/worksheets/sheet2.xml");
                    Assert(s2Text.Contains("missing-in-discipline") && s2Text.Contains("address-mismatch") && s2Text.Contains("orphan-in-discipline"),
                        "Divergências must include all detected findings");
                    Assert(s2Text.Contains("Ação Recomendada"), "Divergências must include Ação Recomendada column");

                    // Sheet 3: Matriz IO
                    var s3Text = ReadSheetAllText(zip, "xl/worksheets/sheet3.xml");
                    Assert(s3Text.Contains("FIT_101") && s3Text.Contains("AUSENTE") && s3Text.Contains("ÓRFÃO") && s3Text.Contains("OK"),
                        "Matriz IO must include tags and per-discipline status cells");

                    // Sheet 4: Checklist Loop Test
                    var s4Doc = LoadEntryXml(zip, "xl/worksheets/sheet4.xml");
                    var s4Rows = s4Doc.Descendants(MainNs + "row").ToList();
                    Assert(s4Rows.Count == 4, "Checklist Loop Test must have 1 header + 3 baseline signal rows, got " + s4Rows.Count);
                    var s4Text = ReadSheetAllText(zip, "xl/worksheets/sheet4.xml");
                    Assert(s4Text.Contains("[PENDENTE]") && s4Text.Contains("Inspetor") && s4Text.Contains("Data/Hora") && s4Text.Contains("Observações"),
                        "Checklist Loop Test must contain field commissioning columns and [PENDENTE]");
                }
            }
            finally { SafeDelete(root); }
            return Task.CompletedTask;
        }

        public static Task TestConvertDryRunAndAll5TargetsAsync()
        {
            var root = CreateTempDir("convert");
            try
            {
                var env = MakeSandboxEnv(root);
                var manifestPath = Path.Combine(root, "source.io-manifest.json");
                File.WriteAllText(manifestPath, JsonSerializer.Serialize(new
                {
                    ok = true,
                    verb = "io-manifest",
                    data = new
                    {
                        schema = "io-manifest/v1",
                        source = new { cli = "tia", version = "3.22.0", project = "SKID_REACTOR" },
                        signals = new object[]
                        {
                            new { tag = "GVL_IO.FIT_101", address = "%IX0.0", direction = "DI", dataType = "BOOL", description = "Inlet flow, sensor \"A\"" },
                            new { tag = "PUMP-01 CMD", address = "%QX0.1", direction = "DO", dataType = "Boolean", description = "Main pump start" },
                            new { tag = "101_TEMP", address = "%IW64", direction = "AI", dataType = "FLOAT32", description = "Temp transmitter" },
                            new { tag = "IF", address = "%QW66", direction = "AO", dataType = "INT16", description = "Reserved keyword test" },
                            new { tag = "MEM_COUNT", address = "", direction = "MEM", dataType = "DINT", description = "Cycle counter" }
                        }
                    }
                }), Utf8NoBom);

                // Negative arg guards
                Assert(HubCommands.Convert(env, new[] { "--to", "twincat", "--out", root }).ExitCode == 2, "missing --from returns 2");
                Assert(HubCommands.Convert(env, new[] { "--from", manifestPath, "--to", "invalid", "--out", root }).ExitCode == 2, "invalid --to returns 2");
                Assert(HubCommands.Convert(env, new[] { "--from", manifestPath, "--to", "twincat" }).ExitCode == 2, "missing --out returns 2");

                // 1. Dry-run writes ZERO files and does not create output directory
                var dryDir = Path.Combine(root, "dry-out");
                var dryRes = HubCommands.Convert(env, new[] { "--from", manifestPath, "--to", "twincat", "--out", dryDir });
                Assert(dryRes.ExitCode == 0, "convert dry-run exit 0");
                Assert(!Directory.Exists(dryDir), "convert dry-run must NOT create output dir");
                var dryJson = HubCommands.Serialize(dryRes.Payload);
                Assert(Utf8NoBom.GetByteCount(dryJson) <= 9000, "convert dry-run stdout <= 9000 B");
                using (var d = JsonDocument.Parse(dryJson))
                {
                    Assert(d.RootElement.GetProperty("dryRun").GetBoolean(), "dryRun=true");
                    Assert(!d.RootElement.GetProperty("written").GetBoolean(), "written=false");
                    Assert(d.RootElement.GetProperty("warningCount").GetInt32() >= 3, "sanitization warnings reported");
                    Assert(dryJson.Contains("--apply"), "dry-run includes --apply hint");
                }

                // 2. TwinCAT (.TcGVL XML)
                var tcDir = Path.Combine(root, "out-twincat");
                var tcRes = HubCommands.Convert(env, new[] { "--from", manifestPath, "--to", "twincat", "--out", tcDir, "--apply" });
                Assert(tcRes.ExitCode == 0, "convert twincat --apply exit 0");
                Assert(Utf8NoBom.GetByteCount(HubCommands.Serialize(tcRes.Payload)) <= 9000, "convert twincat stdout <= 9000 B");
                var tcFile = Path.Combine(tcDir, "GVL_IO.TcGVL");
                Assert(File.Exists(tcFile), "GVL_IO.TcGVL written");
                var tcDoc = XDocument.Load(tcFile);
                Assert(tcDoc.Root != null && tcDoc.Root.Name.LocalName == "TcPlcObject", "valid TcPlcObject root");
                var gvlEl = tcDoc.Descendants("GVL").FirstOrDefault();
                Assert(gvlEl != null && (string)gvlEl.Attribute("Name") == "GVL_IO", "GVL Name=GVL_IO");
                var decl = gvlEl.Element("Declaration")?.Value ?? string.Empty;
                Assert(decl.Contains("{attribute 'qualified_only'}") && decl.Contains("VAR_GLOBAL") && decl.Contains("END_VAR"), "valid TwinCAT GVL declaration");
                Assert(decl.Contains("FIT_101 AT %I* : BOOL;"), "TwinCAT DI binding AT %I*");
                Assert(decl.Contains("PUMP_01_CMD AT %Q* : BOOL;"), "TwinCAT sanitized DO binding AT %Q*");
                Assert(decl.Contains("SIG_101_TEMP AT %I* : REAL;"), "TwinCAT leading-digit identifier sanitized");
                Assert(decl.Contains("IF_SIG AT %Q* : INT;"), "TwinCAT IEC reserved keyword sanitized");

                // 3. Ignition (tags.json)
                var ignDir = Path.Combine(root, "out-ignition");
                var ignRes = HubCommands.Convert(env, new[] { "--from", manifestPath, "--to", "ignition", "--out", ignDir, "--apply" });
                Assert(ignRes.ExitCode == 0, "convert ignition --apply exit 0");
                Assert(Utf8NoBom.GetByteCount(HubCommands.Serialize(ignRes.Payload)) <= 9000, "convert ignition stdout <= 9000 B");
                var ignFile = Path.Combine(ignDir, "tags.json");
                Assert(File.Exists(ignFile), "tags.json written");
                using (var ignDoc = JsonDocument.Parse(File.ReadAllText(ignFile, Utf8NoBom)))
                {
                    Assert(ignDoc.RootElement.GetProperty("tagType").GetString() == "Provider", "Ignition root Provider");
                    var folder = ignDoc.RootElement.GetProperty("tags")[0];
                    Assert(folder.GetProperty("tagType").GetString() == "Folder", "Ignition Folder wrapper");
                    var atomicTags = folder.GetProperty("tags").EnumerateArray().ToList();
                    Assert(atomicTags.Count == 5, "Ignition 5 AtomicTags");
                    Assert(atomicTags[0].GetProperty("tagType").GetString() == "AtomicTag", "AtomicTag tagType");
                    Assert(atomicTags[0].GetProperty("dataType").GetString() == "Boolean", "BOOL -> Boolean");
                    Assert(atomicTags[0].GetProperty("opcItemPath").GetString().Contains("%IX0.0"), "opcItemPath contains address");
                    Assert(atomicTags[2].GetProperty("dataType").GetString() == "Float4", "REAL -> Float4");
                    Assert(atomicTags[4].GetProperty("valueSource").GetString() == "memory", "MEM without addr -> memory");
                }

                // 4. CODESYS (PLCopen TC6 GVL_IO.xml)
                var csDir = Path.Combine(root, "out-codesys");
                var csRes = HubCommands.Convert(env, new[] { "--from", manifestPath, "--to", "codesys", "--out", csDir, "--apply" });
                Assert(csRes.ExitCode == 0, "convert codesys --apply exit 0");
                Assert(Utf8NoBom.GetByteCount(HubCommands.Serialize(csRes.Payload)) <= 9000, "convert codesys stdout <= 9000 B");
                var csFile = Path.Combine(csDir, "GVL_IO.xml");
                Assert(File.Exists(csFile), "GVL_IO.xml written");
                var csDoc = XDocument.Load(csFile);
                Assert(csDoc.Root != null && csDoc.Root.Name == Tc6Ns + "project", "valid PLCopen TC6 project root");
                var tc6Vars = csDoc.Descendants(Tc6Ns + "globalVars").Elements(Tc6Ns + "variable").ToList();
                Assert(tc6Vars.Count == 5, "CODESYS 5 globalVars variables");
                Assert((string)tc6Vars[0].Attribute("name") == "FIT_101" && (string)tc6Vars[0].Attribute("address") == "%IX0.0", "CODESYS variable name+address");
                Assert(tc6Vars[0].Element(Tc6Ns + "type")?.Element(Tc6Ns + "BOOL") != null, "CODESYS BOOL type element");

                // 5. TIA Portal CSV
                var tiaDir = Path.Combine(root, "out-tia");
                var tiaRes = HubCommands.Convert(env, new[] { "--from", manifestPath, "--to", "tia", "--out", tiaDir, "--apply" });
                Assert(tiaRes.ExitCode == 0, "convert tia --apply exit 0");
                Assert(Utf8NoBom.GetByteCount(HubCommands.Serialize(tiaRes.Payload)) <= 9000, "convert tia stdout <= 9000 B");
                var tiaLines = File.ReadAllLines(Path.Combine(tiaDir, "PLC_Tags.csv"), Utf8NoBom);
                Assert(tiaLines.Length == 6, "TIA CSV header + 5 rows");
                Assert(tiaLines[0] == "Name,Path,Data Type,Logical Address,Comment,Hmi Visible,Hmi Accessible,Hmi Writeable", "exact TIA CSV header");
                Assert(tiaLines[1].Contains("\"Inlet flow, sensor \"\"A\"\"\"") && tiaLines[1].EndsWith(",True,True,False"), "TIA CSV quoting and input writeable=False");
                Assert(tiaLines[2].EndsWith(",True,True,True"), "TIA CSV output writeable=True");

                // 6. Elipse E3 CSV
                var elipseDir = Path.Combine(root, "out-elipse");
                var elipseRes = HubCommands.Convert(env, new[] { "--from", manifestPath, "--to", "elipse", "--out", elipseDir, "--apply" });
                Assert(elipseRes.ExitCode == 0, "convert elipse --apply exit 0");
                Assert(Utf8NoBom.GetByteCount(HubCommands.Serialize(elipseRes.Payload)) <= 9000, "convert elipse stdout <= 9000 B");
                var elipseLines = File.ReadAllLines(Path.Combine(elipseDir, "Elipse_Tags.csv"), Utf8NoBom);
                Assert(elipseLines.Length == 6, "Elipse CSV header + 5 rows");
                Assert(elipseLines[0] == "Name,Type,Address,Direction,Description", "exact Elipse CSV header");
                Assert(elipseLines[1].StartsWith("FIT_101,Bit,%IX0.0,DI,", StringComparison.Ordinal), "Elipse row 1 mapped cleanly");

                // 7. Large manifest (250 signals) convert inline stdout strictly <= 9000 B
                var bigPath = Path.Combine(root, "big.io-manifest.json");
                var bigSignals = Enumerable.Range(1, 250).Select(i => new
                {
                    tag = string.Format("AREA01-MOTOR-{0:D4} CMD", i),
                    address = string.Format("%QX{0}.{1}", i / 8, i % 8),
                    direction = "DO",
                    dataType = "BOOL",
                    description = "Long motor command description for motor number " + i
                }).ToList();
                File.WriteAllText(bigPath, JsonSerializer.Serialize(new { schema = "io-manifest/v1", source = new { cli = "tia", project = "BIG" }, signals = bigSignals }), Utf8NoBom);
                var bigRes = HubCommands.Convert(env, new[] { "--from", bigPath, "--to", "twincat", "--out", Path.Combine(root, "big-out") });
                Assert(bigRes.ExitCode == 0, "big convert dry-run exit 0");
                var bigBytes = Utf8NoBom.GetByteCount(HubCommands.Serialize(bigRes.Payload));
                Assert(bigBytes <= 9000, "big convert stdout must be <= 9000 B, got " + bigBytes);
            }
            finally { SafeDelete(root); }
            return Task.CompletedTask;
        }

        public static Task TestRecipesListAndAll10Under2000BytesAsync()
        {
            var expectedIds = new[]
            {
                "pre-fat-audit", "loop-test-pack", "rev-diff-report", "plc-to-scada-sync", "cross-vendor-migrate",
                "alarm-safety-audit", "bom-consolidate", "spec-to-plc-verify", "as-built-pack", "airgapped-install"
            };

            // Both bare `recipe` and `recipe list --json` work and stay <= 2,500 B
            foreach (var args in new[] { Array.Empty<string>(), new[] { "list" }, new[] { "list", "--json" } })
            {
                var listOut = HubCommands.Recipe(args);
                Assert(listOut.ExitCode == 0, "recipe list exit 0");
                var listJson = HubCommands.Serialize(listOut.Payload);
                var listBytes = Utf8NoBom.GetByteCount(listJson);
                Assert(listBytes <= RecipeCommand.MaxListUtf8Bytes, "recipe list must be <= 2500 B, got " + listBytes);
                using (var doc = JsonDocument.Parse(listJson))
                {
                    Assert(doc.RootElement.GetProperty("ok").GetBoolean(), "recipe list ok=true");
                    Assert(doc.RootElement.GetProperty("count").GetInt32() == 10, "exactly 10 recipes");
                    var ids = doc.RootElement.GetProperty("recipes").EnumerateArray().Select(e => e.GetProperty("id").GetString()).ToList();
                    foreach (var exp in expectedIds)
                        Assert(ids.Contains(exp), "recipe list missing id: " + exp);
                }
            }

            // Every individual recipe <= 2,000 B UTF-8 with full fields
            foreach (var id in expectedIds)
            {
                var res = HubCommands.Recipe(new[] { id, "--json" });
                Assert(res.ExitCode == 0, "recipe " + id + " exit 0");
                var json = HubCommands.Serialize(res.Payload);
                var bytes = Utf8NoBom.GetByteCount(json);
                Assert(bytes <= RecipeCommand.MaxRecipeUtf8Bytes, "recipe '" + id + "' must be <= 2000 B, got " + bytes);
                using (var doc = JsonDocument.Parse(json))
                {
                    var r = doc.RootElement;
                    Assert(r.GetProperty("ok").GetBoolean(), id + " ok=true");
                    Assert(r.GetProperty("id").GetString() == id, id + " id matches");
                    Assert(!string.IsNullOrWhiteSpace(r.GetProperty("title").GetString()), id + " title non-empty");
                    Assert(r.GetProperty("clis").GetArrayLength() >= 1, id + " clis non-empty");
                    Assert(r.GetProperty("steps").GetArrayLength() >= 3, id + " steps >= 3");
                    Assert(r.GetProperty("deliverables").GetArrayLength() >= 1, id + " deliverables non-empty");
                    Assert(r.GetProperty("pitfalls").GetArrayLength() >= 1, id + " pitfalls non-empty");
                }
            }

            // D3: ensure proj io-manifest recipe steps use valid positional source + --apply (never --db)
            foreach (var checkId in new[] { "pre-fat-audit", "spec-to-plc-verify" })
            {
                var rJson = HubCommands.Serialize(HubCommands.Recipe(new[] { checkId, "--json" }).Payload);
                Assert(!rJson.Contains("proj io-manifest --db"), checkId + " must not use invalid 'proj io-manifest --db'");
                Assert(rJson.Contains("proj io-manifest ./io-list.xlsx") && rJson.Contains("--apply"), checkId + " must use valid proj io-manifest syntax with --apply");
            }

            // Unknown recipe returns exit 2
            var bad = HubCommands.Recipe(new[] { "nonexistent-recipe" });
            Assert(bad.ExitCode == 2, "unknown recipe returns exit 2");
            return Task.CompletedTask;
        }

        public static async Task TestSubcommandHelpFlagsRouteToSchemaAsync()
        {
            var root = CreateTempDir("help-route");
            try
            {
                var env = MakeSandboxEnv(root);
                foreach (var verb in new[] { "audit", "convert", "recipe", "detect", "proj", "mcp", "install" })
                {
                    foreach (var flag in new[] { "--help", "-h" })
                    {
                        var res = await Start.Cli.Program.RunAsync(env, new[] { verb, flag });
                        Assert(res.ExitCode == 0, verb + " " + flag + " must exit 0, got " + res.ExitCode);
                        var json = HubCommands.Serialize(res.Payload);
                        Assert(Utf8NoBom.GetByteCount(json) < 2048, verb + " " + flag + " schema < 2 KB");
                        using (var doc = JsonDocument.Parse(json))
                        {
                            Assert(doc.RootElement.GetProperty("ok").GetBoolean(), verb + " " + flag + " ok=true");
                            Assert(doc.RootElement.GetProperty("verb").GetString() == verb, verb + " " + flag + " echoes verb");
                            Assert(doc.RootElement.GetProperty("schema").GetString() == "start-cli/verb-schema/v1", verb + " " + flag + " returns schema");
                        }
                    }
                }
            }
            finally { SafeDelete(root); }
        }

        public static Task TestCanonicalTagParityAndWildcardAddressesAsync()
        {
            var root = CreateTempDir("d2-parity");
            try
            {
                var env = MakeSandboxEnv(root);
                var projPath = Path.Combine(root, "proj.io-manifest.json");
                var tcPath = Path.Combine(root, "twincat.io-manifest.json");
                var ignPath = Path.Combine(root, "ignition.io-manifest.json");

                File.WriteAllText(projPath, JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "proj", version = "0.5.0", project = "UNIT_100" },
                    signals = new object[]
                    {
                        new { tag = "FIT-101", address = "%IX0.0", direction = "DI", dataType = "BOOL" },
                        new { tag = "FIT-102", address = "%IX0.1", direction = "DI", dataType = "BOOL" },
                        new { tag = "PT-201", address = "%IW64", direction = "AI", dataType = "REAL" },
                        new { tag = "LT-301", address = "%IW68", direction = "AI", dataType = "REAL" },
                        new { tag = "XV-401", address = "%QX0.0", direction = "DO", dataType = "BOOL" },
                        new { tag = "PUMP-01-CMD", address = "%QX0.1", direction = "DO", dataType = "BOOL" },
                        new { tag = "PUMP-01-RUN", address = "%IX0.2", direction = "DI", dataType = "BOOL" },
                        new { tag = "TT-201", address = "%IW72", direction = "AI", dataType = "INT" },
                        new { tag = "FCV-101-SP", address = "%QW64", direction = "AO", dataType = "REAL" },
                        new { tag = "LS-501", address = "%IX0.3", direction = "DI", dataType = "BOOL" },
                        new { tag = "ESTOP-01", address = "%IX0.4", direction = "DI", dataType = "BOOL" },
                        new { tag = "ALM-HORN", address = "%QX0.2", direction = "DO", dataType = "BOOL" }
                    }
                }), Utf8NoBom);

                // TwinCAT uses GVL/Program qualifiers, underscores instead of hyphens, and symbolic wildcards (%I*, %Q*)
                File.WriteAllText(tcPath, JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "twincat", version = "0.3.0", project = "UNIT_100" },
                    signals = new object[]
                    {
                        new { tag = "GVL_IO.FIT_101", address = "%I*", direction = "DI", dataType = "BOOL" },
                        new { tag = "GVL_CUSTOM.FIT_102", address = "%i*", direction = "DI", dataType = "BOOL" },
                        new { tag = "Program:Main.PT_201", address = "%I*", direction = "AI", dataType = "REAL" },
                        new { tag = "IO/LT_301", address = "%I*", direction = "AI", dataType = "REAL" },
                        new { tag = "GVL_IO.XV_401", address = "%Q*", direction = "DO", dataType = "BOOL" },
                        new { tag = "GVL_IO.PUMP_01_CMD", address = "%q*", direction = "DO", dataType = "BOOL" },
                        new { tag = "GVL_IO.PUMP_01_RUN", address = "%I*", direction = "DI", dataType = "BOOL" },
                        new { tag = "GVL_IO.TT_201", address = "%I*", direction = "AI", dataType = "INT" },
                        new { tag = "GVL_IO.FCV_101_SP", address = "%Q*", direction = "AO", dataType = "REAL" },
                        new { tag = "GVL_IO.LS_501", address = "%I*", direction = "DI", dataType = "BOOL" },
                        new { tag = "GVL_IO.ESTOP_01", address = "%I*", direction = "DI", dataType = "BOOL" },
                        new { tag = "GVL_IO.ALM_HORN", address = "%Q*", direction = "DO", dataType = "BOOL" }
                    }
                }), Utf8NoBom);

                // Ignition uses [provider]Folder/Leaf naming + concrete addresses + IN/OUT
                File.WriteAllText(ignPath, JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "ignition", version = "0.2.0", project = "UNIT_100" },
                    signals = new object[]
                    {
                        new { tag = "[default]UNIT_100/FIT_101", address = "%IX0.0", direction = "IN", dataType = "Boolean" },
                        new { tag = "[default]UNIT_100/FIT_102", address = "%IX0.1", direction = "IN", dataType = "Boolean" },
                        new { tag = "[default]UNIT_100/PT_201", address = "%IW64", direction = "IN", dataType = "Float4" },
                        new { tag = "[default]UNIT_100/LT_301", address = "%IW68", direction = "IN", dataType = "Float4" },
                        new { tag = "[default]UNIT_100/XV_401", address = "%QX0.0", direction = "OUT", dataType = "Boolean" },
                        new { tag = "[default]UNIT_100/PUMP_01_CMD", address = "%QX0.1", direction = "OUT", dataType = "Boolean" },
                        new { tag = "[default]UNIT_100/PUMP_01_RUN", address = "%IX0.2", direction = "IN", dataType = "Boolean" },
                        new { tag = "[default]UNIT_100/TT_201", address = "%IW72", direction = "IN", dataType = "Int2" },
                        new { tag = "[default]UNIT_100/FCV_101_SP", address = "%QW64", direction = "OUT", dataType = "Float4" },
                        new { tag = "[default]UNIT_100/LS_501", address = "%IX0.3", direction = "IN", dataType = "Boolean" },
                        new { tag = "[default]UNIT_100/ESTOP_01", address = "%IX0.4", direction = "IN", dataType = "Boolean" },
                        new { tag = "[default]UNIT_100/ALM_HORN", address = "%QX0.2", direction = "OUT", dataType = "Boolean" }
                    }
                }), Utf8NoBom);

                // Clean 100% parity with --strict -> exit 0, 0 errors, 0 warnings
                var cleanRes = HubCommands.Audit(env, new[] { "--dir", root, "--strict" });
                Assert(cleanRes.ExitCode == 0, "D2 canonical+wildcard audit --strict must exit 0");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(cleanRes.Payload)))
                {
                    var sum = doc.RootElement.GetProperty("summary");
                    Assert(sum.GetProperty("baselineDiscipline").GetString() == "proj", "baseline=proj");
                    Assert(sum.GetProperty("overallMatchPct").GetDouble() == 100.0, "overallMatchPct must be 100.0, got " + sum.GetProperty("overallMatchPct").GetDouble());
                    Assert(sum.GetProperty("errorCount").GetInt32() == 0, "0 errors");
                    Assert(sum.GetProperty("warningCount").GetInt32() == 0, "0 warnings (no false wildcard duplicate-address)");
                }

                // Seed real divergences (missing tag, direction mismatch, concrete address mismatch, concrete duplicate address) -> MUST fail --strict
                var badTarget = Path.Combine(root, "tia-bad.io-manifest.json");
                File.WriteAllText(badTarget, JsonSerializer.Serialize(new
                {
                    schema = "io-manifest/v1",
                    source = new { cli = "tia", project = "UNIT_100" },
                    signals = new object[]
                    {
                        new { tag = "FIT_101", address = "%IX9.9", direction = "DI", dataType = "BOOL" }, // concrete address-mismatch
                        new { tag = "FIT_102", address = "%IX0.1", direction = "DO", dataType = "BOOL" }, // direction-mismatch
                        new { tag = "PT_201", address = "%IW64", direction = "AI", dataType = "REAL" },
                        new { tag = "LT_301", address = "%IW64", direction = "AI", dataType = "REAL" }   // concrete duplicate-address + 8 missing
                    }
                }), Utf8NoBom);

                var badRes = HubCommands.Audit(env, new[] { "--baseline", projPath, "--compare", badTarget, "--strict" });
                Assert(badRes.ExitCode == 1, "seeded real divergences must fail --strict with exit 1");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(badRes.Payload)))
                {
                    var rules = doc.RootElement.GetProperty("findings").EnumerateArray().Select(f => f.GetProperty("rule").GetString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    Assert(rules.Contains("missing-in-discipline"), "flags missing-in-discipline");
                    Assert(rules.Contains("direction-mismatch"), "flags direction-mismatch");
                    Assert(rules.Contains("address-mismatch"), "flags concrete address-mismatch");
                    Assert(rules.Contains("duplicate-address"), "flags concrete duplicate-address");
                }
            }
            finally { SafeDelete(root); }
            return Task.CompletedTask;
        }

        public static Task TestSingleSourceVersionMatchesCsprojAsync()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            string csprojPath = null;
            while (dir != null)
            {
                var candidate = Path.Combine(dir.FullName, "src", "Start.Cli", "Start.Cli.csproj");
                if (File.Exists(candidate))
                {
                    csprojPath = candidate;
                    break;
                }
                dir = dir.Parent;
            }
            Assert(csprojPath != null, "Located src/Start.Cli/Start.Cli.csproj");
            var doc = XDocument.Load(csprojPath);
            var csprojVersion = doc.Descendants("Version").FirstOrDefault()?.Value?.Trim();
            Assert(!string.IsNullOrWhiteSpace(csprojVersion), "Start.Cli.csproj <Version> is non-empty");
            Assert(Catalog.HubVersion == csprojVersion, "Catalog.HubVersion (" + Catalog.HubVersion + ") must equal Start.Cli.csproj <Version> (" + csprojVersion + ")");
            return Task.CompletedTask;
        }

        private static XDocument LoadEntryXml(ZipArchive zip, string entryName)
        {
            using (var s = zip.GetEntry(entryName).Open())
                return XDocument.Load(s);
        }

        private static string ReadSheetAllText(ZipArchive zip, string entryName)
        {
            var doc = LoadEntryXml(zip, entryName);
            return string.Join(" | ", doc.Descendants().Where(e => e.Name == MainNs + "t" || e.Name == MainNs + "v").Select(e => e.Value));
        }
    }
}
