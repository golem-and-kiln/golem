---
dewey_code: "204"
game_id: "shared"
shelf_tier: "200"
doc_kind: "sdk_decomp_spec"
domain_id: "ps1_decomp"
title: "204 — PS1 Ghidra RE, Emulator Debugging, Earn-the-Name & 15-Rule Readability Filter"
summary: "Ghidra 12.2 MIPS:LE:32 PS1 setup (ghidra_psx_ldr, scratchpad/IO memory blocks, overlay blocks, Psy-Q FIDBs), DuckStation/PCSX-Redux live debugging workflows, TU live-range carving, Earn-the-Name symbol law, and the 15-rule readability filter."
tags:
  - "PS1"
  - "Ghidra"
  - "Debugger"
  - "PCSX-Redux"
  - "DuckStation"
  - "15-Rule-Filter"
  - "Earn-the-Name"
---

# 204 — PS1 Ghidra RE, Emulator Debugging, `Earn the Name` & 15-Rule Readability Filter

> **Applies To:** `S2`–`S4` static/dynamic reverse engineering, symbol/struct recovery, and maintaining clean human-readable decompilation trees.

---

## Chapter 1 — Ghidra 12.2 (`PC Games/utilities/bin/ghidra/`) PS1 Setup

1. **Architecture & Loader:**
   - Select processor **`MIPS:LE:32:default`** (MIPS I/32 little-endian).
   - Install/use **`ghidra_psx_ldr`** whenever importing raw `PS-X EXE` files so `0x800` header stripping, `t_addr`, Scratchpad (`0x1F800000`), and I/O ports (`0x1F801000..0x1F802FFF`) map automatically.
2. **Importing Decrypted Overlays Safely:**
   - Do **not** squash `MAIN` and multiple mutually-exclusive stage overlays (`MAP0_S00.BIN`, `MAP1_S00.BIN` all linked at `0x800C0000`) into the same flat byte block!
   - Use **Memory Map $\rightarrow$ Overlay Blocks** (`0x800C0000`) per overlay binary in Ghidra, OR keep one `.gpr` project file with shared Psy-Q / `BODYPROG` C types parsed (`File -> Parse C Source...` on sanitized Psy-Q headers!) so `GsCOORDINATE2`, `SVECTOR`, `MATRIX`, `POLY_GT4`, and `GsOT` propagate cleanly across every overlay!
3. **Resolving `$gp` Globals in Ghidra (`gp` Register Value):**
   - Set Ghidra's **Program Context $\rightarrow$ `gp` register** across the entire main binary's `.text` range to exact `gp0` (`0x14` in `PS-X EXE` header). Once `gp` is pinned, Ghidra immediately resolves every `lw $v0, -0x7F10($gp)` into direct `.sdata`/`.sbss` cross-references instead of broken unknown offsets!
   - **Rule for Overlays (`-G0`):** If overlays also borrow main EXE's `$gp` read-only globals (`extern` structs), confirm whether `gp` stays valid inside overlays before setting context `gp`.

---

## Chapter 2 — Dynamic RE via DuckStation, PCSX-Redux & NO$PSX

Static disassembly alone obscures runtime tables, XOR decryption, and dynamic heaps:

- **Bypassing Encrypted/Compressed Binaries (10 Seconds):** Boot the game in **PCSX-Redux** or **DuckStation** to the title screen or stage, then dump **2 MB Main RAM** (`0x80000000..0x801FFFFF`). You instantly obtain post-decryption, post-decompression RAM images of the resident engine + active overlay!
- **Finding Engine State Without Guessing:**
  1. **Camera / Player Coords:** Pause near a corner, change player world angle/position by walking 1 step, search `s32` / `s16` changed values in emulator memory search (`Q12` coords typically jump by `0x40..0x200` per frame!).
  2. **Watchpoints on Input & Drawing:** Put a **read watchpoint** on the pad buffer populated by `PadRead` / `InitPad` (immediately jumps to `Player_ReadInput`!) or a **write watchpoint** on the GPU `DrawOTag` pointer / `ClearOTagR` OT array to trace the render pipeline backward from `DrawSync`!
  3. **VRAM / CLUT Viewer:** Inspect active textures `(tpage X*64, Y*256)` and `clut` rows live in PCSX-Redux/DuckStation VRAM Viewer to deduce `.TIM` / `.TMD` asset bindings and `ABR` transparency bugs on real primitives!
  4. **CD-ROM Read Logging:** Enable CD sector/BIOS TTY tracing in **NO$PSX** or PCSX-Redux to log the exact LBA + size + RAM destination (`0x80xxxxxx`) of every streaming overlay and asset read!

