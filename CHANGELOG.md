# Changelog

## 0.8.5 - 2026-12-24
- **Hub reliability fixes:** Preserved `.cmd` exit codes, repaired User PATH shadowing, parallelized `codyte doctor` probes and added unverified-license hints.

## 0.8.4 - 2026-12-24
- **Trial & license install-path fixes (`codyte trial` / `codyte license`):** Added Chromium Private Network Access CORS headers (`Access-Control-Allow-Private-Network: true`) and stderr prompt output for browser callbacks, and resolved `.lic` destination via `ResolveLicenseDestination` so alternate install directories receive the license file.
- **`codyte update` JSON, SemVer & diagnostics parity:** Invoked per-CLI updater scripts with `-ExecutionPolicy Bypass ... --json`, normalized SemVer comparisons (`IsUpToDate`, `DetectInstalledVersion` via `--version`), and returned bounded `detail` output (`BuildBoundedErrorDetail`) on failed updates.
- **Safe `codyte doctor --fix` dry-run & `--version` license probe:** Made `codyte doctor --fix` dry-run by default (requiring `--apply` to mutate PATH/shims), flagged legacy `.agents\skills\*\scripts` PATH shadowing (`pathShadow`), and updated `LicenseProbe` to read license state from `--version` JSON output.

## 0.8.3 - 2026-12-23
- **Hub version check in `codyte doctor`:** Queries the latest published `codyte-cli` version (`hubLatestVersion`, `hubUpdateAvailable`) with a 1,500 ms timeout and suggests `codyte update --all --apply` in `next` when an update is available.
- **Offline mode (`--offline`):** Added `--offline` flag to `codyte doctor` (skipping the remote hub version check for air-gapped or fast local diagnostics).

## 0.8.2 - 2026-12-23
- **Environment self-repair (`codyte doctor --fix [--dry-run]`):** Idempotently ensures `LocalBinDir` is present in User `PATH`, detects missing or broken `.cmd` shims (`HasRunnableTarget`, `IsShimBroken`) for installed CLIs and recreates them, and emits actionable `codyte trial` / `codyte skills install` next steps (`--dry-run` previews repairs without modifying disk or registry).
- **Menu integration (`codyte menu`):** Added root menu option `Reparar ambiente (doctor --fix: PATH + shims)`.
- **Distribution manifests:** Added Winget singleton manifest (`docs/distribution/winget/StartAutomacao.Codyte.yaml`) and MCP Registry manifest (`docs/distribution/mcp-registry.json`).

## 0.8.1 - 2026-12-23
- **Interactive tree menu (`codyte menu`):** Pure `Console.ReadKey` arrow-key + single-digit TUI (zero external NuGet deps; works in CMD, PowerShell 5.1, PowerShell 7, and Windows Terminal) with root tree and submenus for detecting suites, installing CLIs (all 10 CLIs + "Instalar todos"), updating all CLIs, uninstalling installed CLIs with `S/N` confirmation, managing AI skills, and running `codyte doctor`. Strict non-TTY / `--json` guard returns structured JSON (`interactive_tty_required`, exit code `2`) without blocking.
- **Idempotent User PATH ensure in `codyte install`:** `codyte install ... --apply` ensures `LocalBinDir` is present in `HKCU\Environment\Path` (`EnvironmentVariableTarget.User`) and current process `PATH` without duplicates, safely bypassed when using custom sandbox directories.
- **Installer UX (`scripts/install.ps1`):** Added note that CMD, PowerShell 5.1, and PowerShell 7 share User PATH and interactive post-install prompt `[Enter] Abrir menu interativo (codyte menu) | [Q] Sair`.

