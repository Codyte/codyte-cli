# Codyte CLI (`codyte`)

Free, MIT-licensed Windows CLI hub and orchestrator by **START Automacao** for the engineering CLI ecosystem (`cad`, `tia`, `revit`, `solid`, `codesys`, `elipse`, `eplan`, `ignition`, `twincat`, free `proj`) and companion AI agent skills (`onecall`, `navindex`, `handoff`).

## Install (Zero UAC, User-Space, Zero Shell Collisions)

```powershell
irm https://startautomation.com.br/install.ps1 | iex
```

## Quick Start

```powershell
codyte detect
codyte skills info
codyte skills install --apply
codyte install proj --apply
codyte audit --dir ./manifests --html fat.html --xlsx fat.xlsx --strict
codyte convert --from io-manifest.json --to twincat --out ./out --apply
codyte recipe list
codyte doctor
```

## Built-in AI Agent Skills Pack (`codyte skills`)

`codyte skills install --apply` installs `onecall`, `navindex`, and `handoff` non-destructively across detected AI coding hosts (Antigravity, Claude Code, Codex, Cursor).

### Empirical ROI (Audited Across 837 Real Engineering Sessions)

Measured directly on real session transcripts (**837 sessions** · **36,679 requests** · **5.87B tokens**):

| Metric | Conservative Floor | Realistic Scenario |
|---|---:|---:|
| **Tokens saved** | **−31.8%** (`2.73B`) | **−46.9%** (`5.19B`) |
| **Round-trips avoided** | **19,577** | **36,540** |
| **Agent wait time saved** | **~56.5 h** | **~115.3 h** |

- **`onecall`**: **−9×** shell truncations/overflows (`0.85%` bounded vs `7.8%` raw); batched shell calls jump **+39 p.p.** (`41%` -> `81.7%` avg).
- **`navindex`**: **−31% to −37%** context / **−46% to −49%** large-file re-reads; **0% `file:line` hallucination**; `2,422` surgical line-range jumps.
- **`handoff`**: capping sessions at `120k–150k` tokens avoids **51.7%** of excess token burn (**64.8%** at `100k`) and prevents prompt-cache busts.

Run `codyte skills info` for the structured JSON payload.
