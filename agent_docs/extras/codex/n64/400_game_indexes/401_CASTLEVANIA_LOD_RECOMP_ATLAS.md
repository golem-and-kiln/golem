# 401 — *Castlevania: Legacy of Darkness* (N64, US `ND4E`) Recomp Atlas

> **Master Entrypoint:** [`agent_docs/GDDS.md`](../../../../GDDS.md) · [`000_N64_GDDS_INDEX.md`](../000_catalog/000_N64_GDDS_INDEX.md)  
> **Scope:** Proven (`[Confirmed]`) and inferred (`[Inferred]`) RDRAM globals, struct layouts, static recomp function roles, Nisitenma-Ichigo archive tables, and character skeleton descriptors for *Castlevania: Legacy of Darkness* (`Castlevania - Legacy of Darkness (U) [!]`).

---

## 1. Global State (`gGameState @ 0x801C82C0`)

Accessed in MIPS via `lui $reg, 0x801D` + `addiu $reg, -0x7D40` (`0x801C82C0`).

| Address | Offset from `0x801C82C0` | Type | Confidence | Role / Values |
| :--- | :--- | :--- | :--- | :--- |
| `0x800B7CC4` | *(fixed data)* | `u16` | **`[Confirmed]`** | Title-screen cheat bitfield (`tlb_332_func_0F0009A4` / `0F001190`, `funcs_170.c`): `0x0002` unlocks all 4 characters + Hard Mode + all Alt Costumes; `0x0001` unlocks Henry |
| `0x801CAB18` | `+0x2858` | `u32` | **`[Confirmed]`** | Global save & unlock bitfield (detailed below) |
| `0x801CAB34` | `+0x2874` | `s16` | **`[Confirmed]`** | Active Character ID (`0` = Reinhardt Schneider, `1` = Carrie Fernandez, `2` = Cornell, `3` = Henry Oldrey) |
| `0x801CAB36` | `+0x2876` | `s16` | **`[Confirmed]`** | Character Form (`0` = Reinhardt, `1` = Carrie, `2` = Human Cornell, `3` = Henry, `4` = Man-Beast Cornell — halves incoming damage in `func_80021E44`) |
| `0x801CAB38` | `+0x2878` | `s16` | **`[Confirmed]`** | Alt Costume active (`0` = Default, `1` = Alt) |
| `0x801CAB3A` | `+0x287A` | `s16` | **`[Confirmed]`** | Player Current HP, scaled `×100` (`0..10000`, max literal clamped at `0x2710` = `10000` in `func_8008B768`) |
| `0x801CAB45` | `+0x2885` | `s8` | **`[Confirmed]`** | Red Jewel count (`>= 10` required to transform into Man-Beast Cornell) |
| `0x801CAB84` | `+0x28C4` | `u32` | **`[Confirmed]`** | Player Status Flags (`0x80000000` = Dead, set when HP `<= 0` in `func_8008B768`) |
| `0x801CAB90` | `+0x28D0` | `s16` | **`[Inferred]`** | Active stage overlay index |
| `0x801CABC8` | `+0x2908` | `u32` | **`[Confirmed]`** | Game state flags (`& 0x04000240u` suppresses free 3rd-person camera control) |
| `0x801CAC1C` | `+0x295C` | `u32` | **`[Confirmed]`** | `player_obj` pointer (`0x80xxxxxx`) |
| `0x801CAC20` | `+0x2960` | `u32` | **`[Confirmed]`** | `player_fig` pointer (mirrors `*(u32 *)(player_obj + 0x24)`) |
| `0x801CAC24` | `+0x2964` | `u32` | **`[Confirmed]`** | `player_data` pointer (mirrors `*(u32 *)(player_obj + 0x34)`) |
| `0x801CAC28` | `+0x2968` | `u32` | **`[Confirmed]`** | `player_move` / `player_subdata` pointer (`== player_data + 0x08`) |
| `0x800F35F0` | *(fixed)* | struct | **`[Confirmed]`** | Processed `PlayerInput` (`+0x04` enabled, `+0x06` held, `+0x08` pressed, `+0x22` camera-relative world stick yaw, `+0x2C/+0x30` unit dir, `+0x34` stick mag `0..1`) |
| `0x800F3700` | *(fixed)* | `u32` | **`[Confirmed]`** | Active character 12-entry Action State dispatch table (`[1]` Idle, `[7]` Jump/Hop, `[10]` Ground Locomotion) |
| `0x800F3890` | *(fixed)* | `u32` | **`[Confirmed]`** | Player world-collision flags (`& 0x10 != 0` when grounded; `0` when airborne) |
| `0x800F41B8` | *(fixed)* | struct | **`[Confirmed]`** | HUD lock-on reticle target copy populated from sensor slots 0/1 |
| `0x800F9120` | *(fixed)* | `s32` + array | **`[Confirmed]`** | Global active targetable enemy pool count `N`; `28`-byte (`0x1C`) `TargetEntry` array starts at `0x800F9124` (`+0x00` flags `& 1`, `+0x04` subtarget bitmask, `+0x18` `actor_obj *`) |
| `0x801C87F6` | `+0x0536` | `u16` | **`[Confirmed]`** | Controller Port 0 held buttons (`OSContPad.button`) |
| `0x801CAE0E` | `+0x2B4E` | `s16` | **`[Confirmed]`** | Pause menu mode (`!= 0` when paused) |
| `0x801CAE1C` | `+0x2B5C` | `s16` | **`[Inferred]`** | Controller Pak presence / slot state (`-1` when absent) |
| `0x801CAE2C` | `+0x2B6C` | `u32` | **`[Confirmed]`** | `cam_node` pointer (`*(u32 *)(cam_node + 0x34)` = `CameraControllerData`) |
| `0x801CAE90` | `+0x2BD0` | `u32` | **`[Confirmed]`** | Cutscene freeze mask (`& 0x31u != 0` during cutscenes/events) |

