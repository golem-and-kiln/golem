---
id: n64-third-person-twin-stick
title: 3rd-Person Twin-Stick Camera
category: Controls
platforms: n64, ps1, ps2
genre: 3rd-Person Action / Adventure
donor_game: Castlevania - Legacy of Darkness (U) [!]
donor_port_rel: pc port/Castlevania - Legacy of Darkness (U) [!]
summary: Dark Souls-inspired weighted dual-analog third-person camera orbit (Right Stick yaw/pitch, low-sensitivity inertia, Invert Camera X/Y) paired with camera-relative Left Stick movement (forward/back + strafe) and menu-mode input restoration.
tags: n64, ps1, ps2, controls, camera, twin-stick, third-person, invert-camera, sensitivity, auto-follow
---

# 3rd-Person Twin-Stick Camera

Reusable **Modern** controller profile (`Right Stick` third-person camera orbit + `Left Stick` camera-relative movement/strafing, replacing the legacy `Modern Twin Stick` name) under Golem's **Smart Control Filter** for N64, PS1, and PS2 3D action-adventure games that originally shipped with D-pad/C-button camera rotation, tank-like auto-follow cameras, or single-analog controls. On controller input, `Modern` engages automatically while `Classic` (1:1 untouched console controls) can be toggled ON in `F1 -> Controls`; mouse/keyboard input automatically switches to `MKB`. Note: for ports without game-specific Modern tweaks yet, `Modern` mirrors `Classic` 1:1 until customized.

> **Core vs. Tracked Mods:** Controller-profile separation, weighted dual-stick orbit math, camera auto-follow suppression, lock-on/recenter handoffs, `F1` sensitivity & `Invert Camera X/Y` toggles belong in the **PC Port Core** (`port/`) as an optional profile in `F1 -> Controls`. Game-specific gameplay/balance tweaks (damage scaling, stamina costs, dodge i-frames) are tracked inside siloed `mods/<folder>/` directories and Golem's **Mods** workspace per [`agent_docs/PC_PORT_WORKFLOW.md`](../agent_docs/PC_PORT_WORKFLOW.md) (no separate Vanilla build required).

---

## Blueprint Checklist

- **Smart Control Filter Integration (`Modern` / `Classic` / `MKB` / `Custom`):** When `Smart Control Filter` is active (`"Auto"`), controller input automatically selects `Modern` (or `Classic` 1:1 console controls when the `Classic` toggle is enabled in `F1 -> Controls`), mouse/keyboard input automatically switches to `MKB`, and enabling `Custom` lets players override bindings manually.
- **Responsive Twin-Stick Curve + Turn Acceleration:** Radial deadzone + progressive cubic response (`0.25 * r + 0.75 * r^3`, base `kBaseYawRadPerTick = 0.095f`, `kBasePitchRadPerTick = 0.062f` at 30 Hz, `twin_stick_sensitivity = 1.00f` default) plus a sustained outer-rim turn acceleration ramp (above `0.72` throw, boosting turn speed up to `+70%` over ~0.40s while resetting immediately on direction reversal) and responsive velocity blending so light nudges stay precise while full sweeps pan briskly and smoothly.
- **Camera-Relative Movement & Strafing:** Left Stick Up/Down moves forward/backward relative to the active camera yaw while Left Stick Left/Right strafes smoothly via the game's native analog movement vector (zeroing legacy D-pad camera interference in gameplay).
- **`Invert Camera X/Y` & Sensitivity in `F1` Settings:** Exposes `Twin-Stick Camera Sensitivity` (`[0.20x, 3.00x]`, default `1.00x`), `Invert Camera X`, and `Invert Camera Y`, persisted to `userdata/settings.json` (`invert_look_x`, `invert_look_y`, `twin_stick_sensitivity`) and wired into `input_bridge` immediately on change.
- **Smart Auto-Follow Suppression & Yielding:** Suppresses automatic behind-player yaw centering and pitch snap-back during active free 3rd-person gameplay while immediately yielding to lock-on/recenter (`R` / `LB` / `R3`), zoom presets, fixed camera volumes, cutscenes, first-person look, and pause/dialogue menus.
- **Menu-Mode Restoration:** Automatically restores Left Stick -> D-Pad/UI navigation whenever `Controls_SetMenuMode(true)` is active so twin-stick remapping never breaks vanilla menus.

