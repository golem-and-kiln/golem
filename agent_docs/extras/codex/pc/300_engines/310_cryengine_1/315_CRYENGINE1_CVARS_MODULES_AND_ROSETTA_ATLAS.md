---
dewey_code: "315"
game_id: "far_cry"
shelf_tier: "300"
doc_kind: "mechanical_atlas"
domain_id: "entity_physics"
title: "315 — CryEngine 1.34 C++ Modules, Retail PE Rosetta Bridge & 970 CVars Atlas"
summary: "Zero-token mechanical compendium of all 22 CryEngine C++ modules, 15 retail Bin32 PE ImageBases/code caves/VA->C++ alignments, and 970 registered CVars."
tags: ["Crytek", "Ubisoft", "2004", "PC", "Win32-x86", "MSVC-7.1", "Direct3D-9", "OpenGL", "CryEngine", "CryEngine-1", "CryEngine-1.34", "CryPhysics"]
---

# 315 — CryEngine 1.34 C++ Modules, Retail PE Rosetta & Complete CVar Atlas

## 1. All CryEngine 1.34 & Mod SDK C++ Source Modules

| Module | Tree | Source Files | Classes / Structs | Methods / Functions |
| :--- | :--- | ---: | ---: | ---: |
| **`CryGame`** | `mod_sdk` | 171 | 157 | 2,427 |
| **`CryCommon`** | `mod_sdk` | 103 | 567 | 103 |
| **`Editor`** | `reference_src` | 813 | 940 | 5,987 |
| **`RenderDll`** | `reference_src` | 252 | 522 | 3,517 |
| **`CryGame`** | `reference_src` | 171 | 151 | 2,334 |
| **`STLPORT`** | `reference_src` | 406 | 459 | 959 |
| **`CrySystem`** | `reference_src` | 131 | 163 | 1,197 |
| **`CryAnimation`** | `reference_src` | 132 | 152 | 898 |
| **`Cry3DEngine`** | `reference_src` | 107 | 115 | 821 |
| **`CryScriptSystem`** | `reference_src` | 41 | 17 | 740 |
| **`CryPhysics`** | `reference_src` | 65 | 89 | 605 |
| **`CryCommon`** | `reference_src` | 103 | 567 | 103 |
| **`CryNetwork`** | `reference_src` | 49 | 71 | 513 |
| **`CryMovie`** | `reference_src` | 50 | 44 | 459 |
| **`ResourceCompilerPC`** | `reference_src` | 77 | 102 | 362 |
| **`CrySoundSystem`** | `reference_src` | 30 | 37 | 251 |
| **`CryEntitySystem`** | `reference_src` | 17 | 19 | 251 |
| **`ResourceCompiler`** | `reference_src` | 38 | 44 | 181 |
| **`CryInput`** | `reference_src` | 18 | 14 | 167 |
| **`Ubisoft.com`** | `reference_src` | 46 | 39 | 138 |
| **`CryAISystem`** | `reference_src` | 13 | 9 | 135 |
| **`CryFont`** | `reference_src` | 29 | 19 | 117 |
| **`BinkSDK`** | `reference_src` | 7 | 0 | 106 |
| **`ResourceCompilerImage`** | `reference_src` | 12 | 13 | 67 |
| **`FarCry_WinSV`** | `reference_src` | 4 | 4 | 42 |
| **`PunkBuster`** | `reference_src` | 7 | 4 | 40 |
| **`FARCRY`** | `reference_src` | 1 | 0 | 18 |
| **`Win32APIWrapper`** | `reference_src` | 2 | 4 | 0 |

## 2. Retail `Bin32` PE ImageBases, Code Caves & VA -> C++ Source Bridge

- **Core `.text` Functions Detected**: `15,005` across 10 core CryEngine DLLs
- **Exact Retail VA -> Crytek C++ Function Anchors**: **`1,070`** (`50.1%` of string-bearing functions)
- **16B+ `.text` Patch Caves**: `260` caves · **IAT Imports**: `1,654`

| Retail Binary | C++ Dir | PE ImageBase | `.text` Fns | String Fns | Aligned VAs | Caves | IAT |
| :--- | :--- | :--- | ---: | ---: | ---: | ---: | ---: |
| `CryGame.dll` | `CryGame` | `0x33000000` | 3,553 | 765 | **389** | 0 | 234 |
| `Cry3DEngine.dll` | `Cry3DEngine` | `0x30000000` | 687 | 139 | **85** | 0 | 59 |
| `CrySystem.dll` | `CrySystem` | `0x36500000` | 1,939 | 388 | **176** | 0 | 295 |
| `CryPhysics.dll` | `CryPhysics` | `0x35000000` | 392 | 37 | **15** | 0 | 115 |
| `XRenderD3D9.dll` | `RenderDll` | `0x38000000` | 2,189 | 316 | **154** | 4 | 160 |
| `CryAnimation.dll` | `CryAnimation` | `0x31500000` | 2,112 | 94 | **63** | 0 | 146 |
| `CryAISystem.dll` | `CryAISystem` | `0x31000000` | 428 | 36 | **9** | 256 | 120 |
| `CryNetwork.dll` | `CryNetwork` | `0x34500000` | 2,421 | 184 | **62** | 0 | 213 |
| `CryEntitySystem.dll` | `CryEntitySystem` | `0x32000000` | 692 | 45 | **26** | 0 | 131 |
| `CryScriptSystem.dll` | `CryScriptSystem` | `0x35500000` | 592 | 131 | **91** | 0 | 181 |

## 3. Registered Engine & Game CVars (`751` Unique CVars)

### `Cry3DEngine` CVars (`4`)

| CVar | Default | Source (`file:line`) | Description |
| :--- | :--- | :--- | :--- |
| `e_SupportLightmaps` | `"1"` | `Meshidx.cpp:71` |  |
| `e_capture_file_format` | `"JPG"` | `cvars.cpp:179` | Set output image file format for video capturing. Can be JPG or TGA |
| `e_capture_folder` | `"CaptureOutput"` | `cvars.cpp:178` | Set output folder for video capturing |
| `e_deformable_terrain` | `"1"` | `cvars.cpp:181` |  |

### `CryEntitySystem` CVars (`32`)

| CVar | Default | Source (`file:line`) | Description |
| :--- | :--- | :--- | :--- |
| `eks` | `"0"` | `EntityCamera.cpp:54` |  |
| `es_CharZOffsetSpeed` | `"2.0"` | `EntitySystem.cpp:178` |  |
| `es_DebugTimer` | `"0"` | `EntitySystem.cpp:116` |  |
| `es_EnableCloth` | `"1"` | `EntitySystem.cpp:176` |  |
| `es_HitCharacters` | `"1"` | `EntitySystem.cpp:172` |  |
| `es_HitDeadBodies` | `"1"` | `EntitySystem.cpp:174` |  |
| `es_ImpulseScale` | `"0.0"` | `EntitySystem.cpp:156` |  |
| `es_MaxImpulseAdjMass` | `"2000.0"` | `EntitySystem.cpp:160` |  |
| `es_MinImpulseVel` | `"0.0"` | `EntitySystem.cpp:152` |  |
| `es_OnDemandPhysics` | `"0"` | `EntitySystem.cpp:148` |  |
| `es_PiercingCamera` | `"0"` | `EntitySystem.cpp:132` |  |
| `es_SplashThreshold` | `"1.0"` | `EntitySystem.cpp:164` |  |
| `es_SplashTimeout` | `"3.0"` | `EntitySystem.cpp:168` |  |
| `es_UpdateAI` | `"1"` | `EntitySystem.cpp:96` |  |
| `es_UpdateBonePositions` | `"1"` | `EntitySystem.cpp:84` |  |
| `es_UpdateCamera` | `"1"` | `EntitySystem.cpp:120` |  |
| `es_UpdateCollision` | `"1"` | `EntitySystem.cpp:104` |  |
| `es_UpdateCollisionScript` | `"1"` | `EntitySystem.cpp:124` |  |
| `es_UpdateContainer` | `"1"` | `EntitySystem.cpp:108` |  |
| `es_UpdateCoocooEgg` | `"1"` | `EntitySystem.cpp:128` |  |
| `es_UpdateEntities` | `"1"` | `EntitySystem.cpp:100` |  |
| `es_UpdateInvisibleCharacter` | `"0"` | `EntitySystem.cpp:80` |  |
| `es_UpdatePhysics` | `"1"` | `EntitySystem.cpp:92` |  |
| `es_UpdateScript` | `"1"` | `EntitySystem.cpp:88` |  |
| `es_UpdateTimer` | `"1"` | `EntitySystem.cpp:112` |  |
| `es_VisCheckForUpdate` | `"1"` | `EntitySystem.cpp:136` |  |
| `es_bboxes` | `"0"` | `EntitySystem.cpp:68` |  |
| `es_helpers` | `"0"` | `EntitySystem.cpp:72` |  |
| `es_profileentities` | `"0"` | `EntitySystem.cpp:76` |  |
| `p_characterik` | `"1"` | `EntitySystem.cpp:64` |  |
| `why` | `"0"` | `EntityCamera.cpp:53` |  |
| `zed` | `"0"` | `EntityCamera.cpp:52` |  |

### `CryFont` CVars (`2`)

| CVar | Default | Source (`file:line`) | Description |
| :--- | :--- | :--- | :--- |
| `r_DumpFontNames` | `"0"` | `CryFont.cpp:37` | Displays a list of fonts currently loaded! |
| `r_DumpFontTexture` | `"0"` | `CryFont.cpp:32` | Dumps the specified font's texture to a bitmap file!\n\nUsage: r_DumpFontTexture <fontname> <filename> |

### `CryGame` CVars (`240`)

