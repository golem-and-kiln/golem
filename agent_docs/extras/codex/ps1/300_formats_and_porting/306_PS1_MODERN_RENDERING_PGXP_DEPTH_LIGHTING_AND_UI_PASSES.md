---
dewey_code: "306"
game_id: "shared"
shelf_tier: "300"
doc_kind: "format_and_porting_spec"
domain_id: "ps1_rendering"
title: "306 — Modern PS1 Rendering on PC: PGXP, Z-Buffer Hybrid Depth, Lighting & UI Ortho Isolation"
summary: "How to eliminate PS1 jitter, Z-fighting, cropped viewmodels, and broken HUD/lighting on modern OpenGL/Vulkan GPUs: PGXP shadow propagation, unquantized W, 24-bit depth rescue, g_PsxUIOrthoPass UI isolation, Hor+ aspect scaling, PolyIsAllOob culling, and high-FPS camera decoupling."
tags:
  - "PS1"
  - "PGXP"
  - "Rendering"
  - "OpenGL"
  - "Vulkan"
  - "Widescreen"
  - "UI-Isolation"
---

# 306 — Modern PS1 Rendering on PC: PGXP, Z-Buffer Hybrid Depth, Lighting & UI Isolation

> **Applies To:** Upgrading PS1 ports (`S6`) to 4K/16:9/60–240 FPS modern GPUs without breaking PS1 visual grammar.

---

## Chapter 1 — Sub-Pixel Precision Without Texture Swim (`PGXP` Architecture)

On original PS1, `RTPS`/`RTPT` rounds vertex X/Y coordinates to integer pixels (`s16`) inside `SXY0..2`, causing walls and floors to "boil" and warp when upscaled past 320×240.

### 1. Address-Exact Shadow Propagation (`Shadow_Copy`)
1. When GTE computes a screen projection (inside `RotTransPers` / custom `gte_stsxy3c` hooks), compute full floating-point `(ppx, ppy, ppw)` and write it into a **shadow hash table keyed by destination RAM address + exact packed `u32` value** (`PGXP_StoreAddr` / `Shadow_Put`).
2. Whenever world/model drawers copy packed `s16` screen words (`*dst = *src`) from temporary GTE scratch arrays into `POLY_GT3`/`POLY_GT4` packets, invoke `Shadow_Copy(dst, src)` so exact floating projections travel atomically with the vertex word!
3. At `MakeVertexTriangle` / `MakeVertexQuad`, query `Shadow_Get(prim_vert_addr)`. Because lookup matches `(address, 32-bit packed XY)`, stale pointers never mismatch!

### 2. Three Critical PGXP Failure Modes & Exact Fixes
1. **Perspective / Affine Half-Tear at Grazing Edges:** If 1 vertex of a triangle/quad falls behind/on the near plane (`ppw <= 0.0f`) while its siblings remain perspective-valid, mixing `ppw > 0` with `ppw == 0` shears the primitive violently! **Fix:** Force the *entire* polygon to consistent affine (`ppw = 0.0f`) whenever any vertex lacks valid `ppw`, **unless** a dedicated view-space near-plane clipper (`PgxpNearClipEligible` / `VmNearClipWillHandle`) is splitting that straddling polygon!
2. **Distant Seam Cracking (`g_PgxpUseUnquantizedDepth`):** Clamping `W` to the 16-bit `SZ3` register makes shared adjacent triangles diverge slightly in `1/W`. Store the unquantized GTE accumulator depth (`m_mac3 >> 12`) as `W` so shared edges stay watertight!
3. **PGXP Misses Dropping Fragment Filtering (`geom3d` Marker):** If shader anisotropic/bilinear filtering or per-pixel lighting relies on a per-vertex GTE marker (`geom3d`), remember PGXP misses ~15–18% of vertices (cutscenes, pre-baked buffers). Stamp **`geom3d = 1.0f` for the entire primitive** when any vertex resolves OR when the current frame/pass is known-3D (`g_PsxFrame3dClass && !OtBucketIsUi2d() && !g_PsxUIOrthoPass`)!

---

## Chapter 2 — Combining Ordering Tables with Modern Depth & Far Projection

