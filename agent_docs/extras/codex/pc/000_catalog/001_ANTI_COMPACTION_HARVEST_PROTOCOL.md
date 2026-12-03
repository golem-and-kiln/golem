# 001 — Anti-Compaction & Knowledge Harvest Protocol

## 1. Hard Context-Protection Laws for Every Agent

1. **Query `codex_query.py` Before `grep` or `read_file` on Engine/PAK Files**:
   - Need a C++ class/method line range? Run `codex_query.py --cpp <Name>`.
   - Need a C++ $\rightarrow$ Lua method signature (`Game:*`, `System:*`, `AI:*`, `cnt:*`)? Run `codex_query.py --lua-api <Name>`.
   - Need a Vanilla `.pak` or Mod `.lua` function? Run `codex_query.py --lua <Name>` and read bounded slices directly from `.pak` archives via `codex_query.py --pak-read <vpath> --lines A:B`.
   - Need placed triggers, checkpoints (`GameEvent`), vehicles, or AI spawners in a level? Run `codex_query.py --level <MapName> [--type <Class>] [--name <Substr>]`. **Never** dump or page raw `mission_*.xml` files into chat context!
2. **Check Shelf `210` Before Writing a Single Line of Lua 4.0**:
   - Consult [`210_LUA40_COMPLETE_LANGUAGE_SPEC.md`](../200_scripting_vms/210_lua_40/210_LUA40_COMPLETE_LANGUAGE_SPEC.md) and [`212_LUA40_2004_ERA_GAME_IDIOMS.md`](../200_scripting_vms/210_lua_40/212_LUA40_2004_ERA_GAME_IDIOMS.md), then verify every edit with `lint_lua40.py`.
3. **Zero Disposable Forensics in `scratch/`**:
   - If you write a script to decode a binary save (`.sav`), archive, animation (`.caf`/`.cal`), navgraph (`.bai`), or heightmap (`.h16`), **promote it into `R:\AI Coding\Decompilation\PC Games\utilities\scripts\codex\`** and document the binary layout in Shelf `300`.
4. **Re-Index After Major Script/C++ Additions**:
   - Run `codex_builder.py --game <slug>` (~3–8 seconds) whenever new C++ `REG_FUNC` bindings or new Lua scripts are added so `codex_query.py` stays 100% live.

---

## 2. Mandatory Continuous Micro-Checkpoint & Anti-Compaction Framework (All Projects Going Forward)

Context compaction is the single biggest threat to long-running decompilation, reverse-engineering, and native porting work. Whenever an agent waits until the end of a multi-hour session to document what it learned, intermediate context compacts wipe out:
- Which guest functions (`0x001XXXXX` / `FUN_XXXXXXXX`) and host runtime files were already read and understood,
- Which hypotheses were already tested and ruled out, and
- Why subtle hardware/engine fixes were made—causing the agent (or the next agent) to re-read the same files and repeat the same work.

To permanently eliminate post-compaction amnesia across every PC and Console project in `R:\AI Coding\Decompilation\PC Games`:

1. **The 12-Tool-Call / 1-Micro-Cycle Checkpoint Law**:
   - **Never** execute more than **one build/test micro-cycle** (or `<= 12–15` tool calls of static/runtime investigation) without writing down what you just learned into the project's canonical understanding documents.
   - Treat the filesystem (`decomp/docs/BRINGUP_LOG.md`, subsystem atlases, `symbols.json`, `reconstructed_structs.h`, and Codex Shelf `100`–`500` books) as your **primary long-term memory**, and treat your live chat context window as volatile L1 cache that can be evicted at any moment.
2. **Log Before AND After Every Code or Decompilation Batch**:
   - **Before** starting a complex optimization or subsystem rewrite, record the exact diagnosis (guest PCs, hardware registers, structs, and baseline profiler numbers) in `BRINGUP_LOG.md` / `TECHNICAL_NOTES.md`.
   - **Immediately after** verifying a fix or decompiling a cluster of functions, update:
     1. The chronological ledger (`decomp/docs/BRINGUP_LOG.md` or `<Game>/decompiled/TECHNICAL_NOTES.md`),
     2. The architectural understanding document (`RENDERING_PIPELINE_AND_PORTING_ATLAS.md`, `FROMSOFTWARE_PS2_ENGINE_AND_ASSET_FORMATS.md`, or `MACRO_ARCHITECTURE.md`), and
     3. The corresponding permanent Codex book (`codex/100_era_foundations/`, `codex/300_engines/`, or `codex/400_game_indexes/<game>/books/`) + run `codex_builder.py --game <slug>` when symbols/docs change.
3. **Never Re-Read What Is Already Logged**:
   - At the start of every turn (especially right after a context compaction or workstation switch), read the tail of `BRINGUP_LOG.md` and query `codex_query.py` / `ps2_runtime_and_log_inspector.py` FIRST. If a function, struct, or runtime subsystem is already documented in the atlas, trust the atlas and jump straight to the exact target lines (`<= 120` lines) instead of re-investigating from scratch.
