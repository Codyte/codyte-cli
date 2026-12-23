# Changelog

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
