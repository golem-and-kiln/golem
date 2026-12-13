# Golem Shared PS2 HAL & Renderer Core (`ps2-port-core` v1.0.0)

Versioned, game-agnostic PS2 native Windows PC port runtime baseline shared across Golem PS2 ports.

## Layout
- `core/` (**235 files**): Shared PS2 EE kernel, DMAC, VIF1, IPU/MPEG-2, paraLLEl-GS Vulkan renderer, shaders, VU1 HLE, ico-audio (`libcdvd`, `libmc`, `libsdr`, `csl`, `modhsyn`), and F12 bug-media infrastructure. Safe to sync across PS2 ports via `tools/sync_ps2_port_core.ps1`.
- `templates/` (**23 files**): Per-game customizable entrypoints, controls/save-state/debug bridges, and settings definitions (`audio/output.c`, `debug/{bug_report,debug,gs_capture}.c`, `include/port/{controls,debug,host,overlay,platform,savestate,settings}.h`, `overlay/{live_settings.c,overlay.cpp,settings.c}`, `platform/{disc,gs,kernel,main_host,savestate,video}.c`, `sdk/{controls,game_stubs,libpad}.c`). Never overwritten during `-Apply`; only copied for brand-new ports if `-ScaffoldNew` is passed.
- `manifest.json`: Canonical SHA-256 inventory and version metadata (`1.0.0`).
- `VERSION`: Plain semver string (`1.0.0`).

## Proven Fixes Baked Into v1.0.0
1. **`sdk/mpeg2.c` (`mpeg2_reset`)**: Initializes Y/Cb/Cr reference planes to ITU-R BT.601 black (`16`, `128`, `128`) so first/untouched FMV macroblocks render black instead of Y=Cb=Cr=0 green.
2. **`platform/dmac.c` + `sdk/libdma.c` + `sdk/libgraph.c`**: Synchronous `port_dmac_start_channel()` snapshots CHCR/MADR/TADR/QWC cleanly before waking `ps2-dma`, eliminating async DMA tag races.
3. **`gs/pc/pcr.cpp` (`SCALE_FIELD_LINES`)**: Doubles vertical render scale for progressive 224-line field-mode buffers so scanout copies 1:1 without half-height blur.
4. **`debug/bug_media.c` & `debug/bug_report.c`**: Standardized F12 bug-report bundler (`userdata/reports/`).
5. **Universal HAL infrastructure**: `frame_interp.c`, `adaptive_sync.c`, `refresh_clock.c`, `present_vk.cpp`, `savestate.c`, `live_settings.c`, `profiler.cpp`, and `libmc.c`.

## Usage
Dry-run drift check against an existing PS2 port:
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "R:\Golem\tools\sync_ps2_port_core.ps1" -Target "R:\Golem\pc port\<Game>" -Check
```
Sync updated core files (preserves `game/`, `userdata/`, `mods/`, and updates timestamps for Ninja):
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "R:\Golem\tools\sync_ps2_port_core.ps1" -Target "R:\Golem\pc port\<Game>" -Apply
```
