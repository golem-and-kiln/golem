# Semantic Decompilation Staging (`semantic/<RomName>/`)

Use **`semantic/<RomName>/`** as the working zone for all static recompilation, symbol/type recovery, clean C99 lifting, and verification.

## Directory Structure

```text
semantic/<RomName>/
├── recomp/                        <-- Untouched Truth Oracle (N64Recomp / PS2Recomp)
│   ├── src/                       <-- Statically recompiled C/C++ fallback & oracle
│   ├── output/                    <-- Recompiler intermediate artifacts
│   └── disc/                      <-- (PS2) Extracted ELF + IOP .irx modules (read-only)
└── decomp/                        <-- Clean authored C99 & verification metadata
    ├── asm/                       <-- Split assembly segments (splat)
    ├── baserom/                   <-- Extracted binary blobs / sections (if needed)
    ├── bridge/
    │   └── semantic_bridge.c      <-- Generated ABI bridge (oracle <-> clean C99)
    ├── build/                     <-- Build objects & verification binaries
    ├── config/
    │   ├── symbol_addrs.txt       <-- Named functions & globals (sym = 0xADDR;)
    │   └── semantic_overrides.json<-- Registry of verified C99 functions
    ├── dataset/                   <-- Extracted function packs / macro datasets
    ├── docs/
    │   ├── rom_inspect.json       <-- (N64) ROM ID, CIC, text_kb, jr_ra_count
    │   ├── elf_summary.json       <-- (PS2) ELF sections & prologue estimates
    │   └── progress/
    │       └── summary.json       <-- Live Observer telemetry (see contract below)
    ├── include/                   <-- Typed structs, enums, bitflags & prototypes
    ├── src/
    │   ├── game/                  <-- Clean lifted C99 Translation Units
    │   └── libultra|psyq|sce/     <-- Quarantined vendor SDK routines
    └── tools/                     <-- Per-game helper configs/scripts
```

> **Legacy / Matching repos:** Reference matching repositories (such as ICO) use `docs/pal/progress.json` instead of `docs/progress/summary.json` and may omit `recomp/`. Treat matching repos as read-only unless explicitly asked to contribute matching C.

## The 5 Decompilation Pipeline Stages (Observer)

1. **Step 00 — Intake & Truth Oracle:** Inspect retail media from `roms/<console>/` (read-only) into `decomp/docs/` and lift the untouched executable baseline into `recomp/src/`.
2. **Step 01 — Symbols & SDK Quarantine:** Separate vendor runtime (`libultra`, `psyq`, `sce`) from studio gameplay code and name symbols in `decomp/config/symbol_addrs.txt`.
3. **Step 02 — Types, Structs & Globals:** Replace raw byte-offset math with typed C headers in `decomp/include/`.
4. **Step 03 — Clean Studio C99:** Group related functions into readable Translation Units under `decomp/src/game/` that compile cleanly under Clang (`-Wall -Wextra -Werror`) and clear all **15 readability lint gates**:
   - Zero raw pointer-offset casts (`*(u32*)(ptr + 0x10)`)
   - Zero `goto` statements, raw switch labels, placeholder parameters (`arg0`), or machine temp names (`temp_v0`)
5. **Step 04 — Differential Shadow & Clang Verification:** Register lifted functions in `decomp/config/semantic_overrides.json`, regenerate `decomp/bridge/semantic_bridge.c` with `semantic_bridge_gen.py`, and run differential shadow verification (`VERIFY_SEMANTIC=1`) against `recomp/src/`.

> **Next phase — Native PC Port:** Do **not** start wiring the native PC port until Steps 03 and 04 are complete (full decompilation gives noticeably better port performance and cleaner HAL wiring). When ready, follow [PC_PORT_WORKFLOW.md](PC_PORT_WORKFLOW.md).

