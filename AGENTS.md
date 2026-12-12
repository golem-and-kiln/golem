# Golem Semantic Decompilation & PC Port Rules

Read `FOR_AGENTS.md`, `golem_context.json`, and the matching `agent_docs/` guide (`SEMANTIC_WORKFLOW.md` or `PC_PORT_WORKFLOW.md`) before touching any game project.

## Hard Workspace Boundaries
- **Retail ROMs/ISOs are strictly read-only:** never modify, rename, or delete anything in `roms/` or external `rom_source_folders`.
- **Reference Library is strictly read-only:** never modify, rename, or delete anything in `reference_library/` or linked `reference_library[]` folders; use them solely as vanilla upstream references for SDK/struct/port decisions.
- **Truth Oracle is strictly read-only:** never edit `semantic/<Game>/recomp/` or generated recomp C++.
- **Stage work cleanly:** decompilation belongs in `semantic/<Game>/`, native HAL/ports in `pc port/<Game>/`, and never ship retail media in `exports/` or `releases/`.
- **Single Unified PC Port + Tracked `mods/` Folders (Default for Every System):** Every console PC port (`N64`, `PS1`, `PS2`) ships a single unified executable (`out/<Port>.exe`) — do **not** maintain separate Pure Vanilla builds (`<Port>_Vanilla.exe`) or `--vanilla` modes. Once the base port is built, track all gameplay/feature mods done to it inside siloed `<PortRoot>/mods/<folder>/` directories (`mod.json` + optional `overrides/`/`entry_dll`), discovered strictly **A → Z** (`Z_<name>` loads last), registered in Golem's **Mods** section, and exposed in `F1 → Mods` (**Blueprints** on top, **Custom Mods** underneath with checkboxes + reload warning that F5/F9 quick-save states do not transfer) per `agent_docs/PC_PORT_WORKFLOW.md`.
- **Built-In Mouse Menus & Intro Skips (Mandatory for All Games):** Every PC port (`N64`, `PS1`, `PS2`, `PC`) MUST automatically ship with Universal Menu Mouse UX (point-and-click menu hover/confirm/back/wheel across all control profiles, 1-second idle auto-hiding retro pixel cursor, smart relative mouse capture/release, DPI-aware centered `4:3` hitbox projection) AND click/key-to-skip opening logos, intros, Press Start screens, and credits (`FeedIntroKey` modifier/F-key filter, `>= 6`-tick / `>= 200 ms` cooldown, zero accidental mid-level cutscene skips) per `blueprints/universal-menu-mouse-ux.md`.
- **Built-In N64 Controller Pak & Rumble Combo Pak (Mandatory for All N64 Games):** Every N64 PC port MUST automatically wire `ultramodern::input::Pak::ControllerAndRumblePak` on Port 1 and connected pads, persistent `userdata/memcard/controller_pak_p1.pak` via `recomp::register_config_path`, `SDL_INIT_HAPTIC` + `set_rumble` gated by `rumble_enabled`, and `osPfs*` + `osMotor*` shims/compatibility patterns per `blueprints/n64-controller-rumble-pak.md`.
- **Final Post-Vanilla-Smoke-Test Prerequisite Gate:** Immediately after a console PC port (`N64`, `PS1`, `PS2`) passes its vanilla 30-second smoke test, implement and re-verify **every** `blueprints/*.md` tagged `genre: Prerequisite` matching `all` (e.g. `Mouse Menus`) or that console (`Golem Overlay`, plus `N64 Controller & Rumble Combo Pak` on all N64 ports). `PC`-only `Prerequisite` blueprints (`100% Portable PC Game`) are kicked off manually by the user on native PC games.

## Non-Negotiable Semantic Decompilation Anti-Cheat Law

No byte-for-byte instruction matching is required — optimize for genuinely human-readable, idiomatic, typed C99 grounded 1-to-1 in the binary's real symbols and structs. Cheating the verifier or lint gates is strictly forbidden:

1. **Two-Phase Bulk Pipeline (Never Blind Single-Sweep):**
   - **Phase 1 — Struct & Symbol Skeleton:** Scan clusters by overlay, shared globals, or call graph first to build shared typed structs in `decomp/include/types/` and name globals/tables in `decomp/config/symbol_addrs.txt`. Subdivide large subsystems by feature/responsibility (e.g., `menu_layout.c`, `menu_widgets.c`, `menu_input.c`) before lifting.
   - **Phase 2 — Bottom-Up Function Decoding:** Lift callers bottom-up (small leaf functions first) in **5–10 function batches with fresh context per batch** into their feature-named `.c` file so quality never degrades on later files. Never split files into numbered `*_partXX`/`*_chunkXX`/`*_batchXX`/`*_sliceXX` modules or duplicate structs per file (`*Part09*` vs `*Part10*`).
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
