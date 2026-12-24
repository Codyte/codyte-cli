// ====================== BEGIN NAV INDEX ======================
// NAV INDEX — auto-generated symbol map (refresh via the navindex skill: https://github.com/Codyte/navindex)
//   L89     150B  class MockHttpHandler
//   L92     109B  .MockHttpHandler
//   L93     186B  .SendAsync
//   L97     113B  class Program
//   L102    9.1K  .Main
//   L202    427B  .RunAsync
//   L217    144B  .Assert
//   L222    1.4K  .CreateSandbox
//   L246    158B  .Cleanup
//   L251    647B  .MakeZip
//   L268    1.1K  .TestHelpAndSchemasAsync
//   L290    974B  .TestSkillsInfoRoiAsync
//   L308    825B  .TestDetectSandboxAsync
//   L325    481B  .TestInstallDryRunAsync
//   L337    2.0K  .TestInstallApplyAndShaGuardAsync
//   L375    771B  .TestZipSlipGuardAsync
//   L392    5.9K  .TestTrialLoopbackAsync
//   L474    2.1K  .TestLicenseFileAndPickupAsync
//   L515    2.5K  .TestSkillsInstallAndSyncAsync
//   L556    5.4K  .TestInstallAutoSkillSyncAsync
//   L642    5.3K  .TestSkillsSyncCanonical5HostsAsync
//   L715    2.0K  .TestTempSandboxGuardAsync
//   L751    559B  .TestProjNotInstalledAsync
//   L765    821B  .TestDoctorAsync
//   L783    2.6K  .TestMcpProtocolAsync
//   L831    1.3K  .TestMcpCliDetectAsync
//   L857    4.4K  .TestMcpCliDaemonAndRunPipeAsync
//   L935    4.9K  .TestMcpCliBatchProportionalAsync
//   L1027   1.1K  .TestUtf8SubprocessIoAsync
//   L1042   3.9K  .TestA1AssemblyVersionAndWorkerDiagnosticsAsync
//   L1105   6.9K  .TestA2DaemonExecDeadlineNoRetryAndRecoveryAsync
//   L1218   2.8K  .TestA5BenchShimVsDaemonAsync
//   L1264   6.4K  .TestPathSafetyAndUniversalUpdateAsync
//   L1357   8.1K  .TestProfileAndMcpReadOnlyGuardAsync
//   L1499   5.9K  .TestTraceMockedProjAndTiaAsync
//   L1602   3.4K  .TestFeedbackRedactionAsync
//   L1651    10K  .TestA4RequestTrackingAndUnknownRequestAsync
//   L1809   7.5K  .TestA5AllowedClisEnforcementAsync
//   L1939   170B  .TestA6TraceCapabilitiesAndBenchParityAsync
//   L1944   6.8K  Part 1: trace capability selection, WinCC Classic, approvedSources, un
//   L2041   5.0K  Part 2: bench direct-exe vs shim-ps1 vs daemon + semantic JSON & targe
//   L2108   1.7K  .TestProjCmdExitCodePropagationAsync
//   L2144   4.3K  .TestEplanCatalogAndDetectionAsync
//   L2216   6.6K  .TestIgnitionAndTwincatCatalogAndDetectionAsync
//   L2311   2.6K  .TestSelfUpdateLockedExeRenameAsideAsync
//   L2355   7.5K  .TestMcpCliBatchAutoDaemonAsync
//   L2491   4.7K  .TestMcpCliBatchCrossCliParallelAndOrderAsync
//   L2582   315B  .MakeMockTwoLineLic
//   L2589   6.0K  .TestDoctorLicenseStatesAsync
//   L2679   7.3K  .TestMcpResourcesCachingAsync
//   L2784   8.1K  .TestMcpAutoInjectTargetAsync
//   L2922   4.2K  .TestHubTelemetryRotationAndBenchTableAsync
//   L2992   4.7K  .TestMcpCliBatchHostAwareMaxBytesAsync
//   L3068   4.5K  .TestMcpCliBatchTruncatorShownBytesInvariantAsync
//   L3145   7.3K  .TestMcpShimOnlyVerbsBypassDaemonAsync
//   L3274   7.5K  .TestEnsureShimCommercialZipLayoutAsync
//   L3387   5.8K  .TestMenuTreeNonTtyAndUninstallAsync
//   L3473   3.6K  .TestEnsureUserPathIdempotentAndSandboxedAsync
//   L3539   6.9K  .TestDoctorFixRepairsAndIdempotencyAsync
//   L3642   4.9K  .TestDoctorLatestVersionCheckAsync
//   L3721   3.4K  .TestB1WriteLicenseFileAlternateInstallDirAsync
//   L3775   9.2K  .TestB2UpdateVersionDetectionSemVerAndErrorDetailAsync
//   L3905   5.5K  .TestB3DoctorPathShadowAndLicenseProbeVersionJsonAsync
//   L3982   4.7K  .TestP1CmdShimExitCodePropagationAndRefreshAsync
//   L4051   6.6K  .TestP1DoctorPathShadowReorderAsync
//   L4147   2.9K  .TestP2DoctorParallelProbesAndUnverifiedNextAsync
// ======================= END NAV INDEX =======================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.IO.Pipes;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Start.Cli;
using Start.Cli.Commands;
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

        public static async Task<int> Main(string[] args)
        {
            var mockPipe = Environment.GetEnvironmentVariable("MOCK_DAEMON_TEST_PIPE");
            if (!string.IsNullOrWhiteSpace(mockPipe))
            {
                var isDaemonServe = args != null && Array.Exists(args, a => string.Equals(a, "--daemon-serve", StringComparison.OrdinalIgnoreCase));
                if (!isDaemonServe)
                {
                    Console.WriteLine("{\"ok\":true,\"from\":\"mock-eplan-process\"}");
                    return 0;
                }

                using (var srv = new CliDaemonServer(
                    mockPipe,
                    req => new CliDaemonResponse
                    {
                        Ok = true,
                        ExitCode = 0,
                        Stdout = JsonSerializer.Serialize(new { ok = true, from = "mock-eplan-daemon", args = req.Args ?? Array.Empty<string>() })
                    },
                    idleTimeoutMs: 10000))
                {
                    srv.Start();
                    srv.WaitForExit(15000);
                }
                return 0;
            }

            await RunAsync("HelpJson_Under9500Bytes_AndSchemaUnder2KB", TestHelpAndSchemasAsync);
            await RunAsync("SkillsInfo_ContainsEmpiricalRoiProof", TestSkillsInfoRoiAsync);
            await RunAsync("Detect_IsolatedSandbox_ReturnsZeroAndNextHints", TestDetectSandboxAsync);
            await RunAsync("Detect_TiaPortalDetected_SuggestsUtmTrial_And_NotDetected_DoesNot", TestDetectTiaTrialSuggestionAsync);
            await RunAsync("Install_DryRun_DoesNotMutateFilesystem", TestInstallDryRunAsync);
            await RunAsync("Install_Apply_VerifiesSha256_ExtractsAndCreatesShim", TestInstallApplyAndShaGuardAsync);
            await RunAsync("Install_RejectsZipSlip", TestZipSlipGuardAsync);
            await RunAsync("Trial_LoopbackRfc8252_AcceptsValidState_RejectsWrongState", TestTrialLoopbackAsync);
            await RunAsync("License_FileAndPickup_DryRunAndApply_AndNegativeGuards", TestLicenseFileAndPickupAsync);
            await RunAsync("Skills_InstallAndSync_NonDestructive", TestSkillsInstallAndSyncAsync);
            await RunAsync("Install_Apply_AutoSyncsSkillAndRules_AndRespectsNoSkillSync", TestInstallAutoSkillSyncAsync);
            await RunAsync("SkillsSync_SyncsCodyteAndInstalledProducts_Across5CanonicalHosts", TestSkillsSyncCanonical5HostsAsync);
            await RunAsync("TempGuard_BlocksWritingToRealUserProfileFromTempProductDir", TestTempSandboxGuardAsync);
            await RunAsync("Proj_NotInstalled_ReturnsActionableNext", TestProjNotInstalledAsync);
            await RunAsync("Doctor_ReportsInstalledAndLicensedState", TestDoctorAsync);
            await RunAsync("Mcp_Initialize_Ping_ToolsList", TestMcpProtocolAsync);
            await RunAsync("Mcp_CliDetect_InProcess", TestMcpCliDetectAsync);
            await RunAsync("Mcp_CliDaemon_And_CliRun_PipeRtt", TestMcpCliDaemonAndRunPipeAsync);
            await RunAsync("Mcp_CliBatch_ProportionalBudget_And_Spill", TestMcpCliBatchProportionalAsync);
            await RunAsync("A3_Utf8SubprocessIo_PreservesAccents", TestUtf8SubprocessIoAsync);
            await RunAsync("A1_AssemblyVersion_WorkerMajor_And_FailFastIncompatibleDaemon", TestA1AssemblyVersionAndWorkerDiagnosticsAsync);
            await RunAsync("A2_DaemonExecDeadline_NoRetry_StatusQuery_And_Recovery", TestA2DaemonExecDeadlineNoRetryAndRecoveryAsync);
            await RunAsync("A5_Bench_ShimVsDaemon_StatsAndParity", TestA5BenchShimVsDaemonAsync);
            await RunAsync("PathSafety_And_UniversalUpdateAll_PreservesLicAndPath", TestPathSafetyAndUniversalUpdateAsync);
            await RunAsync("Profile_InitShowValidate_And_McpReadOnlyEnforcement", TestProfileAndMcpReadOnlyGuardAsync);
            await RunAsync("Trace_MockedProjAndTia_CombinesChainAndDetectsBrokenLinks", TestTraceMockedProjAndTiaAsync);
            await RunAsync("Feedback_Apply_RedactsUserAndProjectPaths", TestFeedbackRedactionAsync);
            await RunAsync("A4_RequestTracking_HubFallback_And_UnknownRequest", TestA4RequestTrackingAndUnknownRequestAsync);
            await RunAsync("A5_AllowedClis_EnforcedAcrossRunBatchAndTrace", TestA5AllowedClisEnforcementAsync);
            await RunAsync("A6_TraceCapabilities_WinccClassic_ApprovedSources_And_BenchParity", TestA6TraceCapabilitiesAndBenchParityAsync);
            await RunAsync("A1_ProjCmd_PreservesNonZeroExitCodes", TestProjCmdExitCodePropagationAsync);
            await RunAsync("Eplan_CatalogEntry_Detection_Audit_And_DryRunVerbs", TestEplanCatalogAndDetectionAsync);
            await RunAsync("Ignition_And_TwinCAT_CatalogEntry_Detection_And_DryRunVerbs", TestIgnitionAndTwincatCatalogAndDetectionAsync);
            await RunAsync("SelfUpdate_LockedExe_RenamesAsideAndInstallsNewExe", TestSelfUpdateLockedExeRenameAsideAsync);
            await RunAsync("Mcp_CliBatch_AutoDaemon_DefaultOnDuplicate_And_OptOut", TestMcpCliBatchAutoDaemonAsync);
            await RunAsync("Mcp_CliBatch_CrossCliParallel_PreservesIndices", TestMcpCliBatchCrossCliParallelAndOrderAsync);
            await RunAsync("Doctor_DistinguishesValidExpiredMissingUnverifiedLicenses", TestDoctorLicenseStatesAsync);
            await RunAsync("Mcp_Resources_ListRead_CacheHit_And_BinaryInvalidation", TestMcpResourcesCachingAsync);
            await RunAsync("Mcp_AutoInject_ProjectProfile_And_SingleTarget_ExplicitWins", TestMcpAutoInjectTargetAsync);
            await RunAsync("HubTelemetry_Rotation_And_BenchSummaryTable", TestHubTelemetryRotationAndBenchTableAsync);
            await RunAsync("Mcp_CliBatch_HostAwareMaxBytes_AntigravityClaudeUnknownAndExplicit", TestMcpCliBatchHostAwareMaxBytesAsync);
            await RunAsync("Mcp_CliBatch_Truncator_ShownBytesNeverExceedsTotalBytes", TestMcpCliBatchTruncatorShownBytesInvariantAsync);
            await RunAsync("Mcp_ShimOnlyVerbs_BypassDaemon_InRunAndBatch", TestMcpShimOnlyVerbsBypassDaemonAsync);
            await RunAsync("Audit_BareMode_BackwardCompat", AuditTests.TestBareModeBackwardCompatAsync);
            await RunAsync("Audit_MultiManifest_All7Rules_And_EnvelopeUnwrap", AuditTests.TestMultiManifestAll7RulesAndEnvelopeUnwrapAsync);
            await RunAsync("Audit_StrictMode_And_CommaCompare", AuditTests.TestStrictModeAndCommaCompareAsync);
            await RunAsync("Audit_DirAutoDiscovery_SelectsPlcBaseline", AuditTests.TestDirAutoDiscoveryAsync);
            await RunAsync("Audit_HtmlOfflineReport_ZeroCdn_And_XssEscaping", AuditTests.TestHtmlOfflineReportZeroCdnAndXssEscapingAsync);
            await RunAsync("Audit_DryRun_DoesNotWriteFiles", AuditTests.TestDryRunDoesNotWriteFilesAsync);
            await RunAsync("Audit_InlineOutputCap_StrictlyUnder9000Bytes", AuditTests.TestInlineCapStrictlyUnder9000BytesAsync);
            await RunAsync("Audit_TwinCAT_BaselinePriority_And_Ignition_Discovery", AuditTests.TestTwincatBaselinePriorityAndIgnitionAuditAsync);
            await RunAsync("Wave8_Audit_XlsxWorkbook_And_ProjBaselinePriority", Wave8Tests.TestAuditXlsxWorkbookAndProjBaselinePriorityAsync);
            await RunAsync("Wave8_Convert_DryRun_And_All5Targets_And_Cap", Wave8Tests.TestConvertDryRunAndAll5TargetsAsync);
            await RunAsync("Wave8_Recipes_List_And_All10_Under2000Bytes", Wave8Tests.TestRecipesListAndAll10Under2000BytesAsync);
            await RunAsync("Wave8_D1_SubcommandHelpFlags_RouteToSchema", Wave8Tests.TestSubcommandHelpFlagsRouteToSchemaAsync);
            await RunAsync("Wave8_D2_CanonicalTagParity_And_WildcardAddresses", Wave8Tests.TestCanonicalTagParityAndWildcardAddressesAsync);
            await RunAsync("Wave8_SingleSourceVersion_MatchesCsproj", Wave8Tests.TestSingleSourceVersionMatchesCsprojAsync);
            await RunAsync("Install_EnsureShim_ResolvesCommercialZipLayout_And_DoctorReportsInstalled", TestEnsureShimCommercialZipLayoutAsync);
            await RunAsync("Menu_TreeStructure_NonTtyJsonGuard_And_UninstallSafety", TestMenuTreeNonTtyAndUninstallAsync);
            await RunAsync("Install_EnsureUserPath_Idempotent_And_Sandboxed", TestEnsureUserPathIdempotentAndSandboxedAsync);
            await RunAsync("DoctorFix_RepairsMissingAndBrokenShims_DryRun_And_CleanIdempotency", TestDoctorFixRepairsAndIdempotencyAsync);
            await RunAsync("Doctor_LatestVersionCheck_UpdateAvailable_UpToDate_Offline_And_Error", TestDoctorLatestVersionCheckAsync);
            await RunAsync("B1_WriteLicenseFile_RespectsDetectedAlternateInstallDir_AndFallback", TestB1WriteLicenseFileAlternateInstallDirAsync);
            await RunAsync("B2_UpdateCommand_VersionDetection_SemVerUpToDate_And_ErrorDetail", TestB2UpdateVersionDetectionSemVerAndErrorDetailAsync);
            await RunAsync("B3_DoctorPathShadow_And_LicenseProbeVersionJson", TestB3DoctorPathShadowAndLicenseProbeVersionJsonAsync);
            await RunAsync("P1_1_CmdShim_ExitCodePropagation_And_StaleShimRefresh", TestP1CmdShimExitCodePropagationAndRefreshAsync);
            await RunAsync("P1_2_DoctorFix_PathShadowReorder_DryRunApplyAndError", TestP1DoctorPathShadowReorderAsync);
            await RunAsync("P2_DoctorParallelProbes_And_UnverifiedLicenseNext", TestP2DoctorParallelProbesAndUnverifiedNextAsync);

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
            Directory.CreateDirectory(Path.Combine(localRoot, "profile", ".gemini", "config"));
            Directory.CreateDirectory(Path.Combine(localRoot, "profile", ".claude"));
            return new HubEnvironment
            {
                SiteBaseUrl = "https://mock.start.test",
                InstallRoot = Path.Combine(localRoot, "START-CLI"),
                LocalBinDir = Path.Combine(localRoot, "bin"),
                UserProfileDir = Path.Combine(localRoot, "profile"),
                ScratchDir = Path.Combine(localRoot, "scratch"),
                ProgramFilesRoots = new[] { Path.Combine(localRoot, "pf") },
                PathExists = _ => false,
                RegistryKeyExists = _ => false,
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

            var verbs = new[] { "detect", "install", "trial", "license", "update", "bench", "doctor", "skills", "proj", "audit", "convert", "recipe", "fat", "profile", "trace", "feedback", "mcp", "version", "help" };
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

        private static Task TestDetectTiaTrialSuggestionAsync()
        {
            const string utm = "https://startautomation.com.br/tia-portal-cli/?utm_source=codyte&utm_medium=cli&utm_campaign=detect";
            var env = CreateSandbox(out var root);
            try
            {
                var none = HubCommands.Serialize(HubCommands.Detect(env).Payload);
                Assert(none.Contains("\"trialSuggestions\":[]"), "no TIA -> empty trialSuggestions");
                Assert(!none.Contains("utm_campaign=detect"), "no TIA -> no UTM link");

                Directory.CreateDirectory(Path.Combine(root, "pf", "Siemens", "Automation", "Portal V19"));
                var res = HubCommands.Detect(env);
                var json = HubCommands.Serialize(res.Payload);
                using (var doc = JsonDocument.Parse(json))
                {
                    var arr = doc.RootElement.GetProperty("trialSuggestions");
                    Assert(arr.GetArrayLength() == 1, "TIA detected -> 1 suggestion");
                    Assert(arr[0].GetProperty("url").GetString() == utm, "TIA detected -> UTM trial link");
                }
                Assert(json.Contains("codyte install tia --apply") && json.Contains("\"trialDays\":14"), "TIA detected -> install hint + 14d");
                Assert(Encoding.UTF8.GetByteCount(json) <= CliOutputGuard.AntigravityMaxBytes, "detect w/ TIA <= 9.5 KB");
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
            env.SiteBaseUrl = "https://mock.start.test/";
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

                    // Preflight: OPTIONS /callback with www. counterpart echoes exact Origin + PNA + Vary
                    using (var preflightReq = new HttpRequestMessage(HttpMethod.Options, cbUrl))
                    {
                        preflightReq.Headers.Add("Origin", "https://www.mock.start.test");
                        preflightReq.Headers.Add("Access-Control-Request-Private-Network", "true");
                        var preflightResp = await client.SendAsync(preflightReq);
                        Assert(preflightResp.StatusCode == HttpStatusCode.NoContent, "OPTIONS /callback returns 204");
                        Assert(preflightResp.Headers.TryGetValues("Access-Control-Allow-Private-Network", out var pnaVals) && System.Linq.Enumerable.Contains(pnaVals, "true"),
                            "OPTIONS /callback returns Access-Control-Allow-Private-Network: true");
                        Assert(preflightResp.Headers.TryGetValues("Access-Control-Allow-Origin", out var aoVals) && System.Linq.Enumerable.Contains(aoVals, "https://www.mock.start.test"),
                            "OPTIONS /callback echoes matching www. Origin");
                        Assert(preflightResp.Headers.TryGetValues("Vary", out var varyVals) && System.Linq.Enumerable.Contains(varyVals, "Origin"),
                            "OPTIONS /callback returns Vary: Origin");
                    }

                    // Preflight: untrusted Origin falls back to SiteBaseUrl without trailing slash
                    using (var untrustedReq = new HttpRequestMessage(HttpMethod.Options, cbUrl))
                    {
                        untrustedReq.Headers.Add("Origin", "https://evil.example.com");
                        var untrustedResp = await client.SendAsync(untrustedReq);
                        Assert(untrustedResp.StatusCode == HttpStatusCode.NoContent, "untrusted OPTIONS returns 204");
                        Assert(untrustedResp.Headers.TryGetValues("Access-Control-Allow-Origin", out var fbVals) && System.Linq.Enumerable.Contains(fbVals, "https://mock.start.test"),
                            "untrusted Origin falls back to trimmed SiteBaseUrl");
                    }

                    // Negative guard: wrong state rejected 403
                    var wrongPayload = JsonSerializer.Serialize(new { state = "wrong-nonce", product = "cad", lic = licText, sha256 = sha });
                    var badResp = await client.PostAsync(cbUrl, new StringContent(wrongPayload, Encoding.UTF8, "application/json"));
                    Assert(badResp.StatusCode == HttpStatusCode.Forbidden, "wrong state returns 403");

                    // Negative guard: wrong sha rejected 400
                    var badShaPayload = JsonSerializer.Serialize(new { state = ready.State, product = "cad", lic = licText, sha256 = new string('a', 64) });
                    var badShaResp = await client.PostAsync(cbUrl, new StringContent(badShaPayload, Encoding.UTF8, "application/json"));
                    Assert(badShaResp.StatusCode == HttpStatusCode.BadRequest, "wrong sha returns 400");

                    // Positive: valid state + sha succeeds 200 with PNA + Vary headers
                    var goodPayload = JsonSerializer.Serialize(new { state = ready.State, product = "cad", lic = licText, sha256 = sha });
                    using (var postReq = new HttpRequestMessage(HttpMethod.Post, cbUrl)
                    {
                        Content = new StringContent(goodPayload, Encoding.UTF8, "application/json")
                    })
                    {
                        postReq.Headers.Add("Origin", "https://mock.start.test");
                        var okResp = await client.SendAsync(postReq);
                        Assert(okResp.StatusCode == HttpStatusCode.OK, "valid callback returns 200");
                        Assert(okResp.Headers.TryGetValues("Access-Control-Allow-Private-Network", out var okPna) && System.Linq.Enumerable.Contains(okPna, "true"),
                            "POST /callback returns Access-Control-Allow-Private-Network: true");
                        Assert(okResp.Headers.TryGetValues("Access-Control-Allow-Origin", out var okAo) && System.Linq.Enumerable.Contains(okAo, "https://mock.start.test"),
                            "POST /callback returns trimmed Access-Control-Allow-Origin");
                        Assert(okResp.Headers.TryGetValues("Vary", out var okVary) && System.Linq.Enumerable.Contains(okVary, "Origin"),
                            "POST /callback returns Vary: Origin");
                    }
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

                // Sync installed product SKILL.md (requires binary present)
                var projDir = Path.Combine(env.InstallRoot, "proj-cli");
                Directory.CreateDirectory(projDir);
                File.WriteAllText(Path.Combine(projDir, "proj.cmd"), "@echo off\r\n");
                File.WriteAllText(Path.Combine(projDir, "SKILL.md"), "# Proj Skill\n");

                var sync = await HubCommands.SkillsAsync(env, new[] { "sync", "--apply" });
                Assert(sync.ExitCode == 0, "skills sync apply exit 0");
                Assert(File.Exists(Path.Combine(env.UserProfileDir, ".claude", "skills", "proj", "SKILL.md")), "proj skill synced");
            }
            finally { Cleanup(root); }
        }

        private static async Task TestInstallAutoSkillSyncAsync()
        {
            var goodZip = MakeZip(("proj.cmd", "@echo off\r\necho {\"ok\":true}\r\n"), ("SKILL.md", "# Proj Skill\n"));
            var goodSha = HubCommands.ComputeSha256Hex(goodZip);
            var noBinZip = MakeZip(("SKILL.md", "# No Binary\n"));
            var noBinSha = HubCommands.ComputeSha256Hex(noBinZip);

            var serveNoBin = false;
            var handler = new MockHttpHandler(req =>
            {
                var zip = serveNoBin ? noBinZip : goodZip;
                var sha = serveNoBin ? noBinSha : goodSha;
                if (req.RequestUri.AbsolutePath.EndsWith("/latest.json"))
                {
                    var body = JsonSerializer.Serialize(new { version = "1.2.3", sha256 = sha });
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                }
                if (req.RequestUri.AbsolutePath.EndsWith("/pacote.zip"))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            // 1. Auto-sync enabled (default)
            var env = CreateSandbox(out var root, handler);
            try
            {
                Directory.CreateDirectory(Path.Combine(env.UserProfileDir, ".cursor"));
                var res = await HubCommands.InstallAsync(env, new[] { "proj", "--apply" });
                Assert(res.ExitCode == 0, "install proj --apply exit 0");
                var json = HubCommands.Serialize(res.Payload);
                Assert(json.Contains("\"skillSync\""), "install payload includes skillSync summary");
                Assert(File.Exists(Path.Combine(env.UserProfileDir, ".claude", "skills", "proj", "SKILL.md")), "claude skill synced");
                Assert(File.Exists(Path.Combine(env.UserProfileDir, ".gemini", "config", "skills", "proj", "SKILL.md")), "antigravity skill synced");
                Assert(File.Exists(Path.Combine(env.UserProfileDir, ".gemini", "skills", "proj", "SKILL.md")), "gemini-cli skill synced");
                Assert(File.Exists(Path.Combine(env.UserProfileDir, ".cursor", "skills", "proj", "SKILL.md")), "cursor skill synced");

                var agyRule = Path.Combine(env.UserProfileDir, ".gemini", "config", "rules", "proj-cli.md");
                var claudeRule = Path.Combine(env.UserProfileDir, ".claude", "rules", "proj-cli.md");
                var cursorRule = Path.Combine(env.UserProfileDir, ".cursor", "rules", "proj-cli.mdc");
                Assert(File.Exists(agyRule), "antigravity rule created");
                Assert(File.Exists(claudeRule), "claude rule created");
                Assert(File.Exists(cursorRule), "cursor .mdc rule created");
                Assert(!Directory.Exists(Path.Combine(env.UserProfileDir, ".gemini", "rules")), "gemini-cli must not create rules");

                var agyText = File.ReadAllText(agyRule, Encoding.UTF8);
                Assert(agyText.Contains("<!-- AUTO-MANAGED BY PROJ-CLI INSTALLER -->"), "antigravity rule marker");
                Assert(agyText.Contains("9.5 KB"), "antigravity rule has 9.5 KB cap");

                var claudeText = File.ReadAllText(claudeRule, Encoding.UTF8);
                Assert(claudeText.Contains("25 KB"), "claude rule has 25 KB cap");

                var cursorText = File.ReadAllText(cursorRule, Encoding.UTF8);
                Assert(cursorText.StartsWith("---\n") && cursorText.Contains("alwaysApply: false"), "cursor .mdc frontmatter");
            }
            finally { Cleanup(root); }

            // 2. --no-skill-sync opts out
            var envOptOut = CreateSandbox(out var rootOptOut, handler);
            try
            {
                var res = await HubCommands.InstallAsync(envOptOut, new[] { "proj", "--apply", "--no-skill-sync" });
                Assert(res.ExitCode == 0, "install --no-skill-sync exit 0");
                var json = HubCommands.Serialize(res.Payload);
                Assert(json.Contains("\"no-skill-sync\""), "reports no-skill-sync skip");
                Assert(!File.Exists(Path.Combine(envOptOut.UserProfileDir, ".claude", "skills", "proj", "SKILL.md")), "no-skill-sync must not wire skill");
                Assert(!File.Exists(Path.Combine(envOptOut.UserProfileDir, ".claude", "rules", "proj-cli.md")), "no-skill-sync must not wire rule");
            }
            finally { Cleanup(rootOptOut); }

            // 3. Package without binary must NOT register skill/rule
            serveNoBin = true;
            var envNoBin = CreateSandbox(out var rootNoBin, handler);
            try
            {
                var res = await HubCommands.InstallAsync(envNoBin, new[] { "proj", "--apply" });
                Assert(res.ExitCode == 0, "install without binary exits 0");
                var json = HubCommands.Serialize(res.Payload);
                Assert(json.Contains("\"binary-not-installed\""), "reports binary-not-installed skip");
                Assert(!File.Exists(Path.Combine(envNoBin.UserProfileDir, ".claude", "skills", "proj", "SKILL.md")), "must not register skill without binary");
                Assert(!File.Exists(Path.Combine(envNoBin.UserProfileDir, ".claude", "rules", "proj-cli.md")), "must not register rule without binary");
            }
            finally { Cleanup(rootNoBin); }
        }

        private static async Task TestSkillsSyncCanonical5HostsAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                var customCodexHome = Path.Combine(root, "custom-codex-home");
                Directory.CreateDirectory(customCodexHome);
                Directory.CreateDirectory(Path.Combine(env.UserProfileDir, ".cursor"));
                env.GetEnv = k =>
                {
                    if (k == "CODEX_HOME") return customCodexHome;
                    if (k == "PATH") return Path.Combine(root, "bin");
                    return null;
                };

                // Install codyte itself + installed proj + uninstalled cad (SKILL.md only, no binary)
                var hubDir = Path.Combine(env.InstallRoot, "codyte-cli");
                Directory.CreateDirectory(hubDir);
                File.WriteAllText(Path.Combine(hubDir, "SKILL.md"), "# Codyte Hub Skill\n");

                var projDir = Path.Combine(env.InstallRoot, "proj-cli");
                Directory.CreateDirectory(projDir);
                File.WriteAllText(Path.Combine(projDir, "proj.cmd"), "@echo off\r\n");
                File.WriteAllText(Path.Combine(projDir, "SKILL.md"), "# Proj Skill\n");

                var cadDir = Path.Combine(env.InstallRoot, "autocad-cli");
                Directory.CreateDirectory(cadDir);
                File.WriteAllText(Path.Combine(cadDir, "SKILL.md"), "# AutoCAD Skill (no binary)\n");

                // Dry-run must not write anything
                var dry = await HubCommands.SkillsAsync(env, new[] { "sync" });
                Assert(dry.ExitCode == 0, "skills sync dry-run exit 0");
                Assert(!File.Exists(Path.Combine(env.UserProfileDir, ".claude", "rules", "codyte-cli.md")), "dry-run must not write codyte rule");
                Assert(!File.Exists(Path.Combine(customCodexHome, "rules", "proj-cli.md")), "dry-run must not write codex rule");

                // Apply syncs codyte + proj across all 5 canonical hosts, skips cad (no binary)
                var apply = await HubCommands.SkillsAsync(env, new[] { "sync", "--apply" });
                Assert(apply.ExitCode == 0, "skills sync --apply exit 0");
                var json = HubCommands.Serialize(apply.Payload);
                Assert(Encoding.UTF8.GetByteCount(json) <= CliOutputGuard.AntigravityMaxBytes, "skills sync output <= 9.5 KB");

                // Codyte synced to all 5 hosts
                Assert(File.Exists(Path.Combine(env.UserProfileDir, ".claude", "skills", "codyte-cli", "SKILL.md")), "codyte skill in claude");
                Assert(File.Exists(Path.Combine(customCodexHome, "skills", "codyte-cli", "SKILL.md")), "codyte skill in codex (CODEX_HOME)");
                Assert(File.Exists(Path.Combine(env.UserProfileDir, ".gemini", "config", "skills", "codyte-cli", "SKILL.md")), "codyte skill in antigravity");
                Assert(File.Exists(Path.Combine(env.UserProfileDir, ".gemini", "skills", "codyte-cli", "SKILL.md")), "codyte skill in gemini-cli");
                Assert(File.Exists(Path.Combine(env.UserProfileDir, ".cursor", "skills", "codyte-cli", "SKILL.md")), "codyte skill in cursor");

                // Codyte rules in 4 rule-supporting hosts (not gemini-cli)
                Assert(File.ReadAllText(Path.Combine(env.UserProfileDir, ".claude", "rules", "codyte-cli.md")).Contains("<!-- AUTO-MANAGED BY CODYTE-CLI INSTALLER -->"), "codyte claude rule");
                Assert(File.ReadAllText(Path.Combine(customCodexHome, "rules", "codyte-cli.md")).Contains("codyte detect"), "codyte codex rule");
                Assert(File.ReadAllText(Path.Combine(env.UserProfileDir, ".gemini", "config", "rules", "codyte-cli.md")).Contains("9.5 KB"), "codyte antigravity rule");
                var cursorCodyteRule = File.ReadAllText(Path.Combine(env.UserProfileDir, ".cursor", "rules", "codyte-cli.mdc"));
                Assert(cursorCodyteRule.Contains("alwaysApply: false") && cursorCodyteRule.Contains("<!-- AUTO-MANAGED BY CODYTE-CLI INSTALLER -->"), "codyte cursor .mdc rule");
                Assert(!Directory.Exists(Path.Combine(env.UserProfileDir, ".gemini", "rules")), "gemini-cli has no rules dir");

                // Proj synced to codex + cursor as well
                Assert(File.Exists(Path.Combine(customCodexHome, "skills", "proj", "SKILL.md")), "proj skill in codex");
                Assert(File.Exists(Path.Combine(env.UserProfileDir, ".cursor", "rules", "proj-cli.mdc")), "proj rule in cursor");

                // Uninstalled cad must NOT be synced
                Assert(!File.Exists(Path.Combine(env.UserProfileDir, ".claude", "skills", "cad", "SKILL.md")), "uninstalled cad skill must not sync");
                Assert(!File.Exists(Path.Combine(env.UserProfileDir, ".claude", "rules", "autocad-cli.md")), "uninstalled cad rule must not sync");

                // Idempotent second run reports present + up-to-date
                var second = await HubCommands.SkillsAsync(env, new[] { "sync", "--apply", "--host", "claude" });
                Assert(second.ExitCode == 0, "second sync exit 0");
                var secondJson = HubCommands.Serialize(second.Payload);
                Assert(secondJson.Contains("\"skill\":\"present\"") && secondJson.Contains("\"rule\":\"up-to-date\""), "idempotent sync reports present + up-to-date");
            }
            finally { Cleanup(root); }
        }

        private static Task TestTempSandboxGuardAsync()
        {
            var tempRoot = Path.Combine(Path.GetTempPath(), "codyte-temp-guard-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            var tempProd = Path.Combine(tempRoot, "proj-cli");
            Directory.CreateDirectory(tempProd);
            File.WriteAllText(Path.Combine(tempProd, "SKILL.md"), "# Temp Proj\n");

            try
            {
                // Real user profile (outside %TEMP%) must be protected when productDir is inside %TEMP%
                var realProfileEnv = new HubEnvironment
                {
                    InstallRoot = tempRoot,
                    LocalBinDir = Path.Combine(tempRoot, "bin"),
                    UserProfileDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ScratchDir = Path.Combine(tempRoot, "scratch"),
                    GetEnv = _ => null
                };
                Assert(HubCommands.ShouldBlockTempSync(tempProd, realProfileEnv), "temp product dir with real UserProfileDir must be blocked");
                var blocked = HubCommands.SyncProductToAgentHosts(realProfileEnv, Catalog.FindProduct("proj"), tempProd, apply: true, hostFilter: null);
                Assert(blocked.Count == 1 && blocked[0].Host == "all" && blocked[0].Skill == "skipped-temp" && blocked[0].Rule == "skipped-temp",
                    "SyncProductToAgentHosts must return skipped-temp without writing to real profile");

                // Isolated test sandbox (UserProfileDir also inside %TEMP%) must be allowed
                var sandboxEnv = CreateSandbox(out var sandboxRoot);
                try
                {
                    Assert(!HubCommands.ShouldBlockTempSync(tempProd, sandboxEnv), "temp product dir with temp UserProfileDir must be allowed");
                }
                finally { Cleanup(sandboxRoot); }
            }
            finally { Cleanup(tempRoot); }

            return Task.CompletedTask;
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

        private static async Task TestMcpProtocolAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                var input = string.Join("\n", new[]
                {
                    "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2024-11-05\"}}",
                    "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}",
                    "{\"jsonrpc\":\"2.0\",\"id\":\"ping-1\",\"method\":\"ping\"}",
                    "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}"
                }) + "\n";

                var output = new StringWriter();
                var exit = await McpServer.RunStdioAsync(env, new StringReader(input), output);
                Assert(exit == 0, "MCP RunStdioAsync returns 0");

                var lines = output.ToString().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                Assert(lines.Length == 3, "expected 3 responses (notification skipped), got " + lines.Length);

                using (var initDoc = JsonDocument.Parse(lines[0]))
                {
                    var res = initDoc.RootElement.GetProperty("result");
                    Assert(res.GetProperty("protocolVersion").GetString() == "2024-11-05", "protocolVersion echoed");
                    Assert(res.GetProperty("serverInfo").GetProperty("name").GetString() == "codyte", "serverInfo name");
                    Assert(res.TryGetProperty("capabilities", out _), "capabilities present");
                }

                using (var pingDoc = JsonDocument.Parse(lines[1]))
                {
                    Assert(pingDoc.RootElement.GetProperty("id").GetString() == "ping-1", "ping id preserved");
                    Assert(pingDoc.RootElement.GetProperty("result").ValueKind == JsonValueKind.Object, "ping returns empty object");
                }

                using (var listDoc = JsonDocument.Parse(lines[2]))
                {
                    var tools = listDoc.RootElement.GetProperty("result").GetProperty("tools");
                    Assert(tools.GetArrayLength() == 4, "tools/list returns 4 tools");
                    var names = new HashSet<string>();
                    foreach (var t in tools.EnumerateArray())
                        names.Add(t.GetProperty("name").GetString());
                    Assert(names.Contains("cli_run") && names.Contains("cli_batch") && names.Contains("cli_daemon") && names.Contains("cli_detect"),
                        "all 4 MCP tools present");
                }
            }
            finally { Cleanup(root); }
        }

        private static async Task TestMcpCliDetectAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                var sw = Stopwatch.StartNew();
                var respLine = await McpServer.HandleLineAsync(env,
                    "{\"jsonrpc\":\"2.0\",\"id\":10,\"method\":\"tools/call\",\"params\":{\"name\":\"cli_detect\",\"arguments\":{}}}");
                sw.Stop();

                using (var doc = JsonDocument.Parse(respLine))
                {
                    var res = doc.RootElement.GetProperty("result");
                    Assert(!res.GetProperty("isError").GetBoolean(), "cli_detect not error");
                    var text = res.GetProperty("content")[0].GetProperty("text").GetString();
                    using (var payload = JsonDocument.Parse(text))
                    {
                        Assert(payload.RootElement.GetProperty("ok").GetBoolean(), "detect ok=true");
                        Assert(payload.RootElement.GetProperty("verb").GetString() == "detect", "verb=detect");
                    }
                }
                Console.WriteLine("  [metric] cli_detect RTT: " + sw.Elapsed.TotalMilliseconds.ToString("F2") + " ms");
            }
            finally { Cleanup(root); }
        }

        private static async Task TestMcpCliDaemonAndRunPipeAsync()
        {
            var env = CreateSandbox(out var root);
            var pipeName = "start-cli-test-cad-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            env.GetEnv = k =>
            {
                if (k == "START_CLI_PIPE_CAD") return pipeName;
                if (k == "ANTIGRAVITY_AGENT") return "1";
                if (k == "PATH") return Path.Combine(root, "bin");
                return null;
            };

            try
            {
                using (var server = new CliDaemonServer(
                    pipeName,
                    req => new CliDaemonResponse
                    {
                        Ok = true,
                        ExitCode = 0,
                        Stdout = JsonSerializer.Serialize(new { ok = true, from = "daemon-pipe", argCount = req.Args?.Length ?? 0 })
                    },
                    idleTimeoutMs: 15000))
                {
                    server.Start();

                    // 1. cli_daemon status -> running: true
                    var statusLine = await McpServer.HandleLineAsync(env,
                        "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"cli_daemon\",\"arguments\":{\"cli\":\"cad\",\"action\":\"status\"}}}");
                    using (var doc = JsonDocument.Parse(statusLine))
                    {
                        var text = doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString();
                        using (var p = JsonDocument.Parse(text))
                        {
                            Assert(p.RootElement.GetProperty("running").GetBoolean(), "daemon status running=true");
                            Assert(p.RootElement.GetProperty("daemonPid").GetInt32() > 0, "daemonPid > 0");
                        }
                    }

                    // 2. cli_run fast path -> transport: daemon, < 50 ms
                    var sw = Stopwatch.StartNew();
                    var runLine = await McpServer.HandleLineAsync(env,
                        "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"cli_run\",\"arguments\":{\"cli\":\"cad\",\"args\":[\"layers\",\"--json\"]}}}");
                    sw.Stop();
                    var rttMs = sw.Elapsed.TotalMilliseconds;

                    using (var doc = JsonDocument.Parse(runLine))
                    {
                        var res = doc.RootElement.GetProperty("result");
                        Assert(!res.GetProperty("isError").GetBoolean(), "cli_run not error");
                        var text = res.GetProperty("content")[0].GetProperty("text").GetString();
                        using (var p = JsonDocument.Parse(text))
                        {
                            Assert(p.RootElement.GetProperty("ok").GetBoolean(), "cli_run ok=true");
                            Assert(p.RootElement.GetProperty("transport").GetString() == "daemon", "transport=daemon");
                            Assert(p.RootElement.GetProperty("output").GetProperty("from").GetString() == "daemon-pipe", "output from daemon");
                            Assert(p.RootElement.GetProperty("output").GetProperty("argCount").GetInt32() == 2, "args forwarded");
                        }
                    }
                    Assert(rttMs < 50.0, "daemon RTT expected < 50 ms, got " + rttMs.ToString("F2") + " ms");
                    Console.WriteLine("  [metric] cli_run daemon pipe RTT: " + rttMs.ToString("F2") + " ms");

                    // 3. cli_daemon stop -> stopped: true, then status -> running: false
                    var stopLine = await McpServer.HandleLineAsync(env,
                        "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"cli_daemon\",\"arguments\":{\"cli\":\"cad\",\"action\":\"stop\"}}}");
                    using (var doc = JsonDocument.Parse(stopLine))
                    {
                        var text = doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString();
                        using (var p = JsonDocument.Parse(text))
                            Assert(p.RootElement.GetProperty("stopped").GetBoolean(), "daemon stopped=true");
                    }

                    Assert(server.WaitForExit(3000), "daemon server exited after stop");
                }
            }
            finally { Cleanup(root); }
        }

        private static async Task TestMcpCliBatchProportionalAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                // Prepare dummy local shims so ResolveCliLaunch succeeds without touching real system binaries
                var cadDir = Path.Combine(env.InstallRoot, "autocad-cli");
                var solidDir = Path.Combine(env.InstallRoot, "solidworks-cli");
                Directory.CreateDirectory(cadDir);
                Directory.CreateDirectory(solidDir);
                File.WriteAllText(Path.Combine(cadDir, "cad.cmd"), "@echo off\r\n");
                File.WriteAllText(Path.Combine(solidDir, "solid.cmd"), "@echo off\r\n");

                // Prevent accidentally hitting a live local daemon on the dev machine
                env.GetEnv = k =>
                {
                    if (k == "START_CLI_PIPE_CAD") return "start-cli-absent-cad-" + Guid.NewGuid().ToString("N");
                    if (k == "START_CLI_PIPE_SOLID") return "start-cli-absent-solid-" + Guid.NewGuid().ToString("N");
                    if (k == "ANTIGRAVITY_AGENT") return "1";
                    return null;
                };

                var smallPayload = "{\"ok\":true,\"small\":\"100pct-intact\"}";
                var hugeLines = new List<string>();
                for (var i = 0; i < 400; i++)
                    hugeLines.Add("line-" + i.ToString("D4") + ": " + new string('X', 42));
                var hugePayload = string.Join("\n", hugeLines);
                var hugeBytes = Encoding.UTF8.GetByteCount(hugePayload);
                Assert(hugeBytes >= 20000, "fixture hugePayload >= 20 KB");

                env.RunProcess = (exe, args, wd) =>
                {
                    var joined = string.Join(" ", args ?? Array.Empty<string>());
                    if (joined.Contains("cad.cmd"))
                        return new ProcessResult { ExitCode = 0, StdOut = smallPayload };
                    return new ProcessResult { ExitCode = 0, StdOut = hugePayload };
                };

                var reqJson = JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 99,
                    method = "tools/call",
                    @params = new
                    {
                        name = "cli_batch",
                        arguments = new
                        {
                            maxBytes = 4000,
                            parallel = true,
                            calls = new object[]
                            {
                                new { cli = "cad", args = new[] { "info" } },
                                new { cli = "solid", args = new[] { "tree" } }
                            }
                        }
                    }
                });

                var respLine = await McpServer.HandleLineAsync(env, reqJson);
                using (var doc = JsonDocument.Parse(respLine))
                {
                    var res = doc.RootElement.GetProperty("result");
                    Assert(!res.GetProperty("isError").GetBoolean(), "cli_batch not error");
                    var batchText = res.GetProperty("content")[0].GetProperty("text").GetString();
                    var batchUtf8Bytes = Encoding.UTF8.GetByteCount(batchText);
                    Assert(batchUtf8Bytes <= 4000, "cli_batch output <= 4000 B, got " + batchUtf8Bytes);

                    using (var batchDoc = JsonDocument.Parse(batchText))
                    {
                        var results = batchDoc.RootElement.GetProperty("results");
                        Assert(results.GetArrayLength() == 2, "2 batch items");

                        var item0 = results[0];
                        Assert(!item0.GetProperty("truncated").GetBoolean(), "small item must NOT be truncated");
                        Assert(item0.GetProperty("output").GetString() == smallPayload, "small item 100% intact");

                        var item1 = results[1];
                        Assert(item1.GetProperty("truncated").GetBoolean(), "huge item must be truncated");
                        var spillPath = item1.GetProperty("fullOutputPath").GetString();
                        Assert(!string.IsNullOrWhiteSpace(spillPath) && File.Exists(spillPath), "spill file exists");
                        Assert(File.ReadAllText(spillPath, Encoding.UTF8) == hugePayload, "spill file holds full 20KB output");
                        var budgetNote = item1.GetProperty("budgetNote").GetString();
                        Assert(budgetNote.Contains("/") && budgetNote.EndsWith(" B]"), "budgetNote shows [shown/total B]: " + budgetNote);
                        var outText = item1.GetProperty("output").GetString();
                        Assert(outText.Contains("line-0000:") && outText.Contains("line-0399:"), "head + tail lines preserved");
                    }
                }
            }
            finally { Cleanup(root); }
        }

        private static Task TestUtf8SubprocessIoAsync()
        {
            // A3: Verify HubEnvironment.DefaultRunProcess decodes UTF-8 stdout without U+FFFD
            var sample = "Documentação técnica: ação, revisão, elétrico";
            var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(sample));
            var psCmd = "[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false); " +
                        "[Console]::Write([System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + b64 + "')))";
            var res = HubEnvironment.DefaultRunProcess("pwsh", new[] { "-NoProfile", "-Command", psCmd }, null);
            Assert(res.ExitCode == 0, "pwsh utf8 helper exit 0, stderr: " + res.StdErr);
            Assert(!res.StdOut.Contains('\uFFFD'), "stdout must not contain U+FFFD, got: " + res.StdOut);
            Assert(res.StdOut.Contains("Documentação") && res.StdOut.Contains("ação") && res.StdOut.Contains("elétrico"),
                "stdout must preserve PT-BR UTF-8 accents, got: " + res.StdOut);
            return Task.CompletedTask;
        }

        private static async Task TestA1AssemblyVersionAndWorkerDiagnosticsAsync()
        {
            // 1. Assembly version comes single-sourced from Start.Cli.csproj (not hardcoded)
            var expectedVer = Catalog.HubVersion;
            Assert(!string.IsNullOrWhiteSpace(expectedVer) && expectedVer != "0.0.0", "HubVersion must resolve from csproj, got " + expectedVer);
            var verOut = HubCommands.Version();
            var verJson = HubCommands.Serialize(verOut.Payload);
            Assert(verJson.Contains("\"version\":\"" + expectedVer + "\""), "codyte version must report " + expectedVer);

            var env = CreateSandbox(out var root);
            try
            {
                // MCP initialize handshake reports HubVersion
                var initResp = await McpServer.HandleLineAsync(env,
                    "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2024-11-05\"}}");
                using (var doc = JsonDocument.Parse(initResp))
                {
                    var v = doc.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("version").GetString();
                    Assert(v == expectedVer, "MCP serverInfo.version must be " + expectedVer + ", got " + v);
                }

                // 2. Auto-detect single installed TIA Portal major (V19)
                Directory.CreateDirectory(Path.Combine(root, "pf", "Siemens", "Automation", "Portal V19"));
                var detectedMajor = McpServer.ResolveWorkerMajor(env, "tia");
                Assert(detectedMajor == 19, "ResolveWorkerMajor must detect V19 when only V19 installed, got " + detectedMajor);

                // 3. Fail-fast when spawned daemon worker exits immediately with non-zero code (incompatible --daemon-serve)
                var tiaDir = Path.Combine(env.InstallRoot, "tia-portal-cli");
                Directory.CreateDirectory(tiaDir);
                var fakeWorkerCmd = Path.Combine(tiaDir, "tia.cmd");
                File.WriteAllText(fakeWorkerCmd, "@echo off\r\nexit /b 2\r\n", Encoding.ASCII);

                var pipeName = "start-cli-test-incompat-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                env.GetEnv = k =>
                {
                    if (k == "START_CLI_PIPE_TIA") return pipeName;
                    return null;
                };

                var sw = Stopwatch.StartNew();
                var startLine = await McpServer.HandleLineAsync(env,
                    "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"cli_daemon\",\"arguments\":{\"cli\":\"tia\",\"action\":\"start\"}}}");
                sw.Stop();

                Assert(sw.ElapsedMilliseconds < 2500, "Incompatible --daemon-serve must fail fast (< 2500ms), took " + sw.ElapsedMilliseconds + "ms");
                using (var doc = JsonDocument.Parse(startLine))
                {
                    var res = doc.RootElement.GetProperty("result");
                    Assert(res.GetProperty("isError").GetBoolean(), "incompatible daemon start must be error");
                    var text = res.GetProperty("content")[0].GetProperty("text").GetString();
                    using (var p = JsonDocument.Parse(text))
                    {
                        Assert(!p.RootElement.GetProperty("ok").GetBoolean(), "ok=false");
                        Assert(p.RootElement.GetProperty("incompatibleDaemonServe").GetBoolean(), "incompatibleDaemonServe=true");
                        Assert(p.RootElement.GetProperty("earlyExitCode").GetInt32() == 2, "earlyExitCode=2");
                        Assert(p.RootElement.GetProperty("workerMajor").GetInt32() == 19, "workerMajor=19 reported");
                        Assert(!p.RootElement.GetProperty("runtimeCompatible").GetBoolean(), "runtimeCompatible=false");
                    }
                }
            }
            finally { Cleanup(root); }
        }

        private static async Task TestA2DaemonExecDeadlineNoRetryAndRecoveryAsync()
        {
            var env = CreateSandbox(out var root);
            var pipeName = "start-cli-test-a2-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var fallbackCalls = 0;

            var tiaDir = Path.Combine(env.InstallRoot, "tia-portal-cli");
            Directory.CreateDirectory(tiaDir);
            File.WriteAllText(Path.Combine(tiaDir, "tia.cmd"), "@echo off\r\n", Encoding.ASCII);

            env.GetEnv = k => k == "START_CLI_PIPE_TIA" ? pipeName : null;
            env.RunProcess = (exe, a, wd) =>
            {
                Interlocked.Increment(ref fallbackCalls);
                return new ProcessResult { ExitCode = 0, StdOut = "{\"fallback\":true}" };
            };

            try
            {
                using (var server = new CliDaemonServer(
                    pipeName,
                    req =>
                    {
                        if (req.Args != null && req.Args.Length > 0 && req.Args[0] == "slow")
                        {
                            Thread.Sleep(400);
                            return new CliDaemonResponse { Ok = true, ExitCode = 0, Stdout = "{\"done\":\"slow\"}" };
                        }
                        return new CliDaemonResponse
                        {
                            Ok = true,
                            ExitCode = 0,
                            Stdout = "{\"done\":\"fast\"}",
                            Extra = new Dictionary<string, object> { { "workerMajor", 19 }, { "runtimeCompatible", true } }
                        };
                    },
                    idleTimeoutMs: 15000))
                {
                    server.Start();

                    // 1. Short execTimeoutMs=80 on 400ms slow op -> returns timeout with requestId, opStatus="running", NO fallback!
                    var sw = Stopwatch.StartNew();
                    var timeoutLine = await McpServer.HandleLineAsync(env,
                        "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"cli_run\",\"arguments\":{\"cli\":\"tia\",\"args\":[\"slow\"],\"execTimeoutMs\":80,\"connectTimeoutMs\":500}}}");
                    sw.Stop();

                    string reqId;
                    using (var doc = JsonDocument.Parse(timeoutLine))
                    {
                        var res = doc.RootElement.GetProperty("result");
                        Assert(res.GetProperty("isError").GetBoolean(), "exec timeout returns isError=true");
                        var text = res.GetProperty("content")[0].GetProperty("text").GetString();
                        using (var p = JsonDocument.Parse(text))
                        {
                            Assert(!p.RootElement.GetProperty("ok").GetBoolean(), "ok=false on timeout");
                            Assert(p.RootElement.GetProperty("exitCode").GetInt32() == 124, "exitCode=124 on timeout");
                            Assert(p.RootElement.GetProperty("timedOut").GetBoolean(), "timedOut=true");
                            Assert(p.RootElement.GetProperty("transport").GetString() == "daemon", "transport=daemon");
                            reqId = p.RootElement.GetProperty("requestId").GetString();
                            Assert(!string.IsNullOrWhiteSpace(reqId), "requestId returned");
                            var opSt = p.RootElement.GetProperty("opStatus").GetString();
                            Assert(opSt == "running" || opSt == "queued", "opStatus is running/queued, got " + opSt);
                        }
                    }
                    Assert(fallbackCalls == 0, "CRITICAL: must NEVER auto-retry or fall back to standalone process after daemon dispatch");

                    // 2. Non-blocking status query while slow op is still running
                    var midStatusLine = await McpServer.HandleLineAsync(env,
                        "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"cli_daemon\",\"arguments\":{\"cli\":\"tia\",\"action\":\"status\",\"requestId\":\"" + reqId + "\"}}}");
                    using (var doc = JsonDocument.Parse(midStatusLine))
                    {
                        var text = doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString();
                        using (var p = JsonDocument.Parse(text))
                        {
                            Assert(p.RootElement.GetProperty("running").GetBoolean(), "daemon still running");
                            var opSt = p.RootElement.GetProperty("opStatus").GetString();
                            Assert(opSt == "running" || opSt == "completed", "status query returned valid opStatus: " + opSt);
                        }
                    }

                    // 3. Wait for slow op to finish, verify status="completed" and worker recovery on next call
                    Thread.Sleep(450);
                    var doneStatusLine = await McpServer.HandleLineAsync(env,
                        "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"cli_daemon\",\"arguments\":{\"cli\":\"tia\",\"action\":\"status\",\"requestId\":\"" + reqId + "\"}}}");
                    int firstPid;
                    using (var doc = JsonDocument.Parse(doneStatusLine))
                    {
                        var text = doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString();
                        using (var p = JsonDocument.Parse(text))
                        {
                            Assert(p.RootElement.GetProperty("opStatus").GetString() == "completed", "opStatus eventually completed");
                            firstPid = p.RootElement.GetProperty("daemonPid").GetInt32();
                        }
                    }

                    var fastLine = await McpServer.HandleLineAsync(env,
                        "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"tools/call\",\"params\":{\"name\":\"cli_run\",\"arguments\":{\"cli\":\"tia\",\"args\":[\"fast\"]}}}");
                    using (var doc = JsonDocument.Parse(fastLine))
                    {
                        var text = doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString();
                        using (var p = JsonDocument.Parse(text))
                        {
                            Assert(p.RootElement.GetProperty("ok").GetBoolean(), "subsequent fast call succeeded");
                            Assert(p.RootElement.GetProperty("daemonPid").GetInt32() == firstPid, "same daemon worker recovered and served next call");
                            Assert(p.RootElement.GetProperty("workerMajor").GetInt32() == 19, "workerMajor=19 echoed from extra");
                        }
                    }
                    Assert(fallbackCalls == 0, "still zero fallback process calls");
                }
            }
            finally { Cleanup(root); }
        }

        private static async Task TestA5BenchShimVsDaemonAsync()
        {
            var env = CreateSandbox(out var root);
            var pipeName = "start-cli-test-bench-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                var cadDir = Path.Combine(env.InstallRoot, "autocad-cli");
                Directory.CreateDirectory(cadDir);
                File.WriteAllText(Path.Combine(cadDir, "cad.cmd"), "@echo off\r\n", Encoding.ASCII);
                env.GetEnv = k => k == "START_CLI_PIPE_CAD" ? pipeName : null;

                // Dry-run
                var dry = await HubCommands.BenchAsync(env, new[] { "cad", "--runs", "3", "--dry-run" });
                Assert(dry.ExitCode == 0, "bench dry-run exit 0");
                Assert(HubCommands.Serialize(dry.Payload).Contains("\"dryRun\":true"), "bench dry-run flag");

                using (var server = new CliDaemonServer(
                    pipeName,
                    req => new CliDaemonResponse { Ok = true, ExitCode = 0, Stdout = "{\"ok\":true}" },
                    idleTimeoutMs: 15000))
                {
                    server.Start();
                    var res = await HubCommands.BenchAsync(env, new[] { "cad", "--runs", "3", "--args", "info", "--compare", "shim,daemon" });
                    Assert(res.ExitCode == 0, "bench apply exit 0");
                    var json = HubCommands.Serialize(res.Payload);
                    Assert(Encoding.UTF8.GetByteCount(json) <= CliOutputGuard.AntigravityMaxBytes, "bench output <= 9.5 KB");

                    using (var doc = JsonDocument.Parse(json))
                    {
                        var r = doc.RootElement;
                        Assert(r.GetProperty("ok").GetBoolean(), "bench ok=true");
                        Assert(r.GetProperty("parityOk").GetBoolean(), "parityOk=true");
                        var results = r.GetProperty("results");
                        var shim = results.GetProperty("shim");
                        var daemon = results.GetProperty("daemon");
                        Assert(shim.GetProperty("available").GetBoolean() && shim.GetProperty("samples").GetArrayLength() == 3, "shim 3 samples");
                        Assert(daemon.GetProperty("available").GetBoolean() && daemon.GetProperty("samples").GetArrayLength() == 3, "daemon 3 samples");
                        Assert(daemon.GetProperty("samples")[0].TryGetProperty("connectMs", out _), "connectMs present");
                        Assert(daemon.GetProperty("samples")[0].TryGetProperty("execMs", out _), "execMs present");
                        Assert(daemon.GetProperty("samples")[0].TryGetProperty("totalMs", out _), "totalMs present");
                    }
                }
            }
            finally { Cleanup(root); }
        }

        private static async Task TestPathSafetyAndUniversalUpdateAsync()
        {
            var projZip = MakeZip(("proj.cmd", "@echo off\r\necho {\"ok\":true}\r\n"), ("SKILL.md", "# Proj v2\n"));
            var projSha = HubCommands.ComputeSha256Hex(projZip);
            var cadZip = MakeZip(("cad.cmd", "@echo off\r\necho {\"ok\":true}\r\n"), ("cad.lic", "SHOULD-NOT-OVERWRITE"), ("SKILL.md", "# CAD v2\n"));
            var cadSha = HubCommands.ComputeSha256Hex(cadZip);
            var hubZip = MakeZip(("SKILL.md", "# Codyte v" + Catalog.HubVersion + "\n"));
            var hubSha = HubCommands.ComputeSha256Hex(hubZip);

            var handler = new MockHttpHandler(req =>
            {
                var p = req.RequestUri.AbsolutePath;
                if (p == "/proj-cli/latest.json")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { version = "2.0.0", sha256 = projSha }), Encoding.UTF8, "application/json") };
                if (p == "/proj-cli/pacote.zip")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(projZip) };
                if (p == "/autocad-cli/latest.json")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { version = "2.0.0", sha256 = cadSha }), Encoding.UTF8, "application/json") };
                if (p == "/autocad-cli/pacote.zip")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(cadZip) };
                if (p == "/codyte/latest.json")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { version = Catalog.HubVersion, sha256 = hubSha }), Encoding.UTF8, "application/json") };
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            // 1. PATH safety: EnsureShim must preserve existing native .exe and external managed .cmd
            var pathEnv = CreateSandbox(out var pathRoot);
            try
            {
                Directory.CreateDirectory(pathEnv.LocalBinDir);
                var existingTiaExe = Path.Combine(pathEnv.LocalBinDir, "tia.exe");
                File.WriteAllText(existingTiaExe, "NATIVE-TIA-EXE");
                var tiaDest = Path.Combine(pathEnv.InstallRoot, "tia-portal-cli");
                Directory.CreateDirectory(tiaDest);
                File.WriteAllText(Path.Combine(tiaDest, "tia.cmd"), "@echo off\r\n");
                var returnedTia = HubCommands.EnsureShim(pathEnv, Catalog.FindProduct("tia"), tiaDest);
                Assert(returnedTia == existingTiaExe, "EnsureShim must preserve existing tia.exe in LocalBinDir");
                Assert(!File.Exists(Path.Combine(pathEnv.LocalBinDir, "tia.cmd")), "EnsureShim must not create shadowing tia.cmd next to tia.exe");

                var extSolidDir = Path.Combine(pathEnv.UserProfileDir, ".agents", "skills", "solid");
                Directory.CreateDirectory(extSolidDir);
                var extSolidExe = Path.Combine(extSolidDir, "solid.exe");
                File.WriteAllText(extSolidExe, "EXT-SOLID");
                var extSolidShim = Path.Combine(pathEnv.LocalBinDir, "solid.cmd");
                var extShimBody = "@echo off\r\n\"" + extSolidExe + "\" %*\r\n";
                File.WriteAllText(extSolidShim, extShimBody, Encoding.ASCII);
                var solidDest = Path.Combine(pathEnv.InstallRoot, "solidworks-cli");
                Directory.CreateDirectory(solidDest);
                File.WriteAllText(Path.Combine(solidDest, "solid.cmd"), "@echo off\r\n");
                HubCommands.EnsureShim(pathEnv, Catalog.FindProduct("solid"), solidDest);
                Assert(File.ReadAllText(extSolidShim) == extShimBody, "EnsureShim must not clobber externally managed shim");
            }
            finally { Cleanup(pathRoot); }

            // 2. Universal 1-command update (defaulting to --all)
            var env = CreateSandbox(out var root, handler);
            try
            {
                var projDir = Path.Combine(env.InstallRoot, "proj-cli");
                Directory.CreateDirectory(projDir);
                File.WriteAllText(Path.Combine(projDir, "proj.cmd"), "@echo off\r\n");

                var cadDir = Path.Combine(env.InstallRoot, "autocad-cli");
                Directory.CreateDirectory(cadDir);
                File.WriteAllText(Path.Combine(cadDir, "cad.cmd"), "@echo off\r\n");
                File.WriteAllText(Path.Combine(cadDir, "cad.lic"), "REAL-CUSTOMER-LICENSE");

                // Dry-run: update-available, no mutation
                var dry = await HubCommands.UpdateAsync(env, Array.Empty<string>());
                Assert(dry.ExitCode == 0, "update dry-run exit 0");
                var dryJson = HubCommands.Serialize(dry.Payload);
                Assert(dryJson.Contains("\"pathPreserved\":true"), "pathPreserved=true reported");
                Assert(dryJson.Contains("\"status\":\"up-to-date\""), "codyte " + Catalog.HubVersion + " is up-to-date");
                Assert(dryJson.Contains("\"status\":\"update-available\""), "proj & cad report update-available");
                Assert(!File.Exists(Path.Combine(projDir, "SKILL.md")), "dry-run must not extract");

                // Apply: updates proj + cad, preserves cad.lic, syncs proj skill
                var apply = await HubCommands.UpdateAsync(env, new[] { "--apply" });
                Assert(apply.ExitCode == 0, "update --apply exit 0");
                var applyJson = HubCommands.Serialize(apply.Payload);
                Assert(applyJson.Contains("\"status\":\"updated\""), "proj & cad updated");
                Assert(File.ReadAllText(Path.Combine(cadDir, "cad.lic")) == "REAL-CUSTOMER-LICENSE", "CRITICAL: cad.lic must be preserved across update!");
                Assert(File.Exists(Path.Combine(env.UserProfileDir, ".claude", "skills", "proj", "SKILL.md")), "proj skill auto-synced after update");

                // Second run: idempotent up-to-date
                var second = await HubCommands.UpdateAsync(env, new[] { "--apply" });
                Assert(second.ExitCode == 0, "second update exit 0");
                var secondJson = HubCommands.Serialize(second.Payload);
                Assert(!secondJson.Contains("\"status\":\"updated\""), "second run must report up-to-date, not re-update");
            }
            finally { Cleanup(root); }
        }

        private static async Task TestProfileAndMcpReadOnlyGuardAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                var projDir = Path.Combine(root, "plant-project");
                var nestedDir = Path.Combine(projDir, "plc", "sub");
                Directory.CreateDirectory(nestedDir);

                // 1. profile show when missing -> found: false
                var missing = HubCommands.Profile(env, new[] { "show", "--dir", nestedDir });
                Assert(missing.ExitCode == 0, "profile show missing exits 0");
                Assert(HubCommands.Serialize(missing.Payload).Contains("\"found\":false"), "reports found=false");

                // 2. profile init dry-run -> does not create file
                var initDry = HubCommands.Profile(env, new[] { "init", "--dir", projDir });
                Assert(initDry.ExitCode == 0, "profile init dry-run exits 0");
                Assert(!File.Exists(Path.Combine(projDir, ".codyte.json")), "dry-run must not write .codyte.json");

                // 3. profile init --apply -> creates .codyte.json with readOnly: true
                var initApply = HubCommands.Profile(env, new[] { "init", "--dir", projDir, "--apply" });
                Assert(initApply.ExitCode == 0, "profile init --apply exits 0");
                var profilePath = Path.Combine(projDir, ".codyte.json");
                Assert(File.Exists(profilePath), ".codyte.json created");

                // 4. Non-destructive re-init without --force
                var originalText = File.ReadAllText(profilePath, Encoding.UTF8);
                var reInit = HubCommands.Profile(env, new[] { "init", "--dir", projDir, "--apply" });
                Assert(reInit.ExitCode == 0 && HubCommands.Serialize(reInit.Payload).Contains("\"action\":\"skipped-exists\""),
                    "re-init without --force must skip");
                Assert(File.ReadAllText(profilePath, Encoding.UTF8) == originalText, "existing .codyte.json preserved");

                // 5. profile show walks up from nestedDir
                var showNested = HubCommands.Profile(env, new[] { "show", "--dir", nestedDir });
                Assert(showNested.ExitCode == 0, "profile show from nested exits 0");
                var showJson = HubCommands.Serialize(showNested.Payload);
                Assert(showJson.Contains("\"found\":true") && showJson.Contains("\"readOnly\":true"), "walk-up found readOnly profile");

                // 6. profile validate passes on clean template
                var valOk = HubCommands.Profile(env, new[] { "validate", "--dir", nestedDir });
                Assert(valOk.ExitCode == 0 && HubCommands.Serialize(valOk.Payload).Contains("\"valid\":true"), "clean template validates");

                // 7. MCP readOnly enforcement blocks --apply and mutating verbs on cli_run and cli_batch
                var tiaDir = Path.Combine(env.InstallRoot, "tia-portal-cli");
                Directory.CreateDirectory(tiaDir);
                File.WriteAllText(Path.Combine(tiaDir, "tia.cmd"), "@echo off\r\n", Encoding.ASCII);
                env.GetEnv = k => k == "START_CLI_PIPE_TIA" ? "start-cli-absent-ro-" + Guid.NewGuid().ToString("N") : null;
                var procCalls = 0;
                env.RunProcess = (exe, a, wd) =>
                {
                    Interlocked.Increment(ref procCalls);
                    return new ProcessResult { ExitCode = 0, StdOut = "{\"ok\":true}" };
                };

                var blockedRunReq = JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 1,
                    method = "tools/call",
                    @params = new
                    {
                        name = "cli_run",
                        arguments = new { cli = "tia", args = new[] { "block-import", "--apply" }, cwd = nestedDir }
                    }
                });
                var blockedRunResp = await McpServer.HandleLineAsync(env, blockedRunReq);
                using (var doc = JsonDocument.Parse(blockedRunResp))
                {
                    var res = doc.RootElement.GetProperty("result");
                    Assert(res.GetProperty("isError").GetBoolean(), "blocked cli_run returns isError=true");
                    var text = res.GetProperty("content")[0].GetProperty("text").GetString();
                    using (var p = JsonDocument.Parse(text))
                    {
                        Assert(!p.RootElement.GetProperty("ok").GetBoolean(), "ok=false");
                        Assert(p.RootElement.GetProperty("code").GetString() == "PROFILE_READ_ONLY_BLOCKED",
                            "code must be PROFILE_READ_ONLY_BLOCKED");
                    }
                }
                Assert(procCalls == 0, "blocked mutating call must NOT invoke subprocess");

                // cli_batch: read-only call succeeds, --apply call is blocked with PROFILE_READ_ONLY_BLOCKED
                var batchReq = JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 2,
                    method = "tools/call",
                    @params = new
                    {
                        name = "cli_batch",
                        arguments = new
                        {
                            parallel = false,
                            calls = new object[]
                            {
                                new { cli = "tia", args = new[] { "info" }, cwd = nestedDir },
                                new { cli = "tia", args = new[] { "sync", "--apply" }, cwd = nestedDir }
                            }
                        }
                    }
                });
                var batchResp = await McpServer.HandleLineAsync(env, batchReq);
                using (var doc = JsonDocument.Parse(batchResp))
                {
                    var text = doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString();
                    using (var p = JsonDocument.Parse(text))
                    {
                        var results = p.RootElement.GetProperty("results");
                        Assert(results[0].GetProperty("ok").GetBoolean(), "read-only info call allowed");
                        Assert(!results[1].GetProperty("ok").GetBoolean(), "mutating batch item blocked");
                        Assert(results[1].GetProperty("code").GetString() == "PROFILE_READ_ONLY_BLOCKED", "batch item reports PROFILE_READ_ONLY_BLOCKED");
                    }
                }
                Assert(procCalls == 1, "only the read-only call should have executed");

                // 8. profile validate reports missing docRoots and aliasesFile
                File.WriteAllText(profilePath, JsonSerializer.Serialize(new
                {
                    schema = "codyte-profile/v1",
                    projectName = "plant-project",
                    docRoots = new[] { "./missing-docs" },
                    aliasesFile = "./missing-aliases.json",
                    readOnly = false
                }), Encoding.UTF8);

                var valBad = HubCommands.Profile(env, new[] { "validate", "--dir", projDir });
                Assert(valBad.ExitCode == 1, "invalid paths must fail validation");
                var valBadJson = HubCommands.Serialize(valBad.Payload);
                Assert(valBadJson.Contains("\"valid\":false") && valBadJson.Contains("docRoots") && valBadJson.Contains("aliasesFile"),
                    "validation reports docRoots and aliasesFile issues");

                // 9. When readOnly is false, --apply is allowed
                var allowedRunResp = await McpServer.HandleLineAsync(env, blockedRunReq);
                using (var doc = JsonDocument.Parse(allowedRunResp))
                {
                    var res = doc.RootElement.GetProperty("result");
                    Assert(!res.GetProperty("isError").GetBoolean(), "readOnly=false allows --apply");
                }
                Assert(procCalls == 2, "subprocess executed when readOnly=false");
            }
            finally { Cleanup(root); }
        }

        private static Task TestTraceMockedProjAndTiaAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                var projWorkDir = Path.Combine(root, "trace-proj");
                Directory.CreateDirectory(projWorkDir);
                File.WriteAllText(Path.Combine(projWorkDir, ".codyte.json"), JsonSerializer.Serialize(new
                {
                    schema = "codyte-profile/v1",
                    projectName = "trace-proj",
                    workerMajor = 19,
                    docRoots = new[] { "." },
                    approvedSources = new[] { "IO-List-RevB.xlsx" },
                    readOnly = true
                }), Encoding.UTF8);

                // Install dummy proj and tia shims (cad and elipse intentionally absent)
                var projCliDir = Path.Combine(env.InstallRoot, "proj-cli");
                var tiaCliDir = Path.Combine(env.InstallRoot, "tia-portal-cli");
                Directory.CreateDirectory(projCliDir);
                Directory.CreateDirectory(tiaCliDir);
                File.WriteAllText(Path.Combine(projCliDir, "proj.cmd"), "@echo off\r\n", Encoding.ASCII);
                File.WriteAllText(Path.Combine(tiaCliDir, "tia.cmd"), "@echo off\r\n", Encoding.ASCII);

                var callCount = 0;
                var tiaReturnsMatch = true;
                var tiaOffline = false;
                env.RunProcess = (exe, a, wd) =>
                {
                    callCount++;
                    var joined = string.Join(" ", a ?? Array.Empty<string>());
                    if (joined.Contains("proj.cmd"))
                    {
                        return new ProcessResult
                        {
                            ExitCode = 0,
                            StdOut = "{\"ok\":true,\"matches\":[{\"file\":\"IO-List-RevB.xlsx\",\"sheet\":\"AI\",\"tag\":\"FT-101\",\"address\":\"IW100\"}]}"
                        };
                    }
                    if (joined.Contains("tia.cmd"))
                    {
                        if (tiaOffline)
                            return new ProcessResult { ExitCode = 4, StdErr = "No attached TIA Portal session" };
                        if (!tiaReturnsMatch)
                            return new ProcessResult { ExitCode = 0, StdOut = "{\"ok\":true,\"matches\":[]}" };
                        return new ProcessResult
                        {
                            ExitCode = 0,
                            StdOut = "{\"ok\":true,\"matches\":[{\"block\":\"FB_FlowCtrl\",\"tag\":\"FT-101\",\"address\":\"%IW100\"}]}"
                        };
                    }
                    return new ProcessResult { ExitCode = 1, StdErr = "unexpected cli" };
                };

                // 1. Dry-run does not spawn any process
                var dry = HubCommands.Trace(env, new[] { "FT-101", "--dir", projWorkDir, "--dry-run" });
                Assert(dry.ExitCode == 0 && callCount == 0, "trace --dry-run must not spawn processes");

                // 2. Both proj and tia find FT-101 -> no broken links, complete=true
                var full = HubCommands.Trace(env, new[] { "FT-101", "--dir", projWorkDir });
                Assert(full.ExitCode == 0, "trace exit 0");
                var fullJson = HubCommands.Serialize(full.Payload);
                Assert(Encoding.UTF8.GetByteCount(fullJson) <= CliOutputGuard.AntigravityMaxBytes, "trace output <= 9.5 KB");
                using (var doc = JsonDocument.Parse(fullJson))
                {
                    var chain = doc.RootElement.GetProperty("chain");
                    Assert(chain.GetProperty("docs").GetProperty("matchCount").GetInt32() == 1, "docs 1 match");
                    Assert(chain.GetProperty("plc").GetProperty("matchCount").GetInt32() == 1, "plc 1 match");
                    Assert(chain.GetProperty("plc").GetProperty("workerMajor").GetInt32() == 19, "workerMajor=19 from profile");
                    Assert(chain.GetProperty("hmi").GetProperty("status").GetString() == "not-installed", "hmi marked not-installed");
                    Assert(chain.GetProperty("brokenLinks").GetArrayLength() == 0, "no broken links when both match");
                    Assert(chain.GetProperty("coverage").GetProperty("complete").GetBoolean(), "coverage complete=true");
                }

                // 3. Broken link detection: proj finds tag, tia returns 0 matches
                tiaReturnsMatch = false;
                var broken = HubCommands.Trace(env, new[] { "FT-101", "--dir", projWorkDir });
                Assert(broken.ExitCode == 0, "trace broken link still exits 0");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(broken.Payload)))
                {
                    var chain = doc.RootElement.GetProperty("chain");
                    var links = chain.GetProperty("brokenLinks");
                    Assert(links.GetArrayLength() == 1, "expected 1 broken link");
                    Assert(links[0].GetProperty("from").GetString() == "docs" && links[0].GetProperty("to").GetString() == "plc",
                        "broken link docs -> plc detected");
                    Assert(!chain.GetProperty("coverage").GetProperty("complete").GetBoolean(), "coverage complete=false");
                }

                // 4. Offline TIA does not crash trace
                tiaOffline = true;
                var offline = HubCommands.Trace(env, new[] { "FT-101", "--dir", projWorkDir });
                Assert(offline.ExitCode == 0, "offline discipline must not crash trace");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(offline.Payload)))
                {
                    var plc = doc.RootElement.GetProperty("chain").GetProperty("plc");
                    Assert(plc.GetProperty("status").GetString() == "offline", "plc marked offline");
                }
            }
            finally { Cleanup(root); }
            return Task.CompletedTask;
        }

        private static async Task TestFeedbackRedactionAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                var fakeUserHome = Path.Combine(root, "Users", "JaneEngineer");
                var fakeProjDir = Path.Combine(root, "Customers", "AcmeSecretPlant");
                Directory.CreateDirectory(Path.Combine(fakeUserHome, ".claude"));
                Directory.CreateDirectory(fakeProjDir);
                env.UserProfileDir = fakeUserHome;

                var cadDir = Path.Combine(env.InstallRoot, "autocad-cli");
                Directory.CreateDirectory(cadDir);
                File.WriteAllText(Path.Combine(cadDir, "cad.cmd"), "@echo off\r\n", Encoding.ASCII);
                env.GetEnv = k => k == "START_CLI_PIPE_CAD" ? "start-cli-absent-fb-" + Guid.NewGuid().ToString("N") : null;

                var draftPath = Path.Combine(fakeProjDir, "custom-feedback.md");

                // 1. Dry-run previews without writing file
                var dry = await HubCommands.FeedbackAsync(env, new[] { "--dir", fakeProjDir, "--out", draftPath });
                Assert(dry.ExitCode == 0, "feedback dry-run exit 0");
                Assert(!File.Exists(draftPath), "dry-run must not write draft file");

                // 2. Apply writes locally redacted markdown draft (with optional --bench)
                var applied = await HubCommands.FeedbackAsync(env, new[] { "--dir", fakeProjDir, "--out", draftPath, "--bench", "cad", "--apply" });
                Assert(applied.ExitCode == 0, "feedback --apply exit 0");
                Assert(File.Exists(draftPath), "feedback draft written");

                var md = File.ReadAllText(draftPath, Encoding.UTF8);
                Assert(md.Contains(Catalog.HubVersion), "draft includes Hub version");
                Assert(md.Contains("<PROJECT_DIR>"), "project dir redacted to <PROJECT_DIR>");
                Assert(!md.Contains("AcmeSecretPlant", StringComparison.OrdinalIgnoreCase), "project folder name must be redacted");
                Assert(!md.Contains("JaneEngineer", StringComparison.OrdinalIgnoreCase), "user profile name must be redacted");
                if (!string.IsNullOrWhiteSpace(Environment.MachineName) && Environment.MachineName.Length >= 3)
                    Assert(!md.Contains(Environment.MachineName, StringComparison.OrdinalIgnoreCase), "machine name must be redacted");
                if (!string.IsNullOrWhiteSpace(Environment.UserName) && Environment.UserName.Length >= 3)
                    Assert(!md.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase), "OS username must be redacted");
                Assert(md.Contains("## Benchmark Summary (`cad`)"), "optional bench summary included");

                // Also verify generic C:\Users\<name> redaction helper directly
                var sample = "Error in C:\\Users\\CarlosSecret\\Documents\\proj.ap19 at " + fakeProjDir;
                var redactedSample = HubCommands.RedactFeedbackText(sample, env, fakeProjDir, out var count);
                Assert(count >= 2, "redactions counted");
                Assert(redactedSample.Contains("<USER_HOME>") && redactedSample.Contains("<PROJECT_DIR>"), "both tokens present: " + redactedSample);
                Assert(!redactedSample.Contains("CarlosSecret") && !redactedSample.Contains("AcmeSecretPlant"), "no leaked names: " + redactedSample);
            }
            finally { Cleanup(root); }
        }

        private static async Task TestA4RequestTrackingAndUnknownRequestAsync()
        {
            var env = CreateSandbox(out var root);
            var pipeName = "start-cli-test-a4-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            env.GetEnv = k => k == "START_CLI_PIPE_TIA" ? pipeName : null;

            try
            {
                // 1. Updated CliDaemonServer: timeout -> finishes -> terminal stdout + retentionWindowSec + UNKNOWN_REQUEST
                using (var server = new CliDaemonServer(
                    pipeName,
                    req =>
                    {
                        Thread.Sleep(350);
                        return new CliDaemonResponse
                        {
                            Ok = true,
                            ExitCode = 0,
                            Stdout = "{\"done\":\"slow\",\"value\":42}"
                        };
                    },
                    idleTimeoutMs: 15000))
                {
                    server.Start();

                    var runLine = await McpServer.HandleLineAsync(env,
                        "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"cli_run\",\"arguments\":{\"cli\":\"tia\",\"args\":[\"info\"],\"execTimeoutMs\":80,\"connectTimeoutMs\":500}}}");
                    string reqId;
                    using (var doc = JsonDocument.Parse(runLine))
                    {
                        var p = JsonDocument.Parse(doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()).RootElement;
                        Assert(p.GetProperty("exitCode").GetInt32() == 124, "execTimeoutMs returns 124");
                        Assert(p.GetProperty("timedOut").GetBoolean(), "timedOut=true");
                        reqId = p.GetProperty("requestId").GetString();
                        Assert(!string.IsNullOrWhiteSpace(reqId), "requestId non-empty");
                    }

                    Thread.Sleep(450);

                    var statusLine = await McpServer.HandleLineAsync(env,
                        "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"cli_daemon\",\"arguments\":{\"cli\":\"tia\",\"action\":\"status\",\"requestId\":\"" + reqId + "\"}}}");
                    using (var doc = JsonDocument.Parse(statusLine))
                    {
                        var res = doc.RootElement.GetProperty("result");
                        Assert(!res.GetProperty("isError").GetBoolean(), "completed status not error");
                        using (var p = JsonDocument.Parse(res.GetProperty("content")[0].GetProperty("text").GetString()))
                        {
                            var rootEl = p.RootElement;
                            Assert(rootEl.GetProperty("requestId").GetString() == reqId, "requestId echoed");
                            Assert(rootEl.GetProperty("opStatus").GetString() == "completed", "opStatus=completed");
                            Assert(rootEl.GetProperty("completedOk").GetBoolean(), "completedOk=true");
                            Assert(rootEl.GetProperty("completedExitCode").GetInt32() == 0, "completedExitCode=0");
                            Assert(rootEl.GetProperty("retentionWindowSec").GetInt32() > 0, "retentionWindowSec exposed");
                            Assert(rootEl.GetProperty("output").GetProperty("value").GetInt32() == 42, "terminal result payload returned");
                        }
                    }

                    // Unknown requestId returns UNKNOWN_REQUEST + retentionWindowSec (never requestId:null, opStatus:null)
                    var unknownLine = await McpServer.HandleLineAsync(env,
                        "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"cli_daemon\",\"arguments\":{\"cli\":\"tia\",\"action\":\"status\",\"requestId\":\"missing-req-999\"}}}");
                    using (var doc = JsonDocument.Parse(unknownLine))
                    {
                        var res = doc.RootElement.GetProperty("result");
                        Assert(res.GetProperty("isError").GetBoolean(), "unknown requestId sets isError=true");
                        using (var p = JsonDocument.Parse(res.GetProperty("content")[0].GetProperty("text").GetString()))
                        {
                            var rootEl = p.RootElement;
                            Assert(!rootEl.GetProperty("ok").GetBoolean(), "ok=false");
                            Assert(rootEl.GetProperty("code").GetString() == "UNKNOWN_REQUEST", "code=UNKNOWN_REQUEST");
                            Assert(rootEl.GetProperty("requestId").GetString() == "missing-req-999", "requested id echoed");
                            Assert(rootEl.GetProperty("opStatus").GetString() == "unknown", "opStatus=unknown");
                            Assert(rootEl.GetProperty("retentionWindowSec").GetInt32() > 0, "retentionWindowSec exposed on unknown");
                        }
                    }
                }

                // 2. Simulated legacy daemon that returns requestId:null, opStatus:null on op=status -> Hub tracker still resolves!
                var legacyPipe = "start-cli-test-legacy-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                env.GetEnv = k => k == "START_CLI_PIPE_TIA" ? legacyPipe : null;
                using (var cts = new CancellationTokenSource())
                {
                    var legacyTask = Task.Run(async () =>
                    {
                        for (var conn = 0; conn < 4 && !cts.IsCancellationRequested; conn++)
                        {
                            var pipe = new NamedPipeServerStream(legacyPipe, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                            try
                            {
                                await pipe.WaitForConnectionAsync(cts.Token).ConfigureAwait(false);
                            }
                            catch
                            {
                                pipe.Dispose();
                                break;
                            }
                            var s = pipe;
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    using (s)
                                    using (var reader = new StreamReader(s, new UTF8Encoding(false), false, 4096, true))
                                    using (var writer = new StreamWriter(s, new UTF8Encoding(false), 4096, true) { AutoFlush = true, NewLine = "\n" })
                                    {
                                        var line = await reader.ReadLineAsync().ConfigureAwait(false);
                                        if (string.IsNullOrWhiteSpace(line)) return;
                                        var req = CliDaemonRequest.FromJson(line);
                                        if (req.Op == "status")
                                        {
                                            // Legacy daemon ignores requestId and returns daemon health only (no requestId/opStatus)
                                            await writer.WriteLineAsync("{\"v\":1,\"ok\":true,\"exitCode\":0,\"stdout\":\"\",\"stderr\":\"\",\"daemonPid\":7777,\"uptimeMs\":100,\"requestsServed\":1,\"warm\":true}").ConfigureAwait(false);
                                        }
                                        else
                                        {
                                            await Task.Delay(250).ConfigureAwait(false);
                                            await writer.WriteLineAsync("{\"v\":1,\"ok\":true,\"exitCode\":0,\"stdout\":\"{\\\"legacy\\\":true,\\\"done\\\":99}\",\"stderr\":\"\",\"daemonPid\":7777,\"uptimeMs\":400,\"requestsServed\":2,\"warm\":true}").ConfigureAwait(false);
                                        }
                                    }
                                }
                                catch { }
                            });
                        }
                    });

                    await Task.Delay(60);
                    var legacyRunLine = await McpServer.HandleLineAsync(env,
                        "{\"jsonrpc\":\"2.0\",\"id\":10,\"method\":\"tools/call\",\"params\":{\"name\":\"cli_run\",\"arguments\":{\"cli\":\"tia\",\"args\":[\"info\"],\"execTimeoutMs\":80,\"connectTimeoutMs\":500}}}");
                    string legacyReqId;
                    using (var doc = JsonDocument.Parse(legacyRunLine))
                    {
                        var p = JsonDocument.Parse(doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()).RootElement;
                        legacyReqId = p.GetProperty("requestId").GetString();
                    }

                    await Task.Delay(400);
                    var legacyStatusLine = await McpServer.HandleLineAsync(env,
                        "{\"jsonrpc\":\"2.0\",\"id\":11,\"method\":\"tools/call\",\"params\":{\"name\":\"cli_daemon\",\"arguments\":{\"cli\":\"tia\",\"action\":\"status\",\"requestId\":\"" + legacyReqId + "\"}}}");
                    using (var doc = JsonDocument.Parse(legacyStatusLine))
                    {
                        var res = doc.RootElement.GetProperty("result");
                        Assert(!res.GetProperty("isError").GetBoolean(), "legacy daemon status resolved by Hub tracker");
                        using (var p = JsonDocument.Parse(res.GetProperty("content")[0].GetProperty("text").GetString()))
                        {
                            var rootEl = p.RootElement;
                            Assert(rootEl.GetProperty("requestId").GetString() == legacyReqId, "Hub preserved requestId");
                            Assert(rootEl.GetProperty("opStatus").GetString() == "completed", "Hub captured late completion");
                            Assert(rootEl.GetProperty("completedOk").GetBoolean(), "completedOk=true from Hub late capture");
                            Assert(rootEl.GetProperty("output").GetProperty("done").GetInt32() == 99, "terminal JSON captured from late pipe read");
                            Assert(rootEl.GetProperty("retentionWindowSec").GetInt32() > 0, "retentionWindowSec exposed");
                        }
                    }

                    cts.Cancel();
                }
            }
            finally { Cleanup(root); }
        }

        private static async Task TestA5AllowedClisEnforcementAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                var projWork = Path.Combine(root, "scoped-proj");
                Directory.CreateDirectory(projWork);
                File.WriteAllText(Path.Combine(projWork, ".codyte.json"), JsonSerializer.Serialize(new
                {
                    schema = "codyte-profile/v1",
                    projectName = "scoped-proj",
                    readOnly = true,
                    allowedClis = new[] { "proj" }
                }), Encoding.UTF8);

                var projDir = Path.Combine(env.InstallRoot, "proj-cli");
                var tiaDir = Path.Combine(env.InstallRoot, "tia-portal-cli");
                Directory.CreateDirectory(projDir);
                Directory.CreateDirectory(tiaDir);
                File.WriteAllText(Path.Combine(projDir, "proj.cmd"), "@echo off\r\n", Encoding.ASCII);
                File.WriteAllText(Path.Combine(tiaDir, "tia.cmd"), "@echo off\r\n", Encoding.ASCII);

                env.GetEnv = k =>
                {
                    if (k == "START_CLI_PIPE_TIA") return "start-cli-absent-a5-tia-" + Guid.NewGuid().ToString("N");
                    if (k == "START_CLI_PIPE_PROJ") return "start-cli-absent-a5-proj-" + Guid.NewGuid().ToString("N");
                    return null;
                };

                var executedClis = new List<string>();
                env.RunProcess = (exe, a, wd) =>
                {
                    var joined = string.Join(" ", a ?? Array.Empty<string>());
                    executedClis.Add(joined);
                    if (joined.Contains("proj.cmd"))
                        return new ProcessResult { ExitCode = 0, StdOut = "{\"ok\":true,\"verb\":\"help\"}" };
                    return new ProcessResult { ExitCode = 0, StdOut = "{\"ok\":true}" };
                };

                // 1. cli_run: innocuous read-only `tia --version` MUST be blocked when allowedClis=["proj"]
                var blockedRun = await McpServer.HandleLineAsync(env, JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 1,
                    method = "tools/call",
                    @params = new { name = "cli_run", arguments = new { cli = "tia", args = new[] { "--version" }, cwd = projWork } }
                }));
                using (var doc = JsonDocument.Parse(blockedRun))
                {
                    var res = doc.RootElement.GetProperty("result");
                    Assert(res.GetProperty("isError").GetBoolean(), "disallowed cli_run isError=true");
                    using (var p = JsonDocument.Parse(res.GetProperty("content")[0].GetProperty("text").GetString()))
                    {
                        var rootEl = p.RootElement;
                        Assert(rootEl.GetProperty("code").GetString() == "PROFILE_CLI_NOT_ALLOWED", "code=PROFILE_CLI_NOT_ALLOWED");
                        Assert(rootEl.GetProperty("appliedProfile").GetProperty("projectName").GetString() == "scoped-proj", "appliedProfile present");
                        Assert(rootEl.GetProperty("effectiveTarget").GetProperty("cli").GetString() == "tia", "effectiveTarget.cli=tia");
                    }
                }
                Assert(executedClis.Count == 0, "disallowed tia --version must not invoke process");

                // 2. cli_run: allowed `proj` succeeds and publishes appliedProfile + effectiveTarget
                var allowedRun = await McpServer.HandleLineAsync(env, JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 2,
                    method = "tools/call",
                    @params = new { name = "cli_run", arguments = new { cli = "proj", args = new[] { "help", "--json" }, cwd = projWork } }
                }));
                using (var doc = JsonDocument.Parse(allowedRun))
                {
                    var res = doc.RootElement.GetProperty("result");
                    Assert(!res.GetProperty("isError").GetBoolean(), "allowed proj cli_run succeeds");
                    using (var p = JsonDocument.Parse(res.GetProperty("content")[0].GetProperty("text").GetString()))
                    {
                        var rootEl = p.RootElement;
                        Assert(rootEl.GetProperty("appliedProfile").GetProperty("allowedClis")[0].GetString() == "proj", "appliedProfile.allowedClis exposed");
                        Assert(rootEl.GetProperty("effectiveTarget").GetProperty("cli").GetString() == "proj", "effectiveTarget.cli=proj");
                    }
                }
                Assert(executedClis.Count == 1, "proj executed once");

                // 3. cli_batch: proj allowed, tia blocked with PROFILE_CLI_NOT_ALLOWED
                var batchLine = await McpServer.HandleLineAsync(env, JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 3,
                    method = "tools/call",
                    @params = new
                    {
                        name = "cli_batch",
                        arguments = new
                        {
                            parallel = false,
                            calls = new object[]
                            {
                                new { cli = "proj", args = new[] { "help", "--json" }, cwd = projWork },
                                new { cli = "tia", args = new[] { "--version" }, cwd = projWork }
                            }
                        }
                    }
                }));
                using (var doc = JsonDocument.Parse(batchLine))
                {
                    using (var p = JsonDocument.Parse(doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()))
                    {
                        var results = p.RootElement.GetProperty("results");
                        Assert(results[0].GetProperty("ok").GetBoolean(), "batch proj allowed");
                        Assert(!results[1].GetProperty("ok").GetBoolean(), "batch tia blocked");
                        Assert(results[1].GetProperty("code").GetString() == "PROFILE_CLI_NOT_ALLOWED", "batch item reports PROFILE_CLI_NOT_ALLOWED");
                        Assert(results[1].TryGetProperty("appliedProfile", out _), "batch item exposes appliedProfile");
                        Assert(results[1].TryGetProperty("effectiveTarget", out _), "batch item exposes effectiveTarget");
                    }
                }
                Assert(executedClis.Count == 2, "only proj executed in batch, tia never invoked");

                // 4. trace: respects allowedClis=["proj"], marks tia blocked without spawning tia
                var traceRes = HubCommands.Trace(env, new[] { "FT-101", "--dir", projWork });
                Assert(traceRes.ExitCode == 0, "trace with blocked plc exits 0");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(traceRes.Payload)))
                {
                    var plc = doc.RootElement.GetProperty("chain").GetProperty("plc");
                    Assert(plc.GetProperty("status").GetString() == "blocked", "plc marked blocked");
                    Assert(plc.GetProperty("code").GetString() == "PROFILE_CLI_NOT_ALLOWED", "plc code=PROFILE_CLI_NOT_ALLOWED");
                }
                Assert(!executedClis.Exists(c => c.Contains("tia.cmd")), "trace must never invoke disallowed tia");
            }
            finally { Cleanup(root); }
        }

        private static async Task TestA6TraceCapabilitiesAndBenchParityAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                // --- Part 1: trace capability selection, WinCC Classic, approvedSources, unavailable adapters ---
                var workDir = Path.Combine(root, "trace-a6");
                Directory.CreateDirectory(workDir);
                var screensDir = Path.Combine(workDir, "screens");
                Directory.CreateDirectory(screensDir);
                File.WriteAllText(Path.Combine(screensDir, "Main.xml"), "<Document><Hmi.Screen.Screen/></Document>", Encoding.UTF8);

                File.WriteAllText(Path.Combine(workDir, ".codyte.json"), JsonSerializer.Serialize(new
                {
                    schema = "codyte-profile/v1",
                    projectName = "trace-a6",
                    workerMajor = 19,
                    docRoots = new[] { "." },
                    approvedSources = new[] { "IO-List-RevB.xlsx" },
                    readOnly = true
                }), Encoding.UTF8);

                var projCliDir = Path.Combine(env.InstallRoot, "proj-cli");
                var tiaCliDir = Path.Combine(env.InstallRoot, "tia-portal-cli");
                var cadCliDir = Path.Combine(env.InstallRoot, "autocad-cli");
                Directory.CreateDirectory(projCliDir);
                Directory.CreateDirectory(tiaCliDir);
                Directory.CreateDirectory(Path.Combine(tiaCliDir, "docs"));
                Directory.CreateDirectory(cadCliDir);
                File.WriteAllText(Path.Combine(projCliDir, "proj.cmd"), "@echo off\r\n", Encoding.ASCII);
                File.WriteAllText(Path.Combine(tiaCliDir, "tia.cmd"), "@echo off\r\n", Encoding.ASCII);
                File.WriteAllText(Path.Combine(tiaCliDir, "docs", "VERBS.md"), "- `trace-index`\n- `hmi-property-report`\n- `capabilities`\n", Encoding.UTF8);
                File.WriteAllText(Path.Combine(cadCliDir, "cad.cmd"), "@echo off\r\n", Encoding.ASCII);

                var calls = new List<string>();
                env.RunProcess = (exe, a, wd) =>
                {
                    var joined = string.Join(" ", a ?? Array.Empty<string>());
                    calls.Add(joined);
                    if (joined.Contains("proj.cmd"))
                    {
                        if (joined.Contains("--sources"))
                            return new ProcessResult { ExitCode = 2, StdErr = "proj tag: error: unrecognized arguments: --sources" };
                        return new ProcessResult
                        {
                            ExitCode = 0,
                            StdOut = "{\"ok\":true,\"verb\":\"tag\",\"data\":{\"documents\":[{\"rel_path\":\"IO-List-RevB.xlsx\",\"doc_code\":\"IO-B\",\"matches\":[{\"kind\":\"row\",\"location\":\"AI!A2\"}]},{\"rel_path\":\"Old-RevA.xlsx\",\"doc_code\":\"IO-A\",\"matches\":[{\"kind\":\"row\",\"location\":\"AI!A9\"}]}]}}"
                        };
                    }
                    if (joined.Contains("tia.cmd") && joined.Contains("trace-index"))
                    {
                        return new ProcessResult
                        {
                            ExitCode = 0,
                            StdOut = "{\"ok\":true,\"hits\":[{\"block\":\"FB_Flow\",\"tag\":\"FT-101\",\"address\":\"%IW100\"}]}"
                        };
                    }
                    if (joined.Contains("tia.cmd") && joined.Contains("hmi-property-report"))
                    {
                        return new ProcessResult
                        {
                            ExitCode = 0,
                            StdOut = "{\"schema\":\"tia-hmi-property-report/v1\",\"bindings\":[{\"screen\":\"Main\",\"tag\":\"FT-101\",\"property\":\"Value\"},{\"screen\":\"Main\",\"tag\":\"OTHER\",\"property\":\"Value\"}]}"
                        };
                    }
                    return new ProcessResult { ExitCode = 1, StdErr = "unexpected: " + joined };
                };

                var dry = HubCommands.Trace(env, new[] { "FT-101", "--dir", workDir, "--dry-run" });
                Assert(dry.ExitCode == 0 && calls.Count == 0, "dry-run must not spawn processes");
                var dryJson = HubCommands.Serialize(dry.Payload);
                Assert(!dryJson.Contains("tia search") && !dryJson.Contains("\"search\""), "dry-run must NEVER plan tia search: " + dryJson);
                using (var doc = JsonDocument.Parse(dryJson))
                {
                    var plan = doc.RootElement.GetProperty("plan");
                    var docsPlanArgs = string.Join(" ", JsonSerializer.Deserialize<string[]>(plan[0].GetProperty("args").GetRawText()));
                    Assert(docsPlanArgs.Contains("--sources") && docsPlanArgs.Contains("IO-List-RevB.xlsx"), "dry-run passes approvedSources to proj");
                    Assert(!plan[1].GetProperty("available").GetBoolean(), "cad marked unavailable without dwg/dxf");
                    var plcPlanArgs = string.Join(" ", JsonSerializer.Deserialize<string[]>(plan[2].GetProperty("args").GetRawText()));
                    Assert(plcPlanArgs.Contains("trace-index") && plcPlanArgs.Contains("--query"), "plc plans trace-index --query");
                    var hmiPlan = plan[3];
                    Assert(hmiPlan.GetProperty("cli").GetString() == "tia" && hmiPlan.GetProperty("adapter").GetString() == "wincc-classic", "hmi plans tia wincc-classic");
                }

                var live = HubCommands.Trace(env, new[] { "FT-101", "--dir", workDir });
                Assert(live.ExitCode == 0, "live trace exit 0");
                var liveJson = HubCommands.Serialize(live.Payload);
                Assert(Encoding.UTF8.GetByteCount(liveJson) <= CliOutputGuard.AntigravityMaxBytes, "trace output <= 9.5 KB");
                Assert(!calls.Exists(c => c.Contains("search")), "live trace must never invoke search");
                using (var doc = JsonDocument.Parse(liveJson))
                {
                    var r = doc.RootElement;
                    Assert(r.GetProperty("approvedSourcesMode").GetString() == "hub-filtered", "fell back to hub-filtered when proj tag lacks --sources");
                    var chain = r.GetProperty("chain");
                    Assert(chain.GetProperty("docs").GetProperty("matchCount").GetInt32() == 1, "approvedSources filtered out Old-RevA.xlsx, kept 1 match");
                    Assert(chain.GetProperty("docs").GetProperty("cad").GetProperty("status").GetString() == "unavailable", "cad marked unavailable");
                    Assert(chain.GetProperty("plc").GetProperty("matchCount").GetInt32() == 1, "tia trace-index matched");
                    Assert(chain.GetProperty("hmi").GetProperty("adapter").GetString() == "wincc-classic", "wincc-classic adapter used");
                    Assert(chain.GetProperty("hmi").GetProperty("matchCount").GetInt32() == 1, "wincc-classic matched FT-101 only");
                    Assert(chain.GetProperty("brokenLinks").GetArrayLength() == 0, "unavailable cad does not create false broken link");
                }

                // --- Part 2: bench direct-exe vs shim-ps1 vs daemon + semantic JSON & target identity parity ---
                var benchPipe = "start-cli-test-a6-bench-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                env.GetEnv = k => k == "START_CLI_PIPE_CAD" ? benchPipe : null;
                Directory.CreateDirectory(Path.Combine(cadCliDir, "scripts"));
                File.WriteAllText(Path.Combine(cadCliDir, "scripts", "cad.exe"), "MZ-MOCK", Encoding.ASCII);
                File.WriteAllText(Path.Combine(cadCliDir, "scripts", "cad.ps1"), "Write-Output '{\"ok\":true}'", Encoding.ASCII);

                var exeOut = "{\"ok\":true,\"workerMajor\":19,\"portalPid\":4242,\"durationMs\":12,\"data\":{\"blocks\":5}}";
                var ps1Out = "{\"ok\":true,\"workerMajor\":19,\"portalPid\":4242,\"durationMs\":99,\"data\":{\"blocks\":5}}";
                var daemonOut = "{\"ok\":true,\"workerMajor\":19,\"portalPid\":4242,\"durationMs\":2,\"uptimeMs\":500,\"data\":{\"blocks\":5}}";

                env.RunProcess = (exe, a, wd) =>
                {
                    if (exe.EndsWith("cad.exe", StringComparison.OrdinalIgnoreCase))
                        return new ProcessResult { ExitCode = 0, StdOut = exeOut };
                    return new ProcessResult { ExitCode = 0, StdOut = ps1Out };
                };

                using (var server = new CliDaemonServer(
                    benchPipe,
                    req => new CliDaemonResponse { Ok = true, ExitCode = 0, Stdout = daemonOut },
                    idleTimeoutMs: 15000))
                {
                    server.Start();

                    // 2a. Matching semantic JSON + target identity across all 3 transports (default --compare)
                    var benchOk = await HubCommands.BenchAsync(env, new[] { "cad", "--runs", "2", "--args", "info" });
                    Assert(benchOk.ExitCode == 0, "bench default exit 0");
                    var benchOkJson = HubCommands.Serialize(benchOk.Payload);
                    Assert(Encoding.UTF8.GetByteCount(benchOkJson) <= CliOutputGuard.AntigravityMaxBytes, "bench <= 9.5 KB");
                    using (var doc = JsonDocument.Parse(benchOkJson))
                    {
                        var r = doc.RootElement;
                        Assert(r.GetProperty("parityOk").GetBoolean(), "semantic + target identity parity ok despite different durationMs");
                        Assert(r.GetProperty("parity").GetProperty("semanticJsonOk").GetBoolean(), "semanticJsonOk=true");
                        Assert(r.GetProperty("parity").GetProperty("targetIdentityOk").GetBoolean(), "targetIdentityOk=true");
                        var results = r.GetProperty("results");
                        Assert(results.GetProperty("direct-exe").GetProperty("transportKind").GetString() == "direct-exe", "direct-exe tracked");
                        Assert(results.GetProperty("shim-ps1").GetProperty("transportKind").GetString() == "shim-ps1", "shim-ps1 tracked");
                        Assert(results.GetProperty("daemon").GetProperty("transportKind").GetString() == "daemon", "daemon tracked");
                        Assert(results.GetProperty("direct-exe").TryGetProperty("durationMs", out _), "durationMs published per transport");
                    }

                    // 2b. Divergent target identity (workerMajor 20 vs 19) with exit code 0 -> parityOk=false!
                    exeOut = "{\"ok\":true,\"workerMajor\":20,\"portalPid\":4242,\"data\":{\"blocks\":5}}";
                    var benchIdMismatch = await HubCommands.BenchAsync(env, new[] { "cad", "--runs", "1", "--args", "info", "--compare", "direct-exe,daemon" });
                    using (var doc = JsonDocument.Parse(HubCommands.Serialize(benchIdMismatch.Payload)))
                    {
                        var r = doc.RootElement;
                        Assert(!r.GetProperty("parityOk").GetBoolean(), "divergent workerMajor must fail parityOk even with exitCode 0");
                        Assert(!r.GetProperty("parity").GetProperty("targetIdentityOk").GetBoolean(), "targetIdentityOk=false");
                    }

                    // 2c. Divergent semantic JSON (blocks 6 vs 5) with identical workerMajor + exit code 0 -> parityOk=false!
                    exeOut = "{\"ok\":true,\"workerMajor\":19,\"portalPid\":4242,\"data\":{\"blocks\":6}}";
                    var benchSemMismatch = await HubCommands.BenchAsync(env, new[] { "cad", "--runs", "1", "--args", "info", "--compare", "direct-exe,daemon" });
                    using (var doc = JsonDocument.Parse(HubCommands.Serialize(benchSemMismatch.Payload)))
                    {
                        var r = doc.RootElement;
                        Assert(!r.GetProperty("parityOk").GetBoolean(), "divergent semantic JSON must fail parityOk even with exitCode 0");
                        Assert(!r.GetProperty("parity").GetProperty("semanticJsonOk").GetBoolean(), "semanticJsonOk=false");
                    }
                }
            }
            finally { Cleanup(root); }
        }

        private static Task TestProjCmdExitCodePropagationAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                env.RunProcess = HubEnvironment.DefaultRunProcess;
                var projDir = Path.Combine(env.InstallRoot, "proj-cli");
                Directory.CreateDirectory(projDir);
                var projCmd = Path.Combine(projDir, "proj.cmd");
                File.WriteAllText(projCmd,
                    "@echo off\r\n" +
                    "if \"%1\"==\"ok\" (\r\n" +
                    "  echo {\"ok\":true,\"data\":{\"passed\":true}}\r\n" +
                    "  exit /b 0\r\n" +
                    ")\r\n" +
                    "if \"%1\"==\"strict-fail\" (\r\n" +
                    "  echo {\"ok\":true,\"data\":{\"passed\":false}}\r\n" +
                    "  exit /b 1\r\n" +
                    ")\r\n" +
                    "exit /b 2\r\n",
                    Encoding.ASCII);

                var res0 = HubCommands.Proj(env, new[] { "ok" });
                Assert(res0.ExitCode == 0, "proj.cmd exit 0 preserved, got " + res0.ExitCode);

                var res1 = HubCommands.Proj(env, new[] { "strict-fail" });
                Assert(res1.ExitCode == 1, "proj.cmd exit 1 with stdout preserved, got " + res1.ExitCode);
                Assert(res1.RawOutput != null && res1.RawOutput.Contains("\"passed\":false"), "stdout preserved on exit 1");

                var res2 = HubCommands.Proj(env, new[] { "err" });
                Assert(res2.ExitCode == 2, "proj.cmd exit 2 without stdout preserved, got " + res2.ExitCode);
            }
            finally { Cleanup(root); }
            return Task.CompletedTask;
        }

        private static async Task TestEplanCatalogAndDetectionAsync()
        {
            var byId = Catalog.FindProduct("eplan");
            var bySlug = Catalog.FindProduct("eplan-cli");
            Assert(byId != null && bySlug == byId, "eplan and eplan-cli resolve to same ProductSpec");
            Assert(byId.Name == "Eplan-CLI" && byId.Command == "eplan", "name and command match");
            Assert(byId.Commercial && byId.LicFileName == "eplan.lic", "commercial with eplan.lic");
            Assert(byId.EnvHomeVar == "EPLAN_CLI_HOME", "EPLAN_CLI_HOME env var set");
            Assert(byId.SuiteDisplayName == "EPLAN Electric P8 / Pro Panel", "suite display name set");
            Assert(Array.IndexOf(byId.ProjectExtensions, "elk") >= 0 && Array.IndexOf(byId.ProjectExtensions, "zw1") >= 0, "EPLAN extensions registered");

            // 1. Detect via Program Files hint (EPLAN\Platform)
            var envPf = CreateSandbox(out var rootPf);
            try
            {
                Directory.CreateDirectory(Path.Combine(rootPf, "pf", "EPLAN", "Platform"));
                var res = HubCommands.Detect(envPf);
                Assert(res.ExitCode == 0, "detect (PF) exit 0");
                var json = HubCommands.Serialize(res.Payload);
                Assert(Encoding.UTF8.GetByteCount(json) <= CliOutputGuard.AntigravityMaxBytes, "detect <= 9.5 KB");
                using (var doc = JsonDocument.Parse(json))
                {
                    var found = false;
                    foreach (var s in doc.RootElement.GetProperty("suites").EnumerateArray())
                    {
                        if (s.GetProperty("id").GetString() == "eplan")
                        {
                            found = s.GetProperty("detected").GetBoolean();
                            Assert(s.GetProperty("suite").GetString() == "EPLAN Electric P8 / Pro Panel", "suite name in detect");
                        }
                    }
                    Assert(found, "EPLAN suite detected via Program Files");
                }
            }
            finally { Cleanup(rootPf); }

            // 2. Detect via Registry hint (SOFTWARE\EPLAN\Eplan W3) when Program Files is empty
            var envReg = CreateSandbox(out var rootReg);
            try
            {
                envReg.RegistryKeyExists = k => string.Equals(k, @"SOFTWARE\EPLAN\Eplan W3", StringComparison.OrdinalIgnoreCase);
                var res = HubCommands.Detect(envReg);
                Assert(res.ExitCode == 0, "detect (registry) exit 0");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(res.Payload)))
                {
                    var found = false;
                    foreach (var s in doc.RootElement.GetProperty("suites").EnumerateArray())
                    {
                        if (s.GetProperty("id").GetString() == "eplan")
                            found = s.GetProperty("detected").GetBoolean();
                    }
                    Assert(found, "EPLAN suite detected via Registry hint");
                }

                // 3. Audit includes eplan as 5th io-manifest/v1 discipline
                var audit = HubCommands.Audit(envReg, Array.Empty<string>());
                Assert(audit.ExitCode == 0, "audit exit 0");
                var auditJson = HubCommands.Serialize(audit.Payload);
                Assert(auditJson.Contains("\"id\":\"eplan\""), "audit includes eplan");
                Assert(auditJson.Contains("eplan io-manifest"), "audit next includes eplan io-manifest");

                // 4. Dry-run install / trial / license accept eplan
                var inst = await HubCommands.InstallAsync(envReg, new[] { "eplan" });
                Assert(inst.ExitCode == 0 && HubCommands.Serialize(inst.Payload).Contains("\"eplan\""), "install dry-run accepts eplan");
                var trial = await HubCommands.TrialAsync(envReg, new[] { "eplan", "--dry-run" });
                Assert(trial.ExitCode == 0 && HubCommands.Serialize(trial.Payload).Contains("/eplan-cli/cli-trial"), "trial dry-run accepts eplan");
                var lic = await HubCommands.LicenseAsync(envReg, new[] { "eplan", "--pickup", "START-AB12-CD34" });
                Assert(lic.ExitCode == 0 && HubCommands.Serialize(lic.Payload).Contains("/eplan-cli/cli-trial/pickup"), "license dry-run accepts eplan");
            }
            finally { Cleanup(rootReg); }
        }

        private static async Task TestIgnitionAndTwincatCatalogAndDetectionAsync()
        {
            // 1. Catalog entries: ignition & twincat
            var ign = Catalog.FindProduct("ignition");
            var ignSlug = Catalog.FindProduct("ignition-cli");
            Assert(ign != null && ignSlug == ign, "ignition and ignition-cli resolve to same ProductSpec");
            Assert(ign.Name == "Ignition-CLI" && ign.Command == "ignition" && ign.Slug == "ignition-cli", "ignition identity matches");
            Assert(ign.Commercial && ign.LicFileName == "ignition.lic", "ignition commercial with ignition.lic");
            Assert(ign.LatestPath == "/ignition-cli/latest.json" && ign.PackagePath == "/ignition-cli/pacote.zip", "ignition endpoints match");
            Assert(ign.EnvHomeVar == "IGNITION_CLI_HOME", "IGNITION_CLI_HOME set");
            Assert(Array.IndexOf(ign.SkillAliases, "ignition") >= 0 && Array.IndexOf(ign.SkillAliases, "ignition-cli") >= 0, "ignition skill aliases set");

            var tc = Catalog.FindProduct("twincat");
            var tcSlug = Catalog.FindProduct("twincat-cli");
            Assert(tc != null && tcSlug == tc, "twincat and twincat-cli resolve to same ProductSpec");
            Assert(tc.Name == "TwinCAT-CLI" && tc.Command == "twincat" && tc.Slug == "twincat-cli", "twincat identity matches");
            Assert(tc.Commercial && tc.LicFileName == "twincat.lic", "twincat commercial with twincat.lic");
            Assert(tc.LatestPath == "/twincat-cli/latest.json" && tc.PackagePath == "/twincat-cli/pacote.zip", "twincat endpoints match");
            Assert(tc.EnvHomeVar == "TWINCAT_CLI_HOME", "TWINCAT_CLI_HOME set");
            Assert(Array.IndexOf(tc.SkillAliases, "twincat") >= 0 && Array.IndexOf(tc.SkillAliases, "twincat-cli") >= 0, "twincat skill aliases set");

            bool IsSuiteDetected(string detectJson, string id)
            {
                using (var doc = JsonDocument.Parse(detectJson))
                {
                    foreach (var s in doc.RootElement.GetProperty("suites").EnumerateArray())
                    {
                        if (s.GetProperty("id").GetString() == id)
                            return s.GetProperty("detected").GetBoolean();
                    }
                }
                throw new InvalidOperationException("Suite id not found in detect output: " + id);
            }

            // 2. Empty sandbox: neither suite detected & detect stays <= 9.5 KB
            var envEmpty = CreateSandbox(out var rootEmpty);
            try
            {
                var emptyRes = HubCommands.Detect(envEmpty);
                Assert(emptyRes.ExitCode == 0, "empty detect exit 0");
                var emptyJson = HubCommands.Serialize(emptyRes.Payload);
                var emptyBytes = Encoding.UTF8.GetByteCount(emptyJson);
                Assert(emptyBytes <= CliOutputGuard.AntigravityMaxBytes, "detect <= 9500 B with 9 suites, got " + emptyBytes);
                Assert(!IsSuiteDetected(emptyJson, "ignition"), "ignition not detected in empty sandbox");
                Assert(!IsSuiteDetected(emptyJson, "twincat"), "twincat not detected in empty sandbox");
            }
            finally { Cleanup(rootEmpty); }

            // 3. Ignition via Program Files (Inductive Automation\Ignition) + TwinCAT via C:\TwinCAT\3.1
            var envFs = CreateSandbox(out var rootFs);
            try
            {
                Directory.CreateDirectory(Path.Combine(rootFs, "pf", "Inductive Automation", "Ignition"));
                envFs.PathExists = p => string.Equals(p, @"C:\TwinCAT\3.1", StringComparison.OrdinalIgnoreCase);

                var res = HubCommands.Detect(envFs);
                Assert(res.ExitCode == 0, "fs detect exit 0");
                var json = HubCommands.Serialize(res.Payload);
                Assert(IsSuiteDetected(json, "ignition"), "Ignition detected via Program Files hint");
                Assert(IsSuiteDetected(json, "twincat"), "TwinCAT 3 detected via C:\\TwinCAT\\3.1 path hint");
            }
            finally { Cleanup(rootFs); }

            // 4. TwinCAT via TcXaeShell registry + Ignition via Windows service registry
            var envReg = CreateSandbox(out var rootReg);
            try
            {
                envReg.RegistryKeyExists = k =>
                    string.Equals(k, @"SOFTWARE\WOW6432Node\Beckhoff\TcXaeShell", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(k, @"SYSTEM\CurrentControlSet\Services\Ignition", StringComparison.OrdinalIgnoreCase);

                var res = HubCommands.Detect(envReg);
                Assert(res.ExitCode == 0, "reg detect exit 0");
                var json = HubCommands.Serialize(res.Payload);
                Assert(IsSuiteDetected(json, "ignition"), "Ignition detected via Registry hint");
                Assert(IsSuiteDetected(json, "twincat"), "TwinCAT 3 detected via TcXaeShell Registry hint");

                // 5. Dry-run install / trial / license accept ignition & twincat
                var instIgn = await HubCommands.InstallAsync(envReg, new[] { "ignition" });
                Assert(instIgn.ExitCode == 0 && HubCommands.Serialize(instIgn.Payload).Contains("/ignition-cli/latest.json"), "install dry-run accepts ignition");
                var trialIgn = await HubCommands.TrialAsync(envReg, new[] { "ignition", "--dry-run" });
                Assert(trialIgn.ExitCode == 0 && HubCommands.Serialize(trialIgn.Payload).Contains("/ignition-cli/cli-trial"), "trial dry-run accepts ignition");
                var licIgn = await HubCommands.LicenseAsync(envReg, new[] { "ignition", "--pickup", "START-AB12-CD34" });
                Assert(licIgn.ExitCode == 0 && HubCommands.Serialize(licIgn.Payload).Contains("/ignition-cli/cli-trial/pickup"), "license dry-run accepts ignition");

                var instTc = await HubCommands.InstallAsync(envReg, new[] { "twincat" });
                Assert(instTc.ExitCode == 0 && HubCommands.Serialize(instTc.Payload).Contains("/twincat-cli/latest.json"), "install dry-run accepts twincat");
                var trialTc = await HubCommands.TrialAsync(envReg, new[] { "twincat", "--dry-run" });
                Assert(trialTc.ExitCode == 0 && HubCommands.Serialize(trialTc.Payload).Contains("/twincat-cli/cli-trial"), "trial dry-run accepts twincat");
                var licTc = await HubCommands.LicenseAsync(envReg, new[] { "twincat", "--pickup", "START-AB12-CD34" });
                Assert(licTc.ExitCode == 0 && HubCommands.Serialize(licTc.Payload).Contains("/twincat-cli/cli-trial/pickup"), "license dry-run accepts twincat");
            }
            finally { Cleanup(rootReg); }
        }

        private static async Task TestSelfUpdateLockedExeRenameAsideAsync()
        {
            var newExeBytes = Encoding.ASCII.GetBytes("NEW-CODYTE-EXE-9.9.9");
            var hubZip = MakeZip(("codyte.exe", "NEW-CODYTE-EXE-9.9.9"), ("SKILL.md", "# Codyte v9.9.9\n"));
            var hubSha = HubCommands.ComputeSha256Hex(hubZip);

            var handler = new MockHttpHandler(req =>
            {
                var p = req.RequestUri.AbsolutePath;
                if (p == "/codyte/latest.json")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { version = "9.9.9", sha256 = hubSha }), Encoding.UTF8, "application/json") };
                if (p == "/codyte/pacote.zip")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(hubZip) };
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var env = CreateSandbox(out var root, handler);
            try
            {
                var hubDir = Path.Combine(env.InstallRoot, "codyte-cli");
                Directory.CreateDirectory(hubDir);
                var exePath = Path.Combine(hubDir, "codyte.exe");
                File.WriteAllText(exePath, "OLD-RUNNING-CODYTE-EXE", Encoding.ASCII);

                // Simulate Windows running executable lock: open for Read with FileShare.Read | FileShare.Delete (blocks overwrite, allows rename)
                using (var lockStream = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    var res = await HubCommands.UpdateAsync(env, new[] { "codyte", "--apply" });
                    Assert(res.ExitCode == 0, "locked self-update exit 0");
                    var json = HubCommands.Serialize(res.Payload);
                    Assert(json.Contains("\"status\":\"updated\""), "status updated: " + json);
                    Assert(json.Contains("\"staged\":false"), "must not fall back to .pending-update: " + json);
                    Assert(json.Contains(".old"), "backupExe must be recorded: " + json);

                    var updatedBytes = File.ReadAllBytes(exePath);
                    Assert(Encoding.ASCII.GetString(updatedBytes) == Encoding.ASCII.GetString(newExeBytes), "new codyte.exe installed in place");

                    var backups = Directory.GetFiles(hubDir, "codyte.exe.*.old");
                    Assert(backups.Length == 1, "old locked exe moved aside to backup");
                }
            }
            finally { Cleanup(root); }
        }

        private static async Task TestMcpCliBatchAutoDaemonAsync()
        {
            var env = CreateSandbox(out var root);
            var pipeName = "start-cli-test-batch-auto-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                // 1. Verify tool descriptions include eplan and cli_batch exposes autoDaemon.
                var listResp = await McpServer.HandleLineAsync(env, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}");
                using (var doc = JsonDocument.Parse(listResp))
                {
                    var tools = doc.RootElement.GetProperty("result").GetProperty("tools");
                    foreach (var tool in tools.EnumerateArray())
                    {
                        var name = tool.GetProperty("name").GetString();
                        if (name == "cli_run" || name == "cli_batch" || name == "cli_daemon")
                        {
                            var rawTool = tool.GetRawText();
                            Assert(rawTool.Contains("eplan"), name + " tool metadata must list eplan");
                        }
                        if (name == "cli_batch")
                        {
                            Assert(tool.GetProperty("inputSchema").GetProperty("properties").TryGetProperty("autoDaemon", out _),
                                "cli_batch schema must expose autoDaemon");
                        }
                    }
                }

                // 2. Stage mock eplan.exe apphost (copied Start.Cli.Tests.exe + companion runtime files).
                var eplanScripts = Path.Combine(env.InstallRoot, "eplan-cli", "scripts");
                Directory.CreateDirectory(eplanScripts);
                var baseDir = AppContext.BaseDirectory;
                var testExe = Path.Combine(baseDir, "Start.Cli.Tests.exe");
                if (!File.Exists(testExe))
                    throw new InvalidOperationException("Missing test apphost: " + testExe);
                File.Copy(testExe, Path.Combine(eplanScripts, "eplan.exe"), overwrite: true);
                foreach (var srcFile in Directory.GetFiles(baseDir))
                {
                    var ext = Path.GetExtension(srcFile).ToLowerInvariant();
                    if (ext == ".dll" || ext == ".json" || ext == ".pdb")
                        File.Copy(srcFile, Path.Combine(eplanScripts, Path.GetFileName(srcFile)), overwrite: true);
                }

                env.GetEnv = k =>
                {
                    if (k == "START_CLI_PIPE_EPLAN") return pipeName;
                    if (k == "MOCK_DAEMON_TEST_PIPE") return pipeName;
                    if (k == "EPLAN_CLI_HOME") return Path.Combine(env.InstallRoot, "eplan-cli");
                    if (k == "ANTIGRAVITY_AGENT") return "1";
                    return null;
                };

                var prevMock = Environment.GetEnvironmentVariable("MOCK_DAEMON_TEST_PIPE");
                Environment.SetEnvironmentVariable("MOCK_DAEMON_TEST_PIPE", pipeName);
                try
                {
                    // 3. Default autoDaemon on 2 eplan calls -> daemon auto-started, both calls use transport=daemon.
                    var autoReq = JsonSerializer.Serialize(new
                    {
                        jsonrpc = "2.0",
                        id = 2,
                        method = "tools/call",
                        @params = new
                        {
                            name = "cli_batch",
                            arguments = new
                            {
                                calls = new object[]
                                {
                                    new { cli = "eplan", args = new[] { "diag", "--brief" } },
                                    new { cli = "eplan", args = new[] { "help", "--json" } }
                                }
                            }
                        }
                    });
                    var autoResp = await McpServer.HandleLineAsync(env, autoReq);
                    using (var doc = JsonDocument.Parse(autoResp))
                    {
                        var res = doc.RootElement.GetProperty("result");
                        Assert(!res.GetProperty("isError").GetBoolean(), "autoDaemon cli_batch succeeded: " + autoResp);
                        using (var p = JsonDocument.Parse(res.GetProperty("content")[0].GetProperty("text").GetString()))
                        {
                            var results = p.RootElement.GetProperty("results");
                            Assert(results.GetArrayLength() == 2, "2 results returned");
                            Assert(results[0].GetProperty("transport").GetString() == "daemon", "1st eplan call warmed daemon: " + autoResp);
                            Assert(results[1].GetProperty("transport").GetString() == "daemon", "2nd eplan call used transport=daemon: " + autoResp);
                        }
                    }

                    // Stop daemon before testing explicit autoDaemon=false.
                    await McpServer.HandleLineAsync(env,
                        "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"cli_daemon\",\"arguments\":{\"cli\":\"eplan\",\"action\":\"stop\"}}}");
                    await Task.Delay(150);

                    // 4. Explicit autoDaemon=false -> neither call starts daemon; both use transport=process.
                    var optOutReq = JsonSerializer.Serialize(new
                    {
                        jsonrpc = "2.0",
                        id = 4,
                        method = "tools/call",
                        @params = new
                        {
                            name = "cli_batch",
                            arguments = new
                            {
                                autoDaemon = false,
                                calls = new object[]
                                {
                                    new { cli = "eplan", args = new[] { "diag", "--brief" } },
                                    new { cli = "eplan", args = new[] { "help", "--json" } }
                                }
                            }
                        }
                    });
                    var optOutResp = await McpServer.HandleLineAsync(env, optOutReq);
                    using (var doc = JsonDocument.Parse(optOutResp))
                    {
                        var res = doc.RootElement.GetProperty("result");
                        Assert(!res.GetProperty("isError").GetBoolean(), "autoDaemon=false cli_batch succeeded: " + optOutResp);
                        using (var p = JsonDocument.Parse(res.GetProperty("content")[0].GetProperty("text").GetString()))
                        {
                            var results = p.RootElement.GetProperty("results");
                            Assert(results[0].GetProperty("transport").GetString() == "process", "opt-out call 0 used process");
                            Assert(results[1].GetProperty("transport").GetString() == "process", "opt-out call 1 used process");
                        }
                    }
                }
                finally
                {
                    await McpServer.HandleLineAsync(env,
                        "{\"jsonrpc\":\"2.0\",\"id\":99,\"method\":\"tools/call\",\"params\":{\"name\":\"cli_daemon\",\"arguments\":{\"cli\":\"eplan\",\"action\":\"stop\"}}}");
                    Environment.SetEnvironmentVariable("MOCK_DAEMON_TEST_PIPE", prevMock);
                }
            }
            finally { Cleanup(root); }
        }

        private static async Task TestMcpCliBatchCrossCliParallelAndOrderAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                var cadDir = Path.Combine(env.InstallRoot, "autocad-cli");
                var solidDir = Path.Combine(env.InstallRoot, "solidworks-cli");
                Directory.CreateDirectory(cadDir);
                Directory.CreateDirectory(solidDir);
                File.WriteAllText(Path.Combine(cadDir, "cad.cmd"), "@echo off\r\n");
                File.WriteAllText(Path.Combine(solidDir, "solid.cmd"), "@echo off\r\n");

                env.GetEnv = k =>
                {
                    if (k == "START_CLI_PIPE_CAD") return "start-cli-absent-par-cad-" + Guid.NewGuid().ToString("N");
                    if (k == "START_CLI_PIPE_SOLID") return "start-cli-absent-par-solid-" + Guid.NewGuid().ToString("N");
                    if (k == "ANTIGRAVITY_AGENT") return "1";
                    return null;
                };

                var barrier = new Barrier(2);
                var cadFirstDone = 0;
                var cadOrderViolated = 0;

                env.RunProcess = (exe, args, wd) =>
                {
                    var joined = string.Join(" ", args ?? Array.Empty<string>());
                    if (joined.Contains("cad-first"))
                    {
                        if (!barrier.SignalAndWait(3000))
                            throw new TimeoutException("cad-first did not run concurrently with solid-only");
                        Thread.Sleep(40);
                        Volatile.Write(ref cadFirstDone, 1);
                        return new ProcessResult { ExitCode = 0, StdOut = "{\"call\":\"cad-0\"}" };
                    }
                    if (joined.Contains("solid-only"))
                    {
                        if (!barrier.SignalAndWait(3000))
                            throw new TimeoutException("solid-only did not run concurrently with cad-first");
                        return new ProcessResult { ExitCode = 0, StdOut = "{\"call\":\"solid-1\"}" };
                    }
                    if (joined.Contains("cad-second"))
                    {
                        if (Volatile.Read(ref cadFirstDone) != 1)
                            Volatile.Write(ref cadOrderViolated, 1);
                        return new ProcessResult { ExitCode = 0, StdOut = "{\"call\":\"cad-2\"}" };
                    }
                    return new ProcessResult { ExitCode = 1, StdErr = "unexpected: " + joined };
                };

                var reqJson = JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 55,
                    method = "tools/call",
                    @params = new
                    {
                        name = "cli_batch",
                        arguments = new
                        {
                            parallel = true,
                            autoDaemon = false,
                            calls = new object[]
                            {
                                new { cli = "cad", args = new[] { "cad-first" } },
                                new { cli = "solid", args = new[] { "solid-only" } },
                                new { cli = "cad", args = new[] { "cad-second" } }
                            }
                        }
                    }
                });

                var respLine = await McpServer.HandleLineAsync(env, reqJson);
                Assert(Volatile.Read(ref cadOrderViolated) == 0, "same-CLI calls must stay serialized in order");
                using (var doc = JsonDocument.Parse(respLine))
                {
                    var res = doc.RootElement.GetProperty("result");
                    Assert(!res.GetProperty("isError").GetBoolean(), "parallel cli_batch succeeded: " + respLine);
                    using (var p = JsonDocument.Parse(res.GetProperty("content")[0].GetProperty("text").GetString()))
                    {
                        var results = p.RootElement.GetProperty("results");
                        Assert(results.GetArrayLength() == 3, "3 ordered results");
                        Assert(results[0].GetProperty("index").GetInt32() == 0 && results[0].GetProperty("output").GetString().Contains("cad-0"), "index 0 preserved");
                        Assert(results[1].GetProperty("index").GetInt32() == 1 && results[1].GetProperty("output").GetString().Contains("solid-1"), "index 1 preserved");
                        Assert(results[2].GetProperty("index").GetInt32() == 2 && results[2].GetProperty("output").GetString().Contains("cad-2"), "index 2 preserved");
                    }
                }
            }
            finally { Cleanup(root); }
        }

        private static string MakeMockTwoLineLic(string kvPayload)
        {
            var b64Payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(kvPayload));
            var b64Sig = Convert.ToBase64String(Encoding.UTF8.GetBytes("mock-sig"));
            return b64Payload + "\n" + b64Sig + "\n";
        }

        private static Task TestDoctorLicenseStatesAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                void InstallDummy(string folder, string cmd)
                {
                    var d = Path.Combine(env.InstallRoot, folder);
                    Directory.CreateDirectory(d);
                    File.WriteAllText(Path.Combine(d, cmd + ".cmd"), "@echo off\r\n");
                }

                InstallDummy("autocad-cli", "cad");
                InstallDummy("solidworks-cli", "solid");
                InstallDummy("tia-portal-cli", "tia");
                InstallDummy("codesys-cli", "codesys");
                InstallDummy("eplan-cli", "eplan");
                InstallDummy("elipse-cli", "elipse");
                InstallDummy("revit-cli", "revit");
                InstallDummy("proj-cli", "proj");

                // Local .lic fixtures
                File.WriteAllText(Path.Combine(env.InstallRoot, "autocad-cli", "cad.lic"),
                    MakeMockTwoLineLic("product=cad-cli\ncustomer=test\nmachine=any\nissued=2019-12-01\nexpires=2020-01-01\n"));
                File.WriteAllText(Path.Combine(env.InstallRoot, "eplan-cli", "eplan.lic"),
                    MakeMockTwoLineLic("product=eplan-cli\ncustomer=test\nmachine=any\nissued=2026-01-01\nexpires=2099-12-31\n"));
                File.WriteAllText(Path.Combine(env.InstallRoot, "elipse-cli", "elipse.lic"),
                    "OPAQUE-UNVERIFIABLE-LICENSE-BLOB");

                env.RunProcess = (exe, args, wd) =>
                {
                    var joined = string.Join(" ", args ?? Array.Empty<string>());
                    if (joined.Contains("solid.cmd") && joined.Contains("diag"))
                        return new ProcessResult { ExitCode = 0, StdOut = "{\"ok\":true,\"data\":{\"license\":{\"state\":\"valid\",\"expiresAt\":\"2099-12-31\"}}}" };
                    if (joined.Contains("tia.cmd") && joined.Contains("diag"))
                        return new ProcessResult { ExitCode = 0, StdOut = "{\"ok\":true,\"license\":{\"state\":\"expired\",\"expiresAt\":\"2024-06-01\",\"reason\":\"trial ended\"}}" };
                    if (joined.Contains("revit.cmd") && joined.Contains("diag"))
                        return new ProcessResult { ExitCode = 0, StdOut = "{\"ok\":true,\"license\":{\"state\":\"valid\",\"expiresAt\":\"2020-01-01\"}}" };
                    return new ProcessResult { ExitCode = 0, StdOut = "{\"ok\":true}" };
                };

                var docRes = HubCommands.Doctor(env, new[] { "--all" });
                Assert(docRes.ExitCode == 0, "doctor --all exits 0");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(docRes.Payload)))
                {
                    var byId = new Dictionary<string, JsonElement>();
                    foreach (var item in doc.RootElement.GetProperty("clis").EnumerateArray())
                        byId[item.GetProperty("id").GetString()] = item;

                    // cad: local expired .lic -> MUST be expired and status != ready
                    Assert(byId["cad"].GetProperty("licenseState").GetString() == "expired", "cad licenseState=expired");
                    Assert(!byId["cad"].GetProperty("licensed").GetBoolean(), "cad licensed=false");
                    Assert(byId["cad"].GetProperty("status").GetString() != "ready", "cad expired must NOT be ready");

                    // solid: CLI confirmed valid -> ready
                    Assert(byId["solid"].GetProperty("licenseState").GetString() == "valid", "solid licenseState=valid");
                    Assert(byId["solid"].GetProperty("licensed").GetBoolean(), "solid licensed=true");
                    Assert(byId["solid"].GetProperty("status").GetString() == "ready", "solid status=ready");

                    // tia: CLI confirmed expired -> license-expired
                    Assert(byId["tia"].GetProperty("licenseState").GetString() == "expired", "tia licenseState=expired");
                    Assert(!byId["tia"].GetProperty("licensed").GetBoolean(), "tia licensed=false");
                    Assert(byId["tia"].GetProperty("status").GetString() == "license-expired", "tia status=license-expired");

                    // revit: CLI claimed valid with past expiresAt -> downgraded to expired
                    Assert(byId["revit"].GetProperty("licenseState").GetString() == "expired", "revit past expiresAt downgraded to expired");
                    Assert(byId["revit"].GetProperty("status").GetString() != "ready", "revit expired must NOT be ready");

                    // codesys: no .lic -> missing
                    Assert(byId["codesys"].GetProperty("licenseState").GetString() == "missing", "codesys licenseState=missing");
                    Assert(!byId["codesys"].GetProperty("licensed").GetBoolean(), "codesys licensed=false");
                    Assert(byId["codesys"].GetProperty("status").GetString() == "needs-license", "codesys status=needs-license");

                    // eplan: future .lic on disk, CLI didn't verify -> unverified (never ready / never licensed=true)
                    Assert(byId["eplan"].GetProperty("licenseState").GetString() == "unverified", "eplan licenseState=unverified");
                    Assert(byId["eplan"].GetProperty("licensed").ValueKind == JsonValueKind.Null, "eplan licensed=null");
                    Assert(byId["eplan"].GetProperty("status").GetString() != "ready", "eplan unverified must NOT be ready");

                    // elipse: opaque blob -> unverified
                    Assert(byId["elipse"].GetProperty("licenseState").GetString() == "unverified", "elipse licenseState=unverified");
                    Assert(byId["elipse"].GetProperty("status").GetString() != "ready", "elipse unverified must NOT be ready");

                    // proj: free -> ready
                    Assert(byId["proj"].GetProperty("status").GetString() == "ready", "proj status=ready");
                }
            }
            finally { Cleanup(root); }
            return Task.CompletedTask;
        }

        private static async Task TestMcpResourcesCachingAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                var cadDir = Path.Combine(env.InstallRoot, "autocad-cli");
                Directory.CreateDirectory(cadDir);
                var cadExe = Path.Combine(cadDir, "cad.cmd");
                File.WriteAllText(cadExe, "@echo off\r\nREM v1\r\n", Encoding.ASCII);
                File.WriteAllText(Path.Combine(cadDir, "version.txt"), "0.15.0", Encoding.ASCII);

                var calls = 0;
                env.RunProcess = (exe, a, wd) =>
                {
                    Interlocked.Increment(ref calls);
                    var joined = string.Join(" ", a ?? Array.Empty<string>());
                    if (joined.Contains("--schema"))
                        return new ProcessResult { ExitCode = 0, StdOut = "{\"ok\":true,\"verb\":\"layers\",\"schema\":\"start-cli/verb-schema/v1\"}" };
                    return new ProcessResult { ExitCode = 0, StdOut = "{\"ok\":true,\"cli\":\"cad\",\"verbs\":[\"layers\",\"info\"]}" };
                };

                var initResp = await McpServer.HandleLineAsync(env, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2024-11-05\"}}");
                using (var doc = JsonDocument.Parse(initResp))
                {
                    Assert(doc.RootElement.GetProperty("result").GetProperty("capabilities").TryGetProperty("resources", out _), "capabilities.resources advertised");
                }

                var listResp = await McpServer.HandleLineAsync(env, "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"resources/list\"}");
                using (var doc = JsonDocument.Parse(listResp))
                {
                    var resArr = doc.RootElement.GetProperty("result").GetProperty("resources");
                    var uris = new HashSet<string>();
                    foreach (var item in resArr.EnumerateArray())
                        uris.Add(item.GetProperty("uri").GetString());
                    Assert(uris.Contains("codyte://catalog") && uris.Contains("codyte://codyte/verbs") && uris.Contains("codyte://cad/verbs"),
                        "resources/list exposes catalog, codyte/verbs, and installed cad/verbs");
                }

                var tmplResp = await McpServer.HandleLineAsync(env, "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"resources/templates/list\"}");
                using (var doc = JsonDocument.Parse(tmplResp))
                {
                    Assert(doc.RootElement.GetProperty("result").GetProperty("resourceTemplates").GetArrayLength() == 2,
                        "2 resource templates exposed");
                }

                // 1st read cad/verbs -> miss
                var read1 = await McpServer.HandleLineAsync(env, "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"resources/read\",\"params\":{\"uri\":\"codyte://cad/verbs\"}}");
                using (var doc = JsonDocument.Parse(read1))
                {
                    var r = doc.RootElement.GetProperty("result");
                    Assert(!r.GetProperty("_meta").GetProperty("cacheHit").GetBoolean(), "1st cad/verbs read is cache miss");
                    Assert(r.GetProperty("contents")[0].GetProperty("text").GetString().Contains("\"layers\""), "cad/verbs text returned");
                }
                Assert(calls == 1, "expected 1 subprocess call after 1st read, got " + calls);

                // 2nd read cad/verbs -> cache hit (no subprocess spawn)
                var read2 = await McpServer.HandleLineAsync(env, "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"resources/read\",\"params\":{\"uri\":\"codyte://cad/verbs\"}}");
                using (var doc = JsonDocument.Parse(read2))
                {
                    Assert(doc.RootElement.GetProperty("result").GetProperty("_meta").GetProperty("cacheHit").GetBoolean(), "2nd cad/verbs read is cache hit");
                }
                Assert(calls == 1, "cached read must NOT spawn subprocess");

                // Read schema -> miss then hit
                var schema1 = await McpServer.HandleLineAsync(env, "{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"resources/read\",\"params\":{\"uri\":\"codyte://cad/schema/layers\"}}");
                var schema2 = await McpServer.HandleLineAsync(env, "{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"resources/read\",\"params\":{\"uri\":\"codyte://cad/schema/layers\"}}");
                using (var d1 = JsonDocument.Parse(schema1))
                using (var d2 = JsonDocument.Parse(schema2))
                {
                    Assert(!d1.RootElement.GetProperty("result").GetProperty("_meta").GetProperty("cacheHit").GetBoolean(), "1st schema read is miss");
                    Assert(d2.RootElement.GetProperty("result").GetProperty("_meta").GetProperty("cacheHit").GetBoolean(), "2nd schema read is hit");
                }
                Assert(calls == 2, "expected 2 total subprocess calls after schema read");

                // Mutate CLI binary -> cache invalidated automatically by sha256/mtime
                File.WriteAllText(cadExe, "@echo off\r\nREM v2 changed binary bytes\r\n", Encoding.ASCII);
                File.WriteAllText(Path.Combine(cadDir, "version.txt"), "0.16.0", Encoding.ASCII);
                var read3 = await McpServer.HandleLineAsync(env, "{\"jsonrpc\":\"2.0\",\"id\":8,\"method\":\"resources/read\",\"params\":{\"uri\":\"codyte://cad/verbs\"}}");
                using (var doc = JsonDocument.Parse(read3))
                {
                    Assert(!doc.RootElement.GetProperty("result").GetProperty("_meta").GetProperty("cacheHit").GetBoolean(), "modified binary must invalidate cache");
                    Assert(doc.RootElement.GetProperty("result").GetProperty("_meta").GetProperty("fingerprint").GetProperty("version").GetString() == "0.16.0", "new version captured in fingerprint");
                }
                Assert(calls == 3, "invalidated read must re-invoke CLI");

                // Catalog read hits cache on second read
                var cat1 = await McpServer.HandleLineAsync(env, "{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"resources/read\",\"params\":{\"uri\":\"codyte://catalog\"}}");
                var cat2 = await McpServer.HandleLineAsync(env, "{\"jsonrpc\":\"2.0\",\"id\":10,\"method\":\"resources/read\",\"params\":{\"uri\":\"codyte://catalog\"}}");
                using (var d1 = JsonDocument.Parse(cat1))
                using (var d2 = JsonDocument.Parse(cat2))
                {
                    Assert(!d1.RootElement.GetProperty("result").GetProperty("_meta").GetProperty("cacheHit").GetBoolean(), "1st catalog read is miss");
                    Assert(d2.RootElement.GetProperty("result").GetProperty("_meta").GetProperty("cacheHit").GetBoolean(), "2nd catalog read is hit");
                }

                // Unknown resource returns -32002
                var bad = await McpServer.HandleLineAsync(env, "{\"jsonrpc\":\"2.0\",\"id\":11,\"method\":\"resources/read\",\"params\":{\"uri\":\"codyte://unknown/verbs\"}}");
                using (var doc = JsonDocument.Parse(bad))
                {
                    Assert(doc.RootElement.GetProperty("error").GetProperty("code").GetInt32() == -32002, "unknown resource returns -32002");
                }
            }
            finally { Cleanup(root); }
        }

        private static async Task TestMcpAutoInjectTargetAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                var cadDir = Path.Combine(env.InstallRoot, "autocad-cli");
                var tiaDir = Path.Combine(env.InstallRoot, "tia-portal-cli");
                Directory.CreateDirectory(cadDir);
                Directory.CreateDirectory(tiaDir);
                File.WriteAllText(Path.Combine(cadDir, "cad.cmd"), "@echo off\r\n", Encoding.ASCII);
                File.WriteAllText(Path.Combine(tiaDir, "tia.cmd"), "@echo off\r\n", Encoding.ASCII);

                var captured = new List<string[]>();
                env.RunProcess = (exe, a, wd) =>
                {
                    captured.Add(a ?? Array.Empty<string>());
                    return new ProcessResult { ExitCode = 0, StdOut = "{\"ok\":true}" };
                };
                env.GetEnv = k => k.StartsWith("START_CLI_PIPE_") ? "start-cli-absent-" + Guid.NewGuid().ToString("N") : null;

                var singleDir = Path.Combine(root, "single-dwg");
                Directory.CreateDirectory(singleDir);
                var dwgPath = Path.Combine(singleDir, "panel.dwg");
                File.WriteAllText(dwgPath, "DWG", Encoding.ASCII);

                // 1. Single .dwg in cwd -> auto-inject --file
                var r1 = await McpServer.HandleLineAsync(env, JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0", id = 1, method = "tools/call",
                    @params = new { name = "cli_run", arguments = new { cli = "cad", args = new[] { "layers" }, cwd = singleDir } }
                }));
                using (var doc = JsonDocument.Parse(r1))
                {
                    var text = doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString();
                    using (var p = JsonDocument.Parse(text))
                    {
                        var ap = p.RootElement.GetProperty("appliedProfile");
                        Assert(ap.GetProperty("autoInjected").GetBoolean(), "autoInjected=true");
                        Assert(ap.GetProperty("injectedFlag").GetString() == "--file", "injectedFlag=--file");
                        Assert(ap.GetProperty("injectedSource").GetString() == "cwd-single-target", "source=cwd-single-target");
                    }
                }
                Assert(Array.Exists(captured[0], x => string.Equals(x, dwgPath, StringComparison.OrdinalIgnoreCase)), "dwg path injected into argv");

                // 2. Explicit --file always wins
                var r2 = await McpServer.HandleLineAsync(env, JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0", id = 2, method = "tools/call",
                    @params = new { name = "cli_run", arguments = new { cli = "cad", args = new[] { "layers", "--file", "explicit.dwg" }, cwd = singleDir } }
                }));
                using (var doc = JsonDocument.Parse(r2))
                {
                    var text = doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString();
                    using (var p = JsonDocument.Parse(text))
                        Assert(p.RootElement.GetProperty("appliedProfile").ValueKind == JsonValueKind.Null, "explicit --file must suppress autoInject");
                }
                Assert(Array.Exists(captured[1], x => x == "explicit.dwg") && !Array.Exists(captured[1], x => x == dwgPath), "explicit flag preserved");

                // 3. Discovery verb (env) skips auto-injection
                var r3 = await McpServer.HandleLineAsync(env, JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0", id = 3, method = "tools/call",
                    @params = new { name = "cli_run", arguments = new { cli = "cad", args = new[] { "env" }, cwd = singleDir } }
                }));
                Assert(!Array.Exists(captured[2], x => x == "--file"), "env verb must not auto-inject --file");

                // 4. Ambiguous 2 .dwg files without .codyte.json -> no auto-inject
                var multiDir = Path.Combine(root, "multi-dwg");
                Directory.CreateDirectory(multiDir);
                var dwgA = Path.Combine(multiDir, "a.dwg");
                File.WriteAllText(dwgA, "A", Encoding.ASCII);
                File.WriteAllText(Path.Combine(multiDir, "b.dwg"), "B", Encoding.ASCII);
                await McpServer.HandleLineAsync(env, JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0", id = 4, method = "tools/call",
                    @params = new { name = "cli_run", arguments = new { cli = "cad", args = new[] { "layers" }, cwd = multiDir } }
                }));
                Assert(!Array.Exists(captured[3], x => x == "--file"), "ambiguous 2 .dwg must not auto-inject");

                // 5. .codyte.json defaultTargets resolves ambiguity even with 2 .dwg files
                File.WriteAllText(Path.Combine(multiDir, ".codyte.json"), JsonSerializer.Serialize(new
                {
                    schema = "codyte-profile/v1",
                    projectName = "multi",
                    readOnly = true,
                    defaultTargets = new Dictionary<string, string> { ["cad"] = "./a.dwg" }
                }), Encoding.UTF8);
                var r5 = await McpServer.HandleLineAsync(env, JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0", id = 5, method = "tools/call",
                    @params = new { name = "cli_run", arguments = new { cli = "cad", args = new[] { "layers" }, cwd = multiDir } }
                }));
                using (var doc = JsonDocument.Parse(r5))
                {
                    var text = doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString();
                    using (var p = JsonDocument.Parse(text))
                    {
                        var ap = p.RootElement.GetProperty("appliedProfile");
                        Assert(ap.GetProperty("autoInjected").GetBoolean(), "profile defaultTarget autoInjected");
                        Assert(ap.GetProperty("injectedSource").GetString() == "profile-default-target", "source=profile-default-target");
                    }
                }
                Assert(Array.Exists(captured[4], x => string.Equals(x, dwgA, StringComparison.OrdinalIgnoreCase)), "a.dwg injected from profile");

                // 6. cli_batch auto-injects .ap20 for tia
                var tiaProjDir = Path.Combine(root, "tia-proj");
                Directory.CreateDirectory(tiaProjDir);
                var ap20Path = Path.Combine(tiaProjDir, "line1.ap20");
                File.WriteAllText(ap20Path, "AP20", Encoding.ASCII);
                var r6 = await McpServer.HandleLineAsync(env, JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0", id = 6, method = "tools/call",
                    @params = new
                    {
                        name = "cli_batch",
                        arguments = new
                        {
                            parallel = false,
                            calls = new object[] { new { cli = "tia", args = new[] { "blocks" }, cwd = tiaProjDir } }
                        }
                    }
                }));
                using (var doc = JsonDocument.Parse(r6))
                {
                    var text = doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString();
                    using (var p = JsonDocument.Parse(text))
                    {
                        var item0 = p.RootElement.GetProperty("results")[0];
                        var ap = item0.GetProperty("appliedProfile");
                        Assert(ap.GetProperty("autoInjected").GetBoolean(), "batch autoInjected=true");
                        Assert(ap.GetProperty("injectedFlag").GetString() == "--project", "batch injectedFlag=--project");
                    }
                }
                Assert(Array.Exists(captured[5], x => string.Equals(x, ap20Path, StringComparison.OrdinalIgnoreCase)), "line1.ap20 injected in batch");
            }
            finally { Cleanup(root); }
        }

        private static async Task TestHubTelemetryRotationAndBenchTableAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                // 1. Rotation cap (maxFiles=3, tiny maxFileBytes=550)
                for (var i = 0; i < 25; i++)
                {
                    HubTelemetry.Append(env, new HubTelemetryEntry
                    {
                        Ts = "2026-12-22T21:00:00.000Z",
                        Cli = "cad",
                        Verb = "layers",
                        Transport = i % 2 == 0 ? "daemon" : "process",
                        ConnectMs = i % 2 == 0 ? 1 : 0,
                        QueueMs = 0,
                        ExecMs = 10 + i,
                        Ok = i != 5,
                        ErrorCode = i == 5 ? "EXIT_1" : null
                    }, maxFileBytes: 550, maxFiles: 3);
                }

                var files = HubTelemetry.ListLogFiles(env, 3);
                Assert(files.Length <= 3 && files.Length >= 2, "rotation keeps 2..3 files, got " + files.Length);
                var entries = HubTelemetry.ReadEntries(env);
                Assert(entries.Count > 0 && entries.Count < 25, "oldest rotated file dropped beyond 3 files, got " + entries.Count);

                // 2. Real cli_run appends telemetry row with expected schema fields
                var cadDir = Path.Combine(env.InstallRoot, "autocad-cli");
                Directory.CreateDirectory(cadDir);
                File.WriteAllText(Path.Combine(cadDir, "cad.cmd"), "@echo off\r\n", Encoding.ASCII);
                env.GetEnv = k => k == "START_CLI_PIPE_CAD" ? "start-cli-absent-tel-" + Guid.NewGuid().ToString("N") : null;
                env.RunProcess = (exe, a, wd) => new ProcessResult { ExitCode = 0, StdOut = "{\"ok\":true}" };
                await McpServer.HandleLineAsync(env, JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0", id = 1, method = "tools/call",
                    @params = new { name = "cli_run", arguments = new { cli = "cad", args = new[] { "telemetry-probe" } } }
                }));

                var rawActive = File.ReadAllText(HubTelemetry.ResolveActiveLogPath(env), Encoding.UTF8);
                Assert(rawActive.Contains("\"verb\":\"telemetry-probe\"") &&
                       rawActive.Contains("\"transport\":\"process\"") &&
                       rawActive.Contains("\"connectMs\"") &&
                       rawActive.Contains("\"queueMs\"") &&
                       rawActive.Contains("\"execMs\"") &&
                       rawActive.Contains("\"ok\":true") &&
                       rawActive.Contains("\"errorCode\""),
                    "active telemetry JSONL contains all required fields");

                // 3. codyte bench (no args) returns telemetry p50/p95 summary <= 9.5 KB
                var benchJson = await HubCommands.BenchAsync(env, Array.Empty<string>());
                Assert(benchJson.ExitCode == 0, "bench summary exits 0");
                var jsonText = HubCommands.Serialize(benchJson.Payload);
                Assert(Encoding.UTF8.GetByteCount(jsonText) <= CliOutputGuard.AntigravityMaxBytes, "bench summary <= 9.5 KB");
                using (var doc = JsonDocument.Parse(jsonText))
                {
                    Assert(doc.RootElement.GetProperty("mode").GetString() == "telemetry", "mode=telemetry");
                    var table = doc.RootElement.GetProperty("table").GetString();
                    Assert(table.Contains("p50 ms") && table.Contains("p95 ms") && table.Contains("telemetry-probe"), "summary table includes p50/p95 and recorded verb");
                }

                // 4. codyte bench --format table returns bounded ASCII table
                var benchTbl = await HubCommands.BenchAsync(env, new[] { "--format", "table" });
                Assert(benchTbl.ExitCode == 0 && !string.IsNullOrWhiteSpace(benchTbl.RawOutput), "bench --format table returns raw table");
                Assert(benchTbl.RawOutput.Contains("p50 ms") && benchTbl.RawOutput.Contains("p95 ms"), "table header present");
                Assert(Encoding.UTF8.GetByteCount(benchTbl.RawOutput) <= CliOutputGuard.AntigravityMaxBytes, "bench table <= 9.5 KB");
            }
            finally { Cleanup(root); }
        }

        private static async Task TestMcpCliBatchHostAwareMaxBytesAsync()
        {
            var env = CreateSandbox(out var root);
            var prevClientKind = McpServer.ClientHostKind;
            try
            {
                var cadDir = Path.Combine(env.InstallRoot, "autocad-cli");
                Directory.CreateDirectory(cadDir);
                File.WriteAllText(Path.Combine(cadDir, "cad.cmd"), "@echo off\r\n", Encoding.ASCII);
                env.RunProcess = (exe, a, wd) => new ProcessResult { ExitCode = 0, StdOut = "{\"ok\":true}" };
                var absentPipe = "start-cli-absent-max-" + Guid.NewGuid().ToString("N");

                async Task<int> QueryReportedMaxBytesAsync(Func<string, string> envFn, int? explicitMax = null)
                {
                    env.GetEnv = k => k == "START_CLI_PIPE_CAD" ? absentPipe : envFn(k);
                    object argsObj = explicitMax.HasValue
                        ? (object)new { maxBytes = explicitMax.Value, calls = new object[] { new { cli = "cad", args = new[] { "info" } } } }
                        : new { calls = new object[] { new { cli = "cad", args = new[] { "info" } } } };
                    var req = JsonSerializer.Serialize(new
                    {
                        jsonrpc = "2.0",
                        id = 1,
                        method = "tools/call",
                        @params = new { name = "cli_batch", arguments = argsObj }
                    });
                    var resp = await McpServer.HandleLineAsync(env, req);
                    using (var doc = JsonDocument.Parse(resp))
                    {
                        var text = doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString();
                        using (var p = JsonDocument.Parse(text))
                            return p.RootElement.GetProperty("maxBytes").GetInt32();
                    }
                }

                // 1. ANTIGRAVITY_* env var -> 9000
                McpServer.ClientHostKind = null;
                var agyEnvMax = await QueryReportedMaxBytesAsync(k => k == "ANTIGRAVITY_AGENT" ? "1" : null);
                Assert(agyEnvMax == 9000, "Antigravity env default maxBytes must be 9000, got " + agyEnvMax);

                // 2. Unknown MCP host (Antigravity strips ANTIGRAVITY_* from MCP server env) -> 9000 (never 100000)
                McpServer.ClientHostKind = null;
                var unknownMax = await QueryReportedMaxBytesAsync(_ => null);
                Assert(unknownMax == 9000, "Unknown MCP host default maxBytes must be 9000, got " + unknownMax);

                // 3. Antigravity CHROME_DEVTOOLS_MCP_JS hint -> 9000
                McpServer.ClientHostKind = null;
                var devtoolsMax = await QueryReportedMaxBytesAsync(k => k == "CHROME_DEVTOOLS_MCP_JS" ? @"C:\Apps\Antigravity\chrome-devtools-mcp.js" : null);
                Assert(devtoolsMax == 9000, "Antigravity CHROME_DEVTOOLS_MCP_JS hint must default to 9000, got " + devtoolsMax);

                // 4. CLAUDECODE env var -> 25000
                McpServer.ClientHostKind = null;
                var claudeEnvMax = await QueryReportedMaxBytesAsync(k => k == "CLAUDECODE" ? "1" : null);
                Assert(claudeEnvMax == 25000, "Claude env default maxBytes must be 25000, got " + claudeEnvMax);

                // 5. MCP initialize clientInfo.name detection (Claude vs Antigravity)
                await McpServer.HandleLineAsync(env,
                    "{\"jsonrpc\":\"2.0\",\"id\":10,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2024-11-05\",\"clientInfo\":{\"name\":\"claude-code\",\"version\":\"1.0\"}}}");
                var claudeClientMax = await QueryReportedMaxBytesAsync(_ => null);
                Assert(claudeClientMax == 25000, "Claude clientInfo default maxBytes must be 25000, got " + claudeClientMax);

                await McpServer.HandleLineAsync(env,
                    "{\"jsonrpc\":\"2.0\",\"id\":11,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2024-11-05\",\"clientInfo\":{\"name\":\"antigravity\",\"version\":\"2.0\"}}}");
                var agyClientMax = await QueryReportedMaxBytesAsync(_ => null);
                Assert(agyClientMax == 9000, "Antigravity clientInfo default maxBytes must be 9000, got " + agyClientMax);

                // 6. Explicit caller maxBytes always overrides host default
                var explicitOverride = await QueryReportedMaxBytesAsync(k => k == "ANTIGRAVITY_AGENT" ? "1" : null, explicitMax: 12345);
                Assert(explicitOverride == 12345, "Explicit maxBytes must override default, got " + explicitOverride);
            }
            finally
            {
                McpServer.ClientHostKind = prevClientKind;
                Cleanup(root);
            }
        }

        private static async Task TestMcpCliBatchTruncatorShownBytesInvariantAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                var cadDir = Path.Combine(env.InstallRoot, "autocad-cli");
                Directory.CreateDirectory(cadDir);
                File.WriteAllText(Path.Combine(cadDir, "cad.cmd"), "@echo off\r\n", Encoding.ASCII);
                var absentPipe = "start-cli-absent-trunc-" + Guid.NewGuid().ToString("N");
                env.GetEnv = k => k == "START_CLI_PIPE_CAD" ? absentPipe : (k == "ANTIGRAVITY_AGENT" ? "1" : null);

                // Build a compact single-line heavily-quoted JSON payload (~1,492 B raw, >2,000 B JSON-escaped)
                // that previously triggered head/tail overlap (shownBytes: 1895 > totalBytes: 1492).
                var entries = new List<string>();
                for (var i = 0; i < 38; i++)
                    entries.Add("{\"id\":\"TAG-" + i.ToString("D3") + "\",\"desc\":\"Valvula ação elétrica " + i + "\"}");
                var denseJson = "{\"ok\":true,\"items\":[" + string.Join(",", entries) + "]}";
                var denseRawBytes = Encoding.UTF8.GetByteCount(denseJson);

                // Direct unit sweep across budgets from tiny (100 B) up to just below JSON-escaped size
                foreach (var budget in new[] { 120, 300, 700, 1200, denseRawBytes, denseRawBytes + 150, denseRawBytes + 400 })
                {
                    var view = Start.Cli.Mcp.McpBatchRouter.BuildTruncatedView(env, 0, denseJson, budget);
                    Assert(view.TotalBytes == denseRawBytes, "totalBytes must equal raw UTF-8 byte count");
                    Assert(view.ShownBytes >= 0 && view.ShownBytes <= view.TotalBytes,
                        "shownBytes (" + view.ShownBytes + ") must be <= totalBytes (" + view.TotalBytes + ") for budget=" + budget);
                    if (view.Truncated)
                    {
                        Assert(view.ShownBytes < view.TotalBytes,
                            "truncated view must have shownBytes (" + view.ShownBytes + ") < totalBytes (" + view.TotalBytes + ") for budget=" + budget);
                        Assert(view.BudgetNote == "[" + view.ShownBytes + "/" + view.TotalBytes + " B]",
                            "budgetNote must match [shown/total B], got " + view.BudgetNote);
                    }
                }

                // End-to-end cli_batch with 2 dense single-line JSON calls under tight budget (3000 B)
                env.RunProcess = (exe, a, wd) => new ProcessResult { ExitCode = 0, StdOut = denseJson };
                var batchReq = JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 77,
                    method = "tools/call",
                    @params = new
                    {
                        name = "cli_batch",
                        arguments = new
                        {
                            maxBytes = 3000,
                            calls = new object[]
                            {
                                new { cli = "cad", args = new[] { "layers" } },
                                new { cli = "cad", args = new[] { "blocks" } }
                            }
                        }
                    }
                });
                var respLine = await McpServer.HandleLineAsync(env, batchReq);
                using (var doc = JsonDocument.Parse(respLine))
                {
                    var text = doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString();
                    var totalUtf8 = Encoding.UTF8.GetByteCount(text);
                    Assert(totalUtf8 <= 3000, "cli_batch serialized JSON must fit <= 3000 B, got " + totalUtf8);
                    using (var payload = JsonDocument.Parse(text))
                    {
                        foreach (var item in payload.RootElement.GetProperty("results").EnumerateArray())
                        {
                            var shown = item.GetProperty("shownBytes").GetInt32();
                            var total = item.GetProperty("totalBytes").GetInt32();
                            Assert(shown >= 0 && shown <= total, "batch item shownBytes (" + shown + ") <= totalBytes (" + total + ")");
                            Assert(item.GetProperty("truncated").GetBoolean(), "dense items must be truncated under 3000 B");
                        }
                    }
                }
            }
            finally { Cleanup(root); }
        }

        private static async Task TestMcpShimOnlyVerbsBypassDaemonAsync()
        {
            var env = CreateSandbox(out var root);
            var pipeName = "start-cli-test-shim-bypass-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                var cadScripts = Path.Combine(env.InstallRoot, "autocad-cli", "scripts");
                Directory.CreateDirectory(cadScripts);
                File.WriteAllText(Path.Combine(cadScripts, "cad.ps1"), "# dummy shim\r\n", Encoding.ASCII);

                env.GetEnv = k =>
                {
                    if (k == "START_CLI_PIPE_CAD") return pipeName;
                    if (k == "ANTIGRAVITY_AGENT") return "1";
                    return null;
                };

                var shimInvocations = new List<string>();
                env.RunProcess = (exe, args, wd) =>
                {
                    var joined = string.Join(" ", args ?? Array.Empty<string>());
                    shimInvocations.Add(exe + " " + joined);
                    return new ProcessResult
                    {
                        ExitCode = 0,
                        StdOut = "{\"ok\":true,\"from\":\"shim-process\",\"args\":\"" + joined.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"}"
                    };
                };

                var daemonCalls = new List<string>();
                using (var server = new CliDaemonServer(
                    pipeName,
                    req =>
                    {
                        var verb = req.Args != null && req.Args.Length > 0 ? req.Args[0] : "";
                        daemonCalls.Add(verb);
                        if (string.Equals(verb, "init", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(verb, "update", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(verb, "uninstall", StringComparison.OrdinalIgnoreCase))
                        {
                            return new CliDaemonResponse
                            {
                                Ok = false,
                                ExitCode = 2,
                                Stdout = "{\"ok\":false,\"error\":{\"code\":\"verb-unknown\"}}"
                            };
                        }
                        return new CliDaemonResponse
                        {
                            Ok = true,
                            ExitCode = 0,
                            Stdout = "{\"ok\":true,\"from\":\"daemon-pipe\",\"verb\":\"" + verb + "\"}"
                        };
                    },
                    idleTimeoutMs: 15000))
                {
                    server.Start();

                    // 1. cli_run with shim-only verbs (`init`, `update`, `uninstall`, `daemon`) must bypass running daemon
                    foreach (var verbArgs in new[] { new[] { "init", "--brief" }, new[] { "update" }, new[] { "uninstall" }, new[] { "daemon", "status" } })
                    {
                        var req = JsonSerializer.Serialize(new
                        {
                            jsonrpc = "2.0",
                            id = 1,
                            method = "tools/call",
                            @params = new { name = "cli_run", arguments = new { cli = "cad", args = verbArgs } }
                        });
                        var resp = await McpServer.HandleLineAsync(env, req);
                        using (var doc = JsonDocument.Parse(resp))
                        {
                            var res = doc.RootElement.GetProperty("result");
                            Assert(!res.GetProperty("isError").GetBoolean(), "shim-only cli_run must succeed for " + verbArgs[0] + ": " + resp);
                            var text = res.GetProperty("content")[0].GetProperty("text").GetString();
                            using (var p = JsonDocument.Parse(text))
                            {
                                Assert(p.RootElement.GetProperty("transport").GetString() == "process", "transport=process for " + verbArgs[0]);
                                Assert(p.RootElement.GetProperty("fallbackReason").GetString() == "shim-only-verb", "fallbackReason=shim-only-verb for " + verbArgs[0]);
                                Assert(p.RootElement.GetProperty("output").GetProperty("from").GetString() == "shim-process", "executed via shim for " + verbArgs[0]);
                            }
                        }
                    }
                    Assert(daemonCalls.Count == 0, "daemon must never receive shim-only verbs, got: " + string.Join(",", daemonCalls));

                    // 2. cli_batch mixing shim-only `init --brief` and normal `layers --json`: call 0 -> process, call 1 -> daemon
                    var batchReq = JsonSerializer.Serialize(new
                    {
                        jsonrpc = "2.0",
                        id = 2,
                        method = "tools/call",
                        @params = new
                        {
                            name = "cli_batch",
                            arguments = new
                            {
                                calls = new object[]
                                {
                                    new { cli = "cad", args = new[] { "init", "--brief" } },
                                    new { cli = "cad", args = new[] { "layers", "--json" } }
                                }
                            }
                        }
                    });
                    var batchResp = await McpServer.HandleLineAsync(env, batchReq);
                    using (var doc = JsonDocument.Parse(batchResp))
                    {
                        var res = doc.RootElement.GetProperty("result");
                        Assert(!res.GetProperty("isError").GetBoolean(), "mixed cli_batch must succeed: " + batchResp);
                        using (var p = JsonDocument.Parse(res.GetProperty("content")[0].GetProperty("text").GetString()))
                        {
                            var results = p.RootElement.GetProperty("results");
                            Assert(results[0].GetProperty("transport").GetString() == "process", "batch init call used process");
                            Assert(results[1].GetProperty("transport").GetString() == "daemon", "batch layers call used daemon");
                        }
                    }
                    Assert(daemonCalls.Count == 1 && daemonCalls[0] == "layers", "daemon received only non-shim verb 'layers'");

                    // 3. When only runtime/cad.exe (worker) + scripts/cad.ps1 exist, ResolveShimOnlyLaunch prefers scripts/cad.ps1
                    var runtimeDir = Path.Combine(env.InstallRoot, "autocad-cli", "runtime");
                    Directory.CreateDirectory(runtimeDir);
                    File.WriteAllText(Path.Combine(runtimeDir, "cad.exe"), "fake-worker", Encoding.ASCII);
                    var shimSpec = Start.Cli.Mcp.McpLauncher.ResolveShimOnlyLaunch(env, Catalog.FindProduct("cad"));
                    Assert(shimSpec != null && !shimSpec.IsDirectExe && string.Join(" ", shimSpec.PrefixArgs).EndsWith("cad.ps1", StringComparison.OrdinalIgnoreCase),
                        "ResolveShimOnlyLaunch prefers scripts/cad.ps1 over runtime/cad.exe worker");
                }
            }
            finally { Cleanup(root); }
        }

        private static async Task TestEnsureShimCommercialZipLayoutAsync()
        {
            // 1. Unit checks for EnsureShim priority order: scripts/<cmd>.exe > runtime/<cmd>.exe > scripts/<cmd>.ps1
            var env = CreateSandbox(out var root);
            try
            {
                var ignSpec = Catalog.FindProduct("ignition");
                var ignDest = Path.Combine(env.InstallRoot, ignSpec.InstallFolder);
                Directory.CreateDirectory(Path.Combine(ignDest, "scripts"));
                Directory.CreateDirectory(Path.Combine(ignDest, "runtime"));
                var ignScriptsExe = Path.Combine(ignDest, "scripts", "ignition.exe");
                var ignRuntimeExe = Path.Combine(ignDest, "runtime", "ignition.exe");
                var ignScriptsPs1 = Path.Combine(ignDest, "scripts", "ignition.ps1");
                File.WriteAllText(ignScriptsExe, "MOCK-IGNITION-SHIM");
                File.WriteAllText(ignRuntimeExe, "MOCK-IGNITION-RUNTIME");
                File.WriteAllText(ignScriptsPs1, "Write-Output '{\"ok\":true}'");

                var ignShim = HubCommands.EnsureShim(env, ignSpec, ignDest);
                Assert(ignShim == Path.Combine(env.LocalBinDir, "ignition.cmd"), "EnsureShim returns ignition.cmd path");
                Assert(File.Exists(ignShim), "ignition.cmd shim created");
                var ignShimText = File.ReadAllText(ignShim, Encoding.ASCII);
                Assert(ignShimText.Contains("\"" + ignScriptsExe + "\" %*"), "EnsureShim prefers scripts/ignition.exe over runtime/ignition.exe");
                Assert(HubCommands.FindInstalledCommand(env, ignSpec, ignDest) == ignShim, "FindInstalledCommand resolves ignition.cmd in LocalBinDir");

                var tcSpec = Catalog.FindProduct("twincat");
                var tcDest = Path.Combine(env.InstallRoot, tcSpec.InstallFolder);
                Directory.CreateDirectory(Path.Combine(tcDest, "runtime"));
                var tcRuntimeExe = Path.Combine(tcDest, "runtime", "twincat.exe");
                File.WriteAllText(tcRuntimeExe, "MOCK-TWINCAT-RUNTIME");

                var tcShim = HubCommands.EnsureShim(env, tcSpec, tcDest);
                Assert(tcShim == Path.Combine(env.LocalBinDir, "twincat.cmd"), "EnsureShim returns twincat.cmd path");
                Assert(File.Exists(tcShim), "twincat.cmd shim created");
                var tcShimText = File.ReadAllText(tcShim, Encoding.ASCII);
                Assert(tcShimText.Contains("\"" + tcRuntimeExe + "\" %*"), "EnsureShim resolves runtime/twincat.exe");
                Assert(HubCommands.FindInstalledCommand(env, tcSpec, tcDest) == tcShim, "FindInstalledCommand resolves twincat.cmd in LocalBinDir");

                var cadSpec = Catalog.FindProduct("cad");
                var cadDest = Path.Combine(env.InstallRoot, cadSpec.InstallFolder);
                Directory.CreateDirectory(Path.Combine(cadDest, "scripts"));
                var cadPs1 = Path.Combine(cadDest, "scripts", "cad.ps1");
                File.WriteAllText(cadPs1, "Write-Output '{\"ok\":true}'");

                var cadShim = HubCommands.EnsureShim(env, cadSpec, cadDest);
                Assert(cadShim == Path.Combine(env.LocalBinDir, "cad.cmd"), "EnsureShim returns cad.cmd path for scripts/cad.ps1");
                var cadShimText = File.ReadAllText(cadShim, Encoding.ASCII);
                Assert(cadShimText.Contains("pwsh -NoProfile -ExecutionPolicy Bypass -File \"" + cadPs1 + "\" %*"),
                    "EnsureShim wraps scripts/cad.ps1 with pwsh -NoProfile -ExecutionPolicy Bypass -File");
            }
            finally { Cleanup(root); }

            // 2. End-to-end InstallAsync + Doctor with commercial zip layout (ignition + twincat)
            var ignZip = MakeZip(
                ("scripts/ignition.exe", "IGN-SHIM"),
                ("runtime/ignition.exe", "IGN-RT"),
                ("scripts/ignition.ps1", "Write-Output '{}'"),
                ("SKILL.md", "# Ignition Skill\n"));
            var ignSha = HubCommands.ComputeSha256Hex(ignZip);

            var tcZip = MakeZip(
                ("runtime/twincat.exe", "TC-RT"),
                ("SKILL.md", "# TwinCAT Skill\n"));
            var tcSha = HubCommands.ComputeSha256Hex(tcZip);

            var handler = new MockHttpHandler(req =>
            {
                var p = req.RequestUri.AbsolutePath;
                if (p == "/ignition-cli/latest.json")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { version = "0.2.0", sha256 = ignSha }), Encoding.UTF8, "application/json") };
                if (p == "/ignition-cli/pacote.zip")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(ignZip) };
                if (p == "/twincat-cli/latest.json")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { version = "0.2.0", sha256 = tcSha }), Encoding.UTF8, "application/json") };
                if (p == "/twincat-cli/pacote.zip")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(tcZip) };
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var e2eEnv = CreateSandbox(out var e2eRoot, handler);
            try
            {
                var ignRes = await HubCommands.InstallAsync(e2eEnv, new[] { "ignition", "--apply" });
                Assert(ignRes.ExitCode == 0, "install ignition --apply exit 0");
                var ignJson = HubCommands.Serialize(ignRes.Payload);
                Assert(!ignJson.Contains("\"shim\":null"), "ignition install shim must not be null: " + ignJson);
                Assert(!ignJson.Contains("binary-not-installed"), "ignition install must run skillSync: " + ignJson);
                Assert(File.Exists(Path.Combine(e2eEnv.UserProfileDir, ".claude", "skills", "ignition", "SKILL.md")), "ignition skill synced");

                var tcRes = await HubCommands.InstallAsync(e2eEnv, new[] { "twincat", "--apply" });
                Assert(tcRes.ExitCode == 0, "install twincat --apply exit 0");
                var tcJson = HubCommands.Serialize(tcRes.Payload);
                Assert(!tcJson.Contains("\"shim\":null"), "twincat install shim must not be null: " + tcJson);
                Assert(!tcJson.Contains("binary-not-installed"), "twincat install must run skillSync: " + tcJson);
                Assert(File.Exists(Path.Combine(e2eEnv.UserProfileDir, ".claude", "skills", "twincat", "SKILL.md")), "twincat skill synced");

                var docRes = HubCommands.Doctor(e2eEnv, Array.Empty<string>());
                Assert(docRes.ExitCode == 0, "doctor exit 0");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(docRes.Payload)))
                {
                    bool ignInstalled = false, tcInstalled = false;
                    foreach (var cli in doc.RootElement.GetProperty("clis").EnumerateArray())
                    {
                        var id = cli.GetProperty("id").GetString();
                        if (id == "ignition") ignInstalled = cli.GetProperty("installed").GetBoolean();
                        if (id == "twincat") tcInstalled = cli.GetProperty("installed").GetBoolean();
                    }
                    Assert(ignInstalled, "doctor must report ignition installed: true");
                    Assert(tcInstalled, "doctor must report twincat installed: true");
                }
            }
            finally { Cleanup(e2eRoot); }
        }

        private static async Task TestMenuTreeNonTtyAndUninstallAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                // 1. Root tree structure
                var rootMenu = MenuCommand.BuildRootMenu();
                Assert(rootMenu.Count == 8, "root menu has 8 options");
                Assert(rootMenu[0].Id == "detect" && rootMenu[1].Id == "install" && rootMenu[2].Id == "update" &&
                       rootMenu[3].Id == "uninstall" && rootMenu[4].Id == "skills" && rootMenu[5].Id == "doctor" &&
                       rootMenu[6].Id == "doctor-fix" && rootMenu[7].Id == "exit", "root menu option ids match expected tree");
                Assert(rootMenu[6].Label.Contains("doctor --fix"), "doctor-fix root menu label references doctor --fix");

                var skillsMenu = MenuCommand.BuildSkillsMenu();
                Assert(skillsMenu.Count == 4, "skills submenu has 3 actions + back");
                Assert(skillsMenu[0].Id == "install" && skillsMenu[1].Id == "sync" && skillsMenu[2].Id == "info" && skillsMenu[3].Id == "back",
                    "skills submenu ids match expected");

                // 2. Install & uninstall submenus reflect live installed state
                var projSpec = Catalog.FindProduct("proj");
                var projDir = Path.Combine(env.InstallRoot, projSpec.InstallFolder);
                Directory.CreateDirectory(projDir);
                File.WriteAllText(Path.Combine(projDir, "proj.py"), "print('{}')");
                var projShim = HubCommands.EnsureShim(env, projSpec, projDir);
                Assert(File.Exists(projShim), "proj shim created for menu test");

                var installMenu = MenuCommand.BuildInstallMenu(env);
                Assert(installMenu.Count == 12, "install submenu has 10 CLIs + Instalar todos + Voltar");
                Assert(installMenu[10].Id == "all" && installMenu[11].Id == "back", "install submenu ends with all + back");
                var projOpt = installMenu[9];
                Assert(projOpt.Id == "proj" && projOpt.Label.Contains("[instalado]"), "installed proj marked [instalado]");
                var tiaOpt = installMenu[0];
                Assert(tiaOpt.Id == "tia" && tiaOpt.Label.Contains("[disponível]"), "uninstalled tia marked [disponível]");

                var uninstallMenu = MenuCommand.BuildUninstallMenu(env);
                Assert(uninstallMenu.Count == 2 && uninstallMenu[0].Id == "proj" && uninstallMenu[1].Id == "back",
                    "uninstall submenu lists only installed CLIs + back");

                // 3. Strict non-TTY and --json guards (never block on ReadKey)
                var nonTty = await MenuCommand.MenuAsync(env, Array.Empty<string>(), isInteractive: () => false);
                Assert(nonTty.ExitCode == 2, "non-TTY menu returns exit code 2");
                var nonTtyJson = HubCommands.Serialize(nonTty.Payload);
                Assert(nonTtyJson.Contains("\"ok\":false") && nonTtyJson.Contains("\"verb\":\"menu\"") &&
                       nonTtyJson.Contains("\"error\":\"interactive_tty_required\"") && nonTtyJson.Contains("codyte detect"),
                    "non-TTY menu returns structured JSON error: " + nonTtyJson);

                var jsonFlag = await MenuCommand.MenuAsync(env, new[] { "--json" }, isInteractive: () => true);
                Assert(jsonFlag.ExitCode == 2, "--json menu returns exit code 2 even if interactive");
                Assert(HubCommands.Serialize(jsonFlag.Payload).Contains("interactive_tty_required"), "--json menu reports interactive_tty_required");

                var viaProgram = await Start.Cli.Program.RunAsync(env, new[] { "menu", "--json" });
                Assert(viaProgram.ExitCode == 2, "Program.RunAsync routes menu verb");

                var menuHelp = await Start.Cli.Program.RunAsync(env, new[] { "menu", "--help" });
                Assert(menuHelp.ExitCode == 0, "menu --help returns exit 0");
                Assert(Encoding.UTF8.GetByteCount(HubCommands.Serialize(menuHelp.Payload)) < 2048, "menu --help schema < 2 KB");

                // 4. UninstallProduct runs uninstall.ps1 if present and cleans shim + managed dir
                var ranUninstallScript = false;
                Directory.CreateDirectory(Path.Combine(projDir, "scripts"));
                File.WriteAllText(Path.Combine(projDir, "scripts", "uninstall.ps1"), "# mock uninstall");
                env.RunProcess = (file, pArgs, wd) =>
                {
                    if (pArgs != null && Array.Exists(pArgs, a => a.EndsWith("uninstall.ps1", StringComparison.OrdinalIgnoreCase)))
                        ranUninstallScript = true;
                    return new ProcessResult { ExitCode = 0, StdOut = "ok" };
                };

                var unres = MenuCommand.UninstallProduct(env, projSpec);
                Assert(unres.Ok, "UninstallProduct succeeds: " + unres.Message);
                Assert(ranUninstallScript && unres.RanScript, "UninstallProduct invokes scripts/uninstall.ps1");
                Assert(unres.RemovedShim && !File.Exists(projShim), "UninstallProduct removes shim");
                Assert(unres.RemovedInstallDir && !Directory.Exists(projDir), "UninstallProduct removes managed installDir");

                // 5. UninstallProduct never deletes external dev dirs outside InstallRoot
                var extDir = Path.Combine(root, "external-cad-dev");
                Directory.CreateDirectory(extDir);
                var cadSpec = Catalog.FindProduct("cad");
                env.GetEnv = name => name == cadSpec.EnvHomeVar ? extDir : null;
                var extRes = MenuCommand.UninstallProduct(env, cadSpec);
                Assert(extRes.Ok && !extRes.RemovedInstallDir && Directory.Exists(extDir),
                    "UninstallProduct refuses to delete external dir outside InstallRoot");
            }
            finally { Cleanup(root); }
        }

        private static async Task TestEnsureUserPathIdempotentAndSandboxedAsync()
        {
            // 1. Pure unit tests on InstallCommand.EnsureUserPath with mock delegates
            string mockUserPath = null;
            string mockProcPath = @"C:\Windows\System32";
            var userWrites = 0;

            var added1 = InstallCommand.EnsureUserPath(
                @"C:\Users\<demo>\.local\bin",
                getUserPath: () => mockUserPath,
                setUserPath: v => { mockUserPath = v; userWrites++; },
                getProcessPath: () => mockProcPath,
                setProcessPath: v => mockProcPath = v);

            Assert(added1, "first EnsureUserPath call adds to empty User PATH");
            Assert(userWrites == 1 && mockUserPath == @"C:\Users\<demo>\.local\bin", "User PATH set cleanly");
            Assert(mockProcPath.Contains(@"C:\Users\<demo>\.local\bin"), "process PATH also updated");

            // Idempotent with trailing slash + different case
            var added2 = InstallCommand.EnsureUserPath(
                @"c:\users\<demo>\.local\bin\",
                getUserPath: () => mockUserPath,
                setUserPath: v => { mockUserPath = v; userWrites++; },
                getProcessPath: () => mockProcPath,
                setProcessPath: v => mockProcPath = v);

            Assert(!added2 && userWrites == 1, "second EnsureUserPath call is idempotent (no duplicate write)");

            // Appends cleanly to existing User PATH
            mockUserPath = @"C:\Tools\Bin;";
            var added3 = InstallCommand.EnsureUserPath(
                @"C:\Users\<demo>\.local\bin",
                getUserPath: () => mockUserPath,
                setUserPath: v => { mockUserPath = v; userWrites++; },
                getProcessPath: () => mockProcPath,
                setProcessPath: v => mockProcPath = v);

            Assert(added3 && mockUserPath == @"C:\Tools\Bin;C:\Users\<demo>\.local\bin", "EnsureUserPath appends without double semicolon");

            // 2. Integration with InstallAsync --apply via mockable EnsureUserPath delegate
            var zipBytes = MakeZip(("proj.py", "print('{}')"), ("SKILL.md", "# Proj\n"));
            var sha = HubCommands.ComputeSha256Hex(zipBytes);
            var handler = new MockHttpHandler(req =>
            {
                if (req.RequestUri.AbsolutePath == "/proj-cli/latest.json")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { version = "0.4.0", sha256 = sha }), Encoding.UTF8, "application/json") };
                if (req.RequestUri.AbsolutePath == "/proj-cli/pacote.zip")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var env = CreateSandbox(out var root, handler);
            try
            {
                Assert(!env.IsDefaultLocalBin, "sandbox env defaults IsDefaultLocalBin=false");
                string capturedBinDir = null;
                env.EnsureUserPath = dir => { capturedBinDir = dir; return true; };

                var res = await HubCommands.InstallAsync(env, new[] { "proj", "--apply" });
                Assert(res.ExitCode == 0, "install proj --apply succeeds");
                Assert(capturedBinDir == env.LocalBinDir, "InstallAsync invokes EnsureUserPath with env.LocalBinDir");
                Assert(HubCommands.Serialize(res.Payload).Contains("\"userPathUpdated\":true"), "payload reports userPathUpdated: true");
            }
            finally { Cleanup(root); }
        }

        private static Task TestDoctorFixRepairsAndIdempotencyAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                // PATH intentionally omits LocalBinDir
                var pathCalls = 0;
                var currentPath = @"C:\Windows\System32";
                env.GetEnv = k => k == "PATH" ? currentPath : null;
                env.EnsureUserPath = dir =>
                {
                    pathCalls++;
                    currentPath = currentPath + ";" + dir;
                    return true;
                };

                // 1. Installed proj-cli with MISSING shim
                var projDir = Path.Combine(env.InstallRoot, "proj-cli");
                Directory.CreateDirectory(projDir);
                File.WriteAllText(Path.Combine(projDir, "proj.py"), "print('{\"ok\":true}')\n");

                // 2. Installed autocad-cli with BROKEN shim pointing to non-existent exe
                var cadDir = Path.Combine(env.InstallRoot, "autocad-cli");
                Directory.CreateDirectory(Path.Combine(cadDir, "scripts"));
                var cadExe = Path.Combine(cadDir, "scripts", "cad.exe");
                File.WriteAllText(cadExe, "MOCK-CAD-EXE");
                Directory.CreateDirectory(env.LocalBinDir);
                var brokenCadShim = Path.Combine(env.LocalBinDir, "cad.cmd");
                var brokenContent = "@echo off\r\n\"C:\\nonexistent\\deleted\\cad.exe\" %*\r\n";
                File.WriteAllText(brokenCadShim, brokenContent, Encoding.ASCII);

                // A) Default doctor --fix (without --apply): dry-run by default, no mutation
                var dryRes = HubCommands.Doctor(env, new[] { "--fix" });
                Assert(dryRes.ExitCode == 0, "doctor --fix default dry-run exit 0");
                var dryJson = HubCommands.Serialize(dryRes.Payload);
                var dryBytes = Encoding.UTF8.GetByteCount(dryJson);
                Assert(dryBytes <= CliOutputGuard.AntigravityMaxBytes, "doctor --fix default dry-run <= 9.5 KB, got " + dryBytes);
                Assert(pathCalls == 0, "doctor --fix without --apply must not call EnsureUserPath");
                Assert(!File.Exists(Path.Combine(env.LocalBinDir, "proj.cmd")), "doctor --fix without --apply must not create proj.cmd");
                Assert(File.ReadAllText(brokenCadShim, Encoding.ASCII) == brokenContent, "doctor --fix without --apply must not overwrite broken cad.cmd");

                using (var dryDoc = JsonDocument.Parse(dryJson))
                {
                    var r = dryDoc.RootElement;
                    Assert(r.GetProperty("fix").GetBoolean(), "dry-run reports fix=true");
                    Assert(r.GetProperty("dryRun").GetBoolean(), "doctor --fix without --apply reports dryRun=true");
                    Assert(!r.GetProperty("pathFixed").GetBoolean(), "dry-run reports pathFixed=false");
                    var fixedArr = r.GetProperty("fixed");
                    Assert(fixedArr.GetArrayLength() == 3, "dry-run plans 3 repairs (path + proj shim + cad shim), got " + fixedArr.GetArrayLength());
                    Assert(dryJson.Contains("\"status\":\"planned\""), "dry-run entries have status=planned");
                    Assert(dryJson.Contains("codyte doctor --fix --apply"), "dry-run next includes codyte doctor --fix --apply");
                    Assert(dryJson.Contains("codyte skills sync --apply"), "dry-run next includes codyte skills sync --apply");
                }

                // B) Live --fix --apply: repairs User PATH, creates missing proj.cmd, regenerates broken cad.cmd
                var fixRes = HubCommands.Doctor(env, new[] { "--fix", "--apply" });
                Assert(fixRes.ExitCode == 0, "doctor --fix --apply exit 0");
                var fixJson = HubCommands.Serialize(fixRes.Payload);
                var fixBytes = Encoding.UTF8.GetByteCount(fixJson);
                Assert(fixBytes <= CliOutputGuard.AntigravityMaxBytes, "doctor --fix --apply <= 9.5 KB, got " + fixBytes);
                Assert(pathCalls == 1, "doctor --fix --apply calls EnsureUserPath once");

                var projShim = Path.Combine(env.LocalBinDir, "proj.cmd");
                Assert(File.Exists(projShim), "doctor --fix --apply regenerates missing proj.cmd");
                Assert(File.ReadAllText(projShim, Encoding.ASCII).Contains("proj.py"), "proj.cmd points to proj.py");
                Assert(File.ReadAllText(brokenCadShim, Encoding.ASCII).Contains(cadExe), "doctor --fix --apply repairs broken cad.cmd to point to scripts/cad.exe");

                using (var fixDoc = JsonDocument.Parse(fixJson))
                {
                    var r = fixDoc.RootElement;
                    Assert(r.GetProperty("fix").GetBoolean(), "fix=true");
                    Assert(!r.GetProperty("dryRun").GetBoolean(), "dryRun=false");
                    Assert(r.GetProperty("pathFixed").GetBoolean(), "pathFixed=true");
                    Assert(r.GetProperty("restartTerminalRequired").GetBoolean(), "restartTerminalRequired=true");
                    Assert(r.GetProperty("localBinOnPath").GetBoolean(), "localBinOnPath=true after fix");
                    Assert(r.GetProperty("fixed").GetArrayLength() == 3, "fixed has 3 repaired items");
                    Assert(r.GetProperty("issues").GetArrayLength() >= 2, "issues reports remaining license/skills items");
                    Assert(fixJson.Contains("codyte trial cad"), "next includes codyte trial cad for unlicensed cad");
                    Assert(fixJson.Contains("codyte skills sync --apply"), "next includes codyte skills sync --apply");
                }

                // C) Clean idempotent run: 0 repairs, 0 unnecessary writes
                var projShimBefore = File.GetLastWriteTimeUtc(projShim);
                var cadShimBefore = File.GetLastWriteTimeUtc(brokenCadShim);
                var cleanRes = HubCommands.Doctor(env, new[] { "--fix", "--apply" });
                Assert(cleanRes.ExitCode == 0, "second doctor --fix --apply exit 0");
                var cleanJson = HubCommands.Serialize(cleanRes.Payload);
                Assert(Encoding.UTF8.GetByteCount(cleanJson) <= CliOutputGuard.AntigravityMaxBytes, "clean doctor --fix --apply <= 9.5 KB");
                Assert(pathCalls == 1, "clean doctor --fix --apply does not call EnsureUserPath again");
                Assert(File.GetLastWriteTimeUtc(projShim) == projShimBefore, "clean run does not rewrite proj.cmd");
                Assert(File.GetLastWriteTimeUtc(brokenCadShim) == cadShimBefore, "clean run does not rewrite cad.cmd");

                using (var cleanDoc = JsonDocument.Parse(cleanJson))
                {
                    var r = cleanDoc.RootElement;
                    Assert(!r.GetProperty("pathFixed").GetBoolean(), "clean run pathFixed=false");
                    Assert(r.GetProperty("fixed").GetArrayLength() == 0, "clean run has 0 fixes");
                }
            }
            finally { Cleanup(root); }
            return Task.CompletedTask;
        }

        private static Task TestDoctorLatestVersionCheckAsync()
        {
            // 1. Direct semver comparison unit checks
            Assert(DoctorCommand.IsNewerVersion("0.8.0", "0.8.2"), "0.8.0 < 0.8.2 => updateAvailable: true");
            Assert(!DoctorCommand.IsNewerVersion("0.8.2", "0.8.2"), "0.8.2 == 0.8.2 => updateAvailable: false");
            Assert(!DoctorCommand.IsNewerVersion("0.8.2", null), "offline null => updateAvailable: false");
            Assert(!DoctorCommand.IsNewerVersion("0.9.0", "0.8.2"), "0.9.0 > 0.8.2 => updateAvailable: false");
            Assert(DoctorCommand.IsNewerVersion("0.8.2", "0.10.0"), "numeric segment 10 > 8 => true");

            // 2. Online 0.8.0 < 0.8.2 -> hubUpdateAvailable=true + next hint
            var hits = 0;
            var okHandler = new MockHttpHandler(req =>
            {
                hits++;
                if (req.RequestUri.AbsolutePath == "/codyte/latest.json")
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"version\":\"0.8.2\",\"sha256\":\"deadbeef\"}", Encoding.UTF8, "application/json")
                    };
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var env = CreateSandbox(out var root, okHandler);
            try
            {
                var outdatedRes = DoctorCommand.DoctorWithVersion(env, Array.Empty<string>(), "0.8.0");
                Assert(outdatedRes.ExitCode == 0, "doctor exit 0 when update available");
                var outdatedJson = HubCommands.Serialize(outdatedRes.Payload);
                Assert(Encoding.UTF8.GetByteCount(outdatedJson) <= CliOutputGuard.AntigravityMaxBytes, "doctor payload <= 9.5 KB");
                using (var doc = JsonDocument.Parse(outdatedJson))
                {
                    var r = doc.RootElement;
                    Assert(r.GetProperty("hubVersion").GetString() == "0.8.0", "hubVersion=0.8.0");
                    Assert(r.GetProperty("hubLatestVersion").GetString() == "0.8.2", "hubLatestVersion=0.8.2");
                    Assert(r.GetProperty("hubUpdateAvailable").GetBoolean(), "hubUpdateAvailable=true");
                    Assert(outdatedJson.Contains("codyte update --all --apply"), "next hint includes codyte update --all --apply");
                }

                // 3. Up-to-date 0.8.2 == 0.8.2 -> hubUpdateAvailable=false, no update next hint
                var currentRes = DoctorCommand.DoctorWithVersion(env, Array.Empty<string>(), "0.8.2");
                Assert(currentRes.ExitCode == 0, "doctor exit 0 when up-to-date");
                var currentJson = HubCommands.Serialize(currentRes.Payload);
                using (var doc = JsonDocument.Parse(currentJson))
                {
                    var r = doc.RootElement;
                    Assert(r.GetProperty("hubLatestVersion").GetString() == "0.8.2", "hubLatestVersion=0.8.2");
                    Assert(!r.GetProperty("hubUpdateAvailable").GetBoolean(), "hubUpdateAvailable=false");
                    Assert(!currentJson.Contains("codyte update --all --apply"), "up-to-date omits update hint");
                }

                // 4. --offline skips HTTP completely and returns hubLatestVersion=null, hubUpdateAvailable=false
                var hitsBeforeOffline = hits;
                var offlineRes = DoctorCommand.DoctorWithVersion(env, new[] { "--offline" }, "0.8.0");
                Assert(offlineRes.ExitCode == 0, "doctor --offline exit 0");
                Assert(hits == hitsBeforeOffline, "doctor --offline makes 0 HTTP requests");
                var offlineJson = HubCommands.Serialize(offlineRes.Payload);
                using (var doc = JsonDocument.Parse(offlineJson))
                {
                    var r = doc.RootElement;
                    Assert(r.GetProperty("hubLatestVersion").ValueKind == JsonValueKind.Null, "offline hubLatestVersion=null");
                    Assert(!r.GetProperty("hubUpdateAvailable").GetBoolean(), "offline hubUpdateAvailable=false");
                }

                // 5. Silent fallback when server errors (500)
                var errHandler = new MockHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
                env.Http = new HttpClient(errHandler);
                var errRes = DoctorCommand.DoctorWithVersion(env, Array.Empty<string>(), "0.8.0");
                Assert(errRes.ExitCode == 0, "doctor HTTP 500 fallback exits 0");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(errRes.Payload)))
                {
                    var r = doc.RootElement;
                    Assert(r.GetProperty("hubLatestVersion").ValueKind == JsonValueKind.Null, "error hubLatestVersion=null");
                    Assert(!r.GetProperty("hubUpdateAvailable").GetBoolean(), "error hubUpdateAvailable=false");
                }
            }
            finally { Cleanup(root); }
            return Task.CompletedTask;
        }

        private static async Task TestB1WriteLicenseFileAlternateInstallDirAsync()
        {
            var licBody = "email=eng@example.com\nexpires=2027-01-01\n";
            var licSha = HubCommands.ComputeSha256Hex(Encoding.UTF8.GetBytes(licBody));
            var handler = new MockHttpHandler(req =>
            {
                if (req.RequestUri.AbsolutePath == "/revit-cli/cli-trial/pickup")
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(JsonSerializer.Serialize(new { lic = licBody, sha256 = licSha }), Encoding.UTF8, "application/json")
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var env = CreateSandbox(out var root, handler);
            try
            {
                // 1. Alternate install dir under ~/.agents/skills/revit-cli (like PC-PROJETOS5)
                var altRevitDir = Path.Combine(env.UserProfileDir, ".agents", "skills", "revit-cli");
                Directory.CreateDirectory(altRevitDir);
                var expectedRevitLic = Path.Combine(altRevitDir, "revit.lic");

                var dryPickup = await HubCommands.LicenseAsync(env, new[] { "revit", "--pickup", "START-AB12-CD34" });
                Assert(dryPickup.ExitCode == 0, "revit pickup dry-run exit 0");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(dryPickup.Payload)))
                {
                    Assert(string.Equals(doc.RootElement.GetProperty("destination").GetString(), expectedRevitLic, StringComparison.OrdinalIgnoreCase),
                        "dry-run destination must point to detected alternate installDir");
                }

                var applyPickup = await HubCommands.LicenseAsync(env, new[] { "revit", "--pickup", "START-AB12-CD34", "--apply" });
                Assert(applyPickup.ExitCode == 0, "revit pickup --apply exit 0");
                Assert(File.Exists(expectedRevitLic), "revit.lic must be written inside ~/.agents/skills/revit-cli");
                Assert(!File.Exists(Path.Combine(env.InstallRoot, "revit-cli", "revit.lic")),
                    "must not write revit.lic into unused InstallRoot when installed elsewhere");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(applyPickup.Payload)))
                {
                    Assert(string.Equals(doc.RootElement.GetProperty("licensePath").GetString(), expectedRevitLic, StringComparison.OrdinalIgnoreCase),
                        "licensePath returned must match actual alternate installDir path");
                }

                // 2. Fallback to InstallRoot when product is NOT installed yet (e.g. eplan)
                var srcLic = Path.Combine(root, "eplan-src.lic");
                File.WriteAllText(srcLic, licBody, new UTF8Encoding(false));
                var eplanRes = await HubCommands.LicenseAsync(env, new[] { "eplan", "--file", srcLic, "--apply" });
                Assert(eplanRes.ExitCode == 0, "eplan license --file --apply exit 0");
                var expectedFallback = Path.Combine(env.InstallRoot, "eplan-cli", "eplan.lic");
                Assert(File.Exists(expectedFallback), "uninstalled product must fall back to InstallRoot/<InstallFolder>/<LicFileName>");
            }
            finally { Cleanup(root); }
        }

        private static async Task TestB2UpdateVersionDetectionSemVerAndErrorDetailAsync()
        {
            // 1. SemVer normalization & up-to-date parity unit checks
            Assert(UpdateCommand.IsUpToDate("0.3.2", "0.3.2"), "0.3.2 == 0.3.2 is up-to-date");
            Assert(UpdateCommand.IsUpToDate("0.3.2+abc1234", "0.3.2"), "0.3.2+commit == 0.3.2 is up-to-date");
            Assert(UpdateCommand.IsUpToDate("v0.4.0", "0.3.2"), "0.4.0 > 0.3.2 is up-to-date");
            Assert(!UpdateCommand.IsUpToDate("0.3.1", "0.3.2"), "0.3.1 < 0.3.2 is NOT up-to-date");
            Assert(UpdateCommand.ParseVersionFromCliOutput("{\"ok\":true,\"verb\":\"version\",\"data\":{\"version\":\"0.16.3+deadbeef\"}}") == "0.16.3",
                "ParseVersionFromCliOutput reads data.version and strips +commit");
            Assert(UpdateCommand.ParseVersionFromCliOutput("{\"version\":\"3.26.1\"}") == "3.26.1",
                "ParseVersionFromCliOutput reads root version");

            var handler = new MockHttpHandler(req =>
            {
                var p = req.RequestUri.AbsolutePath;
                if (p == "/twincat-cli/latest.json")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { version = "0.3.2", sha256 = "different-sha" }), Encoding.UTF8, "application/json") };
                if (p == "/revit-cli/latest.json")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { version = "0.9.3", sha256 = "revit-sha" }), Encoding.UTF8, "application/json") };
                if (p == "/ignition-cli/latest.json")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { version = "0.3.2", sha256 = "ign-sha" }), Encoding.UTF8, "application/json") };
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var env = CreateSandbox(out var root, handler);
            try
            {
                // A) twincat with .codyte-installed.json version 0.3.2 and DIFFERENT sha256 -> must be up-to-date!
                var tcDir = Path.Combine(env.InstallRoot, "twincat-cli");
                Directory.CreateDirectory(tcDir);
                File.WriteAllText(Path.Combine(tcDir, "twincat.cmd"), "@echo off\r\n");
                UpdateCommand.WriteInstalledMeta(tcDir, "0.3.2+build9", "stale-sha");

                var tcRes = await HubCommands.UpdateAsync(env, new[] { "twincat" });
                Assert(tcRes.ExitCode == 0, "twincat update dry-run exit 0");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(tcRes.Payload)))
                {
                    var item = doc.RootElement.GetProperty("items")[0];
                    Assert(item.GetProperty("currentVersion").GetString() == "0.3.2", "twincat currentVersion normalized to 0.3.2");
                    Assert(item.GetProperty("latestVersion").GetString() == "0.3.2", "twincat latestVersion=0.3.2");
                    Assert(item.GetProperty("status").GetString() == "up-to-date", "twincat 0.3.2 == 0.3.2 must be up-to-date");
                }

                // B) ignition with VERSION file (no .codyte-installed.json) -> detected as 0.3.2 up-to-date
                var ignDir = Path.Combine(env.InstallRoot, "ignition-cli");
                Directory.CreateDirectory(ignDir);
                File.WriteAllText(Path.Combine(ignDir, "ignition.cmd"), "@echo off\r\n");
                File.WriteAllText(Path.Combine(ignDir, "VERSION"), "0.3.2\n");

                var ignRes = await HubCommands.UpdateAsync(env, new[] { "ignition" });
                Assert(ignRes.ExitCode == 0, "ignition update dry-run exit 0");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(ignRes.Payload)))
                {
                    var item = doc.RootElement.GetProperty("items")[0];
                    Assert(item.GetProperty("currentVersion").GetString() == "0.3.2", "ignition VERSION file detected");
                    Assert(item.GetProperty("status").GetString() == "up-to-date", "ignition 0.3.2 == 0.3.2 up-to-date");
                }

                // C) revit with no VERSION file -> falls back to `version` verb when `--version` returns empty
                var revitDir = Path.Combine(env.InstallRoot, "revit-cli");
                Directory.CreateDirectory(revitDir);
                File.WriteAllText(Path.Combine(revitDir, "revit.exe"), "MOCK");
                env.RunProcess = (file, procArgs, cwd) =>
                {
                    if (procArgs != null && Array.IndexOf(procArgs, "version") >= 0)
                        return new ProcessResult { ExitCode = 0, StdOut = "{\"ok\":true,\"data\":{\"version\":\"0.9.3\"}}" };
                    return new ProcessResult { ExitCode = 1, StdOut = "" };
                };
                var revitRes = await HubCommands.UpdateAsync(env, new[] { "revit" });
                Assert(revitRes.ExitCode == 0, "revit update dry-run exit 0");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(revitRes.Payload)))
                {
                    var item = doc.RootElement.GetProperty("items")[0];
                    Assert(item.GetProperty("currentVersion").GetString() == "0.9.3", "revit version fallback detected 0.9.3");
                    Assert(item.GetProperty("status").GetString() == "up-to-date", "revit 0.9.3 == 0.9.3 up-to-date");
                }

                // D) cli-update.ps1 returning upToDate:true (without status field) -> reports up-to-date + currentVersion
                var tiaDir = Path.Combine(env.InstallRoot, "tia-portal-cli");
                Directory.CreateDirectory(Path.Combine(tiaDir, "scripts"));
                File.WriteAllText(Path.Combine(tiaDir, "scripts", "tia.exe"), "MOCK");
                File.WriteAllText(Path.Combine(tiaDir, "scripts", "cli-update.ps1"), "# mock\n");
                env.RunProcess = (file, procArgs, cwd) =>
                {
                    Assert(Array.IndexOf(procArgs, "-ExecutionPolicy") >= 0 && Array.IndexOf(procArgs, "Bypass") >= 0 && Array.IndexOf(procArgs, "--json") >= 0,
                        "cli-update.ps1 must be invoked with -ExecutionPolicy Bypass and --json");
                    return new ProcessResult
                    {
                        ExitCode = 0,
                        StdOut = "{\"ok\":true,\"mode\":\"check\",\"currentVersion\":\"3.26.1\",\"latestVersion\":\"3.26.1\",\"updateAvailable\":false,\"upToDate\":true}"
                    };
                };
                var tiaRes = await HubCommands.UpdateAsync(env, new[] { "tia" });
                Assert(tiaRes.ExitCode == 0, "tia cli-update.ps1 exit 0");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(tiaRes.Payload)))
                {
                    var item = doc.RootElement.GetProperty("items")[0];
                    Assert(item.GetProperty("currentVersion").GetString() == "3.26.1", "tia currentVersion read from cli-update.ps1");
                    Assert(item.GetProperty("latestVersion").GetString() == "3.26.1", "tia latestVersion read from cli-update.ps1");
                    Assert(item.GetProperty("status").GetString() == "up-to-date", "tia upToDate:true must report status=up-to-date");
                }

                // E) cli-update.ps1 non-zero exitCode=1 -> MUST include bounded error detail (<= 400 chars)
                var cadDir = Path.Combine(env.InstallRoot, "autocad-cli");
                Directory.CreateDirectory(Path.Combine(cadDir, "scripts"));
                File.WriteAllText(Path.Combine(cadDir, "scripts", "cad.exe"), "MOCK");
                File.WriteAllText(Path.Combine(cadDir, "scripts", "cli-update.ps1"), "# mock\n");
                var longErr = "Could not reach update manifest (site): " + new string('X', 500);
                env.RunProcess = (file, procArgs, cwd) => new ProcessResult
                {
                    ExitCode = 1,
                    StdOut = JsonSerializer.Serialize(new { ok = false, currentVersion = "0.16.3", error = longErr, exitCode = 1 }),
                    StdErr = ""
                };
                var cadFail = await HubCommands.UpdateAsync(env, new[] { "cad", "--apply" });
                Assert(cadFail.ExitCode == 1, "cad cli-update.ps1 failure returns exit 1");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(cadFail.Payload)))
                {
                    var item = doc.RootElement.GetProperty("items")[0];
                    Assert(item.GetProperty("status").GetString() == "error", "cad failure status=error");
                    Assert(item.GetProperty("currentVersion").GetString() == "0.16.3", "cad failure preserves currentVersion");
                    var errText = item.GetProperty("error").GetString();
                    Assert(!string.IsNullOrWhiteSpace(errText), "cad failure must include non-empty error detail");
                    Assert(errText.Length <= 400, "cad failure error detail must be bounded <= 400 chars, got " + errText.Length);
                    Assert(errText.Contains("Could not reach update manifest"), "cad failure error preserves root cause");
                }
            }
            finally { Cleanup(root); }
        }

        private static Task TestB3DoctorPathShadowAndLicenseProbeVersionJsonAsync()
        {
            // 1. LicenseProbe --version JSON parsing (cad & solid)
            var now = new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc);
            var expiredJson = "{\"ok\":true,\"verb\":\"version\",\"data\":{\"version\":\"0.16.3\",\"license\":{\"state\":\"expired\",\"expiresAt\":\"2026-12-01\",\"reason\":\"Trial expired\"}}}";
            var parsedExp = LicenseProbe.ParseCliLicenseJson(expiredJson, "cli-version", now);
            Assert(parsedExp != null && parsedExp.State == "expired" && parsedExp.Licensed == false && parsedExp.Source == "cli-version",
                "ParseCliLicenseJson detects expired state from --version JSON");

            var validJson = "{\"ok\":true,\"verb\":\"version\",\"data\":{\"version\":\"0.42.2\",\"license\":{\"state\":\"valid\",\"expiresAt\":\"2027-06-01\"}}}";
            var parsedValid = LicenseProbe.ParseCliLicenseJson(validJson, "cli-version", now);
            Assert(parsedValid != null && parsedValid.State == "valid" && parsedValid.Licensed == true && parsedValid.Source == "cli-version",
                "ParseCliLicenseJson detects valid state from --version JSON");

            var env = CreateSandbox(out var root);
            try
            {
                // 2. End-to-end LicenseProbe.Inspect with cad & solid: diag has no license, --version returns data.license.state
                var cadDir = Path.Combine(env.InstallRoot, "autocad-cli");
                Directory.CreateDirectory(cadDir);
                var cadExe = Path.Combine(cadDir, "cad.exe");
                File.WriteAllText(cadExe, "MOCK");
                File.WriteAllText(Path.Combine(cadDir, "cad.lic"), "dummy-unverified-content", Encoding.UTF8);

                var solidDir = Path.Combine(env.InstallRoot, "solidworks-cli");
                Directory.CreateDirectory(solidDir);
                var solidExe = Path.Combine(solidDir, "solid.exe");
                File.WriteAllText(solidExe, "MOCK");
                File.WriteAllText(Path.Combine(solidDir, "solid.lic"), "dummy-unverified-content", Encoding.UTF8);

                env.RunProcess = (file, procArgs, cwd) =>
                {
                    if (procArgs != null && Array.IndexOf(procArgs, "--version") >= 0)
                    {
                        if (file.EndsWith("cad.exe", StringComparison.OrdinalIgnoreCase))
                            return new ProcessResult { ExitCode = 0, StdOut = expiredJson };
                        if (file.EndsWith("solid.exe", StringComparison.OrdinalIgnoreCase))
                            return new ProcessResult { ExitCode = 0, StdOut = validJson };
                    }
                    return new ProcessResult { ExitCode = 2, StdOut = "{\"ok\":false,\"error\":\"unknown verb\"}" };
                };

                var inspectedCad = LicenseProbe.Inspect(env, Catalog.FindProduct("cad"), cadDir, cadExe, now);
                Assert(inspectedCad.State == "expired" && inspectedCad.Licensed == false && inspectedCad.Source == "cli-version",
                    "LicenseProbe.Inspect falls back to --version and reports cad expired (got " + inspectedCad.State + "/" + inspectedCad.Source + ")");

                var inspectedSolid = LicenseProbe.Inspect(env, Catalog.FindProduct("solid"), solidDir, solidExe, now);
                Assert(inspectedSolid.State == "valid" && inspectedSolid.Licensed == true && inspectedSolid.Source == "cli-version",
                    "LicenseProbe.Inspect falls back to --version and reports solid valid (got " + inspectedSolid.State + "/" + inspectedSolid.Source + ")");

                // 3. Doctor pathShadow warning when legacy .agents\skills\*\scripts appears BEFORE .local\bin
                var legacyScripts = Path.Combine(env.UserProfileDir, ".agents", "skills", "cad", "scripts");
                env.GetEnv = k => k == "PATH" ? legacyScripts + ";" + env.LocalBinDir + @";C:\Windows\System32" : null;
                var shadowRes = HubCommands.Doctor(env, new[] { "--offline" });
                Assert(shadowRes.ExitCode == 0, "doctor --offline with shadow exit 0");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(shadowRes.Payload)))
                {
                    var ps = doc.RootElement.GetProperty("pathShadow");
                    Assert(ps.ValueKind == JsonValueKind.Object && ps.GetProperty("detected").GetBoolean(),
                        "doctor must report pathShadow.detected=true when legacy scripts precedes localBin");
                    Assert(ps.GetProperty("entries")[0].GetString() == legacyScripts, "pathShadow.entries lists shadowing path");
                }

                // 4. No pathShadow when .local\bin appears BEFORE legacy .agents\skills\*\scripts (stabilized object shape)
                env.GetEnv = k => k == "PATH" ? env.LocalBinDir + ";" + legacyScripts + @";C:\Windows\System32" : null;
                var cleanShadowRes = HubCommands.Doctor(env, new[] { "--offline" });
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(cleanShadowRes.Payload)))
                {
                    var ps = doc.RootElement.GetProperty("pathShadow");
                    Assert(ps.ValueKind == JsonValueKind.Object && !ps.GetProperty("detected").GetBoolean() && ps.GetProperty("entries").GetArrayLength() == 0,
                        "doctor must report pathShadow={detected:false,entries:[]} when localBin precedes legacy scripts");
                }
            }
            finally { Cleanup(root); }
            return Task.CompletedTask;
        }

        private static Task TestP1CmdShimExitCodePropagationAndRefreshAsync()
        {
            // 1. Detect broken parenthesized `& exit /b %ERRORLEVEL%` pattern vs clean template
            var brokenShimBody = "@echo off\r\nif exist \"C:\\foo\\bar.exe\" (\"C:\\foo\\bar.exe\" %* & exit /b %ERRORLEVEL%)\r\n";
            Assert(InstallCommand.HasExitCodeMaskingBugContent(brokenShimBody),
                "HasExitCodeMaskingBugContent detects parenthesized & exit /b %ERRORLEVEL%");
            var cleanShimBody = "@echo off\r\n\"C:\\foo\\bar.exe\" %*\r\nexit /b %ERRORLEVEL%\r\n";
            Assert(!InstallCommand.HasExitCodeMaskingBugContent(cleanShimBody),
                "HasExitCodeMaskingBugContent accepts clean non-parenthesized exit /b %ERRORLEVEL%");

            if (!OperatingSystem.IsWindows())
                return Task.CompletedTask;

            var env = CreateSandbox(out var root);
            try
            {
                // 2. Real .cmd shim generated by EnsureShim pointing to a test script returning exit codes 0, 1, 2, 3
                var cadSpec = Catalog.FindProduct("cad");
                var cadDest = Path.Combine(env.InstallRoot, cadSpec.InstallFolder);
                Directory.CreateDirectory(cadDest);
                var targetCmd = Path.Combine(cadDest, "cad.cmd");
                File.WriteAllText(targetCmd, "@echo off\r\nexit /b %1\r\n", Encoding.ASCII);

                var shimPath = InstallCommand.EnsureShim(env, cadSpec, cadDest);
                Assert(!string.IsNullOrEmpty(shimPath) && File.Exists(shimPath), "EnsureShim created cad.cmd");
                Assert(!InstallCommand.HasExitCodeMaskingBug(shimPath), "Generated shim has no exit-code masking bug");

                foreach (var expectedCode in new[] { 0, 1, 2, 3 })
                {
                    var res = HubEnvironment.DefaultRunProcess("cmd.exe", new[] { "/c", shimPath, expectedCode.ToString(System.Globalization.CultureInfo.InvariantCulture) }, cadDest);
                    Assert(res.ExitCode == expectedCode,
                        "Generated .cmd shim must propagate exact exit code " + expectedCode + ", got " + res.ExitCode);
                }

                // 3. Stale shim with broken `& exit /b %ERRORLEVEL%` -> doctor --fix plans, --fix --apply refreshes
                var staleBody = "@echo off\r\nif exist \"" + targetCmd + "\" (call \"" + targetCmd + "\" %* & exit /b %ERRORLEVEL%)\r\n";
                File.WriteAllText(shimPath, staleBody, Encoding.ASCII);
                Assert(InstallCommand.HasExitCodeMaskingBug(shimPath), "Stale shim flagged by HasExitCodeMaskingBug");

                // Confirm broken pattern actually masks non-zero exit code in cmd.exe
                var brokenRun = HubEnvironment.DefaultRunProcess("cmd.exe", new[] { "/c", shimPath, "2" }, cadDest);
                Assert(brokenRun.ExitCode == 0, "Sanity check: broken parenthesized shim masks exit code 2 as 0 in cmd.exe");

                env.GetEnv = k => k == "PATH" ? env.LocalBinDir + @";C:\Windows\System32" : null;
                var dryRes = HubCommands.Doctor(env, new[] { "cad", "--fix", "--offline" });
                Assert(dryRes.ExitCode == 0, "doctor --fix dry-run exit 0");
                var dryJson = HubCommands.Serialize(dryRes.Payload);
                Assert(dryJson.Contains("stale-shim-exit-code") && dryJson.Contains("\"status\":\"planned\""),
                    "doctor --fix dry-run plans stale-shim-exit-code refresh: " + dryJson);
                Assert(File.ReadAllText(shimPath, Encoding.ASCII) == staleBody, "dry-run must not modify stale shim");

                var applyRes = HubCommands.Doctor(env, new[] { "cad", "--fix", "--apply", "--offline" });
                Assert(applyRes.ExitCode == 0, "doctor --fix --apply exit 0");
                var applyJson = HubCommands.Serialize(applyRes.Payload);
                Assert(applyJson.Contains("stale-shim-exit-code") && applyJson.Contains("\"status\":\"fixed\""),
                    "doctor --fix --apply records regenerated shim in fixed: " + applyJson);
                Assert(!InstallCommand.HasExitCodeMaskingBug(shimPath), "Regenerated shim is clean");

                foreach (var expectedCode in new[] { 0, 1, 2, 3 })
                {
                    var res = HubEnvironment.DefaultRunProcess("cmd.exe", new[] { "/c", shimPath, expectedCode.ToString(System.Globalization.CultureInfo.InvariantCulture) }, cadDest);
                    Assert(res.ExitCode == expectedCode,
                        "Regenerated .cmd shim must propagate exact exit code " + expectedCode + ", got " + res.ExitCode);
                }
            }
            finally { Cleanup(root); }
            return Task.CompletedTask;
        }

        private static Task TestP1DoctorPathShadowReorderAsync()
        {
            var binDir = @"C:\Users\<demo>\.local\bin";
            var leg1 = @"C:\Users\<demo>\.agents\skills\tia\scripts";
            var leg2 = @"C:\Users\<demo>\.agents\skills\cad\scripts";
            var leg3 = @"C:\Users\<demo>\.agents\skills\solid\scripts";
            var leg4 = @"C:\Users\<demo>\.agents\skills\revit\scripts";

            // 1. Pure unit tests on ReorderPathLocalBinBeforeLegacy
            var shadowedUserPath = @"C:\Tools;" + leg1 + ";" + leg2 + ";" + leg3 + ";" + leg4 + ";" + binDir;
            var changed = InstallCommand.ReorderPathLocalBinBeforeLegacy(shadowedUserPath, binDir, out var reorderedPath);
            Assert(changed, "ReorderPathLocalBinBeforeLegacy returns true when legacy entries precede .local\\bin");
            var parts = reorderedPath.Split(';');
            var newBinIdx = Array.FindIndex(parts, p => string.Equals(p, binDir, StringComparison.OrdinalIgnoreCase));
            var newFirstLegIdx = Array.FindIndex(parts, p => InstallCommand.LegacyScriptsPathRx.IsMatch(p));
            Assert(newBinIdx >= 0 && newFirstLegIdx > newBinIdx,
                "Reordered PATH places .local\\bin before all legacy .agents\\skills\\*\\scripts entries: " + reorderedPath);
            Assert(InstallCommand.FindPathShadowEntries(reorderedPath, binDir).Length == 0,
                "Reordered PATH has 0 shadow entries");

            // Already-clean PATH -> no change
            var alreadyCleanChanged = InstallCommand.ReorderPathLocalBinBeforeLegacy(reorderedPath, binDir, out var unchangedPath);
            Assert(!alreadyCleanChanged && unchangedPath == reorderedPath,
                "ReorderPathLocalBinBeforeLegacy is idempotent on already-clean PATH");

            // No legacy entries -> no change
            var noLegacyChanged = InstallCommand.ReorderPathLocalBinBeforeLegacy(@"C:\Tools;" + binDir, binDir, out _);
            Assert(!noLegacyChanged, "ReorderPathLocalBinBeforeLegacy returns false when no legacy entries exist");

            // 2. End-to-end doctor --fix (dry-run vs --apply vs write error)
            var env = CreateSandbox(out var root);
            try
            {
                var s1 = Path.Combine(env.UserProfileDir, ".agents", "skills", "tia", "scripts");
                var s2 = Path.Combine(env.UserProfileDir, ".agents", "skills", "cad", "scripts");
                var initialUserPath = @"C:\Tools;" + s1 + ";" + s2 + ";" + env.LocalBinDir;
                var mockUserPath = initialUserPath;
                var mockProcessPath = initialUserPath + @";C:\Windows\System32";
                var broadcastCount = 0;

                env.GetEnv = k => k == "PATH" ? mockProcessPath : null;
                env.GetUserPath = () => mockUserPath;
                env.SetUserPath = v => mockUserPath = v;
                env.BroadcastPathChange = () => broadcastCount++;

                // A) Dry-run: plans reorder-user-path, does NOT mutate User PATH
                var dryRes = HubCommands.Doctor(env, new[] { "--fix", "--offline" });
                Assert(dryRes.ExitCode == 0, "doctor --fix dry-run exit 0");
                Assert(mockUserPath == initialUserPath && broadcastCount == 0, "dry-run must not modify User PATH or broadcast");
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(dryRes.Payload)))
                {
                    var r = doc.RootElement;
                    Assert(r.GetProperty("dryRun").GetBoolean(), "dryRun=true");
                    Assert(!r.GetProperty("pathFixed").GetBoolean(), "dryRun pathFixed=false");
                    Assert(r.GetProperty("pathShadow").GetProperty("detected").GetBoolean(), "dryRun pathShadow.detected=true");
                    Assert(r.GetProperty("pathShadow").GetProperty("persistedShadow").GetBoolean(), "dryRun persistedShadow=true");
                    Assert(HubCommands.Serialize(dryRes.Payload).Contains("reorder-user-path"), "dryRun plans reorder-user-path");
                }

                // B) Apply: reorders User PATH, broadcasts WM_SETTINGCHANGE, sets pathFixed=true & restartTerminalRequired=true
                var applyRes = HubCommands.Doctor(env, new[] { "--fix", "--apply", "--offline" });
                Assert(applyRes.ExitCode == 0, "doctor --fix --apply exit 0");
                Assert(broadcastCount == 1, "doctor --fix --apply broadcasts WM_SETTINGCHANGE once");
                Assert(InstallCommand.FindPathShadowEntries(mockUserPath, env.LocalBinDir).Length == 0,
                    "Persisted User PATH has 0 shadow entries after --fix --apply: " + mockUserPath);
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(applyRes.Payload)))
                {
                    var r = doc.RootElement;
                    Assert(!r.GetProperty("dryRun").GetBoolean(), "dryRun=false");
                    Assert(r.GetProperty("pathFixed").GetBoolean(), "pathFixed=true");
                    Assert(r.GetProperty("restartTerminalRequired").GetBoolean(), "restartTerminalRequired=true");
                    var ps = r.GetProperty("pathShadow");
                    Assert(!ps.GetProperty("detected").GetBoolean(), "pathShadow.detected=false after User PATH reorder");
                    Assert(!ps.GetProperty("persistedShadow").GetBoolean(), "pathShadow.persistedShadow=false after reorder");
                    Assert(ps.GetProperty("processShadow").GetBoolean(), "pathShadow.processShadow=true until terminal restart");
                    var fixedJson = HubCommands.Serialize(applyRes.Payload);
                    Assert(fixedJson.Contains("reorder-user-path") && fixedJson.Contains("\"status\":\"fixed\""),
                        "fixed list records reorder-user-path");
                }

                // C) Write failure emits clear error in issues (never silently empty)
                mockUserPath = initialUserPath;
                env.SetUserPath = _ => throw new UnauthorizedAccessException("Registry write denied");
                var failRes = HubCommands.Doctor(env, new[] { "--fix", "--apply", "--offline" });
                using (var doc = JsonDocument.Parse(HubCommands.Serialize(failRes.Payload)))
                {
                    var r = doc.RootElement;
                    Assert(!r.GetProperty("pathFixed").GetBoolean(), "failed write sets pathFixed=false");
                    var json = HubCommands.Serialize(failRes.Payload);
                    Assert(json.Contains("Registry write denied"), "failed write reports error detail in issues: " + json);
                }
            }
            finally { Cleanup(root); }
            return Task.CompletedTask;
        }

        private static Task TestP2DoctorParallelProbesAndUnverifiedNextAsync()
        {
            var env = CreateSandbox(out var root);
            try
            {
                // Install 4 commercial CLIs with unverified local .lic files and a 150ms simulated probe delay each
                var ids = new[] { "revit", "eplan", "cad", "solid" };
                foreach (var id in ids)
                {
                    var spec = Catalog.FindProduct(id);
                    var dir = Path.Combine(env.InstallRoot, spec.InstallFolder);
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, spec.Command + ".exe"), "MOCK");
                    File.WriteAllText(Path.Combine(dir, spec.LicFileName), "opaque-unverified-license", Encoding.UTF8);
                }

                env.GetEnv = k => k == "PATH" ? env.LocalBinDir + @";C:\Windows\System32" : null;
                env.RunProcess = (file, procArgs, cwd) =>
                {
                    Thread.Sleep(150);
                    return new ProcessResult { ExitCode = 1, StdOut = "" };
                };

                var sw = Stopwatch.StartNew();
                var res = HubCommands.Doctor(env, new[] { "--offline" });
                sw.Stop();
                Assert(res.ExitCode == 0, "parallel doctor --offline exit 0");

                var json = HubCommands.Serialize(res.Payload);
                Assert(Encoding.UTF8.GetByteCount(json) <= CliOutputGuard.AntigravityMaxBytes,
                    "doctor payload with unverified next hints <= 9.5 KB");

                using (var doc = JsonDocument.Parse(json))
                {
                    var clis = doc.RootElement.GetProperty("clis");
                    Assert(clis.GetArrayLength() == Catalog.Products.Length, "clis array matches Catalog.Products length");
                    for (var i = 0; i < Catalog.Products.Length; i++)
                    {
                        Assert(clis[i].GetProperty("id").GetString() == Catalog.Products[i].Id,
                            "parallel doctor preserves deterministic catalog order at index " + i);
                    }

                    var nextList = new List<string>();
                    foreach (var item in doc.RootElement.GetProperty("next").EnumerateArray())
                        nextList.Add(item.GetString() ?? string.Empty);
                    Assert(nextList.Exists(s => s.Contains("revit env")),
                        "unverified revit license emits actionable 'revit env' next hint: " + string.Join(" | ", nextList));
                    Assert(nextList.Exists(s => s.Contains("eplan diag") || s.Contains("eplan archive-inspect")),
                        "unverified eplan license emits actionable eplan next hint: " + string.Join(" | ", nextList));
                }
            }
            finally { Cleanup(root); }
            return Task.CompletedTask;
        }
    }
}
