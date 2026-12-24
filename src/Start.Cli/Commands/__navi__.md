# __navi__ · `src/Start.Cli/Commands/` — 18 files → code symbols / text NAV ranges
<!-- navindex · 2026-12-24 · DO NOT EDIT BY HAND; regen via navindex skill · https://github.com/Codyte/navindex -->
↑ repo tree: [`../../../__navi__.md`](../../../__navi__.md)

- **AuditCommand.cs** (241 ln)
  <sub>L11:class AuditCommand  L21:.Audit  L203:.BuildLegacyOrchestrationResponse</sub>
- **AuditEngine.cs** (1186 ln) — 48K
  <sub>L12:class AuditSignal  L14:.Tag  L15:.NormalizedTag  L16:.StrippedTag  L17:.CanonicalTag  L18:.CanonicalLeafTag  L19:.Address  L20:.NormalizedAddress  L21:.Direction  L22:.NormalizedDirection  L23:.DataType  L24:.NormalizedDataType  L25:.Description  L26:.DeviceId  L27:.Panel  L28:.Sheet  L29:.Terminal  L30:.ScadaPath  L32:.FormatSummary  L42:class LoadedManifest  L44:.FilePath  L45:.FileName  L46:.Discipline  L47:.Project …+84</sub>
- **AuditHtmlReport.cs** (245 ln)
  <sub>L14:class AuditHtmlReport  L16:.Render  L231:.AppendKpi  L240:.Esc</sub>
- **AuditXlsxReport.cs** (822 ln) — 40K
  <sub>L21:class AuditXlsxReport  L51:class CellSpec  L64:class RowSpec  L70:.WriteFile  L78:.BuildBytes  L109:.BuildSummarySheet  L193:.AddKvRow  L207:.BuildFindingsSheet  L258:.BuildMatrixSheet  L379:.BuildLoopTestSheet  L419:.BuildWorksheetXml  L526:.BuildContentTypesXml  L544:.BuildRootRelsXml  L554:.BuildWorkbookXml  L572:.BuildWorkbookRelsXml  L590:.BuildStylesXml  L646:.MakeFont  L656:.MakeSolidFill  L665:.MakeBorderSide  L672:.MakeXf  L694:.AddXmlEntry  L712:.ColumnLetter  L725:.SanitizeXmlText  L747:.DeduplicateSignals …+16</sub>
- **BenchCommand.cs** (643 ln)
  <sub>L43:class BenchCommand  L48:.BenchAsync  L403:.BuildTelemetrySummary  L450:.NormalizeBenchTransport  L455:case "direct-exe"  L456:case "direct"  L457:case "exe"  L459:case "shim-ps1"  L460:case "ps1"  L462:case "shim"  L464:case "daemon"  L471:.ResolveTransportKind  L482:class BenchParityDigest  L503:.InspectBenchOutputParity  L541:.ExtractBenchTargetIdentity  L572:.WriteCanonicalJsonForParity  L610:.static  L622:.SplitCommandArgs</sub>
- **ConvertCommand.cs** (710 ln) — 31K
  <sub>L21:class ConvertCommand  L41:class PreparedSignal  L51:class GeneratedArtifact  L61:.Convert  L147:.PrepareSignals  L194:.GenerateTargetArtifact  L209:case "twincat"  L214:case "ignition"  L219:case "codesys"  L224:case "tia"  L229:case "elipse"  L252:.GenerateTwinCatGvl  L293:.ResolveTwinCatAtClause  L309:.GenerateIgnitionTagsJson  L363:.GenerateCodesysPlcOpenXml  L413:.BuildTc6TypeElement  L432:.GenerateTiaCsv  L453:.GenerateElipseCsv  L473:.MapTypeForTarget  L477:case "ignition"  L490:case "tia"  L503:case "elipse"  L521:.SanitizeIdentifier  L534:.InferDirectionFromAddress …+13</sub>
- **DetectCommand.cs** (174 ln)
  <sub>L21:class DetectCommand  L26:.Detect  L96:.DetectSuiteInstalled  L154:.FindInstalledCommand</sub>
- **DoctorCommand.cs** (845 ln) — 36K
  <sub>L35:class DoctorCommand  L42:.Doctor  L45:.DoctorWithVersion  L477:.BuildUnverifiedLicenseNextHint  L492:.FetchLatestHubVersionAsync  L548:.IsNewerVersion  L576:.TryParseSemVer  L621:.FeedbackAsync  L752:.RedactFeedbackText  L822:.ReplaceCaseInsensitiveCount</sub>