### Bitfield Layout: `*(u32 *)0x801CAB18` (`gGameState + 0x2858`)

| Bitmask | Confidence | Meaning |
| :--- | :--- | :--- |
| `0x00000010` / `0x20` / `0x40` | **`[Confirmed]`** | Easy / Normal / Hard selected difficulty (`tlb_343_func_0F003160`, `funcs_172.c:11021-11097`) |
| `0x00001000` | **`[Inferred]`** | Game cleared flag |
| `0x00002000` | **`[Confirmed]`** | Hard Mode unlocked (`funcs_172.c:12257`) |
| `0x00004000` | **`[Confirmed]`** | Cornell Alt Costume unlocked (`funcs_172.c:13386-13454`) |
| `0x00008000` | **`[Confirmed]`** | **Reinhardt unlocked** |
| `0x00010000` | **`[Confirmed]`** | **Henry unlocked** (also prerequisite bit checked first) |
| `0x00200000` | **`[Confirmed]`** | **Carrie unlocked** (`0x00218000` = all 4 characters unlocked) |
| `0x00400000` / `0x00800000` | **`[Confirmed]`** | Reinhardt / Carrie Alt Costumes unlocked |
| `0x40000000` | **`[Inferred]`** | Alt Costume selected |

---

## 2. Recompiled Function Catalog

### A. Title / File & Character Select (`mid == 8`)
| Function / Overlay | File & Line (`recomp/generated/`) | Confidence | Role |
| :--- | :--- | :--- | :--- |
| `oid 0x0194` (NI `0x154`) `tlb_340_*` | `funcs_171.c:6529-12454` | **`[Confirmed]`** | File Select / New Game master controller |
| `tlb_340_func_0F001F6C` | `funcs_171.c:12210-12454` | **`[Confirmed]`** | Evaluates `0x800B7CC4` & `0x801CAB18` and returns character unlock mode (`0` = Cornell only, `4` = all 4, `5` = Cornell+Henry, `6` = Cornell+Reinhardt+Henry, `7` = Cornell+Carrie+Henry); written to `obj_196 + 0x58` |
| `tlb_340_func_0F000674` | `funcs_171.c:8032` | **`[Confirmed]`** | New Game flow (with Controller Pak); calls `0F001F6C` and stores result to `obj_196 + 0x58` |
| `tlb_340_func_0F001148` | `funcs_171.c:9828` | **`[Confirmed]`** | New Game flow (No Controller Pak, `0x801CAE1C == -1`); calls `0F001F6C` |
| `tlb_340_func_0F0016E4` | `funcs_171.c:10619-11367` | **`[Confirmed]`** | Character Select cursor skipping and active Character ID write (`0x801CAB34`) |
| `oid 0x0189` (NI `0x157`) `tlb_343_*` | `funcs_172.c:1708-11868` | **`[Confirmed]`** | Save Slot Select & difficulty bit writer (`tlb_343_func_0F003160`) |
| `oid 0x0196` (NI `0x158`) `tlb_344_*` | `funcs_172.c:11869-16337` | **`[Confirmed]`** | Character Select carousel & portrait rendering |

