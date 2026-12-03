---
dewey_code: "340"
game_id: "shared"
shelf_tier: "300"
doc_kind: "engine_spec"
domain_id: "ps2_kf4_engine"
title: "340 — FromSoftware PlayStation 2 Unified Engine, Sector Archive & Dual-Path GS/VU1 Specification"
summary: "Cross-catalog FromSoftware PS2 engine specification (2000-2005: Eternal Ring, King's Field IV, Shadow Tower Abyss, Armored Core 2/3/Last Raven, Kuon, Echo Night: Beyond): $gp state anchors, 0x40-TOC .DAT sector archives, u32[0]==size self-describing containers, .prm parameter sheets, Shift-JIS .ini reflection, resident .vudata VU1 shaders, and FSIOPSND.IRX audio."
tags:
  - "FromSoftware"
  - "PS2"
  - "2001"
  - "2002"
  - "MIPS-R5900"
  - "FromSoftware-KF4-Engine"
  - "PS2Recomp"
  - "#sector-aligned-iso-stream"
  - "#gp-relative-globals"
  - "#iop-custom-irx-audio"
  - "#dmac-vif1-vu1-gif"
---

# 340 — FromSoftware PlayStation 2 Unified Engine, Sector Archive & Dual-Path GS/VU1 Specification

## Chapter 1 — Cross-Title Studio Engine Lineage (`2000–2005`)

FromSoftware's PlayStation 2 catalog (`Eternal Ring`, `King's Field IV: The Ancient City`, `Shadow Tower Abyss`, `Armored Core 2 / 3 / Silent Line / Nexus / Last Raven`, `Echo Night: Beyond`, `Kuon`) shares a common Emotion Engine (`R5900` + `VU0`/`VU1` + `GS`) and I/O Processor (`IOP` + `SPU2`) core framework:

1. **`$gp`-Centric Monolithic EE ELF:** A single stripped `~3.0–4.2 MB` R5900 executable (`SLES_509.20` = `3,480,188 B`, `$gp = 0x00453870`) addressing `2,300+` scalar/pointer state latches via signed 16-bit displacements `offset($gp)` alongside static `.bss`/`.data` object pools (`g_ActiveMapSlotTable`, `g_MapObjectInstancePool`, `g_MonsterNpcEntityPool`, `g_KF4PlayerCharData`).
2. **Sector-Aligned Master Archives (`DATA/*.DAT` / `*.BIN` / `BND2`):** Eliminates slow ISO9660 directory walks during gameplay by packing thousands of sub-assets (`2,001` entries in `KF4_ENG.DAT`) behind a `2048`-byte sector-aligned TOC (`0x40`-byte header + `N * 0x40`-byte `KF4DatTocEntry` descriptors).
3. **Self-Describing Sub-Containers (`u32[0] == total_byte_size`):** `.map`, `.chr`, `.arm`, `.mod`, `.omd`, `.tx2`, `.tm2`, and `.tmx` files begin with their exact byte length at `+0x00` followed by relative chunk offsets fixed up in-place upon `sceCdRead` completion, embedding pre-built `VIF1` `UNPACK` + `MSCAL` geometry streams and `DMA_GIF` `IMAGE` texture transfer chains.
4. **Table-Driven `.prm` Balance Sheets & Shift-JIS `.ini` Reflection:** Binary `.prm` parameter tables (direct ancestor of *Demon's Souls* / *Dark Souls* `ParamDef`) govern weapons, spells, stamina, shops, and enemy `6-slot` attack windows (`3 x 0x88` B melee + `3 x 0x1C` B ranged), paired with Shift-JIS `.ini` reflection tables (`29` `{key_va, setter_va}` pairs at `0x0044CE10` in KF4).

---

## Chapter 2 — Resident `.vudata` VU1 Microprograms & Dual-Path GS Rendering

Across FromSoftware's PS2 titles, 3D world/character rendering (`PATH1`) and 2D UI / menu-item rendering (`PATH3`) split cleanly:

- **Boot-Time Resident VU1 Upload (`CHCR.TTE = 1`, `0x145`):** Rather than swapping VU1 microcode mid-frame, boot initialization (`KF4Renderer::UploadAllResidentVU1Microprograms` @ `0x001083C0`) uploads 5 shaders from `.vudata` (`0x00441CB0..0x00443D70`) into `VU1` Micro Memory (`0x0000` Static Map+Fog, `0x13B0` Pass-Through State Kick, `0x1400` Skinned `.chr`/`.arm`, `0x2D00` FX/Translucent, `0x3800` Specular/Env). Per-frame `VIF1` chains select shaders purely via `MSCAL` word offsets.
- **`GS_REG_FINISH` (`0x61`) Synchronization:** Per-frame double-buffered `DMA_VIF1` command rings (`$gp - 0x63A8`) close with `FLUSHA` + `DIRECT(2)` `GS_REG_FINISH` + `DMA END` (`0x00108698`), synchronized via `D1_CHCR.STR`, `sceGsSyncPath(0,0)`, and `GS_CSR.FINISH` (`0x001087B0`).
- **Soft-VU0 `PATH3` Menu Meshes & 16 KB Scratchpad Ping-Pong:** Inventory 3D `.mod` items transform on the EE CPU via `COP2` (`vftoi4.xyzw`) while 2D HUD, Automap, and proportional fonts stream from `SPRAM` (`D2_MADR | 0x80000000`).
- **4 MB GS VRAM Partitioning (`512x512` `PSMZ32`):** Active 3D dungeon gameplay uses `512x512` `PSMCT32` + `PSMZ32` (`FBW = 8`) framebuffers (`0x00438E60..0x004394F0`) to preserve full **32-bit Z precision** while leaving `1.0 MB` of VRAM for `.tx2` textures.

---

## Chapter 3 — Custom IOP Audio (`FSIOPSND.IRX`) & Recompiler / Native-Port Rules

- **`FSIOPSND.IRX` + Sony `SCEI` Soundbanks (`.hd`/`.bd`/`.sq`) + `.ADS` Streams:** Drives 48 hardware SPU2 voices with per-zone hardware reverb presets alongside DVD-streamed `.ADS` music/voice tracks.
- **Systemic `PS2Recomp` Rules Verified on KF4:**
  1. Never cast `PACKED` `XYZF2`/`XYZ2` 32-bit `Z` through `float` (`24`-bit mantissa truncates 8 depth bits on `PSMZ32`); always preserve `double` into `ZPSM`-masked `WritePixel`.
  2. Always saturate `VFTOI0/4/12/15` to `[-2^31, +2^31 - 1]` (x86 `CVTTPS2DQ` wraps overflow to `0x80000000`), guard `$vf0` writes, mask `|w|` in `VCLIPw.xyz`, use `fs / sqrt(|ft|)` for `VRSQRT`, and route `VLQI`/`VSQI` to 4 KB `VU0` Data Memory.
  3. Keep modulo-10 staggered AI perception (`(tick % 10) == (slotId % 10)`) locked to simulation ticks when decoupling 120+ Hz rendering.