## 0.8.0 - 2026-12-23
- **Client-ready FAT `.xlsx` workbook (`codyte audit --xlsx <out.xlsx>`):** Pure C# OpenXML generator (zero external NuGet packages) emitting 4 styled tabs (`Resumo FAT`, `Divergências`, `Matriz IO`, `Checklist Loop Test`) with auto-filters, frozen headers, and XML control-char sanitization. Updated default baseline priority to `proj -> eplan -> PLC (tia/codesys/twincat) -> SCADA (elipse/ignition) -> cad`.
- **Cross-vendor I/O converter (`codyte convert`):** Safe dry-run by default (`--apply` writes files) converting `io-manifest/v1` JSON into TwinCAT 3 `.TcGVL`, Ignition 8.1/8.3 `tags.json`, CODESYS PLCopen TC6 `GVL_IO.xml`, TIA Portal `PLC_Tags.csv`, and Elipse E3 `Elipse_Tags.csv` with deterministic type mapping and identifier sanitization (`<= 9,000 B` inline JSON).
- **Curated workflow recipes (`codyte recipe [list|<id>]`):** 10 high-signal engineering + AI agent recipes (`pre-fat-audit`, `loop-test-pack`, `rev-diff-report`, `plc-to-scada-sync`, `cross-vendor-migrate`, `alarm-safety-audit`, `bom-consolidate`, `spec-to-plc-verify`, `as-built-pack`, `airgapped-install`), every single recipe strictly `<= 2,000 B` UTF-8.
- **Kaizen packaging & single-source versioning:** `scripts/pack.ps1` now reads `<Version>` directly from `Start.Cli.csproj` and emits `<zip>.sha256`; `Catalog.HubVersion`, CI, and tests share `Start.Cli.csproj` as the sole version source of truth.

## 0.7.0 - 2026-12-23
- **9 commercial CLIs in hub catalog (`Ignition-CLI` & `TwinCAT-CLI`):** Added `ignition` (`Ignition-CLI`) and `twincat` (`TwinCAT-CLI`) to the hub catalog, install/trial/bench/help commands, and MCP single-target auto-injection (`McpTargetAutoInject.cs`).
- **Suite detection (`codyte detect`):** Added Inductive Automation Ignition and Beckhoff TwinCAT 3 environment detection.
- **Cross-discipline `codyte audit` expansion:** Added TwinCAT baseline priority and Ignition SCADA comparison support across `io-manifest/v1` audits.

## 0.6.0 - 2026-12-22
- **Cross-discipline `codyte audit` (`io-manifest/v1`):** Added multi-manifest cross-discipline auditing with `--baseline`, `--compare`, `--dir`, `--strict`, and `--out`, enforcing 7 validation rules and generating offline zero-CDN FAT HTML5 reports via `--html`.
- **Host-aware MCP `cli_batch` & truncator fixes:** Defaulted MCP `cli_batch` `maxBytes` to `9,000 B` on Antigravity, fixed truncator accounting so `shownBytes <= totalBytes` holds strictly, and bypassed the daemon pipe for shim-only verbs (`init`, `update`, `daemon`).

## 0.5.0 - 2026-12-22
- **Cached MCP Resources (`McpResources.cs`):** Added `resources/list`, `resources/templates/list`, and `resources/read` exposing `codyte://catalog`, `codyte://<cli>/verbs`, and `codyte://<cli>/schema/<verb>` with in-memory + disk cache automatically invalidated by binary `(version, mtimeUtcTicks, size, sha256)`.
- **ProjectProfile & single-target auto-injection (`McpTargetAutoInject.cs`):** `cli_run` / `cli_batch` automatically fills `--project`/`--file` from `.codyte.json` (`defaultTargets` / `projectFile`) or a sole matching engineering file in `cwd`, with explicit flags always winning and reporting `appliedProfile`.
- **Centralized rotating telemetry + `codyte bench` (`HubTelemetry.cs`, `Commands/BenchCommand.cs`):** Rotating JSONL log (2 MB cap, 3 files) capturing `cli`, `verb`, `transport`, `connectMs`, `queueMs`, `execMs`, `ok`, and `errorCode`; `codyte bench` outputs bounded p50/p95 summary tables (`<= 9.5 KB`).
- **Modular command architecture:** Split `HubCommands.cs` (4,073 L) into a 133 L facade plus 11 `Commands/*.cs` modules and `Mcp/McpLauncher.cs` (every non-Kit `.cs` file `<= 700 L`).
- **Optional Authenticode signing hook (`scripts/pack.ps1`):** Reuses `cli/scripts/release/signing.ps1` when present, skips cleanly when unconfigured (`signing: skipped`), and fails closed if signing is explicitly enabled without the helper.
- **Prior W0.1 highlights included:** `cli_batch` `autoDaemon` default on duplicate CLIs + cross-CLI parallel execution, `doctor --all` real license probing (`LicenseProbe.cs`), `eplan` catalog support, and GitHub Actions CI.

## 0.4.0
- Added `eplan` catalog support, locked `codyte.exe` self-update rename-aside, request tracking, `allowedClis` policy enforcement, and trace/bench parity checks.
