# 302 — `N64Recomp` MIPS Fallthroughs, Multi-Entry ASM & Jump Tables

> **Shelf:** N64 Microcodes & Porting (`300_microcodes_and_porting`)  
> **Proven On:** *Jet Force Gemini (U) [!]* (`recomp/generate_port_recomp.py`, `funcs_14.c`, `funcs_24.c`)

---

## 1. Silent MIPS Fallthrough Functions (The 45° Shear Trap)

### Why This Happens
Hand-written assembly or space-optimized C functions in N64 ROMs frequently end **without** a `jr $ra`, `j`, or unconditional branch `b` — falling directly through into the first instruction of the next function in `.text`.  
`N64Recomp` compiles each symbol in `port_symbols.toml` into an independent C function ending in `;}`, silently dropping execution before entering the continuation function.

### Real Case Study: Rareware Trigonometry (`funcs_14.c`)
In *Jet Force Gemini*, three 1-instruction wrapper functions fall directly into the following sine lookup:
- `mathCosInterp` (`0x80049608`: `addiu $a0, $a0, 0x4000`) -> falls through to `mathSinInterp` (`0x8004960C`)
- `mathCos` (`0x80049668`: `addiu $a0, $a0, 0x4000`) -> falls through to `mathSin` (`0x8004966C`)
- `Cosf` (`0x80049C30`: `addiu $a0, $a0, 0x4000`) -> falls through to `Sinf` (`0x80049C34`)

Because `Cosf` only updated `ctx->r4 = ADD32(ctx->r4, 0X4000);` and returned without calling `Sinf(rdram, ctx);`:
- Every `Cosf(...)` call in `guPerspectiveF`, `matrix_XYZ_YPR`, and `matrix_SCL_RPY_XYZ` returned the **stale value left in `$f0` by the immediately preceding `Sinf(...)` call**!
- With `cos(θ) == sin(θ)` along matrix axes, every rotation and view matrix became a degenerate **45-degree diagonal shear**.

### Automated Detection Rule
After running `N64Recomp`, scan every generated function's MIPS instruction stream (`// 0xXXXXXXXX: mnem ...` comments in `funcs_*.c`):
1. Sort instructions by address and strip trailing `nop` alignment padding **unless** the preceding instruction is a branch/jump (delay slot).
2. Verify the final control instruction (`last` or `last - 4` if delay slot) is an unconditional transfer (`jr`, `j`, `b`, `break`, `syscall`, or `beq $zero, $zero` / `bgez $zero`).
3. Any function failing (2) falls through into the next adjacent address and **must** call the next function explicitly at its exit.

---

## 2. Persisting Fallthrough Fixes Across Regeneration

Use **both** layers in `recomp/generate_port_recomp.py` so future symbol/toml regenerations never re-introduce broken fallthroughs:
1. **`[[patches.hook]]`** on single-instruction wrappers where hooking `before_vram` cleanly replaces the body (`N64Recomp` injects before execution; follow with explicit `return;`).
2. **Idempotent post-pass (`--patch-fallthroughs`)** checking generated `funcs_*.c` bodies (especially multi-block functions like `gen_anim_data_single` where control flows out of a loop backedge into `gen_anim_data_epilogue`).

---

## 3. Multi-Entry Hand-Written ASM & 1-Entry Jump Tables (`gen_anim_data`)

### Pattern
Hand-written bone/animation routines (such as JFG's `0x80073E80..0x80074E50`) often contain multiple entry points called from C (`gen_anim_data`, `osInternal_helper_1`, `osInternal_helper_2`, `gen_anim_data_single`, `gen_anim_data_epilogue`) that jump or fall through between one another, plus a compiler-emitted switch jump table whose dispatch target is only 1 active case:
1. **Split at true control-flow boundaries** in `port_symbols.toml` (not arbitrary mid-loop offsets) and compile all entries natively instead of stubbing them in `ignored` (stubbing skeletal bone evaluation collapses animated characters cleanly onto origin/garbage transforms).
2. **Trace internal jump tables** in `.rodata` (e.g., `0x800A7478[1] = 0x80074E34`, with `sll $s3, $s3, 2; lw $s1, ...; jr $s1`): replace `jr $s1` via `[[patches.instruction]]` in `port_recomp.toml` with a direct branch/jump (`beq $s3, $at, 0x80074E34; nop; j 0x80074DA8; nop`) when `N64Recomp` does not auto-recover a cross-boundary `jr $reg` table.
3. **Wire fallthrough boundaries** between split symbols (`gen_anim_data_single` -> `gen_anim_data_epilogue(rdram, ctx);`).

---

## 4. Sibling-Overlay Jump Tables, TLB Overlays & Bulk Semantic Lifting Lessons

- **Sibling-Overlay `.rodata` Jump Table Resolution (`007 TWINE`):** When multiple overlays share the same VRAM base (e.g., `.ovl_02_0E6CC0` sharing `0x80117740`), verify `N64Recomp` (`toolchain/n64/n64recomp/src/analysis.cpp`) resolves `.rodata` jump tables against the active overlay section rather than reading another sibling overlay's table.
- **Overlapping Overlay Unloading & TLB Delta-Writeback (`Castlevania LoD` / `Armorines`):** Unload non-`.main` / overlapping VRAM overlays cleanly on state resets and QuickLoad restores (`unload_overlays_in_range`), and preserve hardware TLB writeback mappings across `osMapTLB` / `osUnmapTLB` overlay transitions.
- **Mislabeled SDK Symbols & Clipped Ignored Functions (`Castlevania LoD`):** Never ignore mid-stream SDK allocators (`alSynAllocParam` ignored as `cvl_osPopReadyThread_ignore`) or misname `alSynAddPlayer` (`osGetIntMask`) without checking disassembly — misrouting either leaves `syn->head` null or crashes inside `alAudioFrame`.
- **High-Throughput Bulk Semantic Decomp Rules (`Castlevania` / `Body Harvest` / `Armorines`):**
  - Pre-sort large subsystems by feature/responsibility (`*_core.c`, `*_render.c`, `*_input.c`) before lifting; never split modules into numbered `_partXX`/`_chunkXX`/`_sliceXX` slices or duplicate per-part structs (`semantic_verify.py` `part-filename` gate).
  - Pack **self-contained shard bundles** (inline MIPS asm + `m2c` draft + callee/global signatures + cross-segment ROM data table dumps) so lifting subagents finish cleanly in ~28 steps with minimal retries.
  - Keep automated ABI inference (`infer_mips_abi.py`) guarded on delay-slot returns, indexed `addu` pointer provenance, `mtc1`/`cvt.[sd].w` integer protection (don't mistype integers as `f32`), and cross-segment `D_XXXXXXXX` `jalr $t9` resolution.