| CVar | Default | Source (`file:line`) | Description |
| :--- | :--- | :--- | :--- |
| `JumpNegativeImpulse` | `"0.0f"` | `GameActionInput.cpp:1015` |  |
| `ThirdPersonAngle` | `".2"` | `GameActionInput.cpp:589` |  |
| `ThirdPersonOffs` | `"1.7"` | `GameActionInput.cpp:591` |  |
| `ThirdPersonOffsAngHor` | `"30.0"` | `GameActionInput.cpp:592` |  |
| `ThirdPersonOffsAngVert` | `"30.0"` | `GameActionInput.cpp:593` |  |
| `ThirdPersonRange` | `"7"` | `GameActionInput.cpp:577` |  |
| `ThirdPersonRangeBoat` | `"12"` | `GameActionInput.cpp:583` |  |
| `a_draw_area` | `"0"` | `GameActionInput.cpp:959` |  |
| `a_log_area` | `"0"` | `GameActionInput.cpp:963` |  |
| `ai_num_of_bots` | `"0"` | `GameActionInput.cpp:461` |  |
| `b_accelerationv` | `"100000.0"` | `XplayerVehicle.cpp:1003` | This variable is not used. |
| `b_camera` | `"0"` | `XplayerVehicle.cpp:1010` | This variable is not used. |
| `b_dump` | `"2000.4"` | `XplayerVehicle.cpp:995` | This variable is not used. |
| `b_dumprot` | `"9000.4"` | `XplayerVehicle.cpp:996` | This variable is not used. |
| `b_dumpv` | `"1500.4"` | `XplayerVehicle.cpp:997` | This variable is not used. |
| `b_dumpvh` | `"10000.4"` | `XplayerVehicle.cpp:998` | This variable is not used. |
| `b_float` | `"7"` | `XplayerVehicle.cpp:1005` | This variable is not used. |
| `b_speedminturn` | `"5.0"` | `XplayerVehicle.cpp:1004` | This variable is not used. |
| `b_speedv` | `"35000.0"` | `XplayerVehicle.cpp:1002` | This variable is not used. |
| `b_stand` | `"10000.5"` | `XplayerVehicle.cpp:999` | This variable is not used. |
| `b_tilt` | `"2.0"` | `XplayerVehicle.cpp:1001` | This variable is not used. |
| `b_turn` | `"12000.0"` | `XplayerVehicle.cpp:1000` | This variable is not used. |
| `b_wmomentum` | `"500.5"` | `XplayerVehicle.cpp:1008` | This variable is not used. |
| `b_wscale` | `"2.1"` | `XplayerVehicle.cpp:1006` | This variable is not used. |
| `b_wscalew` | `"2.1"` | `XplayerVehicle.cpp:1007` | This variable is not used. |
| `cl_ExplShakeAmplH` | `".001"` | `XClient.cpp:256` |  |
| `cl_ExplShakeAmplV` | `".001"` | `XClient.cpp:261` |  |
| `cl_ExplShakeD` | `".07"` | `XClient.cpp:252` |  |
| `cl_ExplShakeFreq` | `"11.73"` | `XClient.cpp:266` |  |
| `cl_ExplShakeTime` | `"1.73"` | `XClient.cpp:271` |  |
| `cl_ViewFace` | `"0"` | `GameActionInput.cpp:619` |  |
| `cl_aim_sensitivity` | `"0.8"` | `GameActionInput.cpp:1024` | Mouse sensitivity multiplier while aiming/zooming (default 0.8) |
| `cl_cmdrate` | `"40"` | `XClient.cpp:245` |  |
| `cl_debug_f8` | `"1"` | `GameActionInput.cpp:1032` | Enable F8 in-game Debug Menu (0=off, 1=on) |
| `cl_debug_weapon_ang_x` | `"0.0"` | `GameActionInput.cpp:1028` | Debug weapon angle Pitch (X) offset |
| `cl_debug_weapon_ang_y` | `"0.0"` | `GameActionInput.cpp:1029` | Debug weapon angle Roll (Y) offset |
| `cl_debug_weapon_ang_z` | `"0.0"` | `GameActionInput.cpp:1030` | Debug weapon angle Yaw (Z) offset |
| `cl_debug_weapon_pos_x` | `"0.0"` | `GameActionInput.cpp:1025` | Debug weapon position X offset |
| `cl_debug_weapon_pos_y` | `"0.0"` | `GameActionInput.cpp:1026` | Debug weapon position Y offset |
| `cl_debug_weapon_pos_z` | `"0.0"` | `GameActionInput.cpp:1027` | Debug weapon position Z offset |
| `cl_display_hud` | `"1"` | `GameActionInput.cpp:623` |  |
| `cl_hud_name` | `"hud.lua"` | `GameActionInput.cpp:639` |  |
| `cl_hud_pickup_icons` | `"1"` | `GameActionInput.cpp:631` |  |
| `cl_infinite_ammo` | `"0"` | `GameActionInput.cpp:1031` | Toggle infinite ammo cheat (0=off, 1=on) |
| `cl_installshieldversion` | `"44"` | `GameActionInput.cpp:536` |  |
| `cl_lazy_weapon` | `"0.6"` | `GameActionInput.cpp:415` |  |
| `cl_loadtimeout` | `"120.0"` | `GameActionInput.cpp:492` |  |
| `cl_motiontracker` | `"1"` | `GameActionInput.cpp:627` |  |
| `cl_msg_notification` | `"1"` | `GameActionInput.cpp:635` |  |
| `cl_netstats` | `"0"` | `XClient.cpp:241` |  |
| `cl_password` | `""` | `GameActionInput.cpp:643` |  |
| `cl_playerclassid` | `"1"` | `XClient.cpp:237` |  |
| `cl_projectile_light` | `"2"` | `GameActionInput.cpp:430` |  |
| `cl_rcon_password` | `""` | `GameActionInput.cpp:605` |  |
| `cl_rcon_port` | `"49001"` | `GameActionInput.cpp:601` |  |
| `cl_rcon_serverip` | `""` | `GameActionInput.cpp:597` |  |
| `cl_runheight` | `"0.03"` | `XClient.cpp:229` |  |
| `cl_runheightspeed` | `"1.5"` | `XClient.cpp:233` |  |
| `cl_runpitch` | `"0.4"` | `XClient.cpp:225` |  |
| `cl_runroll` | `"0"` | `XClient.cpp:221` |  |
| `cl_saveubipassword` | `"1"` | `GameActionInput.cpp:313` |  |
| `cl_scope_flare` | `"1"` | `GameActionInput.cpp:410` |  |
| `cl_screenshake_scale` | `&cl_screenshake_scale` | `GameActionInput.cpp:809` |  |
| `cl_snoopcount` | `"20.0"` | `GameActionInput.cpp:511` |  |
| `cl_snoopretries` | `"2.0"` | `GameActionInput.cpp:507` |  |
| `cl_snooptimeout` | `"1.0"` | `GameActionInput.cpp:502` |  |
| `cl_sound_detection_max_distance` | `"50"` | `XClient.cpp:277` |  |
| `cl_sound_detection_min_distance` | `"2"` | `XClient.cpp:278` |  |
| `cl_sound_event_radius` | `"50"` | `XClient.cpp:279` |  |
| `cl_sound_event_timeout` | `"1"` | `XClient.cpp:280` |  |
| `cl_timeout` | `"5.0"` | `GameActionInput.cpp:497` |  |
| `cl_use_joypad` | `"0"` | `GameActionInput.cpp:420` |  |
| `cl_weapon_fx` | `"2"` | `GameActionInput.cpp:425` |  |
| `cl_weapon_light` | `"2"` | `GameActionInput.cpp:435` |  |
| `demo_file` | `"timedemo"` | `GameActionInput.cpp:1009` |  |
| `demo_noinfo` | `&m_demo_noinfo` | `TimeDemoRecorder.cpp:101` |  |
| `demo_num_runs` | `&m_maxLoops` | `TimeDemoRecorder.cpp:99` |  |
| `demo_quit` | `&m_demo_quit` | `TimeDemoRecorder.cpp:102` |  |
| `demo_screenshot_frame` | `&m_demo_screenshot_frame` | `TimeDemoRecorder.cpp:103` |  |
| `demo_scroll_pause` | `&m_demo_scroll_pause` | `TimeDemoRecorder.cpp:100` |  |
| `e_flocks` | `&m_e_flocks` | `Flock.cpp:1613` |  |
| `e_flocks_hunt` | `&m_e_flocks_hunt` | `Flock.cpp:1614` |  |
| `g_GC_Frequence` | `"1200"` | `GameActionInput.cpp:477` |  |
| `g_GameType` | `"Default"` | `GameActionInput.cpp:571` |  |
| `g_LeftHanded` | `"0"` | `GameActionInput.cpp:575` | Sets left-handed 1st person weapons |
| `g_LevelName` | `"0.4"` | `GameActionInput.cpp:661` |  |
| `g_LevelStated` | `"0"` | `GameActionInput.cpp:670` |  |
| `g_MP_fixed_timestep` | `"0"` | `GameActionInput.cpp:452` |  |
| `g_Menu3D` | `"1"` | `GameActionInput.cpp:662` | Enable 3D live beach main menu |
| `g_NoMenu` | `"0"` | `Game.cpp:2272` |  |
| `g_Render` | `"1"` | `GameActionInput.cpp:614` |  |
| `g_StartLevel` | `"DEFAULT"` | `GameActionInput.cpp:667` |  |
| `g_StartMission` | `""` | `GameActionInput.cpp:678` |  |
| `g_gore` | `"0"` | `GameActionInput.cpp:718` |  |
| `g_internet_simulator_maxping` | `"0"` | `GameActionInput.cpp:395` |  |
| `g_internet_simulator_minping` | `"0"` | `GameActionInput.cpp:400` |  |
| `g_internet_simulator_packetloss` | `"0"` | `GameActionInput.cpp:405` |  |
| `g_language` | `"english"` | `GameActionInput.cpp:467` |  |
| `g_maxfps` | `"500"` | `GameActionInput.cpp:457` |  |
| `g_playerprofile` | `"default"` | `GameActionInput.cpp:471` |  |
| `g_serverprofile` | `""` | `GameActionInput.cpp:474` |  |
| `g_timezone` | `"0"` | `GameActionInput.cpp:440` |  |
| `game_AI_Invulnerable` | `"0"` | `GameActionInput.cpp:985` |  |
| `game_Accuracy` | `"1"` | `GameActionInput.cpp:977` |  |
| `game_AdaptiveDifficulty` | `"0"` | `GameActionInput.cpp:969` |  |
| `game_Aggression` | `"1"` | `GameActionInput.cpp:973` |  |
| `game_Allow_AI_Movement` | `"1"` | `GameActionInput.cpp:981` |  |
| `game_DifficultyLevel` | `"2"` | `GameActionInput.cpp:967` |  |
| `game_GliderBackImpulse` | `"2.5f"` | `GameActionInput.cpp:997` |  |
| `game_GliderDamping` | `"0.15f"` | `GameActionInput.cpp:1000` |  |
| `game_GliderGravity` | `"-0.1f"` | `GameActionInput.cpp:994` |  |
| `game_GliderStartGravity` | `"-0.8f"` | `GameActionInput.cpp:1003` |  |
| `game_Health` | `"1"` | `GameActionInput.cpp:990` |  |
| `game_fov` | `"140"` | `GameActionInput.cpp:1021` |  |
| `game_subtitles` | `"0"` | `GameActionInput.cpp:1013` | toggles game subtitles |
| `gr_first_person_spectator` | `"0"` | `GameActionInput.cpp:1020` |  |
| `h_drawbelow` | `"0"` | `XplayerVehicle.cpp:1024` |  |
| `hud_crosshair` | `"0"` | `GameActionInput.cpp:1022` | Enable HUD crosshairs (0=off, 1=on) |
| `hud_hitmarkers` | `"1"` | `GameActionInput.cpp:1023` | Enable HUD hitmarkers and hitmarker audio (0=off, 1=on) |
| `m_jump_arc` | `"25.4"` | `GameActionInput.cpp:745` |  |
| `m_jump_vel` | `"15.4"` | `GameActionInput.cpp:744` |  |
| `mp_model` | `"objects/characters/pmodels/hero/hero_mp.cgf"` | `GameActionInput.cpp:657` |  |
| `p_ai_crouchspeedmult` | `"0.8"` | `GameActionInput.cpp:836` |  |
| `p_ai_pronespeedmult` | `"0.5"` | `GameActionInput.cpp:840` |  |
| `p_ai_rrunspeedmult` | `"3.63"` | `GameActionInput.cpp:844` |  |
| `p_ai_runspeedmult` | `"3.63"` | `GameActionInput.cpp:832` |  |
| `p_ai_rwalkspeedmult` | `"0.81"` | `GameActionInput.cpp:848` |  |
| `p_ai_xrunspeedmult` | `"1.5"` | `GameActionInput.cpp:852` |  |
| `p_ai_xwalkspeedmult` | `"0.94"` | `GameActionInput.cpp:856` |  |
| `p_always_run` | `"1"` | `GameActionInput.cpp:463` |  |
| `p_autocenterdelay` | `"30"` | `XplayerVehicle.cpp:1020` | idle time before force autoCenter |
| `p_autocenterspeed` | `"20"` | `XplayerVehicle.cpp:1021` | speed of autoCentering - inverted (the bigger - the slower) |
| `p_bob_fcoeff` | `"15.0"` | `GameActionInput.cpp:767` |  |
| `p_bob_length` | `"7.4"` | `GameActionInput.cpp:765` |  |
| `p_bob_pitch` | `"0.2"` | `GameActionInput.cpp:763` |  |
| `p_bob_roll` | `"0.2"` | `GameActionInput.cpp:764` |  |
| `p_bob_weapon` | `"0.002"` | `GameActionInput.cpp:766` |  |
| `p_camerasmoothscale` | `"5"` | `XplayerVehicle.cpp:1013` | when driving vehicles. |
| `p_camerasmoothtime` | `".6"` | `XplayerVehicle.cpp:1012` | when entering/leaving vehicles. |
| `p_camerasmoothvlimit` | `"20"` | `XplayerVehicle.cpp:1014` | camera transition scale to vehicle speed when leaving moving vehicles. |
| `p_color` | `"4"` | `GameActionInput.cpp:649` |  |
| `p_deadbody` | `"1"` | `GameActionInput.cpp:687` |  |
| `p_deathtime` | `"30.0"` | `GameActionInput.cpp:772` |  |
| `p_eye_fire` | `"1"` | `GameActionInput.cpp:955` |  |
| `p_gravity_modifier` | `"1.0"` | `GameActionInput.cpp:768` |  |
| `p_head_camera` | `"0"` | `GameActionInput.cpp:951` |  |
| `p_hit_impulse` | `"0.01"` | `GameActionInput.cpp:683` |  |
| `p_jump_force` | `"4.4"` | `GameActionInput.cpp:754` |  |
| `p_jump_run_d` | `"3.8"` | `GameActionInput.cpp:757` |  |
| `p_jump_run_h` | `"1.3"` | `GameActionInput.cpp:758` |  |
| `p_jump_run_time` | `".4"` | `GameActionInput.cpp:756` |  |
| `p_jump_walk_d` | `"2.8"` | `GameActionInput.cpp:759` |  |
| `p_jump_walk_h` | `"1.25"` | `GameActionInput.cpp:760` |  |
| `p_jump_walk_time` | `".2"` | `GameActionInput.cpp:755` |  |
| `p_lean_offset` | `".50"` | `GameActionInput.cpp:762` |  |
| `p_leavevehiclebrake` | `"10"` | `XplayerVehicle.cpp:1017` | speed thrashold to have breaks on when driver is out |
| `p_leavevehiclebrakedelay` | `"2"` | `XplayerVehicle.cpp:1018` | delay before wehicle stops after driver out is out |
| `p_leavevehicleimpuls` | `"20"` | `XplayerVehicle.cpp:1016` | impilse scale to vehicle speed when leaving moving vehicles. |
| `p_lightfrustum` | `"30.0"` | `GameActionInput.cpp:865` |  |
| `p_lightrange` | `"15.0"` | `GameActionInput.cpp:861` |  |
| `p_limp` | `"0"` | `GameActionInput.cpp:917` |  |
| `p_model` | `"objects/characters/pmodels/hero/hero.cgf"` | `GameActionInput.cpp:653` |  |
| `p_name` | `"Jack Carver"` | `GameActionInput.cpp:646` |  |
| `p_restore_halfhealth` | `"0"` | `GameActionInput.cpp:770` |  |
| `p_rotate_Move` | `"0"` | `GameActionInput.cpp:947` |  |
| `p_rotate_head` | `"1"` | `GameActionInput.cpp:943` |  |
| `p_speed_crouch` | `"1.0"` | `GameActionInput.cpp:752` |  |
| `p_speed_prone` | `"0.4"` | `GameActionInput.cpp:753` |  |
| `p_speed_run` | `"3.4"` | `GameActionInput.cpp:746` |  |
| `p_speed_walk` | `"2.1"` | `GameActionInput.cpp:751` |  |
| `p_sprint_decoy` | `"20.0"` | `GameActionInput.cpp:748` |  |
| `p_sprint_restore_idle` | `"14.0"` | `GameActionInput.cpp:750` |  |
| `p_sprint_restore_run` | `"7.0"` | `GameActionInput.cpp:749` |  |
| `p_sprint_scale` | `"1.7"` | `GameActionInput.cpp:747` |  |
| `p_waterbob_mindepth` | `"0.5"` | `GameActionInput.cpp:790` |  |
| `p_waterbob_pitch` | `"0.0"` | `GameActionInput.cpp:774` |  |
| `p_waterbob_pitchspeed` | `"0.2"` | `GameActionInput.cpp:778` |  |
| `p_waterbob_roll` | `"0.0"` | `GameActionInput.cpp:782` |  |
| `p_waterbob_rollspeed` | `"0.35"` | `GameActionInput.cpp:786` |  |
| `p_weapon_switch` | `"0"` | `GameActionInput.cpp:794` |  |
| `pa_blend0` | `"0.3"` | `GameActionInput.cpp:891` |  |
| `pa_blend1` | `"0.1"` | `GameActionInput.cpp:895` |  |
| `pa_blend2` | `"-1.0"` | `GameActionInput.cpp:900` |  |
| `pa_forcerelax` | `"0"` | `GameActionInput.cpp:904` |  |
| `pa_leg_idletime` | `"1"` | `GameActionInput.cpp:871` |  |
| `pa_leg_limitaim` | `"45"` | `GameActionInput.cpp:887` |  |
| `pa_leg_limitidle` | `"110"` | `GameActionInput.cpp:883` |  |
| `pa_leg_velidle` | `"170"` | `GameActionInput.cpp:879` |  |
| `pa_leg_velmoving` | `"350"` | `GameActionInput.cpp:875` |  |
| `pa_spine` | `".3"` | `GameActionInput.cpp:908` |  |
| `pa_spine1` | `".4"` | `GameActionInput.cpp:912` |  |
| `physics_quality` | `"2"` | `GameActionInput.cpp:1011` |  |
| `pl_dist` | `"600"` | `GameActionInput.cpp:926` |  |
| `pl_fadescale` | `"1.3"` | `GameActionInput.cpp:934` |  |
| `pl_force` | `"0"` | `GameActionInput.cpp:922` |  |
| `pl_head` | `"0"` | `GameActionInput.cpp:938` |  |
| `pl_intensity` | `"1"` | `GameActionInput.cpp:930` |  |
| `s_DraculaVO` | `"0"` | `GameActionInput.cpp:442` |  |
| `s_MasterVolume` | `"1.0"` | `GameActionInput.cpp:663` | Master audio volume (0.0..1.0, where 0.5 is baseline and 1.0 is default) |
| `sv_cheater_ban` | `"0"` | `GameActionInput.cpp:490` | Ban player suspected cheating.\n |
| `sv_cheater_kick` | `"1"` | `GameActionInput.cpp:489` | Kick player suspected cheating.\n |
| `sv_mapcyclefile` | `"profiles/server/mapcycle.txt"` | `GameActionInput.cpp:485` |  |
| `sv_max_scheduling_delay` | `"200"` | `GameActionInput.cpp:556` |  |
| `sv_maxcmdrate` | `"100"` | `GameActionInput.cpp:522` |  |
| `sv_maxplayers` | `"16"` | `GameActionInput.cpp:532` |  |
| `sv_maxrate` | `"30000"` | `GameActionInput.cpp:541` |  |
| `sv_maxrate_lan` | `"100000"` | `GameActionInput.cpp:545` |  |
| `sv_maxupdaterate` | `"50"` | `GameActionInput.cpp:516` |  |
| `sv_min_scheduling_delay` | `"100"` | `GameActionInput.cpp:560` |  |
| `sv_name` | `szServerName.c_str(` | `GameActionInput.cpp:568` |  |
| `sv_netstats` | `"0"` | `GameActionInput.cpp:549` |  |
| `sv_password` | `""` | `GameActionInput.cpp:528` |  |
| `sv_port` | `DEFAULT_SERVERPORT_STR` | `GameActionInput.cpp:481` |  |
| `sv_rcon_password` | `""` | `GameActionInput.cpp:608` |  |
| `sv_timeout` | `"60"` | `GameActionInput.cpp:671` |  |
| `ui_BackGroundVideo` | `"1"` | `UICVars.cpp:41` | Enable/Disable Background video playback. [1 = on / 0 = off] |
| `ui_EasyToolTip` | `"0"` | `UICVars.cpp:47` | Enable/Disable easy tooltips. [1 = on / 2 = off]\nEasy tooltips, don't require the mouse to be still. |
| `ui_RepeatDelay` | `"200"` | `UICVars.cpp:44` | Set the timer to trigger the key repeat, in miliseconds! |
| `ui_RepeatSpeed` | `"40"` | `UICVars.cpp:45` | Set the key repeat speed, in key/second! |
| `ui_ToolTipDelay` | `"1500"` | `UICVars.cpp:46` | Set the delay before a tooltip appears, in miliseconds! |
| `ui_ToolTips` | `"1"` | `UICVars.cpp:48` | Enable/Disable tooltips. [1 = on / 2 = off] |
| `ui_TriggerUIEvents` | `"1"` | `UICVars.cpp:42` | Enable/Disable UI event triggers! [1 = on / 2 = off]\nDefault is 1! |
| `ui_TriggerWidgetEvents` | `"1"` | `UICVars.cpp:43` | Enable/Disable Widget event triggers! [1 = on / 2 = off]\nDefault is 1! |
| `w_accuracy_decay_speed` | `&w_accuracy_decay_speed` | `GameActionInput.cpp:828` |  |
| `w_accuracy_gain_scale` | `&w_accuracy_gain_scale` | `GameActionInput.cpp:829` |  |
| `w_fov` | `"90.0"` | `GameActionInput.cpp:1034` | Weapon projection FOV degrees |
| `w_hip_sway` | `&w_hip_sway` | `GameActionInput.cpp:823` |  |
| `w_lock_recoil_horizontal` | `&w_lock_recoil_horizontal` | `GameActionInput.cpp:808` |  |
| `w_recoil_max_degree` | `&w_recoil_max_degree` | `GameActionInput.cpp:810` |  |
| `w_recoil_speed_down` | `&w_recoil_speed_down` | `GameActionInput.cpp:826` |  |
| `w_recoil_speed_up` | `&w_recoil_speed_up` | `GameActionInput.cpp:825` |  |
| `w_recoil_vertical_only` | `&w_recoil_vertical_only` | `GameActionInput.cpp:807` |  |
| `w_scale_y` | `"1.0"` | `GameActionInput.cpp:1033` | Weapon length Y scale (flattening) |
| `w_underwaterbubbles` | `"1"` | `GameActionInput.cpp:447` |  |
| `w_vrecoil_ads_scale` | `&w_vrecoil_ads_scale` | `GameActionInput.cpp:820` |  |
| `w_vrecoil_cam_scale` | `&w_vrecoil_cam_scale` | `GameActionInput.cpp:822` |  |
| `w_vrecoil_enable` | `&w_vrecoil_enable` | `GameActionInput.cpp:818` |  |
| `w_vrecoil_hip_scale` | `&w_vrecoil_hip_scale` | `GameActionInput.cpp:821` |  |
| `w_vrecoil_scale` | `&w_vrecoil_scale` | `GameActionInput.cpp:819` |  |
| `zz0x067MD4` | `"DEVMODE"` | `GameActionInput.cpp:1007` |  |

