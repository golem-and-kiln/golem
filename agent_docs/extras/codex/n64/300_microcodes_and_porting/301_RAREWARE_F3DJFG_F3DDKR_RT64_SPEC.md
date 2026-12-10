# 301 — Rareware `F3DJFG` / `F3DDKR` Microcode & `RT64` Integration Spec

> **Shelf:** N64 Microcodes & Rendering (`300_microcodes_and_porting`)  
> **Reference Port Implementation:** [`pc port/Jet Force Gemini (U) [!]/port/rt64_gbi_f3djfg.cpp`](../../../../pc%20port/Jet%20Force%20Gemini%20(U)%20[!]/port/rt64_gbi_f3djfg.cpp)

---

## 1. `F3DJFG` Command Packet Layout (Verified from JFG Decomp)

Rareware's `F3DJFG` (evolution of *Diddy Kong Racing*'s `F3DDKR`) diverges from standard `F3D` / `F3DEX`:

| Opcode | Command | Layout & Semantics |
| :--- | :--- | :--- |
| **`0x01`** | `G_MTX` (`jfgMatrix`) | `flags = p0(16, 8)`: `dstSlot = flags & 7`, `doMul = (flags & 0x80) != 0`, `srcSlot = (flags >> 3) & 7`. `w1` is segmented + `dmaOffsetMtx`, aligned `& 0x00FFFFF8`. `0x01000040` loads ViewProj into slot `0`; `0x01010040` loads CPU-premultiplied `model * ViewProj` into slot `1`; `0x01020040` loads 2D sprite/billboard matrix into slot `2`; `0x01810040`..`0x01830040` multiply bone matrices with slot `0` into slots `1..3`. |
| **`0x02`** | `G_SETPOS` / Tex Offset Table | `0x02000050` loads a `u16` offset table (`count = p0(0, 16) >> 1`, default `40`, up to `64` entries for animated model textures). Added sequentially to `G_SETTIMG` (`0xFD`) addresses until the next `0xBF` resets `texOffsetEnabled = false`. |
| **`0x03`** | `G_MOVEMEM` | `0x03800010` loads standard `Vp_t` viewport (`F3D_G_MV_VIEWPORT`). |
| **`0x04`** | `G_VTX` (`jfgVertex`) | **10-byte vertices** (`s16 x, y, z; u8 r, g, b, a` — no per-vertex ST): `count = p0(19, 5)` (`0` means `32`), `dstIndex = p0(9, 7)`. **Critical:** `(fromSegmented(w1) + dmaOffsetVtx) & 0x00FFFFFFU` — **never** use `fromSegmentedMasked` (`& 0x00FFFFF8`), because 10-byte stride vertices are 2-byte aligned, not 8-byte aligned! |
| **`0x05`** | `G_DMATRI` (`jfgDmaTri`) | `count = p0(20, 4) + 1` **16-byte triangles** (`u8 flags, v0, v1, v2; s16 s0, t0, s1, t1, s2, t2`). `w1` is already full segmented/physical (**do NOT** add `dmaOffsetVtx`). Bit `flags & 0x40` disables culling; otherwise back-face cull (`0x00002000`). UVs are applied per-face via `modifyVertex(..., G_MWO_POINT_ST, ...)`. |
| **`0x07`** | `G_DMADL` (`jfgDmaDl`) | Inline tile/sub-DL array of `count = p0(16, 8)` commands (`0` falls back to `p0(0, 16) >> 3`) starting at `fromSegmented(w1) & 0x00FFFFFFU`. |
| **`0xBC`** | `G_MOVEWORD` | `type = p0(0, 8)`: `0x02` = `G_MW_BILLBOARD` (`w1 != 0` enables billboard offset mode); `0x0A` = `G_MW_MTX_SELECT` (`activeSlot = (w1 >> 6) & 7`). Other types delegate to `GBI_F3D::moveWord`. |
| **`0xBF`** | `G_DMA_OFFSETS` | **Replaces `F3D_G_TRI1`!** Sets `dmaOffsetMtx = w0 & 0x00FFFFFF`, `dmaOffsetVtx = w1 & 0x00FFFFFF`, and disables `texOffsetEnabled`. |

