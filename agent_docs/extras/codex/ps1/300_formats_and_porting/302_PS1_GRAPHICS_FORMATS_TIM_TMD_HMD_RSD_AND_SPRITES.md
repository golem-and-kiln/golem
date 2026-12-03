---
dewey_code: "302"
game_id: "shared"
shelf_tier: "300"
doc_kind: "format_and_porting_spec"
domain_id: "ps1_formats"
title: "302 — PS1 Graphics Formats: TIM Textures, TMD / HMD / RSD Models & Bone Envelopes"
summary: "Byte-exact binary layouts for Sony TIM images (PMODE 4/8/16/24-bpp, CLUT/TPAGE VRAM mapping, 0x0000 vs 0x8000 STP transparency), TMD models (0x41/0x40 magic, custom SH1 TMD_P_NTG3_SH packet), HMD, RSD/PLY/MAT/TOD, and scratchpad skeletal seam envelopes."
tags:
  - "PS1"
  - "TIM"
  - "TMD"
  - "HMD"
  - "3D-Models"
  - "Skeletal"
---

# 302 — PS1 Graphics Formats: `.TIM` Textures, `.TMD` / `.HMD` / `.RSD` Models & Bone Envelopes

> **Applies To:** Asset extractors, 3D icon/UI renderers, PC HD texture replacements, and decompiled model/animation loaders.

---

## Chapter 1 — `.TIM` Texture Image Format (Byte-Exact Spec)

Sony's standard `.TIM` image wraps raw GPU VRAM upload rectangles (optional `CLUT` palette + pixel data block) in a little-endian binary header:

| Offset | Field | Meaning | Pitfall / Formula |
| :---: | :--- | :--- | :--- |
| `0x00 (u32)` | **ID Tag** | **`0x00000010`** | Version `0x00`, Magic `0x10` |
| `0x04 (u32)` | **Flags** | Bits `0..2`: **`PMODE`**, Bit `3`: **`CF` (Has CLUT)** | `PMODE`: `0` = **4-bpp CLUT**, `1` = **8-bpp CLUT**, `2` = **16-bpp (`ABGR1555`)**, `3` = **24-bpp RGB**, `4` = Mixed |
| *(if `CF == 1`)* | **CLUT Header (`12 B`)** | `u32 bnum`, `u16 cx, cy, cw, ch` | `bnum` includes these 12 bytes (`12 + cw*ch*2`). `cx, cy` = VRAM coords (`cx` is halfwords, 16-aligned; `cy` 0..511); palette pixels follow (`ABGR1555`). |
| *Pixel Block* | **Image Header (`12 B`)** | `u32 bnum`, `u16 dx, dy, w_hw, h` | **`w_hw` IS ALWAYS IN 16-BIT VRAM HALFWORDS!** Actual pixel width: `w_hw * 4` (4-bpp), `w_hw * 2` (8-bpp), `w_hw` (16-bpp), `(w_hw * 2) / 3` (24-bpp)! |

### 4-bpp Nibble Order & STP Cutout Rule
- **4-bpp Packing:** One byte holds **2 texels**: **`low nibble (byte & 0x0F)` = EVEN (left) pixel**, **`high nibble ((byte >> 4) & 0x0F)` = ODD (right) pixel**! Swapping nibbles mirrors every pair of horizontal texels!
- **Hardware Transparency Rule (Direct `16-bpp` or `CLUT` Entry):**
  - **`raw16 == 0x0000` (`R=0,G=0,B=0,STP=0`):** Transparent cutout (alpha `0`).
  - **`raw16 == 0x8000` (`R=0,G=0,B=0,STP=1`):** **OPAQUE BLACK** when semi-transparency is OFF!
  - Channel decoding: `R = ((raw16 & 0x1F) * 255) / 31`, `G = (((raw16 >> 5) & 0x1F) * 255) / 31`, `B = (((raw16 >> 10) & 0x1F) * 255) / 31`.

---

## Chapter 2 — `.TMD` 3D Model Format (Standard & Custom Packet Extensions)

`.TMD` is Sony's static fixed-point 3D mesh container consumed by `libgs` (`GsLinkObject4`) or custom game parsers:

