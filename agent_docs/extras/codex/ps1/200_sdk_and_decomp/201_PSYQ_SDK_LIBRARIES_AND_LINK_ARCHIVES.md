---
dewey_code: "201"
game_id: "shared"
shelf_tier: "200"
doc_kind: "sdk_decomp_spec"
domain_id: "ps1_sdk"
title: "201 — Sony Psy-Q SDK Libraries, Link Archives & Relocation-Masked SDK Carving"
summary: "Complete guide to Psy-Q SDK 3.0-4.7 fingerprinting, core libraries (LIBAPI, LIBC/LIBC2, LIBETC, LIBGPU, LIBGS, LIBGTE, LIBCD/LIBDS, LIBSPU/LIBSND, LIBPRESS, LIBPAD, LIBCARD/LIBMCRD, LIBSN), OMF .LIB conversion via psyq-obj-parser, and SDK quarantine."
tags:
  - "PS1"
  - "Psy-Q"
  - "SDK"
  - "LIBGPU"
  - "LIBGTE"
  - "LIBCD"
  - "LIBSPU"
---

# 201 — Sony Psy-Q SDK Libraries, Link Archives & Relocation-Masked SDK Carving

> **Applies To:** Every PlayStation 1 binary built with Sony Psy-Q (`3.0` through `4.7`), SDK library identification in Ghidra/`splat`, and PC HAL surface definition.

---

## Chapter 1 — Fingerprinting the Psy-Q SDK Revision

Retail PS1 executables statically link `.LIB` archives from Sony's **Psy-Q SDK** (`lib/libc.lib`, `lib/libgpu.lib`, etc.). Because `.LIB` internals change subtly between SDK releases (`3.3`, `3.5`, `4.0`, `4.3`, `4.4`, `4.6`, `4.7`), matching or identifying functions requires fingerprinting the exact SDK generation:

1. **String Clues Inside `.rdata` / `.data`:**
   - **Sony RCS `$Id:` strings** inside `LIBGPU`, `LIBGTE`, `LIBGS`, `LIBCD`, `LIBSPU` often embed copyright years (`1994`–`1999`), revision tags, or printf assertions (e.g., `LoadImage: ...`, `ClearOTagR`, `SpuMalloc`, `DsRead`, `PadStartCom`).
   - Run [`utilities/PS1_Intake/ps1_exe_inspector.py`](../../utilities/PS1_Intake/ps1_exe_inspector.py) to dump all detected `$Id:` and library strings immediately at `S0`.
2. **Release Date & API Substitution Signals:**
   - **Pre-1997 (`Psy-Q 3.x`):** Uses `LIBCD` (`CdInit`, `CdRead`, `CdSearchFile`), `InitPad` (`LIBAPI`), and `InitCARD`/`StartCARD` (`LIBCARD`).
   - **1997+ (`Psy-Q 4.0–4.7`):** Introduces `LIBDS` (`DsInit`, `DsRead`), `LIBPAD` (`PadInitDirect`, `PadStartCom` DualShock rumble), `LIBMCRD` (`MemCardInit`, `MemCardReadFile`), `LIBHMD`, and `LIBGS` 1.x/2.x extensions.
3. **BIOS Stubs vs Compiled C Archive Code:**
   - Many functions (`open`, `read`, `memcpy`, `strcpy`, `InitCARD`, `_96_remove`, `FlushCache`, `OpenEvent`) assemble into tiny 2-instruction stubs (`li $t1, <vec>; j 0xA0/0xB0/0xC0`), whereas `LIBGPU`, `LIBGS`, `LIBSPU`, `LIBSND`, `LIBCD`, `LIBGTE`, and **`LIBC2`** are real compiled C/ASM object modules linked at the end of `.text`.

---

## Chapter 2 — Complete Psy-Q `.LIB` Module Map