### `CryInput` CVars (`7`)

| CVar | Default | Source (`file:line`) | Description |
| :--- | :--- | :--- | :--- |
| `i_bufferedkeys` | `"1"` | `XKeyboard.cpp:137` |  |
| `i_dinputkeys` | `"1"` | `XKeyboard.cpp:142` |  |
| `i_mouse_accel` | `"0.0"` | `XMouse.cpp:61` |  |
| `i_mouse_accel_max` | `"100.0"` | `XMouse.cpp:67` |  |
| `i_mouse_buffered` | `"0"` | `XMouse.cpp:55` |  |
| `i_mouse_mirror` | `"0"` | `XMouse.cpp:79` |  |
| `i_mouse_smooth` | `"0.0"` | `XMouse.cpp:73` |  |

### `CryMovie` CVars (`1`)

| CVar | Default | Source (`file:line`) | Description |
| :--- | :--- | :--- | :--- |
| `mov_NoCutscenes` | `&m_mov_NoCutscenes` | `Movie.cpp:48` |  |

### `CryNetwork` CVars (`10`)

| CVar | Default | Source (`file:line`) | Description |
| :--- | :--- | :--- | :--- |
| `cl_punkbuster` | `"0"` | `PunkBusterInterface.cpp:52` | Enables PunkBuster for client, 1=Enabled,0=Disabled |
| `fs_homepath` | `""` | `PunkBusterInterface.cpp:54` | Specifies alternate PunkBuster 'home' (if non-empty) |
| `net_cheatprotection` | `"0"` | `Network.cpp:236` |  |
| `net_compress_packets` | `"1"` | `Network.cpp:233` |  |
| `net_log` | `"0"` | `Network.cpp:234` |  |
| `sv_ServerType` | `"LAN"` | `Network.cpp:239` |  |
| `sv_authport` | `""` | `Network.cpp:246` |  |
| `sv_punkbuster` | `"0"` | `PunkBusterInterface.cpp:53` | Enables PunkBuster for server, 1=Enabled,0=Disabled |
| `sv_regserver_port` | `""` | `Network.cpp:242` |  |
| `sys_punkbuster_loaded` | `"1"` | `PunkBusterInterface.cpp:84` |  |