### 1. File Header (`12 Bytes`) & Object Entries (`28 Bytes` Each)
```text
0x00 (u32): id       -> Standard: 0x00000041 (or 0x00000040 in some tools/games)
0x04 (u32): flags    -> bit 0: 0 = Offsets relative to Object Table start (offset 12!), 1 = Resolved RAM pointers!
0x08 (u32): nobj     -> Object count

Object[i] at 0x0C + i * 28 (28 bytes):
  +0x00 (u32): vert_top    (file byte offset from +12 when FIXP==0)
  +0x04 (u32): n_vert      (count of 8-byte TMD_VERT: s16 vx, vy, vz, pad)
  +0x08 (u32): normal_top  (file byte offset from +12)
  +0x0C (u32): n_normal    (count of 8-byte TMD_NORM: s16 nx, ny, nz, pad in Q12 -> / 4096.0f)
  +0x10 (u32): prim_top    (file byte offset from +12)
  +0x14 (u32): n_prim      (primitive packet count)
  +0x18 (s32): scale       (vertex scale exponent: actual = v * 2^scale)
```

### 2. Primitive Packet Stream (`4-Byte` Header + `ilen * 4` Bytes)
Every primitive begins with `[olen (u8), ilen (u8), flag (u8), mode (u8)]`:
- `olen`: Output GP0 word count.
- **`ilen`:** **Payload length in 32-bit words** (`total_packet_bytes = 4 + ilen * 4`). Unknown `mode` packets can ALWAYS be skipped cleanly using `ilen`!
- **`flag`:** Bit `0` = Light Source (`LGT`: 1=unlit/flat brightness), Bit `1` = **`FCE` (1 = Double-sided polygon!)**, Bit `2` = **`GRD` (1 = Gradated/Gouraud)**.
- **`mode`:** Standard Sony modes (`0x20` F3, `0x24` FT3, `0x28` F4, `0x2C` FT4, `0x30` G3, `0x34` GT3, `0x38` G4, `0x3C` GT4, `0x40` Line, `0x64` Sprite) vs **custom studio modes**!

> **Real-World Pitfall (*Silent Hill* `ITEM/*.TMD` `mode = 0x34 / 0x36, ilen = 6`):**  
> Never assume `mode == 0x34` always matches Sony's textbook byte layout! Inspect `ilen` (`6` $\times$ `4` = `24` payload bytes = `28`-byte packet) in binary before coding: in *Silent Hill* (`pc_quick_slots.c:1073`), `mode = 0x34/0x36, ilen = 6` packs `UV0+clut`, `UV1+tpage`, `UV2+pad`, then 3 interleaved `(normal_idx, vertex_idx)` `u16` pairs at offsets `+16..+26` (no RGB words!).

---

## Chapter 3 — `.HMD`, `.RSD`/`.PLY`/`.MAT`/`.TOD` & Skeletal Envelope Meshes

- **`.RSD` / `.PLY` / `.MAT` / `.GRP` / `.TOD` (Development Source Interchange):** Text-based `RSD` (Resource Description) binds `.PLY` (vertices/normals/polys), `.MAT` (colors/textures), `.GRP` (material groups), and `.TOD` (hierarchic animation keyframes). Converted via `RSD2TMD` / `RSD2HMD` at build time—rarely shipped raw except in dev leftovers.
- **`.HMD` (Psy-Q 4.x Hierarchical Model Data):** Unified binary successor to `.TMD`+`.TOD` (`magic = 0x00000050`), grouping geometry, `GsCOORDINATE2` bone hierarchies, keyframe animations, MIMe morph targets, and Ground/Sort primitives in one block-indexed stream (`GsInitCoordinate2` / `GsMapHMD`).
- **Studio Skeletal & Scratchpad-Envelope Formats (e.g. `.ILM` / `.ANM`):** Because rigid hierarchical bones leave cracks at elbows/knees/wrists, custom PS1 character formats store **vertex seam envelopes** computed by parent bones in **`0x1F800000` Scratchpad RAM** so child bones read transformed boundary vertices directly from SRAM. **Critical Port Rule:** Never skip transforming a parent bone even when hiding shoulders/torso for first-person cameras — transform into Scratchpad first and suppress only OT submission (`ot = NULL`)!
