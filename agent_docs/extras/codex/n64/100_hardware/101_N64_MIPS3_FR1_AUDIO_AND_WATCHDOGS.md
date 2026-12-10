# 101 — N64 MIPS3 FPU Mode (`SR_FR = 1`), Audio Pacing & Watchdogs

> **Shelf:** N64 Hardware & Runtime (`100_hardware`)  
> **Proven On:** *Jet Force Gemini (U) [!]* (`NJFE`, `N64Recomp` + `librecomp` + `ultramodern` + `RT64`)

---

## 1. MIPS3 64-Bit FPU Mode (`StatusReg::FR = 1`)

### How `librecomp` & `N64Recomp` Handle Odd FPRs
- `N64Recomp` (`toolchain/n64/n64recomp/include/recomp.h`) accesses odd single-precision registers (e.g., `$f1`, `$f3`, `$f13`) through `ctx->f_odd[(idx - 1) * 2]` and guards them with `CHECK_FR(ctx, idx)` (`assert(((idx) & 1) == 0 || (ctx)->mips3_float_mode)`).
- `librecomp/src/recomp.cpp:433-443, 487-492, 512-513` **defaults every game thread and initial context to `FR = 0`**:
  - `FR = 0`: `ctx->f_odd = &ctx->f0.u32h; ctx->mips3_float_mode = false;`
  - `FR = 1`: `ctx->f_odd = &ctx->f1.u32l; ctx->mips3_float_mode = true;`
- Games compiled for MIPS3 / `FR = 1` (e.g. *Jet Force Gemini* has 1,751 `ctx->f_odd` references across 46 generated files, including loading `65536.0f` (`0x47800000`) into `$f13` inside `conv_mult_matrix`) set `SR_FR` (`0x04000000`) in hardware boot/thread setup that may be ignored or stubbed in `librecomp`.
- **Symptom when `FR = 0` is left on:** `ctx->f13` is never written (or corrupts `$f12.u32h`), so `conv_mult_matrix` multiplies every fixed-point camera/model matrix entry by `0.0f` — collapsing the entire 3D scene to a 1-pixel line or origin point.

### Permanent Fix Checklist (All 3 Places)
1. **Recompiler TOML & generator (`generate_port_recomp.py` / `port_recomp.toml`):** Set `uses_mips3_float_mode = true`.
2. **Thread creation AND game init callbacks (`port/main.cpp`):**
   ```cpp
   static void jfg_enable_mips3_float_mode(uint8_t * /*rdram*/, recomp_context *ctx) {
       if (!ctx) return;
       ctx->status_reg |= 0x04000000u; /* COP0 StatusReg::FR */
       ctx->f_odd = &ctx->f1.u32l;
       ctx->mips3_float_mode = 1;
   }
   ```
   Wire it to **both** `entry.on_init_callback` and `entry.thread_create_callback` (since `librecomp/src/recomp.cpp:487-492` resets `ctx.f_odd = &ctx.f0.u32h` before calling `game_entry.thread_create_callback` on every spawned `OSThread`).

---

## 2. Audio Playback Pacing & ~80% Speed Fix (`port/audio_sdl.cpp`)

### Symptom
Audio plays smoothly but ~15–20% slow (pitch/tempo dragged down, e.g. ~610 frames/call instead of ~734–736 at `22020 Hz`, `60 Hz` VI).

### Root Causes Found
1. **Oversized SDL buffer + un-cushioned `osAiGetLength()` polling:**
   - Rare's audio scheduler (`core_helper_5`) polls `osAiGetLength() >> 2 >= threshold` (e.g. `>= 313`) to decide whether to schedule `552` or `736` samples per frame.
   - With `desired.samples = 1024` (huge ~46 ms quantum) and raw `SDL_GetQueuedAudioSize` reported verbatim in `get_frames_remaining()`, queued audio stays slightly above the game's threshold, causing alternating/throttled `552`-sample frames instead of steady `734–736` frames.
2. **Coarse Windows scheduler sleep resolution:** Default Windows timer resolution (15.6 ms) starves audio/VI wakeup timing unless `timeBeginPeriod(1)` / `timeEndPeriod(1)` (`<mmsystem.h>`) wraps `main()`.
3. **Host little-endian 16-bit lane swap in `N64Recomp` RDRAM:** 32-bit RDRAM words are swapped on host little-endian, so adjacent `s16` L/R PCM samples sit at `samples[i ^ 1]`.
4. **Destructive stall clears & missing mutex:** Calling `SDL_ClearQueuedAudio()` inside `queue_samples` drops live audio on transient hitches; concurrent audio callbacks + bug-report capture require `std::mutex`.

### Proven Implementation Pattern (`port/audio_sdl.cpp`)
- `desired.samples = 256;` on `SDL_OpenAudioDevice`.
- Lock `g_audio_mutex` in `set_frequency`, `queue_samples`, `get_frames_remaining`, `CopyRecentPcm`, `Shutdown`.
- Decode PCM with `g_scratch_pcm[i] = samples[i ^ 1];`.
- Subtract a 1-tick (`~1/60s` or `256`-frame) jitter cushion in `get_frames_remaining()`:
  ```cpp
  const size_t queued_frames = static_cast<size_t>(SDL_GetQueuedAudioSize(g_audio_dev)) / (2u * sizeof(int16_t));
  const size_t cushion_frames = std::max<size_t>(256u, (static_cast<size_t>(g_sample_rate) * 2u) / 60u);
  return (queued_frames > cushion_frames) ? (queued_frames - cushion_frames) : 0u;
  ```
- Non-destructive burst guard: if `SDL_GetQueuedAudioSize(g_audio_dev) > g_sample_rate * 2u * sizeof(int16_t) / 4u`, return without calling `SDL_ClearQueuedAudio`.
- **Verification target (JFG):** `sample_rate=22020`, `avg_frames_per_call ~ 734.8`, bug-report `audio_last20s.wav` (`fmt=17` IMA ADPCM, `fact` chunk `frames=440400`, exact `20.000s`). *(Note: Python stdlib `wave.open()` throws `unknown format: 17` on IMA ADPCM; parse RIFF `fmt ` + `fact` chunks with `struct.unpack`.)*

---

## 3. Hardware Watchdogs & RT64 Config Invariants

- **Short RSP/RDP hardware watchdogs:** N64 titles like JFG run an 11-VI (~183 ms) timer (`boot_helper_7` at `0x800501D4` / `0x80050290`) that aborts onto a `"SP CRASHED"` / `"DP CRASHED"` screen if Vulkan pipeline compilation or window focus stalls a single frame. Patch the watchdog branch/comparison instruction to stay bypassed on PC.
- **RT64 stability defaults:**
  - Keep `framebuffer.renderToRAM = false` (or `copyWithGPU = true` where needed) unless CPU framebuffer readback is genuinely required; `renderToRAM = true` stalls Vulkan.
  - Keep `RefreshRate::Original`, `DisplayBuffering::Triple`, `PresentWait::Automatic`, and `textureLOD.scale = false` for N64 games with mip-mapped custom LOD textures.
  - Register custom GBIs unconditionally (`loadUCodeGBI(..., true)`).
