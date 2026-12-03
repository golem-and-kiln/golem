---
dewey_code: "341"
game_id: "shared"
shelf_tier: "300"
doc_kind: "engine_spec"
domain_id: "ps2_kf4_engine"
title: "341 — FromSoftware PS2 Native Port & Modernization Lessons Learned (KF4 -> Eternal Ring & Shadow Tower Abyss)"
summary: "Production-proven PC port hardening rules harvested from King's Field 4 (holyland): 120-240+ Hz vblank pacing and mouse-lead determinism, autonomous edge-spin and warp-spike guards, seamless map-slot origin-shift preservation, Win32 VRR flicker fixes, high-water-mark DMA buffer clears, decoupled half-res GL_EXT_ray_query shadows, frame-stamped HUD lifecycles, and multi-region/.chd intake prep for Eternal Ring and Shadow Tower Abyss."
tags:
  - "FromSoftware"
  - "PS2"
  - "Eternal-Ring"
  - "Shadow-Tower-Abyss"
  - "Kings-Field-4"
  - "Native-Port"
  - "Vulkan"
  - "Ray-Query"
  - "Frame-Interpolation"
  - "Mouse-Lead"
  - "VRR-Flicker"
  - "Origin-Shift"
  - "HUD-Lifecycle"
---

# 341 — FromSoftware PS2 Native Port & Modernization Lessons Learned (`KF4` $\rightarrow$ *Eternal Ring* & *Shadow Tower Abyss*)

## Chapter 1 — High-FPS (120–240+ Hz) Vblank Pacing, Timestamps & Mouse-Lead Determinism

When decoupling 30 Hz PS2 simulation (`GameLoop_Run`) from 120–240+ Hz Vulkan "pictures between", any timestamp skew across threads causes interpolated poses and mouse-lead turns to snap backward:

1. **Vblank Resync Ordering (`port/platform/kernel.c`, `vblank_start()`):**
   - When `!port_options.fast` resyncs `pace_start_wall` after a CPU/disc hitch (`now - due > 0.045`), execute the resync and call `port_video_vblank(vblank_count, due)` **before** calling `port_gs_post_vsync()`, `raise_intc()`, `wake_vsync_waiters()`, and `port_audio_sync()`, then spin/sleep until `due > port_wall_seconds()`.
   - Calling the resync afterward publishes a frame whose timestamps were recorded against the pre-hitch clock, corrupting downstream interpolation windows.
2. **Contiguous Timestamp Lookup (`port/platform/video.c`, `port_video_vblanks_at()`):**
   - Extrapolate forward from `times_newest` only when `wall_s >= t`.
   - When `wall_s < t`, walk backward through contiguous recorded `TIMES` entries (checking `time_vblank[prev % TIMES] == prev`) and clamp intra-vblank phase at `0.999999`.
   - **Why:** Extrapolating backward solely from `times_newest` across a resync jump maps recent `shown_s` timestamps into older vblanks, snapping `turn_to_hand()` backward and making `reading_time()` drop by more than `1.0` vblank (which wipes `mouse_lead.c:readings[]`).
   - Clamp `reading_time()` (`port/sdk/controls.c`) to `<= (double)port_vblank_count() + 0.999` so hitch recovery stays monotonic.
3. **Atomic Mouse-Lead Snapshots & Single-Owner `turn_to_hand()` (`mouse_lead.c`, `frame_interp.c`, `pcr.cpp`):**
   - Never read `ahead` and `hand` under two separate mutex acquisitions. Expose a single locked snapshot query (`port_mouse_lead_ahead_and_hand`) and call it from `camera_lead()` / `port_interp_picture()`.
   - In `pcr.cpp:turn_to_hand()`, clamp `effective_shown_s = (picture.shown_s >= now_s) ? picture.shown_s : now_s` and gate `TurnLead` updates on `on_time`.
   - Add `Intake::will_pump()` and skip calling `turn_to_hand()` inside `Renderer::take_picture_between()` whenever `Pump` will run `turn_to_hand()`, stopping late or stalled frames from oscillating between the ingest and pump threads.

---

## Chapter 2 — 100% Player Camera Control & Seamless Zone Origin Shifts

First-person dungeon crawlers demand zero camera hijacking and zero visual snaps when walking across seamless dungeon boundaries:

1. **Mouse Capture Hardening & Autonomous Spin Elimination (`port/sdk/controls.c`, `port/overlay/overlay.cpp`):**
   - Gate autonomous Win32 `WM_INPUT` edge-turning (`win32_message_hook` / `apply_absolute_edge_turn`, which otherwise rotates up to `2.4 rad/s` yaw and `1.4 rad/s` pitch near viewport borders) behind explicit opt-in (`KF4_ABS_EDGE_TURN=1`, off by default).
   - Verify `was_captured = pc.captured && SDL_GetRelativeMouseMode()` before consuming `SDL_GetRelativeMouseState(&dx, &dy)` and zero `dx`/`dy` whenever uncaptured or newly captured.
   - Flush relative deltas on capture activation via `flush_relative_mouse()`, apply a `0.03 s` `capture_guard_until` grace window, and drop cursor-warp spikes (`is_capture_warp_spike()`: `abs(dx) > 250 || abs(dy) > 250`).
   - Widen `in_gameplay()` lag tolerance from `<= 2` to `<= 8` vblanks and provide `port_controls_keep_gameplay()` so multi-step background zone loads (`map_load_state.step >= 1 && map_load_state.step < 5` while `player_control != 0 && !paused && !(update_hold_flags & 1)`) never release mouse capture mid-walk.
   - In `port_overlay_draw()` (`overlay.cpp`), synchronize `ImGui_ImplSDL2_SetMouseCaptureMode` and `ImGuiConfigFlags_NoMouseCursorChange` **before** early-returning on `if (!port_overlay_visible())`, otherwise closing the menu can leave ImGui mouse capture desynchronized.
2. **Seamless `Map_MakeCurrent` Origin-Shift Preservation (`game/frame_interp.c`, `port/platform/frame_interp.c`, `port/render/part_moves.cpp`):**
   - FromSoftware PS2 seamless zone transitions (`Map_MakeCurrent`) flip `current_map_slot` and shift active coordinates by `-map_load_state.position`. Generic threshold detectors (`interp_cameras_cut()`) misclassify this translation as a camera cut, killing frame interpolation and mouse-lead for 1–2 frames at cave/doorway boundaries.
   - Emit explicit `PORT_FRAME_INTERP_SHIFT_X/Y/Z` marks when `current_map_slot` flips.
   - In `frame_interp.c`, parse those shift marks onto `Walk.origin_shift[3]` / `has_origin_shift`, shift `pending.before.eye` and recompute `pending.before.t` inside `port_interp_vsync()`, and disable `objects_before` pairing across shifted frames instead of triggering a hard cut.
   - In `PartMoves` (`part_moves.hpp`/`.cpp`), flag `origin_shifted_` on shifted frames to skip invalid world-space object pairing while keeping eye-space viewmodel (`arm`) interpolation intact.

---

## Chapter 3 — Windows Vulkan VRR Presentation, DMA Packet Bandwidth & VRAM Resilience

1. **Eliminating Borderless / VRR Monitor Flicker (`port/platform/present_vk.cpp`):**
   - Chain `VkSurfaceFullScreenExclusiveInfoEXT` (`VK_FULL_SCREEN_EXCLUSIVE_DISALLOWED_EXT`) + `VkSurfaceFullScreenExclusiveWin32InfoEXT` (`MonitorFromWindow(..., MONITOR_DEFAULTTONEAREST)`) into `VkSwapchainCreateInfoKHR` on Windows so DWM does not aggressively promote/demote borderless flip presentation and trigger subtle G-Sync/FreeSync brightness flicker. Fall back cleanly with `pNext = nullptr` if `vkCreateSwapchainKHR` rejects it.
   - Prefer `VK_PRESENT_MODE_MAILBOX_KHR` ahead of `VK_PRESENT_MODE_IMMEDIATE_KHR` when VSync is disabled.
2. **High-Water-Mark DMA Packet Buffer Clearing (`patches/game/gfx.patch`, `Packet_SwapBuffers`):**
   - When expanding PS2 `VIF1`/`GIF` packet buffers for extended draw distance (e.g., `PC_PACKET_BUFFERS_SIZE = 0x1000000`, `16 MB` total / `8 MB` half-buffers), keeping retail `memset(packet_next, 0, half)` wastes huge CPU bandwidth at 30+ Hz or under load hitches.
   - Track `packet_buffer_used_bytes[packet_fill_index]` from `packet_quadwords_used * 16` and clear only `used + 4096` (clamped between `0x10000` and `half`).
3. **Mapped VRAM Host Fallback (`pcr_between.cpp`, `pcr_native.cpp`, `pcr_rt.cpp`):**
   - Whenever allocating `BufferDomain::LinkedDeviceHost` mapped ring/staging buffers fails, immediately retry with `BufferDomain::Host` rather than failing initialization or dropping geometry.
4. **`TEX0.TBW == 0` Defensive Derivation (`pcr_textures.cpp`):**
   - Guard against retail GS streams leaving `TBW == 0`: if `key.tbw == 0 && key.tw_log2 >= 6`, derive `key.tbw = 1u << (key.tw_log2 - 6)`.

---

## Chapter 4 — Atmospheric Lighting & Decoupled Hardware Ray-Query Shadows Over `Native Draw`

