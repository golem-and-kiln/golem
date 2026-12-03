---
dewey_code: "103"
game_id: "shared"
shelf_tier: "100"
doc_kind: "foundation_tome"
domain_id: "ps1_hardware"
title: "103 — PlayStation 1 GPU, 1 MB VRAM, TPAGE, CLUT, Ordering Tables & GP0 Primitives"
summary: "Hardware GPU architecture at 0x1F801810/14: 1024x512 VRAM double buffering, exact TPAGE/CLUT bitfields, ABGR1555 STP bit-15 transparency rules, P_TAG Ordering Table linked lists, all GP0 primitive opcodes, and affine texture subdivision."
tags:
  - "PS1"
  - "GPU"
  - "VRAM"
  - "TPAGE"
  - "CLUT"
  - "Ordering-Table"
  - "Primitives"
---

# 103 — PlayStation 1 GPU, 1 MB VRAM, `TPAGE`, `CLUT`, Ordering Tables & `GP0` Primitives

> **Applies To:** `libgpu`, `libgs`, every 2D/3D PS1 renderer, `.TIM` texture uploads, `ClearOTagR`/`DrawOTag`, and PC GPU backends (`PsyCross`).

---

## Chapter 1 — GPU Registers (`GP0`/`GP1`) & 1 MB Dual-Port VRAM (`1024 × 512 × 16-bit`)

The PS1 GPU (`53.2224 MHz`) has **no Z-buffer**, **no perspective correction (`1/W` divide)**, and **no mipmapping**. Everything—display buffers, 4/8/15-bit textures, and CLUT palettes—shares one unified **`1024 × 512` halfword (`1 MB`) VRAM** grid:

- **`GP0` (`0x1F801810`):** Command & Parameter FIFO (polygons, lines, rectangles, VRAM transfers `LoadImage`/`MoveImage`/`StoreImage`, texture window/clip attributes `0xE1..0xE6`). Write via CPU PIO or **`DMA2`** (Linked List for Ordering Tables, SyncMode 1 for VRAM uploads). Read via **`GPUREAD`** (`0x1F801810`) after `GP0(0xC0)` VRAM-to-CPU command.
- **`GP1` (`0x1F801814`):** Display & Control (Write: `0x00` reset, `0x02` irq ack, `0x03` display enable, `0x04` DMA dir, `0x05` display VRAM start `(X,Y)`, `0x06`/`0x07` H/V display range, `0x08` resolution/24-bit/interlace mode; Read: **`GPUSTAT`** bit 26/27/28 = ready to recv cmd / send VRAM / recv DMA, bits `0..13` = latched draw mode!).

### Standard Double-Buffered VRAM Partitioning
- Display buffer A: e.g. `(0, 0)` `320×240` (or `512×240` / `640×480` interlaced); Display buffer B: `(0, 240)` or `(320, 0)`.
- **Texture Pages:** Remaining columns (`X >= 320` / `640` or `Y = 256`) hold `256×256` pixel texture pages (`64` halfwords wide in 4-bpp, `128` in 8-bpp, `256` in 15-bpp) and **`CLUT` palettes** (`16×1` or `256×1` halfwords placed at 16-halfword aligned X, any Y `0..511`).
- **Trap (Texture Cache 2 KB):** GPU caches only a tiny 2 KB texture cache line (`16×16` texels or similar depending on bpp); scattering textures cleanly inside single pages avoids VRAM bandwidth thrashing on real hardware, though PC ports decode pages differently.

---

## Chapter 2 — Exact `TPAGE`, `CLUT` & `ABGR1555` (`STP` Transparency) Bitfields

Getting a single bit wrong in `tpage` or `clut` shifts palettes or scrambles textures.

### 1. `tpage` (`u16` Attribute in Poly/Sprite Packets & Lower Bits of `GP0(0xE1)`)

