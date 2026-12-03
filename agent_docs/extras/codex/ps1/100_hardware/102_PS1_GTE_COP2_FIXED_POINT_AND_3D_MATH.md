---
dewey_code: "102"
game_id: "shared"
shelf_tier: "100"
doc_kind: "foundation_tome"
domain_id: "ps1_hardware"
title: "102 — PlayStation 1 GTE (COP2) Fixed-Point Math, Registers, Opcodes & Pipeline Hazards"
summary: "Exact PS1 Geometry Transformation Engine (COP2) specification: Q12/Q8 fixed-point conventions, 4096-unit angles, all 64 Data/Control registers, RTPS/RTPT/NCLIP/MVMVA/lighting opcodes, FIFO behavior, and 2-cycle COP2 interlock pitfalls."
tags:
  - "PS1"
  - "GTE"
  - "COP2"
  - "Q12-Fixed-Point"
  - "3D-Math"
  - "NormalClip"
---

# 102 — PlayStation 1 GTE (`COP2`) Fixed-Point Math, Registers, Opcodes & Pipeline Hazards

> **Applies To:** Every 3D/2.5D PS1 title, `libgte` / `inline_c.h` (`gte_*.h`), GTE matching decomp, and PC port GTE/PGXP translation layers.

---

## Chapter 1 — Fixed-Point Conventions (Zero Hardware Floating-Point)

The PS1 R3000A has **no FPU**. All 3D transforms, camera matrices, lighting normals, and trig LUTs use signed integer fixed-point:

| Representation | Scale (`1.0`) | Range | Common Engine Usage |
| :--- | :---: | :--- | :--- |
| **Q12 (`1.3.12` `s16` / `s32`)** | `4096` (`0x1000`, `ONE`) | `[-8.0, +7.9997]` in `s16`; `±524,287` in `s32` | Rotation matrix entries `R[3][3]`, unit normals (`4096` = 1.0), `sin`/`cos` outputs, `IR1..IR3`, camera transforms. |
| **Angle Circle (`4096 = 360°`)** | `4096` (`0x1000`) | `[0..4095]` (`& 0xFFF` wrap!) | Euler yaw/pitch/roll angles (`SVECTOR`), `rsin(a)` / `rcos(a)` LUT indices (`1024 = 90°`, `2048 = 180°`). |
| **World / Depth Integer** | Game-defined (`Q12` or integer units) | `s16` (`-32768..+32767`) vertex coords into `V0..V2` | `SVECTOR` `(vx, vy, vz)` vertices; **trap:** `sz` screen depth overflows signed/unsigned 16-bit past `32767`/`65535`! |
| **Screen X/Y (`SXY0..2`)** | `16-bit signed pixel` | Clamped by GTE hardware to **`[-1024, +1023]`**! | Exceeding `±1024` sets `FLAG` bit 14/13, which causes near-camera triangles to collapse/clip violently at high res or close FOV unless handled in PC ports! |
| **Screen Offset (`OFX`, `OFY`)** | `Q16.16` signed | `(x << 16)` centered (e.g. `160 << 16`, `120 << 16`) | Hardware framebuffer origin offset (commonly `(0,0)` when Psy-Q `SetGeomOffset` sets screen center). |

**Bit-Exact `Q12` Overflow Rule:** GTE `rtps`/`rtpt` assumes `MAC1..3 = (TRX << 12) + sum(Rij * Vj)` and shifts right by 12 when `sf=1` (standard 3D mode). Multiplying two `Q12` matrices without `(a * b) >> 12` overflows `s32` quickly unless intermediate products use `s32` (`4096 * 4096 = 16,777,216`).

---

## Chapter 2 — Complete `COP2` Data (`$0..$31`) & Control (`$32..$63`) Registers

Accessed via `mtc2`/`mfc2` (GPR $\leftrightarrow$ Data), `ctc2`/`cfc2` (GPR $\leftrightarrow$ Control), `lwc2`/`swc2` (Memory $\leftrightarrow$ Data directly — **critical for zero-overhead vertex streaming!**).

### Data Registers (`cop2r0..31` / `gte_ld*`, `gte_st*`)

