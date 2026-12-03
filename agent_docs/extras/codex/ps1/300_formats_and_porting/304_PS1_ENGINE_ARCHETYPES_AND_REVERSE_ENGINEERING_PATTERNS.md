---
dewey_code: "304"
game_id: "shared"
shelf_tier: "300"
doc_kind: "format_and_porting_spec"
domain_id: "ps1_engines"
title: "304 — PS1 Engine Archetypes & Rapid Binary Reverse-Engineering Patterns"
summary: "Five major PS1 engine architectures (Pre-rendered Fixed-Cam, Real-Time 3D Streaming/Fog, Portal/Grid, 60 FPS Scratchpad Action/Racers, 2D/2.5D Sprites) and reliable assembly/memory anchors for finding main loops, trig LUTs, cameras, actors, input & collision in < 30 minutes."
tags:
  - "PS1"
  - "Engine-Archetypes"
  - "Reverse-Engineering"
  - "Ghidra"
  - "Main-Loop"
---

# 304 — PS1 Engine Archetypes & Rapid Binary Reverse-Engineering Patterns

> **Applies To:** Day-1 architectural triage (`S1`–`S2`) of unfamiliar PS1 titles in Ghidra and PCSX-Redux/DuckStation.

---

## Chapter 1 — Five Classic PlayStation 1 Engine Archetypes

Identifying a game's engine archetype within the first 15 minutes immediately predicts where overlays, rendering, collision, and memory bottlenecks live:

| Archetype | Representative Titles | Defining PS1 Engineering Signatures |
| :--- | :--- | :--- |
| **1. Fixed-Camera Pre-Rendered (`2.5D`)** | *Resident Evil 1/2/3*, *Dino Crisis*, *Parasite Eve*, *Final Fantasy VII–IX* | Fullscreen `320×240` 16-bpp `.TIM`/BS backdrops (`LoadImage`) + Z-masked background cutout rectangles, low-poly skeletal characters drawn over fixed GTE camera matrices (`R, T`), floor walk-mesh / camera-switch zones. |
| **2. Real-Time 3D Streaming + Depth Fog** | *Silent Hill*, *King's Field I–III*, *Shadow Tower* | Aggressive far-plane cull (`OTZ` max + dense GPU linear/vertex fog via `NormalColorDpq`/`IR0`), CD sector streaming ring buffer, monolithic headerless container (`SILENT.`/`T.DAT`), dynamic area overlays (`0x800C0000`). |
| **3. Portal / Sector PVS 3D Engines** | *Metal Gear Solid*, *Tomb Raider*, *Spyro*, *Legacy of Kain: Soul Reaver* | Room/portal bounding-box frustum culling, aggressive `DivPolyFT4` near-quad subdivision (to tame affine texture warp!), `1×` or `2×` quad strips/triangles, heavy scratchpad vertex buffering. |
| **4. 60 FPS Arcade / Scratchpad Racers & Fighters** | *Gran Turismo*, *Wipeout*, *Ridge Racer*, *Tekken 3*, *Crash Bandicoot* | Heavy `inline_c.h` (`gte_rtpt` + `lwc2`/`swc2` zero-copy), `0x1F800000` Scratchpad matrix/vertex assembly, dual `OT` ping-pong buffers overlapped cleanly with CPU game logic during `DMA2` rasterization! |
| **5. 2D / Sprite-Plane Tile Engines** | *Castlevania: Symphony of the Night*, *Mega Man X4*, *Suikoden* | `SPRT_16` / `SPRT_8` / `TILE` dense OT buckets (`OT` size often small `16–64` layer planes!), 4-bpp palette animation (`LoadClut`), MDEC/GPU scrolling tiles, fixed-point `Q16.16` subpixel coordinates. |

---

## Chapter 2 — Rapid Binary Anchor Guide (Find Any Subsystem in `< 30` Minutes)

Instead of reading `.text` sequentially from `t_addr`, pull the string/hardware thread backward using these **8 universal PS1 signatures**:

1. **Main Game Loop & State Machine:**
   - Search cross-references to **`DrawOTag`**, **`DrawSync`**, and **`VSync`**.
   - Every PS1 engine has one master frame tick inside the main loop:
     `ReadPad -> StateDispatch(g_GameState) -> BuildOT -> DrawSync(0) -> VSync(0) -> SwapDB -> PutDispEnv/PutDrawEnv -> DrawOTag`.
   - The `u8`/`s32` variable right next to `PutDrawEnv(&db[active_buf])` is **always the `0/1` double-buffer index (`db_idx`)**! Tracing where `ClearOTagR(ot[db_idx], OT_LEN)` runs reveals both the world OT and any separate UI/debug `OT` arrays!
2. **Sine / Cosine Fixed-Point LUT (`rsin` / `rcos` or Custom `4096`-Entry Table):**
   - Search `.rdata` / `.data` for the 16-bit sequence `00 00 06 00 0D 00 13 00` or near **`0x1000` (`4096`) at index 1024 (`90°`)**. Every caller doing `& 0xFFF` before `lh` on this table is computing **rotations, angles, camera yaw/pitch, or movement velocity!**
3. **Player & Entity / Actor Struct Arrays:**
   - Look for functions iterating a fixed table (`for (i = 0; i < N; i++, p += sizeof_actor)`) in `0x800xxxxx` `.bss` where offset `+0` or `+4` is a status/type `u8`/`u16` (`== 0` skip inactive) and `s32`/`s16` fields `(X, Y, Z)` update by `vx += (dx * rsin(yaw)) >> 12`!
   - Alternatively in an emulator: stand still, tap Forward 1 frame, search `2 MB` RAM for changed `32-bit` ints near each other (`px`, `pz`) $\rightarrow$ set hardware write watchpoint!
4. **Input Buffers & Edge-Trigger Flags (`held`, `pressed`, `released`):**
   - Look for **`0xFFFF` XOR (`not` / `xori 0xFFFF`)** right before:
     ```c
     held     = raw_inverted;
     pressed  = held & ~prev_held;    /* and-not edge trigger */
     released = prev_held & ~held;
     prev_held = held;
     ```
   - Tracing `pressed` and `held` immediately separates **menu navigation** from **movement / combat / camera**!
5. **Collision & Heightfield / Nav-Grid Lookups:**
   - Look for functions taking `(x, z)` (`s32` Q12) doing arithmetic right shifts (`sra $v0, $a0, 12` or `>> 10` / `>> 15` cell stride) to index a `u16` / `struct` 2D grid map, followed by dot products (`mult` + `add`) against wall/floor plane normals (`Q12`).
6. **File / Asset Stream Queue:**
   - Trace callers of `CdControl` / `CdRead` / `DsRead` / `CdSearchFile`. Notice whether the engine stalls synchronously (`CdReadSync(0, NULL)`) or pumps an asynchronous ring-buffer queue each frame in the main loop!
7. **Text / Dialogue / Glyph Renderer:**
   - Trace `SPRT` / `SPRT_8` / `SPRT_16` submissions reading a small `tpage` fixed near VRAM top/right where an ASCII or Shift-JIS `u8`/`u16` byte maps cleanly via `(ch % 16) * glyph_w, (ch / 16) * glyph_h` into `u0, v0`!
8. **Framerate Lock (`VSync(0)` = 60 FPS, `VSync(2)` = 30 FPS, `delta_time` vs Fixed Step):**
   - Check the argument to `VSync(...)` or `RCnt` Timer 1 delta math! 30 FPS PS1 games (`Silent Hill`, *King's Field*) divide Hblank counts or step physics with variable `g_DeltaTime` OR fixed `2`-vblank ticks (`VSync(2)`). Knowing early whether physics are variable-`dt` vs tick-locked saves weeks when unlocking `60–240 FPS` on PC!
