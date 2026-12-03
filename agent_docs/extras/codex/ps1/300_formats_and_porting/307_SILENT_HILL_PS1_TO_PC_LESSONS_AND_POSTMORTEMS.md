---
dewey_code: "307"
game_id: "shared"
shelf_tier: "300"
doc_kind: "format_and_porting_spec"
domain_id: "ps1_case_studies"
title: "307 — Silent Hill (PS1 SLUS-00707) -> Native PC Port Empirical Lessons & Postmortems"
summary: "Concrete PS1 decompilation and PC-porting engineering postmortems directly verified from Silent Hill 1 (silent-hill-decomp + silent-hill-pc): SILENT./HILL. LBA & LCG XOR, custom TMD_P_NTG3_SH packets, TIM 0x0000/0x8000 alpha, GsCOORDINATE2 LP64 offset bug, g_PsxUIOrthoPass dark minimap bug, bone envelope wrist tearing, and draw-distance regressions."
tags:
  - "PS1"
  - "Silent-Hill"
  - "Konami"
  - "Postmortem"
  - "PsyCross"
  - "PGXP"
---

# 307 — *Silent Hill* (`SLUS-00707`) $\rightarrow$ Native PC Port Empirical Lessons & Postmortems

> **Source Repositories Harvested:** `R:\AI Coding\Decompilation\PlayStation 1\games\Silent Hill\GAME_SILO.md`, `R:\AI Coding\Jank Mods\Silent Hill\utilities\silent-hill-decomp` & `silent-hill-pc` (`PsyCross` HAL)  
> **Note:** Every bug, constant, and fix below was directly observed and verified in working builds.

---

## Chapter 1 — Disc Layout, `SILENT.`/`HILL.` LBA Table & Overlay LCG Encryption

1. **Headerless Monolithic Archives (`SILENT.` & `HILL.`):**
   - Retail disc uses `SLUS_007.07` (`t_addr = 0x80010000`) plus two headerless sector containers (`SILENT.` for programs/models/textures/soundbanks, `HILL.` for XA music + `.STR` FMVs).
   - There is **no archive header inside `SILENT.`** — the entire file table (`Sector LBA`, `Size`, 6-bit packed 8-char filename) is compiled straight into `SLUS_007.07` (`src/main/filetable.c.*`)!
2. **6-Bit Filename Obfuscation & LCG Overlay XOR (`tools/silentassets/insertovl.py:104-114`):**
   - Disk overlay binaries `1ST/BODYPROG.BIN` (`0x80024000`) and `1ST/B_KONAMI.BIN` are encrypted in 32-bit little-endian words using a linear congruential generator starting from `seed = 0`:
     ```python
     seed = (seed + 0x01309125) & 0xFFFFFFFF
     seed = (seed * 0x03A452F7) & 0xFFFFFFFF
     word ^= seed
     ```
   - Filenames split into two `u32` words encoding `((ord(ch) - 32) & 0x3F) << shift` (`6` bits/char).
3. **Compiler Split (`rules.ninja`):**
   - Resident `SLUS_007.07` uses `-G8`; `BODYPROG.BIN`, screen overlays (`SAVELOAD.BIN`, `OPTION.BIN`, `STREAM.BIN`, `STF_ROLL.BIN`), and `43` map overlays (`MAP0_S00.BIN..MAP7_S03.BIN` at `0x800C0000`) compile with `-G0`.
   - `cc1psx.exe` uses `-O2 -mips1 -mcpu=3000 -funsigned-char -fpeephole -ffunction-cse -fpcc-struct-return -fcommon -msoft-float` + `maspsx.py` (with specific SDK routines built via `gcc-2.7.2-win\cc1psx.exe`).

---

## Chapter 2 — Format & Hardware Surprises Discovered During Porting

1. **Custom `ITEM/*.TMD` Packet Variant (`mode = 0x34 / 0x36, ilen = 6` — `pc_quick_slots.c:1073-1082`):**
   - While item inspection models carry valid `.TMD` headers (`0x40`/`0x41` ID, `28`-byte object headers, `Q12` normals `/ 4096.0f`), Team Silent's primitive packets (`ilen = 6`, `28` bytes total) **do not match textbook Sony GT3 word order**: offsets `+16..+26` store interleaved `u16` `(normal_idx, vertex_idx)` pairs for all 3 vertices right after `UV0+clut`, `UV1+tpage`, `UV2+pad`! Always inspect binary `ilen` payloads empirically before trusting generic `.TMD` loaders!
