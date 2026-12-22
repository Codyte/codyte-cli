# __navi__ · `codyte-cli/src/Start.Cli/Mcp/` — 8 files → code symbols / text NAV ranges
<!-- navindex · 2026-12-22 · DO NOT EDIT BY HAND; regen via navindex skill · https://github.com/Codyte/navindex -->
↑ repo tree: [`../../../../__navi__.md`](../../../../__navi__.md)

- **McpBatchRouter.cs** (386 ln)
  <sub>L13:class McpBatchRouter  L129:.AssembleBudgetedBatch  L182:.SerializeBatchPayload  L220:.BuildTruncatedView  L252:.TruncateHeadTail  L304:.Waterfill  L323:.CombineStdOutErr  L330:.SpillToScratch  L346:.CountJsonStringBytes  L353:.SliceUtf8Prefix  L369:.SliceUtf8Suffix</sub>
- **McpCatalog.cs** (295 ln)
  <sub>L8:class BatchCallSpec  L10:.Index  L11:.CliRaw  L12:.CanonicalCli  L13:.Product  L14:.Args  L15:.Cwd  L18:class RawCallResult  L20:.Index  L21:.Cli  L22:.Ok  L23:.ExitCode  L24:.Transport  L25:.DurationMs  L26:.DaemonPid  L27:.RequestId  L28:.OpStatus  L29:.TimedOut  L30:.ConnectMs  L31:.QueueMs  L32:.ExecMs  L33:.WorkerMajor  L34:.PortalPid  L35:.RuntimeCompatible …+44</sub>
- **McpDaemonPool.cs** (617 ln)
  <sub>L32:class McpDaemonPool  L39:.ExtractDiagnostics  L58:.RecordHubDispatched  L86:.RemoveHubRequestIfUndispatched  L95:.RecordHubCompleted  L120:.TryGetHubRequest  L151:.PruneExpiredHubRequestsLocked  L166:.ElapsedStampMs  L205:case "status"  L207:case "stop"  L209:case "start"  L222:.static  L397:.static  L531:.StartDaemonAndPingAsync</sub>
- **McpLauncher.cs** (203 ln)
  <sub>L9:class McpLauncher  L11:.ResolveExecutablePath  L38:.QuoteCliArg  L45:.IsProcessAlive  L59:.ResolveCandidateDirs  L78:.ResolveDirectExeLaunch  L107:.ResolvePs1ShimLaunch  L137:.ResolveCliLaunch</sub>
- **McpResources.cs** (493 ln)
  <sub>L42:class ResourceFingerprint  L44:.Version  L45:.MtimeUtcTicks  L46:.Size  L47:.Sha256  L49:.Matches  L59:class CachedResourceEntry  L61:.Uri  L62:.MimeType  L63:.Text  L64:.Fingerprint  L67:class McpResources  L75:.BuildResourcesList  L113:.BuildResourceTemplatesList  L137:.HandleReadAsync  L207:.TryParseUri  L241:.SerializeResourceResult  L319:.ComputeCliFingerprint  L345:.ComputeCatalogFingerprint  L366:.ComputeFileFingerprint  L395:.ReadInstalledVersion  L417:.BuildCatalogJson  L447:.GetCacheRootKey  L455:.GetOrLoadStoreLocked …+1</sub>
- **McpServer.cs** (209 ln)
  <sub>L11:class McpServer  L15:class CliLaunchSpec  L23:.RunStdioAsync  L51:.HandleLineAsync  L86:case "initialize"  L92:case "ping"  L121:.HandleInitialize  L148:.HandleToolsCallAsync  L163:case "cli_detect"  L171:case "cli_run"  L177:case "cli_batch"  L183:case "cli_daemon"  L194:.ResolveWorkerMajor  L197:.ResolveDirectExeLaunch  L200:.ResolvePs1ShimLaunch  L203:.ResolveCliLaunch  L206:.Waterfill</sub>
- **McpTargetAutoInject.cs** (217 ln)
  <sub>L8:class AutoInjectResult  L10:.Args  L11:.Injected  L12:.Flag  L13:.TargetPath  L14:.Source  L15:.AppliedProfile  L18:class McpTargetAutoInject  L46:.Resolve  L145:.HasExplicitTarget  L175:.NoInject  L185:.BuildEnrichedSummary</sub>
- **McpTransport.cs** (581 ln)
  <sub>L34:class McpTransport  L77:.ExecuteSingleCliAsync  L323:.BuildRunPayload  L355:.BuildEffectiveTarget  L367:.BuildDaemonRawResult  L404:.BuildDispatchedFailureResult  L436:.ResolveWorkerMajor  L472:.ResolveExecutablePath  L473:.QuoteCliArg  L474:.IsProcessAlive  L475:.ResolveDirectExeLaunch  L476:.ResolvePs1ShimLaunch  L477:.ResolveCliLaunch  L479:.RunProcessAsync  L568:.SafeReadCompletedAsync</sub>