| Archive | Key Public Symbols | Hardware / Kernel Scope | Decomp & Porting Notes |
| :--- | :--- | :--- | :--- |
| **`LIBAPI.LIB`** | `InitHeap`, `OpenEvent`, `EnableEvent`, `FlushCache`, `InitPad`, `StartPad`, `EnterCriticalSection`, `ChangeClearPad` | Thin `A0h`/`B0h`/`C0h` BIOS wrappers | Recognize 2-instruction `li $t1, id; j 0xA0/B0/C0` pattern instantly. |
| **`LIBC.LIB` vs `LIBC2.LIB`** | `printf`, `sprintf`, `malloc`, `free`, `memcpy`, `memset`, `strcpy`, `rand`, `qsort` | Standard C & heap | **`LIBC`** calls BIOS stubs (`A0h`, zero RAM footprint, quirks in early `malloc`); **`LIBC2`** compiles real C into game `.text` (preferred in late games!). |
| **`LIBSN.LIB`** | `__main`, `_sn_main`, `PCinit`, `PCopen`, `PCread` | SN Systems CRT startup & devkit host PC file I/O | `PCopen`/`PCread` exist on devkit debug paths (`host0:`); stubs remain in many retail games! |
| **`LIBETC.LIB`** | `ResetCallback`, `VSync`, `VSyncCallback`, `StopCallback`, `SetVideoMode`, `GetVideoMode`, `PadRead` | IRQ dispatcher, VSync & PAL/NTSC setup | `ResetCallback()` hooks `IRQ0`–`IRQ10`; check `SetVideoMode(MODE_NTSC/PAL)` early in `main()`. |
| **`LIBGTE.LIB`** | `InitGeom`, `SetGeomOffset`, `SetGeomScreen`, `RotMatrix`, `TransMatrix`, `CompMatrix`, `RotTransPers`, `NormalColorDpq`, `rsin`, `rcos`, `SquareRoot0` | COP2 GTE init, matrices & fixed-point math (`inline_c.h` macros) | `rsin`/`rcos` embed a recognizable `4096`-entry `s16` sine table in `.rdata`/`.data`! |
| **`LIBGPU.LIB`** | `ResetGraph`, `SetDispMask`, `ClearOTag`, `ClearOTagR`, `DrawOTag`, `DrawOTagEnv`, `LoadImage`, `StoreImage`, `MoveImage`, `SetDefDrawEnv`, `SetDefDispEnv`, `DumpDispEnv`, `FntLoad`, `FntPrint` | Low-level GPU, `DMA2`/`DMA6` OT & debug font (`8×8` charset) | **`FntLoad(x,y)` embeds the Psy-Q debug bitmap font**, a universal signature in `.data`! `ClearOTagR` vs `DrawOTag` anchors the entire render loop. |
| **`LIBGS.LIB`** | `GsInitGraph`, `GsInit3D`, `GsSetProjection`, `GsSetRefView2`, `GsSetLightMode`, `GsLinkObject4`, `GsSortObject4`, `GsSortFastSprite`, `GsGetLsMatrix`, `GsDefDispBuff` | High-level 3D scene/TMD/HMD/matrix wrapper over `LIBGPU`+`LIBGTE` | Uses `GsCOORDINATE2` & `GsOT` (**major `LP64`/`long` struct trap on PC ports — see [`305`](../300_formats_and_porting/305_PS1_TO_PC_PORTING_LP64_ALIGNMENT_AND_HAL_ARCHITECTURE.md)!**). |
| **`LIBCD.LIB` / `LIBDS.LIB`** | `CdInit`, `CdRead`, `CdReadSync`, `CdSearchFile`, `CdControl`, `CdReadyCallback`, `DsInit`, `DsRead`, `DsSearchFile` | Raw CD-ROM ISO9660/LBA/XA & sector async reads | Anchor strings `"CdRead"`/`"CD timeout"`, MSF $\leftrightarrow$ LBA conversion, sector callback chain. |
| **`LIBSPU.LIB`** | `SpuInit`, `SpuWrite`, `SpuSetTransferMode`, `SpuMalloc`, `SpuSetVoiceAttr`, `SpuSetKey`, `SpuSetReverb`, `SpuSetReverbModeParam` | Raw 24-voice SPU & 512 KB Sound RAM DMA4 manager | Look for `0x1F801C00` writes and 24-bit voice masks. |
| **`LIBSND.LIB`** | `SsInit`, `SsVabOpenHead`, `SsVabTransBody`, `SsSeqOpen`, `SsSeqPlay`, `SsUtKeyOn` | High-level `.VAB` soundbank & `.SEQ`/`.SEP` MIDI sequencer | Drives Timer 2 / VSync ticks via `SsSeqCalledTbyT`. |
| **`LIBPRESS.LIB`** | `DecDCTReset`, `DecDCTvlc`, `DecDCTin`, `DecDCTout`, `DecDCToutCallback` | `MDEC` FMV VLC Huffman table & DMA0/DMA1 streaming | Anchors all `.STR` FMV players alongside CD streaming. |
| **`LIBPAD.LIB`** | `PadInitDirect`, `PadStartCom`, `PadGetState`, `PadSetAct`, `PadInfoAct` | DualShock analog & rumble `SIO0` state machine | Present in 1997+ titles supporting analog sticks & vibration. |
| **`LIBCARD.LIB` / `LIBMCRD.LIB`** | `InitCARD`, `StartCARD`, `MemCardInit`, `MemCardOpen`, `MemCardReadFile`, `MemCardWriteFile` | Memory Card save slot I/O (`bu00:` / `bu10:`) | Distinguishes legacy event polling vs managed high-level card API. |
| **`LIBMATH.LIB` / `LIBGCC`** | `__mulsf3`, `__addsf3`, `__floatsisf`, `__fixsfsi`, `sin`, `cos`, `pow` | Software IEEE-754 float math + GCC 64-bit helpers (`__divdi3`) | PS1 has **no FPU**, so any float operation pulls in `LIBGCC` soft-float helpers! |

