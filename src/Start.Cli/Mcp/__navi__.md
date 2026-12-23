# __navi__ · `src/Start.Cli/Mcp/` — 8 files → code symbols / text NAV ranges
<!-- navindex · 2026-12-22 · DO NOT EDIT BY HAND; regen via navindex skill · https://github.com/Codyte/navindex -->
↑ repo tree: [`../../../__navi__.md`](../../../__navi__.md)

- **McpBatchRouter.cs** (398 ln)
  <sub>L13:class McpBatchRouter  L129:.AssembleBudgetedBatch  L182:.SerializeBatchPayload  L220:.BuildTruncatedView  L262:.TruncateHeadTail  L316:.Waterfill  L335:.CombineStdOutErr  L342:.SpillToScratch  L358:.CountJsonStringBytes  L365:.SliceUtf8Prefix  L381:.SliceUtf8Suffix</sub>
- **McpCatalog.cs** (352 ln)
  <sub>L10:class BatchCallSpec  L12:.Index  L13:.CliRaw  L14:.CanonicalCli  L15:.Product  L16:.Args  L17:.Cwd  L20:class RawCallResult  L22:.Index  L23:.Cli  L24:.Ok  L25:.ExitCode  L26:.Transport  L27:.DurationMs  L28:.DaemonPid  L29:.RequestId  L30:.OpStatus  L31:.TimedOut  L32:.ConnectMs  L33:.QueueMs  L34:.ExecMs  L35:.WorkerMajor  L36:.PortalPid  L37:.RuntimeCompatible …+47</sub>
- **McpDaemonPool.cs** (617 ln)
  <sub>L32:class McpDaemonPool  L39:.ExtractDiagnostics  L58:.RecordHubDispatched  L86:.RemoveHubRequestIfUndispatched  L95:.RecordHubCompleted  L120:.TryGetHubRequest  L151:.PruneExpiredHubRequestsLocked  L166:.ElapsedStampMs  L205:case "status"  L207:case "stop"  L209:case "start"  L222:.static  L397:.static  L531:.StartDaemonAndPingAsync</sub>
- **McpLauncher.cs** (230 ln)
  <sub>L9:class McpLauncher  L11:.ResolveExecutablePath  L38:.QuoteCliArg  L45:.IsProcessAlive  L59:.ResolveCandidateDirs  L78:.ResolveDirectExeLaunch  L107:.ResolvePs1ShimLaunch  L137:.ResolveShimOnlyLaunch  L164:.ResolveCliLaunch</sub>
- **McpResources.cs** (493 ln)
  <sub>L42:class ResourceFingerprint  L44:.Version  L45:.MtimeUtcTicks  L46:.Size  L47:.Sha256  L49:.Matches  L59:class CachedResourceEntry  L61:.Uri  L62:.MimeType  L63:.Text  L64:.Fingerprint  L67:class McpResources  L75:.BuildResourcesList  L113:.BuildResourceTemplatesList  L137:.HandleReadAsync  L207:.TryParseUri  L241:.SerializeResourceResult  L319:.ComputeCliFingerprint  L345:.ComputeCatalogFingerprint  L366:.ComputeFileFingerprint  L395:.ReadInstalledVersion  L417:.BuildCatalogJson  L447:.GetCacheRootKey  L455:.GetOrLoadStoreLocked …+1</sub>
- **McpServer.cs** (223 ln)
  <sub>L11:class McpServer  L14:.ClientHostKind  L16:class CliLaunchSpec  L24:.RunStdioAsync  L52:.HandleLineAsync  L87:case "initialize"  L93:case "ping"  L122:.HandleInitialize  L162:.HandleToolsCallAsync  L177:case "cli_detect"  L185:case "cli_run"  L191:case "cli_batch"  L197:case "cli_daemon"  L208:.ResolveWorkerMajor  L211:.ResolveDirectExeLaunch  L214:.ResolvePs1ShimLaunch  L217:.ResolveCliLaunch  L220:.Waterfill</sub>
- **McpTargetAutoInject.cs** (220 ln)
  <sub>L8:class AutoInjectResult  L10:.Args  L11:.Injected  L12:.Flag  L13:.TargetPath  L14:.Source  L15:.AppliedProfile  L18:class McpTargetAutoInject  L49:.Resolve  L148:.HasExplicitTarget  L178:.NoInject  L188:.BuildEnrichedSummary</sub>
- **McpTransport.cs** (654 ln) — 30K
  <sub>L34:class McpTransport  L47:.IsShimOnlyVerb  L98:.ExecuteSingleCliAsync  L352:.ExecuteProcessFallbackAsync  L396:.BuildRunPayload  L428:.BuildEffectiveTarget  L440:.BuildDaemonRawResult  L477:.BuildDispatchedFailureResult  L509:.ResolveWorkerMajor  L545:.ResolveExecutablePath  L546:.QuoteCliArg  L547:.IsProcessAlive  L548:.ResolveDirectExeLaunch  L549:.ResolvePs1ShimLaunch  L550:.ResolveCliLaunch  L552:.RunProcessAsync  L641:.SafeReadCompletedAsync</sub>
