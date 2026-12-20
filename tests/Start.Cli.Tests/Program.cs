using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Start.Cli;
using Start.Cli.Kit;

namespace Start.Cli.Tests
{
    internal sealed class MockHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;
        public MockHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) => _handler = handler;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_handler(request));
    }

    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        public static async Task<int> Main()
        {
            await RunAsync("HelpJson_Under9500Bytes_AndSchemaUnder2KB", TestHelpAndSchemasAsync);
            await RunAsync("SkillsInfo_ContainsEmpiricalRoiProof", TestSkillsInfoRoiAsync);
            await RunAsync("Detect_IsolatedSandbox_ReturnsZeroAndNextHints", TestDetectSandboxAsync);
            await RunAsync("Install_DryRun_DoesNotMutateFilesystem", TestInstallDryRunAsync);
            await RunAsync("Install_Apply_VerifiesSha256_ExtractsAndCreatesShim", TestInstallApplyAndShaGuardAsync);
            await RunAsync("Install_RejectsZipSlip", TestZipSlipGuardAsync);
            await RunAsync("Trial_LoopbackRfc8252_AcceptsValidState_RejectsWrongState", TestTrialLoopbackAsync);
            await RunAsync("License_FileAndPickup_DryRunAndApply_AndNegativeGuards", TestLicenseFileAndPickupAsync);
            await RunAsync("Skills_InstallAndSync_NonDestructive", TestSkillsInstallAndSyncAsync);
            await RunAsync("Proj_NotInstalled_ReturnsActionableNext", TestProjNotInstalledAsync);
            await RunAsync("Doctor_ReportsInstalledAndLicensedState", TestDoctorAsync);

            Console.WriteLine(string.Format("Start.Cli.Tests: {0} passed, {1} failed", _passed, _failed));
            return _failed == 0 ? 0 : 1;
        }

        private static async Task RunAsync(string name, Func<Task> body)
        {
            try
            {
                await body().ConfigureAwait(false);
                _passed++;
                Console.WriteLine("PASS " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("FAIL " + name + ": " + ex.Message);
            }
        }

        private static void Assert(bool cond, string msg)
        {
            if (!cond) throw new InvalidOperationException(msg);
        }

        private static HubEnvironment CreateSandbox(out string root, HttpMessageHandler handler = null)
        {
            var localRoot = Path.Combine(Path.GetTempPath(), "start-cli-test-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            root = localRoot;
            Directory.CreateDirectory(localRoot);
            Directory.CreateDirectory(Path.Combine(localRoot, "profile", ".gemini"));
            Directory.CreateDirectory(Path.Combine(localRoot, "profile", ".claude"));
            return new HubEnvironment
            {
                SiteBaseUrl = "https://mock.start.test",
                InstallRoot = Path.Combine(localRoot, "START-CLI"),
                LocalBinDir = Path.Combine(localRoot, "bin"),
                UserProfileDir = Path.Combine(localRoot, "profile"),
                ScratchDir = Path.Combine(localRoot, "scratch"),
                ProgramFilesRoots = new[] { Path.Combine(localRoot, "pf") },
                GetEnv = k => k == "PATH" ? Path.Combine(localRoot, "bin") : null,
                Http = handler != null ? new HttpClient(handler) : new HttpClient(),
                OpenBrowser = _ => { },
                RunProcess = (exe, a, wd) => new ProcessResult { ExitCode = 0, StdOut = "{\"ok\":true}" }
            };
        }

        private static void Cleanup(string root)
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
        }

        private static byte[] MakeZip(params (string Name, string Content)[] entries)
        {
            using (var ms = new MemoryStream())
            {
                using (var za = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                {
                    foreach (var (name, content) in entries)
                    {
                        var e = za.CreateEntry(name);
                        using (var sw = new StreamWriter(e.Open(), new UTF8Encoding(false)))
                            sw.Write(content);
                    }
                }
                return ms.ToArray();
            }
        }

        private static Task TestHelpAndSchemasAsync()
        {
            var help = HubCommands.Help(new[] { "--json" });
            Assert(help.ExitCode == 0, "help exit 0");
            var json = HubCommands.Serialize(help.Payload);
            var bytes = Encoding.UTF8.GetByteCount(json);
            Assert(bytes <= CliOutputGuard.AntigravityMaxBytes, "help --json <= 9500 B, got " + bytes);

            var verbs = new[] { "detect", "install", "trial", "license", "update", "doctor", "skills", "proj", "audit", "fat", "version", "help" };
            foreach (var v in verbs)
            {
                var sc = HubCommands.Help(new[] { v, "--schema" });
                Assert(sc.ExitCode == 0, "schema exit 0 for " + v);
                var sb = Encoding.UTF8.GetByteCount(HubCommands.Serialize(sc.Payload));
                Assert(sb < 2048, "schema < 2 KB for " + v + ", got " + sb);
            }

            var bad = HubCommands.Help(new[] { "nonexistent" });
            Assert(bad.ExitCode == 2, "unknown verb returns 2");
            return Task.CompletedTask;
        }

        private static async Task TestSkillsInfoRoiAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                var res = await HubCommands.SkillsAsync(env, new[] { "info" });
                Assert(res.ExitCode == 0, "skills info exit 0");
                var json = HubCommands.Serialize(res.Payload);
                Assert(Encoding.UTF8.GetByteCount(json) <= CliOutputGuard.AntigravityMaxBytes, "skills info <= 9.5 KB");
                Assert(json.Contains("837"), "contains 837 sessions");
                Assert(json.Contains("36679"), "contains 36679 requests");
                Assert(json.Contains("31.8"), "contains 31.8% conservative");
                Assert(json.Contains("46.9"), "contains 46.9% realistic");
                Assert(json.Contains("onecall") && json.Contains("navindex") && json.Contains("handoff"), "contains all 3 skills");
            }
            finally { Cleanup(root); }
        }

        private static Task TestDetectSandboxAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                Directory.CreateDirectory(Path.Combine(root, "pf", "Autodesk", "AutoCAD 2026"));
                var res = HubCommands.Detect(env);
                Assert(res.ExitCode == 0, "detect exit 0");
                var json = HubCommands.Serialize(res.Payload);
                Assert(Encoding.UTF8.GetByteCount(json) <= CliOutputGuard.AntigravityMaxBytes, "detect <= 9.5 KB");
                Assert(json.Contains("\"detected\":true"), "AutoCAD suite detected");
                Assert(json.Contains("antigravity") && json.Contains("claude"), "agent hosts detected");
            }
            finally { Cleanup(root); }
            return Task.CompletedTask;
        }

        private static async Task TestInstallDryRunAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                var res = await HubCommands.InstallAsync(env, new[] { "proj" });
                Assert(res.ExitCode == 0, "dry-run exit 0");
                Assert(!Directory.Exists(Path.Combine(env.InstallRoot, "proj-cli")), "dry-run must not create install dir");
            }
            finally { Cleanup(root); }
        }

        private static async Task TestInstallApplyAndShaGuardAsync()
        {
            var goodZip = MakeZip(("proj.cmd", "@echo off\r\necho {\"ok\":true}\r\n"), ("SKILL.md", "# Proj\n"));
            var goodSha = HubCommands.ComputeSha256Hex(goodZip);
            var badSha = new string('0', 64);
            var serveBad = false;

            var handler = new MockHttpHandler(req =>
            {
                if (req.RequestUri.AbsolutePath.EndsWith("/latest.json"))
                {
                    var body = JsonSerializer.Serialize(new { version = "1.0.0", sha256 = serveBad ? badSha : goodSha });
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                }
                if (req.RequestUri.AbsolutePath.EndsWith("/pacote.zip"))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(goodZip) };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var env = CreateSandbox(out var root, handler);
            try
            {
                serveBad = true;
                var badRes = await HubCommands.InstallAsync(env, new[] { "proj", "--apply" });
                Assert(badRes.ExitCode == 1, "SHA mismatch must fail");
                Assert(!File.Exists(Path.Combine(env.InstallRoot, "proj-cli", "proj.cmd")), "SHA mismatch must not extract");

                serveBad = false;
                var okRes = await HubCommands.InstallAsync(env, new[] { "proj", "--apply" });
                Assert(okRes.ExitCode == 0, "valid install must pass");
                Assert(File.Exists(Path.Combine(env.InstallRoot, "proj-cli", "proj.cmd")), "proj.cmd extracted");
                Assert(File.Exists(Path.Combine(env.LocalBinDir, "proj.cmd")), "shim created in local bin");
            }
            finally { Cleanup(root); }
        }

        private static Task TestZipSlipGuardAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                var evilZip = Path.Combine(root, "evil.zip");
                File.WriteAllBytes(evilZip, MakeZip(("../escaped.txt", "pwned")));
                var threw = false;
                try { HubCommands.ExtractZipSafe(evilZip, Path.Combine(root, "dest")); }
                catch (InvalidOperationException ex) { threw = ex.Message.Contains("Zip-slip"); }
                Assert(threw, "zip-slip must throw");
                Assert(!File.Exists(Path.Combine(root, "escaped.txt")), "escaped file must not exist");
            }
            finally { Cleanup(root); }
            return Task.CompletedTask;
        }

        private static async Task TestTrialLoopbackAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                var dry = await HubCommands.TrialAsync(env, new[] { "cad", "--email", "eng@example.com", "--dry-run" });
                Assert(dry.ExitCode == 0, "trial dry-run exit 0");

                var tcs = new TaskCompletionSource<(int Port, string State)>();
                var trialTask = HubCommands.TrialAsync(env, new[] { "cad", "--headless", "--timeout", "10" },
                    (port, state) => tcs.TrySetResult((port, state)));

                var ready = await tcs.Task;
                using (var client = new HttpClient())
                {
                    var cbUrl = "http://127.0.0.1:" + ready.Port + "/callback";
                    var licText = "START-TRIAL-MOCK-PAYLOAD";
                    var sha = HubCommands.ComputeSha256Hex(Encoding.UTF8.GetBytes(licText));

                    // Negative guard: wrong state rejected 403
                    var wrongPayload = JsonSerializer.Serialize(new { state = "wrong-nonce", product = "cad", lic = licText, sha256 = sha });
                    var badResp = await client.PostAsync(cbUrl, new StringContent(wrongPayload, Encoding.UTF8, "application/json"));
                    Assert(badResp.StatusCode == HttpStatusCode.Forbidden, "wrong state returns 403");

                    // Negative guard: wrong sha rejected 400
                    var badShaPayload = JsonSerializer.Serialize(new { state = ready.State, product = "cad", lic = licText, sha256 = new string('a', 64) });
                    var badShaResp = await client.PostAsync(cbUrl, new StringContent(badShaPayload, Encoding.UTF8, "application/json"));
                    Assert(badShaResp.StatusCode == HttpStatusCode.BadRequest, "wrong sha returns 400");

                    // Positive: valid state + sha succeeds 200
                    var goodPayload = JsonSerializer.Serialize(new { state = ready.State, product = "cad", lic = licText, sha256 = sha });
                    var okResp = await client.PostAsync(cbUrl, new StringContent(goodPayload, Encoding.UTF8, "application/json"));
                    Assert(okResp.StatusCode == HttpStatusCode.OK, "valid callback returns 200");
                }

                var result = await trialTask;
                Assert(result.ExitCode == 0, "trial returns exit 0");
                var licFile = Path.Combine(env.InstallRoot, "autocad-cli", "cad.lic");
                Assert(File.Exists(licFile) && File.ReadAllText(licFile) == "START-TRIAL-MOCK-PAYLOAD", "cad.lic written");
            }
            finally { Cleanup(root); }
        }

        private static async Task TestLicenseFileAndPickupAsync()
        {
            var licText = "PICKUP-LIC-CONTENT";
            var licSha = HubCommands.ComputeSha256Hex(Encoding.UTF8.GetBytes(licText));
            var used = false;

            var handler = new MockHttpHandler(req =>
            {
                if (req.RequestUri.AbsolutePath == "/autocad-cli/cli-trial/pickup")
                {
                    if (used) return new HttpResponseMessage(HttpStatusCode.Gone) { Content = new StringContent("{\"ok\":false}") };
                    used = true;
                    var body = JsonSerializer.Serialize(new { ok = true, product = "cad", lic = licText, sha256 = licSha });
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var env = CreateSandbox(out var root, handler);
            try
            {
                // Negative guard: malformed pickup code
                var badCode = await HubCommands.LicenseAsync(env, new[] { "cad", "--pickup", "BAD", "--apply" });
                Assert(badCode.ExitCode == 2, "invalid pickup format rejected");

                // Dry-run does not redeem
                var dry = await HubCommands.LicenseAsync(env, new[] { "cad", "--pickup", "START-AB12-CD34" });
                Assert(dry.ExitCode == 0 && !used, "dry-run must not redeem pickup");

                // Apply redeems once
                var ok = await HubCommands.LicenseAsync(env, new[] { "cad", "--pickup", "START-AB12-CD34", "--apply" });
                Assert(ok.ExitCode == 0, "pickup apply exit 0");
                Assert(File.ReadAllText(Path.Combine(env.InstallRoot, "autocad-cli", "cad.lic")) == licText, "pickup lic saved");

                // Replay rejected
                var replay = await HubCommands.LicenseAsync(env, new[] { "cad", "--pickup", "START-AB12-CD34", "--apply" });
                Assert(replay.ExitCode == 1, "reused pickup rejected");
            }
            finally { Cleanup(root); }
        }

        private static async Task TestSkillsInstallAndSyncAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                var srcRoot = Path.Combine(root, "skills-src");
                foreach (var s in new[] { "onecall", "navindex", "handoff" })
                {
                    Directory.CreateDirectory(Path.Combine(srcRoot, s));
                    File.WriteAllText(Path.Combine(srcRoot, s, "SKILL.md"), "# " + s + "\n");
                }
                env.LocalSkillsSourceDir = srcRoot;

                // Pre-create custom user file to verify non-destructive behavior
                var existingOnecall = Path.Combine(env.UserProfileDir, ".gemini", "config", "skills", "onecall");
                Directory.CreateDirectory(existingOnecall);
                File.WriteAllText(Path.Combine(existingOnecall, "SKILL.md"), "CUSTOM-USER-CONTENT");

                var dry = await HubCommands.SkillsAsync(env, new[] { "install" });
                Assert(dry.ExitCode == 0, "skills install dry-run exit 0");
                Assert(!File.Exists(Path.Combine(env.UserProfileDir, ".claude", "skills", "navindex", "SKILL.md")), "dry-run must not write");

                var apply = await HubCommands.SkillsAsync(env, new[] { "install", "--apply" });
                Assert(apply.ExitCode == 0, "skills install apply exit 0");
                Assert(File.ReadAllText(Path.Combine(existingOnecall, "SKILL.md")) == "CUSTOM-USER-CONTENT", "must not overwrite existing user skill");
                Assert(File.Exists(Path.Combine(env.UserProfileDir, ".claude", "skills", "navindex", "SKILL.md")), "navindex installed for claude");
                Assert(File.Exists(Path.Combine(env.UserProfileDir, ".claude", "skills", "handoff", "SKILL.md")), "handoff installed for claude");

                // Sync installed product SKILL.md
                var projDir = Path.Combine(env.InstallRoot, "proj-cli");
                Directory.CreateDirectory(projDir);
                File.WriteAllText(Path.Combine(projDir, "SKILL.md"), "# Proj Skill\n");

                var sync = await HubCommands.SkillsAsync(env, new[] { "sync", "--apply" });
                Assert(sync.ExitCode == 0, "skills sync apply exit 0");
                Assert(File.Exists(Path.Combine(env.UserProfileDir, ".claude", "skills", "proj", "SKILL.md")), "proj skill synced");
            }
            finally { Cleanup(root); }
        }

        private static Task TestProjNotInstalledAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                var res = HubCommands.Proj(env, new[] { "help", "--json" });
                Assert(res.ExitCode == 1, "missing proj exits 1");
                var json = HubCommands.Serialize(res.Payload);
                Assert(json.Contains("codyte install proj --apply"), "returns actionable next hint");
            }
            finally { Cleanup(root); }
            return Task.CompletedTask;
        }

        private static Task TestDoctorAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                var projDir = Path.Combine(env.InstallRoot, "proj-cli");
                Directory.CreateDirectory(projDir);
                File.WriteAllText(Path.Combine(projDir, "proj.cmd"), "@echo off\r\n");
                var res = HubCommands.Doctor(env, Array.Empty<string>());
                Assert(res.ExitCode == 0, "doctor exit 0");
                var json = HubCommands.Serialize(res.Payload);
                Assert(json.Contains("\"status\":\"ready\""), "proj reported ready");
                Assert(json.Contains("\"localBinOnPath\":true"), "PATH check works");
            }
            finally { Cleanup(root); }
            return Task.CompletedTask;
        }
    }
}
