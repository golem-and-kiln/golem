---
id: n64-fps-template
title: N64 FPS Template
platforms: n64
genre: FPS
summary: Clean WASD movement + direct 1:1 mouse look scheme for N64 shooters: W/S/A/D move forward/back and strafe left/right, calibrated mouse yaw & pitch with matching sensitivity/ADS/Invert-Y scaling, automatic gameplay mouse capture, and auto-level / Look Ahead / Look Spring disabled while active.
tags: n64, fps, wasd, mouse-keyboard, mouse-look, sensitivity, auto-level, look-ahead, look-spring
---

# N64 FPS Template

Reusable **Mouse & Keyboard** control scheme (`WASD` + direct 1:1 mouse look) for N64 first-person shooters. Because every title binds fire, zoom, jump, crouch, and inventory differently, this blueprint focuses strictly on movement, camera aiming, sensitivity calibration, and disabling auto-leveling so Mouse & Keyboard feels identical across games while leaving `Retro N64` and controller profiles untouched.

> **Core vs. Tracked Mods:** Raw `WASD` movement, calibrated 1:1 mouse look, Pitch/Yaw sync, auto-level suppression while MKB is active, and gameplay-capture / menu-release UX belong in the **PC Port Core** (`port/`). Game-specific gameplay or balance tweaks (such as removing aim-movement restrictions, forcing Auto-Aim off, altering default scoped zoom, or splitting single-button `Use`/`Reload` actions) are tracked inside siloed `mods/<folder>/` directories and Golem's **Mods** workspace per [`agent_docs/PC_PORT_WORKFLOW.md`](../agent_docs/PC_PORT_WORKFLOW.md) (no separate Vanilla build required).

---

## Blueprint Checklist

- **Decoupled WASD Movement & Strafing:** `W`/`S` moves forward/backward and `A`/`D` strafes left/right without turning the camera or drifting the reticle.
- **Direct 1:1 Mouse Yaw & Pitch:** Smooth pixel-accurate camera turning and looking up/down with zero deadzone or artificial acceleration.
- **Matching Mouse Sensitivity & Precision Aim:** `1.0x` default calibrated desktop mouse speed, live `F1` sensitivity slider, optional Invert Y, and automatic `80%` precision slowdown while aiming down sights.
- **Auto-Level / Look Ahead / Look Spring Disabled:** Automatically turns off pitch auto-centering (`Look Ahead` / `Look Spring`) while Mouse & Keyboard is active so manual aim stays where you point it.
- **Seamless Gameplay Capture & Menu Release:** Locks relative mouse mode during active gameplay and releases the free cursor automatically in menus and overlays.

---

## 1. Movement: Decoupled `WASD` (`Move` + `Strafe`)

Separate `MKB` gameplay movement (auto-selected by the Smart Control Filter on keyboard/mouse activity) from legacy N64 stick-turn logic:

1. **Vector Input (`controls.c`):**
   - Compute normalized `move_x = D - A` (`[-1, +1]`) and `move_y = W - S` (`[-1, +1]`), clamping diagonal magnitude `sqrt(move_x^2 + move_y^2) <= 1.0f`.
   - Keep `OSContPad.stick_x = 0` and `stick_y = 0` during active gameplay when `Mouse & Keyboard` is active so legacy turn/pitch math cannot fight mouse look. (Only populate `OSContPad.stick_x/y` in menu mode if menus read stick navigation.)
2. **Direct Engine Injection (Post-Input Hook):**
   - Verify the target game's world-space sign for forward (`+1.0f`) and strafe (`+1.0f` = right or left depending on handedness).
   - Zero the game's legacy horizontal turn/drift fields (`look_yaw`, `aim_stick_x/y`, `look_delta_x/y`).
   - Write `move_y` (`W`/`S`) directly into the game's forward movement slot and `move_x` (`A`/`D`) directly into the strafe movement slot.

---

## 2. Direct Mouse Look & Matching Sensitivity Scaling

1. **Effective Sensitivity Formula (`Controls_ComputeEffectiveMouseSens`):**
   - Slider range `[0.20f, 3.00f]`, default `mouse_sensitivity = 1.0f`.
   - Return `aiming ? (s * 0.80f) : s` (clamped `[0.05f, 5.0f]`).
2. **Calibrated 1:1 Yaw & Pitch Constants:**
   Match angular turn speed in **radians per mouse pixel** across engines so `1.0x` sensitivity produces the same 360° turn distance on the mousepad:
   ```cpp
   // Exact calibrated match (equivalent to TWINE 2.4/3.0 binary-angle yaw and 0.0022/3.0 normalized pitch):
   constexpr float kMouseYawRadPerPx   = (2.4f / 3.0f) / 651.89862f;       // ~0.00122718 rad/px
   constexpr float kMousePitchRadPerPx = (0.0022f / 3.0f) * 1.57079632679f; // ~0.00115192 rad/px

   float eff = Controls_ComputeEffectiveMouseSens(mouse_sens, aiming);
   float y_sign = invert_look_y ? -1.0f : 1.0f;
   float yaw_delta_rad   = (mouse_dx * kMouseYawRadPerPx * eff) / zoom_scale;
   float pitch_delta_rad = (-mouse_dy * kMousePitchRadPerPx * eff * y_sign) / zoom_scale;
   ```
   > **Sign Verification Rule:** Before finalizing a port, verify the target game's world convention: moving mouse **right** (`mouse_dx > 0`) must rotate view clockwise / turn right, and moving mouse **up** (`mouse_dy < 0`, with Invert Y off) must raise pitch toward the sky. Adjust only the yaw/pitch sign to match the game's axis handedness while keeping magnitudes identical.
