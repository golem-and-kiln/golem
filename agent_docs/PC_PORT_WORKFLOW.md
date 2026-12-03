# Native PC Port Staging (`pc port/<RomName>/`)

> **Prerequisite:** Finish **Clean C (Stage 03)** and **Oracle Verify (Stage 04)** inside `semantic/<RomName>/` before starting the native PC port — porting a fully decompiled codebase gives noticeably better runtime performance and cleaner HAL wiring.

Use **`pc port/<RomName>/`** for everything required to build, configure, and ship the standalone Windows PC port. Golem's **PC Port** tab and **Publish** tab audit this folder directly.

## Directory Structure

```text
pc port/<RomName>/
├── CMakeLists.txt                 <-- Root native port build definition
├── CMakePresets.json              <-- Optional Ninja/Clang presets
├── cmake/                         <-- CMake helper modules
├── port/                          <-- Native PC HAL & F1 overlay layer
│   ├── include/port/settings.h    <-- Must define port_default_disc_path()
│   ├── platform/
│   │   ├── present_vk.cpp         <-- Presenter (display mode, render resolution, scaling, sharpen)
│   │   ├── video.c                <-- Frame rate cap (Native/30/60/120/240) & VSync
│   │   └── savestate.c            <-- Single-slot Quick Save (F5) / Quick Load (F9)
│   ├── gs/pc/pcr.cpp              <-- Hardware GS renderer (Render resolution, MSAA)
│   ├── sdk/
│   │   ├── controls.c             <-- Standard PS2 ↔ Xbox/Gamepad mapping (Auto / XInput / DirectInput)
│   │   └── libmc.c                <-- 8 MB folder-backed memory card
│   ├── audio/output.c             <-- Native audio driver + Master Volume / Mute
│   └── overlay/
│       ├── overlay.cpp            <-- F1 settings overlay
│       └── settings.c             <-- Portable settings.json loader/saver
├── game/                          <-- Gameplay hooks calling port_* APIs (quicksave.c)
├── patches/                       <-- Optional patch files (e.g. patches/game/core.patch, input.patch)
├── third_party/                   <-- Vendored PC dependencies (SDL2, ImGui, RT64, PsyCross, etc.)
├── tools/                         <-- Asset/shader build tools
├── userdata/
│   ├── settings.json              <-- Portable user preferences (auto-saved by Golem PC Port UI)
│   └── memcard/                   <-- Folder memory card saves
├── out/                           <-- Built Windows executable (e.g. GamePort.exe)
└── releases/                      <-- ROM-free distributable .zip packages
```

## Audited Capabilities (`PortBoilerplateAuditor`)

### PS2 Ports (12 Universal Golem Standard Checks)
- **Display (2):**
  - **Display mode & Render resolution** (`port/platform/present_vk.cpp` + overlay — Native, 240p–4K 4:3/16:9 presets, or Custom W×H; Windowed / Borderless Windowed / Fullscreen)
  - **Frame rate & VSync** (`port/platform/video.c` + overlay — Native default, plus 30 / 60 / 120 / 240 FPS and VSync)
- **Graphics (2):**
  - **Hardware PC renderer (Res / MSAA)** (`port/gs/pc/pcr.cpp` + resolution & MSAA options)
  - **Widescreen (16:9)** (`port_widescreen(` / `applyViewScreenMatrix(`)
- **Controls (2):**
  - **Gamepad mapping (XInput / DirectInput)** (`port/sdk/controls.c` + `scePadRead` — 1:1 PS2 DualShock 2 ↔ Xbox / standard gamepad mapping)
  - **In-game Settings Overlay (F1)** (`port/overlay/overlay.cpp`)
- **Saves & MC (2):**
  - **8 MB Folder Memory Card (libmc)** (`port/sdk/libmc.c` + `sceMcGetInfo`)
  - **Quick Save / Quick Load (F5 / F9)** (`port/platform/savestate.c` or `game/quicksave.c` / `port_quick_write(` — 1 slot)
- **System (4):**
  - **Audio driver + Volume / Mute** (`port/audio/output.c` + `port_sdrdrv`)
  - **Portable settings.json & Auto-ISO** (`port/overlay/settings.c` + `port_default_disc_path`)
  - **Fast-Forward (F8)** (`port/platform/kernel.c` + `video.c` + `audio/output.c` + `overlay.cpp` — emulator-style master EE clock multiplier defaulting to `3.0×`, audio playing by default, speed & audio adjustable in the F1 overlay)
  - **Built PC executable** (`out/*.exe`)