2. **`.TIM` Cutout Alpha (`0x0000` vs `0x8000` — `pc_quick_slots.c:853-855`):**
   - Real item textures use `0x0000` (`STP=0, RGB=0`) as transparent cutouts and **`0x8000` (`STP=1, RGB=0`) as opaque black outlines/shadows**. Treating RGB `(0,0,0)` indiscriminately as alpha=0 punches dark holes inside 3D weapons and bottles!
3. **`GsCOORDINATE2::flg` 4-Byte LP64 Trap (`pc_port/include/psyq/libgs.h:60-85`):**
   - `unsigned long flg;` shifted `coord` to offset `+8` on 64-bit Linux (`LP64`), silently breaking `(s32 *)coords + 1` casts and making *Air Screamer* flyers disappear! Fixed by changing `flg` to `unsigned int` and locking `_Static_assert(__builtin_offsetof(GsCOORDINATE2, coord) == 4, ...)`.
4. **GTE `lhu` Zero-Extension in `gte_SetLightSVector` (`pc_port/include/gpu_gte_pc.h:51-62`):**
   - Original MIPS used `lhu` for `vz` before `ctc2 $reg, 9`; a C cast sign-extending negative `s16 vz` clobbered upper half `L21` with `0xFFFF`! Casting `(unsigned int)(unsigned short)_sv->vz` fixed directional light corruption on PC.

---

## Chapter 3 — Rendering & First-Person Modernization Postmortems

1. **Minimap Going Dark (`14%`) When Using Flashlight (`PsyX_GPU.cpp:2055,2132` & `PsyX_render.cpp:3714-3717`):**
   - **Symptom:** Turning on Harry's flashlight caused the pause/area minimap (rendered on `g_OrderingTable2` / `OT2`!) to drop to `14%` ambient brightness.
   - **Root Cause:** `PsyX_render.cpp` gated `u_flashlightOn` and `u_darkRoomDim`, and `PsyX_GPU.cpp` stamped `geom3d = 1.0f`, without checking **`!g_PsxUIOrthoPass`**.
   - **Fix:** Gate `geom3d`, `u_flashlightOn`, and `u_darkRoomDim` strictly behind **`!g_PsxUIOrthoPass`** so `OT2` 2D HUD/minimap passes stay crisp at full brightness regardless of world moonlight/darkness curves!
2. **"Stretching Wrist Polygon into Space" (`sh_fps_fixes_summary.md:3-19`):**
   - **Root Cause:** Hiding Harry's upper arms in first-person mode by skipping parent bones (`LeftShoulder`, `LeftUpperArm`) left child hand bones reading uninitialized boundary vertex envelopes from `0x1F800000` Scratchpad RAM!
   - **Fix:** Transform the full arm chain normally so Scratchpad seam envelopes populate cleanly, passing `ot = NULL` on hidden upper-arm segments so only forearms/hands/weapon submit to the OT (`g_PcFpsViewmodelPart` depth offsets stop cuff-over-hand clipping!).
3. **Disappearing Viewmodel Triangles (`PolyIsAllOob3` / `PolyIsAllOob4` — `bodyprog_80055028.c:4737-4780`):**
   - Dropping polygons whenever *one* vertex exceeded `±1024` punched holes in near FPS arms/guns during sway. Only discard when *all* vertices fall beyond the same guard side (`±2048`) or overflow `±16384`.
4. **`whole_map_exteriors` `MAX_DRAW_SPLITS` Crash & Floating Tree Leaves (`sh_fps_fixes_summary.md:112-133`, `bodyprog_80055028.c:99-128`):**
   - Lifting `_matDist` across all `16×16` chunks submitted off-map interior room islands hidden in unused map grid slots, overflowing `16,384` `MAX_DRAW_SPLITS` (`3 FPS`) and causing z-fighting; meanwhile `Gfx_BillboardDraw` used `u16` depth while tree trunk meshes (`s16 field_18C`) dropped `< 0` wraps at `128` units (`SH_WHOLEMAP_DEPTH_RESCUE` rescues strictly `< 0`, NEVER `== 0`, preventing behind-camera `gte_divide(H,0)` spikes!), harmonizing foliage & trunks to the exact same `[100, 250]%` `SH_FAR_BASE` distance!

---

## Chapter 4 — Multi-Target Build Parity & Zero Host Pollution

- **43 Overlays as Native DLLs + Static Option (`map_overlay_loader.c`):** Keep `<windows.h>` quarantined inside `dll_loader` stubs away from Psy-Q headers, and always verify synced binaries across all distribution mirrors (`pc_port\build\`, `modded game\`, `mods\`, launchers) via SHA-256 parity checks alongside 100% self-contained `User Data/`.