3. **Zero-Drift Pitch Sync:**
   - Apply `yaw_delta_rad` directly to the actor/camera yaw angle and `pitch_delta_rad` directly to clamped pitch (`[-max_pitch, +max_pitch]`).
   - If the game runs a smoother (`approach(pitch, pitch_input * max_pitch)`) every frame, normalize `pitch_input` to match the updated `pitch` so the game's own smoother adds `0` drift on the next tick.

---

## 3. Disable Auto-Level (`Look Ahead` / `Look Spring`) in `MKB`

N64 FPS titles commonly auto-center pitch (`Look Ahead`, `Look Spring`, `Auto Level`, or `Reset Look` buttons) for single-stick controllers, which yanks crosshair aim back to the horizon whenever mouse motion pauses:

1. **Only Disable Under `MKB`:**
   Save the original option byte/flag when entering `MKB`, force it to `0` (`Off`) every frame while `MKB` is active, and restore the saved value if the Smart Control Filter switches back to `Classic` / `Modern` / `Custom`.
2. **Suppress Reset-Look / Spring-Back States:**
   - Clear any engine `RESET_LOOK` button bit (`look_center`) on active `Mouse & Keyboard` frames.
   - If the engine enters a spawn-time or slope-time auto-level state (e.g., `lean_state == 3` in TWINE or `profile->auto_center` in Turok-engine games), force it off / back to manual state so vertical mouse aim responds immediately from frame 1.

---

## 4. Gameplay Capture vs. Menu Release & Menu Mouse UX

Drive SDL relative mouse mode using an authoritative **5-layer capture predicate** (`Controls_ShouldCaptureRelativeMouse`) + multi-signal engine classifier (full spec & TWINE hover fixes in `blueprints/universal-menu-mouse-ux.md` and GDDS `303`):

```cpp
// Host gate (all 5 must be true to lock mouse for raw FPS aim)
bool want_capture = (profile == PROFILE_MOUSE_KEYBOARD)
                 && !overlay_open          // F1 / F12 overlay closed
                 && window_focused         // SDL_WINDOW_INPUT_FOCUS && !SDL_WINDOW_MINIMIZED
                 && in_fps_gameplay        // game_mode==INGAME && !demo && !cutscene && input_ready && player_alive && !CUTSCENE_TRACK
                 && !in_any_menu;          // no menu controller, menu actor, or menu flag active

if (want_capture != s_relative_mouse) {
    s_relative_mouse = want_capture;
    SDL_SetRelativeMouseMode(want_capture ? SDL_TRUE : SDL_FALSE);
    if (want_capture) {
        Controls_FlushMouseDelta();        // drop stale menu motion before frame 1 aim
        SDL_ShowCursor(SDL_DISABLE);
    } else {
        // Re-sync window coordinates cleanly when releasing back to menus
        SDL_GetMouseState(&mx, &my);
        Controls_FeedMousePosition((float)mx, (float)my, win_w, win_h);
        Cursor_NoteActivity();
    }
}
```

- **Transition Click-Through Latch:** When transitioning `menu -> gameplay`, snapshot `mouse_lmb_held`/`mouse_rmb_held` and suppress `fire_held`/`aim_held` until the player physically releases the button used to click the menu item.
- **Centered 4:3 Projection & Truth-Oracle Menu Hover:** Enable Windows `DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2` before `SDL_Init`, feed `(x, y)` on both `SDL_MOUSEMOTION` and `SDL_MOUSEBUTTONDOWN` through `WindowToVirtualUI` (`320x240` inside centered 4:3 box), verify exact engine selectable/alignment bits against `recomp/` (in TWINE: `style_flags & 0x80` selectable, `style_flags & 0x20/0x40` alignment, and measure text widths from `0x800B5A98` glyph tables when `overlay->width == 0`), sync highlight colors + nav backup across all 4 control profiles, and use `universal-menu-mouse-ux.md` for full implementation details.

---

## 5. Verification Checklist

1. Move mouse or press a gameplay key in gameplay so the Smart Control Filter activates **MKB**: confirm cursor auto-captures when entering gameplay and releases on Pause / `F1` / Menus.
2. Confirm `W`/`S`/`A`/`D` move Forward / Back / Strafe Left / Strafe Right cleanly while looking straight ahead with zero yaw turning.
3. Confirm moving the mouse up/down/left/right smoothly rotates camera yaw & pitch at `1.0x` sensitivity, respects the sensitivity slider and `Invert Y`, slows to `80%` while aiming/zooming, and stays aimed at steep vertical angles without auto-leveling or `Look Spring` pulling it back to center.
4. Press a controller button / move stick so the Smart Control Filter switches back to **Modern** (or toggle **Classic** ON in `F1 -> Controls`): confirm relative mouse capture releases and original controller behavior and saved `Look Ahead` / `Look Spring` behavior remain intact.