| Bits | Field | Formula / Values | Notes |
| :---: | :--- | :--- | :--- |
| **`0..3`** | **`TX`** | `vram_x = TX * 64` (halfwords) | Page X base (`0, 64, 128, ..., 960`). `setTPage(fmt, abr, x, y)` encodes `(x >> 6) & 0xF`! |
| **`4`** | **`TY`** | `vram_y = TY * 256` (scanlines) | Page Y base (`0` = top half `0..255`, `1` = bottom half `256..511`). `((y >> 8) & 1) << 4`. |
| **`5..6`** | **`ABR`** | `0`: `0.5*B + 0.5*F`<br>`1`: `1.0*B + 1.0*F` *(Additive)*<br>`2`: `1.0*B - 1.0*F` *(Subtractive)*<br>`3`: `1.0*B + 0.25*F` *(Quarter Add)* | **Semi-Transparency Blend Equation.** Active only when primitive `code` bit 1 (`ABE`) is set (`0x02`) AND texel `STP == 1` (or flat untextured primitive). |
| **`7..8`** | **`TP`** | `0`: **4-bit CLUT** (16 colors)<br>`1`: **8-bit CLUT** (256 colors)<br>`2`: **15-bit Direct** (`ABGR1555`)<br>`3`: Reserved (`15-bit`) | **Pitfall:** UV coords (`u`, `v`) are always in **texels** (`0..255`), while `TX` is always in **16-bit VRAM halfwords**! A 4-bpp page covers `256` texels across just `64` VRAM halfwords! |
| **`9`** *(E1 only)* | `DTD` | Dither 24-bit internal color to 15-bit (`1` = enable) | Set in `GP0(E1)` / `DRAWENV.dtd`; often disabled on 2D UI. |
| **`10`** *(E1 only)* | `DFE` | Allow drawing to active display area (`1` = allow) | Used by single-buffer FX or `480i` field rendering. |
| **`11`** *(E1 only)* | `MD` | Mask bit set (`E6` sets force-STP bit 15 on written pixels) | Rarely used; masked via `GP0(0xE6)`. |

### 2. `clut` (`u16` Palette Address Attribute on Textured Primitives)

| Bits | Field | Formula |
| :---: | :--- | :--- |
| **`0..5`** | **`CX`** | `clut_x_halfwords = CX * 16` (`(x >> 4) & 0x3F`) — **16-halfword alignment mandatory!** |
| **`6..14`** | **`CY`** | `clut_y = CY` (`(y & 0x1FF) << 6`) — scanline `0..511`. |
| **`15`** | `0` | Unused (`0`). |

### 3. `ABGR1555` Pixel & **`STP` Bit-15** Truth Table (Hardware Alpha!)

Every 16-bit texel (either direct `TP=2` or inside a `CLUT` palette) has layout `[STP:15 | B:14..10 | G:9..5 | R:4..0]`:

| `R,G,B` Value | `STP` Bit (`15`) | Hex Example | Semi-Trans OFF (`ABE=0`) | Semi-Trans ON (`ABE=1`) |
| :--- | :---: | :---: | :--- | :--- |
| **`R=0, G=0, B=0`** | **`0`** | **`0x0000`** | **TRANSPARENT (Cutout / Discarded)** | **TRANSPARENT (Cutout / Discarded)** |
| **`R=0, G=0, B=0`** | **`1`** | **`0x8000`** | **OPAQUE BLACK** *(Never discarded!)* | **Blended Black** (`ABR` eq applied) |
| **Any Non-Zero** | **`0`** | `0x7FFF` | Opaque Color | **OPAQUE Color** *(Selective mask!)* |
| **Any Non-Zero** | **`1`** | `0xFFFF` | Opaque Color | **Semi-Transparent Color** (`ABR` applied) |

> **Porting Pitfall (`0x0000` vs `0x8000`):** Naive PNG/TGA converters map all black `(0,0,0)` pixels to alpha `0` OR alpha `255`, destroying either dark outlines (`0x8000` becomes holes!) or transparency cutouts (`0x0000` becomes black boxes!). Always honor `STP == 1` vs `raw16 == 0x0000`!

---

## Chapter 3 — Ordering Tables (`P_TAG`, `ClearOTagR`, `AddPrim`) & Painter's Algorithm

Because PS1 GPU has **no hardware Z-buffer**, scenes sort back-to-front using an **Ordering Table (OT)**: an array of `u_long` (`u32`) `P_TAG` bucket heads ordered by quantized `OTZ` (`0..OT_LEN-1`, typically `1024`, `2048`, or `4096` buckets):

```c
/* Psy-Q 32-bit hardware tag header at the start of every primitive struct */
typedef struct {
    u32 addr : 24;   /* Low 24 bits of physical RAM address (0xFFFFFF = end of chain!) */
    u32 len  : 8;    /* Payload size in 32-bit words (NOT counting this tag word!) */
} P_TAG;
```

- **`ClearOTagR(ot, n)`** *(standard far-to-near reverse clear)*: Uses **DMA6 (OTC)** in ~1 cycle per entry to initialize `ot[n-1] -> ot[n-2] -> ... -> ot[0] -> 0x00FFFFFF`.
- **`AddPrim(&ot[otz], prim)`**: Prepends `prim` into bucket `otz`: `prim->tag.addr = ot[otz].addr; ot[otz].addr = ((u32)prim) & 0xFFFFFF;`.
- **`DrawOTag(&ot[n - 1])`**: Starts **DMA2 Linked-List Mode** at the **farthest bucket** (`ot[n - 1]`), hardware-chasing pointers forward down to `ot[0]` (`0x00FFFFFF`), painting far polygons first and near polygons/HUD on top!
- **Dual/Triple OT Convention:** Many engines separate **`OT0` (3D World Scene, long array)** from **`OT1` / `OT2` (2D HUD / Pause / Debug Text, small array submitted after `OT0`)**.