### B. Player Combat, Damage, Knockback & Hitstun Pipeline
| Function | VRAM / File & Line | Confidence | Role |
| :--- | :--- | :--- | :--- |
| `char_00_func_801CAEA0` | `funcs_52.c:11720` | **`[Confirmed]`** | Reinhardt per-frame player loop |
| `char_01_func_801CAEA0` | `funcs_53.c:14938` | **`[Confirmed]`** | Carrie per-frame player loop |
| `char_02_func_801CAEA0` | `funcs_56.c:5` | **`[Confirmed]`** | Cornell per-frame player loop (decrements `+0xF6`/`+0xF4` timers, calls `80027B08`/`8002A998`/`8002BBA0`) |
| `char_03_func_801CAEA0` | `funcs_57.c:6762` | **`[Confirmed]`** | Henry per-frame player loop |
| `func_80027B08` | `funcs_13.c:2790` | **`[Confirmed]`** | Syncs dead bit `0x80000000` from `0x801CAB84` into `player_data + 0x00` & triggers State `2` (Death `func_80026080`) |
| `func_8002A998` | `funcs_13.c:10428-12645` | **`[Confirmed]`** | Central player hit detector: checks `hurtbox + 0x4C & 0x7`, copies `hurtbox + 0x4A` to `player_data + 0x118`, sets `0x00008000` in `player_data + 0x00`, spawns hit VFX (`func_80044780`), checks pit death (`func_80037060`) |
| `func_8002BBA0` / `func_8002B5D0` | `funcs_13.c:13757, 12788` | **`[Confirmed]`** | Detects `player_data->flags & 0x0003C000 != 0` and transitions `player_obj` into State `3` (`func_80028050`) |
| `func_80028050` | `funcs_13.c:3171-3444` | **`[Confirmed]`** | State 3 (Damage/Knockback/Hitstun) dispatcher (`table 0x800B4250` -> `func_800281F4`, `80028278`, `800289C8..80029828`); writes exit i-frame timer `player_data + 0xF6` |
| `func_800289C8` | `funcs_13.c:4820` | **`[Confirmed]`** | Applies hurt animation (`+0xE8`) & knockback velocity (`+0x34..+0x3C`) |
| `func_80021BAC` | `funcs_12.c:6438` | **`[Confirmed]`** | Disables the 3 hurtbox colliders (`*(s16 *)(c + 0x00) \|= 0x0400`) when `player_data + 0x00 & 0x20000000` |
| `func_80021E44` | `funcs_12.c:6918-7035` | **`[Confirmed]`** | Damage wrapper: reads `*(s32 *)(player_data + 0x118)`, halves if `0x801CAB36 == 4` (Man-Beast), calls `func_8008FF84`, plays hurt SFX (`Audio_TriggerIndexedEntry`) |
| `func_8008FF84` | `funcs_29.c:5-54` | **`[Confirmed]`** | Damage accumulator: looks up HUD `obj 0x0187` (`func_80002560(0x187)`), adds `s16 dmg` (`$a0`) to `*(s16 *)(obj_187->0x70 + 0x02)`, ORs `u32 status_flags` (`$a1`) into `0x801CAB84` |
| `func_8008B768` | `funcs_28.c:10337-10980` | **`[Confirmed]`** | Subtracts queued damage from `*(s16 *)0x801CAB3A`, clamps against `0x2710` (`10000`), sets `0x80000000` in `0x801CAB84` if HP `<= 0` |
| `func_8001EFA0` / `func_80020A0C` | `funcs_11.c:6262`, `funcs_12.c:2889` | **`[Confirmed]`** | Reads raw pad snapshot and builds `PlayerInput @ 0x800F35F0` (camera-relative stick angle, unit vector, deadzoned magnitude) |
| `func_80020EC0` / `func_8002100C` | `funcs_12.c:3796, 4133` | **`[Confirmed]`** | Maps stick magnitude to target speed and smoothly blends horizontal `(vx, vz)` |
| `func_80023724` / `func_80024BD8` | `funcs_12.c:11727, 15783` | **`[Confirmed]`** | Player physics + 4-pass collision integrator (`func_80021EE8`/`22BD0` wall/`22054` floor/`2351C` step) and `player_fig` pos sync |
| `func_80024D60` / `func_80031470` | `funcs_12.c:16090`, `funcs_14.c:9259` | **`[Confirmed]`** | Idle/Stand and Ground Locomotion master state machines; `func_800321D0` (`funcs_14.c:11559`) handles Run + skid/180° turn-around (`0x08000000`) |
| `func_80031104` / `func_80032BC4` | `funcs_14.c:8623, 13340` | **`[Confirmed]`** | Vanilla `R`-hold target-facing yaw rotator and Running `Z`-slide state |
| `func_8002C734` / `func_8002C988` | `funcs_13.c:14435, 14716` | **`[Confirmed]`** | Standing Back-Hop and Side-Hop jump substates |
| `func_80037840` / `func_80037D04` / `func_80038AC4` / `func_80038CB8` / `func_800445D8` | `funcs_15.c:1455, 2278, 5064, 5425`, `funcs_16.c:13513` | **`[Confirmed]`** | Player 4-slot target sensor configuration, per-frame enemy scanner (`0x800F9120`), validity checks, and collider torso world position resolver |
| `char_02_func_801D0F90` (`801D1070..801D12B4`) / `801CC584` | `funcs_56.c:16997-17642` | **`[Confirmed]`** | Cornell `obj 0x95` symmetric transform/revert state machine (`player_subdata + 0x00` bit `0x01000000`), lightning VFX, GPU flush, skeleton rebind |

