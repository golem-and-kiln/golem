---
dewey_code: "305"
game_id: "shared"
shelf_tier: "300"
doc_kind: "format_and_porting_spec"
domain_id: "ps1_porting"
title: "305 — PS1 to 64-Bit Native PC Porting: LP64 Traps, PsyCross HAL, Alignment & Overlays"
summary: "Essential engineering rules for compiling decompiled PS1 C natively on 64-bit Windows (LLP64) & Linux (LP64): PsyCross HAL architecture, long->int32 ABI traps (GsCOORDINATE2), P_TAG 24-bit pointer packing, -fno-strict-aliasing -fwrapv, and native overlay DLLs."
tags:
  - "PS1"
  - "PC-Port"
  - "PsyCross"
  - "LP64"
  - "Alignment"
  - "HAL"
---

# 305 — PS1 to 64-Bit Native PC Porting: `LP64` Traps, `PsyCross` HAL, Alignment & Overlays

> **Applies To:** `S5` native compilation of decompiled PS1 C source onto 64-bit Windows (`x86_64`), Linux (`LP64`), macOS, or Steam Deck.

---

## Chapter 1 — The Hardware Abstraction Layer (`PsyCross` / `Psy-X` vs Custom HAL)

Instead of simulating MIPS R3000A instructions on a 64-bit host, a native PS1 PC port compiles the game's clean decompiled C directly for `x86_64` and links against a **Psy-Q Hardware Abstraction Layer (`PsyCross` / `Psy-X`)**:

```text
Game C (Decompiled Engine + Overlays)
   └── Calls Sony Psy-Q APIs + inline GTE macros
         └── PsyCross / Custom HAL
               ├── GTE (COP2): C/SSE emulation + PGXP float shadow store
               ├── GPU / GS: OpenGL 3.3+ / Vulkan / D3D11 + 1 MB Virtual VRAM mirror
               ├── SPU Audio: OpenAL / SDL audio 24-voice ADPCM + Reverb
               ├── Pad / MemCard: SDL2 Gamepad + KB/Mouse + local save files
               └── CD-ROM / FS: BIN/CUE sector reader + loose-file override hook
```

- **Custom GTE Macro Header (`gpu_gte_pc.h`):** Original PS1 sources embed raw `__asm__ volatile("cop2 ...")` strings. On PC, redefine those macros cleanly onto `MTC2`/`CTC2`/`MFC2`/`CFC2` C calls—**guarding unsigned zero-extension**! Example verified in *Silent Hill*: `gte_SetLightSVector` uses MIPS `lhu` on `_sv->vz` (`(unsigned int)(unsigned short)_sv->vz`), because sign-extending negative `vz` would accidentally overwrite `L21` in `CTC2(..., 9)`!

---

## Chapter 2 — Fatal 32-Bit $\rightarrow$ 64-Bit ABI Traps (`long`, Struct Padding & Pointer Width)

On PS1 (`MIPS O32`), `int == long == void * == 4 bytes`. On modern 64-bit hosts, **three bugs destroy ported games silently**:

### 1. The `LLP64` (Windows) vs `LP64` (Linux / macOS) `long` Trap (`GsCOORDINATE2`)
- **Rule:** On Win64 (`LLP64`), `sizeof(long) == 4`; on Linux/macOS x64 (`LP64`), **`sizeof(long) == 8`**!
- **Real Bug Case (*Silent Hill* `libgs.h:60-85`):** `GsCOORDINATE2` originally declared `unsigned long flg;` right before `MATRIX coord;`. On PS1 and Windows (`4 B`), `coord` sits at offset `+4`, which engine code reads via `(s32 *)coords + 1`. On Linux `LP64`, `unsigned long flg` expanded to **8 bytes**, shifting `coord` to offset `+8` and causing *Air Screamer* enemies to render invisible!
- **Fix:** Replace `long` / `unsigned long` in ALL PSX/Psy-Q structs (`GsCOORDINATE2`, `MATRIX`, `SVECTOR`, `VECTOR`, `P_TAG` aliases, fixed-point tables) with explicit fixed-width `int` / `s32` / `u32`, and lock critical offsets at compile time with **`_Static_assert(offsetof(GsCOORDINATE2, coord) == 4, ...)`**!

