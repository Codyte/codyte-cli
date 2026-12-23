---
name: codyte
description: Drive the free Codyte CLI Hub (`codyte`) by START Automacao to detect engineering suites, install/update/license START CLIs (`cad`, `tia`, `revit`, `solid`, `codesys`, `elipse`, `eplan`, `ignition`, `twincat`), run free `Proj-CLI` document indexing, and install/sync high-ROI AI agent skills (`onecall`, `navindex`, `handoff`).
---

# Codyte CLI (`codyte`)

Every mutating verb defaults to **dry-run** (`--apply` required to write/install). All outputs are bounded JSON (`<= 9.5 KB` on Antigravity).

## Core Verbs

- `codyte detect` — Scan installed CAD/BIM/PLC/SCADA suites, START CLIs, `.lic` files, and AI agent hosts.
- `codyte skills info` — Show empirical ROI proof (837 sessions, `−31.8%` to `−46.9%` tokens, `−9×` overflows, `0%` file:line hallucination).
- `codyte skills install --apply` — Non-destructively install `onecall`, `navindex`, and `handoff` across detected agent hosts.
- `codyte skills sync --apply` — Wire installed START CLI `SKILL.md` files into detected agent hosts.
- `codyte install <cad|tia|revit|solid|codesys|elipse|eplan|ignition|twincat|proj|all> --apply` — SHA-256 verified user-space install.
- `codyte trial <cli> --email <addr>` — Turnstile-protected 14-day trial (RFC 8252 loopback or `START-XXXX-XXXX` pickup fallback).
- `codyte license <cli> (--file <path> | --pickup <code>) --apply` — Activate `.lic` locally or via one-time pickup code.
- `codyte proj <args...>` — Forward PDF/Excel/DOCX/DWG/.zip indexing & `io-audit` commands to `Proj-CLI`.
- `codyte audit [--baseline <file>] [--compare <f1,f2>] [--dir <folder>] [--html <report.html>] [--xlsx <report.xlsx>] [--out <audit.json>] [--strict] [--dry-run]` — Cross-discipline `io-manifest/v1` auditor (`proj -> eplan -> PLC -> SCADA` baseline priority) with offline FAT HTML & 4-tab `.xlsx` workbook (`Resumo FAT`, `Divergências`, `Matriz IO`, `Checklist Loop Test`).
- `codyte convert --from <io-manifest.json> --to <twincat|ignition|codesys|tia|elipse> --out <dir> [--apply]` — Safe dry-run scaffolding converter to TwinCAT `.TcGVL`, Ignition `tags.json`, CODESYS TC6 XML, TIA CSV, or Elipse CSV.
- `codyte recipe [list|<id>] [--json]` — Load curated engineer + AI agent workflows (`<= 2 KB` per recipe).
- `codyte doctor [cli|--all]` — Single-call health diagnostic.
- `codyte help --json` / `codyte help <verb> --schema` — Machine-readable verb catalog & schemas (`< 2 KB`).
