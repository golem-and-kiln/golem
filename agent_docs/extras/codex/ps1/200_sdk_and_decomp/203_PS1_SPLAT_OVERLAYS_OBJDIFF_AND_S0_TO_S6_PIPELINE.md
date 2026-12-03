---
dewey_code: "203"
game_id: "shared"
shelf_tier: "200"
doc_kind: "sdk_decomp_spec"
domain_id: "ps1_decomp"
title: "203 — splat Binary Splitting, Fixed-Address Overlays, objdiff & S0-S6 Workflow"
summary: "Complete PS1 splat YAML configuration (platform psx, gp_value, multi-overlay binaries, undefined_funcs_auto, INCLUDE_ASM), Ninja + maspsx + objdiff incremental verification, m2c drafting rules, and mkpsxiso bit-exact rebuilds."
tags:
  - "PS1"
  - "splat"
  - "objdiff"
  - "Overlays"
  - "S0-S6"
  - "Decompilation"
---

# 203 — `splat` Binary Splitting, Fixed-Address Overlays, `objdiff` & `S0`–`S6` Workflow

> **Applies To:** Configuring and maintaining byte-matching PS1 decompilation repositories from `S0` through `S4`.

---

## Chapter 1 — `splat` Configuration for `PS-X EXE` & Multi-Overlay Games

**`splat`** (`ethteck/splat`, `platform: psx`) slices any raw binary (boot `PS-X EXE` or fixed-address `.BIN` overlay) into assemblable `.s` chunks, decompiled `.c` compilation units, `.data`/`.rodata` files, and a GNU `ld` linker script so a matching project compiles even when only 1% of functions are decompiled!

### Canonical `PS-X EXE` `splat` Header Anatomy (`file_offset: 0x800`)
Because every `PS-X EXE` starts with a **`2,048`-byte (`0x800`) header**, the ROM offset of VRAM `t_addr` (`0x80010000`) begins at file offset `0x800` (`base_address = 0x80010000 - 0x800 = 0x8000F800` relative math, expressed via `vram_start` and `subsegments`):

```yaml
sha1: <retail_exe_sha1>
options:
  basename: SLUS_007.07
  target_path: rom/SLUS_007.07
  base_path: .
  platform: psx
  compiler: GCC
  gp_value: 0x8009ABCD          # Exact gp0 from 0x14 in PS-X EXE header!
  ld_script_path: configs/USA/SLUS_007.07.ld
  symbol_addrs_path: configs/USA/sym.main.txt
  undefined_funcs_auto_path: configs/USA/undefined_funcs_auto.main.txt
  undefined_syms_auto_path: configs/USA/undefined_syms_auto.main.txt
  asm_path: asm/main
  src_path: src/main
  asset_path: assets/main
  o_as_suffix: True
  use_legacy_include_asm: False
  migrate_rodata_to_functions: True   # Pulls jumptables/strings inline if needed for C migration

segments:
  - name: header
    type: header
    start: 0x0
  - name: main
    type: code
    start: 0x800
    vram: 0x80010000
    bss_size: 0x1A400            # Check retail RAM footprint / clearing loop!
    subsegments:
      - [0x800, text]            # Assembly until split into [0x800, c, main_init], [0x..., c, filetable]
      - [0x58000, rodata]
      - [0x5C000, data]
      - [0x78000, sdata]
      - { start: 0x79000, type: sbss, vram: 0x80088800 }
      - { start: 0x79000, type: bss,  vram: 0x80089000 }
```

### Multi-Overlay YAML Setup (`BODYPROG.BIN`, `MAP0_S00.BIN`, etc.)
- Each PS1 overlay runs at a fixed `vram` load base (e.g., `0x80024000` for core engine, `0x800C0000` for area maps) and has **no `0x800` EXE header** (`start: 0x0` in decrypted binary!).
- Run a **separate `splat` config YAML per overlay** plus a shared **`lib_externs.ld` / `sym.main.txt`** exporting resident `MAIN` + Psy-Q addresses (`DrawOTag = 0x800...;`, `g_SysWork = 0x800...;`) so overlays link cleanly against fixed RAM addresses while compiling with `-G0`!

---

## Chapter 2 — Non-Matching Hybrid Build via `INCLUDE_ASM` & `m2c` Drafting

1. **`INCLUDE_ASM` Function-by-Function Migration:**
   - Replace individual `func_XXXXXXXX` stubs inside a `.c` TU using **`INCLUDE_ASM("asm/...", func_XXXXXXXX);`**!
   - `INCLUDE_ASM` lets you decompile **one function at a time** out of a 50-function `.c` file while the remaining 49 functions assemble verbatim from `splat`'s `.s` slices and still produce a **100% byte-matching `.EXE`/`.BIN`**!
2. **`SKIP_ASM` / `NON_MATCHING` Guarding (Native PC Port Bridge!):**
   - Wrap functionally-equivalent (non-byte-matching) or PC-ported overrides with `#ifdef NON_MATCHING` / `#ifdef SKIP_ASM` so the matching PS1 SHA-1 build stays green while `x86_64` PC builds evolve cleanly in parallel!
3. **`m2c` Quick Drafts (Never Final Code):**
   - Run `m2c --target mipsel-gcc-c --context ctx.c asm/.../func_XXXXXXXX.s` to inspect control flow (`if/else/while`) and stack layout quickly, then immediately refactor into clean human-readable C (never paste raw `m2c` identifiers `arg0`/`var_v0`/`phi_s0` into committed `.c` files!).

---

## Chapter 3 — `ninja` + `objdiff` + Retail Re-Encryption Verification Loop

1. **Differential Object Checking (`objdiff` + `objdiff_generate.py`):**
   - Generate `objdiff.json` from `build.ninja` so `objdiff` compiles target (vanilla `.s` $\rightarrow$ `.o`) vs base (decompiled `.c` $\rightarrow$ `.o`) automatically on every file save (`Cmd+S` / `Ctrl+S`), highlighting exact instruction, relocation, and `$gp` diffs in milliseconds.
   - Located locally at [`PC Games/utilities/bin/psx_tools/objdiff/`](../../../PC%20Games/utilities/bin/psx_tools/objdiff/).
2. **Retail Postbuild + Disc Re-Pack Verification:**
   - **Postbuild Re-Encryption:** If the game encrypts overlays on disc (e.g., *Silent Hill* LCG XOR over `BODYPROG.BIN` and `B_KONAMI.BIN`), run the postbuild encryptor before comparing SHA-1/SHA-256 against the retail file.
   - **Full ISO/BIN Parity:** Use `insertovl.py` / `mkpsxiso.exe` (`PC Games/utilities/bin/psx_tools/psxiso/`) to rebuild the `.bin` image whenever binary sizes change on modded builds, or assert exact `sha256sum` parity on matching builds!