| Reg | Name | Layout / Bits | Role |
| :---: | :--- | :--- | :--- |
| `0,1` | `VXY0`, `VZ0` | `(Y << 16) \| (X & 0xFFFF)`, `Z` (`s16`) | Input Vector 0 (`v0`) |
| `2,3` | `VXY1`, `VZ1` | same | Input Vector 1 (`v1`) |
| `4,5` | `VXY2`, `VZ2` | same | Input Vector 2 (`v2`) |
| `6` | `RGBC` | `[code:31..24 \| B:23..16 \| G:15..8 \| R:7..0]` | Vertex base color & GP0 command code (`code` passes through to `RGB2`!) |
| `7` | `OTZ` | `u16` (`0..0xFFFF`) | Average Z written by `AVSZ3`/`AVSZ4` (directly indexes Ordering Table!) |
| `8` | `IR0` | `s16` (`[0..0x1000]` for fog interp) | Interpolation factor computed by `RTPS`/`RTPT` (`DQB + DQA * (H/SZ)`) |
| `9..11` | `IR1..IR3` | `s16` vector | Transformed vector / scaled color output |
| `12..14` | `SXY0..SXY2` | `(SY << 16) \| (SX & 0xFFFF)` | 3-entry 2D screen XY FIFO (reads are non-destructive; `SXY2` = newest) |
| `15` | `SXYP` | `(SY << 16) \| (SX & 0xFFFF)` | **FIFO Push Port:** writing shifts `SXY1->SXY0`, `SXY2->SXY1`, `val->SXY2`; reading returns `SXY2` |
| `16..19` | `SZ0..SZ3` | `u16` (`0..0xFFFF`) | 4-entry Z FIFO (`SZ3` = newest written by `RTPS`/`RTPT`) |
| `20..22` | `RGB0..RGB2` | `[code \| B \| G \| R]` | 3-entry color output FIFO (`RGB2` = newest) |
| `23` | `RES1` | `32-bit` scratch | Prohibited/reserved |
| `24` | `MAC0` | `s32` scalar | `32-bit` product output (`NCLIP`, `AVSZ`, `RTPS` depth) |
| `25..27` | `MAC1..MAC3` | `s32` vector | Full 44-bit-checked math accumulators (`MVMVA`, lighting, `RTPS`) |
| `28` | `IRGB` | Write-only packed RGB (5:5:5) | Unpacks `5-bit` R/G/B (`<< 7`) directly into `IR1..IR3`! |
| `29` | `ORGB` | Read-only packed RGB (5:5:5) | Clamps `IR1..IR3` (`>> 7` to `[0..31]`) into 15-bit BGR! |
| `30,31` | `LZCS`, `LZCR` | `s32` in, `u8` count out | Hardware Leading Zero/One Counter (`clz` equivalent on MIPS I!) |

### Control Registers (`$0..$31` of Control bank via `ctc2`/`cfc2`)

- **`0..4` (`RT11..RT33`):** 3×3 Rotation Matrix (`s16` Q12 pairs packed two per 32-bit word: `[R12<<16 | R11]`, ..., `RT33`).
- **`5..7` (`TRX`, `TRY`, `TRZ`):** `s32` Translation Vector.
- **`8..12` (`L11..L33`):** 3×3 Light Direction Matrix (rows = Lights 1..3).
- **`13..15` (`RBK`, `GBK`, `BBK`):** `s32` Background / Ambient Color (`Q12`).
- **`16..20` (`LR1..LB3`):** 3×3 Light Color Matrix (rows = R/G/B for 3 directional lights).
- **`21..23` (`RFC`, `GFC`, `BFC`):** `s32` Far Color (fog color target `Q12`).
- **`24..25` (`OFX`, `OFY`):** `s32` Screen Offset (`16.16` fixed).
- **`26` (`H`):** `u16` Projection Plane Distance (`SetGeomScreen(h)` — determines FOV!).
- **`27` (`DQA`):** `s16` Depth Queue A (`8.8`), **`28` (`DQB`):** `s32` Depth Queue B (`8.24` fog curve offset).
- **`29` (`ZSF3`):** `s16` (`1/3` in Q12 = `0x0555`, or `0x0155` for `>>2` OT), **`30` (`ZSF4`):** `s16` (`1/4` = `0x0400` or `0x0100`).
- **`31` (`FLAG`):** Read-only calculation overflow/underflow saturation flags (`Bit 31` = error summary if any of bits `30..23` or `18..13` set).

---

## Chapter 3 — Essential GTE Opcodes, Cycle Counts & Hardware Tricks