### `CryScriptSystem` CVars (`1`)

| CVar | Default | Source (`file:line`) | Description |
| :--- | :--- | :--- | :--- |
| `lua_stackonmalloc` | `&g_dumpStackOnAlloc` | `ScriptSystem.cpp:448` |  |

### `CrySoundSystem` CVars (`24`)

| CVar | Default | Source (`file:line`) | Description |
| :--- | :--- | :--- | :--- |
| `s_CapsCheck` | `"0"` | `SoundSystemCommon.cpp:87` |  |
| `s_CompatibleMode` | `"0"` | `SoundSystemCommon.cpp:85` |  |
| `s_DebugMusic` | `"0"` | `MusicSystem.cpp:73` |  |
| `s_DebugSound` | `"0"` | `SoundSystemCommon.cpp:53` |  |
| `s_DopplerEnable` | `"0"` | `SoundSystemCommon.cpp:17` |  |
| `s_DopplerValue` | `"1.0"` | `SoundSystemCommon.cpp:21` |  |
| `s_DummySound` | `"0"` | `SoundSystemCommon.cpp:8` |  |
| `s_EnableSoundFX` | `"1"` | `SoundSystemCommon.cpp:49` |  |
| `s_InactiveSoundIterationTimeout` | `"1"` | `SoundSystemCommon.cpp:61` |  |
| `s_MaxActiveSoundSpots` | `"100"` | `SoundSystemCommon.cpp:81` |  |
| `s_MaxHWChannels` | `"28"` | `SoundSystemCommon.cpp:71` |  |
| `s_MaxSoundDist` | `"500"` | `SoundSystemCommon.cpp:14` |  |
| `s_MinHWChannels` | `"16"` | `SoundSystemCommon.cpp:63` |  |
| `s_MinRepeatSoundTimeout` | `"200"` | `SoundSystemCommon.cpp:83` |  |
| `s_MusicEnable` | `"1"` | `MusicSystem.cpp:77` | enable/disable music |
| `s_MusicMaxPatterns` | `"12"` | `MusicSystem.cpp:78` |  |
| `s_MusicStreamedData` | `"0"` | `MusicSystem.cpp:82` |  |
| `s_MusicVolume` | `"0.5"` | `SoundSystemCommon.cpp:29` |  |
| `s_SFXVolume` | `"1"` | `SoundSystemCommon.cpp:25` |  |
| `s_SampleRate` | `"44100"` | `SoundSystemCommon.cpp:33` |  |
| `s_SoundEnable` | `"1"` | `SoundSystemCommon.cpp:10` |  |
| `s_SoundInfo` | `"0"` | `SoundSystemCommon.cpp:57` |  |
| `s_SpeakerConfig` | `"5"` | `SoundSystemCommon.cpp:38` |  |
| `s_VisAreasPropagation` | `"10"` | `SoundSystemCommon.cpp:74` |  |

### `CrySystem` CVars (`85`)

| CVar | Default | Source (`file:line`) | Description |
| :--- | :--- | :--- | :--- |
| `ExitOnQuit` | `"1"` | `SystemInit.cpp:1395` |  |
| `MemInfo` | `"0"` | `SystemInit.cpp:1495` | Display memory information by modules |
| `MemStats` | `"0"` | `SystemInit.cpp:1412` |  |
| `MemStatsMaxDepth` | `"4"` | `SystemInit.cpp:1414` |  |
| `MemStatsThreshold` | `"32000"` | `SystemInit.cpp:1413` |  |
| `ai_noupdate` | `"0"` | `SystemInit.cpp:1410` |  |
| `con_display_last_messages` | `"0"` | `XConsole.cpp:115` |  |
| `con_line_buffer_size` | `"1000"` | `XConsole.cpp:116` |  |
| `e_EntitySuppressionLevel` | `"0"` | `SystemInit.cpp:1448` |  |
| `e_time_profiling` | `&m_e_time_profiling` | `Timer.cpp:73` |  |
| `e_time_smoothing` | `&m_e_time_smoothing` | `Timer.cpp:74` |  |
| `fixed_time_step` | `&m_fixed_time_step` | `Timer.cpp:75` |  |
| `i_direct_input` | `"1"` | `SystemInit.cpp:1397` |  |
| `log_FileVerbosity` | `"3"` | `Log.cpp:77` |  |
| `log_IncludeTime` | `"0"` | `Log.cpp:405` |  |
| `log_Verbosity` | `"5"` | `Log.cpp:73` |  |
| `p_GEB_max_cells` | `&pVars->nGEBMaxCells` | `SystemInit.cpp:654` |  |
| `p_accuracy_LCPCG` | `&pVars->accuracyLCPCG` | `SystemInit.cpp:665` |  |
| `p_accuracy_LCPCG_no_improvement` | `&pVars->accuracyLCPCGnoimprovement` | `SystemInit.cpp:689` |  |
| `p_accuracy_MC` | `&pVars->accuracyMC` | `SystemInit.cpp:663` |  |
| `p_break_on_validation` | `&pVars->bBreakOnValidation` | `SystemInit.cpp:642` |  |
| `p_collision_mode` | `&pVars->iCollisionMode` | `SystemInit.cpp:584` |  |
| `p_damping_group_size` | `&pVars->nGroupDamping` | `SystemInit.cpp:633` |  |
| `p_do_step` | `&pVars->bDoStep` | `SystemInit.cpp:592` |  |
| `p_draw_helpers` | `&pVars->iDrawHelpers` | `SystemInit.cpp:602` |  |
| `p_enforce_contacts` | `&pVars->bEnforceContacts` | `SystemInit.cpp:631` |  |
| `p_fixed_timestep` | `&pVars->fixedTimestep` | `SystemInit.cpp:597` |  |
| `p_fly_mode` | `&pVars->bFlyMode` | `SystemInit.cpp:581` |  |
| `p_gravity_z` | `&pVars->gravity.z` | `SystemInit.cpp:623` |  |
| `p_group_damping` | `&pVars->groupDamping` | `SystemInit.cpp:638` |  |
| `p_limit_simple_solver_energy` | `&pVars->bLimitSimpleSolverEnergy` | `SystemInit.cpp:707` |  |
| `p_list_active_objects` | `&pVars->bLogActiveObjects` | `SystemInit.cpp:651` |  |
| `p_max_LCPCG_fruitless_iters` | `&pVars->nMaxLCPCGFruitlessIters` | `SystemInit.cpp:687` |  |
| `p_max_LCPCG_iters` | `&pVars->nMaxLCPCGiters` | `SystemInit.cpp:683` |  |
| `p_max_LCPCG_microiters` | `&pVars->nMaxLCPCGmicroiters` | `SystemInit.cpp:678` |  |
| `p_max_LCPCG_microiters_final` | `&pVars->nMaxLCPCGmicroitersFinal` | `SystemInit.cpp:681` |  |
| `p_max_LCPCG_subiters` | `&pVars->nMaxLCPCGsubiters` | `SystemInit.cpp:674` |  |
| `p_max_LCPCG_subiters_final` | `&pVars->nMaxLCPCGsubitersFinal` | `SystemInit.cpp:676` |  |
| `p_max_MC_iters` | `&pVars->nMaxMCiters` | `SystemInit.cpp:661` |  |
| `p_max_contact_gap` | `&pVars->maxContactGap` | `SystemInit.cpp:613` |  |
| `p_max_contact_gap_player` | `&pVars->maxContactGapPlayer` | `SystemInit.cpp:618` |  |
| `p_max_contact_gap_simple` | `&pVars->maxContactGapSimple` | `SystemInit.cpp:702` |  |
| `p_max_contacts` | `&pVars->nMaxContacts` | `SystemInit.cpp:667` |  |
| `p_max_plane_contacts` | `&pVars->nMaxPlaneContacts` | `SystemInit.cpp:669` |  |
| `p_max_plane_contacts_distress` | `&pVars->nMaxPlaneContactsDistress` | `SystemInit.cpp:672` |  |
| `p_max_player_velocity` | `&pVars->maxVelPlayers` | `SystemInit.cpp:658` |  |
| `p_max_substeps` | `&pVars->nMaxSubsteps` | `SystemInit.cpp:624` |  |
| `p_max_unproj_vel` | `&pVars->maxUnprojVel` | `SystemInit.cpp:698` |  |
| `p_max_velocity` | `&pVars->maxVel` | `SystemInit.cpp:656` |  |
| `p_max_world_step` | `&pVars->maxWorldStep` | `SystemInit.cpp:709` |  |
| `p_min_LCPCG_improvement` | `&pVars->minLCPCGimprovement` | `SystemInit.cpp:685` |  |
| `p_min_separation_speed` | `&pVars->minSeparationSpeed` | `SystemInit.cpp:691` |  |
| `p_penalty_scale` | `&pVars->penaltyScale` | `SystemInit.cpp:700` |  |
| `p_profile_entities` | `&pVars->bProfileEntities` | `SystemInit.cpp:652` |  |
| `p_prohibit_unprojection` | `&pVars->bProhibitUnprojection` | `SystemInit.cpp:629` |  |
| `p_single_step_mode` | `&pVars->bSingleStepMode` | `SystemInit.cpp:586` |  |
| `p_skip_redundant_colldet` | `&pVars->bSkipRedundantColldet` | `SystemInit.cpp:704` |  |
| `p_time_granularity` | `&pVars->timeGranularity` | `SystemInit.cpp:647` |  |
| `p_unproj_vel_scale` | `&pVars->unprojVelScale` | `SystemInit.cpp:696` |  |
| `p_use_distance_contacts` | `&pVars->bUseDistanceContacts` | `SystemInit.cpp:694` |  |
| `profile` | `"0"` | `SystemInit.cpp:1453` | Enable profiling.\n |
| `profile_filter` | `""` | `SystemInit.cpp:1467` |  |
| `profile_graph` | `"0"` | `SystemInit.cpp:1484` |  |
| `profile_graphScale` | `"100"` | `SystemInit.cpp:1486` |  |
| `profile_network` | `"0"` | `SystemInit.cpp:1491` |  |
| `profile_pagefaults` | `"0"` | `SystemInit.cpp:1489` |  |
| `profile_peak` | `"10"` | `SystemInit.cpp:1493` |  |
| `r_ColorBits` | `"32"` | `SystemRender.cpp:798` |  |
| `r_DepthBits` | `"32"` | `SystemRender.cpp:801` |  |
| `r_DisplayInfo` | `"1"` | `SystemRender.cpp:811` |  |
| `r_Driver` | `"Direct3D9"` | `SystemRender.cpp:803` |  |
| `r_Fullscreen` | `"0"` | `SystemRender.cpp:807` |  |
| `r_Height` | `"768"` | `SystemRender.cpp:795` |  |
| `r_StencilBits` | `"8"` | `SystemRender.cpp:802` |  |
| `r_Width` | `"1024"` | `SystemRender.cpp:792` |  |
| `sys_SSInfo` | `"0"` | `SystemInit.cpp:1443` |  |
| `sys_StreamCallbackTimeBudget` | `"50000"` | `SystemInit.cpp:1416` |  |
| `sys_StreamCompressionMask` | `"8"` | `SystemInit.cpp:1421` |  |
| `sys_affinity` | `"0"` | `SystemWin32.cpp:90` |  |
| `sys_firstlaunch` | `"0"` | `SystemInit.cpp:1503` |  |
| `sys_noupdate` | `"0"` | `SystemInit.cpp:1433` |  |
| `sys_script_debugger` | `"0"` | `SystemInit.cpp:1405` |  |
| `sys_skiponlowspec` | `"0"` | `SystemInit.cpp:1497` |  |
| `sys_spec` | `"1"` | `SystemInit.cpp:1500` |  |
| `sys_warnings` | `"0"` | `SystemInit.cpp:1438` |  |