- **HelpCommand.cs** (107 ln)
  <sub>L21:class HelpCommand  L26:.Version  L43:.Help</sub>
- **InstallCommand.cs** (649 ln)
  <sub>L44:class InstallCommand  L49:.InstallAsync  L209:.EnsureShim  L269:.HasExitCodeMaskingBug  L285:.HasExitCodeMaskingBugContent  L301:.HasRunnableTarget  L323:.IsShimBroken  L359:.SendMessageTimeout  L368:.BroadcastEnvironmentChange  L379:.FindPathShadowEntries  L400:.ReorderPathLocalBinBeforeLegacy  L437:.EnsureLocalBinPrioritizedOnUserPath  L475:.EnsureUserPathPrioritizesLocalBin  L523:.EnsureLocalBinOnUserPath  L538:.EnsureUserPath  L583:.PathListContains  L596:.IsExternalManagedShim  L619:.ExtractZipSafe</sub>
- **MenuCommand.cs** (605 ln)
  <sub>L11:class MenuOption  L13:.Id  L14:.Label  L15:.Detail  L18:class MenuCommand  L25:.BuildRootMenu  L40:.BuildInstallMenu  L61:.BuildUninstallMenu  L80:.BuildSkillsMenu  L91:.IsProductInstalled  L98:.MenuAsync  L128:.RunInteractiveLoopAsync  L141:case "detect"  L148:case "install"  L152:case "update"  L160:case "uninstall"  L164:case "skills"  L168:case "doctor"  L175:case "doctor-fix"  L186:.RunInstallSubmenuAsync  L205:.RunUninstallSubmenu  L244:.RunSkillsSubmenuAsync  L278:class UninstallResult  L287:.UninstallProduct …+9</sub>
- **ProfileCommand.cs** (295 ln)
  <sub>L21:class ProfileCommand  L26:.Proj  L77:.Audit  L79:.Fat  L101:.Profile</sub>
- **RecipeCommand.cs** (232 ln)
  <sub>L11:class RecipeCommand  L16:class RecipeSpec  L181:.Recipe</sub>
- **SkillsCommand.cs** (602 ln)
  <sub>L36:class SkillsCommand  L41:.SkillsAsync  L226:.IsUnderTempDir  L245:.ShouldBlockTempSync  L254:.GetAgentRuleMarker  L260:.GetAgentRuleContent  L304:.SyncProductToAgentHosts  L497:.IsDanglingReparsePoint  L529:.TryCreateDirectoryJunction  L560:.CopyDirectoryNonDestructive  L577:.ExtractGitHubArchiveTo</sub>
- **TraceCommand.cs** (447 ln)
  <sub>L21:class TraceCommand  L23:.Trace</sub>
- **TraceRunner.cs** (651 ln)
  <sub>L38:class TraceRunner  L40:class DisciplineTraceResult  L56:class TraceCapabilitySet  L63:.ExecuteProjTrace  L179:.ExecuteSimpleTraceDiscipline  L281:.DetectTraceCapabilities  L395:.CollectTraceRoots  L424:.FindFirstMatchingFile  L437:.FindFirstExtensionFile  L455:.FindWinccXmlDir  L476:.ParseTraceMatches  L624:.FormatMatchItem  L644:.TruncateInline</sub>
- **TrialCommand.cs** (445 ln)
  <sub>L35:class TrialCommand  L42:.TrialAsync  L211:.LicenseAsync  L357:.ResolveLicenseDestination  L366:.WriteLicenseFile  L376:.GenerateNonce  L386:.AllocateLoopbackPort  L395:.FixedTimeEquals  L403:.ResolveAllowedOrigin  L435:.WriteHttpJson</sub>
- **UpdateCommand.cs** (713 ln) — 30K
  <sub>L37:class UpdateCommand  L42:.UpdateAsync  L370:.CleanupStaleExeBackups  L382:.TryMoveLockedExeAside  L534:.NormalizeVersion  L550:.IsUpToDate  L566:.DetectInstalledVersion  L599:.static  L611:.ParseVersionFromCliOutput  L642:.BuildBoundedErrorDetail  L673:.WriteInstalledMeta  L684:.static</sub>