### 2. Disk/Memory-Mapped File Pointers & Offset Fixups (`.ANM` / `.ILM` / `.TMD` / Heaps)
- PS1 binary files baked in RAM or loaded from CD frequently embed 4-byte RAM addresses (`0x80xxxxxx`) or `u32` offsets patched in-place upon load!
- On a 64-bit host, a pointer slot inside a file-loaded C struct is **8 bytes**, breaking `sizeof(struct)` and corrupting pointer fixup arithmetic (`*ptr += (uintptr_t)base`)!
- **Solutions (Pick Consistently Per Subsystem):**
  1. Convert loaded file structs cleanly to separate 32-bit disk-format structs (`_Disk` / `u32 offset` helpers) + unpacked 64-bit runtime structs, OR
  2. Route 32-bit guest pointer tables through a bounded virtual 32-bit arena (`u32` handle $\leftrightarrow$ `host_ptr`) like `holyland`'s `EEWord`, OR replace file-offset tables cleanly at asset load time.

### 3. `P_TAG` Ordering Table `addr` Field (`24-bit` Physical Address Packing!)
- On real PS1 (`SetOTag` / `AddPrim` / `CatPrim`), `P_TAG.addr` is **24 bits (`0x000000..0xFFFFFF`)** because all RAM lives inside `0x80000000..0x801FFFFF`!
- A 64-bit host heap/stack primitive address (`0x0000024B9A102340`) **CANNOT fit in 24 bits!**
- **Fix (`PsyCross`):** Inside PC HAL builds, replace hardware `P_TAG` / `u_long ot[]` with `uintptr_t`-wide `OT_TAG` handles or `PsyCross` internal linked descriptors (`ADDR` LUT / wide `next` pointer + `addr` token) so `addPrim` / `DrawOTag` work seamlessly regardless of 48-bit ASLR heap addresses!

---

## Chapter 3 — Compiler Safety Flags, BSS Over-Reads & Overlays on PC

### 1. Required Modern GCC / Clang Flags (`-fno-strict-aliasing -fwrapv`)
Decompiled 1990s PS1 C relies heavily on type-punning (`*(u32 *)&vec->vx`), signed two's-complement wraparound (`s16`/`s32` fixed-point shifts on negative values), and contiguous linker `.bss` variables:
- **ALWAYS pass `-fno-strict-aliasing` and `-fwrapv`** when compiling decompiled PS1 code with modern GCC/Clang! Without them, `-O2`/`-O3` optimizes away type-punned packed GTE writes (`*(u32 *)&_sv->vx`) or breaks signed fixed-point overflow!
- **BSS Contiguity Audits:** Vintage linkers packed consecutive static globals deterministically in `.bss`; some PS1 loops accidentally read 1 slot past an array end into the adjacent variable. Always add explicit bounds/trailing sentinel fields (`+1` element) when ASan (`-fsanitize=address`) catches benign original OOB reads!

### 2. Compiling PS1 Overlays for PC (`Dynamic DLLs` vs `SH_STATIC_MAPS` Symbol Prefixing)
When a game has dozens of stage overlays (`MAP0_S00.BIN`..`MAP7_S03.BIN` all defining identically named global symbols like `Map_Update` or `g_MapOverlayHeader`), PC ports have two clean patterns (both used in *Silent Hill PC* `map_overlay_loader.c`):
1. **Dynamic Loadable Shared Libraries (`maps/*.dll` / `.so` / `.dylib`):** Compile each overlay as its own shared library against an import library / symbol table of core engine exports and swap via `LoadLibraryW` / `dlopen`. Keep `<windows.h>` cleanly isolated in `dll_loader.c` because Win32 `RECT`/`SMALL_RECT`/`BOOL` collide brutally with Psy-Q headers!
2. **All-In-One Static Linking (`SH_STATIC_MAPS`):** Prefix every per-overlay exported symbol (`<map>_<sym>`) via build script and look up headers in a static registry (`MapStatic_Find(mapName)`) for single-binary portability (web/macOS/static builds).

### 3. Clean Host Asset Overrides & 100% Portable `User Data/`
- Wrap CD sector / file reads (`CdRead`, custom `Fs_ReadQueue`) with a loose-file override check (`Pc_LooseFOpen` searching `gamedata/` or `mods/`) **before** reading disc `.BIN` sectors, and redirect 100% of saves, `config.cfg`, quick slots, and logs exclusively into `User Data/` (never `%APPDATA%` or `Documents`).
