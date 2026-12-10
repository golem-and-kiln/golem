# 305 — Acclaim / Iguana N64 Engine & Porting Spec (`Turok 2/3` & `Armorines` Lineage)

> **GDDS Call Number:** `305` (Microcodes, UI & Porting Specs)  
> **Parent Shelf:** [`000_N64_GDDS_INDEX.md`](../000_catalog/000_N64_GDDS_INDEX.md)  
> **Master Entrypoint:** [`agent_docs/GDDS.md`](../../../../GDDS.md)  
> **Proven On:** *Armorines - Project S.W.A.R.M. (U) [!]* (`NARE`, `F3DEX2.NoN fifo 2.05`, `.ext1` TLB overlays)  
> **Applies To:** Acclaim / Iguana Austin & London N64 titles sharing the Turok 2 engine architecture (*Armorines*, *Turok 2: Seeds of Evil*, *Turok 3: Shadow of Oblivion*, *Turok: Rage Wars*, *South Park*, *Shadow Man* lineage).

---

## 1. Virtual Memory & `.ext1` TLB-Mapped Overlays (`osMapTLB` / `osUnmapTLB`)

- **KUSEG Mapped Segment (`0x002xxxxx` / `0x004xxxxx`):** Acclaim N64 engines execute dynamic `.ext1` segments mapped through hardware TLB entries rather than flat KSEG0 (`0x80xxxxxx`) addresses.
- **Bridge Requirements (`port_recomp.toml` & `*_libultra_shims.cpp`):**
  - Intercept `osMapTLB`, `osUnmapTLB`, `osUnmapTLBAll`, and engine VM mappers (`SysInit_Update_0030` / `SysInit_Update_0031`) to track active virtual-to-physical TLB translations (`ArmTlbEntry`).
  - When C/C++ port hooks inspect pointers inside `.ext1` (`0x002xxxxx`/`0x004xxxxx`), avoid raw host pointer dereferences — read through RDRAM/TLB helpers (`MEM_W` / resolved KSEG0 translation) so TLB-mapped structs (`SwarmMenuItemDef`, `SaveManager` state) never fault.
  - During quiescent `miniz` savestates (`F5`/`F9`), capture/restore the full 8 MB RDRAM including `[0x80000000, 0x80000400)` together with caller `ctx->r29` (`current_sp`) and active TLB entries.

---

## 2. `F3DEX2.NoN fifo` Triple-FB / Double-Pool `OS_EVENT_SP` Data Race & Frame Pacing

- **Root Cause of Missing/Exploded Polygons & Flashing:**
  - Armorines allocates **3 framebuffers** (`kCoreTable_0033 = 3`) alongside only **2 display-list / matrix / vertex / viewport / streaming-asset pools** (`*buf_idx ^= 1`: `kBootTable_0027`, `gCoreState_0153/154`, `gCoreState_0150/151`, `gCoreState_0106[0..1]`, `gCoreState_0130[0..1]`, `Boot_Update_0018/20/21`).
  - Its RSP scheduler handler (`Menu_Update_0072`) runs immediately upon receiving **`OS_EVENT_SP`**: it calls `Boot_Update_0021(frame_matched)` (unpinning and evicting streaming asset cache slots) and signals `osSendMesg(task->msg_q, task->msg)` so the game CPU immediately overwrites the active pool's matrices, vertices, and display list.
  - If `ultramodern/src/events.cpp` calls `sp_complete()` **before** `renderer_context->send_dl(&task_action->task)` finishes reading RDRAM, the CPU thread mutates matrices, vertices, and assets mid-parse on `Gfx Thread`, producing missing triangles, detached limbs, and intro/model flashing.
- **Required Runtime Invariant:** In `ultramodern/src/events.cpp`, **always call `sp_complete()` strictly after `renderer_context->send_dl(&task_action->task)` returns**, immediately before `dp_complete()`.
- **Intro / Logo Frame-Pacing Fix (`rt64_context.cpp` & `main.cpp`):**
  - Use `SDL_WINDOW_VULKAN` when initializing the swapchain window, `RT64::EnhancementConfiguration::Presentation::Mode::Console`, and `RT64::UserConfiguration::RefreshRate::Original` when `fps_cap <= 60` so spinning 3D logos (Expansion Pak) and full-screen fades render smoothly without RT64 interpolation jitter or micro-stutter.

---

## 3. RNC1 / RNC2 Decompression & Hand-Written ASM Conventions

- **Non-Standard Register Clobbering & Clipped Epilogues:**
  - Acclaim's hand-written RNC1/RNC2 decompressors (`CoreList_Update_0016`, `CoreList_Step_0023`) and async decompression worker loop (`CoreTable_Update_0017`) keep live temporaries such as `$t6` across internal helper calls or fall through non-standard epilogues, breaking naive per-function recompilation.
  - Sanitize `$zero`-destination instructions emitted in disassembly/recomp scripts cleanly, patch epilogue/loop boundaries in `port_recomp.toml`, or replace RNC1 (`CoreList_Update_0016` at `0x00200C40`) with an exact native hook (`armorines_hook_rnc1_decompress`) verified 1:1 against the binary Huffman tables.

---

## 4. Audio Pacing (`osAiGetStatus` Busy-Loop & `aspMain` Indirect Branches)

