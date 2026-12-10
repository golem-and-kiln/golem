# 000 — Nintendo 64 GDDS Catalog (`N64Recomp` + `N64ModernRuntime` + `RT64`)

> **Master Entrypoint:** [`agent_docs/GDDS.md`](../../../../GDDS.md)  
> **Scope:** Cross-game N64 static recompilation (`N64Recomp` / `librecomp` / `ultramodern`) and `RT64` HLE graphics patterns proven in Golem N64 ports.

---

## 1. N64 Books on This Shelf

| Call # | Title | Topics Covered |
| :--- | :--- | :--- |
| **`000`** | [`000_N64_GDDS_INDEX.md`](000_N64_GDDS_INDEX.md) | Shelf index and symptom-to-fix triage table |
| **`101`** | [`101_N64_MIPS3_FR1_AUDIO_AND_WATCHDOGS.md`](../100_hardware/101_N64_MIPS3_FR1_AUDIO_AND_WATCHDOGS.md) | `SR_FR = 1` (`f_odd`), SDL2 audio pacing (`osAiGetLength`), 11-VI SP/DP watchdogs, `RT64` config invariants |
| **`301`** | [`301_RAREWARE_F3DJFG_F3DDKR_RT64_SPEC.md`](../300_microcodes_and_porting/301_RAREWARE_F3DJFG_F3DDKR_RT64_SPEC.md) | `F3DJFG`/`F3DDKR` opcodes, `modifyGeometryMode` bitwise-AND keep-mask trap, billboard slot 2 clobber, widescreen ortho vignettes |
| **`302`** | [`302_N64RECOMP_FALLTHROUGHS_AND_MULTI_ENTRY.md`](../300_microcodes_and_porting/302_N64RECOMP_FALLTHROUGHS_AND_MULTI_ENTRY.md) | Scanning & patching MIPS fallthrough functions (`Cosf` -> `Sinf`), splitting multi-entry ASM functions (`gen_anim_data`), 1-entry jump tables |
| **`303`** | [`303_GOLEM_MENU_MOUSE_UX_STANDARD.md`](../300_microcodes_and_porting/303_GOLEM_MENU_MOUSE_UX_STANDARD.md) | Golem Universal Menu Mouse UX boilerplate (`Point-to-Select`, `LMB = A`, `RMB = B`, scroll/sliders, 4:3 projection, cursor handoff) |
| **`304`** | [`304_N64_RECOMP_RT64_MUSYX_SAFEGUARDS.md`](../300_microcodes_and_porting/304_N64_RECOMP_RT64_MUSYX_SAFEGUARDS.md) | `N64ModernRuntime` + `RT64` (`RefreshRate::Original`, `Presentation::Console`, `sp_complete()` after `send_dl()`, CPU culling/scissor, SI starvation, `L3DEX` `0xAF`, Combo Pak, RDRAM F5/F9 & F8) |
| **`305`** | [`305_ACCLAIM_IGUANA_N64_ENGINE_SPEC.md`](../300_microcodes_and_porting/305_ACCLAIM_IGUANA_N64_ENGINE_SPEC.md) | Acclaim / Iguana (*Armorines* / *Turok 2/3* lineage): `.ext1` TLB overlays, `F3DEX2.NoN fifo` triple-FB/double-pool race, RNC1/RNC2 ASM, `osAiGetStatus` FIFO pump, SI-sync & pak probe, `SwarmMenu` 3D preview & Look Spring |
| **`401`** | [`401_CASTLEVANIA_LOD_RECOMP_ATLAS.md`](../400_game_indexes/401_CASTLEVANIA_LOD_RECOMP_ATLAS.md) | *Castlevania: Legacy of Darkness* (`ND4E`) RDRAM globals, unlock masks, combat/damage/knockback pipeline, NI archive & 4-character skeleton descriptors |

---

## 2. Symptom -> Call Number Quick Triage

