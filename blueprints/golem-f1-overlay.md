---
id: golem-f1-overlay
title: Shared Golem F1 Overlay Kit & Live Preview Sandbox
category: UX Standard
platforms: n64, ps1, ps2
genre: Universal
donor_game: 007 The World Is Not Enough
donor_port_rel: pc port/007 The World Is Not Enough
summary: Shared modern Dear ImGui F1 overlay shell, theme studio, controller visualizer, visual save-state grid, mods A->Z UI, and standalone game-free preview sandbox.
tags: ux, overlay, f1, imgui, theme, gamepad, mods, savestates, universal
---

# Shared Golem F1 Overlay Kit & Live Preview Sandbox

Reusable Dear ImGui F1 Settings, HUD overlays, and F12 Bug Report UI located in `toolchain/bundled/golem-overlay/`, paired with a standalone live preview app (`GolemOverlayPreview.exe`) that runs without any game or ROM.

> **Source & Reference Implementation:**
> - Shared library + preview sandbox: `toolchain/bundled/golem-overlay/`
> - Standalone executable: `toolchain/bundled/golem-overlay/out/GolemOverlayPreview.exe`
> - Flagship port integration: `pc port/007 The World Is Not Enough/CMakeLists.txt` & `port/overlay/overlay.cpp`

---

## 1. Launching & Styling Outside of a Game

Run the standalone preview sandbox directly — no retail ROM, ISO, or game build required:

```powershell
& "R:\Golem\toolchain\bundled\golem-overlay\out\GolemOverlayPreview.exe"
```

### Sandbox Controls
- **`F1`**: Toggle the F1 Settings overlay (or pop-out window).
- **`F2`**: Hide/show the top preview harness bar (to test N64 / PS2 / PS1 presets, Overlay vs. Pop-Out Window mode, toasts, and shader compilation banners).
- **`F3`**: Open **Golem Theme Studio** (live preset switching, custom RGB accent picker, UI scale, corner rounding, density, panel alpha, backdrop dim, and **Copy Theme Snippet**).
- **`F8`**: Toggle simulated Fast-Forward (`>> 3.0x` pill).
- **`F12`**: Open the F12 Bug Report modal with live screenshot preview and `.zip` budget progress bar.
- **`--screenshot-dir <dir>`**: Headlessly captures PNG screenshots of all major views (`01_display_overlay.png` .. `07_gameplay_hud.png`) and exits cleanly.

To rebuild the sandbox after editing `toolchain/bundled/golem-overlay/src/*`:

```powershell
Set-Location "R:\Golem\toolchain\bundled\golem-overlay"
& "R:\Golem\toolchain\shared\cmake\bin\cmake.exe" --preset windows-clang-release
& "R:\Golem\toolchain\shared\cmake\bin\cmake.exe" --build --preset windows-clang-release
```

---

## 2. Integrating into a PC Port (N64 / PS1 / PS2)

### A. CMake Integration (ImGui Symbol Deduplication)
> **IMPORTANT:** On N64 ports linking `rt64.a`, core Dear ImGui (`imgui.cpp`, `imgui_draw.cpp`, `imgui_tables.cpp`, `imgui_widgets.cpp`) is already compiled into `rt64.a`. Always set `GOLEM_OVERLAY_BUILD_IMGUI OFF` when linking `rt64.a` or an existing `imgui` target so there are zero duplicate ImGui symbols.

```cmake
set(GOLEM_OVERLAY_BUILD_IMGUI OFF CACHE BOOL "" FORCE)
set(GOLEM_OVERLAY_BUILD_PREVIEW OFF CACHE BOOL "" FORCE)
set(GOLEM_IMGUI_DIR "${TWINE_RT64_DIR}/src/contrib/imgui" CACHE PATH "" FORCE)
set(GOLEM_SDL2_ROOT "${TWINE_SDL2_ROOT}" CACHE PATH "" FORCE)
add_subdirectory("${TWINE_TOOLCHAIN_DIR}/bundled/golem-overlay" "${CMAKE_CURRENT_BINARY_DIR}/golem_overlay")

target_link_libraries(YourPort PRIVATE golem_overlay)
```

If a standalone port does not already build Dear ImGui, set `GOLEM_OVERLAY_BUILD_IMGUI ON` instead.

### B. Runtime Binding Pattern
1. **Init Context:** Call `GolemOverlay_InitContext(&fonts, state.theme, sdl_window);` once after `ImGui::CreateContext()` (before `ImGui_ImplSDLRenderer2_Init` or `ImGui_ImplVulkan_Init`). Enable `ImGuiConfigFlags_NavEnableKeyboard | ImGuiConfigFlags_NavEnableGamepad`.
2. **Quick Menu Tab 0 & `Select + Start` Chord:** The first tab (`GolemOverlayTab::QuickMenu`) is selected by default when opening the overlay via **`F1`** or **`Select + Start`** on any connected controller. It exposes full-width handheld-navigable actions (**Continue**, **Save State**, **Load State**, **Reset** [`GOLEM_ACT_RESET_PORT` — relaunches the PC port from boot], **Quit** [`GOLEM_ACT_QUIT_PORT` — exits cleanly without closing Golem Play]).
3. **Sync & Render:** Populate `GolemOverlayState` (`host`, `display`, `audio`, `controls`, `hotkeys`, `saves`, `mods`, `system`, `debug`, `bug_report`, `hud`) and call:
   - `GolemOverlay_RenderMain(state, docked_fill_viewport, SDL_GetTicks())`
   - `GolemOverlay_RenderBugReportModal(state, docked_fill_viewport)`
   - `GolemOverlay_RenderHudOverlays(state, SDL_GetTicks(), overlay_open)` (when rendering in-game)
4. **Renderer-Agnostic Thumbnails:** Pass `SDL_Texture*` (SDLRenderer2) or `VkDescriptorSet` (Vulkan) cast to `uint64_t` in `GolemSaveSlot::thumb_tex_id` and `GolemBugReportState::shot_thumb_tex_id`.
5. **Native File Picker & Folders:** Use `GolemDialog_OpenFile(...)` and `GolemDialog_OpenFolder(...)` from `golem_overlay/golem_platform_dialogs.h` for `System -> Browse...` and `Open userdata/ / memcard/ / mods/`.
6. **Smart Control Filter Wiring (`GolemControlsState`):** Set `smart_filter_enabled = true`, bind `classic_controls` (default `false`), `custom_controls` (default `false`), `active_mode_label` (`"Modern"`, `"Classic"`, `"MKB"`, or `"Custom"`), `on_classic_changed`, `on_custom_changed`, and per-game `mkb_mapping_bullets` + MKB/Modern sensitivity & invert toggles. When `smart_filter_enabled` is true, `F1 -> Controls` renders the live Smart Filter banner + `Classic Controls` toggle + `Use Custom Bindings` override instead of a manual profile dropdown.