### 1. Depth Rescue + Per-Primitive True Z (`PsyX_SetNextPrimSz`)
- PS1 engines compute sort depth in fixed point (`s16` view Z or `OTZ`, wrapping negative past ~128 units).
- **Critical Trap (`< 0` vs `<= 0`):** Past-128-unit wrapped far depth is strictly **`< 0`**, while `== 0` is behind-camera cull! Never rescue `depth == 0`, or `gte_divide(H, 0)` sprays `±1024` garbage triangles across the screen!
- Clamp `OTZ` against `ORDERING_TABLE_SIZE` (`SH_CLAMP_OT_DEPTH`) so emulated `SZ` overflows never write past the end of `ot[]`, rescue `depth < 0` into the last OT bucket so submission stays intact, and supply true un-clamped per-vertex `SZ` (`PsyX_SetNextPrimSz` / `Pc_ModernDepth_Apply`) so the OpenGL/Vulkan 24-bit depth buffer sorts distant polygons accurately even inside shared far OT buckets!
- Align billboard foliage and 3D mesh far culling caps to the **same world-distance constant** so tree leaves never float without trunks!

### 2. Viewmodel Near Clipping & Depth Layering
- **Replace Single-Vertex OOB Drops with `PolyIsAllOob3/4`:** On PC (with `Hor+` widescreen and close first-person viewmodels), triangles straddling screen bounds must NOT be dropped just because one vertex crosses `±1024`. Only cull when *all* vertices fall beyond the same wide guard side (`> 2048` or `< -2048`) or overflow 16-bit (`> 16384`), letting the GPU clip smoothly.
- **Viewmodel OT Self-Occlusion:** In FPS/OTS modes, forearms sit closer to the eye than hands/guns under inverted-OT depth indices (`larger OTZ = drawn first`). Tag viewmodel parts (`g_PcFpsViewmodelPart`: forearm > gun > hand OT bias) so sleeve cuffs never paint over the character's hands.

---

## Chapter 3 — Isolating 3D World Passes (`OT0`) from 2D UI / Minimap Ortho Passes (`OT2`)

When adding modern PC shaders—**per-pixel flashlights, darkness/moonlight curves, atmospheric fog, color grading, or post-FX**—every 2D UI element rendered *through PS1 Ordering Tables* (menus, minimaps, health badges, save icons) passes through the **same `GP0` primitive pipeline**!

- **The Rule:** Separate world rendering vs UI rendering cleanly at submission time via an explicit HAL state flag (**`g_PsxUIOrthoPass`** + **`OtBucketIsUi2d()`**):
  1. When submitting the world `OT` (`OT0`): `g_PsxUIOrthoPass = 0`. World lighting, moonlight darkness (`u_darkRoomDim`), flashlight spot (`u_flashlightOn`), and shader fog apply normally.
  2. When submitting the UI/minimap/pause `OT` (`OT2`) or isolated inspection/inventory passes (`g_PsyX_ForceItemDepth`): set **`g_PsxUIOrthoPass = 1`**. In the PC backend (`PsyX_GPU.cpp` / `PsyX_render.cpp`), unconditionally force `u_flashlightOn = 0`, `u_darkRoomDim = 1.0f`, `geom3d = 0.0f`, and clean orthographic projection (with separate `g_PsxWorldOrthoValid` aspect-correction gates!).
- **Why Both Flags Matter:** Gating only `u_darkRoomDim` OR only `u_flashlightOn` leaves bugs such as a dark minimap becoming *darker* when you turn the flashlight ON! Every world lighting/fog uniform MUST check `!g_PsxUIOrthoPass`!

---

## Chapter 4 — High-FPS Simulation Decoupling, `Hor+` Widescreen & Diegetic PC HUDs

1. **PS1 `Hor+` Widescreen:** Scale X screen offsets dynamically by `(screen_w / screen_h) / (4.0f / 3.0f)` *only* for 3D projection passes while preserving centered `4:3` scaling (and optional integer scaling for FMVs) on 2D `SPRT`/`TILE` HUDs, status screens, and maps.
2. **High-FPS Without Physics Breakage:** PS1 animation/collision/timers run either on `30 Hz` fixed steps or variable `g_DeltaTime`. Clamp `dt` strictly on hitch/pause resume, lock first-person mouse yaw (`0..4095` angle precision with sub-LSB float accumulator!) and pitch cleanly so 1-LSB fixed-point truncation doesn't eat small mouse moves!
3. **Rendering Native `TMD`+`TIM` Diegetic Icons on PC:** Rather than hand-drawing replacement UI icons, parse real in-game `.TIM` (respecting `clut` `(word>>6)&0x1FF` and `0x0000` vs `0x8000` cutout!) + `.TMD` meshes into offscreen high-res `RGBA8` textures at startup so HUD quick-slots, menus, and radial wheels match the game's genuine PS1 art style at 4K!