| Opcode | Code | Cycles | Operation & Output | Common SDK / Macro Name |
| :--- | :---: | :---: | :--- | :--- |
| **`RTPS`** | `0x01` | `15` | Perspective transform `V0` $\rightarrow$ pushes `SXY` FIFO, pushes `SZ` FIFO (`SZ3`), sets `IR1..3`, `IR0` fog | `RotTransPers`, `gte_rtps()` |
| **`RTPT`** | `0x30` | `23` | Transform `V0, V1, V2` together (**much faster than 3× `RTPS`!**) $\rightarrow$ fills `SXY0..2` and `SZ1..3` | `RotTransPers3`, `gte_rtpt()` |
| **`NCLIP`** | `0x06` | `8` | 2D screen cross product `(SXY0, SXY1, SXY2)` $\rightarrow$ `MAC0` (backface culling: `<= 0` = backfacing!) | `NormalClip`, `gte_nclip()` |
| **`AVSZ3`** | `0x2D` | `5` | `MAC0 = ZSF3 * (SZ1+SZ2+SZ3); OTZ = MAC0 >> 12` (triangle depth sort index) | `AverageZ3`, `gte_avsz3()` |
| **`AVSZ4`** | `0x2E` | `6` | `MAC0 = ZSF4 * (SZ0+SZ1+SZ2+SZ3); OTZ = MAC0 >> 12` (quad depth sort index) | `AverageZ4`, `gte_avsz4()` |
| **`MVMVA`** | `0x12` | `8` | Arbitrary `Matrix × Vector (+ Translation)` selectable via opcode bits (`mx`, `v`, `cv`, `sf`, `lm`) | `ApplyMatrix`, `gte_ldv0`+`rtv0` |
| **`OP`** | `0x0C` | `6` | Outer (Cross) Product of rotation matrix diagonal `RT11/22/33` × `(IR1..3)` | `OuterProduct0/12`, `gte_op0/12()` |
| **`SQR`** | `0x28` | `5` | Square `(IR1, IR2, IR3)` $\rightarrow$ `MAC1..3` (used with `OP` or `VectorNormal` length) | `Square0/12`, `gte_sqr0/12()` |
| **`NCS`/`NCT`** | `0x1E/20` | `14/30` | Normal color single / triple (`RGBC` omitted, pure light color $\rightarrow$ `RGB2` / `RGB0..2`) | `NormalColor`, `NormalColor3` |
| **`NCDS`/`NCDT`** | `0x13/16` | `19/44` | Normal color depth cue (`RT` lighting + `RGBC` + fog to `RFC/GFC/BFC` using `IR0`!) | `NormalColorDpq`, `NormalColorDpq3` |
| **`NCCS`/`NCCT`** | `0x1B/3F` | `17/39` | Normal color color (`RGBC * Light` without fog $\rightarrow$ `RGB2` / `RGB0..2`) | `NormalColorCol`, `NormalColorCol3` |
| **`DPCS`/`DPCT`** | `0x10/2A` | `8/17` | Depth cueing (fog) using `IR0` and `RGBC`/`RGB0..2` | `DpqColor`, `DpqColor3` |
| **`INTPL`** | `0x11` | `8` | Linear interpolation `(IR1..3)` towards `FarColor` by `IR0` | `IntplColor` |
| **`GPF`/`GPL`** | `0x3D/3E` | `5/5` | General purpose scalar interpolation (`IR0 * IR1..3` without / with prior `MAC1..3`) | Matrix/vertex lerp tricks! |

---

## Chapter 4 — Hardware Pipeline Hazards, Decomp Patterns & PC Port Traps

1. **The 2-Cycle `mtc2` / `ctc2` / `lwc2` Read-After-Write Hazard:**
   - GTE inputs written by `mtc2` / `lwc2` / `ctc2` require **two intervening CPU instructions** (2 cycles) before a `cop2` math opcode reads them!
   - When you see two `nop` instructions (or two unrelated `lw`/`addiu` instructions) between `mtc2`/`lwc2` and `rtpt`/`nclip` in PS1 assembly, **those are hardware hazard slots**, usually emitted automatically by Psy-Q inline macros (`gte_rtpt()` / `inline_c.h`).
2. **Reading Results Immediately After GTE Op (`mfc2` / `swc2`):**
   - Unlike inputs, R3000A automatically hardware-interlocks if `mfc2`/`swc2` reads `MAC*`/`SXY*`/`OTZ`/`RGB*` before the GTE opcode finishes (e.g., 15 cycles for `RTPS`), **wasting CPU cycles** unless useful work (such as GPU packet header setup or loop increments) is scheduled *between* `cop2` and `swc2`! Skilled PS1 studios interleave `swc2` / `ReadOTag` / loop pointers inside those 15–44 GTE cycles.
3. **`SXY` / `SZ` FIFO Ordering Trap Across Helper Calls:**
   - `RTPS` shifts the `SZ` FIFO (`SZ0 <- SZ1 <- SZ2 <- SZ3 <- new_SZ`) and `SXY` FIFO (`SXY0 <- SXY1 <- SXY2 <- new_SXY`).
   - Calling `RotTransPers` or another `libgte` function in the middle of building a quad corrupts earlier vertices already shifted into `SXY0..2` / `SZ0..3`. Likewise, PC HAL ports (`PsyCross` / software GTE emulators) **must** faithfully keep `SZ0..3` separate across non-`RTPS` calls (`NCLIP`, `NCDS`, `NCCS`)—any HAL bug where a helper overwrites `SZ` breaks `AverageZ3`/`AverageZ4` OT sorting!
4. **`UNR` Division Overflow (`SZ < H / 2`):**
   - GTE uses an unsigned Newton-Raphson table `UNR(h / sz)` saturated at `0x1FFFF`! Whenever `sz <= h / 2`, screen projection clamps to `0x1FFFF * ...` instead of dividing by true floating depth, creating classic PS1 close-plane warp unless guarded by `sz > near_clip`.
5. **Inline Macros (`inline_c.h`) vs Function Calls (`libgte.a`):**
   - `RotTransPers(&v, &sxy, &p, &flag)` (`libgte` call) saves register state / stack calls vs `gte_rtps()` (`cop2 0x180001` inline assembly macro). Recognizing `cop2` opcodes inline inside game functions immediately tells you the original source included `<inline_c.h>` (`<gtemac.h>`).