### C. Camera, Math & Rendering Functions
| Function | File & Line / Location | Confidence | Role |
| :--- | :--- | :--- | :--- |
| `core_func_8018073C` | `funcs_50.c:2896` | **`[Confirmed]`** | Manual 3rd-person camera orbit (C-left/C-right/D-pad yaw) |
| `core_func_8018130C`, `core_func_8018067C` | `recomp/port_recomp.toml` | **`[Confirmed]`** | Camera auto-follow yaw centering routines |
| `core_func_801805B4` | `recomp/port_recomp.toml` | **`[Confirmed]`** | Camera pitch hold / target interpolation |
| `core_func_80180A40` | `recomp/port_recomp.toml` | **`[Confirmed]`** | `R`-button camera recenter trigger |
| `func_8000373C` | `funcs_1.c:3454` | **`[Confirmed]`** | Rotation matrix builder from `s16[3]` Euler angles (`0x10000 = 360°`) using `Math_SinFixed` / `Math_CosFixed` (order `XYZ` in Blender row-vector convention) |
| `func_80005574` / `58F8` / `5B74` / `5D90` / `70F0` | `funcs_1.c:9825`, `funcs_2.c` | **`[Confirmed]`** | `Figure` allocator (`0xB8` bytes), child/sibling tree linker, skeleton descriptor instantiator, and recursive scene renderer |
| `func_8000C914` / `func_8000C9A4` | `funcs_3.c:5798, 5912` | **`[Confirmed]`** | Per-frame `Figure` matrix/transform rebuild pass: runs after gameplay/animation updates and updates each active `Figure` (`0xB8` bytes) via `func_8000373C` before rendering |
| `func_8000D3C4` (`Color_UnpackRgba5551ToRgb16`) | `funcs_3.c:7908` | **`[Confirmed]`** | Misnamed by symbols: unpacks compressed `u32` (10/11-bit packed) animation keyframes into `s16[3]` Euler angles (`+0x5C..+0x60`) |
| `func_8001F2E8` | `funcs_11.c:6903` | **`[Confirmed]`** | Left/right player limb mirror swap across `Pelvis` children (head/neck, arms, legs) |
| `Math_SinFixed` / `Math_CosFixed` | `funcs_31.c:1921`, `funcs_33.c:1162` | **`[Confirmed]`** | Fixed-point trig lookup (`0x10000 = 360°`, `>> 4` -> `1024`-entry quadrant LUT) |
| `func_80007B94` | `recomp/port_recomp.toml` | **`[Confirmed]`** | Frustum / object culling projection bounds (widened for 16:9) |
| `func_80000BD0`, `func_800178D0`, `func_800191A0` | `recomp/port_recomp.toml` | **`[Confirmed]`** | Viewport, framebuffer & CRT overscan `gDPSetScissor` setup |
| `func_80011754` | `funcs_6.c:679` | **`[Confirmed]`** | Nisitenma-Ichigo (NI) archive loader & Zlib decompressor |
| `func_80058B84`, `func_80058FC0` | `recomp/port_recomp.toml` | **`[Confirmed]`** | Dynamic overlay callback dispatchers (guarded via `cvl_is_recomp_func_loaded`) |
| `tlb_468_func_0E000388`, `tlb_425_func_0E0007E4` | `funcs_189.c:22126`, `funcs_184.c:1150` | **`[Confirmed]`** | Character scrolling story intro black curtain setup (DL `0x800B5BC0`; `0x800B5BD4` had `Z_CMP \| Z_UPD` `0x30` letting near bridge geometry poke out bottom-left) |