| Observed Symptom | Most Likely Root Cause | Read Call # |
| :--- | :--- | :--- |
| **Game hangs / shows `SP CRASHED` / `DP CRASHED` overlay** | N64 11-VI (~183 ms) hardware timer tripping on Vulkan shader compile / window stalls | **`101` §3** |
| **3D scene collapses to 1px line / `0` transforms** | MIPS3 64-bit FPU mode missing (`FR = 0`, `ctx->f_odd` aliases `$f0.u32h`, e.g. `$f13 = 65536.0f` reads `0.0f`) | **`101` §1** |
| **Music / audio plays at ~75–85% speed** | Large SDL audio buffer (1024+) + un-cushioned `osAiGetLength()` polling + Windows timer jitter + `samples[i ^ 1]` lane order | **`101` §2** |
| **All 3D geometry explodes to screen center / vanishing point** | Missing Rareware `F3DJFG`/`F3DDKR` `0xBF` DMA offsets or `& 0x00FFFFF8` masking corrupting 10-byte vertex alignment | **`301` §1–2** |
| **Whole 3D scene has a ~45° diagonal shear/stretch** | MIPS fallthrough `Cosf` / `mathCos` / `mathCosInterp` returning stale `$f0` (`cos(θ) == sin(θ)`) without calling `Sinf` | **`302` §1–2** |
| **No Z-buffering / flat triangles / whole character turns solid silhouette** | `RSP::modifyGeometryMode(offMask, onMask)` uses `geometryMode &= offMask` (keep-mask, NOT clear-mask) — passing `cullBothMask` wipes `G_ZBUFFER`/`G_SHADE`/`G_SHADING_SMOOTH` | **`301` §3** |
| **Giant translucent cone/shard triangles shooting from lights or sprites** | Billboard (`G_MW_BILLBOARD`) calling `rsp->computeModelViewProj()`, overwriting the 2D billboard slot matrix with `model * viewProj` | **`301` §4** |
| **4:3 black circle/vignette overlay lets 3D corridor poke out on 16:9 sides** | `camResetView` sets `(width-1, height-1)` scissor (`1276 < 1280` vs `fbPair.scissorRect`), failing `coversWholeWidth` and clipping to 4:3; isolate mask with full-width `pushScissor()` + `matrixId(..., G_EX_ASPECT_STRETCH)` then pop after `jfgDmaTri` | **`301` §4** |
| **Can't point/click with mouse in game menus or cursor stays locked in menus** | Missing menu-state cursor capture handoff (`!in_menu` check), `4:3`-in-widescreen projection, or hover/pulse injection (`Point-to-Select`, `LMB = A`, `RMB = B`) | **`303`** |
| **Animated character skeletons don't move / crash on jump table** | Multi-entry hand-written ASM bone function (`gen_anim_data`) stubbed or split mid-fallthrough, or sibling-overlay / 1-entry jump table un-recompiled | **`302` §3–4** |
| **Missing/exploded polygons & flashing across intro / 3D models** | `ultramodern/src/events.cpp` fires `sp_complete()` *before* `send_dl()` reads RDRAM while triple-FB/double-pool `F3DEX2.fifo` engines (`Menu_Update_0072`) immediately recycle active matrices/vertices/cache | **`304` §3 / `305` §2** |
| **Intro/logo micro-stutter or 3D jitter at 60 Hz** | `RefreshRate::Manual`/`Display` enabling `GameFrame::match()` interpolation without `G_EX` IDs, or missing `Presentation::Mode::Console` + `SDL_WINDOW_VULKAN` | **`304` §3 / `305` §2** |
| **Flashing mouse cursor over Vulkan borderless fullscreen** | Non-PoT cursor surface forcing software cursor, `SDL_GetTicks() \| 1u` unsigned underflow on even ms, or missing `*_Cursor_Reapply()` / `ImGuiConfigFlags_NoMouseCursorChange` | **`304` §4 / `303` §1** |
| **0-DL black screen at boot while VI & audio run** | Synchronous `osContStartReadData` starves lower-priority main thread into 0-DL deadlock (*Body Harvest* -> use async VI-paced SI bridge); or TLB/RNC1 decompression stall | **`304` §3 / `305` §1,3** |
| **Black screen right after logo / menu transition hangs** | Blocking SI sync wait in menu entry (`MissionScript_Update_0128` -> `OS_MESG_NOBLOCK`), or `.ext1` TLB pointer dereferenced without translation | **`305` §1,5** |
| **Launch crash (`0xc0000005`) in `audio_queue_samples` / `osAiSetNextBuffer`** | Signed `s16` `(target - (osAiGetLength() >> 2))` underflows negative (`0xFFFFFFC0`) when SDL queued audio exceeds window; clamp `get_frames_remaining()` & buffer len | **`304` §2** |
| **Total audio silence or `ALParam` crash once audio starts** | `alSynAddPlayer` mislabeled (`osGetIntMask`) or `alSynAllocParam` in `[patches] ignored`, or Acclaim tight `osAiGetStatus` FIFO poll loop / missing `aspMain` branch targets | **`304` §2 / `305` §4** |
| **Crash mid-display-list on `G_LOAD_UCODE` (`0xAF`)** | Unhandled `F3DEX 1.21 -> L3DEX 1.21` switch (`0xB5` `G_LINE3D`); register `GBIUCode::Unknown` (`GBI_RDP \| GBI_F3DEX`) with safe `0xB5` no-op | **`304` §3** |
| **Low FPS / 4-retrace stutter despite fast RT64 frames** | `requeue_si = true` starving VI retraces behind idle spinning | **`304` §3** |
| **Mouse works on Main Menu but fails on Choose Character / submenus** | Aggregate controller (`0x800F7568`) not mirrored to Port 0 (`0x800F77A0`), `item_type == 3` 3D preview widgets have dummy `(0,0)` boxes, or `FADE_IN` consumes clicks early | **`303` §7 / `305` §6** |
| **Mid-level cutscenes instantly skip when clicking** | Blanket `!in_fps && !in_menu` check injects `START \| A` during cutscenes; gate strictly on positive splash/title/credits/demo states + cutscene-entry grace window | **`303` §5** |