---

## 2. Critical `RT64` Gotcha #1: `RSP::modifyGeometryMode(offMask, onMask)` Uses Keep-Mask `&=`

In `toolchain/n64/rt64/src/hle/rt64_rsp.cpp:886-891`:
```cpp
void RSP::modifyGeometryMode(uint32_t offMask, uint32_t onMask) {
    uint32_t &geometryMode = geometryModeStack[geometryModeStackSize - 1];
    geometryMode &= offMask;
    geometryMode |= onMask;
    state->updateDrawStatusAttribute(DrawAttribute::GeometryMode);
}
```
`offMask` is a **bitwise-AND keep mask**, NOT a bit-clear mask!
- **Bug:** Calling `rsp->modifyGeometryMode(rsp->cullBothMask, 0x00002000U)` runs `geometryMode &= 0x00003000U`, silently wiping `G_ZBUFFER` (`0x1`), `G_SHADE` (`0x4`), `G_SHADING_SMOOTH` (`0x200`), and `G_FOG` (`0x10000`). That breaks depth sorting (ceilings drawing in front of heads, faces overlapping themselves) and turns shaded models into flat or solid-blue silhouettes!
- **Fix:**
  - Inside `jfgDmaTri` triangle loop:
    ```cpp
    if ((flags & 0x40U) != 0U) {
        rsp->clearGeometryMode(rsp->cullBothMask);
    } else {
        rsp->modifyGeometryMode(~rsp->cullBothMask, 0x00002000U /* F3D G_CULL_BACK */);
    }
    ```
  - Restore at end of `jfgDmaTri` via **`rsp->modifyGeometryMode(0U, savedGeom);`** (do **not** assign `geometryModeStack[...] = savedGeom` directly, because that skips `updateDrawStatusAttribute(DrawAttribute::GeometryMode)`).

---

## 3. Critical `RT64` Gotcha #2: Billboard `MVP` Matrix Clobber (`G_MW_BILLBOARD`)

In `camDrawBillboardSprite` (`camera_spline_4.c:48-58`), Rare emits:
1. Vertex `0` via `0x04` while `billboard == 0` -> establishes `tlState.vtx0Transformed` in clip space.
2. `0x01020040` -> loads 2D rotation/scale matrix into matrix slot `2` (`tlState.matrices[2]`).
3. `0xBC000002` (`G_MW_BILLBOARD = 1`), then sprite quad `0x04` + `0x05`.