> **Post-Decompilation GDDS Harvest:** Once Stages 04–05 pass `--strict --require-polish`, log any newly proven, reusable compiler/ABI quirks, SDK/overlay patterns, recompiler fallthrough/multi-entry traps, or engine specifications into the matching GDDS shelf under [`agent_docs/extras/codex/`](extras/codex/) and update its `000` index + [GDDS.md](GDDS.md) (never write into read-only `reference_library/`).

## Bulk Semantic Pipeline & Anti-Cheat Gate

When running a bulk semantic decompilation pass, follow these rules so every unit produces genuinely readable, typed C99 (matching `007 The World Is Not Enough` / `Evergrace` quality):

- **No byte-for-byte matching required:** Optimize for clean, idiomatic, functionally equivalent C99, not matching original compiler instruction scheduling.
- **Two-Phase Bulk Execution:**
  1. **Phase 1 — Struct & Symbol Recovery ("The Skeleton"):** Scan clusters by overlay, shared globals, or call graph *before* rewriting final `.c` files to build shared typed structs in `decomp/include/types/` and name globals/data tables in `decomp/config/symbol_addrs.txt`. If a field's purpose isn't 100% clear yet, declare it in a real typed struct with an honest comment (`s32 unk_14; /* read by fmvDraw */`) rather than hiding offset math in helper macros.
  2. **Phase 2 — Bottom-Up Function Decoding ("The Skin"):** Translate functions in bottom-up call-graph order (small leaf functions first, then callers) in small batches of **5–10 functions per fresh context** so quality never drifts on later files.
- **Hard Anti-Cheat Gate (`semantic_verify.py`):** `semantic_verify.py` fails any `.c` file containing:
  1. **Pointer-offset box wrappers** (`*_Ref*()->val`, `*_Ptr*()`, `READ_U32(ptr + 0x14)`, `(uintptr_t)ptr + offset`). Use typed structs (`obj->field`).
  2. **Disguised register/placeholder names** (`p_arg_\d+`, `arg\d+`, `param_1`, `uVar1`, `temp_*`, `tmp_v0`/`loc_s0`/`stk_XX`, `var_*`, `phi_*`).
  3. **Goto-emulation wrappers** (`flow_block` / `flow_jump` / `while (1) { switch (state) ... }`) instead of native C `if/else`, `for`, and `while` blocks.
  4. **Unexplained raw memory address literals** (`0x80xxxxxx` / `0x81xxxxxx` inside `.c` bodies, excluding `0x80000000` / `0x80008000`). Name them as symbols/macros in `include/` or `config/symbol_addrs.txt`.
  5. **Unresolved `unk_*` fields/identifiers** in `.c` bodies, plus mandatory `clang -std=gnu99 -fsyntax-only` against shared `include/` headers.
  6. **Phantom `extern` symbols (`unresolved-extern`):** Verified via `clang -c` + `llvm-nm` across all `.c` translation units. Every referenced external function and global must resolve to a definition in the repo, an address in `config/symbol_addrs.txt`, or standard C99 CRT — inventing local `extern` aliases instead of calling canonical symbols fails the gate.
- **Oracle-Grounded Symbol & Header Hygiene:**
  - Trace real callee/global addresses in `asm/` + `recomp/src/*.cpp` + `config/symbol_addrs.txt` (including MIPS `$gp` base + `lui`/`addiu` pairs) instead of inventing local `extern` aliases.
  - Put hardware MMIO registers (e.g. PS2 DMAC/GS registers) in headers as typed `#define` macros, never raw hex literals in `.c` or phantom `extern`s.
  - Declare shared globals once at the root of each `#include` chain, unify cross-subsystem signatures via `void *` parameters/returns to keep `ptr_cast = 0`, and never write `D_`/`func_`/`jtbl_` hex names in comments.
  - Run `semantic_verify.py --repo "<decomp_dir>" --strict` after each 5–10 file batch, and require `--strict --require-polish` both before and after `Golem.exe --export-decomp "<Game>"`.
