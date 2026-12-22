# __navi__ · `codyte-cli/src/Start.Cli/` — 7 files → code symbols / text NAV ranges
<!-- navindex · 2026-12-22 · DO NOT EDIT BY HAND; regen via navindex skill · https://github.com/Codyte/navindex -->
↑ repo tree: [`../../../__navi__.md`](../../../__navi__.md)

- **Catalog.cs** (251 ln)
  <sub>L8:class ProductSpec  L10:.Id  L11:.Name  L12:.Command  L13:.Slug  L14:.InstallFolder  L15:.LicFileName  L16:.Commercial  L17:.LatestPath  L18:.PackagePath  L19:.EnvHomeVar  L20:.BootVerb  L21:.ProjectExtensions  L22:.SkillAliases  L23:.SuiteProgramHints  L24:.SuiteRegistryHints  L25:.SuiteDisplayName  L28:class SkillPackSpec  L30:.Id  L31:.Repo  L32:.ZipUrl  L33:.Summary  L34:.MeasuredImpact  L37:class Catalog …+4</sub>
- **HubCommands.cs** (133 ln)
  <sub>L11:class CommandOutput  L13:.ExitCode  L14:.Payload  L15:.RawOutput  L18:class HubCommands  L26:class HostSyncResult  L36:.Serialize  L38:.Detect  L39:.FindInstalledCommand  L41:.InstallAsync  L42:.EnsureShim  L43:.ExtractZipSafe  L45:.TrialAsync  L46:.LicenseAsync  L48:.SkillsAsync  L49:.IsUnderTempDir  L50:.ShouldBlockTempSync  L51:.GetAgentRuleMarker  L52:.GetAgentRuleContent  L53:.SyncProductToAgentHosts  L55:.Doctor  L56:.FeedbackAsync  L57:.RedactFeedbackText  L59:.UpdateAsync …+15</sub>
- **HubEnvironment.cs** (303 ln)
  <sub>L12:class ProcessResult  L14:.ExitCode  L15:.StdOut  L16:.StdErr  L19:class AgentHostTarget  L21:.Host  L22:.BaseDir  L23:.SkillsDir  L24:.RulesDir  L25:.RuleExt  L26:.Format  L29:class HubEnvironment  L31:.SiteBaseUrl  L32:.InstallRoot  L33:.HubInstallDir  L34:.LocalBinDir  L35:.UserProfileDir  L36:.ScratchDir  L37:.LocalSkillsSourceDir  L38:.GetEnv  L39:.Http  L40:.OpenBrowser  L41:.RunProcess  L42:.PathExists …+11</sub>
- **HubTelemetry.cs** (345 ln)
  <sub>L12:class HubTelemetryEntry  L15:.Ts  L18:.Cli  L21:.Verb  L24:.Transport  L27:.ConnectMs  L30:.QueueMs  L33:.ExecMs  L36:.Ok  L39:.ErrorCode  L42:class HubTelemetryGroupSummary  L44:.Cli  L45:.Verb  L46:.Transport  L47:.Count  L48:.OkPct  L49:.P50Ms  L50:.P95Ms  L51:.AvgConnectMs  L52:.AvgQueueMs  L53:.AvgExecMs  L56:class HubTelemetry  L70:.ResolveTelemetryDir  L78:.ResolveActiveLogPath …+11</sub>
- **LicenseProbe.cs** (525 ln)
  <sub>L40:class LicenseProbeResult  L42:.State  L43:.Licensed  L44:.LicensePath  L45:.ExpiresAt  L46:.Source  L47:.Reason  L49:.ToDoctorStatus  L54:case "not-required"  L55:case "valid"  L57:case "expired"  L59:case "missing"  L67:class LicenseProbe  L71:.Inspect  L150:.TryGetFallbackLicenseVerb  L167:.ResolveEffectiveLicensePath  L179:.ProbeCliVerb  L204:.ParseCliLicenseJson  L254:.NormalizeLicenseVerdict  L327:.InspectLocalLicenseFile  L474:.ParseKeyValueFields  L489:.IsExpiredDate  L501:.TryParseLicenseDate  L516:.TryGetObject</sub>
- **Program.cs** (75 ln)
  <sub>L9:class Program  L11:.Main  L30:.RunAsync  L40:case "detect"  L41:case "install"  L42:case "trial"  L43:case "license"  L44:case "update"  L45:case "bench"  L46:case "doctor"  L47:case "skills"  L48:case "proj"  L49:case "audit"  L50:case "fat"  L51:case "profile"  L52:case "trace"  L53:case "feedback"  L54:case "version"  L57:case "help"</sub>
- **ProjectProfile.cs** (430 ln)
  <sub>L11:class ProjectProfileModel  L16:.Schema  L19:.ProjectName  L22:.WorkerMajor  L25:.PortalPid  L28:.DocRoots  L31:.ApprovedSources  L34:.AliasesFile  L37:.ReadOnly  L40:.AllowedClis  L43:.ProjectFile  L46:.DefaultTargets  L49:class ProfileIssue  L51:.Severity  L52:.Field  L53:.Value  L54:.Message  L57:class ProfileLoadResult  L59:.Found  L60:.Path  L61:.Profile  L62:.ParseError  L65:class ProjectProfile  L103:.FindProfilePath …+8</sub>