---

## Chapter 3 — Psy-Q `.LIB` Extraction, `psyq-obj-parser` & SDK Quarantine

Never spend human decomp hours rewriting Sony's own `.LIB` object files!

### 1. Psy-Q OMF `.LIB` vs GNU ELF `.o`
Sony distributed Psy-Q `.LIB` files in **PSY-Q Link (`LNK` / OMF-like) binary format** rather than standard GNU `ar` + ELF `.o` objects.
- Use **`psyq-obj-parser`** (or `dumpsx` / `mkpsx` + `mips-psx-elf`) to split a retail Psy-Q `.LIB` into individual member `.OBJ` slices and convert them directly into relocatable **MIPS little-endian ELF `.o` files**.

### 2. Relocation-Masked Byte Matching
When linking converted SDK `.o` objects against a game binary:
- Raw opcode bytes match **100% identically** inside `.text` once you mask out linker-patched relocation fields:
  - **`R_MIPS_26`** (`j` / `jal` target bottom 26 bits)
  - **`R_MIPS_HI16` / `R_MIPS_LO16`** (`lui` / `addiu` / `lw` / `sw` immediate 16-bit symbol address split)
  - **`R_MIPS_GPREL16`** (`$gp`-relative small-data offsets into `.sdata` / `.sbss`, dependent on project global layout and `-G8` vs `-G0`!)
- Notice `-G` mismatch pitfall: if the game was linked with `-G0` (typical in overlays) or `-G8` (typical in main EXE), SDK `.LIB` builds (`LIBGPU.LIB` vs `LIBC2.LIB`) may place internal globals in `.sdata`/`.sbss` differently; inspect `$gp` usage (`lw $v0, imm($gp)`) vs `lui/lw` pairs to identify which `.LIB` build flag was used!

### 3. Quarantining SDK vs Studio Code
1. Group matched Psy-Q objects cleanly in `splat` as `asm` / `lib` segments or under `src/psyq/` / `include/psyq/`, leaving `src/` strictly for studio engine code.
2. On native PC ports (`S5`), replace the entire `LIBAPI`/`LIBGPU`/`LIBGTE`/`LIBCD`/`LIBSPU` surface cleanly at the **`PsyCross` / HAL boundary** rather than porting hardware-coupled Sony `.LIB` internals!
