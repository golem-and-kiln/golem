---
dewey_code: "010"
game_id: "shared"
shelf_tier: "000"
doc_kind: "catalog"
domain_id: "ps1_catalog"
title: "010 — PlayStation 1 (PSX) Dewey-Decimal Taxonomy & Preservation Blueprint"
summary: "Universal Dewey-Decimal organization for PlayStation 1 reverse engineering, byte-matching decompilation, asset formats, and native PC porting under PlayStation 1/codex/."
tags:
  - "PS1"
  - "PSX"
  - "Dewey-Codex"
  - "Catalog"
  - "S0-S6"
---

# 010 — PlayStation 1 (PSX) Dewey-Decimal Taxonomy & Preservation Blueprint

> **Canonical Location:** `R:\AI Coding\Decompilation\PlayStation 1\codex\`  
> **Companion Master Codex:** `R:\AI Coding\Decompilation\PC Games\codex\000_catalog\000_DEWEY_TAXONOMY_AND_BLUEPRINT.md`  
> **Query CLI:** `R:\AI Coding\Decompilation\PlayStation 1\utilities\PS1_Codex\ps1_codex.py`

---

## Chapter 1 — Shelf Structure (`010`, `100`–`400`) & Zero-Collision Numbering

Every hardware invariant, SDK behavior, compiler matching rule, binary file format, and PC-porting lesson discovered on a PlayStation 1 project belongs on **one canonical shelf** determined by its scope of reuse. Call numbers are strictly aligned so **zero collisions** occur when merged into the master cross-platform `codex_library.db` alongside `PC Games\codex\`:

| Call Range | Shelf Directory | Reusability Scope | Volumes |
| :--- | :--- | :--- | :--- |
| **`010`** | `000_catalog/` | **PS1 Meta-Catalog & DB** | `010_PS1_DEWEY_TAXONOMY_AND_BLUEPRINT.md`, `002_PS1_SHELF_REGISTRY.json`, `ps1_codex.db`. |
| **`101`–`105`** | `100_hardware/` | **Universal PS1 Hardware** | `101` CPU/Memory/IRQs/Timers, `102` GTE COP2 & Fixed-Point, `103` GPU/VRAM/TPAGE/CLUT/OT, `104` SPU/CD-ROM/XA/MDEC/DMA, `105` BIOS/Memory Card/SIO0 Controllers. |
| **`201`–`204`** | `200_sdk_and_decomp/` | **Psy-Q SDK & Byte-Matching** | `201` Psy-Q Libraries & Carving, `202` GCC/MASPSX & O32 ABI Matching, `203` `splat`/Overlays/`objdiff` & `S0`–`S6`, `204` Ghidra/Debuggers/Earn-the-Name & 15-Rule Filter. |
| **`301`–`307`** | `300_formats_and_porting/` | **Formats, Engines & PC Ports** | `301` `PS-X EXE`/Overlays/Containers, `302` TIM/TMD/HMD/RSD, `303` VAB/SEQ/XA/STR, `304` Engine Archetypes, `305` LP64/PsyCross HAL, `306` PGXP/Depth/Lighting/UI Isolation, `307` *Silent Hill* Postmortems. |
| **`460+`** | `400_game_indexes/` | **Per-Game PS1 Indexes** | `460_<game>/`, `470_<game>/`, ... per-title `GAME_SILO`, overlay maps, struct headers & bringup atlases. |

*(Reserved in `PC Games\codex\`: `000`–`002`, `110`–`130`, `210`–`212`, `310`–`349`, `410`–`459`.)*

---

## Chapter 2 — Frontmatter Schema & `< 30ms` Indexing Contract

Every Dewey volume (`*.md` outside `400_game_indexes/README.md`) begins with flat YAML frontmatter parsed identically by both [`ps1_codex.py`](../../utilities/PS1_Codex/ps1_codex.py) and `PC Games/utilities/scripts/codex/codex_understand.py`:

```yaml
---
dewey_code: "101"
game_id: "shared"
shelf_tier: "100"
doc_kind: "foundation_tome"
domain_id: "ps1_hardware"
title: "101 — PlayStation 1 Memory Map, MIPS R3000A CPU, Caches, IRQs & Root Counters"
summary: "One-line technical scope for index listings."
tags:
  - "PS1"
  - "MIPS-R3000A"
---
```

- All major sections MUST use `## Chapter N — <Heading>` so chapter filtering (`--book 102 --chapter 3`) and FTS5 snippets resolve cleanly.
- Keep frontmatter under 40 lines using only scalar strings and flat `- "item"` lists under `tags:`.

---

## Chapter 3 — Day-1 Onboarding Workflow for Any New PS1 Game (`< 10 Minutes`)

1. **Drop & Inspect (`S0`):** Place retail `.bin`/`.cue`, `.iso`, or `.chd` in `PlayStation 1/games/ISO/` (convert `.chd` via `chd2iso.exe` if needed) and run `ps1_exe_inspector.py` to dump `SYSTEM.CNF`, `PS-X EXE` header bounds, Psy-Q SDK strings, and a starter `splat` YAML.
2. **Consult Shelves First (`101`–`307`):** Before guessing any GTE instruction hazard, `TPAGE` flag, `GCC 2.7/2.8` matching pattern, `.TIM`/`.TMD` header byte, or 64-bit `PsyCross` alignment bug, query `ps1_codex.py --search <term>`.
3. **Create Game Project (`S1`–`S6`):** Set up `PlayStation 1/games/<Game Title>/` (`vanilla/`, `decomp/`, `port/`, `docs/`) and register a `460_<slug>/` index once reverse engineering starts.
4. **Harvest Every Micro-Cycle (`<= 12–15` Tool Calls):** Generic PS1 hardware/SDK/format/porting discoveries go back into Shelves `100`–`300`; game-specific findings go into `400_game_indexes/4XX_<game>/`; then re-run:
   ```powershell
   & "R:\AI Coding\Decompilation\PC Games\utilities\python_env\Scripts\python.exe" `
     "R:\AI Coding\Decompilation\PlayStation 1\utilities\PS1_Codex\ps1_codex.py" --build --sync-master
   ```
