---
id: n64-controller-rumble-pak
title: N64 Controller & Rumble Combo Pak
platforms: n64
genre: Prerequisite
summary: Mandatory built-in standard for every N64 PC port — virtual Controller Pak + Rumble Combo Pak providing persistent controller_pak_p1.pak saves alongside full SDL rumble without swapping paks.
tags: n64, controller-pak, rumble-pak, combo-pak, memcard, saves, haptics, pfs
---

# N64 Controller & Rumble Combo Pak

> **Built-In Standard (Auto-Included):** This capability is a **mandatory baseline requirement** automatically built into every Golem N64 PC port. It is kept here as the authoritative implementation spec and for retrofitting older N64 ports.

Enable simultaneous Controller Pak saving and Rumble Pak force feedback on every connected N64 controller port (`N64ModernRuntime` + `librecomp`) so players never have to swap virtual paks or lose haptic feedback to save their game.

---

## Blueprint Checklist

- **Save & Rumble Together:** Save your progress and feel controller rumble at the exact same time with zero pak swapping.
- **Persistent PC Memory Cards:** Controller Pak saves automatically persist per port in clean local files across game restarts.
- **Tactile Controller Rumble:** Gunfire, hits, and explosions trigger crisp controller haptics using native `F1` rumble preferences.
- **Instant Save-Menu Compatibility:** Games that assume one physical pak per slot seamlessly detect and format the Controller Pak without disabling rumble.
- **Safe Multi-Controller Support:** Port 1 is always ready on boot, and extra plugged-in gamepads automatically receive their own combo pak.

---

## 1. Input Bridge (`port/input_bridge.cpp`)

Report `ultramodern::input::Pak::ControllerAndRumblePak` from `get_connected_device_info(int controller_num)` and forward `set_rumble` bursts gated by `settings.controls.rumble_enabled`:

```cpp
static void port_set_rumble(int controller_num, bool rumble) {
    bool enabled = true;
    {
        std::lock_guard<std::mutex> lock(g_cfg_mutex);
        enabled = g_cfg.rumble_enabled;
    }
    const bool active = (rumble && enabled);
    const float amp = active ? 0.75f : 0.0f;
    PortControls_SetRumble(controller_num, amp, amp, active ? 500u : 0u);
}

static ultramodern::input::connected_device_info_t port_get_connected_device_info(int controller_num) {
    ultramodern::input::connected_device_info_t info{};
    if (controller_num == 0) {
        info.connected_device = ultramodern::input::Device::Controller;
        info.connected_pak = ultramodern::input::Pak::ControllerAndRumblePak;
        return info;
    }
    if (controller_num > 0 && controller_num < PORT_MAX_PADS) {
        PortN64Pad pad{};
        PortControls_GetN64Pad(controller_num, &pad);
        if (pad.errnum == 0) {
            info.connected_device = ultramodern::input::Device::Controller;
            info.connected_pak = ultramodern::input::Pak::ControllerAndRumblePak;
            return info;
        }
    }
    info.connected_device = ultramodern::input::Device::None;
    info.connected_pak = ultramodern::input::Pak::None;
    return info;
}
```

Ensure `main.cpp` initializes SDL with haptics enabled:

```cpp
SDL_Init(SDL_INIT_VIDEO | SDL_INIT_AUDIO | SDL_INIT_GAMECONTROLLER | SDL_INIT_JOYSTICK | SDL_INIT_HAPTIC)
```

---

## 2. Persistent Virtual Controller Pak (`userdata/memcard/`)

`librecomp` (`librecomp/src/pak.cpp`) provides a built-in 32 KB / 16-note / 123-page virtual Controller Pak (`GPK1` format, `controller_pak_p1.pak` .. `controller_pak_p4.pak`) whenever `ControllerPak` or `ControllerAndRumblePak` is active:

1. Call `recomp::register_config_path(...)` with the port's `userdata/memcard` path **before** `recomp::start(cfg)`.
2. Ensure `resolve_userdata_paths(argv[0])` creates `userdata/memcard` early so launching from `out/` or project root writes saves consistently into `userdata/memcard/`.