---

## Chapter 3 — Recovering Translation Units Without a Link Map (`tu_scan` Method)

Retail PS1 executables omit `.map` symbol files, yet C compilation leaves unmistakable **translation-unit (`.c`) boundaries** in section layout:
1. **File-Static `.sdata` / `.sbss` / `.bss` Spans:** Statics declared in `fileA.c` cluster contiguously in `.sbss`/`.bss` and are referenced *only* by functions `[F_start .. F_end]` in `.text`. Overlapping live spans glue intervening functions into the same `.c` TU!
2. **Literal `.rodata` & `.rdata` Pools:** Duplicate identical string literals (`"error"`, `"%02d:%02d"`) or `switch` jump tables indicate a TU boundary (`must_cut`) when string-dedup fails across files, while shared float/double `libgcc` constants or vertex LUTs link functions inside one TU.
3. **`$s`-Register / Section-Switch Signatures:** Check `0x00` zero-padding bytes (`nop` padding) or `.text` 8/16-byte alignment gaps between functions—PSX `.o` links align sections to 4 or 8 bytes depending on `-O` flags.

---

## Chapter 4 — "Earn the Name" Symbol Law & 15-Rule Readability Filter

Inherited cleanly from [`PlayStation 2/docs/SUCCESSFUL_DECOMP_AND_RENDERING_PLAYBOOK.md`](../../../PlayStation%202/docs/SUCCESSFUL_DECOMP_AND_RENDERING_PLAYBOOK.md) (`kfiv-decomp` standard):

### 1. "Earn the Name" Hygiene
- Keep `func_XXXXXXXX` / `D_XXXXXXXX` placeholders until purpose is **proven** by callers, strings, struct fields, or live watchpoints—never commit speculative guesses like `MaybePhysicsUpdate`!
- Promote verified functions to **`Module_Verb`** (`Player_UpdateAim`, `Camera_ClipAgainstWall`, `Gfx_SubmitWorldTmd`) in ascending address order inside `symbol_addrs.txt`.
- Variables/fields: `snake_case`; Types/structs: `PascalCase` (or Psy-Q typedefs); Constants/bitflags: `UPPER_CASE`.

### 2. The 15 Anti-Machine-Output Rules for Every Decompiled `.c` / `.h`
Never leave raw `m2c` or Ghidra output in finished files:
1. No `m2c` names (`arg0`, `temp_a0`, `var_v0`, `phi_s1`, `sp10`).
2. Use canonical fixed-width types (`u8`, `s8`, `u16`, `s16`, `u32`, `s32`, `u64`, `s64`, `q12`)—never ambiguous `unsigned` / `long` (critical for 64-bit PC porting!).
3. Descriptive names (no `tmp`, `val`, `ret`, `ptr`, `cnt` except `i,j,k,n,x,y,z,w`).
4. Unknown struct fields strictly `unkXX`; unused alignment padding `padXX`.
5. No permuter leftovers (`new_var`, `dummy`).
6. No local `struct Foo { ... };` inside `.c`—place shared structs in module `.h` headers.
7. No vague typedefs (`Obj`, `Ctl`, `Data`, `Work`, `Unk`).
8. **Zero raw offset pointer casts** (`*(s16 *)((u8 *)p + 0x24)`)—define and use typed struct fields!
9. No local MMIO `#define`s inside `.c`—import shared hardware headers.
10. Use idiomatic C compound operators (`x += y;`, `flags |= FLAG_AIM;`).
11. Include `"common.h"` / module header cleanly first (`NULL`, `TRUE`/`FALSE`, `ABS`, fixed types).
12. Exact prototype agreement between `.h` declarations and `.c` definitions.
13. Delete pasted `decomp.me` boilerplate preambles.
14. No magic raw RAM hex literals (`*(u32 *)0x800A1234`)—register symbols cleanly in `symbol_addrs.txt`.
15. No conflicting `extern` declarations across TUs; name bitflags instead of magic masks where known (`& ~0xFF`/`0xFFFF` masking exempt).

> **The `// match:` Suppression Rule:** Whenever vintage `cc1psx` forces an odd C expression solely to achieve a byte match (e.g., `(u8)slot->type < 5`, `(s8)flag >= 0`, `do { ... } while (0)`), add a crisp one-line `// match: <why>` comment so future PC porters know not to break matching behavior carelessly!