---

## 3. Player & Figure Struct Offsets (`[Confirmed]`)

### `player_obj` (`*(u32 *)0x801CAC1C`), `player_data` (`*(u32 *)(player_obj + 0x34)`) & `player_move` (`player_data + 0x08`)
- `player_obj + 0x09` (`u8`): Top-level state (`0`=Init, `1`=Normal/Action, `2`=Death, `3`=Damage/Knockback/Hitstun, `4`=Special/Cutscene) · `+0x0B` (`u8`): Level-1 Action State (`1`=Idle, `5`=Fall, `7`=Jump/Hop, `8`=Land, `9`=Attack, `10`=Ground Locomotion, `11`=Interact/Door) · `+0x0E` (`s16`): FSM stack depth
- `player_obj + 0x24` (`u32`): `player_fig` root `Figure *`
- `player_data + 0x00` (`u32`): Flags (`0x8` crouch/slide, `0x00008000` hit trigger, `0x0003C000` State 3 mask, `0x20000000` i-frames #1, `0x60000000` i-frames #2, `0x80000000` dead)
- `player_data + 0x04` (`u32`): `hurtbox *` (`+0x48` `u16` attack flags, `+0x4A` `s16` raw damage `×100`, `+0x4C` `u32` hit bitmask `& 0x7`, `+0x64` linked list of 3 colliders chained via `+0x34` where `collider + 0x00 |= 0x0400` disables hits)
- `player_data + 0x08` (`player_move`, `0x801CAC28`):
  - `+0x00` (`u32`): Locomotion/transform flags (`0x08000000` skid/turn-around pending, `0x01000000` Cornell transform/revert trigger, `0x00800000` async model swap DMA)
  - `+0xDA` (`s16`): 4-frame skid-turn counter · `+0xDC` (`s16`): velocity `move_yaw`
  - `+0x134 / +0x184 / +0x1D4 / +0x224`: Four `0x50`-byte target sensor slots (`S+0x00 |= 0x20000000` lock-pin, `S+0x20` flags incl. `0x40000000` actor ptr, `S+0x28` `actor_obj *`, `S+0x2C` `part_idx`, `S+0x30..+0x38` cached target `(x,y,z)`)
  - `+0x274` (`f32`): Standing collision height · `+0x29C` (`f32`): Max run speed
- `player_data + 0x34 / 0x38 / 0x3C` (`f32[3]`): Velocity `(vx, vy, vz)` · `+0x40` (`f32`): Horiz speed · `+0x44` (`f32`): Gravity accel · `+0x48/+0x4C/+0x50` (`f32[3]`): One-frame impulse
- `player_data + 0xE8` (`s16`): Hurt animation ID
- `player_data + 0xF4 / 0xF6` (`s16`): Invincibility #2 / Post-damage invincibility frame countdown timers
- `player_data + 0x114` (`s16`): `hit_type` (`1..14`) · `+0x116` (`s16`): Knockback yaw · `+0x118` (`s32`): Pending incoming damage

### `Figure` Node (`0xB8` bytes)
- `+0x00` (`s16`) `type`, `+0x02` (`u16`) `flags`
- `+0x08` (`Figure *`) `parent`, `+0x0C` `owner_parent`, `+0x10` `next_sibling`, `+0x14` `first_child`
- `+0x3C` (`u32`) F3DEX2 segmented DL ptr (`0x06xxxxxx` direct, `0x46xxxxxx` indirect 16-byte material header whose first `u32` is `0x06xxxxxx`)
- `+0x40` (`u32`) `asset_ni_id`, `+0x44/+0x48/+0x4C` triple-buffered `Mtx *`
- `+0x50/+0x54/+0x58` (`f32[3]`) local pos `(x, y, z)` (`descriptor s16 / 15.0f`)
- `+0x5C/+0x5E/+0x60` (`s16[3]`) local Euler `(rx, ry, rz)` (`0x10000 = 360°`)
- `+0x68/+0x6C/+0x70` (`f32[3]`) local scale, `+0xA8/+0xAC/+0xB0` (`f32[3]`) cached world pos

---

## 4. Nisitenma-Ichigo (NI) Archive & 4-Character Models (`[Confirmed]`)

- **Archive Tables:** 1-based (`entry = (ni_id - 1) * 8`).
  - Uncompressed sizes: VRAM `0x800B00C4` (`.z64` ROM `0x0B0CC4`), `{ u32 start, u32 end }`, `size = ((end - (start & 0x7FFFFFFF)) + 7) & ~7`.
  - ROM offsets & flags: VRAM `0x800B0F88` (magic `"Nisitenma-Ichigo"`, entries start at `0x800B0F98` / `.z64` ROM `0x0B1B98`), `{ u32 rom_start_with_flag, u32 rom_end }`. Bit 31 (`0x80000000`) = compressed (`4`-byte BE header + standard Zlib `0x78 0xDA` RFC 1950 stream).

| Character (`char_0X`) | Overlay `.z64` ROM Range (at `0x801CAEA0`) | NI ID (Default) | `.z64` ROM Range (Default NI) | Skeleton Desc VA | Alt / Man-Beast NI IDs |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **Reinhardt** (`0`) | `0x745230..0x74CD10` | `0x60` (96) | `0x00B7CFCA..0x00B80446` | `0x801D18C0` | Alt `0x61` (`0x801D199C`) |
| **Carrie** (`1`) | `0x74CD10..0x75A570` | `0x64` (100) | `0x00B84666..0x00B87756` | `0x801D78D0` | Alt `0x65` (`0x801D79E8`) |
| **Cornell** (`2`) | `0x75A570..0x7639A0` | `0x66` (102) | `0x00B8A7DC..0x00B8DA8A` | `0x801D3AD0` | Alt `0x67`, Beast `0x68`/`0x69` |
| **Henry** (`3`) | `0x7639A0..0x76CD00` | `0x6A` (106) | `0x00B96BB2..0x00B99F08` | `0x801D3B90` | — |

- **Torso Local Frame Axes:** `+X` = Up (pelvis -> head), `+Y` = Forward (chest), `+Z` = Left arm/leg, `-Z` = Right arm/leg.
- **Universal Limb Traversal Paths from `player_fig` (`C` = `->0x14`, `S` = `->0x10`):**
  - Pelvis: `fig->C` · Torso: `fig->C->C` · Head: `fig->C->C->C`
  - Left Upper Arm / Forearm / Hand (`+Z`): `fig->C->C->C->S` (`->C`, `->C->C`)
  - Right Upper Arm / Forearm / Hand (`-Z`): `fig->C->C->C->S->S` (`->C`, `->C->C`)
  - Left Leg (Thigh / Shin / Foot): `fig->C->C->S` (`->C`, `->C->C`)
  - Right Leg (Thigh / Shin / Foot): `fig->C->C->S->S` (`->C`, `->C->C`)