---

## 1. Profile Separation & Control Mapping (`port/input/controls.c`, `port/include/port/controls.h`)

1. **Config Fields (`CvlControlConfig`):**
   - `Smart Control Filter`: resolves active device + `classic_controls` / `custom_controls` to `Modern` (`*_PROFILE_MODERN`, formerly `MODERN_TWIN_STICK`), `Classic` (`*_PROFILE_CLASSIC`), `MKB` (`*_PROFILE_MKB`), or `Custom` (`*_PROFILE_CUSTOM`). Also accepts legacy `"Modern Twin Stick"` / `"Retro N64"` / `"Mouse & Keyboard"` strings in `settings.json` for backwards compatibility.
   - `twin_stick_sensitivity`: `float` in `[0.20f, 3.00f]` (default `1.00f`).
   - `invert_look_x`: `bool` (`false` default).
   - `invert_look_y`: `bool` (`false` default).
2. **Gameplay Button Mapping (`MapXboxToN64WithMenu` when `!menu_mode`):**
   - Left Stick `(lx, ly)` -> `OSContPad.stick_x / stick_y` (radial/axis deadzone applied).
   - Modern combat/action shoulder & face mapping (example donor *Castlevania: Legacy of Darkness*):
     - `A` -> Confirm / Jump (`A`)
     - `X` / `RB` -> Primary Attack (`B`)
     - `Y` -> Close / Secondary Attack (`C-Left`)
     - `RT` -> Sub-Weapon / Action (`C-Down`)
     - `B` -> Interact (`C-Right`)
     - `LT` -> Guard / Slide (`Z`)
     - `LB` / `R3` -> Lock-On & Camera Recenter (`R`)
     - `Back` -> Camera Mode / 1st-Person (`C-Up`)
     - `L3` -> Character Transform / Utility (`L`)
     - `D-Pad Up/Down` -> Camera Distance Zoom
3. **Menu Mode Override (`menu_mode == true`):**
   - Route Left Stick (`|lx|, |ly| >= stick_deadzone`) to `DPAD_UP/DOWN/LEFT/RIGHT` alongside D-Pad, keep `B` as Menu Cancel (`N64 B`) and `A` as Confirm (`N64 A`), so in-game menus behave naturally without remapping muscle memory.
4. **Thread-Safe Snapshot (`PeekModernInput`):**
   - Publish `right_stick_x` and `right_stick_y` under mutex in `controls.c` after deadzone filtering so the recomp thread reads clean normalized `[-1.0f, +1.0f]` camera input without fighting game thread frame pacing.

---

## 2. Progressive Curve & Turn-Acceleration Camera (`port/cvl_twin_stick_camera.cpp`, `port/input/controls.c`)

1. **Radial Deadzone, Progressive Curve & Rim Turn Acceleration (`CvlControls_ApplyRadialDeadzone`, `CvlControls_StepTwinStickCameraVel`):**
   ```c
   const float kBaseYawRadPerTick   = 0.095f; /* ~163 deg/s at 1.0x before rim boost (30 Hz) */
   const float kBasePitchRadPerTick = 0.062f; /* ~107 deg/s at 1.0x before rim boost (30 Hz) */
   const float kMaxYawRadPerTick    = 0.240f;
   const float kMaxPitchRadPerTick  = 0.160f;
   const float kAccelThreshold      = 0.72f;
   const float kAccelRampPerTick    = 0.085f;
   const float kAccelDecay          = 0.70f;
   const float kAccelMaxBoost       = 0.70f; /* up to 1.70x on sustained full tilt */
   ```
   - `CvlControls_ApplyRadialDeadzone` filters `(rx, ry)` circularly so diagonal camera sweeps maintain uniform speed without axial snap or corner over-speed.
   - Progressive cubic curve (`0.25 * r + 0.75 * r^3`) preserves fine aiming control near center while opening up smoothly past half-tilt.
   - Holding the stick past `0.72` smoothly ramps `accel_ramp` up to `1.0` for up to `+70%` turn boost (`smoothstep`), resetting immediately on direction reversal.
   - Responsive blending (`0.52` attack / `0.72` reversal / `0.50` release decay, snapping `< 0.0008f` to `0.0f`) feels natural and immediate as the player moves the stick.
   - Apply `x_sign = cfg.invert_look_x ? +1.0f : -1.0f;` and `y_sign = cfg.invert_look_y ? +1.0f : -1.0f;` matching the target engine's coordinate handedness.