### `Editor` CVars (`1`)

| CVar | Default | Source (`file:line`) | Description |
| :--- | :--- | :--- | :--- |
| `ed_skyboxname` | `"InfRedGal"` | `ModelViewport.cpp:184` |  |

### `FarCry_WinSV` CVars (`1`)

| CVar | Default | Source (`file:line`) | Description |
| :--- | :--- | :--- | :--- |
| `sv_DedicatedMaxRate` | `"80"` | `DedicatedServer.cpp:147` |  |

### `RenderDll` CVars (`343`)

| CVar | Default | Source (`file:line`) | Description |
| :--- | :--- | :--- | :--- |
| `CV_ind_DrawBorderEdges` | `&CV_ind_DrawBorderEdges` | `Renderer.cpp:1081` |  |
| `CV_ind_ReverseShadowVolumes` | `&CV_ind_ReverseShadowVolumes` | `Renderer.cpp:1080` |  |
| `CV_ind_VisualizeShadowVolumes` | `&CV_ind_VisualizeShadowVolumes` | `Renderer.cpp:1079` |  |
| `GL_3DFX_gamma_control` | `&CV_gl_3dfx_gamma_control` | `GL_Renderer.cpp:139` |  |
| `GL_ARB_buffer_region` | `&CV_gl_arb_buffer_region` | `GL_Renderer.cpp:144` |  |
| `GL_ARB_fragment_program` | `&CV_gl_arb_fragment_program` | `GL_Renderer.cpp:149` |  |
| `GL_ARB_multisample` | `&CV_gl_arb_multisample` | `GL_Renderer.cpp:146` |  |
| `GL_ARB_multitexture` | `&CV_gl_arb_multitexture` | `GL_Renderer.cpp:141` |  |
| `GL_ARB_pbuffer` | `&CV_gl_arb_pbuffer` | `GL_Renderer.cpp:142` |  |
| `GL_ARB_pixel_format` | `&CV_gl_arb_pixel_format` | `GL_Renderer.cpp:143` |  |
| `GL_ARB_render_texture` | `&CV_gl_arb_render_texture` | `GL_Renderer.cpp:145` |  |
| `GL_ARB_texture_compression` | `&CV_gl_arb_texture_compression` | `GL_Renderer.cpp:140` |  |
| `GL_ARB_texture_env_combine` | `&CV_gl_arb_texture_env_combine` | `GL_Renderer.cpp:150` |  |
| `GL_ARB_vertex_buffer_object` | `&CV_gl_arb_vertex_buffer_object` | `GL_Renderer.cpp:148` |  |
| `GL_ARB_vertex_program` | `&CV_gl_arb_vertex_program` | `GL_Renderer.cpp:147` |  |
| `GL_ATI_fragment_shader` | `&CV_gl_ati_fragment_shader` | `GL_Renderer.cpp:189` |  |
| `GL_ATI_separate_stencil` | `&CV_gl_ati_separate_stencil` | `GL_Renderer.cpp:188` |  |
| `GL_ClipPlanes` | `&CV_gl_clipplanes` | `GL_Renderer.cpp:198` |  |
| `GL_EXT_Compiled_Vertex_Array` | `&CV_gl_ext_compiled_vertex_array` | `GL_Renderer.cpp:155` |  |
| `GL_EXT_bgra` | `&CV_gl_ext_bgra` | `GL_Renderer.cpp:152` |  |
| `GL_EXT_depth_bounds_test` | `&CV_gl_ext_depth_bounds_test` | `GL_Renderer.cpp:153` |  |
| `GL_EXT_multi_draw_arrays` | `&CV_gl_ext_multi_draw_arrays` | `GL_Renderer.cpp:154` |  |
| `GL_EXT_paletted_texture` | `&CV_gl_ext_paletted_texture` | `GL_Renderer.cpp:159` |  |
| `GL_EXT_secondary_color` | `&CV_gl_ext_secondary_color` | `GL_Renderer.cpp:158` |  |
| `GL_EXT_separate_specular_color` | `&CV_gl_ext_separate_specular_color` | `GL_Renderer.cpp:157` |  |
| `GL_EXT_stencil_two_side` | `&CV_gl_ext_stencil_two_side` | `GL_Renderer.cpp:160` |  |
| `GL_EXT_stencil_wrap` | `&CV_gl_ext_stencil_wrap` | `GL_Renderer.cpp:161` |  |
| `GL_EXT_swapcontrol` | `&CV_gl_ext_swapcontrol` | `GL_Renderer.cpp:151` |  |
| `GL_EXT_texture_cube_map` | `&CV_gl_ext_texture_cube_map` | `GL_Renderer.cpp:156` |  |
| `GL_EXT_texture_env_add` | `&CV_gl_ext_texture_env_add` | `GL_Renderer.cpp:163` |  |
| `GL_EXT_texture_env_combine` | `&CV_gl_ext_texture_env_combine` | `GL_Renderer.cpp:164` |  |
| `GL_EXT_texture_filter_anisotropic` | `&CV_gl_ext_texture_filter_anisotropic` | `GL_Renderer.cpp:162` |  |
| `GL_EXT_texture_rectangle` | `&CV_gl_ext_texture_rectangle` | `GL_Renderer.cpp:165` |  |
| `GL_HP_occlusion_test` | `&CV_gl_hp_occlusion_test` | `GL_Renderer.cpp:166` |  |
| `GL_MaxTexSize` | `&CV_gl_maxtexsize` | `GL_Renderer.cpp:209` |  |
| `GL_MipProcedures` | `&CV_gl_mipprocedures` | `GL_Renderer.cpp:211` |  |
| `GL_NV30_PS20` | `&CV_gl_nv30_ps20` | `GL_Renderer.cpp:193` |  |
| `GL_NV_fence` | `&CV_gl_nv_fence` | `GL_Renderer.cpp:171` |  |
| `GL_NV_fog_distance` | `&CV_gl_nv_fog_distance` | `GL_Renderer.cpp:167` |  |
| `GL_NV_fragment_program` | `&CV_gl_nv_fragment_program` | `GL_Renderer.cpp:182` |  |
| `GL_NV_multisample_filter_hint` | `&CV_gl_nv_multisample_filter_hint` | `GL_Renderer.cpp:183` |  |
| `GL_NV_point_sprite` | `&CV_gl_nv_point_sprite` | `GL_Renderer.cpp:169` |  |
| `GL_NV_register_combiners` | `&CV_gl_nv_register_combiners` | `GL_Renderer.cpp:172` |  |
| `GL_NV_register_combiners2` | `&CV_gl_nv_register_combiners2` | `GL_Renderer.cpp:173` |  |
| `GL_NV_texgen_emboss` | `&CV_gl_nv_texgen_emboss` | `GL_Renderer.cpp:175` |  |
| `GL_NV_texgen_reflection` | `&CV_gl_nv_texgen_reflection` | `GL_Renderer.cpp:174` |  |
| `GL_NV_texture_env_combine4` | `&CV_gl_nv_texture_env_combine4` | `GL_Renderer.cpp:168` |  |
| `GL_NV_texture_rectangle` | `&CV_gl_nv_texture_rectangle` | `GL_Renderer.cpp:178` |  |
| `GL_NV_texture_shader` | `&CV_gl_nv_texture_shader` | `GL_Renderer.cpp:179` |  |
| `GL_NV_texture_shader2` | `&CV_gl_nv_texture_shader2` | `GL_Renderer.cpp:180` |  |
| `GL_NV_texture_shader3` | `&CV_gl_nv_texture_shader3` | `GL_Renderer.cpp:181` |  |
| `GL_NV_vertex_array_range` | `&CV_gl_nv_vertex_array_range` | `GL_Renderer.cpp:170` |  |
| `GL_NV_vertex_program` | `&CV_gl_nv_vertex_program` | `GL_Renderer.cpp:176` |  |
| `GL_NV_vertex_program3` | `&CV_gl_nv_vertex_program3` | `GL_Renderer.cpp:177` |  |
| `GL_NormalMapScale` | `&CV_gl_normalmapscale` | `GL_Renderer.cpp:215` |  |
| `GL_OffsetFactor` | `&CV_gl_offsetfactor` | `GL_Renderer.cpp:200` |  |
| `GL_OffsetUnits` | `&CV_gl_offsetunits` | `GL_Renderer.cpp:201` |  |
| `GL_PSforce11` | `&CV_gl_psforce11` | `GL_Renderer.cpp:191` |  |
| `GL_RB_tris` | `&CV_gl_rb_tris` | `GL_Renderer.cpp:207` |  |
| `GL_RB_verts` | `&CV_gl_rb_verts` | `GL_Renderer.cpp:206` |  |
| `GL_SGIS_generate_mipmap` | `&CV_gl_sgis_generate_mipmap` | `GL_Renderer.cpp:186` |  |
| `GL_SGIS_texture_lod` | `&CV_gl_sgis_texture_lod` | `GL_Renderer.cpp:187` |  |
| `GL_SGIX_depth_texture` | `&CV_gl_sgix_depth_texture` | `GL_Renderer.cpp:184` |  |
| `GL_SGIX_shadow` | `&CV_gl_sgix_shadow` | `GL_Renderer.cpp:185` |  |
| `GL_SquareTextures` | `&CV_gl_squaretextures` | `GL_Renderer.cpp:210` |  |
| `GL_SwapOnStart` | `&CV_gl_swapOnStart` | `GL_Renderer.cpp:197` |  |
| `GL_TextureFilter` | `"GL_LINEAR_MIPMAP_LINEAR"` | `GL_Renderer.cpp:213` |  |
| `GL_VSforce11` | `&CV_gl_vsforce11` | `GL_Renderer.cpp:192` |  |
| `GL_alpha_bits` | `&CV_gl_alpha_bits` | `GL_Renderer.cpp:195` |  |
| `GL_pip_allow_var` | `&CV_gl_pip_allow_var` | `GL_Renderer.cpp:203` |  |
| `GL_pip_buff_size` | `&CV_gl_pip_buff_size` | `GL_Renderer.cpp:204` |  |
| `d3d8_AllowSoftware` | `&CV_d3d8_allowsoftware` | `DriverD3D8.cpp:94` |  |
| `d3d8_BumpType` | `&CV_d3d8_bumptype` | `DriverD3D8.cpp:86` |  |
| `d3d8_CompressedTextures` | `&CV_d3d8_compressedtextures` | `DriverD3D8.cpp:84` |  |
| `d3d8_DecalOffset` | `&CV_d3d8_decaloffset` | `DriverD3D8.cpp:98` |  |
| `d3d8_Device` | `"Auto"` | `DriverD3D8.cpp:93` |  |
| `d3d8_ForceSoftwareVP` | `&CV_d3d8_forcesoftwarevp` | `DriverD3D8.cpp:87` |  |
| `d3d8_Gamma` | `&CV_d3d8_gamma` | `DriverD3D8.cpp:95` |  |
| `d3d8_MipProcedures` | `&CV_d3d8_mipprocedures` | `DriverD3D8.cpp:89` |  |
| `d3d8_NodeviceId` | `&CV_d3d8_nodeviceid` | `DriverD3D8.cpp:82` |  |
| `d3d8_NormalMapScale` | `&CV_d3d8_normalmapscale` | `DriverD3D8.cpp:99` |  |
| `d3d8_PalettedTextures` | `&CV_d3d8_palettedtextures` | `DriverD3D8.cpp:83` |  |
| `d3d8_SquareTextures` | `&CV_d3d8_squaretextures` | `DriverD3D8.cpp:92` |  |
| `d3d8_TexMipFilter` | `&CV_d3d8_texmipfilter` | `DriverD3D8.cpp:90` |  |
| `d3d8_TextureBits` | `&CV_d3d8_texturebits` | `DriverD3D8.cpp:88` |  |
| `d3d8_TextureFilter` | `"TRILINEAR"` | `DriverD3D8.cpp:91` |  |
| `d3d8_Texture_Filter_Anisotropic` | `&CV_d3d8_texture_filter_anisotropic` | `DriverD3D8.cpp:81` |  |
| `d3d8_UseBumpmap` | `&CV_d3d8_usebumpmap` | `DriverD3D8.cpp:85` |  |
| `d3d8_rb_Tris` | `&CV_d3d8_rb_tris` | `DriverD3D8.cpp:97` |  |
| `d3d8_rb_Verts` | `&CV_d3d8_rb_verts` | `DriverD3D8.cpp:96` |  |
| `d3d9_AllowSoftware` | `&CV_d3d9_allowsoftware` | `DriverD3D9.cpp:119` |  |
| `d3d9_ClipPlanes` | `&CV_d3d9_clipplanes` | `DriverD3D9.cpp:104` |  |
| `d3d9_CompressedTextures` | `&CV_d3d9_compressedtextures` | `DriverD3D9.cpp:102` |  |
| `d3d9_DecalOffset` | `&CV_d3d9_decaloffset` | `DriverD3D9.cpp:123` |  |
| `d3d9_Device` | `"Auto"` | `DriverD3D9.cpp:116` |  |
| `d3d9_ForceSoftware` | `&CV_d3d9_forcesoftware` | `DriverD3D9.cpp:108` |  |
| `d3d9_MipProcedures` | `&CV_d3d9_mipprocedures` | `DriverD3D9.cpp:110` |  |
| `d3d9_NV30_PS20` | `&CV_d3d9_nv30_ps20` | `DriverD3D9.cpp:100` |  |
| `d3d9_NVPerfHUD` | `&CV_d3d9_nvperfhud` | `DriverD3D9.cpp:96` |  |
| `d3d9_NoDepthMaps` | `&CV_d3d9_nodepthmaps` | `DriverD3D9.cpp:124` |  |
| `d3d9_NodeviceId` | `&CV_d3d9_nodeviceid` | `DriverD3D9.cpp:95` |  |
| `d3d9_NormalMapScale` | `&CV_d3d9_normalmapscale` | `DriverD3D9.cpp:125` |  |
| `d3d9_Occlusion_Query` | `&CV_d3d9_occlusion_query` | `DriverD3D9.cpp:101` |  |
| `d3d9_PalettedTextures` | `&CV_d3d9_palettedtextures` | `DriverD3D9.cpp:97` |  |
| `d3d9_ResetDeviceAfterLoading` | `&CV_d3d9_resetdeviceafterloading` | `DriverD3D9.cpp:106` |  |
| `d3d9_SaveDepthmaps` | `&CV_d3d9_savedepthmaps` | `DriverD3D9.cpp:107` |  |
| `d3d9_SquareTextures` | `&CV_d3d9_squaretextures` | `DriverD3D9.cpp:115` |  |
| `d3d9_TexMipFilter` | `&CV_d3d9_texmipfilter` | `DriverD3D9.cpp:111` |  |
| `d3d9_TextureBits` | `&CV_d3d9_texturebits` | `DriverD3D9.cpp:109` |  |
| `d3d9_TextureFilter` | `"TRILINEAR"` | `DriverD3D9.cpp:112` |  |
| `d3d9_Texture_Filter_Anisotropic` | `&CV_d3d9_texture_filter_anisotropic` | `DriverD3D9.cpp:94` |  |
| `d3d9_TripleBuffering` | `&CV_d3d9_triplebuffering` | `DriverD3D9.cpp:105` |  |
| `d3d9_UseBumpmap` | `&CV_d3d9_usebumpmap` | `DriverD3D9.cpp:103` |  |
| `d3d9_VBPoolSize` | `&CV_d3d9_vbpoolsize` | `DriverD3D9.cpp:99` |  |
| `d3d9_VBPools` | `&CV_d3d9_vbpools` | `DriverD3D9.cpp:98` |  |
| `d3d9_pip_buff_size` | `&CV_d3d9_pip_buff_size` | `DriverD3D9.cpp:120` |  |
| `d3d9_rb_Tris` | `&CV_d3d9_rb_tris` | `DriverD3D9.cpp:122` |  |
| `d3d9_rb_Verts` | `&CV_d3d9_rb_verts` | `DriverD3D9.cpp:121` |  |
| `gl_UseExtensions` | `&CV_gl_useextensions` | `GL_Renderer.cpp:138` |  |
| `r_AccurateParticles` | `&CV_r_accurateparticles` | `Renderer.cpp:929` |  |
| `r_Beams` | `&CV_r_beams` | `Renderer.cpp:1009` |  |
| `r_Brightness` | `&CV_r_brightness` | `Renderer.cpp:1018` |  |
| `r_BumpSelfShadow` | `&CV_r_bumpselfshadow` | `Renderer.cpp:377` |  |
| `r_Character_Debug` | `&CV_r_character_debug` | `Renderer.cpp:1090` |  |
| `r_Character_LOD_Bias` | `&CV_r_character_lod_bias` | `Renderer.cpp:1088` |  |
| `r_Character_NoAnim` | `&CV_r_character_noanim` | `Renderer.cpp:1091` |  |
| `r_Character_NoDeform` | `&CV_r_character_nodeform` | `Renderer.cpp:1089` |  |
| `r_Character_NoPhys` | `&CV_r_character_nophys` | `Renderer.cpp:1095` |  |
| `r_Character_Shadow_Volume` | `&CV_r_character_shadow_volume` | `Renderer.cpp:1094` |  |
| `r_Contrast` | `&CV_r_contrast` | `Renderer.cpp:1022` |  |
| `r_CoronaColorScale` | `&CV_r_coronacolorscale` | `Renderer.cpp:1064` |  |
| `r_CoronaFade` | `&CV_r_coronafade` | `Renderer.cpp:1059` |  |
| `r_CoronaSizeScale` | `&CV_r_coronasizescale` | `Renderer.cpp:1063` |  |
| `r_Coronas` | `&CV_r_coronas` | `Renderer.cpp:1055` |  |
| `r_Cryvision` | `&CV_r_cryvision` | `Renderer.cpp:581` |  |
| `r_CryvisionType` | `&CV_r_cryvisiontype` | `Renderer.cpp:588` |  |
| `r_CullByClipPlanes` | `&CV_r_cullbyclipplanes` | `Renderer.cpp:1066` |  |
| `r_CullGeometryForLights` | `&CV_r_cullgeometryforlights` | `Renderer.cpp:403` |  |
| `r_DebugLights` | `&CV_r_debuglights` | `Renderer.cpp:397` |  |
| `r_DebugScreenEffects` | `&CV_r_debugscreenfx` | `Renderer.cpp:419` |  |
| `r_DecalTextures` | `&CV_r_decaltextures` | `Renderer.cpp:958` |  |
| `r_DetailDefault` | `"Textures/Detail/rock"` | `Renderer.cpp:943` |  |
| `r_DetailDistance` | `&CV_r_detaildistance` | `Renderer.cpp:977` |  |
| `r_DetailNumLayers` | `&CV_r_detailnumlayers` | `Renderer.cpp:968` |  |
| `r_DetailScale` | `&CV_r_detailscale` | `Renderer.cpp:972` |  |
| `r_DetailTextures` | `&CV_r_detailtextures` | `Renderer.cpp:954` |  |
| `r_DisableSfx` | `&CV_r_disable_sfx` | `Renderer.cpp:638` |  |
| `r_Dof` | `&CV_r_dof` | `Renderer.cpp:433` |  |
| `r_DofBlurAmount` | `&CV_r_dofbluramount` | `Renderer.cpp:461` |  |
| `r_DofFocalArea` | `&CV_r_doffocalarea` | `Renderer.cpp:452` |  |
| `r_DofFocalAreaCurr` | `&CV_r_doffocalareacurr` | `Renderer.cpp:458` |  |
| `r_DofFocalDist` | `&CV_r_doffocaldist` | `Renderer.cpp:440` |  |
| `r_DofFocalDist_entity` | `&CV_r_doffocaldist_entity` | `Renderer.cpp:449` |  |
| `r_DofFocalDist_tag` | `&CV_r_doffocaldist_tag` | `Renderer.cpp:446` |  |
| `r_DofFocalSource` | `&CV_r_doffocalsource` | `Renderer.cpp:468` |  |
| `r_EMBM` | `&CV_r_embm` | `Renderer.cpp:1044` |  |
| `r_EfMultiTex` | `&CV_r_efmultitex` | `Renderer.cpp:1076` |  |
| `r_EnhanceImage` | `&CV_r_enhanceimage` | `Renderer.cpp:595` |  |
| `r_EnhanceImageAmount` | `&CV_r_enhanceimageamount` | `Renderer.cpp:602` |  |
| `r_EnvCMResolution` | `&CV_r_envcmresolution` | `Renderer.cpp:875` |  |
| `r_EnvCMWrite` | `&CV_r_envcmwrite` | `Renderer.cpp:869` |  |
| `r_EnvCMupdateInterval` | `&CV_r_envcmupdateinterval` | `Renderer.cpp:905` |  |
| `r_EnvLCMupdateInterval` | `&CV_r_envlcmupdateinterval` | `Renderer.cpp:901` |  |
| `r_EnvLightCMDebug` | `&CV_r_envlightcmdebug` | `Renderer.cpp:865` |  |
| `r_EnvLightCMSize` | `&CV_r_envlightcmsize` | `Renderer.cpp:861` |  |
| `r_EnvLighting` | `&CV_r_envlighting` | `Renderer.cpp:856` |  |
| `r_EnvTexResolution` | `&CV_r_envtexresolution` | `Renderer.cpp:883` |  |
| `r_EnvTexUpdateInterval` | `&CV_r_envtexupdateinterval` | `Renderer.cpp:909` |  |
| `r_ExcludeShader` | `"0"` | `Renderer.cpp:836` |  |
| `r_FSAA` | `&CV_r_fsaa` | `Renderer.cpp:726` |  |
| `r_FSAA_quality` | `&CV_r_fsaa_quality` | `Renderer.cpp:728` |  |
| `r_FSAA_samples` | `&CV_r_fsaa_samples` | `Renderer.cpp:727` |  |
| `r_FadeAmount` | `&CV_r_fadeamount` | `Renderer.cpp:614` |  |
| `r_FlareSize` | `&CV_r_flaresize` | `Renderer.cpp:1013` |  |
| `r_Flares` | `&CV_r_flares` | `Renderer.cpp:1001` |  |
| `r_FlashBangSize` | `&CV_r_flashbangsize` | `Renderer.cpp:649` |  |
| `r_FlipScreen` | `&CV_r_flipscreen` | `Renderer.cpp:426` |  |
| `r_Flush` | `&CV_r_flush` | `Renderer.cpp:790` |  |
| `r_FullBrightness` | `&CV_r_fullbrightness` | `Renderer.cpp:829` |  |
| `r_Gamma` | `&CV_r_gamma` | `Renderer.cpp:1014` |  |
| `r_GeomInstancing` | `&CV_r_geominstancing` | `Renderer.cpp:368` |  |
| `r_GetScreenShot` | `&CV_r_GetScreenShot` | `Renderer.cpp:1084` |  |
| `r_Glare` | `&CV_r_glare` | `Renderer.cpp:494` |  |
| `r_GlareQuality` | `&CV_r_glarequality` | `Renderer.cpp:501` |  |
| `r_GlareTransition` | `&CV_r_glaretransition` | `Renderer.cpp:509` |  |
| `r_GlossDefault` | `"Defaults/gloss"` | `Renderer.cpp:938` |  |
| `r_GraphStyle` | `&CV_r_graphstyle` | `Renderer.cpp:773` |  |
| `r_HDRBrightOffset` | `&CV_r_hdrbrightoffset` | `Renderer.cpp:364` |  |
| `r_HDRBrightThreshold` | `&CV_r_hdrbrightthreshold` | `Renderer.cpp:360` |  |
| `r_HDRDebug` | `&CV_r_hdrdebug` | `Renderer.cpp:347` |  |
| `r_HDRFake` | `&CV_r_hdrfake` | `Renderer.cpp:352` |  |
| `r_HDRLevel` | `&CV_r_hdrlevel` | `Renderer.cpp:356` |  |
| `r_HDRRendering` | `&CV_r_hdrrendering` | `Renderer.cpp:343` |  |
| `r_HWLights` | `&CV_r_hwlights` | `Renderer.cpp:792` |  |
| `r_HeatHaze` | `&CV_r_heathaze` | `Renderer.cpp:574` |  |
| `r_HeatMapMips` | `&CV_r_heatmapmips` | `Renderer.cpp:646` |  |
| `r_HeatMapSave` | `&CV_r_heatmapsave` | `Renderer.cpp:645` |  |
| `r_HeatSize` | `&CV_r_heatsize` | `Renderer.cpp:643` |  |
| `r_HeatType` | `&CV_r_heattype` | `Renderer.cpp:647` |  |
| `r_IndexingWithTangents` | `&CV_r_indexingWithTangents` | `Renderer.cpp:768` |  |
| `r_LightSourcesAsHeatSources` | `&CV_r_lightsourcesasheatsources` | `Renderer.cpp:644` |  |
| `r_Log` | `&CV_r_log` | `Renderer.cpp:1098` |  |
| `r_LogLoadShaders` | `&CV_r_logloadshaders` | `Renderer.cpp:843` |  |
| `r_LogTexStreaming` | `&CV_r_logTexStreaming` | `Renderer.cpp:788` |  |
| `r_LogTextureUsage` | `&CV_r_LogTextureUsage` | `DriverD3D9.h:246` |  |
| `r_LogUsedShaders` | `&CV_r_logusedshaders` | `Renderer.cpp:783` |  |
| `r_LogUsedTextures` | `&CV_r_logusedtextures` | `Renderer.cpp:775` |  |
| `r_LogVBuffers` | `&CV_r_logVBuffers` | `Renderer.cpp:784` |  |
| `r_MaxTexLodBias` | `&CV_r_maxtexlod_bias` | `Renderer.cpp:567` |  |
| `r_MeasureOverdraw` | `&CV_r_measureoverdraw` | `Renderer.cpp:1114` |  |
| `r_MotionBlur` | `&CV_r_motionblur` | `Renderer.cpp:619` |  |
| `r_MotionBlurAmount` | `&CV_r_motionbluramount` | `Renderer.cpp:623` |  |
| `r_MotionBlurDisplace` | `&CV_r_motionblurdisplace` | `Renderer.cpp:627` |  |
| `r_NightMapSave` | `&CV_r_nightmapsave` | `Renderer.cpp:653` |  |
| `r_NightSize` | `&CV_r_nightsize` | `Renderer.cpp:652` |  |
| `r_NightType` | `&CV_r_nighttype` | `Renderer.cpp:654` |  |
| `r_NoBumpmap` | `&CV_r_nobumpmap` | `Renderer.cpp:372` |  |
| `r_NoDrawNear` | `&CV_r_nodrawnear` | `Renderer.cpp:996` |  |
| `r_NoDrawShaders` | `&CV_r_nodrawshaders` | `Renderer.cpp:992` |  |
| `r_NoHWGamma` | `&CV_r_nohwgamma` | `Renderer.cpp:1026` |  |
| `r_NoLightCalc` | `&CV_r_nolightcalc` | `Renderer.cpp:986` |  |
| `r_NoLoadTextures` | `&CV_r_noloadtextures` | `Renderer.cpp:797` |  |
| `r_NoPS20` | `&CV_r_nops20` | `Renderer.cpp:799` |  |
| `r_NoPS2X` | `&CV_r_nops2x` | `Renderer.cpp:801` |  |
| `r_NoPS30` | `&CV_r_nops30` | `Renderer.cpp:800` |  |
| `r_NoParticles` | `&CV_r_noparticles` | `Renderer.cpp:1077` |  |
| `r_NoPreprocess` | `&CV_r_nopreprocess` | `Renderer.cpp:798` |  |
| `r_NoSWGamma` | `&CV_r_noswgamma` | `Renderer.cpp:1030` |  |
| `r_NormalsLength` | `&CV_r_normalslength` | `Renderer.cpp:740` |  |
| `r_OceanHeightScale` | `&CV_r_oceanheightscale` | `Renderer.cpp:1068` |  |
| `r_OceanLodDist` | `&CV_r_oceanloddist` | `Renderer.cpp:1071` |  |
| `r_OceanMaxSplashes` | `&CV_r_oceanmaxsplashes` | `Renderer.cpp:1073` |  |
| `r_OceanRendType` | `&CV_r_oceanrendtype` | `Renderer.cpp:1070` |  |
| `r_OceanSectorSize` | `&CV_r_oceansectorsize` | `Renderer.cpp:1069` |  |
| `r_OceanSplashScale` | `&CV_r_oceansplashscale` | `Renderer.cpp:1074` |  |
| `r_OceanTexUpdate` | `&CV_r_oceantexupdate` | `Renderer.cpp:1072` |  |
| `r_OffsetBump` | `&CV_r_offsetbump` | `Renderer.cpp:804` |  |
| `r_OffsetBumpForce` | `&CV_r_offsetbumpforce` | `Renderer.cpp:805` |  |
| `r_OpacityDefault` | `"Textures/white"` | `Renderer.cpp:948` |  |
| `r_PolygonMode` | `&CV_r_PolygonMode` | `Renderer.cpp:1083` |  |
| `r_Portals` | `&CV_r_portals` | `Renderer.cpp:658` |  |
| `r_PortalsRecursive` | `&CV_r_portalsrecursive` | `Renderer.cpp:662` |  |
| `r_PrecacheMesh` | `&CV_r_precachemesh` | `Renderer.cpp:808` |  |
| `r_PrintMemoryLeaks` | `&CV_r_printmemoryleaks` | `Renderer.cpp:1115` |  |
| `r_ProcFlares` | `&CV_r_procflares` | `Renderer.cpp:1005` |  |
| `r_ProfileShaders` | `&CV_r_profileshaders` | `Renderer.cpp:847` |  |
| `r_Quality_BumpMapping` | `&CV_r_Quality_BumpMapping` | `Renderer.cpp:1123` |  |
| `r_Quality_Reflection` | `&CV_r_Quality_Reflection` | `Renderer.cpp:1124` |  |
| `r_RB_Merge` | `&CV_r_rb_merge` | `Renderer.cpp:730` |  |
| `r_RainMapSize` | `&CV_r_rainmapsize` | `Renderer.cpp:656` |  |
| `r_ReloadShaders` | `&CV_r_reloadshaders` | `Renderer.cpp:963` |  |
| `r_RenderMode` | `&CV_r_rendermode` | `Renderer.cpp:483` |  |
| `r_ReplaceCubemap` | `&CV_r_ReplaceCubeMap` | `Renderer.cpp:1117` |  |
| `r_ResetScreenFx` | `&CV_r_resetscreenfx` | `Renderer.cpp:476` |  |
| `r_SM2XPATH` | `&CV_r_sm2xpath` | `Renderer.cpp:803` |  |
| `r_SM30PATH` | `&CV_r_sm30path` | `Renderer.cpp:802` |  |
| `r_SSE` | `&CV_r_sse` | `Renderer.cpp:1049` |  |
| `r_Scissor` | `&CV_r_scissor` | `Renderer.cpp:1054` |  |
| `r_ScopeLens_fx` | `&CV_r_scopelens_fx` | `Renderer.cpp:632` |  |
| `r_ScreenRefract` | `&CV_r_screenrefract` | `Renderer.cpp:650` |  |
| `r_SelfRefract` | `&CV_r_selfrefract` | `Renderer.cpp:925` |  |
| `r_SelfShadow` | `&CV_r_selfshadow` | `Renderer.cpp:382` |  |
| `r_ShaderDefault` | `"0"` | `Renderer.cpp:934` |  |
| `r_ShaderDetailObjectsBending` | `&CV_r_shaderdetailobjectsbending` | `Renderer.cpp:667` |  |
| `r_ShaderTerrainDOT3` | `&CV_r_shaderterraindot3` | `Renderer.cpp:668` |  |
| `r_ShaderTerrainSpecular` | `&CV_r_shaderterrainspecular` | `Renderer.cpp:669` |  |
| `r_ShadersPrecache` | `&CV_r_shadersprecache` | `Renderer.cpp:807` |  |
| `r_ShadersSave` | `&CV_r_shaderssave` | `Renderer.cpp:806` |  |
| `r_ShadowBlur` | `&CV_r_shadowblur` | `Renderer.cpp:393` |  |
| `r_ShadowType` | `&CV_r_shadowtype` | `Renderer.cpp:386` |  |
| `r_Shininess` | `&CV_r_shininess` | `Renderer.cpp:814` |  |
| `r_ShowLight` | `"0"` | `Renderer.cpp:409` |  |
| `r_ShowLines` | `&CV_r_showlines` | `Renderer.cpp:736` |  |
| `r_ShowNormals` | `&CV_r_shownormals` | `Renderer.cpp:732` |  |
| `r_ShowOnlyShader` | `"0"` | `Renderer.cpp:840` |  |
| `r_ShowTangents` | `&CV_r_showtangents` | `Renderer.cpp:744` |  |
| `r_ShowTexTimeGraph` | `&CV_r_showtextimegraph` | `Renderer.cpp:754` |  |
| `r_ShowTimeGraph` | `&CV_r_showtimegraph` | `Renderer.cpp:748` |  |
| `r_ShowVideoMemoryStats` | `&CV_r_ShowVideoMemoryStats` | `Renderer.cpp:1126` |  |
| `r_SmoothTangents` | `&CV_r_smoothtangents` | `Renderer.cpp:764` |  |
| `r_SpecAntialias` | `&CV_r_specantialias` | `Renderer.cpp:810` |  |
| `r_Stats` | `&CV_r_stats` | `Renderer.cpp:1108` |  |
| `r_StripMesh` | `&CV_r_stripmesh` | `Renderer.cpp:824` |  |
| `r_SubSurfaceType` | `&CV_r_subsurface_type` | `Renderer.cpp:609` |  |
| `r_SunStyleCoronas` | `&CV_r_SunStyleCoronas` | `Renderer.cpp:834` |  |
| `r_SupportCompressedTextures` | `&CV_r_supportcompressedtextures` | `Renderer.cpp:672` |  |
| `r_SupportPalettedTextures` | `&CV_r_supportpalettedtextures` | `Renderer.cpp:671` |  |
| `r_SyncVBuf` | `&CV_r_syncvbuf` | `Renderer.cpp:789` |  |
| `r_TexBindMode` | `&CV_r_texbindmode` | `Renderer.cpp:991` |  |
| `r_TexBumpQuality` | `&CV_r_texbumpquality` | `Renderer.cpp:682` |  |
| `r_TexBumpResolution` | `&CV_r_texbumpresolution` | `Renderer.cpp:685` |  |
| `r_TexForceSquare` | `&CV_r_texforcesquare` | `Renderer.cpp:706` |  |
| `r_TexGrayOverage` | `&CV_r_texgrayoverage` | `Renderer.cpp:710` |  |
| `r_TexHWDXTCompression` | `&CV_r_texhwdxtcompression` | `Renderer.cpp:713` |  |
| `r_TexHWMipsGeneration` | `&CV_r_texhwmipsgeneration` | `Renderer.cpp:712` |  |
| `r_TexLMResolution` | `&CV_r_texlmresolution` | `Renderer.cpp:697` |  |
| `r_TexMaxSize` | `&CV_r_texmaxsize` | `Renderer.cpp:680` |  |
| `r_TexMinSize` | `&CV_r_texminsize` | `Renderer.cpp:681` |  |
| `r_TexNormalMapCompressed` | `&CV_r_texnormalmapcompressed` | `Renderer.cpp:674` |  |
| `r_TexNormalMapType` | `&CV_r_texnormalmaptype` | `Renderer.cpp:709` |  |
| `r_TexProcedures` | `&CV_r_texprocedures` | `Renderer.cpp:852` |  |
| `r_TexQuality` | `&CV_r_texquality` | `Renderer.cpp:688` |  |
| `r_TexQuantizeDither` | `&CV_r_texquantizedither` | `Renderer.cpp:708` |  |
| `r_TexResolution` | `&CV_r_texresolution` | `Renderer.cpp:691` |  |
| `r_TexSimpleMips` | `&CV_r_texsimplemips` | `Renderer.cpp:711` |  |
| `r_TexSkyQuality` | `&CV_r_texskyquality` | `Renderer.cpp:705` |  |
| `r_TexSkyResolution` | `&CV_r_texskyresolution` | `Renderer.cpp:702` |  |
| `r_Texture_Anisotropic_Level` | `&CV_r_texture_anisotropic_level` | `Renderer.cpp:707` |  |
| `r_TexturesBaseMip` | `&CV_r_texturesbasemip` | `Renderer.cpp:724` |  |
| `r_TexturesPixelSize` | `&CV_r_texturespixelsize` | `Renderer.cpp:723` |  |
| `r_TexturesStreamPoolSize` | `&CV_r_texturesstreampoolsize` | `Renderer.cpp:715` |  |
| `r_TexturesStreaming` | `&CV_r_texturesstreaming` | `Renderer.cpp:718` |  |
| `r_TexturesStreamingOnlyVideo` | `&CV_r_texturesstreamingonlyvideo` | `Renderer.cpp:717` |  |
| `r_TexturesStreamingSync` | `&CV_r_texturesstreamingsync` | `Renderer.cpp:716` |  |
| `r_UnifyTangentNormals` | `&CV_r_unifytangentnormals` | `Renderer.cpp:760` |  |
| `r_UseHWShaders` | `&CV_r_usehwshaders` | `Renderer.cpp:982` |  |
| `r_VPFog` | `&CV_r_vpfog` | `Renderer.cpp:1086` |  |
| `r_VSync` | `&CV_r_vsync` | `Renderer.cpp:1111` |  |
| `r_VegetationSpritesAlphaBlend` | `&CV_r_VegetationSpritesAlphaBlend` | `Renderer.cpp:1118` |  |
| `r_VegetationSpritesNoBend` | `&CV_r_VegetationSpritesNoBend` | `Renderer.cpp:1119` |  |
| `r_Vegetation_IgnoreVertColors` | `&CV_r_Vegetation_IgnoreVertColors` | `Renderer.cpp:1120` |  |
| `r_Vegetation_PerpixelLight` | `&CV_r_Vegetation_PerpixelLight` | `Renderer.cpp:1121` |  |
| `r_VolumetricFog` | `&CV_r_VolumetricFog` | `Renderer.cpp:1085` |  |
| `r_WaterBeachRefractions` | `&CV_r_waterbeachrefractions` | `Renderer.cpp:921` |  |
| `r_WaterReflections` | `&CV_r_waterreflections` | `Renderer.cpp:913` |  |
| `r_WaterRefractions` | `&CV_r_waterrefractions` | `Renderer.cpp:917` |  |
| `r_WaterUpdateDeltaAngle` | `&CV_r_waterupdateDeltaAngle` | `Renderer.cpp:893` |  |
| `r_WaterUpdateDistance` | `&CV_r_waterupdateDistance` | `Renderer.cpp:892` |  |
| `r_WaterUpdateFactor` | `&CV_r_waterupdateFactor` | `Renderer.cpp:897` |  |
| `r_WaveScale` | `&CV_r_wavescale` | `Renderer.cpp:818` |  |
| `r_checkSunVis` | `&CV_r_checkSunVis` | `Renderer.cpp:1035` |  |
| `r_draw_phys_only` | `&CV_r_draw_phys_only` | `Renderer.cpp:1093` |  |
| `r_pp_Brightness` | `&CV_r_pp_brightness` | `Renderer.cpp:522` |  |
| `r_pp_CMYK_C` | `&CV_r_pp_cmyk_c` | `Renderer.cpp:547` |  |
| `r_pp_CMYK_K` | `&CV_r_pp_cmyk_k` | `Renderer.cpp:562` |  |
| `r_pp_CMYK_M` | `&CV_r_pp_cmyk_m` | `Renderer.cpp:552` |  |
| `r_pp_CMYK_Y` | `&CV_r_pp_cmyk_y` | `Renderer.cpp:557` |  |
| `r_pp_Contrast` | `&CV_r_pp_contrast` | `Renderer.cpp:517` |  |
| `r_pp_Gamma` | `&CV_r_pp_gamma` | `Renderer.cpp:527` |  |
| `r_pp_GlareIntensity` | `&CV_r_pp_glareintensity` | `Renderer.cpp:542` |  |
| `r_pp_Saturation` | `&CV_r_pp_saturation` | `Renderer.cpp:532` |  |
| `r_pp_SharpenAmount` | `&CV_r_pp_sharpenamount` | `Renderer.cpp:537` |  |
| `r_shadow_maps_debug` | `&CV_r_shadow_maps_debug` | `Renderer.cpp:1092` |  |