### `userdata/settings.json` Universal Keys
- `display`: `render_width` & `render_height` (`0` = Native), `display_mode` (`"windowed"` / `"borderless"` / `"fullscreen"`), `widescreen` (`bool`), `vsync` (`bool`), `frame_rate` (`"native"` / `30` / `60` / `120` / `240`), `native_msaa` (`1` / `2` / `4` / `8`), `scaling` (`"sharp"` / `"smooth"`), `sharpen` (`0.0`–`1.0`).
- `audio`: `volume` (`0`–`100`), `mute` (`bool`).
- `controls`: `input_api` (`"auto"` / `"xinput"` / `"dinput"`), `rumble` (`bool`), `deadzone` (`0.0`–`0.40`).
- `quicksave`: `save_key` (`"F5"`), `load_key` (`"F9"`), `slots` (`1`).
- `fast_forward`: `speed` (`1.5`–`8.0`, default `3.0`), `audio` (`bool`, default `true`), `key` (`"F8"`).

### PS1 & N64 Ports
- **PS1 (8 Checks):** Borderless/Fullscreen window, VSync & Frame Rate cap, Hardware PC renderer (`PsyCross`), Widescreen (16:9), Gamepad / SDL controller, Quick Save / Quick Load, Audio config, Launcher / Build.
- **N64 (`N64Recomp` + `RSPRecomp` + `N64ModernRuntime` + `RT64` Vulkan/SPIR-V — 12 Checks):**
  1. Never ship a placeholder/fake viewport. Real N64 ports execute actual recompiled game code on **`N64ModernRuntime`** (`ultramodern` + `librecomp`, installed at `toolchain/n64/n64modernruntime/`) paired with **`RT64`** (`toolchain/n64/rt64/`, built under `llvm-mingw` with `-DRT64_STATIC=ON -DRT64_DISABLE_D3D12=ON` using native Vulkan + SPIR-V shaders).
  2. **`N64Recomp.exe`** & **`RSPRecomp.exe`** (`toolchain/n64/n64recomp/build/`): map identified `libultra`/SDK symbols to `librecomp` `_recomp` OS hooks (`[patches] ignored` where replaced by `librecomp`, plus all ROM overlays for `recomp_overlays.inl`), and recompile custom RSP microcodes such as Factor 5 **MusyX** (`RSPRecomp` -> `RspUcodeFunc` registered via `recomp::rsp::set_callbacks`).
  3. **Renderer Bridge (`ultramodern::renderer::RendererContext`)**: subclass wired to `RT64::Application` (`send_dl`, `update_screen`, `update_config` syncing `display.api`, resolution scale, MSAA, widescreen/aspect ratio, refresh rate, and SDL2 Win32 `HWND` handle).
  4. **Audio & Input (`ultramodern::audio_callbacks_t`, `ultramodern::input::callbacks_t`)**: SDL2 audio output + Xbox gamepad mapper preserving any user-specified profiles/toggles and IME-safe `F1` overlay (`SDL_StartTextInput`/`SDL_StopTextInput`).
  5. **Read-Only ROM Policy**: load retail `.z64`/`.v64`/`.n64` read-only via `recomp::set_rom_contents` at runtime (byteswapping `.v64`/`.n64` -> `.z64` in RAM). Never leave retail ROM files inside `pc port/`.
  6. **Audited Checks (12/12):** Toolchain CMake (`ultramodern`+`librecomp`+`rt64`), Static Recomp & Overlays (`recomp::start`+`register_game`+`register_overlays`), RT64 `RendererContext`, `RSPRecomp` Microcode Callback, SDL2 Audio Output, Xbox Input Profile + Toggles, Read-Only ROM Loader (0 ROMs in `pc port/`), `F1` IME-Safe Overlay, `F5`/`F8`/`F9`/`F11`/`F12` Hotkeys, `userdata/settings.json` v8 + `userdata/memcard/`, `tests/` Suite, and `out/*.exe` + `SDL2.dll`.