- **`osAiGetStatus` FIFO Polling:** Acclaim's audio pump polls `osAiGetStatus` in a tight loop waiting for hardware DMA FIFO availability bits (`0x80000000` full, `0x40000000` DMA busy). If `osAiGetStatus` returns `0` unconditionally or stays stuck busy, the audio pump either floods/drops buffers or stalls.
  - Bridge `osAiSetNextBuffer` and `osAiGetStatus` using a real-time DMA drain deadline (`g_ai_drain_until`) plus a per-frame poll burst cap (`g_ai_polls_without_dma` / `g_ai_burst_iters`) returning hardware-accurate `0xC0000000` / `0x80000000` / `0x40000000` / `0` flags.
- **Custom `aspMain` Indirect Branches (`aspmain_rsp.toml`):** Microcode recompilation with `RSPRecomp` requires listing all 16 switch/jump-table targets in `extra_indirect_branch_targets` so audio synthesis lists never miss handlers.

---

## 5. Menu SI-Sync Deadlock & Mutually-Exclusive Pak Probe (`osMotorInit` vs. `osPfsInitPak`)

- **Post-Logo Black Screen (`MissionScript_Update_0128` at `0x00416F0C`):**
  - During frontend initialization right after the Acclaim logo, the menu controller check enters `MissionScript_Update_0128` and blocks indefinitely waiting on an already-consumed SI completion message queue.
  - Fix via `[[patches.hook]]` (`armorines_hook_menu_si_sync`) dequeuing any in-flight SI message with `OS_MESG_NOBLOCK` (`flags = 0`) instead of `OS_MESG_BLOCK`, matching actual controller-sync cadence without deadlocking on Main Menu entry.
- **Simultaneous Controller Pak + Rumble Pak Probe Workaround (`osMotorInit`):**
  - `.ext1`'s Save Manager probes temporary probe buffers (`0x80125FC0..0x80126180`) using `osMotorInit` **before** calling `osPfsInitPak`, assuming a physical N64 controller port can only hold a Memory Card *or* a Rumble Pak, never both.
  - With `ultramodern::input::Pak::ControllerAndRumblePak`, `osMotorInit` succeeds on probe handles and tricks Save Manager into thinking no Controller Pak is present. Bridge `osMotorInit` to write status `0` / error `0xFF` and return `PFS_ERR_DEVICE` (`11`) for those Save Manager probe handles while forwarding real gameplay `osMotorInit` calls normally.

---

## 6. Unified `SwarmMenu` Stack, Aggregate Controller Binding & 3D Preview Widgets

- **Aggregate-to-Port-0 Controller Mirroring:**
  - The Main Menu (`desc=0x43A16C`) reads aggregate controller `0x800F7568` (`gActorState_0073`), whereas action callbacks such as `MissionScript_InitSinglePlayerSession` scan individual port slots `0x800F77A0+` (`gActorState_0074[0..3]`) for `0x8000` (`CONFIRM`) to bind Port 0. Mirror every mouse-injected write on `0x800F7568` into Port 0 (`0x800F77A0`).
- **`item_type == 3` (`SWARM_MENU_ITEM_TYPE_MODEL`) Hitboxes:**
  - 3D character selection meshes (e.g., Tony & Myra on Choose Character, `PreviewConfig` at `0x800C3520`/`0x800C3550`) pass `(0, 0)` dummy 2D bounds to `SwarmAi_Dispatch_0112`. Project their camera-local `PreviewConfig.offset_0c` through the menu `viewport->proj_mtx_380` (`+0x380`) into centered virtual `320×240` screen boxes so each 3D character is clickable without touching dummy top-left corners.
- **Minimum Target Size & Fade-In Click Hygiene:**
  - Enforce a centered `36×16` virtual-px minimum target box for short labels (`OK`, `YES`, `NO`), discard stale pending clicks whenever the active menu pointer changes or enters `FADING_OUT`/`CLOSING`, and defer consuming LMB/RMB events during `FADING_IN` until `menu_state == 2` (`ACTIVE`).

---

## 7. `Look Spring` (`profile + 0x2F`) & Direct Mouse / `WASD` FPS Input

- **Naming Equivalence:** Pitch auto-centering in Acclaim's Turok 2/Armorines codebase is **Look Spring** (`profile + 0x2F` in `WorldEvtControlProfile`, equivalent to Eurocom *007 TWINE*'s *Look Ahead* / *Auto Level*).
- **Clean M&K Separation:**
  - Leave `OSContPad` stick neutral (`0, 0`) in `Mouse & Keyboard` gameplay; inject `W/S` (`move_y`) and `A/D` (`move_x`) after `WorldEvt_Calc_0054` while zeroing `look_yaw_00` / `curved_yaw_14` and clearing `WORLD_EVT_BTN_RESET_LOOK` (`0x8000`).
  - Disable `profile + 0x2F` (`Look Spring = 0`) while `Mouse & Keyboard` is active (restoring the user's setting if switching back to controller profiles), inject direct mouse yaw/pitch after `ActorState_Update_0035`, and normalize `actor + 0x64C` / `0x660` against `pitch_6d0` so `Math_Calc_0063` has zero camera drift.