- **Bug:** Calling `rsp->computeModelViewProj()` inside the `isBillboard` branch of `jfgVertex` overwrites `rsp->modelViewProjMatrix` with `modelMatrixStack * viewProjMatrix` (e.g. a nearby character's bone matrix!) and leaves stale `modelViewProjChanged` state, turning billboard light flares into giant screen-spanning translucent shards.
- **Fix:** Inside `if (isBillboard)`:
  - Set `rsp->modelViewProjInserted = false;` and `rsp->modelViewProjChanged = false;` — **never** call `rsp->computeModelViewProj()`.
  - Transform billboard vertices with `tlState.matrices[tlState.activeSlot & 7U]` (`w = 0.0f` offset added to `tlState.vtx0Transformed`), unproject back with `invViewProj` for `posFloats`, and use `rsp->extended.viewProjMatrix` as `worldTransform`.

---

## 4. Widescreen Fullscreen Orthographic Overlays (`1px Scissor Gap` + `G_EX_ASPECT_STRETCH`)

Under `AspectRatio::Expand`, `RT64::ProjectionProcessor` (`rt64_projection_processor.cpp:85-101`) and `RT64::FramebufferRenderer` (`rt64_framebuffer_renderer.cpp:1488-1508`) decide whether an `Orthographic` / `Perspective` projection spans widescreen based on:
- `coversWholeWidth = (intersectionRect.ulx <= fbPair.scissorRect.ulx) && (intersectionRect.lrx >= fbPair.scissorRect.lrx)`
- `viewportOrigin == G_EX_ORIGIN_NONE` and `curProjGroup.aspectMode`.

In Jet Force Gemini, 3D rendering (`camSetView` in `camera_spline.c:290,318`) emits `G_SETSCISSOR(0, 0, 320, 240)` -> `fbPair.scissorRect = [0, 0, 1280, 960]`. Before 2D/UI, `camResetView` (`camera_spline_ops.c:16-22`) emits `G_SETSCISSOR(0, 0, width-1, height-1)` -> `[0, 0, 1276, 956]` — **1 pixel (4 subpixels) narrower/shorter** than `fbPair.scissorRect`.
- **Root Cause:** Because `1276 < 1280`, `coversWholeWidth` evaluates to `false`, forcing `useWideViewport = false`, `projInvRatioScale = 1 / aspectRatioScale` (`0.75` at 16:9), `triangles.screenScale.x = 0.75`, and 4:3-clamped `viewportClip` + `triangles.scissor`. That defeats **both** `G_EX_ASPECT_STRETCH` alone (still scaled & clipped to 4:3) and scaling vertex `objPos.x` alone (ellipse widens, then gets hard-clipped at the 4:3 pillar borders + misses the bottom 1px row).
- **Verified Fix Pattern (isolate mask draw in its own wide projection):**
  1. In `jfgVertex`, detect the exact 4:3 ortho fullscreen mask (`!isBillboard`, `Projection::Type::Orthographic`, `dstIndex == 0`, `count == 9`, black `(-160,120)..(160,-120)` corners), flush pending geometry, call `rdp->pushScissor()`, and expand scissor to cover `fbPair.scissorRect` and `fbPair.colorImage.width * 4` (`[0, 0, 1280, 960]`).
  2. Push a projection matrix ID with `G_EX_ASPECT_STRETCH` via `rsp->matrixId(..., G_EX_ORDER_LINEAR, G_EX_ASPECT_STRETCH, ...)` and set `rsp->projectionMatrixChanged = true;` while keeping raw `v.x, v.y` vertex positions unscaled.
  3. Immediately after the mask's `jfgDmaTri` (with an `endPendingVignetteWide` safety guard at top of `jfgVertex`), call `state->flush()`, `rdp->popScissor()`, `rsp->popMatrixId(1, true)`, and `rsp->projectionMatrixChanged = true` so subsequent HUD/menu elements (`START`, `PRESS START`) draw in their own centered, unstretched 4:3 projection.
- **Generalized Universal Overlay & Rect Widescreen Fix:**
  - Beyond the Start Screen vignette, JFG emits multiple fullscreen fades, wipes, and vignette quads at `[-hw..+hw, -hh..+hh]` as well as fullscreen `FillRect`/`TexRect` commands whose bottom-right coordinates are `(fbW-1, fbH-1)` (and `SetScissor(0, 0, fbW-1, fbH-1)`).
  - In [`rt64_gbi_f3djfg.cpp`](../../../../pc%20port/Jet%20Force%20Gemini%20(U)%20[!]/port/rt64_gbi_f3djfg.cpp): register `jfgSetScissor`, `jfgFillRect`, `jfgTexRect`, and `jfgTexRectFlip` to snap `(fbW-1, fbH-1)` -> `(fbW, fbH)`, and generalize `isFullscreenOrthoOverlay` with deferred `endPendingOrthoWide` so all fullscreen ortho overlays stretch seamlessly to 16:9 with zero 4:3 vertical cutoffs while menus/HUD elements remain 4:3 centered.

---

## 5. Spherical Aspect Ratio & 60 FPS Pacing Architecture (Verified Reference & Port)

- **Read-Only Vanilla Reference:** [`reference_library/Jet Force Gemini PC (jfg-pc-port)`](../../../../reference_library/Jet%20Force%20Gemini%20PC%20(jfg-pc-port)) (`VibinToast/JetForceGemini-Recompiled`, GNU GPL v3.0).
- **Spherical Planets / FOV Ratio Fix ([`jfg_libultra_shims.cpp`](../../../../pc%20port/Jet%20Force%20Gemini%20(U)%20[!]/port/jfg_libultra_shims.cpp)):**
  - `RT64::VI::viewRectangle()` always returns `{0, 0, 1, 1}`, ignoring N64 `VI_Y_SCALE = 240/180` CRT letterbox compression. When `gEngineStateVar_361` (`0x800FECA8`) has bit `0` set (`vi_mode & 1`), JFG pre-squeezes 3D projection ratios (`camSetFOV` / cached `gEngineStateVar_224` at `0x800FB078`), making planets appear narrow/squashed horizontally in RT64.
  - Clearing `0x800FECA8 & ~1` unconditionally and invalidating `0x800FB078 = 0` keeps 3D aspect ratios circular/uncompressed across cutscenes and gameplay.
- **60 FPS Pacing & Stability ([`port/jfg_frame_rate.cpp`](../../../../pc%20port/Jet%20Force%20Gemini%20(U)%20[!]/port/jfg_frame_rate.cpp), [`port/main.cpp`](../../../../pc%20port/Jet%20Force%20Gemini%20(U)%20[!]/port/main.cpp), [`port/rt64_context.cpp`](../../../../pc%20port/Jet%20Force%20Gemini%20(U)%20[!]/port/rt64_context.cpp)):**
  1. **`cfg.message_queue_control.requeue_si = false`:** JFG's controller SI queue holds 1 message (`OS_MESG_NOBLOCK`). With `requeue_si = true` (the `ultramodern` default), a surplus SI message causes the cooperative idle thread to dequeue/requeue continuously and starve VI retrace delivery (delivering 2 retraces together at 30 Hz instead of 1 every 16.6 ms).
  2. **Scheduler Retrace (`boot_helper_7` / `__scHandleRetrace` at `0x80050154`):** Increment `sc->frameCount` (`+0x300`) by `+1` so each 60 Hz VI counts as 2 against JFG's `frameCount >= 2` completion threshold.
  3. **Pending Swap Sync (`__scTaskReady` at `0x800509B0`):** Hold the next GFX task until the applying retrace arrives (`g_retraces != g_swap_retrace`) and `JfgRenderer_GetScreenUpdates()` advances with `JfgRenderer_GetScreenFb() == g_swap_draw_fb` (up to 4 ms yield timeout), avoiding both a stale-retrace 30 FPS stall and drawing into the still-visible framebuffer.
  4. **`viFrameSync` (`0x80054FBC`) Post-Swap Bypass:** Drain/wait at least 1 VI message, swap `otherScreen`, record pending swap state, and return `frames` immediately without JFG's extra post-swap retrace wait.
  5. **Original-Cadence Gameplay Preservation:** Gate `SquaddieControl` (`0x81011FC0`), `SquadronControl` (`0x8101670C`), `squadsModuleTick` (`0x81018350`), and `FlowerBoltControl` (`0x8110CAF8`) to 30 FPS (`g_squad_frames >= 2`), repair squadron member counts in `objDoFrees` (`0x80007A54`), and prevent `±1` truncation stall in `dAngle` (`0x80033FA4`).
  6. **N64Recomp Fallthrough Safety ([`recomp/generate_port_recomp.py`](../../../../pc%20port/Jet%20Force%20Gemini%20(U)%20[!]/recomp/generate_port_recomp.py)):** Check fallthrough continuation insertion after the final `marker` (`body[body.rfind(marker):]`) rather than anywhere in the function body, because functions like `gen_anim_data_single` (`0x8007475C`) call `gen_anim_data_epilogue` mid-function too.