### Emulator-Style Fast-Forward (F8) Standard
- Toggleable in-game with **`F8`** (and adjustable in the F1 Settings overlay under General + menu bar), defaulting to **`3.0×`** speed with **audio playing by default**.
- Implemented cleanly at the HAL level rather than per gameplay element:
  1. Scale master EE clock pacing in `port/platform/kernel.c` (`pace_reanchor()` whenever speed changes so transitions never hitch or catch up).
  2. Throttle `port_video_present()` in `port/platform/video.c` to ~60 Hz wall-time while fast-forwarding (so VSync doesn't cap speed) and suspend frame interpolation.
  3. Advance SPU2/IOP in `port/audio/output.c` at `speed×` in lockstep, box-averaging audio by default or muting cleanly when disabled in the F1 menu.

### SDL2 + Dear ImGui Text Input & Bug Report Wrapping Rules
- Ports that call `SDL_StopTextInput()` on window creation (to prevent desktop IMEs from stealing gameplay movement keys) **must** dynamically toggle `SDL_StartTextInput()` / `SDL_StopTextInput()` in `port/overlay/overlay.cpp` whenever `ImGui::GetIO().WantTextInput` or a text-entry modal (such as F12 Bug Report or Custom Resolution inputs) is active, because `ImGui_ImplSDL2` only calls `SDL_StartTextInput()` on Android.
- Call `SDL_StopTextInput()` again when leaving text input or closing the overlay so gameplay stays IME-free.
- `PortBoilerplateAuditor` flags `"In-game Settings Overlay (F1)"` as incomplete whenever `video.c` calls `SDL_StopTextInput()` and `overlay.cpp` uses `ImGui::InputText*` without calling `SDL_StartTextInput()`.
- Multiline text boxes (`ImGui::InputTextMultiline`, including the F12 Bug Report note editor) **must** enable UTF-8-safe word wrapping via `ImGuiInputTextFlags_CallbackEdit` (wrapping long lines at word boundaries / available width) because Dear ImGui does not wrap `InputTextMultiline` natively.

### PC Renderer Surface Upload Coalescing & Deferred MSAA Expand (`pcr_canvas.cpp`)
- Games whose MPEG-2 / software decoders upload frames as many small host-to-local tiles (e.g. 16×16 macroblocks) into a GS colour surface **must** coalesce contiguous/tiled `write_upload_into_surfaces()` writes on the CPU per surface and flush them as a single `VkImage` upload/blit before any draw, copy, read-back, surface grow, or scanout.
- In `wrote_image()`, when `!s.ms_ahead` (nothing drawn into the multisampled target since the last resolve), set `s.ms_behind = true` and defer MSAA expansion until the next 3D draw (`ensure_ms()`), avoiding hundreds of per-tile render passes on MSAA targets.

### Fast-Forward GPU Scanout Throttling (`gs.c`)
- During F8 fast-forward (`port_fast_forward() && !dump && !port_overlay_open()`), throttle `port_gs_run_vsync()` GPU scanouts (and skip non-shown extra whole-frame draws) to ~60 Hz wall-time alongside `video.c`'s present throttle, so `pcr` does not waste GPU time or block on `wait_behind_at_most()` for frames that are discarded.

### High-Refresh / VRR Paused Overlay & Vulkan Borderless Standard
- Enable `VK_KHR_get_surface_capabilities2` (instance, Win32) and `VK_EXT_full_screen_exclusive` (device, Win32 with fallback) in `pcr.cpp::present_extensions()` / `make_context()`, and only chain `VkSurfaceFullScreenExclusiveInfoEXT` (`VK_FULL_SCREEN_EXCLUSIVE_DISALLOWED_EXT`) in `present_vk.cpp::make_swapchain()` when the device supports it, preventing borderless windows on 240–500 Hz VRR/OLED displays from entering fullscreen-exclusive / VRR flicker states.
- Pace paused overlay and shader-compilation loops in `port/platform/kernel.c` with a deadline-driven period (`div / refresh_hz` targeting 100–240 Hz on `> 60` Hz displays, `1/60` s otherwise) instead of fixed `port_sleep(1/60)` + present jitter, skip the `0.5 * VBLANK_SECONDS` new-picture wait in `video.c` when `port_overlay_paused()`, and size Dear ImGui Vulkan frame buffers (`MinImageCount` / `ImageCount`) to `FRAMES + 2`.

### Movie Audio FIFO & Device-Stall Safeguards (`port/audio/output.c`)
- Read/write `last_callback` atomically and evaluate `int32_t since = (int32_t)(SDL_GetTicks() - ...)` so SDL audio callback updates cannot underflow an unsigned subtraction into a false `DEVICE_STALL_MS` fallback.
- On `movie_mode` FIFO underruns, apply a short fade-out ramp on the tail and reset `movie_primed = 0` so playback re-primes cleanly instead of repeating hard-zero chops; during fast-forward, adaptively resample available FIFO frames when the game thread temporarily lags behind target FF speed.

### Mid-Game Resolution, 1s Idle Cursor Auto-Hide & Golem Dynamic Sync
- **Live Mid-Game Resolution & Display Mode Switching:** The F1 overlay's Display/Video page **must** allow switching `Render Resolution` (Native, 240p–4K 4:3/16:9 presets) and `Display Mode` (Windowed, Borderless, Fullscreen) live mid-game across **all** display modes without restarting (updating internal GPU scale immediately and resizing the window when Windowed).
- **1-Second Idle Mouse Auto-Hide:** Track mouse motion/button/wheel activity across gameplay and overlay; hide both the OS cursor (`SDL_ShowCursor(SDL_DISABLE)`) and any custom overlay cursor after **1,000 ms** of inactivity, set `ImGuiConfigFlags_NoMouseCursorChange` while idle-hidden so `ImGui_ImplSDL2` cannot re-show it, and restore immediately on mouse movement.
- **Dynamic Golem → Port `userdata/settings.json` Sync:** Golem's PC Port view flushes pending settings right before launching a port. Every port **must** preserve `display.render_width` / `display.render_height` across all display modes (never zeroing them in Fullscreen or Borderless), derive its internal render scale from `render_height` even in Fullscreen/Borderless, and read Golem's `display`, `audio`, and `controls` (`input_api`, `rumble`, `deadzone`) keys on startup.

### PC Renderer Edge Wrap-Bleed Guard (`pcr_canvas.cpp`)
- Skyboxes, panorama panels, and 2D sheets that leave `CLAMP.WMS`/`WMT = REPEAT` while addressing only normalized `[0, 1]` with inset UVs (e.g. `[0.001, 0.9995]`) or discontinuous opposing texture edges suffer visible wrap-bleed seams under linear filtering at `2×–4×` native scale.
- Track per-axis edge continuity (`u_seamless`/`v_seamless`) on sampled textures in `sampled_texture()` and promote `WMS`/`WMT` from `REPEAT` to `CLAMP` in `flush_batch()` (`clamp_non_wrapping_repeat()`) whenever vertices stay within `[0, 1]` and either use inset edge UVs or sample non-seamless edges.

### Windowed-Mode External Overlay & Viewport Clamping (`port/overlay/overlay.cpp`, `port/sdk/controls.c`)
- Always clamp in-viewport Dear ImGui overlay windows (`Settings`, `About`, `Debug`) to `viewport->WorkPos` / `WorkSize` every frame so persisted `overlay.ini` coordinates from higher resolutions cannot push menus off-screen when switching to native/small windows.
- When running in regular bordered windowed mode (`!fullscreen && window_height > 0`), host interactive overlay UI (`F1` Settings/About, `F12` Bug Report, `Shift+F8` Debug, exit export) in a secondary OS `SDL_Window` + non-vsync `SDL_Renderer` + dedicated `ImGuiContext`, returning seamlessly to the in-viewport overlay in borderless windowed and fullscreen modes.
- Filter `SDL_WINDOWEVENT` focus/resize handling in `port/sdk/controls.c` by the main game window's `SDL_GetWindowID()` and intercept `SDL_WINDOWEVENT_CLOSE` in `overlay.cpp` (since SDL2 omits automatic `SDL_QUIT` while a secondary window exists).

### PS2 `PATH 3` 3D Widescreen Double-Squeeze Guard (`port/platform/gs.c`)
- Never blindly force `PORT_WIDESCREEN_3D` to `PORT_WIDESCREEN_2D` on GIF `PATH 3` if the engine submits 3D world terrain, projected shadows, sky domes/clouds, or cutscene geometry via `PATH 3` while `sceVu0ViewScreenMatrix` already scales 3D projection X by `0.75×` — doing so double-squeezes `PATH 3` (`0.5625×`), causing `PATH 1` props and `PATH 3` terrain/shadows to slide relative to each other, pull shadows inward, and open seams.
- Leave `PORT_WIDESCREEN_3D` active on `PATH 3` and restrict automatic unmarked `PATH 3` X-squeezing (`squeeze_x`) to genuine 2D elements (`GS_PRIM_SPRITE`, active movies, explicit `PORT_GS_REG_WIDESCREEN` 2D/HUD markers, and unfogged 2D HUD Z-plane primitives extracted accurately per GIF PACKED/AD/REGLIST format).

### Golem Borderless + Desktop Native Default Settings & `settings.json` Sync Contract (`port/overlay/settings.c`)
- New PC ports must launch by default in **Borderless Windowed at Desktop Native Resolution**: `display_mode: "borderless"`, `fullscreen: true`, `render_width: 0`, `render_height: 0`, `window_width: 0`, `window_height: 0`, `vsync: true`, `native_msaa: 1`, `native_aniso: 1`, `scaling: "smooth"`, `sharpen: 0`, native console FOV, and zero donor-game gameplay mods or unused ray-tracing passes enabled by default.
- At startup, native hosts query the desktop display mode (`SDL_GetDesktopDisplayMode(0, &dm)` on SDL2) when `render_width == 0 && render_height == 0` so borderless windows fill the display cleanly and choose crisp scaling (`4x` / `WindowIntegerScale`), while honoring explicit presets (`720p`/`1080p`/`1440p`/`4K`/`Windowed`) whenever selected in Golem's PC Port UI or F1 overlay.
- `port/overlay/settings.c` must honor and round-trip Golem's universal `display` keys (`display_mode`, `render_width`, `render_height`, and `frame_rate: "native"`) alongside legacy keys (`window_height`, `window_width`, `fullscreen`, `native_scale`/`internal_scale`).

### Universal `Custom` Controls Profile Standard (All Platforms)
- Every Golem PC port's **`F1` → Controls** tab **must** include a **`Custom`** control profile in its `Control Profile` dropdown alongside the default console-faithful profile (e.g. `Retro N64`, `Retro PS2`, `Retro PS1`) and any optional modern profiles (`Modern Twin Stick`, `Mouse & Keyboard`).
- Selecting **`Custom`** must never alter how the underlying game plays; it allows the player to interactively capture and assign any connected controller's buttons, analog axes, or POV hats (supporting both `SDL_GameController` and generic raw `SDL_Joystick` / HID / USB adapters) or keyboard keys to every button/axis of the target console (`N64` / `PS1` / `PS2`), with `Reset to Defaults` / `Clear` actions and automatic persistence in `userdata/settings.json` (`controls.profile` and `controls.custom_bindings[]`).

### N64 Recomp + RT64 + MusyX Safeguards (`N64ModernRuntime` / `RT64` / `port/`)
- **Hardware-Accurate `OS_EVENT_AI` Pacing (`ultramodern/src/events.cpp`):** Never fire `OS_EVENT_AI` strictly inside the 60 Hz `vi_thread_func()`. Audio drivers like Factor 5 MusyX queue `0x300`-byte (`192` stereo sample) buffers at `22,050 Hz` (`8.7075 ms` = `114.84 Hz`) and advance sequencer/audio-synced intro & menu timing on AI DMA completion. `ultramodern::queue_audio_buffer` notifies a dedicated `ai_thread_func` with exact DMA duration (with `timeBeginPeriod(1)` on Windows), while `vi_thread_func` keeps only a pre-first-DMA 60 Hz fallback heartbeat. In SDL2 (`audio_sdl.cpp`), use `want.samples = 256` and drop excess burst writes on stalls instead of calling `SDL_ClearQueuedAudio`.
- **RT64 Performance & Frame Pacing (`rt64_context.cpp`):** Disable `app_->emulatorConfig.framebuffer.renderToRAM = false` (calling `app_->updateEmulatorConfig()` after `setup()`) unless the game strictly relies on CPU RDRAM framebuffer readbacks — otherwise GPU->RDRAM readbacks and CPU hashing stall 2D menus/intros. Use `DisplayBuffering::Triple`, and **always use `RefreshRate::Original` (`targetRate = 0`)** unless full `G_EX` transform-group tagging is implemented in the game's matrix submission — setting `RT64::UserConfiguration::RefreshRate::Manual` (even to `60`) or `RefreshRate::Display` on a 20/30 FPS N64 game without `G_EX` IDs enables RT64's heuristic `GameFrame::match()` interpolator (`targetRate > viOriginalRate`), causing geometry/color flashes, NPC & player walking vibration, and world seams when dynamic scratch matrix pools shift across frames (`ultramodern`'s `vi_thread_func()` already paces 60 Hz VI timing). Keep `enhancementConfig.textureLOD.scale = false` (RT64's safe default) and keep unconditional `interpreter->loadUCodeGBI(ucode_text, ucode_data, true)` per task because RT64 uses it to invoke `resetFromTask()`.
- **Verify Cache/Helper Return Conventions (`musyx_dc_inval`):** Before stubbing small assembly helpers (`dc_inval`, cache flushers, string/math leaf helpers) in `port_recomp.toml`, inspect their MIPS disassembly — N64 MusyX (`0x800CEEE0`) returns the advanced aligned end pointer in `$v0`; stubbing it as a no-op corrupts `ctx->r2` and audio DMA cursors.
- **Borderless Overlay Z-Order & F12 Media Capture:** Create secondary SDL/ImGui windows with `SDL_WINDOW_ALWAYS_ON_TOP` and call Win32 `SetWindowPos(HWND_TOPMOST)` + `SetForegroundWindow` when opening so F1/F12 always appear in front of borderless Vulkan swapchains; capture the game screenshot + last 20s PCM ring buffer before raising the F12 modal.
- **Widescreen CPU Portal Culling, Scissor & Built-In Hi-Res/32-Bit Color:** Even when RT64 expands the 3D projection matrix (`AspectRatio::Expand`), games with software room-portal culling (`Light_UpdateRoomLighting`) and per-room `G_SETSCISSOR` (`Viewport_EmitEntityScissor`) clip rooms, walls, and floors to 4:3 bounds (`[-160, +160]`) leaving black holes at 16:9 screen edges; widen the CPU culling bounds (`~1.6×` X, `~1.1×` Y) and skip 4:3 entity scissors via `[[patches.hook]]` whenever widescreen is active. Also inspect game options for built-in Expansion Pak hi-res/32-bit color flags (like TWINE's `Video_SetExpansionPakHiRes`) and enable them by default alongside RT64 `InternalColorFormat::High` and `Upscale2D::ScaledOnly`.
- **Safe Bug Report Archiving After Prompt Copy:** Never delete bug report files automatically after copying an LLM prompt (since the prompt instructs the agent to read the unpacked `screenshot.jpg`, `state.json`, `audio_last20s.wav`, etc. from disk); offer to **Archive** copied tickets instead.
- **N64 Retro Pixel Cursor & 1-Second Idle Auto-Hide (`port/cursor.cpp`):** All N64 PC ports must use an original retro pixelated arrow cursor (solid black `#000000` pixelated outline, pure white `#FFFFFF` interior, hotspot `(0, 0)`, integer-scaled `2×` for `≤ 1200p` and `3×` for `> 1200p` via `SDL_CreateColorCursor`), start hidden at boot, auto-hide after `1,000 ms` of mouse inactivity matching the PS2 ports, set `ImGuiConfigFlags_NoMouseCursorChange` on all Dear ImGui overlay contexts, and reference [`pc port/007 The World Is Not Enough/port/cursor.cpp`](../pc%20port/007%20The%20World%20Is%20Not%20Enough/port/cursor.cpp) as the canonical template.
- **N64 Combo Pak (Controller Pak + Always-On Rumble):** Return `ultramodern::input::Pak::ControllerAndRumblePak` on Port 0 in the input bridge so `N64ModernRuntime` (`librecomp/src/pak.cpp` + `ultramodern/src/input.cpp`) simultaneously exposes a persistent 16-note / 123-page virtual Controller Pak (`userdata/memcard/controller_pak_p1.pak`) and active Rumble Pak (`PFS_INITIALIZED | PFS_MOTOR_INITIALIZED`) with zero pak-swapping. If a game's pak-enumeration helper clears its rumble-active flag when `osPfsInitPak` succeeds, preserve the flag via a post-enumeration `[[patches.hook]]` (as in TWINE's `Pak_EnumerateFiles` -> `twine_hook_keep_rumble_active`).
- **N64 True Quick Save / Quick Load (F5/F9) & Fast-Forward (F8) Standard:** Never stub `F5`/`F9` to settings-only JSON or `F8` to a visual-only boolean flag. Queue `F5`/`F9` to execute at the main-loop safe point (`Game_MainLoopTick`), drain in-flight RSP/DP tasks via `ultramodern::savestate_capture_rdram()` / `savestate_restore_rdram()` (automatically preserving all active `OSThread` structs/stacks, `OSMesgQueue` buffers, and the game's scheduler flags), snapshot & restore any loaded stage overlay (`twine_get_active_overlay` / `twine_restore_overlay`), and store `miniz`-compressed 8 MB RDRAM atomically in `userdata/quicksaves/slot_0.tws`. Wire `F8` to `ultramodern::set_speed_multiplier()` (scaling `vi_thread_func`, `ai_thread_func`, and virtual-time `osGetTime`/`osGetCount` cleanly) while box-averaging stereo PCM in the SDL audio output so sound stays continuous without stalling.

### PS2 Field-Mode Interlace Half-Offset & Progressive Scanout (`pcr_gif.cpp`, `pcr.cpp`, `gs.c`)
- Games that run in interlaced field mode (`SMODE2 = 3`, `640×224` per field) and toggle `sceGsSetHalfOffset` (`XYOFFSET.Y` `+8` subpixels / `+0.5` line) by double-buffer parity or run at `30 FPS` across fields desync `field_frames.c` + `UpperField`, causing erratic 0.5-line vertical text/UI wiggle and wasting ~50% of GPU/CPU frame budget replaying every frame twice.
- On progressive PC renderers (`pcr`) that scan out a single surface without CRT scanline weaving, strip the `+8` CRT interlace subpixel offset from `XYOFFSET_1`/`XYOFFSET_2` in `GifFrontEnd::write_register()` when `port_whole_frame() && !port_movie_playing()`, force `v.field = LOWER_FIELD ^ 1` in `UpperField::show_in()` without stale `dispfb_` substitution, and gate `field_frames` packet keeping/replay on `have_gs` (passing actual `drawn_half` parity to `paraLLEl-GS`).
- **Leaked `TEX1` (`MMAG=0, MMIN=1`) 2D UI Guard (`pcr_canvas.cpp`):** When a PS2 game's 2D `GS_PRIM_SPRITE` or UI `GS_PRIM_TRISTRIP` (`PRIM=4`) quad pass omits `TEX1` and inherits `MMAG=0, MMIN=1` (`0x40`) from preceding 3D sky/world draws on some frames and `0x60` (`MMAG=1, MMIN=1`) on others depending on frustum culling, promote `MMAG` to linear for all primitives in `Canvas::state_of()` when `(tex1 & 0x1E0u) == 0x40u` (no primitive legitimately combines nearest magnification with linear minification) so 2D/UI text never twitches between nearest and linear filtering, while leaving genuine `0x00` NEAREST draws untouched.

### IOP Module Buffers vs `sceSifAllocIopHeap` Disjointness Guard (`port/audio/fsiopsnd.c`, `port/sdk/sif.c`)
- Keep all static IOP module buffers (`SE_STREAM_ADDR` / `gSeStreamBf` and `PACKET_ADDR` / `gPacket` via `MODULE_BASE`) strictly below `IOP_HEAP_START` (`0x00040000u`), and enforce disjointness at compile time with `_Static_assert(... <= IOP_HEAP_START)`. Placing `MODULE_BASE` inside `[IOP_HEAP_START, IOP_RAM_SIZE)` lets chunked `0xA0`/`0xB0` `.BD` sound bank uploads and per-frame SE stream writes overwrite live sound banks in IOP RAM before `sceSdVoiceTrans`, while keeping `IOP_HEAP_START` at `0x40000` preserves enough room in 2 MB IOP RAM for large sound banks.

### In-Game Bug Reports (`F12` → `userdata/reports/`)
- In-game **`F12`** captures bundle `.zip` files under `pc port/<RomName>/userdata/reports/`, named **`golem_br-<game_title>-<5-digits>.zip`** (for example `golem_br-evergrace-48219.zip`) with `Report ID`, `Timestamp`, and `VBlank` logged inside `note.txt` / `system.txt`.
- **Bundle Size Standard (≤ 2 MB ideal, < 10 MB max):**
  - Screenshots: downscaled baseline **JPEG** (`screenshot.jpg`, max `1600×900`, quality ~82, adaptive budget `≤ 350 KB`) instead of full-resolution uncompressed PNG.
  - Audio tail: **24 kHz stereo IMA ADPCM WAV** (`audio_last20s.wav`, `wFormatTag = 0x0011`, `≤ 485 KB`, leading silence > 0.5 s trimmed).
  - Heavy developer captures (`state.sav`): **unchecked/opt-in by default** in the F12 modal, with live per-file sizes and a plain `Estimated .zip size: <size>` readout (GS frame captures remain in Developer tools / `F9` only).
- Golem's **Bug Reports** tab (`PortBugReportService`) automatically migrates any legacy `bug_report_*.zip` or `golem-br_*.zip` files to `golem_br-<game_title>-xxxxx.zip`, unpacks each archive into `userdata/reports/unpacked/<id>/` (`note.txt`, `system.txt`, `settings.json`, `state.json`, `screenshot.jpg` or `screenshot.png`, `audio_last20s.wav`), tracks triage status (`Open` / `In Progress` / `Fixed` / `Archived`) in `reports_index.json`, and syncs active items (including `zip_size_bytes`) into `golem_context.json` (`projects[].bug_reports[]`) so LLMs can read them directly from disk without `.zip` uploads.

## PC Game Link, Intake & Deterministic Deploy
When working on a **Windows PC (`pc`)** game linked via **Workspace → + Link PC Game**:
1. **Binary Snapshot (`semantic/<Game>/intake/`):** Golem points read-only at the installed PC game folder (`pc_install_dir` in `golem_context.json`) and snapshots only the selected `.exe` and engine `.dll` files into `semantic/<Game>/intake/` alongside `intake_manifest.json`. Analyze those snapshotted PE files rather than modifying the user's Steam/GOG install directory.
2. **Clean Code Isolation (`semantic/<Game>/` & `pc port/<Game>/`):** Keep all decomp, Ghidra exports, clean C/C++ hook/port source (`src/`), and built outputs (`out/` or `deploy/`) strictly inside Golem.
3. **Deterministic Deploy / Restore Vanilla / Export:** Golem handles deploying built artifacts (from `pc port/<Game>/deploy/` if non-empty, otherwise filtered from `pc port/<Game>/out/`) straight into the linked game folder via `.golem_manifest.json`, backing up any overwritten vanilla files to `_golem_vanilla_backup/` and restoring them 1:1 on **Restore Vanilla**. Place built `.dll` / `.exe` / config outputs directly in `out/<preset>/` or `deploy/` matching the relative layout expected inside `pc_install_dir`.
4. **Proxy DLL Starter Template:** For rapid C++ hook/mod bring-up, copy [`toolchain/bundled/pc-pipeline-scripts/templates/proxy_mod_starter/`](../toolchain/bundled/pc-pipeline-scripts/templates/proxy_mod_starter/) (`CMakeLists.txt` + `src/mod_main.cpp` with optional `MinHook` auto-link) into `pc port/<Game>/` — it builds cleanly straight into `out/` for 1-click **Deploy to Game** and **Export Clean Release (.zip)**.

## Living Decomp Backport & Oracle-Safe Modding
- **Fast Lookup + Oracle Verification:** Use `semantic/<Game>/decomp/` to locate gameplay functions, globals, and struct fields quickly, and cross-check any single function against read-only `semantic/<Game>/recomp/` before editing or overriding it so decomp-vs-ROM subtleties don't introduce surprise regressions.
- **Living Decomp Backport:** Whenever debugging, porting, or modding confirms what a previously unknown constant (`0xDU`), offset-suffixed struct field (`flags_150`), or unnamed global (`gMod###_*`) actually controls live in-game, immediately backport the confirmed name into `semantic/<Game>/decomp/` (`include/`, `src/game/`, and `config/symbol_addrs.txt`) instead of guessing names upfront.

## ROM-Free Release Rule
Anything packaged into `pc port/<RomName>/releases/` must contain **zero** retail media (`.z64`, `.v64`, `.n64`, `.iso`, `.chd`, `.bin`, `.cue`, `.img`).