- **Honesty Over Fake 100% Scores:** Files that compile cleanly with real typed structs and honest `unk_*` slots are marked `"Partial"` (`complete: false`) in `summary.json` rather than faking a `100%` score behind helper wrappers.
- **Evidence-Backed Constant Naming (Never Guess Magic IDs):** When lifting state, phase, or flag constants (`0xDU`, `0xFFU`, bitmasks), trace their writers and callers first. Name universal sentinels (`0xFFU` / `-1` -> `*_NONE` / `*_INVALID`) and constants whose role is proven by the code using `#define` or `enum` constants. Never hallucinate unproven semantic names — use an honest neutral constant or a short factual comment describing what the branch does until in-game testing proves it.

## Pre-Sorting & Module Organization Standard

Before authoring C99 units under `decomp/src/game/`, **pre-sort functions into canonical game subsystems** and place each topic into a descriptive folder/file (`src/game/<subsystem>/<topic>.c` with matching `include/<subsystem>/<topic>.h`, e.g. `boot/`, `core/`, `render/`, `camera/`, `field/`, `player/`, `combat/`, `ai/`, `menu/`, `equip/`, `audio/`, `util/`). Subdivide large subsystems by responsibility during Step 01/02 pre-sorting (e.g., `menu_layout.c`, `menu_widgets.c`, `menu_input.c` or `*_core.c`, `*_render.c`, `*_physics.c`) and append each 5–10 function batch into its matching feature file rather than spawning a new numbered file per batch.

- **Banned file naming:** Never name translation units by hex address band, lifting wave/batch, or numbered slice (`*_band_XX_wY.c`, `*_w1.c`, `*_part01.c`, `*_chunk01.c`, `*_batch01.c`, `*_slice01.c`).
- **Banned symbol naming & per-part headers:** Never embed batch or wave markers (`*_w10_*`) or numbered per-file struct copies (`SwarmPart09MenuItem` vs. `SwarmPart10MenuItem`) inside helper functions, globals, structs, or include guards.
- **Shared core types (`include/types/`):** Define shared math, entity, rendering, and save structs once in canonical headers under `include/types/` (e.g. `math.h`, `entity.h`, `render.h`) instead of duplicating `Vec4` or `SceneNode` per file.
- **Plain-English file headers:** Start each authored `.c` file with a concise 1–2 line comment describing what gameplay/engine behavior that file controls.
- **Keep exports clutter-free:** Never copy foreign template directories (`include/kf4/`, `kf4_*` on non-KF4 games) or splat shims (`include_asm.h`, `*.inc`, `undefined_*_auto.txt`). Golem's Publish exporter strips those automatically and generates a human-readable `docs/GUIDE.md` + Subsystem Map in `README.md`.
- **Automated lint & user notes:** `semantic_verify.py` automatically flags `batch-filename` and `part-filename` violations on all new projects (existing legacy repos opt out via `config/verify_config.json` with `"allow_part_filenames": true`). Always read `golem_context.json` → `agent_notes.source_organization` and `agent_notes.user_notes` before starting work.

## Observer Telemetry Contract (`decomp/docs/progress/summary.json`)

Update `decomp/docs/progress/summary.json` after lifting, verifying, or naming symbols — Golem reads it live:

```json
{
  "generated": "2026-11-28T12:00:00Z",
  "mode": "semantic",
  "measures": {
    "total_code": 100000,
    "matched_code": 25000,
    "semantic_verified_code": 25000,
    "complete_code": 25000,
    "total_functions": 500,
    "named_functions": 180,
    "matched_functions": 120,
    "semantic_verified_functions": 120,
    "oracle_verified_functions": 120,
    "oracle_shadow_calls": 1500,
    "oracle_shadow_mismatches": 0,
    "total_units": 20,
    "complete_units": 5
  },
  "authored_c": {
    "files": 12,
    "lines": 4200,
    "functions": 120,
    "code_bytes": 25000,
    "clean_files": 12,
    "lint_findings": 0
  }
}
```
