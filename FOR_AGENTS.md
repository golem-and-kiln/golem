# FOR AGENTS — Golem Workspace Table of Contents

> **How to use this file:** Treat this as a **router**, not a manual to keep loaded in full. Read **`golem_context.json`** first, obey the 4 Golden Rules below, and open **only** the `agent_docs/` guide relevant to your current task.

## Golden Rules

1. **Read `golem_context.json` first** (or run `"<GolemRoot>\Golem.exe" --status-json`) for exact paths (`roms_root`, `semantic_root`, `pc_port_root`, `reference_library_root`, `reference_library[]`, `toolchain[]`, `projects[]`, and `projects[].bug_reports[]` — when the user says "check the bug report", inspect the unpacked files directly under `unpacked_dir`).
2. **Retail ROMs & Reference Library are strictly read-only.** Never write, rename, or delete anything in `roms/`, external `rom_source_folders`, `reference_library/`, or linked `reference_library[]` folders. Consult `reference_library/` for vanilla upstream SDK, struct, and PC port patterns — never modify them or copy foreign game templates into clean exports.
3. **Keep work in its designated staging zone & finish decomp first:**
   - Reverse engineering, static recompilation, C99 lifting, and verification → **`semantic/<RomName>/`** (complete Clean C & Oracle Verify before starting the PC port for best runtime performance)
   - Native Windows HAL, rendering/audio/input/save hooks, and builds → **`pc port/<RomName>/`**
4. **Never ship retail media.** Bundles in `pc port/<RomName>/releases/` must never include `.z64`, `.v64`, `.n64`, `.iso`, `.chd`, `.bin`, `.cue`, or `.img`.
5. **Pre-sort C99 into human-readable subsystem modules & follow user LLM notes.** Check `agent_notes` in `golem_context.json`. Organize `decomp/src/game/` into subsystem folders/files by purpose (e.g. `boot/`, `render/`, `field/`, `combat/`, `menu/`, `audio/`) — never name files by hex address band or lifting wave (`*_band_XX_wY.c`) or leak wave IDs (`*_w10_*`) into symbols. Put shared structs in `include/types/` instead of duplicating them per file, start each `.c` file with a 1–2 line plain-English comment, and never copy foreign game template files (`include/kf4/`, `kf4_*`). Never invent local `extern` aliases (ground every symbol in `asm/` + `recomp/src/` + `config/symbol_addrs.txt`), prefer `void *` cross-subsystem header types over pointer casts in `.c`, keep `D_`/`func_`/`jtbl_` hex names out of comments, and verify every 5–10 file batch with `semantic_verify.py --strict` and final readiness with `--strict --require-polish` (two-phase Struct Skeleton → Bottom-Up workflow in `agent_docs/SEMANTIC_WORKFLOW.md`).

---

## Directory Map

```text
Golem/
├── FOR_AGENTS.md                  <-- Lean Table of Contents (you are here)
├── agent_docs/                    <-- Load on demand per task (see table below)
│   └── extras/                    <-- Optional deep-dive platform playbooks & reference matrices
├── golem_workspace.json           <-- Connected ROMs, source folders & project links
├── golem_context.json             <-- Live JSON state (auto-synced by Golem)
├── golem_toolchain_links.json     <-- Linked external 3rd-party tools
├── roms/
│   ├── n64/                       <-- Read-only N64 ROMs (.z64 / .v64 / .n64)
│   ├── ps1/                       <-- Read-only PS1 disc images (.cue+.bin / .chd / .iso)
│   └── ps2/                       <-- Read-only PS2 disc images (.chd / .iso)
├── semantic/<RomName>/            <-- Decompilation & Truth Oracle staging zone
├── pc port/<RomName>/             <-- Native Windows PC port staging zone
├── reference_library/             <-- GITIGNORED read-only vanilla upstream decomps & PC ports for AI lookup
├── toolchain/                     <-- Managed & bundled tools (shared, n64, ps1, ps2, pc, bundled)
└── vault/                         <-- GITIGNORED local user-collected DB (never commit/share; see vault/legal_warning.txt)
```

---

## Topic Guides (`agent_docs/`)

Open **only** the guide that matches what you are doing right now:

| When your task involves... | Read this guide |
| :--- | :--- |
| Bootstrapping a ROM, Truth Oracle (`recomp/`), symbols, structs, clean C99 (`decomp/`), shadow verification, or updating `summary.json` | [agent_docs/SEMANTIC_WORKFLOW.md](agent_docs/SEMANTIC_WORKFLOW.md) |
| Wiring native graphics/audio/input/saves (`port/`, `game/`, `patches/`), building the Windows `.exe`, or auditing port capabilities | [agent_docs/PC_PORT_WORKFLOW.md](agent_docs/PC_PORT_WORKFLOW.md) |
| Finding which compiler, recompiler, splitter, renderer, or bundled Python script to invoke (and its flags/scope) | [agent_docs/TOOLCHAIN_REFERENCE.md](agent_docs/TOOLCHAIN_REFERENCE.md) |
| Querying/updating Golem via CLI (`--status-json`, `--link-tool`, `--focus`) or understanding `golem_context.json` schema | [agent_docs/CLI_AND_SYNC.md](agent_docs/CLI_AND_SYNC.md) |
| Optional deep-dive references (PS2 matching-decomp & Vulkan renderer playbook, FromSoftware PS2 engine matrix, Dewey-Decimal PC & PS1 codex guides) | [agent_docs/extras/](agent_docs/extras/) |
