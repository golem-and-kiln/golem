# Golem Semantic Decompilation & PC Port Rules

Read `FOR_AGENTS.md`, `golem_context.json`, and the matching `agent_docs/` guide (`SEMANTIC_WORKFLOW.md` or `PC_PORT_WORKFLOW.md`) before touching any game project.

## Hard Workspace Boundaries
- **Retail ROMs/ISOs are strictly read-only:** never modify, rename, or delete anything in `roms/` or external `rom_source_folders`.
- **Reference Library is strictly read-only:** never modify, rename, or delete anything in `reference_library/` or linked `reference_library[]` folders; use them solely as vanilla upstream references for SDK/struct/port decisions.
- **Truth Oracle is strictly read-only:** never edit `semantic/<Game>/recomp/` or generated recomp C++.
- **Stage work cleanly:** decompilation belongs in `semantic/<Game>/`, native HAL/ports in `pc port/<Game>/`, and never ship retail media in `exports/` or `releases/`.

## Non-Negotiable Semantic Decompilation Anti-Cheat Law

No byte-for-byte instruction matching is required — optimize for genuinely human-readable, idiomatic, typed C99 grounded 1-to-1 in the binary's real symbols and structs. Cheating the verifier or lint gates is strictly forbidden:

1. **Two-Phase Bulk Pipeline (Never Blind Single-Sweep):**
   - **Phase 1 — Struct & Symbol Skeleton:** Scan clusters by overlay, shared globals, or call graph first to build shared typed structs in `decomp/include/types/` and name globals/tables in `decomp/config/symbol_addrs.txt`.
   - **Phase 2 — Bottom-Up Function Decoding:** Lift callers bottom-up (small leaf functions first) in **5–10 function batches with fresh context per batch** so quality never degrades on later files.
2. **Banned Code & Disguised-Output Patterns (Hard Fail):**
   - **No pointer-offset box wrappers:** never write `*_Ref*()->val`, `*_Ptr*()`, `READ_U32(ptr + 0x14)`, `OffsetAddr`, or `(uintptr_t)ptr + offset` arithmetic. Use real typed `struct->field` access.
   - **No disguised register/placeholder names:** never use `p_arg_\d+`, `arg\d+`, `param_\d+`, `uVar\d+`, `tmp_*`, `temp_*`, `loc_*`, `stk_*`, `var_*`, `phi_*`, or unresolved `unk_*` identifiers in `.c`.
   - **No goto-emulation wrappers:** never use `flow_block`, `flow_jump`, or `while (1) { switch (state) ... }` wrappers around raw assembly jumps. Write native C `if/else`, `for`, and `while`.
   - **No raw memory/MMIO hex literals in `.c` bodies:** name RDRAM/overlay symbols in `config/symbol_addrs.txt` and put hardware MMIO registers in headers as typed `#define` macros (e.g. `#define ... (*(volatile u32 *)0x1000A000)`).
   - **No hex symbol names in code or comments:** never leave `D_XXXXXXXX`, `func_XXXXXXXX`, or `jtbl_XXXXXXXX` in `.c`/`.h` source or comments.
3. **Oracle-Grounded Symbol Resolution (Zero Phantom `extern`s):**
   - **Never invent local `extern` aliases** just to silence Clang. Trace every unknown callee/global against `asm/`, `recomp/src/*.cpp`, and `config/symbol_addrs.txt` (including MIPS `$gp` offsets and `lui`/`addiu` effective addresses).
   - Declare shared globals once at the root of each include chain, and unify cross-subsystem parameter/return types using `void *` in shared headers instead of adding pointer casts in `.c` (`ptr_cast = 0`).
4. **Honesty Over Fake 100% Scores:**
   - If a struct field's purpose is still uncertain, declare an honest typed slot with a `TODO` comment in the header and let `summary.json` report `"Partial"` rather than hiding unknowns behind macros.
5. **Evidence-Backed Constant Naming & Living Mod-Backport:**
   - **Prove before naming magic constants:** When lifting state/phase/flag literals (`0xDU`, `0xFFU`, bitmasks), trace their writers and callers first. Name universal sentinels (`0xFFU` / `-1` -> `*_NONE` / `*_INVALID`) and constants whose role is proven by callers/writers using `#define` or `enum` constants. **Never invent or guess semantic names** when unproven — leave an honest neutral constant or literal with a short factual comment describing what the code does (e.g. `/* phase 0x0D: clears flags_150 and hit_val_154 */`).
   - **Living mod-backport:** Whenever a previously unknown constant (`0xDU`), struct field (`flags_150`), or global (`gMod###_*`) is verified in-game during PC porting, debugging, or modding, write the confirmed name back into `semantic/<Game>/decomp/` headers/source (and `config/symbol_addrs.txt` for globals) so the decomp improves with zero guesswork.
6. **Mandatory Batch & Pre/Post-Export Gate:**
   - Run `python "toolchain/bundled/golem-semantic-scripts/semantic_verify.py" --repo "<decomp_dir>" --strict` after every 5–10 file batch.
   - Require `python "toolchain/bundled/golem-semantic-scripts/semantic_verify.py" --repo "<decomp_dir>" --strict --require-polish` (`lint=0`, `0` unresolved externs, `100%` Clang, `5/5` polish gates) before AND after `.\Golem.exe --export-decomp "<Game>"`.