---

## Chapter 4 — Complete `GP0` Command & Primitive Word Table

Primitive command byte sits in top 8 bits of word 1 (`RGBC` / `r0,g0,b0,code`):
- **Flag Bits on Polygons (`0x20..0x3F`) & Quads:**
  - `bit 0` (`0x01`): Raw texture / disable color modulation (*unshaded* texture `tex * 1.0`, else modulated `(tex * rgb) / 128`!). **Trap:** In Psy-Q modulated mode, **`0x80` (`128`) = `1.0x` neutral brightness**, NOT `255`! `255` = `~2.0x` overbright!
  - `bit 1` (`0x02`): Semi-Transparency enabled (`ABE`).
  - `bit 2` (`0x04`): Textured (`TME`).
  - `bit 3` (`0x08`): `1` = 4 vertices (**Quad** — internally rasterized by GPU as 2 triangles `[v0,v1,v2]` + `[v1,v2,v3]`), `0` = 3 vertices (**Triangle**).
  - `bit 4` (`0x10`): `1` = **Gouraud shaded** (`RGB` per vertex), `0` = Flat shaded.

| `code` (Mod) | `Raw` | Psy-Q Struct | 32-Bit Words (Incl. Tag) | Description |
| :---: | :---: | :--- | :---: | :--- |
| `0x20` | — | `POLY_F3` | `1 + 4` | Flat Triangle (1 color, 3 XY) |
| `0x24` | `0x25` | `POLY_FT3` | `1 + 7` | Flat Textured Triangle (`clut`, `tpage`, 3 UV) |
| `0x28` | — | `POLY_F4` | `1 + 5` | Flat Quad (4 XY) |
| `0x2C` | `0x2D` | `POLY_FT4` | `1 + 9` | Flat Textured Quad |
| `0x30` | — | `POLY_G3` | `1 + 6` | Gouraud Shaded Triangle |
| `0x34` | `0x35` | `POLY_GT3` | `1 + 9` | Gouraud Textured Triangle |
| `0x38` | — | `POLY_G4` | `1 + 8` | Gouraud Shaded Quad |
| `0x3C` | `0x3D` | `POLY_GT4` | `1 + 12` | Gouraud Textured Quad |
| `0x40`/`0x48` | — | `LINE_F2`/`LINE_F3/4` | `1 + 3+` | Flat / Poly-Line (`0x48..` terminated by `0x55555555`) |
| `0x50`/`0x58` | — | `LINE_G2`/`LINE_G3/4` | `1 + 4+` | Gouraud / Poly-Line |
| `0x60`/`0x62` | — | `TILE` | `1 + 3` | Arbitrary W×H Monochrome Rectangle (`0x68` 1×1, `0x70` 8×8, `0x78` 16×16) |
| `0x64` | `0x65` | `SPRT` | `1 + 4` | Arbitrary W×H Textured Sprite (no rotation/clip distortion!) |
| `0x74`/`0x7C` | `0x75`/`0x7D` | `SPRT_8` / `SPRT_16` | `1 + 3` | Fast fixed `8×8` / `16×16` textured sprite (font glyphs & tiles!) |
| `0xE1..0xE6` | — | `DR_MODE` / `DR_TPAGE` / `DR_AREA` / `DR_OFFSET` | Inline GPU env packet | Sets `tpage`, Texture Window `(mask, offset)` (`0xE2`), Draw Area Clip `X1,Y1`/`X2,Y2` (`0xE3/E4`), Draw Offset (`0xE5`), Mask bit (`0xE6`). |

### GPU Hardware Quirks to Know During RE & Porting
1. **Max Polygon Span Limit (`1023×511`):** Any single primitive whose X span $\ge 1024$ or Y span $\ge 512$ is silently dropped by real PS1 hardware!
2. **Affine Texture Warping & Quad Subdivision:** Without perspective `W`, large nearby quads suffer trapezoid shear. Games either subdivide large near quads (`DivPolyFT4` / `subdivide`) or trigger `GP0` `DR_AREA` clipping.
3. **Top-Left Fill Convention & No Subpixel Precision:** PS1 vertices truncate directly to integer pixels (`s16`); vertex coordinates align cleanly without subpixel jitter on PS1 only until upscaled unless **PGXP** preserves fractional X/Y.