---

## 3. Recomp Symbols & Libultra Shims

Map the game's libultra Controller Pak & Rumble Pak SDK functions in `recomp/port_symbols.toml` (`recomp/generate_port_recomp.py`):

- **Controller Pak (`osPfs*`):**
  `osPfsIsPlug`, `osPfsInitPak` / `osPfsInit`, `osPfsRepairId`, `osPfsChecker`, `osPfsNumFiles`, `osPfsFreeBlocks`, `osPfsAllocateFile`, `osPfsFindFile`, `osPfsFileState`, `osPfsReadWriteFile`, `osPfsDeleteFile`, `osPfsGetLabel`
- **Rumble (`osMotor*`):**
  `osMotorInit`, `osMotorStart`, `osMotorStop`, `__osMotorAccess`
- **Internal SDK helpers (provide no-op/success `ctx->r2 = 0` shims in `port/*_libultra_shims.cpp` when referenced by ignored internal routines):**
  `__osContRamRead_recomp`, `__osContRamWrite_recomp`, `__osPfsGetStatus_recomp`, `__osPfsRWInode_recomp`, `__osPfsSelectBank_recomp`

> Note: Keep N64 hardware Controller Pak checksum/status helpers safely bypassed because `librecomp/src/pak.cpp` maintains note headers, 32-byte pak IDs (`id[0x18] = 1`), and status bits (`PFS_INITIALIZED | PFS_MOTOR_INITIALIZED`) directly in host memory.

---

## 4. Game-Specific Combo-Pak Compatibility Patterns

Many N64 games assume only **one** physical accessory fits in a controller slot at a time and reject or skip Controller Pak initialization when `osMotorInit` succeeds. Apply the pattern that matches the target game's save/rumble code:

### Pattern A: Separate Save-Menu Exclusive-Slot Probe vs. Gameplay Rumble Handle
*(Example: Armorines: Project S.W.A.R.M.)*
- Some games call `osMotorInit(mq, &menu_probe_pfs[ch], ch)` inside their Save Manager **before** calling `osPfsInitPak`. If `osMotorInit` returns `0`, they assume a Rumble Pak occupies the port and refuse to save or format a Controller Pak.
- **Fix:** Bridge `osMotorInit_recomp` in `librecomp_funcs.h` / `*_libultra_shims.cpp` so probes targeting the Save Manager's `OSPfs` array return `11` (`PFS_ERR_DEVICE`, clearing `status = 0`, `activebank = 0xFF`), while gameplay calls using player controller `OSPfs` handles forward directly to `librecomp`'s `osMotorInit_recomp`.

### Pattern B: Shared Single `OSPfs` Handle Overwriting Status Bits
*(Example: 007: The World Is Not Enough)*
- Some games reuse the same `OSPfs` handle for Controller Pak I/O and `osMotorInit` / `__osMotorAccess`, or clear `PFS_MOTOR_INITIALIZED` (`0x8`) during Controller Pak checks.
- **Fix:** Ensure `PFS_INITIALIZED | PFS_MOTOR_INITIALIZED` (`0x9`) and `channel = 0` stay set on active port handles (via a lightweight frame hook if the game overwrites `OSPfs.status`).

---

## 5. Verification Checklist

1. **Boot & Pak Init Log:** Confirm stdout logs `[Pak] Initialized virtual Controller Pak + Rumble Combo Pak on port 0 (.../userdata/memcard/controller_pak_p1.pak)` on first pak access.
2. **In-Game Save Menu & Persistence:** Create or overwrite a save note in-game, restart the PC port executable cleanly, and verify the saved profile/progress reloads from `userdata/memcard/controller_pak_p1.pak`.
3. **Rumble & Toggle Verification:** Confirm gameplay hits/weapons rumble an attached controller, turning Rumble off in `F1` Settings stops bursts immediately (`amp = 0.0f`, `0 ms`), and rumble stops cleanly on pause or shutdown.