1. **Skybox-Safe Ambient & Firelight Shaping (`game/mod_lighting.c`):**
   - Build a sky light-block bitmask from draw records (`recs[r].flags < 0` on `light_block_index < 32`) and leave sky and full-bright blocks (`amb_max >= 0.85f`) untouched so outdoor domes never darken or shift hue.
   - Separate cool/unlit ambient from warm fire-lit blocks, amplify warm point lights (`fire_pt_radius_mult = 1.50f`, `fire_pt_radius_cap = 850.0f`), and enforce an ambient floor for first-person held arms/weapons (`held_amb_floor = 0.42f`) so weapons remain legible in dark corners.
2. **Decoupled Half-Resolution `GL_EXT_ray_query` Shadows & RTAO (`port/gs/pc/pcr_rt.h/.cpp`, `pcr_rt_shadows.h`, `pcr_canvas.cpp`, `pcr_native.cpp`):**
   - Keep all existing raster shaders untouched; inject a single `RD_ND_RT_PASS` (`RT_WORLD_PASS_MARK`) between the 3D world pass and 2D HUD.
   - Gather only opaque `RD_VF_PACKED16` geometry (`ABE == 0` and `alpha_hi >= 0x40`) during base world draws (`!shadow && cam.projection == 0 && cam.mode == 0 && (d.flags & RD_DRAW_FAR_Z) == 0 && walk_ != PartWalk::picture`) into a `weak_ptr`-indexed BLAS cache (`RT_MAX_BLAS_CACHE = 16384`).
   - **Amortize BLAS construction** with hard per-frame caps (`MAX_BLAS_PER_FRAME = 24`, `MAX_TRIS_PER_FRAME = 16384`) fed by an 8-slot build staging ring (`RT_BUILD_RING_SLOTS = 8`) so entering a new dungeon area never spikes frame times.
   - Hash the active TLAS via FNV-1a over BLAS device addresses + row-major `3x4` transforms (converted from column-major `RdDraw::model`) and rebuild `cached_tlas_` only when BLASes were newly built or the instance hash/count changed.
   - Trace rays at half resolution (`pcr_rt_shadows.comp` / `pcr_rt_shadows_ms.comp`) by reconstructing world position from depth + `inv_view` + `screen_xy`/`screen_z` + `Picture` interpolation state, run a depth-aware bilateral denoiser (`pcr_rt_denoise.comp`), and composite cleanly (`pcr_rt_apply.frag` / `pcr_rt_apply_mul.frag`).

---

## Chapter 5 — Custom HUD Lifecycles, Zero-Alloc Prop Flashes & Prep for *Eternal Ring* / *Shadow Tower Abyss*

1. **Frame-Stamped Overlay HUD Lifecycle (`game/mod_combat_overhaul.c`):**
   - Custom ImGui/native HUD overlays (such as floating enemy health bars) must not rely solely on stateful clear hooks. Clear `s_float_bar_valid` / `s_float_bar_frame` at the top of the per-frame update path, stamp `frame_counter`, expire stale snapshots whenever `(u32)(frame_counter - s_float_bar_frame) > 2u`, and gate readback on `player_state.hp_now > 0`, `player_state.death_timer == 0`, `!game_status.paused`, all menu run steps `== 0`, and retail `map_draw_state.hud_shown != 0` so combat widgets disappear immediately on death/retry/title screens.
2. **Zero-Allocation Hit-Flash Ring (`game/mod_combat_overhaul.c`):**
   - To visually signal breakable map props (`~0.1 s` / `3` frames at 30 Hz via `map_obj_flash_frames = 3`) without mutating shared map light blocks across props, copy the struck prop's `MapLightBlockVectors` into a 16-byte-aligned static ring (`s_flash_lights[16]`), tint/brighten it, and bind that ring slot for the prop's draw call.
3. **Multi-Region Disc Filename Fallbacks (`port/platform/disc.c`):**
   - Wrap exact ISO path lookups (`find_exact`) inside `port_disc_find()` with known regional aliases (e.g., `\IOPRP224.IMG` $\leftrightarrow$ `\IOPRP242.IMG`) so NTSC-U, PAL, and JP/translated discs boot from one binary cleanly.
4. **Immediate Transfer Checklist for *Eternal Ring* (`2000`) & *Shadow Tower Abyss* (`2003`):**
   - Both titles share FromSoftware's PS2 first-person dungeon-RPG DNA (`$gp` monolithic EE ELF, resident `.vudata` VU1 shaders, sector-aligned archives, DualShock 2 analog pressure/camera controls, and dungeon lighting blocks).
   - Before running `intake_ps2_iso.py` on either staged title (`games/Eternal Ring/Eternal Ring.chd` and `games/Shadow Tower Abyss/Shadow Tower Abyss (Japan) (T-En by Mord of Swoonlight v1.0).chd`), extract each `.chd` to a standard `.iso` (via `chdman extractdvd`) inside `PlayStation 2/games/ISO/` while leaving the `.chd` archives untouched, then apply Chapters 1–5 from day one of their native PC bringup.