2. **Recomp Camera Hooks (`recomp/port_recomp.toml`):**
   Hook the engine's 3rd-person camera controller only when `is_twin_stick_profile(prof) && is_free_third_person_ctrl(rdram, cam_node)`:
   - **Manual Orbit Hook (replaces D-pad C-yaw orbit):**
     - Writes `g_smooth_yaw_vel` directly into the camera rig's yaw velocity (`ctrl + kCtrlRigYawVel`), zeroes angular acceleration, and sets the engine's yaw-output flag (`ctrl + kCtrlRigFlags |= 0x08`).
     - When `recenter_target` is actively interpolating (`recenter >= -1000.0f`), leaves yaw velocity untouched so `R` / `LB` recentering finishes smoothly.
     - Integrates `g_custom_pitch = clamp(g_custom_pitch + g_smooth_pitch_vel, kPitchMinRad, kPitchMaxRad)` and syncs both `rig_pitch` and `saved_pitch` while zeroing pitch velocity/acceleration/auto-target.
   - **Auto-Follow Suppression Hook (optional/mode-gated):**
     - Skips automatic behind-character yaw centering while in free 3rd-person control so strafing Left/Right keeps the camera rock steady instead of swinging back behind the player's shoulders.
   - **Pitch-Hold Hook:**
     - Preserves `g_custom_pitch` across ticks while distance mode (`Close`/`Med`/`Far`) stays unchanged; resets smoother state cleanly when transitioning stages, camera controllers, distance modes, or triggering Recenter (`cvl_hook_camera_on_recenter`).
   - **First-Person Look Handoff (`input_bridge.cpp`):**
     - When the engine enters 1st-person look (`ctrl->mode == 2`), forward scaled Right Stick `(rx, ry)` into `OSContPad.stick_x / stick_y` (when Left Stick is near idle) with `Invert Camera X/Y` applied so manual 1st-person aiming works seamlessly too.

---

## 3. F1 Settings & Native In-Game Options Parity

- **`F1 -> Controls -> Modern / MKB Tuning` (`port/overlay/overlay.cpp`):**
  - `Twin-Stick Camera Sensitivity` slider (`0.20x` – `3.00x`, default `1.00x`)
  - `Invert Camera X (Horizontal)` checkbox
  - `Invert Camera Y (Vertical)` checkbox
  - `Stick Deadzone`, `Trigger Threshold (LT/RT)`, `Controller Rumble`
- **Persistence (`port/overlay/settings.c`):**
  - Load/save `invert_look_x`, `invert_look_y`, and `twin_stick_sensitivity` under `"controls"` in `userdata/settings.json`.
- **In-Game Options Check:**
  - Verify whether the original game's options screen exposes camera inversion; if absent, `F1 -> Controls -> Invert Camera X / Invert Camera Y` provides universal parity across every profile (`Modern Twin Stick`, `Mouse & Keyboard`).

---

## 4. Verification Checklist

1. **Unit Tests (`tests/test_controls.c`):**
   - Smart Control Filter resolves controller input to `Modern` (by default) with `twin_stick_sensitivity = 1.00f`, or `Classic` when `classic_controls` is toggled ON, and auto-switches to `MKB` on mouse/keyboard activity.
   - In gameplay (`menu_mode == false`): Right Stick stays isolated from `OSContPad.stick_x/y`, Left Stick maps 1:1 to analog movement, and combat shoulder/face buttons match.
   - In menu mode (`menu_mode == true`): Left Stick maps to `DPAD_*` and `B` maps to Menu Cancel.
   - `Invert Camera X/Y` and sensitivity bounds persist through `port_settings_save` / `port_settings_load`.
2. **Runtime Verification:**
   - Toggle **Classic Controls** ON/OFF in `F1 -> Controls`: `Classic` preserves 1:1 authentic console camera/button behavior with zero tweaks; `Modern` (default on controller) orbits smoothly with Right Stick at deliberate speed and strafes Left/Right without camera auto-follow fight.
   - Holding lock-on/recenter (`LB` / `R3`) centers cleanly; entering pause, dialogue, cutscenes, or 1st-person look yields camera control without glitches.
