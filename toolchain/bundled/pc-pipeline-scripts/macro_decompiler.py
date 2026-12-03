#!/usr/bin/env python3
"""
Ghidra Macro Decompiler & Semantic Enricher (`macro_decompiler.py`)
===================================================================
Transforms a flat, nameless Headless Ghidra dump (`decompiled/FUN_*.c`,
`functions_index.json`, `strings_xrefs.json`, `iat_callers.json`) into a
high-level, cross-referenced Engine Architecture & Macro Decompilation suite:

1. Automated C++ Class & Singleton Recovery (`ECX` / `__thiscall` Flow Analysis):
   - Scans x86/x64 disassembly in `decompiled/*.c` to track `mov ecx, 0xSingleton`
     and `mov reg, ecx` (`this` pointer propagation) across function calls.
   - Automatically clusters functions into C++ classes/singletons and unifies
     `*(type *)(in_ECX + 0xOffset)` accesses with static `DAT_<Base+Offset>` globals.

2. Automated Struct & Class Header Reconstruction (`macro/reconstructed_structs.h`):
   - Aggregates all field offsets (`+0x000` .. `+0xNNNN`) per class/singleton,
     inferring field types (`byte`, `short`, `int`, `float`, `double`, pointer)
     and listing exact `[WRITERS]` and `[READERS]` functions for every offset.

3. Global Data XREFs & String/Config Anchor Propagation (`macro/global_data_xrefs.md`):
   - Tracks every `DAT_xxxxxxxx` read/write across all functions and links globals
     to nearby config keys, console commands, and format strings.

4. Knowledge Harvester (`--notes` & `--cpp` & `macro/symbols.json`):
   - Harvests documented function VAs, singleton bases, globals, and struct field
     offsets from technical notes (`.md`) and C++ hook files (`.cpp`), merging them
     with auto-discovered symbols in `macro/symbols.json`.

5. In-Place `.c` File Enrichment & 1-Hop Callee Summarization:
   - Injects a `[MACRO DECOMPILATION SUMMARY]` header into every `decompiled/FUN_*.c`
     with a 1-Hop Callee Cheat Sheet (showing what every called `FUN_` does, its class,
     its strings, and its OS/DirectX APIs) plus struct fields touched.
   - Rewrites `FUN_xxxxxxxx` and `DAT_xxxxxxxx` in the C body to include their resolved
     semantic names while keeping the hex address suffix (e.g. `EGame__Update_004598d7`,
     `g_fDeltaTime_04cd54ac`) and annotates `in_ECX + 0xOffset` struct fields inline.
   - 100% idempotent: stores/restores clean C bodies so re-running updates all files cleanly.

Usage:
  python scripts/macro_decompiler.py <ghidra_dump_dir> [--notes <TECH_NOTES.md>] [--cpp <mod.cpp>]
"""

from __future__ import annotations

import argparse
import collections
import json
import math
import os
import re
import struct
import sys
import time
from pathlib import Path
from typing import Any

# ---------------------------------------------------------------------------
# Built-in Seed Knowledge for Known Engines (Argon 5 / Chernobyl Commando, etc.)
# Merged with auto-harvested Markdown notes, C++ files, and heuristics.
# ---------------------------------------------------------------------------
ARGON5_SEED_SINGLETONS: dict[int, dict[str, Any]] = {
    0x04CD5460: {"name": "EScene", "size": 0x7500, "subsystem": "Scene_Renderer", "desc": "Master Argon 5 Engine & Scene Graph Singleton"},
    0x062B5EA8: {"name": "EGame", "size": 0x1000, "subsystem": "Core_Engine", "desc": "Main Gameplay & State Machine Singleton"},
    0x005D89F0: {"name": "CWeaponMgr", "size": 0x5D0, "subsystem": "Weapons_Items", "desc": "First-Person Weapon & Viewmodel Manager"},
    0x0625D148: {"name": "CItemMgr", "size": 0x50, "subsystem": "Weapons_Items", "desc": "World/Held Item Pool Manager (512 CItem slots at +0x4C)"},
    0x07595CB8: {"name": "CPlayerBase", "size": 0x310, "subsystem": "Player_Camera", "desc": "Player Outer Controller & Camera/Stance State (base of CPlayer)"},
    0x07595FC8: {"name": "CPlayer", "size": 0x720, "subsystem": "Player_Camera", "desc": "First-Person Player Controller, Health, Stance & Movement"},
    0x075966F0: {"name": "CBotMgr", "size": 0x1000, "subsystem": "AI_NPCs", "desc": "AI / NPC Character Manager (CPostac pool)"},
    0x07517340: {"name": "CPhysics", "size": 0x59000, "subsystem": "Physics_Collision", "desc": "Bullet Physics Engine Wrapper (btDiscreteDynamicsWorld at +0x58514)"},
    0x075172FC: {"name": "CLightMgr", "size": 0x44, "subsystem": "Scene_Renderer", "desc": "Dynamic Light & Distance Culling Manager"},
    0x0799CA00: {"name": "CSaveMgr", "size": 0x100, "subsystem": "Save_Streaming", "desc": "Savegame & Checkpoint Serialization Manager"},
    0x075106A0: {"name": "CHud", "size": 0x6760, "subsystem": "UI_HUD_Menus", "desc": "In-Game HUD, Crosshair, Hitmarkers & Vignette Renderer"},
    0x07516E0C: {"name": "ERect", "size": 0x100, "subsystem": "UI_HUD_Menus", "desc": "2D Quad & UI Rectangle Renderer (g_pWhiteRect)"},
    0x062B6D50: {"name": "CMenu", "size": 0x2000, "subsystem": "UI_HUD_Menus", "desc": "Menu UI Manager (items array at 0x062B6EA8)"},
    0x0636C8B0: {"name": "CObjectMgr", "size": 0x1186000, "subsystem": "Save_Streaming", "desc": "Baked .w.om Foliage/Prop Streaming & Impostor Manager"},
    0x06187478: {"name": "CHeliMgr", "size": 0x1000, "subsystem": "AI_NPCs", "desc": "Helicopter & Rotor SkinMesh Attachment Manager"},
    0x06168790: {"name": "CHeliScriptMgr", "size": 0x1000, "subsystem": "AI_NPCs", "desc": "Helicopter Pathing, Combat & Script State Manager"},
    0x005D8FB8: {"name": "CCamera", "size": 0x600, "subsystem": "Player_Camera", "desc": "3D Camera Matrices, FOV & Frustum State"},
    0x0069C8F8: {"name": "InputKeyboard", "size": 0x200, "subsystem": "Audio_Input_IO", "desc": "DirectInput8 Keyboard Device & Action Mapper"},
    0x0636B2E0: {"name": "InputMouse", "size": 0x110, "subsystem": "Audio_Input_IO", "desc": "DirectInput8 Mouse Device & Look Delta Manager"},
    0x0636B3F0: {"name": "CMusicMgr", "size": 0x1E0, "subsystem": "Audio_Input_IO", "desc": "Ogg Vorbis Music Stream & Dynamic Combat Track Manager"},
    0x0636B140: {"name": "CGrassMgr", "size": 0x1A0, "subsystem": "Scene_Renderer", "desc": "Procedural Animated Grass Manager"},
    0x0636B5D0: {"name": "CWaterAndEnvMgr", "size": 0x1000, "subsystem": "Scene_Renderer", "desc": "Water Reflections, Environment & Sky Plane Manager"},
    0x006A1330: {"name": "EConsole", "size": 0x7C00, "subsystem": "Core_Engine", "desc": "Console Logger (!console.txt) & Loading Screen Progress"},
    0x006A9120: {"name": "CCreditsMgr", "size": 0x500, "subsystem": "UI_HUD_Menus", "desc": "End-Game Credits Scroller"},
    0x006AF530: {"name": "CDecalAndAttachmentMgr", "size": 0x2000, "subsystem": "Scene_Renderer", "desc": "Blood Decals, Object Deletion & Socket Attachment Manager"},
    0x006B26D4: {"name": "ERenderer", "size": 0x1000, "subsystem": "Scene_Renderer", "desc": "Direct3D9 Frame & Pass Renderer"},
    0x04CD0D68: {"name": "CMeshEffectMgr", "size": 0x3000, "subsystem": "Scene_Renderer", "desc": "Mesh Material & Render State Manager"},
    0x04CD3E48: {"name": "CDialogueMgr", "size": 0x200, "subsystem": "UI_HUD_Menus", "desc": "Voice Dialogue WAV Playback & Subtitle Manager"},
    0x04CD4040: {"name": "CScreenFadeMgr", "size": 0x1000, "subsystem": "UI_HUD_Menus", "desc": "Full-Screen Fade & Transition Overlay Manager"},
    0x04CD5438: {"name": "EShaderMgr", "size": 0x28, "subsystem": "Scene_Renderer", "desc": "D3DXEffect / HLSL Shader Pool Manager"},
    0x056D58D0: {"name": "CMetroTrainMgr", "size": 0x2000, "subsystem": "Core_Engine", "desc": "Scripted Level Setpieces & Metro Train Controller"},
    0x056DCD50: {"name": "CRenderSettingsMgr", "size": 0x2000, "subsystem": "Scene_Renderer", "desc": "Render Pass Flags, Shadows & Post-Process Toggles"},
    0x056DF5E8: {"name": "EProjectiles", "size": 0x5000, "subsystem": "Weapons_Items", "desc": "Active Bullet & Projectile Tracer Pool"},
    0x056FF874: {"name": "ED3DDeviceMgr", "size": 0x0C, "subsystem": "Scene_Renderer", "desc": "D3D9 Device State & Lost-Device Recovery"},
    0x056FF880: {"name": "EFont", "size": 0x500, "subsystem": "UI_HUD_Menus", "desc": "Dynamic 2D Font & Text Renderer"},
    0x05715128: {"name": "EFXMgr", "size": 0x2000, "subsystem": "Scene_Renderer", "desc": "Particle & Muzzle Flash FX Spawner"},
    0x06163670: {"name": "CTriggerMgr", "size": 0x4000, "subsystem": "Core_Engine", "desc": "Script Event Flags & Mission Trigger Manager"},
    0x0618E0E0: {"name": "EIntersectSegment", "size": 0x2000, "subsystem": "Physics_Collision", "desc": "2D Spatial Grid & Bullet Raycaster"},
    0x005D8570: {"name": "CBezierCam", "size": 0xE0, "subsystem": "Player_Camera", "desc": "Cutscene Bezier Spline Camera Controller"},
    0x005D8658: {"name": "CBezierMgr", "size": 0x390, "subsystem": "Core_Engine", "desc": "Bezier Spline Path & On-Rails Vehicle (drezin) Manager"},
    0x005D8660: {"name": "CBezierPath", "size": 0x380, "subsystem": "Core_Engine", "desc": "Active Bezier Spline Follower Instance"},
    0x005D9600: {"name": "CAABBMgr", "size": 0xD0, "subsystem": "Physics_Collision", "desc": "Mesh Subset AABB & pBoxes Builder"},
    0x005D96D0: {"name": "CCollisionMgr", "size": 0x2000, "subsystem": "Physics_Collision", "desc": "Local Mesh 100-Triangle Chunk AABB Raycast Table"},
    0x0629E198: {"name": "CLaserAndBeamMgr", "size": 0x1000, "subsystem": "Weapons_Items", "desc": "Laser Sight & Beam Sprite Manager (spr_laser_bialy.tga)"},
    0x062B15B8: {"name": "CSpriteOverlayMgr", "size": 0x300, "subsystem": "UI_HUD_Menus", "desc": "2D Screen Overlay & Vignette Sprite Manager"},
    0x062B18D0: {"name": "ESplashScreen", "size": 0x500, "subsystem": "UI_HUD_Menus", "desc": "Startup Intro Splash Screen Sequence"},
    0x062B9510: {"name": "EMeshMgr", "size": 0x1000, "subsystem": "Scene_Renderer", "desc": "Static .X / .xvx.x 3D Mesh, Wind Deform & PVS Manager"},
    0x062BA518: {"name": "CSocketMgr", "size": 0x500, "subsystem": "Scene_Renderer", "desc": "3D Mesh Named Socket Transform Lookup Manager"},
    0x074F28B0: {"name": "CWeatherMgr", "size": 0x1000, "subsystem": "Scene_Renderer", "desc": "Weather & Precipitation Particle Manager (OpadyVB)"},
    0x079660D8: {"name": "CPostProcessHDR", "size": 0x750, "subsystem": "Scene_Renderer", "desc": "Post-Processing, Bloom & HDR Luminance Adaptation Manager"},
    0x07966830: {"name": "EProfiler", "size": 0x1000, "subsystem": "Core_Engine", "desc": "Frame Section Performance Profiler"},
    0x0798B950: {"name": "CQuestSystem", "size": 0x4000, "subsystem": "Core_Engine", "desc": "Mission Objectives & scripts\\quests\\ Manager"},
    0x0798FFD8: {"name": "ETextureMgr", "size": 0x5900, "subsystem": "Scene_Renderer", "desc": "Master D3D9 Texture, Material & Normal-Map Manager"},
    0x07995948: {"name": "CTextureCache", "size": 0x420, "subsystem": "Scene_Renderer", "desc": "Texture Lookup & Handle Cache"},
    0x07995D68: {"name": "CScriptVarsMgr", "size": 0x1000, "subsystem": "Core_Engine", "desc": "Runtime Script Variable & Timer Evaluator"},
    0x0799CB58: {"name": "ESkinMeshMgr", "size": 0x2EF0, "subsystem": "Scene_Renderer", "desc": "Skinned Mesh (.X) Template & Bone Hierarchy Cache"},
    0x0799FA50: {"name": "EShadowMapMgr", "size": 0x330, "subsystem": "Scene_Renderer", "desc": "Shadow Map Light-Space Matrix & Depth Target Manager"},
    0x0799FD80: {"name": "CSkelAnimMgr", "size": 0x2000, "subsystem": "Scene_Renderer", "desc": "Skeletal Animation & Socket Transform Evaluator"},
    0x079C5738: {"name": "CSoundMgr", "size": 0x1000, "subsystem": "Audio_Input_IO", "desc": "3D Sound & Audio Buffer Manager"},
    0x079C67D0: {"name": "CLangMgr", "size": 0x500, "subsystem": "UI_HUD_Menus", "desc": "Localized String Table Manager"},
    0x079FFBE0: {"name": "CFontMgr", "size": 0x500, "subsystem": "UI_HUD_Menus", "desc": "TrueType Font & misc\\fonts\\faces.txt Manager"},
    0x005A79C0: {"name": "CGlobalStateMgr", "size": 0x300, "subsystem": "Core_Engine", "desc": "Global Engine State & Config Flags"},
    0x005A9300: {"name": "CAINavDataMgr", "size": 0x100, "subsystem": "AI_NPCs", "desc": "AI Navigation Data (.ai) Loader & Saver"},
    0x005D0308: {"name": "CGrassQuadBatcher", "size": 0x3100, "subsystem": "Scene_Renderer", "desc": "Procedural Grass Quad Vertex Batcher"},
    0x006C4D40: {"name": "CLightDefMgr", "size": 0x200, "subsystem": "Scene_Renderer", "desc": "Light Definition (.def) & Portal Light Manager"},
    0x056D4DB0: {"name": "CSharedMeshCache", "size": 0x500, "subsystem": "Scene_Renderer", "desc": "Shared Mesh & Prefab Instance Cache"},
    0x0618D3D8: {"name": "CCreditsCamMgr", "size": 0x4E0, "subsystem": "UI_HUD_Menus", "desc": "End-Game Credits Camera & Scroll State"},
    0x0618D8B8: {"name": "CFrameTimerMgr", "size": 0x100, "subsystem": "Core_Engine", "desc": "Per-Frame Delta Timer & FPS Limiter"},
    0x07517138: {"name": "Waynet", "size": 0x1C0, "subsystem": "AI_NPCs", "desc": "AI Waypoint & Navigation Graph Manager"},
    0x079660D0: {"name": "CBotAnimSeqMgr", "size": 0x08, "subsystem": "AI_NPCs", "desc": "AI Character Animation Sequence Table Manager"},
    0x0799CB54: {"name": "CSkinMeshMgr", "size": 0x04, "subsystem": "Scene_Renderer", "desc": "Skinned Mesh (.X) Hierarchy, Bone & Raycast Manager"},
    0x079C67A4: {"name": "CDebugLineRenderer", "size": 0x20, "subsystem": "Scene_Renderer", "desc": "3D Debug View Line & Arrow VB Renderer"},
    0x08906880: {"name": "CShaderParamCache", "size": 0x500, "subsystem": "Scene_Renderer", "desc": "HLSL Shader Parameter & Matrix Cache"},
}

ARGON5_SEED_GLOBALS: dict[int, str] = {
    0x04CD5408: "g_QPFTimer_BaseTime",
    0x04CD5410: "g_QPFTimer_LastElapsedTime",
    0x04CD5418: "g_QPFTimer_StopTime",
    0x04CD5420: "g_QPFTimer_TicksPerSec",
    0x04CD5450: "g_EScene_StaticPoolCount",
    0x04CD5480: "g_Engine_bKeyboardAcquired",
    0x04CD5490: "g_Engine_bActive",
    0x04CD5494: "g_Engine_fLastTime",
    0x04CD5498: "g_Engine_fTotalTime",
    0x04CD54A8: "g_Engine_hWnd",
    0x04CD54AC: "g_fDeltaTime",
    0x04CD54B0: "g_dwFrameCount",
    0x04CD54B5: "g_bQuitGame",
    0x04CD54B6: "g_bConsoleOpen",
    0x04CD5540: "g_EScene_StaticObjPool",
    0x054ED33C: "g_EScene_DynamicPoolCount",
    0x054ED340: "g_EScene_DynamicObjPool",
    0x056D4B40: "g_szCurrentWorldPath",
    0x056D4D40: "g_bWorldRenderReady",
    0x056D4D41: "g_bCutsceneActive1",
    0x056DCDB0: "g_bShadowsEnabled",
    0x056DCCBC: "g_bLevelStartFired",
    0x056FF87C: "g_bEngineInitialized",
    0x061684B5: "g_bRaycastTestActors",
    0x061684BA: "g_bGameSimulationActive",
    0x061684BB: "g_bReacquireInput",
    0x061685C1: "g_bDisableDistCulling",
    0x061685EA: "g_bWindAnimEnabled",
    0x0616861C: "g_bDistFadeEnabled",
    0x06168630: "g_fDistFadeStart",
    0x06168638: "g_fDistFadeEnd",
    0x0616866C: "g_nScreenHeight",
    0x06168670: "g_nScreenWidth",
    0x062B18D0: "g_bSplashActive",
    0x062B6D38: "g_nStartupFrame",
    0x062B7952: "g_bMenuOpen",
    0x0636C8A8: "g_bAllocFromDynamicPool",
    0x006A8F08: "g_pLoadingBar",
    0x006A8F18: "g_bLoadingActive",
    0x006B26B0: "g_pD3D9",
    0x006B26B4: "g_pD3DDevice9",
    0x006B26B8: "g_uBackbufferWidth",
    0x006B26BC: "g_uBackbufferHeight",
    0x005D939C: "g_matWorldProj",
    0x005D94E0: "g_vCameraEyePos",
    0x005A91F8: "g_fHitmarkerTimer",
    0x07516DF0: "g_bCutsceneModeA",
    0x07516DF1: "g_bCutsceneModeB",
    0x0756F854: "g_pBulletDynamicsWorld",
    0x0756F888: "g_pPlayerCharController",
    0x07596068: "g_Player_fLevelTime",
    0x075961DF: "g_Player_bHasMoveInput",
    0x075961E4: "g_Player_fTimeOnGround",
    0x07596448: "g_Player_bIsAlive",
    0x0759644C: "g_Player_bIsDead",
    0x07596468: "g_Player_fHealth",
    0x075964A0: "g_Player_fSprintTimer",
    0x075964AA: "g_Player_bIsSprinting",
    0x075964B0: "g_Player_fCameraEyeOffset",
    0x075964E5: "g_Player_bIsCrouching",
    0x075964EC: "g_Player_fHitboxHalfHeight",
    0x07596740: "g_Player_pHeroObj",
    0x0799CA70: "g_SaveMgr_bIsLoadingSave",
    0x0799CA78: "g_nGlobalTickCounter",
    0x08904B10: "g_mShaderProj",
}

ARGON5_SEED_FUNCTIONS: dict[int, str] = {
    0x00402CB0: "LauncherDlgProc",
    0x00402DC0: "ShowLauncherDialog",
    0x004031F0: "VideoSettingsDlgProc",
    0x004034B0: "ShowVideoSettingsDialog",
    0x00403606: "CBezierCam::Update",
    0x00408901: "CBezierPath::Update",
    0x004092C0: "CWeaponMgr::UpdateViewModel",
    0x0040A755: "CWeaponMgr::Holster",
    0x0040A7C9: "CWeaponMgr::PlayAnim",
    0x0040A890: "CWeaponMgr::PrevWeapon",
    0x0040AA2B: "CWeaponMgr::EquipWeaponImmediate",
    0x0040AAAA: "CWeaponMgr::UpdateWeaponSwitch",
    0x0040AFAF: "CWeaponMgr::UpdateTurnSway",
    0x0040B7B7: "CWeaponMgr::PlayTrackedSound",
    0x0040C1E2: "CWeaponMgr::UpdateScope",
    0x0040D286: "CWeaponMgr::UpdateSprintState",
    0x0040D335: "CWeaponMgr::UpdatePostVisibility",
    0x0040D3B7: "CWeaponMgr::Load",
    0x0040DF5C: "CWeaponMgr::SelectWeapon",
    0x0040E09A: "CWeaponMgr::FireHitscan",
    0x0040EB92: "CWeaponMgr::FireProjectile",
    0x0040F465: "CWeaponMgr::NextWeapon",
    0x0040F99D: "CWeaponMgr::UpdateAnimEnd",
    0x0040FD6A: "CWeaponMgr::Update",
    0x00410085: "CWeaponMgr::Fire",
    0x00410BE0: "CCamera::SetFov",
    0x0041215E: "CCamera::Load",
    0x00412494: "CCamera::Update",
    0x00412AEB: "EGame::MainLoopStep",
    0x00412B30: "MainWndProc",
    0x00412BA0: "WinMain",
    0x00413BC0: "CAABBMgr::ComputeMeshSubsetAABBs",
    0x00413ED2: "CCollisionMgr::AddObject",
    0x00414CDD: "InputKeyboard::Shutdown",
    0x00415094: "InputKeyboard::IsActionActive",
    0x00415130: "InputKeyboard::Init",
    0x004152D6: "InputKeyboard::Update",
    0x00415660: "EndLoadingScreen",
    0x00415892: "NoOpStub_Ret",
    0x00415893: "EConsole::LogMsg",
    0x004166D3: "RenderLoadingScreenInner",
    0x0041698E: "EConsole::Printf",
    0x00416AC3: "RenderLoadingScreen",
    0x00417063: "AdvanceLoadingProgress",
    0x00418AA0: "ReadArCfg",
    0x00419130: "WriteArCfg",
    0x004205CC: "CDecalAndAttachmentMgr::Update",
    0x0042139F: "ERenderer::RenderFrame",
    0x0042172C: "ED3D::Initialize",
    0x004295C5: "CDialogueMgr::Update",
    0x00429C95: "CDialogueMgr::Load",
    0x0042B660: "CScreenFadeMgr::Update",
    0x0042B691: "DXUTTimer",
    0x0042D6A0: "EScene::AcquireKeyboard",
    0x0042D6B6: "EScene::ReleaseKeyboard",
    0x0042D6B8: "EScene::ReleaseKeyboardWrapper",
    0x0042DBCD: "EScene::SetObjectPosition",
    0x0042DCCE: "EScene::SetObjectTransform",
    0x0042E038: "EScene::SetObjectFlags",
    0x0042E0CE: "EScene::SetObjectSecondaryFlags",
    0x0042E1EF: "EScene::SetObjectRotation",
    0x0042ECAF: "EScene::RequestQuit",
    0x0042ECB4: "EScene::UpdateTimer",
    0x0042F0AB: "EScene::LoadPhysicsDesc",
    0x0042F390: "EScene::InitD3D9",
    0x0042F629: "EScene::ClearInitialScreen",
    0x0042F950: "EScene::GetSocketTransform",
    0x0042FDF0: "EScene::Init",
    0x0042FEC0: "EScene::CreateObjectFromDesc",
    0x00430D5C: "EScene::CreateObject",
    0x004313F2: "EScene::TickSubsystems",
    0x004316C3: "EScene::Load",
    0x00432B06: "EScene::StartWorldWrapper",
    0x00432CB7: "EScene::CheckSkinMeshVisible",
    0x00432FBB: "EScene::CheckObjectVisible",
    0x004336D1: "EScene::InitSceneObject",
    0x0043604B: "SceneObj::CreatePhysics",
    0x004367F8: "EScene::LoadRespawners",
    0x00436B69: "EScene::TickVisibilityAndShadows",
    0x004371D5: "EScene::LoadEngineObjects",
    0x0043A447: "EScene::Update",
    0x0043B3A7: "EScene::StartWorld",
    0x0043CF2A: "ED3DDeviceMgr::CheckDevice",
    0x0043DA70: "EFont::SetBlendMode",
    0x0043DAA2: "EFont::Begin",
    0x0043DEE6: "EFont::End",
    0x0043E6C7: "EFont::DrawTextDynamic",
    0x0043FD99: "EProjectiles::UpdateAndRaycast",
    0x00442D60: "EFXMgr::SpawnFX",
    0x00446B82: "EFXMgr::Update",
    0x00446F8A: "CTriggerMgr::CheckTrigger",
    0x0044718D: "CTriggerMgr::ClearTrigger",
    0x0044B6C7: "CTriggerMgr::Update",
    0x0044C0F9: "CHeliMgr::SpawnHeliAttachments",
    0x0044C2CE: "CHeliMgr::UpdateHeliAttachments",
    0x0044CFDB: "CHeliMgr::Update",
    0x0044DF6C: "IsValidAssetPath",
    0x0044EA84: "AppendToLogFile",
    0x0044EB21: "EConsole::Print",
    0x0044ECAC: "StrContainsCaseInsensitive",
    0x0044EE23: "CCollisionMgr::IntersectRayLocalMesh",
    0x0045005E: "EIntersectSegment::RaycastObject",
    0x00450D1C: "EIntersectSegment::CastRay",
    0x00451BA5: "EIntersectSegment::UpdateObject",
    0x00451C2B: "CItemMgr::CreateHeldModel",
    0x00451DCD: "CItemMgr::DestroyItem",
    0x00452219: "CItemMgr::DropWeaponPhysics",
    0x00452628: "CItemMgr::Save",
    0x00452813: "CItemMgr::SpawnWorldItem",
    0x00452B5B: "CItemMgr::SyncNPCWeapons",
    0x00452D0A: "CItemMgr::UpdateItem",
    0x00452DAF: "CItemMgr::GiveWeaponOrAmmo",
    0x004546AE: "CItemMgr::Load",
    0x004549A8: "CItemMgr::Update",
    0x004571B7: "ESplashScreen::Start",
    0x0045733B: "ESplashScreen::Render",
    0x0045748B: "ESplashScreen::PresentFrame",
    0x00457C0A: "ESplashScreen::Tick",
    0x00457F25: "MusicPlayer::PlayOgg",
    0x004581B7: "EGame::StartupSequence",
    0x00458641: "EGame::UpdatePausedOrCutscene",
    0x004589B5: "EGame::TriggerMissionFailed",
    0x004589C8: "EGame::DispatchBulletHit",
    0x00458FDB: "EGame::HandleLevelTransition",
    0x004591CD: "EGame::UpdateCutsceneCamera",
    0x004593E5: "EGame::Load",
    0x00459555: "EGame::UpdateSkipWorldMode",
    0x004598D7: "EGame::Update",
    0x0045D64B: "EGame::LoadLevel",
    0x0045DCAA: "CMenu::RenderItems",
    0x00460684: "CMenu::Open",
    0x00460E60: "CMenu::Tick",
    0x00460E61: "CMenu::Update",
    0x00462272: "CPathGraph::FindNearestNode",
    0x004623CF: "CPathGraph::LoadPth",
    0x0046253D: "EMeshMgr::LoadVis",
    0x004628A8: "EMeshMgr::ComputeTangentsAndOptimize",
    0x00463013: "EMeshMgr::OptimizeMesh",
    0x004637F0: "EMeshMgr::LoadOptX",
    0x00463FC5: "CSocketMgr::GetSocketWorldPos",
    0x00464B54: "CGrassMgr::Update",
    0x00464C63: "InputMouse::Update",
    0x00465170: "InputMouse::Init",
    0x00465B2D: "CMusicMgr::Update",
    0x004678A6: "CWaterAndEnvMgr::Update",
    0x00468290: "CObjectMgr::FindConfigMatch",
    0x00468449: "CObjectMgr::BuildImpostorQuads",
    0x0046906A: "CObjectMgr::RebuildSpriteVB",
    0x0046AC37: "CObjectMgr::SpawnOMInstance",
    0x0046AECB: "CObjectMgr::Update",
    0x0046B1E3: "CObjectMgr::LoadOM",
    0x00471F2C: "CHud::RenderGameSavedText",
    0x0047248E: "CHud::Load",
    0x00473732: "CHud::Update",
    0x00475462: "CHud::Render",
    0x004798E9: "CLightMgr::Update",
    0x0047A3DB: "btRigidBody::applyCentralImpulse",
    0x0047ACC9: "CPhysics::DestroyObjectPhysics",
    0x0047AE3B: "CPhysics::ApplyCentralImpulse",
    0x0047E8F7: "CPhysics::CreateBoxRigidBody",
    0x0047ECA1: "CPhysics::CreateCylinderRigidBody",
    0x0047F00D: "CPhysics::CreateSphereRigidBody",
    0x0047F3EE: "CPhysics::CreateRigidBodyForSceneObj",
    0x0047FF81: "CPhysics::Update",
    0x00487E79: "CPlayer::CreateHeroObject",
    0x00489223: "CPlayer::UpdateCameraAndHeadBob",
    0x0048AA94: "CPlayer::UpdateHeroSceneObj",
    0x0048CC2E: "CPlayer::Load",
    0x0048DC86: "CPlayer::HandleInput",
    0x0048F740: "CPlayer::UpdatePhysicsAndCrouchOffset",
    0x0048F86F: "CPlayer::StartLevel",
    0x0049008E: "CPlayer::ModifyHealth",
    0x004905A0: "CPlayer::UpdateMovementVelocity",
    0x004907B6: "CPlayer::UpdateInner",
    0x00490872: "CPlayerBase::Update",
    0x0049111C: "CPlayer::ApplyBulletDamage",
    0x00491235: "CPlayer::OnBulletHit",
    0x00493B2C: "CPostac::SearchCoverNodes",
    0x00496C72: "CPostac::DropWeaponOnDeath",
    0x004A20C2: "CPostac::Estimate",
    0x004A79F2: "CBotMgr::Load",
    0x004AB868: "CBotMgr::Update",
    0x004B3BF5: "EProfiler::EndSection",
    0x004B7555: "CQuestSystem::Load",
    0x004B8750: "CQuestSystem::Update",
    0x004B8D47: "ERect::SetRect",
    0x004B8D92: "ERect::SetColor",
    0x004B9252: "ERect::BeginRenderState",
    0x004B96FB: "ERect::Draw",
    0x004B9765: "ERect::EndRenderState",
    0x004B9FA2: "ETextureMgr::LoadTextureD3D",
    0x004BA056: "ETextureMgr::CreateTex2D",
    0x004BA0E6: "ETextureMgr::CreateCubeTex",
    0x004BAB0C: "EScene::RenderSkinMeshes",
    0x004C199D: "ETextureMgr::RegisterTextureFile",
    0x004C1C8E: "ETextureMgr::LoadTextureScripts",
    0x004C92DF: "ETextureMgr::ScanDir",
    0x004C9AC4: "ETextureMgr::InitScan",
    0x004C9ADB: "ETextureMgr::Init",
    0x004CA422: "ETransform::RotateAroundAxis",
    0x004CAD25: "CScriptVarsMgr::Update",
    0x004CB539: "CSaveMgr::ReleaseThumbnailSurface",
    0x004CB648: "CSaveMgr::LoadGame",
    0x004CBE70: "CSaveMgr::SaveGame",
    0x004CC46D: "CSaveMgr::CaptureThumbnail",
    0x004CC4EB: "CSaveMgr::DrawSavingOrLoadingSplash",
    0x004CC650: "CSaveMgr::Update",
    0x004CC799: "CSaveMgr::SaveCheckpoint",
    0x004CC8F4: "CSaveMgr::Tick",
    0x004CDDFB: "ESkinMesh::LinkToMatrices",
    0x004CDE79: "ESkinMesh::LinkToMatricesLowPoly",
    0x004CE943: "ESkinMesh::GetSocketTransform",
    0x004CEEBB: "ESkinMesh::ComputeBoundingRadius",
    0x004CF0F6: "ESkinMesh::UpdateTrunkAngles",
    0x004CF454: "ESkinMesh::UpdateTrunkMatrix",
    0x004CF4F8: "ESkinMesh::Draw",
    0x004D09E2: "ESkinMesh::PlayAnim",
    0x004D0D36: "ESkinMesh::UpdateBoneMatrices",
    0x004D24C9: "ESkinMesh::Update",
    0x004D5A0B: "ESkinMesh::DrawMeshContainer",
    0x004D5A1C: "ESkinMesh::DrawMeshContainerInner",
    0x004DC832: "RenderCable",
    0x004DEBBB: "CSoundMgr::Update",
    0x004E27FE: "CFontMgr::Init",
    0x004E2840: "CFontMgr::Shutdown",
    0x004E2BE9: "CTextParser::GetRestOfLine",
    0x004E2C8A: "CTextParser::GetWordN",
    0x004EB4C2: "LoadLevelFile",
    0x004F08DC: "EProfiler::BeginSection",
    0x004F4A50: "btCollisionObject::setActivationState",
    0x004F4A70: "btCollisionObject::activate",
    0x00525210: "btDiscreteDynamicsWorld::updateActivationState",
}

ARGON5_SEED_STRUCT_FIELDS: dict[str, dict[int, tuple[str, str, str]]] = {
    "EScene": {
        0x20: ("BYTE", "m_bKeyboardAcquired", "1 if DirectInput8 keyboard is acquired"),
        0x30: ("BYTE", "m_bEngineActive", "1 if engine is active"),
        0x34: ("float", "m_fLastTime", "Previous frame timestamp"),
        0x38: ("float", "m_fTotalTime", "Total elapsed application time"),
        0x44: ("DWORD", "m_dwFPSCounter", "Frames per second counter"),
        0x48: ("HWND", "m_hWnd", "Main window handle"),
        0x4C: ("float", "m_fDeltaTime", "Frame delta time (seconds)"),
        0x50: ("DWORD", "m_dwFrameCount", "Total rendered frames"),
        0x55: ("BYTE", "m_bQuitGame", "Set to 1 by RequestQuit"),
        0x56: ("BYTE", "m_bConsoleOpen", "1 if console overlay is open"),
        0x88: ("float", "m_fSkinMeshTickStep", "Step deducted from SkinMesh cooldown"),
        0x90: ("float", "m_fVisibilityTimer", "0.3s periodic visibility timer"),
        0xE0: ("SceneObj[3400]", "m_aStaticPool", "Static/level SceneObj pool (0x04CD5540)"),
        0x73EC: ("BYTE", "m_bForceVisibilityEval", "Forces full visibility/shadow pass"),
    },
    "EGame": {
        0x08: ("BYTE", "m_bGameInitialized", "1 when EGame is active"),
        0x09: ("BYTE", "m_bIsPaused", "1 when game is paused"),
        0xD28: ("BYTE", "m_bPendingLevelTransition", "Triggers HandleLevelTransition"),
        0xE29: ("BYTE", "m_bInCutsceneOrSpecialMode", "Special gameplay/cutscene tick mode"),
        0xE88: ("double", "m_dFrameDeltaTime", "Frame delta time as double"),
        0xE90: ("uint", "m_nStartupFrame", "Level startup state machine tick (0..220) @ 0x062B6D38"),
        0xE95: ("BYTE", "m_bSkipWorldTick", "Skips world update when non-zero"),
        0xE9C: ("int", "m_nActiveGameplayFrames", "Frames elapsed outside cutscene"),
        0xEA0: ("BYTE", "m_bWasInCutscene", "Previous frame cutscene flag"),
    },
    "CWeaponMgr": {
        0x14: ("CSound*", "m_pTrackedWeaponSound", "Active reload/draw sound"),
        0x144: ("float", "m_fWalkBobVert", "Vertical walk bob offset"),
        0x150: ("char[64]", "m_szSavedAnimName", "Serialized weapon anim name"),
        0x194: ("float", "m_fSwitchProgress", "0.0=raised, 1.0=lowered"),
        0x1A8: ("float", "m_fTurnSwayYaw", "Horizontal turn sway"),
        0x1AC: ("float", "m_fTurnSwayPitch", "Vertical turn sway"),
        0x1B0: ("float", "m_fIdleSwayTimer", "Idle breathing sway timer"),
        0x1B4: ("float", "m_fRecoilKickZ", "Backward recoil kick along Z"),
        0x1C1: ("char[64]", "m_szLastPlayedAnim", "Last played anim dedup cache"),
        0x208: ("float", "m_fJumpBob", "Jump/landing viewmodel bob"),
        0x214: ("SceneObj*", "m_pGrenadeViewModel", "Grenade viewmodel SceneObj*"),
        0x510: ("BYTE", "m_bEnterSprintState10", "Sprint state transition flag"),
        0x528: ("BYTE", "m_bHolstered", "1 if weapon is holstered"),
        0x530: ("float", "m_fSwitchDir", "+1=lowering, -1=raising, 0=idle"),
        0x534: ("BYTE", "m_bIsAiming", "1=ADS active, 0=hipfire"),
        0x538: ("float", "m_fAimProgress", "0.0=hipfire .. 1.0=full ADS"),
        0x53C: ("CItem*", "m_pCurrentWeapon", "Currently equipped CItem*"),
        0x540: ("CItem*[10]", "m_apWeaponSlots", "Owned weapon slots [0..9]"),
        0x568: ("CItem*", "m_pPendingWeapon", "Target weapon during switch"),
        0x570: ("int", "m_nWeaponState", "0=Idle,1=Reload,2=Fire,3=Down,5=Up,10=Sprint"),
        0x578: ("float", "m_fRecoilPitch", "Accumulated weapon recoil pitch"),
        0x5B8: ("int", "m_nKnifeStage", "0=none, 1..3=melee slash stage"),
        0x5C0: ("int", "m_nSavedWeaponSlot", "Serialized slot index"),
    },
    "CPlayer": {
        0x14: ("float", "m_fHoldBreathCooldown", "Sniper breath hold cooldown"),
        0x18: ("float", "m_fPhysicsYOffset", "0.0=stand, -0.45=crouch, -0.67=prone"),
        0x3D: ("BYTE", "m_bKilledByBullet", "1 if killed by gunfire"),
        0xA0: ("float", "m_fLevelTime", "Seconds since level start (>5.0 enables bullet dmg)"),
        0x217: ("BYTE", "m_bHasMoveInput", "1 if WASD movement key pressed"),
        0x21C: ("float", "m_fTimeOnGround", "Seconds grounded (>0.10 = grounded)"),
        0x2F0: ("BYTE", "m_bMountedGunActive1", "Mounted M2 gun active flag 1"),
        0x371: ("BYTE", "m_bMountedGunActive2", "Mounted M2 gun active flag 2"),
        0x480: ("BYTE", "m_bIsAlive", "1 if player is alive"),
        0x484: ("BYTE", "m_bIsDead", "1 if player is dead"),
        0x4A0: ("float", "m_fHealth", "Player health (0..100)"),
        0x4D8: ("float", "m_fSprintTimer", "Sprint stamina timer"),
        0x4E2: ("BYTE", "m_bIsSprinting", "1 if sprinting"),
        0x4E8: ("float", "m_fCameraEyeOffset", "+0.80=stand, +0.40=crouch, +0.13=prone"),
        0x51D: ("BYTE", "m_bIsCrouching", "1 if crouching"),
        0x524: ("float", "m_fHitboxHalfHeight", "0.90=stand, 0.45=crouch, 0.20=prone"),
        0x778: ("SceneObj*", "m_pHeroObj", "Hidden hero.x raycast collision proxy"),
    },
    "SceneObj": {
        0x00: ("BYTE", "m_bAllocated", "1 if pool slot is active"),
        0x08: ("BYTE", "m_nObjType", "0=EMesh, 1=hero.x, 2=light, 5=helper, 6=ESkinMesh"),
        0x0C: ("DWORD", "m_dwFlags1", "0x1=visible, 0x40=distCull, 0x200=shadow, 0x8000=viewmodel"),
        0x10: ("DWORD", "m_dwFlags2", "0x20=viewmodel frustum bypass"),
        0x14: ("DWORD", "m_dwRenderLayerFlags", "0x100=cutscene, 0x8000=held weapon"),
        0x18: ("BYTE", "m_bCreatedByObjectMgr", "1 if streamed from .w.om"),
        0x2D: ("BYTE", "m_bDisablePhysicsSync", "Skips btRigidBody transform sync"),
        0x2E: ("BYTE", "m_bDistanceCullPhysics", "1 if physics culled outside 40m"),
        0x2F: ("BYTE", "m_bHidden", "1 if object is hidden"),
        0x30: ("btRigidBody*", "m_pRigidBody", "Active Bullet rigid body pointer"),
        0x34: ("BYTE", "m_bIsStaticPhysics", "1=static collision, 0=dynamic"),
        0x35: ("BYTE", "m_bIsKinematic", "1=CF_KINEMATIC_OBJECT"),
        0x50: ("btCollisionShape*", "m_pCollisionShape", "Bullet collision shape"),
        0x54: ("btMotionState*", "m_pMotionState", "CMotionState bridge"),
        0x68: ("ID3DXMesh*", "m_pActiveD3DMesh", "Active D3D mesh (swapped by wind anim)"),
        0x6C: ("float", "m_fWindSwapTimer", "Wind mesh swap countdown"),
        0x168: ("D3DXMATRIX", "m_matWorld", "4x4 world transform matrix"),
        0x174: ("float[3]", "m_vPos", "World position (x, y, z)"),
        0x18C: ("float[3]", "m_vScale", "Object scale (sx, sy, sz)"),
        0x200: ("int", "m_nCollisionMgrId", "Index into CCollisionMgr (0x005D96D0)"),
        0x20C: ("void*", "m_pRenderMesh", "EMesh* (type 0) or ESkinMesh* (type 6)"),
        0x21C: ("char[328]", "m_szObjName", "Unique scene object name"),
        0x364: ("char[64]", "m_szCurrentAnim", "Current skeletal animation name"),
        0x598: ("float", "m_fFadeAlpha", "0.0=opaque .. 10.0=invisible"),
        0x650: ("float", "m_fSkinMeshTickCooldown", "SkinMesh update cooldown"),
        0x768: ("PhysicsDesc*", "m_pPhysicsDesc", "0x470-byte physics creation descriptor"),
        0x771: ("BYTE", "m_bInFrontOfCam", "Passed camera dot-product check"),
        0x775: ("BYTE", "m_bCastShadow", "Eligible for detailed sky shadow"),
        0x776: ("BYTE", "m_bDetailedSkyShadowActive", "Renders in shadow pass this frame"),
        0x778: ("BYTE", "m_bScriptHidden", "Hidden by script/attachment"),
        0x78C: ("BYTE", "m_bIsVisible", "1 if visible this frame"),
        0x880: ("BYTE", "m_bActiveInSceneTick", "1 if active in EScene::Update"),
        0x95C: ("BYTE", "m_bBoundsInitialized", "0 triggers InitSceneObject"),
        0x964: ("CPostac*", "m_pOwnerPostac", "Owning AI NPC pointer"),
        0x96C: ("float", "m_fDistToCam", "Distance to camera eye (m)"),
        0x974: ("float", "m_fBoundingRadiusOrMass", "Bounding radius / physics mass"),
    },
    "CItem": {
        0x00: ("BYTE", "m_bActive", "1 if item slot is occupied"),
        0x04: ("int", "m_nClipAmmo", "Rounds in magazine"),
        0x08: ("int", "m_nReserveAmmo", "Reserve ammo count"),
        0x16C: ("int", "m_nWeaponId", "Unique_Id (0=p99..9=M2)"),
        0x170: ("int", "m_eOwnerState", "0=world, 1=player, 2=NPC"),
        0x174: ("BYTE", "m_bSimpleRayDrop", "1=vertical raycast drop"),
        0x184: ("SceneObj*", "m_pWorldSceneObj", "3D world pickup SceneObj*"),
        0x188: ("SceneObj*", "m_pHeldSceneObj", "1st-person viewmodel SceneObj*"),
        0x18C: ("WeaponDesc*", "m_pWeaponDesc", "Parsed items.txt template"),
        0x1A4: ("float[3]", "m_vCarriedPos", "Hipfire viewmodel offset"),
        0x1B0: ("float[3]", "m_vAimPos", "ADS viewmodel offset"),
        0x1BC: ("float[2]", "m_vAimRot", "ADS viewmodel rotation (rx, ry)"),
        0x1C4: ("float", "m_fDespawnTimer", "Dropped weapon despawn timer (15s)"),
        0x1C8: ("char[64]", "m_szScriptEvent", "Pickup script trigger event"),
    },
    "CSaveMgr": {
        0x08: ("int", "m_nSaveVersion", "Save file format version"),
        0x70: ("BYTE", "m_bIsLoadingSave", "1 while LoadGame is running"),
        0x80: ("void*", "m_pThumbnailSurface", "Savegame thumbnail D3D surface"),
    },
    "CHud": {
        0x00: ("float", "m_fGameSavedTextTimer", "<=4.0s draws 'GAME SAVED'"),
        0x4F58: ("CSprite2D", "m_sprDeathBloodVignette", "hud_ekran_death.dds vignette"),
        0x66AC: ("float[25]", "m_fWeaponIconTimers", "HUD weapon pickup icon timers"),
        0x676A: ("BYTE", "m_bCrosshairOnEnemy", "1 when aiming at hostile NPC"),
        0x676C: ("ERect", "m_WhiteRect", "bialy.tga 2D quad drawer"),
    },
    "CCamera": {
        0xD8: ("float", "m_fAspectRatio", "Viewport aspect ratio (width/height)"),
        0xDC: ("float", "m_fBaseFovRad", "Default hipfire vertical FOV (radians, ~0.7854)"),
        0xE0: ("float", "m_fCurrentFovRad", "Active vertical FOV (radians, @ 0x005D9098)"),
        0x364: ("D3DXMATRIX", "m_matView", "Camera view matrix (@ 0x005D931C)"),
        0x3A4: ("D3DXMATRIX", "m_matViewInv", "Inverse view / camera world matrix (@ 0x005D935C)"),
        0x3E4: ("D3DXMATRIX", "m_matWorldProj", "World projection matrix (@ 0x005D939C)"),
        0x4A4: ("D3DXMATRIX", "m_matViewProj", "Combined View*Proj matrix (@ 0x005D945C)"),
        0x528: ("float[3]", "m_vEyePos", "Camera world eye position (@ 0x005D94E0)"),
        0x534: ("float[3]", "m_vLookAt", "Camera look-at target (@ 0x005D94EC)"),
        0x54C: ("float[3]", "m_vForward", "Camera normalized forward vector (@ 0x005D9504)"),
        0x570: ("float", "m_fFarZ", "Projection FarZ plane (@ 0x005D9528)"),
        0x574: ("float", "m_fNearZ", "Projection NearZ plane (0.02f normal, 0.40f in 2D scope @ 0x005D952C)"),
    },
    "ESkinMesh": {
        0x00: ("BYTE", "m_bUseLowPolyLOD", "0=High-Poly LOD (+0x40F8/+0x4488), 1=Low-Poly LOD (+0x40FC/+0x4490)"),
        0x40F8: ("D3DXFRAME*", "m_pRootFrame", "High-poly root bone frame hierarchy"),
        0x40FC: ("D3DXFRAME*", "m_pLowPolyRootFrame", "Low-poly LOD root frame"),
        0x4100: ("ID3DXAnimationController*", "m_pAnimController", "D3DX skeletal animation controller"),
        0x4480: ("uint", "m_uNumBones", "Number of bone entries (0x2B0 stride) in m_pBoneArray"),
        0x4484: ("void*", "m_pBoneArray", "Array of 0x2B0-byte bone transform/frame nodes"),
        0x4488: ("uint", "m_uNumMeshContainers", "High-poly mesh container count"),
        0x448C: ("void**", "m_ppMeshContainers", "High-poly mesh container pointer array"),
        0x4490: ("uint", "m_uNumLowPolyContainers", "Low-poly LOD mesh container count"),
        0x4494: ("void**", "m_ppLowPolyContainers", "Low-poly LOD mesh container pointer array"),
        0x449C: ("D3DXMATRIX", "m_matWorld", "SkinMesh world transform matrix"),
        0x44BC: ("float", "m_vCenterX", "World bounding center X"),
        0x44C0: ("float", "m_vCenterY", "World bounding center Y"),
        0x44C4: ("float", "m_vCenterZ", "World bounding center Z"),
        0x44DC: ("float[6]", "m_afTrunkAngles", "Procedural trunk/foliage bend angles"),
        0x454C: ("float", "m_fBoundingRadius", "Computed world-space bounding sphere radius"),
        0x4564: ("float[3]", "m_vAABBMin", "World-space AABB min (x, y, z)"),
        0x4570: ("float[3]", "m_vAABBMax", "World-space AABB max (x, y, z)"),
        0x4588: ("SceneObj*", "m_pOwnerSceneObj", "Back-pointer to owning SceneObj"),
        0x4590: ("D3DXMATRIX", "m_matRootTransform", "Root bone world transform matrix (0x4590..0x45CC)"),
        0x45D0: ("int", "m_nSkinType", "SkinMesh type (7=special/foliage)"),
    },
}

# ---------------------------------------------------------------------------
# DirectX 9 (`IDirect3DDevice9` & `ID3DXEffect`) COM Vtable Offset Tables
# ---------------------------------------------------------------------------
D3D9_DEVICE_VTABLE: dict[int, str] = {
    0x0C: "IDirect3DDevice9::TestCooperativeLevel",
    0x1C: "IDirect3DDevice9::GetDeviceCaps",
    0x20: "IDirect3DDevice9::GetDisplayMode",
    0x30: "IDirect3DDevice9::GetBackBuffer",
    0x40: "IDirect3DDevice9::Reset",
    0x44: "IDirect3DDevice9::Present",
    0x5C: "IDirect3DDevice9::CreateTexture",
    0x68: "IDirect3DDevice9::CreateVertexBuffer",
    0x6C: "IDirect3DDevice9::CreateIndexBuffer",
    0x70: "IDirect3DDevice9::CreateRenderTarget",
    0x74: "IDirect3DDevice9::CreateDepthStencilSurface",
    0x88: "IDirect3DDevice9::GetRenderTargetData",
    0x94: "IDirect3DDevice9::SetRenderTarget",
    0x98: "IDirect3DDevice9::GetRenderTarget",
    0x9C: "IDirect3DDevice9::SetDepthStencilSurface",
    0xA0: "IDirect3DDevice9::GetDepthStencilSurface",
    0xA4: "IDirect3DDevice9::BeginScene",
    0xA8: "IDirect3DDevice9::EndScene",
    0xAC: "IDirect3DDevice9::Clear",
    0xB0: "IDirect3DDevice9::SetTransform",
    0xBC: "IDirect3DDevice9::SetViewport",
    0xC4: "IDirect3DDevice9::SetMaterial",
    0xCC: "IDirect3DDevice9::SetLight",
    0xD4: "IDirect3DDevice9::LightEnable",
    0xE4: "IDirect3DDevice9::SetRenderState",
    0xE8: "IDirect3DDevice9::GetRenderState",
    0x104: "IDirect3DDevice9::SetTexture",
    0x10C: "IDirect3DDevice9::SetTextureStageState",
    0x114: "IDirect3DDevice9::SetSamplerState",
    0x144: "IDirect3DDevice9::DrawPrimitive",
    0x148: "IDirect3DDevice9::DrawIndexedPrimitive",
    0x14C: "IDirect3DDevice9::DrawPrimitiveUP",
    0x150: "IDirect3DDevice9::DrawIndexedPrimitiveUP",
    0x15C: "IDirect3DDevice9::CreateVertexDeclaration",
    0x160: "IDirect3DDevice9::SetVertexDeclaration",
    0x164: "IDirect3DDevice9::GetVertexDeclaration",
    0x168: "IDirect3DDevice9::SetFVF",
    0x170: "IDirect3DDevice9::CreateVertexShader",
    0x174: "IDirect3DDevice9::SetVertexShader",
    0x17C: "IDirect3DDevice9::SetVertexShaderConstantF",
    0x190: "IDirect3DDevice9::SetStreamSource",
    0x1A0: "IDirect3DDevice9::SetIndices",
    0x1AC: "IDirect3DDevice9::SetPixelShader",
    0x1B4: "IDirect3DDevice9::SetPixelShaderConstantF",
}

D3DX_EFFECT_VTABLE: dict[int, str] = {
    0x0C: "ID3DXBaseEffect::GetDesc",
    0x10: "ID3DXBaseEffect::GetParameterDesc",
    0x14: "ID3DXBaseEffect::GetTechniqueDesc",
    0x18: "ID3DXBaseEffect::GetPassDesc",
    0x20: "ID3DXBaseEffect::GetParameter",
    0x24: "ID3DXBaseEffect::GetParameterByName",
    0x28: "ID3DXBaseEffect::GetParameterBySemantic",
    0x2C: "ID3DXBaseEffect::GetParameterElement",
    0x30: "ID3DXBaseEffect::GetTechnique",
    0x34: "ID3DXBaseEffect::GetTechniqueByName",
    0x38: "ID3DXBaseEffect::GetPass",
    0x3C: "ID3DXBaseEffect::GetPassByName",
    0x50: "ID3DXEffect::SetValue",
    0x54: "ID3DXEffect::GetValue",
    0x58: "ID3DXEffect::SetBool",
    0x5C: "ID3DXEffect::GetBool",
    0x60: "ID3DXEffect::SetBoolArray",
    0x64: "ID3DXEffect::GetBoolArray",
    0x68: "ID3DXEffect::SetInt",
    0x6C: "ID3DXEffect::GetInt",
    0x70: "ID3DXEffect::SetIntArray",
    0x74: "ID3DXEffect::GetIntArray",
    0x78: "ID3DXEffect::SetFloat",
    0x7C: "ID3DXEffect::GetFloat",
    0x80: "ID3DXEffect::SetFloatArray",
    0x84: "ID3DXEffect::GetFloatArray",
    0x88: "ID3DXEffect::SetVector",
    0x8C: "ID3DXEffect::GetVector",
    0x90: "ID3DXEffect::SetVectorArray",
    0x94: "ID3DXEffect::GetVectorArray",
    0x98: "ID3DXEffect::SetMatrix",
    0x9C: "ID3DXEffect::GetMatrix",
    0xA0: "ID3DXEffect::SetMatrixArray",
    0xA4: "ID3DXEffect::GetMatrixArray",
    0xA8: "ID3DXEffect::SetMatrixPointerArray",
    0xAC: "ID3DXEffect::GetMatrixPointerArray",
    0xB0: "ID3DXEffect::SetMatrixTranspose",
    0xB4: "ID3DXEffect::GetMatrixTranspose",
    0xB8: "ID3DXEffect::SetMatrixTransposeArray",
    0xBC: "ID3DXEffect::GetMatrixTransposeArray",
    0xC0: "ID3DXEffect::SetMatrixTransposePointerArray",
    0xC4: "ID3DXEffect::GetMatrixTransposePointerArray",
    0xC8: "ID3DXEffect::SetString",
    0xCC: "ID3DXEffect::GetString",
    0xD0: "ID3DXEffect::SetTexture",
    0xD4: "ID3DXEffect::GetTexture",
    0xE8: "ID3DXEffect::SetTechnique",
    0xFC: "ID3DXEffect::Begin",
    0x100: "ID3DXEffect::BeginPass",
    0x104: "ID3DXEffect::CommitChanges",
    0x108: "ID3DXEffect::EndPass",
    0x10C: "ID3DXEffect::End",
    0x114: "ID3DXEffect::OnLostDevice",
    0x118: "ID3DXEffect::OnResetDevice",
}

D3DRS_NAMES: dict[int, str] = {
    7: "D3DRS_ZENABLE",
    8: "D3DRS_FILLMODE",
    14: "D3DRS_ZWRITEENABLE",
    15: "D3DRS_ALPHATESTENABLE",
    19: "D3DRS_SRCBLEND",
    20: "D3DRS_DESTBLEND",
    22: "D3DRS_CULLMODE",
    23: "D3DRS_ZFUNC",
    24: "D3DRS_ALPHAREF",
    25: "D3DRS_ALPHAFUNC",
    27: "D3DRS_ALPHABLENDENABLE",
    28: "D3DRS_FOGENABLE",
    137: "D3DRS_LIGHTING",
    154: "D3DRS_MULTISAMPLEANTIALIAS",
    168: "D3DRS_COLORWRITEENABLE",
    174: "D3DRS_SCISSORTESTENABLE",
    175: "D3DRS_SLOPESCALEDEPTHBIAS",
    195: "D3DRS_DEPTHBIAS",
}


# ---------------------------------------------------------------------------
# Helper Regexes
# ---------------------------------------------------------------------------
RE_DISASM_HEADER = re.compile(r"^/\*\s*={20,}\s*\n\s*\*\s*DISASSEMBLY", re.MULTILINE)
RE_DISASM_MOVED_FOOTER = re.compile(
    r"// ============================================================================\n// RAW X86 DISASSEMBLY MOVED TO:.*?\n// ============================================================================\n?",
    re.DOTALL,
)
RE_MACRO_BLOCK = re.compile(
    r"// === \[MACRO DECOMPILATION SUMMARY START\] ===.*?// === \[MACRO DECOMPILATION SUMMARY END\] ===\n?",
    re.DOTALL,
)
RE_DISASM_LINE = re.compile(
    r"^\s*0x([0-9a-fA-F]+)(?:\s*\(\+0x[0-9a-fA-F]+\))?\s*\|\s*([0-9a-fA-F ]+?)\s*\|\s*(.+)$"
)
RE_MOV_REG_IMM = re.compile(r"^mov\s+(e[abcd]x|e[sd]i|ebp),\s*0x([0-9a-fA-F]+)$", re.IGNORECASE)
RE_LEA_REG_IMM = re.compile(r"^lea\s+(e[abcd]x|e[sd]i|ebp),\s*\[0x([0-9a-fA-F]+)\]$", re.IGNORECASE)
RE_MOV_REG_MEM = re.compile(r"^mov\s+(e[abcd]x|e[sd]i|ebp),\s*dword ptr \[0x([0-9a-fA-F]+)\]$", re.IGNORECASE)
RE_MOV_REG_ANY = re.compile(r"^(?:mov|lea)\s+(e[abcd]x|e[sd]i|ebp),\s*(.+)$", re.IGNORECASE)
RE_MOV_REG_REG = re.compile(r"^mov\s+(e[abcd]x|e[sd]i|ebp),\s*(e[abcd]x|e[sd]i|ebp)$", re.IGNORECASE)
RE_PUSH_INS = re.compile(r"^push\s+(.+)$", re.IGNORECASE)
RE_CALL_DIRECT = re.compile(r"^(?:call|jmp)\s+0x([0-9a-fA-F]+)$", re.IGNORECASE)
RE_CALL_INDIRECT = re.compile(r"^call\s+dword ptr \[(e[abcd]x|e[sd]i|ebp)(?:\s*\+\s*(0x[0-9a-fA-F]+|\d+))?\]$", re.IGNORECASE)

RE_ECX_FIELD = re.compile(
    r"(\*\s*\(\s*([a-zA-Z0-9_]+\s*\*+)\s*\)\s*\(\s*in_ECX\s*\+\s*(0x[0-9a-fA-F]+|\d+)\s*\))"
)
RE_ANY_STRUCT_FIELD = re.compile(
    r"(\*\s*\(\s*([a-zA-Z0-9_]+\s*\*+)\s*\)\s*\(\s*(?:\(\s*[a-zA-Z0-9_]+\s*\**\s*\)\s*)?([a-zA-Z_][a-zA-Z0-9_]*)\s*\+\s*(0x[0-9a-fA-F]+|\d+)\s*\))"
)
RE_COM_VTABLE_CALL = re.compile(
    r"(\(\s*\*\*\s*\(\s*code\s*\*\*\s*\)\s*\(\s*\*\s*([a-zA-Z0-9_]+|\([^)]+\))\s*\+\s*(0x[0-9a-fA-F]+|\d+)\s*\)\s*\)\s*\(([^;\n]*)\))"
)
RE_HEX_CONST = re.compile(r"\b0x([0-9a-fA-F]{6,8})\b")
RE_DAT_TOKEN = re.compile(r"\bDAT_([0-9a-fA-F]{8})\b")
RE_FUN_TOKEN = re.compile(r"\bFUN_([0-9a-fA-F]{8})\b")
RE_CONTROL_CHARS = re.compile(r"[\x00-\x08\x0b\x0c\x0e-\x1f\x7f]")


def sanitize_text_for_utf8(text: str) -> str:
    """Strip non-printable ASCII control bytes so tools never reject .c files as binary."""
    return RE_CONTROL_CHARS.sub("", text)


def decode_hex_constant_comment(val: int, strings_by_va: dict[int, str], min_code_va: int, max_code_va: int) -> str | None:
    """Return an inline comment if `val` is a known .rdata string VA, 4-byte ASCII tag, or common IEEE-754 float."""
    if val in strings_by_va:
        s_clean = sanitize_text_for_utf8(strings_by_va[val]).replace("*/", "* /").replace("\n", "\\n").replace("\r", "")
        if s_clean:
            return f'str: "{s_clean[:48]}"'

    # Check if all 4 bytes (little-endian) are printable ASCII characters (e.g. 0x646e6552 -> 'Rend')
    if val >= 0x20202020 and not (min_code_va <= val <= 0x09000000):
        b = struct.pack("<I", val)
        if all(0x20 <= c <= 0x7E for c in b) and any(chr(c).isalpha() for c in b):
            ascii_str = b.decode("ascii").replace("*/", "* /")
            return f"'{ascii_str}'"

    # Check if `val` is a clean IEEE-754 float literal (outside module VA range)
    if (0x38000000 <= val <= 0x4B7FFFFF) or (0xB8000000 <= val <= 0xCB7FFFFF):
        try:
            f_val = struct.unpack("<f", struct.pack("<I", val))[0]
            if math.isfinite(f_val) and abs(f_val) >= 1e-4:
                # Format cleanly
                formatted = f"{f_val:.6g}"
                if len(formatted) <= 10:
                    return f"~{formatted}f"
        except Exception:
            pass
    return None


def to_c_ident(name: str) -> str:
    """Convert `Class::Method` into `Class__Method` (valid C identifier)."""
    parts = [re.sub(r"_+", "_", re.sub(r"[^a-zA-Z0-9_]", "_", p)).strip("_") for p in name.strip().split("::")]
    s = "__".join(p for p in parts if p)
    if not s or s[0].isdigit():
        s = "sym_" + s
    return s


def parse_hex_or_dec(val_str: str) -> int:
    val_str = val_str.strip()
    low = val_str.lower()
    if low.startswith("0x"):
        return int(low, 16)
    if low.startswith(("fun_", "sub_", "dat_", "lab_")):
        return int(low[4:], 16)
    if any(c in low for c in "abcdef"):
        return int(low, 16)
    return int(val_str, 10)


class FunctionRecord:
    def __init__(self, va: int, name: str, size: int, cconv: str, sig: str, rel_file: str):
        self.va = va
        self.hex_id = f"{va:08x}"
        self.orig_name = name
        self.size = size
        self.cconv = cconv
        self.sig = sig
        self.rel_file = rel_file
        self.file_path: Path | None = None

        self.callers: list[int] = []
        self.callees: list[int] = []
        self.strings: list[str] = []
        self.iat_apis: list[str] = []

        self.this_singleton: int | None = None
        self.class_name: str | None = None
        self.resolved_name: str | None = None
        self.subsystem: str = "General_Utility"

        self.ecx_reads: dict[int, set[str]] = collections.defaultdict(set)
        self.ecx_writes: dict[int, set[str]] = collections.defaultdict(set)
        self.struct_reads: dict[int, set[str]] = collections.defaultdict(set)
        self.struct_writes: dict[int, set[str]] = collections.defaultdict(set)
        self.dat_reads: set[int] = set()
        self.dat_writes: set[int] = set()

        self.raw_header: str = ""
        self.raw_c_body: str = ""
        self.raw_disasm: str = ""
        self.call_sites: list[tuple[int, int | None, tuple[str, int] | None, str, list[str]]] = []


class MacroDecompiler:
    def __init__(
        self,
        dump_dir: Path,
        notes_paths: list[Path] | None = None,
        cpp_paths: list[Path] | None = None,
    ):
        self.dump_dir = dump_dir.resolve()
        self.decomp_dir = self.dump_dir / "decompiled"
        self.disasm_dir = self.dump_dir / "disasm"
        self.macro_dir = self.dump_dir / "macro"
        self.subsystems_dir = self.macro_dir / "subsystems"
        self.raw_cache_dir = self.macro_dir / ".raw_c_cache"

        self.notes_paths = notes_paths or []
        self.cpp_paths = cpp_paths or []

        self.functions: dict[int, FunctionRecord] = {}
        self.singletons: dict[int, dict[str, Any]] = {}
        self.known_globals: dict[int, str] = {}
        self.known_func_names: dict[int, str] = {}
        self.struct_fields: dict[str, dict[int, tuple[str, str, str]]] = collections.defaultdict(dict)
        self.verified_struct_fields: dict[str, dict[int, tuple[str, str, str]]] = collections.defaultdict(dict)

        # Discovered cross-references
        self.dat_writers: dict[int, set[int]] = collections.defaultdict(set)
        self.dat_readers: dict[int, set[int]] = collections.defaultdict(set)
        self.dat_types: dict[int, set[str]] = collections.defaultdict(set)
        self.dat_context_strings: dict[int, list[str]] = collections.defaultdict(list)
        self.strings_by_va: dict[int, str] = {}

        # Global struct offset cross-reference index (across ALL pointer variables, not just in_ECX)
        # offset -> {"types": set[str], "writers": set[va], "readers": set[va], "vars": set[str]}
        self.global_offset_xrefs: dict[int, dict[str, Any]] = collections.defaultdict(
            lambda: {"types": set(), "writers": set(), "readers": set(), "vars": set()}
        )
        # Unambiguous offset -> (cls_name, field_name) for offsets >= 0x40
        self.unambiguous_field_offsets: dict[int, tuple[str, str]] = {}

        # Class -> offset -> {"types": set, "writers": set[va], "readers": set[va], "global_va": int|None}
        self.class_fields: dict[str, dict[int, dict[str, Any]]] = collections.defaultdict(
            lambda: collections.defaultdict(
                lambda: {"types": set(), "writers": set(), "readers": set(), "global_va": None}
            )
        )

        # Call-site ECX tracking
        self.direct_ecx_calls: dict[int, collections.Counter[int]] = collections.defaultdict(collections.Counter)
        self.this_passthrough_edges: dict[int, set[int]] = collections.defaultdict(set)
        self.this_subobject_edges: dict[int, list[tuple[int, int]]] = collections.defaultdict(list)
        self.is_argon5: bool = False
        self.binary_name: str = ""
        self.symbol_meta: dict[str, Any] = {}

        # Dynamic code section bounds (computed from functions_index.json for any game binary)
        self.min_code_va: int = 0x00401000
        self.max_code_va: int = 0x00557000

    def get_engine_limit(self) -> int:
        if "engine_limit" in self.symbol_meta and self.symbol_meta["engine_limit"]:
            return parse_hex_or_dec(self.symbol_meta["engine_limit"])
        return 0x004EFC00 if self.is_argon5 else self.max_code_va

    def _has_middleware_bounds(self) -> bool:
        return (
            self.is_argon5
            or ("engine_limit" in self.symbol_meta and bool(self.symbol_meta["engine_limit"]))
            or bool(self.symbol_meta.get("middleware_ranges"))
        )

    def _get_middleware_label(self, va: int) -> str | None:
        mw_ranges = self.symbol_meta.get("middleware_ranges")
        if isinstance(mw_ranges, list):
            for item in mw_ranges:
                if not isinstance(item, dict):
                    continue
                s_raw, e_raw = item.get("start"), item.get("end")
                if s_raw and e_raw:
                    s_va = parse_hex_or_dec(str(s_raw))
                    e_va = parse_hex_or_dec(str(e_raw))
                    if s_va <= va <= e_va:
                        return str(item.get("name") or "Middleware")
        if "bullet_range" in self.symbol_meta:
            br = self.symbol_meta["bullet_range"]
            if isinstance(br, list) and len(br) == 2 and br[0] and br[1]:
                if parse_hex_or_dec(br[0]) <= va <= parse_hex_or_dec(br[1]) + 0x200:
                    return "Bullet"
            return None
        if self.is_argon5 and 0x004F1000 <= va < 0x00544000:
            return "Bullet"
        return None

    def _is_bullet_va(self, va: int) -> bool:
        return self._get_middleware_label(va) is not None

    def _is_crt_va(self, va: int) -> bool:
        if not self._has_middleware_bounds():
            return False
        crt_range = self.symbol_meta.get("crt_range")
        if isinstance(crt_range, list) and len(crt_range) == 2 and crt_range[0] and crt_range[1]:
            return parse_hex_or_dec(str(crt_range[0])) <= va <= parse_hex_or_dec(str(crt_range[1]))
        return va >= self.get_engine_limit() and self._get_middleware_label(va) is None

    # -----------------------------------------------------------------------
    # Step 1: Initialize Seeds, Harvest Notes / C++ Hooks, Load JSON Indexes
    # -----------------------------------------------------------------------
    def load_all_inputs(self) -> None:
        print("[MacroDecompiler] Loading Ghidra JSON indexes and harvesting symbols...")
        self.macro_dir.mkdir(parents=True, exist_ok=True)
        self.subsystems_dir.mkdir(parents=True, exist_ok=True)
        self.raw_cache_dir.mkdir(parents=True, exist_ok=True)

        # Check if this is Chernobyl Commando / Argon 5 (or load saved symbols.json)
        summary_text = ""
        summary_file = self.dump_dir / "SUMMARY.md"
        if summary_file.exists():
            summary_text = summary_file.read_text(encoding="utf-8", errors="replace")
            m_bin = re.search(r"([A-Za-z0-9_.\-]+\.(?:exe|dll|bin|so))", summary_text, re.IGNORECASE)
            if m_bin:
                self.binary_name = m_bin.group(1)

        if "CC.exe" in summary_text or (self.dump_dir.parent.parent.parent / "CC.exe").exists():
            self.is_argon5 = True
            for va, info in ARGON5_SEED_SINGLETONS.items():
                self.singletons[va] = dict(info)
            self.known_globals.update(ARGON5_SEED_GLOBALS)
            self.known_func_names.update(ARGON5_SEED_FUNCTIONS)
            for cls_name, fields in ARGON5_SEED_STRUCT_FIELDS.items():
                self.struct_fields[cls_name].update(fields)
                self.verified_struct_fields[cls_name].update(fields)

        # Load functions_index.json first so dynamic code VA bounds are known BEFORE symbols.json singletons filter
        fn_idx_path = self.dump_dir / "functions_index.json"
        if not fn_idx_path.exists():
            raise FileNotFoundError(f"Missing functions_index.json in {self.dump_dir}")

        fn_list = json.loads(fn_idx_path.read_text(encoding="utf-8"))
        for item in fn_list:
            va = parse_hex_or_dec(item["address"])
            rec = FunctionRecord(
                va=va,
                name=item["name"],
                size=item["size"],
                cconv=item.get("calling_convention", "unknown"),
                sig=item.get("signature", ""),
                rel_file=item["file"],
            )
            rec.file_path = self.dump_dir / item["file"]
            self.functions[va] = rec

        if self.functions:
            self.min_code_va = min(self.functions.keys()) & ~0xFFF
            max_fn = max(self.functions.values(), key=lambda r: r.va)
            self.max_code_va = ((max_fn.va + max(max_fn.size, 1) + 0xFFF) & ~0xFFF)

        # Load existing macro/symbols.json if present
        min_singleton_va = 0x005A7900 if self.is_argon5 else self.max_code_va
        sym_json_path = self.macro_dir / "symbols.json"
        if sym_json_path.exists():
            try:
                saved = json.loads(sym_json_path.read_text(encoding="utf-8"))
                if isinstance(saved.get("meta"), dict):
                    self.symbol_meta.update(saved["meta"])
                for k, v in saved.get("functions", {}).items():
                    self.known_func_names[parse_hex_or_dec(k)] = v
                for k, v in saved.get("globals", {}).items():
                    self.known_globals[parse_hex_or_dec(k)] = v
                for cls_name, f_map in saved.get("struct_fields", {}).items():
                    for off_str, triple in f_map.items():
                        if isinstance(triple, list) and len(triple) >= 3:
                            off_int = parse_hex_or_dec(off_str)
                            tup = (str(triple[0]), str(triple[1]), str(triple[2]))
                            self.struct_fields[cls_name][off_int] = tup
                            self.verified_struct_fields[cls_name][off_int] = tup
                for k, v in saved.get("singletons", {}).items():
                    va = parse_hex_or_dec(k)
                    if va < min_singleton_va:
                        continue
                    if va not in self.singletons:
                        self.singletons[va] = v
                    elif not (self.is_argon5 and va in ARGON5_SEED_SINGLETONS):
                        saved_name = v.get("name", "")
                        if saved_name and not saved_name.startswith("CClass_") and "_0" not in saved_name:
                            self.singletons[va].update(v)
            except Exception as e:
                print(f"[MacroDecompiler] Warning: Failed to load existing symbols.json: {e}")

        # Harvest from Markdown technical notes
        for md_path in self.notes_paths:
            if md_path.exists():
                self._harvest_markdown_notes(md_path)

        # Harvest from C++ hook files (e.g. cc_debug.cpp)
        for cpp_path in self.cpp_paths:
            if cpp_path.exists():
                self._harvest_cpp_file(cpp_path)

        # Apply harvested/seed function names (and Ghidra FID library/CRT symbols) to loaded FunctionRecords
        for va, rec in self.functions.items():
            if va in self.known_func_names:
                rec.resolved_name = self.known_func_names[va]
            elif not rec.orig_name.startswith("FUN_"):
                if self._is_crt_va(va):
                    rec.resolved_name = f"CRT::{rec.orig_name}"
                    rec.class_name = "CRT"
                    rec.subsystem = "Core_Engine"
                elif not self.is_argon5:
                    rec.resolved_name = rec.orig_name

        # Load strings_xrefs.json
        str_idx_path = self.dump_dir / "strings_xrefs.json"
        if str_idx_path.exists():
            str_list = json.loads(str_idx_path.read_text(encoding="utf-8"))
            for s_item in str_list:
                s_val = sanitize_text_for_utf8(s_item.get("value", "")).strip()
                if not s_val:
                    continue
                s_addr_str = s_item.get("address", "")
                if s_addr_str:
                    try:
                        self.strings_by_va[parse_hex_or_dec(s_addr_str)] = s_val
                    except Exception:
                        pass
                for xref in s_item.get("xrefs", []):
                    m = re.search(r"@0x([0-9a-fA-F]+)", xref)
                    if m:
                        fn_va = int(m.group(1), 16)
                        if fn_va in self.functions and len(self.functions[fn_va].strings) < 16:
                            if s_val not in self.functions[fn_va].strings:
                                self.functions[fn_va].strings.append(s_val)

        # Load iat_callers.json
        iat_idx_path = self.dump_dir / "iat_callers.json"
        if iat_idx_path.exists():
            iat_list = json.loads(iat_idx_path.read_text(encoding="utf-8"))
            for i_item in iat_list:
                lib = i_item.get("library", "")
                fn_name = i_item.get("function", "")
                api_label = f"{lib}!{fn_name}" if lib else fn_name
                for caller in i_item.get("callers", []):
                    m = re.search(r"@0x([0-9a-fA-F]+)", caller)
                    if m:
                        fn_va = int(m.group(1), 16)
                        if fn_va in self.functions and api_label not in self.functions[fn_va].iat_apis:
                            self.functions[fn_va].iat_apis.append(api_label)

        print(
            f"[MacroDecompiler] Loaded {len(self.functions)} functions, "
            f"{len(self.singletons)} seed singletons, "
            f"{len(self.known_func_names)} known function names, "
            f"{len(self.known_globals)} known globals."
        )

    def _harvest_markdown_notes(self, md_path: Path) -> None:
        text = md_path.read_text(encoding="utf-8", errors="replace")
        # Pattern 1: Table rows `| `0x00402CB0` | `LauncherDlgProc` |`
        for m in re.finditer(r"\|\s*`0x([0-9a-fA-F]{6,16})`\s*\|\s*`([A-Za-z_][A-Za-z0-9_:]+)`\s*\|", text):
            va = int(m.group(1), 16)
            name = m.group(2).strip()
            if (va in self.functions or self.min_code_va <= va <= self.max_code_va) and name not in ("BYTE", "DWORD", "UINT", "BOOL", "INT64", "float", "int", "void"):
                self.known_func_names.setdefault(va, name)

        # Pattern 2: Inline `` `ClassName::MethodName` (`0x004xxxxx`) ``
        for m in re.finditer(r"`([A-Za-z_][A-Za-z0-9_]*::[A-Za-z0-9_]+|[A-Za-z_][A-Za-z0-9_]{3,})`\s*\(`0x([0-9a-fA-F]{6,16})`\)", text):
            name = m.group(1).strip()
            va = int(m.group(2), 16)
            if (va in self.functions or self.min_code_va <= va <= self.max_code_va) and not name.startswith("FUN_"):
                self.known_func_names.setdefault(va, name)

    def _harvest_cpp_file(self, cpp_path: Path) -> None:
        text = cpp_path.read_text(encoding="utf-8", errors="replace")
        # Function pointer assignments: `static const Fn... Name = (Fn...)0x004xxxxx;`
        for m in re.finditer(r"\b([A-Za-z_][A-Za-z0-9_]+)\s*=\s*\([^)]+\)\s*0x([0-9a-fA-F]{6,16})\s*;", text):
            name = m.group(1).strip()
            va = int(m.group(2), 16)
            if va in self.functions or self.min_code_va <= va <= self.max_code_va:
                self.known_func_names.setdefault(va, name.replace("_", "::", 1) if "_" in name else name)
        # Singleton void* const: `static void* const g_pName = (void*)0x0xxxxxxx;`
        for m in re.finditer(r"\bg_p([A-Za-z0-9_]+)\s*=\s*\(void\*\)\s*0x([0-9a-fA-F]{6,16})\s*;", text):
            cls_name = m.group(1).strip()
            va = int(m.group(2), 16)
            if va >= self.max_code_va and va not in self.singletons:
                self.singletons[va] = {
                    "name": cls_name,
                    "size": 0x1000,
                    "subsystem": "General_Utility",
                    "desc": f"Singleton harvested from {cpp_path.name}",
                }

    # -----------------------------------------------------------------------
    # Step 2: Parse Every `decompiled/FUN_*.c` (C Body + Disassembly)
    # -----------------------------------------------------------------------
    def parse_decompiled_files(self) -> None:
        print("[MacroDecompiler] Parsing decompiled .c files and analyzing x86/x64 disassembly...")
        raw_bundle_path = self.raw_cache_dir / "raw_c_bodies.json"
        cached_bodies: dict[str, dict[str, str]] = {}
        if raw_bundle_path.exists():
            try:
                cached_bodies = json.loads(raw_bundle_path.read_text(encoding="utf-8"))
            except Exception:
                cached_bodies = {}

        updated_cache = False

        for va, rec in self.functions.items():
            if not rec.file_path or not rec.file_path.exists():
                continue

            content = rec.file_path.read_text(encoding="utf-8", errors="replace")

            # Split disassembly block at the bottom (or load from disasm/FUN_*.asm if already separated)
            asm_file = self.disasm_dir / f"{rec.file_path.stem}.asm"
            disasm_match = RE_DISASM_HEADER.search(content)
            if disasm_match:
                c_part = content[: disasm_match.start()]
                rec.raw_disasm = content[disasm_match.start() :]
            else:
                c_part = RE_DISASM_MOVED_FOOTER.sub("", content)
                if asm_file.exists():
                    rec.raw_disasm = asm_file.read_text(encoding="utf-8", errors="replace")
                else:
                    rec.raw_disasm = ""

            # Strip any previous macro summary block
            c_part = RE_MACRO_BLOCK.sub("", c_part)
            c_part = RE_DISASM_MOVED_FOOTER.sub("", c_part)

            # Separate top `// ====...` header from C code
            lines = c_part.splitlines()
            hdr_lines: list[str] = []
            body_lines: list[str] = []
            in_header = True
            for line in lines:
                if in_header and (line.startswith("//") or not line.strip()):
                    hdr_lines.append(line)
                else:
                    in_header = False
                    body_lines.append(line)

            rec.raw_header = "\n".join(hdr_lines).strip()
            current_body = "\n".join(body_lines).strip()

            # Parse Callers and Callees from header
            for hline in hdr_lines:
                if hline.startswith("// Callers:"):
                    for m in re.finditer(r"@0x([0-9a-fA-F]+)", hline):
                        c_va = int(m.group(1), 16)
                        if c_va not in rec.callers:
                            rec.callers.append(c_va)
                elif hline.startswith("// Callees:"):
                    for m in re.finditer(r"@0x([0-9a-fA-F]+)", hline):
                        c_va = int(m.group(1), 16)
                        if c_va not in rec.callees:
                            rec.callees.append(c_va)

            # Use cached pristine C body if available so re-runs are 100% idempotent
            if rec.hex_id in cached_bodies:
                rec.raw_c_body = cached_bodies[rec.hex_id]["c"]
            else:
                rec.raw_c_body = current_body
                cached_bodies[rec.hex_id] = {"c": current_body}
                updated_cache = True

            # Analyze disassembly for `ECX` singletons and `this` propagation
            self._analyze_function_disassembly(rec)

            # Analyze C body for `in_ECX + offset` and `DAT_xxxxxxxx` reads/writes
            self._analyze_function_c_body(rec)

        if updated_cache:
            raw_bundle_path.write_text(json.dumps(cached_bodies), encoding="utf-8")

    def _analyze_function_disassembly(self, rec: FunctionRecord) -> None:
        if not rec.raw_disasm:
            return

        regs: dict[str, str] = {"ecx": "THIS"}
        reg_exprs: dict[str, str] = {"ecx": "this"}
        callee_saved_this: set[str] = set()
        pending_pushes: list[str] = []

        for line in rec.raw_disasm.splitlines():
            m = RE_DISASM_LINE.match(line)
            if not m:
                continue
            ins_va = int(m.group(1), 16)
            ins = m.group(3).strip()
            ins_lower = ins.lower()

            # Track `push <op>` for drift-free call-site argument recovery
            m_push = RE_PUSH_INS.match(ins)
            if m_push:
                op = m_push.group(1).strip()
                op_low = op.lower()
                # Ignore prologue register saves right at function entry
                if ins_va - rec.va <= 0x12 and op_low in ("ebp", "ebx", "esi", "edi", "ecx"):
                    continue
                if op_low in reg_exprs and reg_exprs[op_low] != op_low:
                    pending_pushes.append(f"{op}({reg_exprs[op_low]})")
                else:
                    pending_pushes.append(op)
                if len(pending_pushes) > 8:
                    pending_pushes = pending_pushes[-8:]
                continue

            # Track `mov reg, 0xImm` or `lea reg, [0xImm]`
            m_imm = RE_MOV_REG_IMM.match(ins_lower) or RE_LEA_REG_IMM.match(ins_lower)
            if m_imm:
                reg_name = m_imm.group(1)
                imm_val = int(m_imm.group(2), 16)
                reg_exprs[reg_name] = f"0x{imm_val:08x}"
                callee_saved_this.discard(reg_name)
                # Data / BSS range check (above .text and .rdata, within valid module data space)
                min_data_va = 0x005A7900 if self.is_argon5 else self.max_code_va
                if min_data_va <= imm_val <= self.max_code_va + 0x10000000:
                    regs[reg_name] = f"0x{imm_val:08x}"
                else:
                    regs.pop(reg_name, None)
                continue

            # Track `mov reg, reg2`
            m_rr = RE_MOV_REG_REG.match(ins_lower)
            if m_rr:
                dst, src = m_rr.group(1), m_rr.group(2)
                reg_exprs[dst] = reg_exprs.get(src, src)
                if src in regs:
                    regs[dst] = regs[src]
                    if regs[dst] == "THIS" and dst in ("esi", "ebx", "edi", "ebp") and (ins_va - rec.va) <= 0x40:
                        callee_saved_this.add(dst)
                else:
                    regs.pop(dst, None)
                    callee_saved_this.discard(dst)
                continue

            # Track general `mov/lea reg, expr`
            m_any = RE_MOV_REG_ANY.match(ins)
            if m_any:
                dst = m_any.group(1).lower()
                src_expr = m_any.group(2).strip()
                reg_exprs[dst] = src_expr
                callee_saved_this.discard(dst)
                m_sub = re.match(r"^\[(eax|ebx|ecx|edx|esi|edi|ebp)\s*\+\s*(0x[0-9a-fA-F]+|\d+)\]$", src_expr.lower())
                if ins_lower.startswith("lea ") and m_sub:
                    base_r = m_sub.group(1)
                    sub_off = parse_hex_or_dec(m_sub.group(2))
                    base_val = regs.get(base_r)
                    if base_val == "THIS":
                        regs[dst] = f"THIS+0x{sub_off:x}"
                    elif base_val and base_val.startswith("0x"):
                        regs[dst] = f"0x{int(base_val, 16) + sub_off:08x}"
                    else:
                        regs.pop(dst, None)
                else:
                    regs.pop(dst, None)
                continue

            # Track direct `call 0xTarget` / `jmp 0xTarget`
            m_call = RE_CALL_DIRECT.match(ins_lower)
            if m_call:
                target_va = int(m_call.group(1), 16)
                ecx_desc = reg_exprs.get("ecx", "?")
                if target_va in self.functions and target_va != rec.va:
                    ecx_val = regs.get("ecx")
                    if ecx_val == "THIS":
                        self.this_passthrough_edges[rec.va].add(target_va)
                    elif ecx_val and ecx_val.startswith("THIS+0x"):
                        sub_off = int(ecx_val.split("+0x")[1], 16)
                        self.this_subobject_edges[rec.va].append((target_va, sub_off))
                    elif ecx_val and ecx_val.startswith("0x"):
                        singleton_va = int(ecx_val, 16)
                        self.direct_ecx_calls[target_va][singleton_va] += 1
                if ins_lower.startswith("call") and target_va != 0x0054656C and target_va != 0x00546CB7:
                    rec.call_sites.append((ins_va, target_va, None, ecx_desc, list(pending_pushes[-6:])))
                pending_pushes.clear()
                # EAX, ECX, EDX are caller-saved in x86 stdcall/thiscall
                regs.pop("eax", None)
                regs.pop("ecx", None)
                regs.pop("edx", None)
                reg_exprs.pop("eax", None)
                reg_exprs.pop("ecx", None)
                reg_exprs.pop("edx", None)
                continue

            # Track indirect vtable `call dword ptr [reg + 0xOffset]`
            m_icall = RE_CALL_INDIRECT.match(ins_lower)
            if m_icall:
                base_reg = m_icall.group(1).lower()
                off_val = parse_hex_or_dec(m_icall.group(2)) if m_icall.group(2) else 0
                ecx_desc = reg_exprs.get("ecx", "?")
                rec.call_sites.append((ins_va, None, (base_reg, off_val), ecx_desc, list(pending_pushes[-6:])))
                pending_pushes.clear()
                regs.pop("eax", None)
                regs.pop("ecx", None)
                regs.pop("edx", None)
                reg_exprs.pop("eax", None)
                reg_exprs.pop("ecx", None)
                reg_exprs.pop("edx", None)
                continue

            # Clear pending pushes on branch / return instructions
            if ins_lower.startswith(("j", "ret", "leave")):
                pending_pushes.clear()

            # Clobber destination register on other instructions (`xor ecx, ecx`, `pop esi`, `add ecx, ...`)
            # Note: Do NOT clobber `callee_saved_this` on `pop <r>` because early-return epilogues
            # in the middle of a function pop callee-saved registers before `ret`/`jmp`, while subsequent
            # basic blocks still hold `THIS` in that register.
            for r in ("eax", "ebx", "ecx", "edx", "esi", "edi", "ebp"):
                if ins_lower.startswith(f"pop {r}") and r in callee_saved_this:
                    continue
                if ins_lower.startswith((f"xor {r}", f"sub {r}", f"pop {r}", f"add {r},")):
                    regs.pop(r, None)
                    callee_saved_this.discard(r)
                    reg_exprs[r] = "0" if ins_lower.startswith(f"xor {r}, {r}") else r

    def _analyze_function_c_body(self, rec: FunctionRecord) -> None:
        c_code = rec.raw_c_body
        if not c_code:
            return

        for line in c_code.splitlines():
            stripped = line.strip()
            if not stripped or stripped.startswith("//"):
                continue

            # 1. Any struct field `*(type *)(var + offset)` (including `in_ECX`)
            for m in RE_ANY_STRUCT_FIELD.finditer(stripped):
                ptr_type = m.group(2).replace(" ", "")
                val_type = ptr_type[:-1] if ptr_type.endswith("*") else ptr_type
                var_name = m.group(3)
                offset = parse_hex_or_dec(m.group(4))

                # Ignore stack-frame pseudo-variables (`&stack0x...`) or huge non-struct offsets
                if var_name.startswith("stack0x") or offset > 0x200000:
                    continue

                end_pos = m.end(1)
                tail = stripped[end_pos:].lstrip()
                is_write = bool(tail.startswith("=") and not tail.startswith("=="))

                if var_name == "in_ECX":
                    if is_write:
                        rec.ecx_writes[offset].add(val_type)
                    else:
                        rec.ecx_reads[offset].add(val_type)
                else:
                    if is_write:
                        rec.struct_writes[offset].add(val_type)
                    else:
                        rec.struct_reads[offset].add(val_type)

                g_entry = self.global_offset_xrefs[offset]
                g_entry["types"].add(val_type)
                g_entry["vars"].add(var_name)
                if is_write:
                    g_entry["writers"].add(rec.va)
                else:
                    g_entry["readers"].add(rec.va)

            # 2. Direct `in_ECX` array/deref `*in_ECX` (offset 0)
            if "*in_ECX" in stripped:
                if re.search(r"\*in_ECX\s*=(?!=)", stripped):
                    rec.ecx_writes[0].add("undefined4")
                    self.global_offset_xrefs[0]["writers"].add(rec.va)
                else:
                    rec.ecx_reads[0].add("undefined4")
                    self.global_offset_xrefs[0]["readers"].add(rec.va)

            # 3. `DAT_xxxxxxxx` reads & writes
            for m in RE_DAT_TOKEN.finditer(stripped):
                dat_va = int(m.group(1), 16)
                end_pos = m.end(0)
                tail = stripped[end_pos:].lstrip()
                is_write = bool(tail.startswith("=") and not tail.startswith("=="))
                if is_write:
                    rec.dat_writes.add(dat_va)
                    self.dat_writers[dat_va].add(rec.va)
                else:
                    rec.dat_reads.add(dat_va)
                    self.dat_readers[dat_va].add(rec.va)

                if rec.strings and len(self.dat_context_strings[dat_va]) < 5:
                    for s in rec.strings[:2]:
                        if s not in self.dat_context_strings[dat_va]:
                            self.dat_context_strings[dat_va].append(s)

    # -----------------------------------------------------------------------
    # Step 3: Class / Singleton Propagation & Struct Field Unification
    # -----------------------------------------------------------------------
    def propagate_classes_and_subsystems(self) -> None:
        print("[MacroDecompiler] Propagating C++ `this` pointers, singletons, and subsystems...")

        # 1. Assign singletons from explicit known function names (`ClassName::Method`)
        name_to_singleton: dict[str, int] = {}
        for s_va, s_info in self.singletons.items():
            name_to_singleton[s_info["name"]] = s_va

        for va, rec in self.functions.items():
            if rec.resolved_name and "::" in rec.resolved_name:
                cls_prefix = rec.resolved_name.split("::", 1)[0]
                rec.class_name = cls_prefix
                if cls_prefix in name_to_singleton:
                    rec.this_singleton = name_to_singleton[cls_prefix]

        # 2. Assign singletons from direct `mov ecx, 0xSingleton; call FUN_xxx`
        engine_code_limit = self.get_engine_limit()
        singleton_method_counts: collections.Counter[int] = collections.Counter()
        for target_va, counter in self.direct_ecx_calls.items():
            if self._has_middleware_bounds() and target_va >= engine_code_limit:
                continue
            best_s_va, count = counter.most_common(1)[0]
            singleton_method_counts[best_s_va] += 1
            rec = self.functions[target_va]
            if rec.this_singleton is None:
                rec.this_singleton = best_s_va

        # Register newly discovered singletons that have >= 2 methods called with that ECX
        for s_va, fn_count in singleton_method_counts.items():
            if s_va not in self.singletons and fn_count >= 2:
                # Check if s_va falls inside an already-known singleton
                owner = self._find_containing_singleton(s_va)
                if owner is None:
                    cls_name = f"CClass_{s_va:08x}"
                    self.singletons[s_va] = {
                        "name": cls_name,
                        "size": 0x800,
                        "subsystem": "General_Utility",
                        "desc": f"Auto-discovered C++ Singleton (`ECX = 0x{s_va:08x}`, {fn_count} direct methods)",
                    }

        # 2b. Fingerprint dynamic C++ classes (`ESkinMesh`, `SceneObj`, `CItem`, `CPostac`) by distinctive `in_ECX` offsets
        #     and known Argon 5 `.obj` translation-unit address ranges for pool/dynamic classes.
        argon5_tu_ranges: list[tuple[int, int, str, str]] = [
            (0x00419300, 0x0041EA00, "CSceneLoader", "Scene_Renderer"),
            (0x00460F50, 0x00462260, "EMesh", "Scene_Renderer"),
            (0x0047A000, 0x0047D600, "CPhysics", "Physics_Collision"),
            (0x00480B00, 0x00483B80, "CGeomIntersect", "Physics_Collision"),
            (0x00484200, 0x00487DF0, "CGrassEngine", "Scene_Renderer"),
            (0x00491660, 0x00492660, "CHelicopter", "AI_NPCs"),
            (0x00492670, 0x00499120, "CPostac", "AI_NPCs"),
            (0x00499120, 0x004AC1E0, "CBotMgr", "AI_NPCs"),
            (0x004B9800, 0x004BE500, "ETexture", "Scene_Renderer"),
            (0x004CC800, 0x004D2FA0, "ESkinMesh", "Scene_Renderer"),
            (0x004D2FA0, 0x004D7120, "CSkinnedMesh", "Scene_Renderer"),
            (0x004DFC00, 0x004E0010, "CSoundWave", "Audio_Input_IO"),
            (0x004E0010, 0x004E18E0, "ESpriteMgr", "Scene_Renderer"),
        ]
        for va, rec in self.functions.items():
            if rec.class_name or rec.this_singleton is not None:
                continue
            ecx_offs = set(rec.ecx_reads.keys()) | set(rec.ecx_writes.keys())
            # Check distinctive ESkinMesh offsets (0x40F8..0x45D0)
            if ecx_offs & {0x40F8, 0x40FC, 0x4100, 0x4480, 0x4484, 0x4488, 0x448C, 0x4490, 0x4494, 0x454C, 0x4588, 0x4590}:
                rec.class_name = "ESkinMesh"
                rec.subsystem = "Scene_Renderer"
                continue
            if self.is_argon5:
                for lo, hi, tu_cls, tu_sub in argon5_tu_ranges:
                    if lo <= va < hi:
                        rec.class_name = tu_cls
                        rec.subsystem = tu_sub
                        if tu_cls in name_to_singleton and "in_ECX" in rec.raw_c_body:
                            rec.this_singleton = name_to_singleton[tu_cls]
                        break

        # 3. Propagate `this_singleton` AND dynamic `class_name` across `THIS -> THIS` and `THIS + sub_off` call edges!
        changed = True
        iterations = 0
        while changed and iterations < 14:
            changed = False
            iterations += 1
            for caller_va, targets in self.this_passthrough_edges.items():
                if self.is_argon5 and caller_va >= engine_code_limit:
                    continue
                caller_rec = self.functions.get(caller_va)
                if not caller_rec:
                    continue
                for target_va in targets:
                    if self.is_argon5 and target_va >= engine_code_limit:
                        continue
                    target_rec = self.functions.get(target_va)
                    if not target_rec:
                        continue
                    uses_this = (
                        "in_ECX" in target_rec.raw_c_body
                        or target_va in self.this_passthrough_edges
                        or target_va in self.this_subobject_edges
                        or target_rec.cconv == "__thiscall"
                    )
                    if not uses_this:
                        continue
                    # Forward propagation (Caller -> Target)
                    if caller_rec.this_singleton is not None and target_rec.this_singleton is None:
                        target_rec.this_singleton = caller_rec.this_singleton
                        changed = True
                    if caller_rec.class_name and not target_rec.class_name and target_rec.this_singleton is None:
                        target_rec.class_name = caller_rec.class_name
                        changed = True
                    # Reverse propagation for dynamic classes & singletons when Caller passes `in_ECX` directly to Target
                    if (
                        not caller_rec.class_name
                        and caller_rec.this_singleton is None
                        and ("in_ECX" in caller_rec.raw_c_body or caller_rec.cconv == "__thiscall" or caller_va in self.this_passthrough_edges)
                    ):
                        if target_rec.this_singleton is not None:
                            caller_rec.this_singleton = target_rec.this_singleton
                            changed = True
                        elif target_rec.class_name:
                            caller_rec.class_name = target_rec.class_name
                            changed = True

            # Also propagate subobject edges `lea ecx, [this + sub_off]; call target_va`
            for caller_va, sub_edges in self.this_subobject_edges.items():
                if self.is_argon5 and caller_va >= engine_code_limit:
                    continue
                caller_rec = self.functions.get(caller_va)
                if not caller_rec or caller_rec.this_singleton is None:
                    continue
                base_s_va = caller_rec.this_singleton
                base_s_size = self.singletons.get(base_s_va, {}).get("size", 0x800)
                for target_va, sub_off in sub_edges:
                    if self.is_argon5 and target_va >= engine_code_limit:
                        continue
                    target_rec = self.functions.get(target_va)
                    if not target_rec or target_rec.this_singleton is not None or target_rec.class_name:
                        continue
                    sub_va = base_s_va + sub_off
                    if sub_va in self.singletons:
                        target_rec.this_singleton = sub_va
                        changed = True
                    elif 0 <= sub_off < base_s_size:
                        target_rec.this_singleton = base_s_va
                        changed = True

        # 3b. Auto-name any `CClass_xxxxxxxx` singletons from bound method prefixes or string clues
        for s_va, s_info in self.singletons.items():
            if not s_info["name"].startswith("CClass_"):
                continue
            bound_recs = [r for r in self.functions.values() if r.this_singleton == s_va]
            # Check if any bound method already has a known `ClassName::Method` name
            inferred_cls = None
            for r in bound_recs:
                if r.resolved_name and "::" in r.resolved_name:
                    cand = r.resolved_name.split("::", 1)[0]
                    if not cand.startswith("CClass_"):
                        inferred_cls = cand
                        break
            if not inferred_cls:
                all_strs = " ".join(s.lower() for r in bound_recs for s in r.strings)
                for kw, auto_cls in (
                    ("hdr", "CPostProcessHDR"),
                    ("shader", "CShaderMgr"),
                    ("dialog", "CDialogueMgr"),
                    ("quest", "CQuestSystem"),
                    ("grass", "CGrassMgr"),
                    ("bezier", "CBezierMgr"),
                    ("opady", "CWeatherMgr"),
                    ("weather", "CWeatherMgr"),
                    ("credit", "CCreditsMgr"),
                    ("laser", "CLaserMgr"),
                    ("skinmesh", "CSkinMeshMgr"),
                    ("faces.txt", "CFontMgr"),
                ):
                    if kw in all_strs:
                        inferred_cls = f"{auto_cls}_{s_va:08x}"
                        break
            if inferred_cls:
                s_info["name"] = inferred_cls

        # 4. Set initial `rec.class_name` from `rec.this_singleton` / `rec.resolved_name`
        cls_to_singleton: dict[str, int] = {
            s_info["name"]: s_va for s_va, s_info in self.singletons.items()
        }
        for va, rec in self.functions.items():
            if rec.this_singleton is not None and rec.this_singleton in self.singletons:
                s_info = self.singletons[rec.this_singleton]
                rec.class_name = s_info["name"]
                if s_info.get("subsystem") and s_info["subsystem"] != "General_Utility":
                    rec.subsystem = s_info["subsystem"]
            elif rec.resolved_name and "::" in rec.resolved_name:
                rec.class_name = rec.resolved_name.split("::", 1)[0]

        # 4a. Static Singleton Global (`DAT_<SingletonBase + Offset>`) Ownership
        engine_code_limit = self.get_engine_limit()
        for va, rec in self.functions.items():
            if va >= engine_code_limit or rec.class_name:
                continue
            s_scores: collections.Counter[int] = collections.Counter()
            for dat_va in rec.dat_writes:
                if dat_va in (0x006B26B4, 0x04CD54AC):
                    continue
                owner = self._find_containing_singleton(dat_va)
                if owner is not None:
                    s_scores[owner] += 3
            for dat_va in rec.dat_reads:
                if dat_va in (0x006B26B4, 0x04CD54AC):
                    continue
                owner = self._find_containing_singleton(dat_va)
                if owner is not None:
                    # Downweight ubiquitous game-state / cvar reads if another singleton is present
                    s_scores[owner] += 1 if owner in (0x04CD5358, 0x061B9600) else 2
            if s_scores:
                # Prefer specific singletons over ubiquitous EGame/CGameVarMgr when tied
                best_s = max(
                    s_scores.keys(),
                    key=lambda k: (s_scores[k], 0 if k in (0x04CD5358, 0x061B9600) else 1),
                )
                if s_scores[best_s] >= 2:
                    rec.class_name = self.singletons[best_s]["name"]
                    if "in_ECX" in rec.raw_c_body or rec.cconv == "__thiscall":
                        rec.this_singleton = best_s

        # 4b. Iterative Caller/Callee Dominance & Linker `.obj` Translation-Unit Sandwich Inference
        sorted_engine_vas = [va for va in sorted(self.functions.keys()) if va < engine_code_limit]
        for _pass in range(6):
            any_assigned = False
            # (i) Caller & local Callee dominance
            for va in sorted_engine_vas:
                rec = self.functions[va]
                if rec.class_name:
                    continue
                local_caller_classes: collections.Counter[str] = collections.Counter()
                all_caller_classes: collections.Counter[str] = collections.Counter()
                for c_va in rec.callers:
                    if c_va == va or c_va >= engine_code_limit:
                        continue
                    c_rec = self.functions.get(c_va)
                    if c_rec and c_rec.class_name:
                        all_caller_classes[c_rec.class_name] += 1
                        if abs(c_va - va) <= 0x6000:
                            local_caller_classes[c_rec.class_name] += 1

                chosen_cls: str | None = None
                if local_caller_classes:
                    top_cls, top_cnt = local_caller_classes.most_common(1)[0]
                    if top_cnt / sum(local_caller_classes.values()) >= 0.75:
                        chosen_cls = top_cls
                if not chosen_cls and all_caller_classes:
                    top_cls, top_cnt = all_caller_classes.most_common(1)[0]
                    total_c = sum(all_caller_classes.values())
                    if len(all_caller_classes) == 1 or (total_c >= 3 and top_cnt / total_c >= 0.80):
                        chosen_cls = top_cls
                if not chosen_cls:
                    local_callee_classes: collections.Counter[str] = collections.Counter()
                    for t_va in rec.callees:
                        if t_va == va or t_va >= engine_code_limit:
                            continue
                        t_rec = self.functions.get(t_va)
                        if t_rec and t_rec.class_name and abs(t_va - va) <= 0x4000:
                            local_callee_classes[t_rec.class_name] += 1
                    if local_callee_classes:
                        top_cls, top_cnt = local_callee_classes.most_common(1)[0]
                        if top_cnt / sum(local_callee_classes.values()) >= 0.75:
                            chosen_cls = top_cls

                if chosen_cls:
                    rec.class_name = chosen_cls
                    any_assigned = True

            # (ii) Linker `.obj` translation-unit sandwich inference
            for i, va in enumerate(sorted_engine_vas):
                rec = self.functions[va]
                if rec.class_name:
                    continue
                left_rec: FunctionRecord | None = None
                for j in range(i - 1, -1, -1):
                    cand = self.functions[sorted_engine_vas[j]]
                    if cand.class_name:
                        left_rec = cand
                        break
                right_rec: FunctionRecord | None = None
                for j in range(i + 1, len(sorted_engine_vas)):
                    cand = self.functions[sorted_engine_vas[j]]
                    if cand.class_name:
                        right_rec = cand
                        break
                if (
                    left_rec
                    and right_rec
                    and left_rec.class_name == right_rec.class_name
                    and (right_rec.va - left_rec.va) <= 0x8000
                ):
                    rec.class_name = left_rec.class_name
                    any_assigned = True

            if not any_assigned:
                break

        # 4c. Resolve remaining `.obj` boundary functions to their nearest neighbor in `.text`
        for i, va in enumerate(sorted_engine_vas):
            rec = self.functions[va]
            if rec.class_name:
                continue
            left_rec = None
            for j in range(i - 1, -1, -1):
                cand = self.functions[sorted_engine_vas[j]]
                if cand.class_name:
                    left_rec = cand
                    break
            right_rec = None
            for j in range(i + 1, len(sorted_engine_vas)):
                cand = self.functions[sorted_engine_vas[j]]
                if cand.class_name:
                    right_rec = cand
                    break
            if left_rec and right_rec:
                dist_left = max(0, va - (left_rec.va + left_rec.size))
                dist_right = max(0, right_rec.va - (va + rec.size))
                if min(dist_left, dist_right) <= 0x1000:
                    rec.class_name = left_rec.class_name if dist_left <= dist_right else right_rec.class_name
            elif left_rec and (va - (left_rec.va + left_rec.size)) <= 0x1000:
                rec.class_name = left_rec.class_name
            elif right_rec and (right_rec.va - (va + rec.size)) <= 0x1000:
                rec.class_name = right_rec.class_name

        # 4d. Synchronize `this_singleton`, `subsystem`, and record `in_ECX + offset` into `self.class_fields[cls_name]`
        for va, rec in self.functions.items():
            if rec.class_name and rec.this_singleton is None and rec.class_name in cls_to_singleton:
                if "in_ECX" in rec.raw_c_body or rec.cconv == "__thiscall":
                    rec.this_singleton = cls_to_singleton[rec.class_name]
            if rec.class_name and rec.subsystem == "General_Utility" and rec.class_name in cls_to_singleton:
                s_sub = self.singletons[cls_to_singleton[rec.class_name]].get("subsystem", "General_Utility")
                if s_sub != "General_Utility":
                    rec.subsystem = s_sub

            # Record `in_ECX + offset` into `self.class_fields[cls_name]`
            if rec.class_name:
                s_base = rec.this_singleton
                for off, types in rec.ecx_writes.items():
                    entry = self.class_fields[rec.class_name][off]
                    entry["types"].update(types)
                    entry["writers"].add(va)
                    if s_base:
                        entry["global_va"] = s_base + off
                for off, types in rec.ecx_reads.items():
                    entry = self.class_fields[rec.class_name][off]
                    entry["types"].update(types)
                    entry["readers"].add(va)
                    if s_base:
                        entry["global_va"] = s_base + off

        # 5. Unify static `DAT_<SingletonBase + Offset>` accesses with class struct fields!
        all_dats = set(self.dat_writers.keys()) | set(self.dat_readers.keys())
        for dat_va in all_dats:
            owner_va = self._find_containing_singleton(dat_va)
            if owner_va is not None:
                s_info = self.singletons[owner_va]
                cls_name = s_info["name"]
                off = dat_va - owner_va
                entry = self.class_fields[cls_name][off]
                entry["global_va"] = dat_va
                entry["writers"].update(self.dat_writers.get(dat_va, set()))
                entry["readers"].update(self.dat_readers.get(dat_va, set()))

                # Also auto-name `known_globals[dat_va]` from `struct_fields` if known!
                if off in self.struct_fields.get(cls_name, {}):
                    _, f_name, _ = self.struct_fields[cls_name][off]
                    self.known_globals.setdefault(dat_va, f"g_{cls_name}_{f_name}")
                elif dat_va not in self.known_globals:
                    self.known_globals[dat_va] = f"g_{cls_name}_off_{off:X}"

        # 5b. Build unambiguous struct field offset table (`>= 0x40`) and link non-ECX pointer accesses
        # to dynamic structs (`SceneObj`, `ESkinMesh`, `CItem`, etc.) so `reconstructed_structs.h` has complete XREFs!
        offset_owners: dict[int, list[tuple[str, str]]] = collections.defaultdict(list)
        for cls_name, fields_map in self.struct_fields.items():
            for off, (_, f_name, _) in fields_map.items():
                if off >= 0x40:
                    offset_owners[off].append((cls_name, f_name))
        for cls_name, disc_map in self.class_fields.items():
            if cls_name in ("ESkinMesh", "SceneObj", "CItem", "CPostac"):
                for off in disc_map.keys():
                    if off >= 0x100 and not any(c == cls_name for c, _ in offset_owners[off]):
                        offset_owners[off].append((cls_name, f"unk_0x{off:X}"))

        for off, owners in offset_owners.items():
            if len(owners) == 1:
                cls_name, f_name = owners[0]
                self.unambiguous_field_offsets[off] = (cls_name, f_name)
                if off in self.global_offset_xrefs:
                    g_xref = self.global_offset_xrefs[off]
                    c_entry = self.class_fields[cls_name][off]
                    c_entry["types"].update(g_xref["types"])
                    c_entry["writers"].update(g_xref["writers"])
                    c_entry["readers"].update(g_xref["readers"])

        # 5c. Layer 3 Semantic Struct Field & Lifecycle Role Inference
        self._infer_layer3_struct_fields_and_roles()

        # 6. Classify subsystems and synthesize descriptive names for unnamed functions
        for va, rec in self.functions.items():
            if rec.subsystem == "General_Utility":
                rec.subsystem = self._infer_subsystem(rec)
            if not rec.resolved_name:
                rec.resolved_name = self._synthesize_function_name(rec)
        # Second pass for wrapper functions whose callees were just named in Pass 1
        for va, rec in self.functions.items():
            if rec.resolved_name and "::Dispatch_" in rec.resolved_name and rec.callees:
                for c_va in rec.callees:
                    c_rec = self.functions.get(c_va)
                    if c_rec and c_rec.resolved_name and "::" in c_rec.resolved_name and "::Dispatch_" not in c_rec.resolved_name:
                        callee_short = c_rec.resolved_name.split("::", 1)[1].split("_00")[0][:20]
                        if callee_short and not callee_short.startswith("fn_"):
                            rec.resolved_name = f"{rec.class_name}::Call_{callee_short}_{rec.hex_id}"
                            break

        # 6b. Automatic Tier C Zero-Token Promotion for deterministic ABI stubs & verified-field getters/setters
        self._promote_deterministic_tier_c_functions()

    def _promote_deterministic_tier_c_functions(self) -> None:
        engine_limit = self.get_engine_limit()
        auto_placeholder_prefixes = (
            "unk_0x", "field_0x",
            "m_dwField_", "m_fVal_", "m_dwState_", "m_bFlag_", "m_u8Val_",
            "m_u16Val_", "m_pBuffer_", "m_pTexture_", "m_pVB_", "m_pIB_",
            "m_pEffect_", "m_pComObj_", "m_vVec_", "m_fTimer_", "m_nCount_",
        )

        def _is_verified_global(g_name: str) -> bool:
            if not g_name or "_off_" in g_name or g_name.startswith("DAT_"):
                return False
            return not any(p in g_name for p in auto_placeholder_prefixes)

        promoted = 0
        # Two passes so 1-line thunks to newly promoted getters/ctors also promote cleanly
        for _ in range(2):
            for va, rec in sorted(self.functions.items()):
                if va >= engine_limit or va in self.known_func_names or not rec.class_name:
                    continue
                cls = rec.class_name
                c_body = rec.raw_c_body or ""
                ver_fields = self.verified_struct_fields.get(cls, {})

                # 1. Genuine Ghidra FID symbols inside engine range (e.g. vector_constructor_iterator)
                if not rec.orig_name.startswith("FUN_"):
                    clean_g = re.sub(r"[^A-Za-z0-9_]", "_", rec.orig_name).strip("_")
                    if clean_g:
                        new_name = f"{cls}::{clean_g}"
                        self.known_func_names[va] = new_name
                        rec.resolved_name = new_name
                        promoted += 1
                        continue

                # 2. Deterministic ABI / CRT lifecycle methods (Ctor, Dtor, ScalarDeletingDtor, StaticInit, AtexitDtor, InitFields, RetStub)
                rn = rec.resolved_name or ""
                for role_tag, clean_role in (
                    ("::StaticInit_RegisterAtexit_", "StaticInit_RegisterAtexit"),
                    ("::StaticAtexitDtor_", "StaticAtexitDtor"),
                    ("::StaticInit_", "StaticInit"),
                    ("::ScalarDeletingDtor_", "ScalarDeletingDtor"),
                    ("::Ctor_", "Ctor"),
                    ("::Dtor_", "Dtor"),
                    ("::InitFields_", "InitFields"),
                    ("::RetStub_", "NoOpStub"),
                ):
                    if role_tag in rn:
                        new_name = f"{cls}::{clean_role}"
                        self.known_func_names[va] = new_name
                        rec.resolved_name = new_name
                        promoted += 1
                        break
                if va in self.known_func_names:
                    continue

                # 3. Pure leaf Getters & Setters (`<= 64B`, 0 callees) touching a VERIFIED struct field or VERIFIED global
                if rec.size <= 64 and len(rec.callees) == 0:
                    if len(rec.ecx_reads) == 1 and len(rec.ecx_writes) == 0 and "return " in c_body:
                        off = next(iter(rec.ecx_reads.keys()))
                        if off in ver_fields:
                            new_name = f"{cls}::Get_{ver_fields[off][1]}"
                            self.known_func_names[va] = new_name
                            rec.resolved_name = new_name
                            promoted += 1
                            continue
                    if len(rec.ecx_writes) == 1 and len(rec.ecx_reads) == 0:
                        off = next(iter(rec.ecx_writes.keys()))
                        if off in ver_fields:
                            new_name = f"{cls}::Set_{ver_fields[off][1]}"
                            self.known_func_names[va] = new_name
                            rec.resolved_name = new_name
                            promoted += 1
                            continue
                    if len(rec.ecx_reads) == 0 and len(rec.ecx_writes) == 0:
                        if len(rec.dat_reads) == 1 and len(rec.dat_writes) == 0 and "return " in c_body:
                            d_va = next(iter(rec.dat_reads))
                            g_name = self.known_globals.get(d_va, "")
                            if _is_verified_global(g_name):
                                short_g = g_name.replace(f"g_{cls}_", "").replace("g_", "")
                                new_name = f"{cls}::Get_{short_g}"
                                self.known_func_names[va] = new_name
                                rec.resolved_name = new_name
                                promoted += 1
                                continue
                        if len(rec.dat_writes) == 1 and len(rec.dat_reads) == 0:
                            d_va = next(iter(rec.dat_writes))
                            g_name = self.known_globals.get(d_va, "")
                            if _is_verified_global(g_name):
                                short_g = g_name.replace(f"g_{cls}_", "").replace("g_", "")
                                new_name = f"{cls}::Set_{short_g}"
                                self.known_func_names[va] = new_name
                                rec.resolved_name = new_name
                                promoted += 1
                                continue

                # 4. Pure 1-call forwarding thunks (`<= 48B`) calling an already-verified method or CRT function
                if rec.size <= 48 and len(rec.callees) == 1 and not rec.ecx_writes and not rec.dat_writes:
                    target_va = rec.callees[0]
                    target_rec = self.functions.get(target_va)
                    if target_va in self.known_func_names or (target_rec and target_rec.class_name == "CRT" and not target_rec.orig_name.startswith("FUN_")):
                        t_name = self.known_func_names.get(target_va) or (target_rec.resolved_name if target_rec else "")
                        t_short = t_name.split("::")[-1]
                        if t_short and not t_short.startswith(("fn_", "FUN_", "Thunk_")):
                            new_name = f"{cls}::Thunk_{t_short}"
                            self.known_func_names[va] = new_name
                            rec.resolved_name = new_name
                            promoted += 1
        if promoted:
            print(f"[MacroDecompiler] Auto-promoted {promoted} deterministic Tier-C methods/stubs into verified symbols!")

    def _infer_layer3_struct_fields_and_roles(self) -> None:
        # 1. Auto-discover semantic field names for `self.class_fields` entries not yet in `self.struct_fields`
        for cls_name, offsets_map in self.class_fields.items():
            known_cls_fields = self.struct_fields[cls_name]
            all_cls_offs = set(offsets_map.keys())
            for off, info in sorted(offsets_map.items()):
                if off in known_cls_fields:
                    continue
                types_set = info["types"]
                g_va = info.get("global_va")
                writers = info["writers"]
                readers = info["readers"]

                # Vtable pointer at +0x0
                if off == 0 and writers:
                    for w_va in writers:
                        w_rec = self.functions.get(w_va)
                        if w_rec and re.search(r"\*in_ECX\s*=\s*0x005[5-9a-fA-F]", w_rec.raw_c_body):
                            known_cls_fields[off] = ("void**", "m_pVtable", "Auto-detected C++ vtable pointer")
                            break
                    if off in known_cls_fields:
                        continue

                # Gather snippet lines touching this offset or its global_va
                off_patterns = [f"+ 0x{off:x})", f"+ {off})"]
                if g_va:
                    off_patterns.append(f"DAT_{g_va:08x}")
                touch_lines: list[str] = []
                for fn_va in list(writers)[:8] + list(readers)[:8]:
                    f_rec = self.functions.get(fn_va)
                    if not f_rec or not f_rec.raw_c_body:
                        continue
                    for ln in f_rec.raw_c_body.splitlines():
                        if any(p in ln for p in off_patterns):
                            touch_lines.append(ln)
                joined_touch = "\n".join(touch_lines)

                inferred_field: tuple[str, str, str] | None = None
                if "+ 0x104)" in joined_touch or "D3DXCreateTexture" in joined_touch:
                    inferred_field = ("void*", f"unk_0x{off:X}", "Auto-detected D3D9 texture / material handle")
                elif "+ 0x190)" in joined_touch or "+ 0x68)" in joined_touch:
                    inferred_field = ("void*", f"unk_0x{off:X}", "Auto-detected D3D9 VertexBuffer pointer")
                elif "+ 0x1a0)" in joined_touch or "+ 0x1A0)" in joined_touch or "+ 0x6c)" in joined_touch or "+ 0x6C)" in joined_touch:
                    inferred_field = ("void*", f"unk_0x{off:X}", "Auto-detected D3D9 IndexBuffer pointer")
                elif "+ 0x15c)" in joined_touch or "+ 0x15C)" in joined_touch or "+ 0x158)" in joined_touch:
                    inferred_field = ("void*", f"unk_0x{off:X}", "Auto-detected D3D9 VertexDeclaration pointer")
                elif any(x in joined_touch for x in ("+ 0x98)", "+ 0xfc)", "+ 0xFC)", "+ 0x100)", "D3DXCreateEffect")):
                    inferred_field = ("void*", f"unk_0x{off:X}", "Auto-detected ID3DXEffect shader instance")
                elif "+ 0x8)" in joined_touch and "**(code **)" in joined_touch:
                    inferred_field = ("void*", f"unk_0x{off:X}", "Auto-detected COM interface pointer")
                elif "04cd54ac" in joined_touch.lower():
                    inferred_field = ("float", f"unk_0x{off:X}", "Auto-detected delta-time timer / accumulator")
                elif any(k in joined_touch for k in ("_malloc", "_calloc", "operator_new", "_free", "004ee99e")):
                    inferred_field = ("void*", f"unk_0x{off:X}", "Auto-detected heap buffer / array pointer")
                elif "float" in types_set:
                    # Check 3-component vector pattern (off, off+4, off+8 all floats)
                    if (
                        (off + 4) in all_cls_offs
                        and (off + 8) in all_cls_offs
                        and (off - 4) not in all_cls_offs
                        and "float" in offsets_map[off + 4]["types"]
                        and "float" in offsets_map[off + 8]["types"]
                    ):
                        known_cls_fields[off] = ("float", f"unk_0x{off:X}", "Auto-detected 3D vector X")
                        if (off + 4) not in known_cls_fields:
                            known_cls_fields[off + 4] = ("float", f"unk_0x{off + 4:X}", "Auto-detected 3D vector Y")
                        if (off + 8) not in known_cls_fields:
                            known_cls_fields[off + 8] = ("float", f"unk_0x{off + 8:X}", "Auto-detected 3D vector Z")
                        continue
                    inferred_field = ("float", f"unk_0x{off:X}", "Auto-detected float member")
                elif types_set <= {"byte", "char", "undefined", "undefined1"} and types_set:
                    if any(x in joined_touch for x in ("== '\\0'", "!= '\\0'", "= 0;", "= 1;", "== 0", "!= 0")):
                        inferred_field = ("uint8_t", f"unk_0x{off:X}", "Auto-detected boolean flag")
                    else:
                        inferred_field = ("uint8_t", f"unk_0x{off:X}", "Auto-detected byte member")
                elif types_set <= {"short", "ushort", "undefined2"} and types_set:
                    inferred_field = ("uint16_t", f"unk_0x{off:X}", "Auto-detected 16-bit member")
                else:
                    if "< " in joined_touch and ("for (" in joined_touch or "while (" in joined_touch):
                        inferred_field = ("int", f"unk_0x{off:X}", "Auto-detected count / bound member")
                    elif writers and not readers:
                        inferred_field = ("uint32_t", f"unk_0x{off:X}", "Auto-detected state / config member")
                    else:
                        inferred_field = ("uint32_t", f"unk_0x{off:X}", "Auto-detected 32-bit member")

                if inferred_field:
                    known_cls_fields[off] = inferred_field
                    if g_va and (g_va not in self.known_globals or "_off_" in self.known_globals[g_va]):
                        self.known_globals[g_va] = f"g_{cls_name}_{inferred_field[1]}"

        # 2. Propagate 2-hop lifecycle roles from known root entry points for Layer 3 method naming
        self.func_lifecycle_role: dict[int, str] = {}
        role_seeds: dict[str, list[int]] = {
            "Serialize": [0x004CBE70, 0x004CB648],  # CSaveMgr::SaveGame, CSaveMgr::LoadGame
            "Load": [0x004EB4C2, 0x004316C3, 0x0048CC2E, 0x004A79F2],  # LoadLevelFile, EScene::Load, CPlayer::Load, CBotMgr::Load
            "Render": [0x00475462, 0x0045CFDA, 0x0045DCAA, 0x0045AFFB, 0x004DC832],  # CHud::Render, CMenu::Render*, RenderCable
            "Raycast": [0x00450D1C, 0x0045005E, 0x00413ED2],  # EIntersectSegment::CastRay, RaycastObject, CCollisionMgr::AddObject
            "Update": [0x004598D7, 0x0043A447, 0x00490872, 0x004AB868, 0x0040FD6A, 0x00412AEB],  # EGame/EScene/CPlayerBase/CBotMgr/CWeaponMgr::Update
        }
        for va, rec in self.functions.items():
            if rec.resolved_name:
                rn = rec.resolved_name
                if any(k in rn for k in ("Render", "Draw")):
                    role_seeds["Render"].append(va)
                elif any(k in rn for k in ("Load", "Parse", "Init")):
                    role_seeds["Load"].append(va)
                elif "Save" in rn:
                    role_seeds["Serialize"].append(va)
                elif "Update" in rn:
                    role_seeds["Update"].append(va)

        # Propagate 2 hops down the call graph (Serialize > Render > Load > Raycast > Update)
        for role_name in ("Serialize", "Render", "Load", "Raycast", "Update"):
            frontier = set(role_seeds[role_name])
            for _hop in range(2):
                next_frontier: set[int] = set()
                for caller_va in frontier:
                    c_rec = self.functions.get(caller_va)
                    if not c_rec:
                        continue
                    for callee_va in c_rec.callees:
                        if callee_va < self.get_engine_limit() and callee_va not in self.func_lifecycle_role:
                            self.func_lifecycle_role[callee_va] = role_name
                            next_frontier.add(callee_va)
                frontier = next_frontier

    def _find_containing_singleton(self, addr: int) -> int | None:
        for s_va, s_info in self.singletons.items():
            size = s_info.get("size", 0x800)
            # Avoid absorbing the entire 18MB CObjectMgr buffer for unrelated globals unless within header/arrays
            if s_va <= addr < s_va + size:
                return s_va
        return None

    def _infer_subsystem(self, rec: FunctionRecord) -> str:
        rn = f"{rec.resolved_name or ''} {rec.class_name or ''}".strip().lower()
        if rn:
            if any(k in rn for k in ("weapon", "item", "projectile", "ammo")):
                return "Weapons_Items"
            if any(k in rn for k in ("player", "camera", "hero")):
                return "Player_Camera"
            if any(k in rn for k in ("scene", "mesh", "render", "d3d", "texture", "font", "fx", "rect", "shader", "grass", "sprite", "light", "sky", "water", "decal", "particle")):
                return "Scene_Renderer"
            if any(k in rn for k in ("phys", "rigidbody", "collision", "intersect", "bt")):
                return "Physics_Collision"
            if any(k in rn for k in ("bot", "postac", "ai", "path", "heli", "cover", "waynet")):
                return "AI_NPCs"
            if any(k in rn for k in ("hud", "menu", "splash", "dlg", "dialog", "credit")):
                return "UI_HUD_Menus"
            if any(k in rn for k in ("save", "objectmgr", "loadlevel", "pvs")):
                return "Save_Streaming"
            if any(k in rn for k in ("input", "mouse", "keyboard", "music", "ogg", "sound", "audio")):
                return "Audio_Input_IO"
            if any(k in rn for k in ("winmain", "wndproc", "egame", "console", "timer", "trigger", "profiler", "cfg", "globalstate", "gamevar", "quest")):
                return "Core_Engine"

        apis_joined = " ".join(rec.iat_apis).lower()
        strs_joined = " ".join(rec.strings).lower()

        if "d3d" in apis_joined or any(k in strs_joined for k in (".fx", "shader", "texture", ".dds", ".tga", "skinmesh")):
            return "Scene_Renderer"
        if "dinput" in apis_joined or any(k in strs_joined for k in ("mouse", "joy", "klawisz")):
            return "Audio_Input_IO"
        if any(k in apis_joined for k in ("ogg", "vorbis", "waveout", "dsound", "xaudio")) or ".ogg" in strs_joined or ".wav" in strs_joined:
            return "Audio_Input_IO"
        if any(k in apis_joined for k in ("dialogbox", "sendmessage", "createwindow", "defwindowproc")):
            return "UI_HUD_Menus"
        if any(k in strs_joined for k in ("items.txt", "weapon", "ammo", "strzel", "celuje", "przelad", "bron")):
            return "Weapons_Items"
        if any(k in strs_joined for k in ("postac", "enemy", "wrog", "bot", ".pth", "estimate")):
            return "AI_NPCs"
        if any(k in strs_joined for k in (".sav", "save\\", ".w.om", "multiple_objects")):
            return "Save_Streaming"
        if any(k in strs_joined for k in ("menu", "hud_", "celownik")):
            return "UI_HUD_Menus"
        if self._is_crt_va(rec.va):
            return "Core_Engine"
        if self._get_middleware_label(rec.va):
            return "Physics_Collision" if self._get_middleware_label(rec.va) in ("Bullet", "ODE_D3DX_Vorbis") else "General_Utility"
        return "General_Utility"

    def _synthesize_function_name(self, rec: FunctionRecord) -> str:
        mw_label = self._get_middleware_label(rec.va) if self._has_middleware_bounds() else None
        if self._has_middleware_bounds() and not rec.class_name:
            if self._is_crt_va(rec.va):
                rec.class_name = "CRT"
            elif mw_label:
                rec.class_name = mw_label
        prefix = rec.class_name or ""
        if not rec.orig_name.startswith("FUN_"):
            clean_g = re.sub(r"[^A-Za-z0-9_]", "_", rec.orig_name).strip("_")
            if prefix and not clean_g.startswith(prefix):
                return f"{prefix}::{clean_g}"
            return clean_g or f"fn_{rec.hex_id}"

        # Extract optional string or OS/D3D API hint
        hint = ""
        if rec.iat_apis:
            first_api = rec.iat_apis[0].split("!")[-1]
            hint = re.sub(r"[^A-Za-z0-9]", "", first_api)[:16]
        elif rec.strings:
            for s in rec.strings:
                clean = re.sub(r"[^A-Za-z0-9_]", "_", s).strip("_")
                clean = re.sub(r"_+", "_", clean)
                if 3 <= len(clean) <= 18 and not clean.isdigit():
                    hint = clean
                    break
        hint_part = f"_{hint}" if hint else ""

        # For CRT / Middleware functions (>= engine_limit), keep concise prefix::fn_ naming unless hint is present
        if self._has_middleware_bounds() and rec.va >= self.get_engine_limit():
            if prefix and hint:
                return f"{prefix}::fn_{hint}_{rec.hex_id}"
            if prefix:
                return f"{prefix}::fn_{rec.hex_id}"
            return f"FUN_{rec.hex_id}"

        c_body = rec.raw_c_body or ""
        cls_fields = self.struct_fields.get(prefix, {})

        def _field_label(off: int) -> str:
            if off in cls_fields:
                return cls_fields[off][1]
            return f"off_{off:X}"

        # Tier 1: CRT Static Initializers & `atexit` Destructors
        if any(c in (0x004EEDC9, 0x00544945, 0x005448F6) for c in rec.callees) or "_atexit" in c_body:
            return f"{prefix}::StaticInit_RegisterAtexit_{rec.hex_id}" if prefix else f"StaticInit_RegisterAtexit_{rec.hex_id}"
        if 0x004ECE00 <= rec.va < 0x004EFC00 and rec.size <= 90:
            if not rec.callers:
                return f"{prefix}::StaticInit_{rec.hex_id}" if prefix else f"StaticInit_{rec.hex_id}"
            return f"{prefix}::StaticAtexitDtor_{rec.hex_id}" if prefix else f"StaticAtexitDtor_{rec.hex_id}"

        # Tier 2: Constructors, Destructors, Scalar Deleting Destructors & Resource Cleanup
        if "(param_1 & 1) != 0" in c_body and any(k in c_body for k in ("_free", "004ee9", "0054")):
            return f"{prefix}::ScalarDeletingDtor_{rec.hex_id}" if prefix else f"ScalarDeletingDtor_{rec.hex_id}"
        if re.search(r"\*in_ECX\s*=\s*0x005[5-9a-fA-F]", c_body):
            if any(k in c_body for k in ("_free", "+ 0x8)", "Release")):
                return f"{prefix}::Dtor_{rec.hex_id}" if prefix else f"Dtor_{rec.hex_id}"
            return f"{prefix}::Ctor_{rec.hex_id}" if prefix else f"Ctor_{rec.hex_id}"
        if len(rec.ecx_writes) >= 4 and len(rec.ecx_reads) == 0 and len(rec.callees) <= 2:
            return f"{prefix}::InitFields_{rec.hex_id}" if prefix else f"InitFields_{rec.hex_id}"
        if c_body.count("+ 0x8)") >= 2 or (c_body.count("_free") >= 1 and len(rec.ecx_writes) >= 1 and rec.size <= 160):
            return f"{prefix}::ReleaseResources{hint_part}_{rec.hex_id}" if prefix else f"ReleaseResources{hint_part}_{rec.hex_id}"

        # Tier 3: Pure Getters, Setters & Trivial Stubs (`size <= 64`, leaf functions)
        if len(rec.callees) == 0 and rec.size <= 64:
            if len(rec.ecx_reads) == 1 and len(rec.ecx_writes) == 0 and "return " in c_body:
                off = next(iter(rec.ecx_reads.keys()))
                return f"{prefix}::Get_{_field_label(off)}_{rec.hex_id}"
            if len(rec.ecx_writes) == 1 and len(rec.ecx_reads) == 0:
                off = next(iter(rec.ecx_writes.keys()))
                return f"{prefix}::Set_{_field_label(off)}_{rec.hex_id}"
            if len(rec.ecx_reads) == 0 and len(rec.ecx_writes) == 0:
                if len(rec.dat_reads) == 1 and len(rec.dat_writes) == 0 and "return " in c_body:
                    d_va = next(iter(rec.dat_reads))
                    g_lbl = self.known_globals.get(d_va, f"DAT_{d_va:08x}").replace(f"g_{prefix}_", "")[:20]
                    return f"{prefix}::Get_{g_lbl}_{rec.hex_id}"
                if len(rec.dat_writes) == 1 and len(rec.dat_reads) == 0:
                    d_va = next(iter(rec.dat_writes))
                    g_lbl = self.known_globals.get(d_va, f"DAT_{d_va:08x}").replace(f"g_{prefix}_", "")[:20]
                    return f"{prefix}::Set_{g_lbl}_{rec.hex_id}"
                if rec.size <= 16 and c_body.count(";") <= 2:
                    return f"{prefix}::RetStub_{rec.hex_id}"

        # Tier 4: DirectX 9 Rendering, Shader & Geometry Operations
        if any(x in c_body for x in ("+ 0x148)", "+ 0x140)", "+ 0x144)")):
            return f"{prefix}::RenderDrawCall{hint_part}_{rec.hex_id}"
        if any(x in c_body for x in ("+ 0xfc)", "+ 0xFC)", "+ 0x100)")):
            return f"{prefix}::RenderShaderPass{hint_part}_{rec.hex_id}"
        if any(x in c_body for x in ("+ 0x68)", "+ 0x6c)", "+ 0x6C)", "CreateVertexBuffer", "CreateIndexBuffer")):
            return f"{prefix}::BuildMeshBuffers{hint_part}_{rec.hex_id}"
        if any(x in c_body for x in ("+ 0x94)", "+ 0xac)", "+ 0xAC)", "+ 0x88)")):
            return f"{prefix}::SetupRenderTarget{hint_part}_{rec.hex_id}"
        if any(x in c_body for x in ("+ 0xe4)", "+ 0xE4)", "+ 0x104)", "+ 0xb0)", "+ 0xB0)")):
            return f"{prefix}::SetupRenderState{hint_part}_{rec.hex_id}"

        # Tier 5: File I/O, Text Parsing & Save/Load Serialization
        callee_names = " ".join(
            (self.functions[c].orig_name if c in self.functions else "") for c in rec.callees
        ).lower()
        if any(k in callee_names for k in ("fopen", "fread", "fwrite", "fgets", "fscanf", "fprintf")) or any(
            c in (0x004E2C8A, 0x004E2BE9) for c in rec.callees
        ):
            if getattr(self, "func_lifecycle_role", {}).get(rec.va) == "Serialize":
                return f"{prefix}::SerializeData{hint_part}_{rec.hex_id}"
            if "fwrite" in callee_names or "fprintf" in callee_names:
                return f"{prefix}::SaveToFile{hint_part}_{rec.hex_id}"
            return f"{prefix}::LoadFromFile{hint_part}_{rec.hex_id}"

        # Tier 6: 2-Hop Call-Graph Lifecycle Role (`Serialize`, `Render`, `Load`, `Raycast`, `Update`)
        lc_role = getattr(self, "func_lifecycle_role", {}).get(rec.va)
        if lc_role:
            if not hint and (rec.ecx_writes or rec.ecx_reads):
                top_off = next(iter(rec.ecx_writes.keys() if rec.ecx_writes else rec.ecx_reads.keys()))
                hint_part = f"_{_field_label(top_off)}"
            return f"{prefix}::{lc_role}{hint_part}_{rec.hex_id}"

        if 0x04CD54AC in rec.dat_reads:
            return f"{prefix}::UpdateTick{hint_part}_{rec.hex_id}"

        # Tier 7: Specific Action Patterns (3D Math, String Search, Batch Loop, State Mutation, Query, Dispatch)
        if any(k in hint.lower() for k in ("d3dx", "matrix", "vec", "quat")):
            return f"{prefix}::CalcTransform{hint_part}_{rec.hex_id}"
        if any(k in callee_names for k in ("strcmp", "stricmp", "strstr", "strncmp")):
            return f"{prefix}::FindByName{hint_part}_{rec.hex_id}"
        if "do {" in c_body or "while (" in c_body or "for (" in c_body:
            if rec.ecx_writes or rec.dat_writes:
                return f"{prefix}::UpdateBatch{hint_part}_{rec.hex_id}"
            return f"{prefix}::ProcessBatch{hint_part}_{rec.hex_id}"
        if rec.ecx_writes:
            top_off = next(iter(rec.ecx_writes.keys()))
            return f"{prefix}::Update_{_field_label(top_off)}{hint_part}_{rec.hex_id}"
        if rec.dat_writes:
            d_va = next(iter(rec.dat_writes))
            g_lbl = self.known_globals.get(d_va, f"DAT_{d_va:08x}").replace(f"g_{prefix}_", "")[:18]
            return f"{prefix}::Update_{g_lbl}_{rec.hex_id}"
        if rec.ecx_reads:
            top_off = next(iter(rec.ecx_reads.keys()))
            return f"{prefix}::Eval_{_field_label(top_off)}{hint_part}_{rec.hex_id}"
        if rec.dat_reads:
            d_va = next(iter(rec.dat_reads))
            g_lbl = self.known_globals.get(d_va, f"DAT_{d_va:08x}").replace(f"g_{prefix}_", "")[:18]
            return f"{prefix}::Eval_{g_lbl}_{rec.hex_id}"
        if prefix:
            return f"{prefix}::Dispatch{hint_part}_{rec.hex_id}"
        if hint:
            return f"fn_{hint}_{rec.hex_id}"
        return f"FUN_{rec.hex_id}"

    def _build_one_line_summary(self, rec: FunctionRecord) -> str:
        parts: list[str] = [f"[{rec.subsystem}]"]
        if rec.class_name:
            if rec.this_singleton:
                parts.append(f"this={rec.class_name}(0x{rec.this_singleton:08x})")
            else:
                parts.append(f"class={rec.class_name}")
        if rec.iat_apis:
            apis = ", ".join(a.split("!")[-1] for a in rec.iat_apis[:3])
            parts.append(f"APIs: {apis}")
        if rec.strings:
            strs = ", ".join(f'"{s[:28]}"' for s in rec.strings[:3])
            parts.append(f"strs: {strs}")
        if not rec.iat_apis and not rec.strings and rec.callees:
            named_callees = []
            for c_va in rec.callees[:3]:
                c_rec = self.functions.get(c_va)
                if c_rec and c_rec.resolved_name and not c_rec.resolved_name.startswith("FUN_"):
                    named_callees.append(c_rec.resolved_name)
            if named_callees:
                parts.append(f"calls: {', '.join(named_callees)}")
        return " | ".join(parts)

    # -----------------------------------------------------------------------
    # Step 4: Generate Macro Artifacts (`MACRO_ARCHITECTURE.md`, `reconstructed_structs.h`, etc.)
    # -----------------------------------------------------------------------
    def write_macro_artifacts(self) -> None:
        print("[MacroDecompiler] Generating macro architecture maps and C++ headers...")
        self._write_symbols_json()
        self._write_reconstructed_structs_h()
        self._write_global_data_xrefs()
        self._write_field_offsets_xrefs()
        self._write_subsystem_guides()
        self._write_macro_architecture_md()

    def _write_symbols_json(self) -> None:
        serialized_structs: dict[str, dict[str, list[str]]] = {}
        for cls_name in sorted(self.verified_struct_fields.keys()):
            if not self.verified_struct_fields[cls_name]:
                continue
            serialized_structs[cls_name] = {
                f"0x{off:X}": [t_str, f_name, desc]
                for off, (t_str, f_name, desc) in sorted(self.verified_struct_fields[cls_name].items())
            }
        data: dict[str, Any] = {}
        if self.symbol_meta:
            data["meta"] = self.symbol_meta
        data.update({
            "singletons": {
                f"0x{va:08x}": info for va, info in sorted(self.singletons.items())
            },
            "functions": {
                f"0x{va:08x}": name
                for va, name in sorted(self.known_func_names.items())
            },
            "globals": {
                f"0x{va:08x}": name
                for va, name in sorted(self.known_globals.items())
            },
            "struct_fields": serialized_structs,
        })
        (self.macro_dir / "symbols.json").write_text(
            json.dumps(data, indent=2), encoding="utf-8"
        )

    def _write_reconstructed_structs_h(self) -> None:
        all_class_names = sorted(
            set(self.struct_fields.keys()) | set(self.class_fields.keys())
        )

        cls_to_singleton: dict[str, int] = {
            s_info["name"]: s_va for s_va, s_info in self.singletons.items()
        }

        PRIMITIVE_SIZES: dict[str, int] = {
            "uint8_t": 1, "int8_t": 1, "char": 1, "bool": 1, "BYTE": 1,
            "uint16_t": 2, "int16_t": 2, "short": 2, "WORD": 2,
            "uint32_t": 4, "int32_t": 4, "int": 4, "long": 4, "float": 4,
            "DWORD": 4, "BOOL": 4, "LONG": 4, "ULONG": 4, "var": 4,
            "HANDLE": 4, "HMENU": 4, "HWND": 4, "D3DCOLOR": 4, "D3DXHANDLE": 4,
            "LPDIRECT3DVERTEXBUFFER9": 4, "LPDIRECTINPUTDEVICE8": 4,
            "LPDIRECTSOUND": 4, "LPDIRECTSOUND3DLISTENER": 4, "LPDIRECTSOUNDBUFFER": 4,
            "uint64_t": 8, "int64_t": 8, "double": 8, "LARGE_INTEGER": 8,
            "D3DVECTOR": 12, "D3DXVECTOR3": 12,
            "D3DXQUATERNION": 16, "btVector3": 16,
            "D3DVIEWPORT9": 24, "CRITICAL_SECTION": 24,
            "btMatrix3x3": 48,
            "D3DMATRIX": 64, "D3DXMATRIX": 64, "btTransform": 64,
        }
        PREAMBLE_TYPES: set[str] = set(PRIMITIVE_SIZES.keys()) | {
            "void", "IUnknown", "IDirect3D9", "IDirect3DDevice9", "IDirect3DTexture9",
            "IDirect3DBaseTexture9", "IDirect3DVertexBuffer9", "IDirect3DIndexBuffer9",
            "IDirect3DSurface9", "IDirect3DVertexDeclaration9", "ID3DXEffect",
            "ID3DXEffectPool", "ID3DXFont", "ID3DXMesh",
        }
        TYPE_ALIASES: dict[str, str] = {
            "undefined4": "uint32_t", "undefined2": "uint16_t",
            "undefined1": "uint8_t", "undefined": "uint8_t", "byte": "uint8_t",
            "undefined8": "uint64_t", "ushort": "uint16_t", "uint": "uint32_t",
            "ulong": "uint32_t", "ulonglong": "uint64_t", "longlong": "int64_t",
            "int64": "int64_t", "float10": "double",
        }
        C_KEYWORDS = {
            "class", "struct", "union", "enum", "default", "switch", "case", "new",
            "delete", "template", "operator", "this", "public", "private", "protected",
            "virtual", "inline", "static", "const", "void", "int", "float", "double",
            "char", "bool", "long", "short", "signed", "unsigned", "register",
            "volatile", "return", "if", "else", "for", "while", "do", "break",
            "continue", "goto", "sizeof", "typedef", "extern", "auto",
        }

        def _parse_c_field_type(raw_t: str) -> tuple[str, str, int, list[int]]:
            s = raw_t.strip()
            dims: list[int] = []
            while True:
                m_dim = re.search(r"\[\s*(0x[0-9A-Fa-f]+|\d+)\s*\]\s*$", s)
                if not m_dim:
                    break
                dims.insert(0, parse_hex_or_dec(m_dim.group(1)))
                s = s[: m_dim.start()].strip()
            const_pfx = ""
            if s.startswith("const "):
                const_pfx = "const "
                s = s[6:].strip()
            stars = s.count("*")
            s = s.replace("*", "").strip()
            s = re.sub(r"^(?:struct|union|enum)\s+", "", s).strip()
            s = TYPE_ALIASES.get(s, s)
            if not re.fullmatch(r"[A-Za-z_][A-Za-z0-9_]*", s):
                s = to_c_ident(s)
            if s == "void" and stars == 0:
                s = "uint32_t"
            return const_pfx, s, stars, dims

        def _clean_member_name(raw_name: str, off: int) -> str:
            nm = re.sub(r"[^A-Za-z0-9_]", "_", raw_name).strip("_")
            if not nm:
                nm = f"unk_0x{off:X}"
            if nm[0].isdigit():
                nm = f"f_{nm}"
            if nm in C_KEYWORDS:
                nm = f"{nm}_val"
            return nm

        # 1. Normalize struct names and collect raw field entries
        valid_classes: dict[str, dict[str, Any]] = {}
        for raw_cls in all_class_names:
            known_map = self.struct_fields.get(raw_cls, {})
            disc_map = self.class_fields.get(raw_cls, {})
            all_offsets = sorted(set(known_map.keys()) | set(disc_map.keys()))
            if not all_offsets:
                continue
            if not re.fullmatch(r"[A-Za-z_][A-Za-z0-9_]*", raw_cls):
                if "<" in raw_cls and not known_map:
                    continue
                clean_cls = to_c_ident(raw_cls)
            else:
                clean_cls = raw_cls
            if clean_cls not in valid_classes:
                valid_classes[clean_cls] = {
                    "raw_cls": raw_cls,
                    "known_map": dict(known_map),
                    "disc_map": dict(disc_map),
                    "offsets": list(all_offsets),
                }
            else:
                valid_classes[clean_cls]["known_map"].update(known_map)
                valid_classes[clean_cls]["disc_map"].update(disc_map)
                valid_classes[clean_cls]["offsets"] = sorted(
                    set(valid_classes[clean_cls]["offsets"]) | set(all_offsets)
                )

        defined_set = set(valid_classes.keys())
        ext_ptr_types: set[str] = set()
        ext_opaque_sizes: dict[str, int] = {}
        by_value_deps: dict[str, set[str]] = {c: set() for c in defined_set}

        parsed_entries: dict[str, list[dict[str, Any]]] = {}
        for cls_name, cdata in valid_classes.items():
            known_map = cdata["known_map"]
            disc_map = cdata["disc_map"]
            all_offsets = cdata["offsets"]
            entries: list[dict[str, Any]] = []
            for idx, off in enumerate(all_offsets):
                is_ver = off in known_map
                d_info = disc_map.get(off, {})
                if is_ver:
                    raw_t, raw_n, f_desc = known_map[off]
                else:
                    inferred_types = sorted(d_info.get("types", set()))
                    raw_t = inferred_types[0] if inferred_types else "uint32_t"
                    raw_n = f"unk_0x{off:X}"
                    f_desc = "Auto-discovered field"
                const_pfx, base_t, stars, dims = _parse_c_field_type(raw_t)
                clean_n = _clean_member_name(raw_n, off)
                if stars > 0 and base_t not in PREAMBLE_TYPES and base_t not in defined_set:
                    ext_ptr_types.add(base_t)
                if stars == 0 and base_t in defined_set and base_t != cls_name:
                    by_value_deps[cls_name].add(base_t)
                elif stars == 0 and base_t not in PREAMBLE_TYPES and base_t not in defined_set:
                    m_sz = re.search(r"\b(?:0x([0-9A-Fa-f]+)|(\d+))\s*bytes?\s*(?:each)?\b", f_desc, re.I)
                    if m_sz:
                        esz = int(m_sz.group(1), 16) if m_sz.group(1) else int(m_sz.group(2), 10)
                    else:
                        esz = 4
                    ext_opaque_sizes.setdefault(base_t, max(1, esz))
                entries.append({
                    "off": off,
                    "is_ver": is_ver,
                    "raw_t": raw_t,
                    "const_pfx": const_pfx,
                    "base_t": base_t,
                    "stars": stars,
                    "dims": dims,
                    "name": clean_n,
                    "desc": f_desc,
                    "d_info": d_info,
                })
            parsed_entries[cls_name] = entries

        # 2. Topological sort so embedded value structs precede parent structs
        in_deg: dict[str, int] = {c: len(deps) for c, deps in by_value_deps.items()}
        rev_deps: dict[str, list[str]] = collections.defaultdict(list)
        for c, deps in by_value_deps.items():
            for d in deps:
                rev_deps[d].append(c)
        ready = sorted(c for c, deg in in_deg.items() if deg == 0)
        ordered_classes: list[str] = []
        while ready:
            cur = ready.pop(0)
            ordered_classes.append(cur)
            for nxt in sorted(rev_deps.get(cur, [])):
                in_deg[nxt] -= 1
                if in_deg[nxt] == 0:
                    ready.append(nxt)
                    ready.sort()
        for c in sorted(defined_set - set(ordered_classes)):
            ordered_classes.append(c)

        lines: list[str] = [
            "/*",
            " * ============================================================================",
            " * AUTO-RECONSTRUCTED C/C++ CLASSES, SINGLETONS & STRUCT LAYOUTS",
            " * Generated by Decomp Engine `macro_decompiler.py`",
            " * ============================================================================",
            " * Compiles cleanly under C11 (`clang`) and C++17 (`clang++`) for 32-bit x86",
            " * with explicit `pad_0xXXXX` byte padding and `offsetof` layout assertions.",
            " */",
            "#pragma once",
            "#ifdef __GHIDRA__",
            "typedef signed char        int8_t;",
            "typedef unsigned char      uint8_t;",
            "typedef short              int16_t;",
            "typedef unsigned short     uint16_t;",
            "typedef int                int32_t;",
            "typedef unsigned int       uint32_t;",
            "typedef long long          int64_t;",
            "typedef unsigned long long uint64_t;",
            "typedef unsigned int       size_t;",
            "typedef unsigned char      bool;",
            "#else",
            "#include <stdint.h>",
            "#include <stddef.h>",
            "#include <stdbool.h>",
            "#endif",
            "",
            "#if !defined(_WINDEF_) && !defined(_WINDOWS_)",
            "typedef uint8_t  BYTE;",
            "typedef uint16_t WORD;",
            "typedef uint32_t DWORD;",
            "typedef int32_t  BOOL;",
            "typedef int32_t  LONG;",
            "typedef uint32_t ULONG;",
            "typedef void*    HANDLE;",
            "typedef void*    HMENU;",
            "typedef void*    HWND;",
            *([] if "CRITICAL_SECTION" in defined_set else ["typedef struct { uint8_t opaque[24]; } CRITICAL_SECTION;"]),
            "typedef int64_t  LARGE_INTEGER;",
            "#endif",
            "#if !defined(_D3D9_H_) && !defined(_DIRECT3D9_H_)",
            "typedef uint32_t D3DCOLOR;",
            *([] if "D3DVECTOR" in defined_set else ["typedef struct { float x, y, z; } D3DVECTOR;"]),
            *([] if "D3DMATRIX" in defined_set else ["typedef struct { float m[4][4]; } D3DMATRIX;"]),
            *([] if "D3DVIEWPORT9" in defined_set else ["typedef struct { uint32_t X, Y, Width, Height; float MinZ, MaxZ; } D3DVIEWPORT9;"]),
            "typedef struct IDirect3D9 IDirect3D9;",
            "typedef struct IDirect3DDevice9 IDirect3DDevice9;",
            "typedef struct IDirect3DTexture9 IDirect3DTexture9;",
            "typedef struct IDirect3DBaseTexture9 IDirect3DBaseTexture9;",
            "typedef struct IDirect3DVertexBuffer9 IDirect3DVertexBuffer9;",
            "typedef struct IDirect3DIndexBuffer9 IDirect3DIndexBuffer9;",
            "typedef struct IDirect3DSurface9 IDirect3DSurface9;",
            "typedef struct IDirect3DVertexDeclaration9 IDirect3DVertexDeclaration9;",
            "typedef IDirect3DVertexBuffer9* LPDIRECT3DVERTEXBUFFER9;",
            "#endif",
            "#ifndef __D3DX9MATH_H__",
            *([] if "D3DXVECTOR3" in defined_set else ["typedef struct { float x, y, z; } D3DXVECTOR3;"]),
            *([] if "D3DXQUATERNION" in defined_set else ["typedef struct { float x, y, z, w; } D3DXQUATERNION;"]),
            *([] if "D3DXMATRIX" in defined_set else ["typedef struct { float m[4][4]; } D3DXMATRIX;"]),
            "#endif",
            "#ifndef __D3DX9EFFECT_H__",
            "typedef const char* D3DXHANDLE;",
            "typedef struct ID3DXEffect ID3DXEffect;",
            "typedef struct ID3DXEffectPool ID3DXEffectPool;",
            "typedef struct ID3DXFont ID3DXFont;",
            "typedef struct ID3DXMesh ID3DXMesh;",
            "#endif",
            "typedef struct IUnknown IUnknown;",
            "typedef void* LPDIRECTINPUTDEVICE8;",
            "typedef void* LPDIRECTSOUND;",
            "typedef void* LPDIRECTSOUND3DLISTENER;",
            "typedef void* LPDIRECTSOUNDBUFFER;",
            *([] if "btVector3" in defined_set else ["typedef struct { float x, y, z, w; } btVector3;"]),
            *([] if "btMatrix3x3" in defined_set else ["typedef struct { float m[3][4]; } btMatrix3x3;"]),
            *([] if "btTransform" in defined_set else ["typedef struct { float m[16]; } btTransform;"]),
            "typedef int32_t var;",
            "",
            "#ifndef __GHIDRA__",
            "#ifdef __cplusplus",
            "#define DECOMP_STATIC_ASSERT(cond, msg) static_assert(cond, msg)",
            "#else",
            "#define DECOMP_STATIC_ASSERT(cond, msg) _Static_assert(cond, msg)",
            "#endif",
            "#else",
            "#define DECOMP_STATIC_ASSERT(cond, msg)",
            "#endif",
            "",
            "/* Forward declarations for reconstructed & external pointer types */",
        ]

        for c in sorted(defined_set):
            lines.append(f"typedef struct {c} {c};")
        for t in sorted(ext_ptr_types - set(ext_opaque_sizes.keys())):
            lines.append(f"typedef struct {t} {t};")
        if ext_opaque_sizes:
            lines.append("")
            lines.append("/* Opaque external value structs referenced by reconstructed classes */")
            for t, sz in sorted(ext_opaque_sizes.items()):
                lines.append(f"typedef struct {t} {{ uint8_t opaque[0x{sz:X}]; }} {t};")
        lines.append("")

        defined_struct_sizes: dict[str, int] = {}

        def _elem_size_for(base_t: str, stars: int) -> int:
            if stars > 0:
                return 4
            if base_t in defined_struct_sizes:
                return max(1, defined_struct_sizes[base_t])
            if base_t in PRIMITIVE_SIZES:
                return PRIMITIVE_SIZES[base_t]
            if base_t in ext_opaque_sizes:
                return ext_opaque_sizes[base_t]
            return 4

        for cls_name in ordered_classes:
            raw_cls = valid_classes[cls_name]["raw_cls"]
            s_va = cls_to_singleton.get(raw_cls) or cls_to_singleton.get(cls_name)
            s_info = self.singletons.get(s_va, {}) if s_va else {}
            entries = parsed_entries[cls_name]

            cls_methods = [
                r for r in self.functions.values() if r.class_name in (raw_cls, cls_name)
            ]
            cls_methods.sort(key=lambda r: r.va)

            lines.append("// ============================================================================")
            if s_va:
                lines.append(
                    f"// Class / Singleton: {cls_name} (Base VA: 0x{s_va:08X} | Subsystem: {s_info.get('subsystem', 'Unknown')})"
                )
                if s_info.get("desc"):
                    lines.append(f"// Description:       {s_info['desc']}")
            else:
                lines.append(f"// Struct / Class:    {cls_name} (Dynamic / Pool Struct)")
            lines.append(
                f"// Discovered Fields: {len(entries)} | Bound Methods: {len(cls_methods)}"
            )
            if cls_methods:
                top_m = ", ".join(
                    f"{m.resolved_name}@0x{m.hex_id}" for m in cls_methods[:12]
                )
                if len(cls_methods) > 12:
                    top_m += f", ... (+{len(cls_methods) - 12} more)"
                lines.append(f"// Key Methods:       {top_m}")
            lines.append("// ============================================================================")
            lines.append("#pragma pack(push, 1)")
            lines.append(f"struct {cls_name} {{")

            cursor = 0
            used_names: set[str] = set()
            asserts_for_struct: list[tuple[str, int]] = []
            ver_offsets = [e["off"] for e in entries if e["is_ver"]]

            for idx, ent in enumerate(entries):
                off = ent["off"]
                is_ver = ent["is_ver"]
                const_pfx = ent["const_pfx"]
                base_t = ent["base_t"]
                stars = ent["stars"]
                dims = list(ent["dims"])
                f_name = ent["name"]
                f_desc = ent["desc"]
                d_info = ent["d_info"]

                if f_name in used_names:
                    f_name = f"{f_name}_0x{off:X}"

                g_va = d_info.get("global_va") or (s_va + off if s_va else None)
                writers = sorted(d_info.get("writers", set()))
                readers = sorted(d_info.get("readers", set()))
                va_comment = f"VA: 0x{g_va:08X} | " if g_va else ""
                w_str = ", ".join(
                    f"{self.functions[w].resolved_name}" for w in writers[:4] if w in self.functions
                )
                if len(writers) > 4:
                    w_str += f" (+{len(writers)-4})"
                r_str = ", ".join(
                    f"{self.functions[r].resolved_name}" for r in readers[:4] if r in self.functions
                )
                if len(readers) > 4:
                    r_str += f" (+{len(readers)-4})"
                xref_parts = []
                if w_str:
                    xref_parts.append(f"W: {w_str}")
                if r_str:
                    xref_parts.append(f"R: {r_str}")
                xref_str = f" [{'; '.join(xref_parts)}]" if xref_parts else ""

                dim_suffix = "".join(f"[{d}]" for d in dims)
                stars_str = "*" * stars
                decl_type = f"{const_pfx}{base_t}{stars_str}"

                if off < cursor:
                    lines.append(
                        f"    /* [OVERLAP @ +0x{off:04X}, cursor=0x{cursor:04X}] {decl_type} {f_name}{dim_suffix}; ({va_comment}{f_desc}){xref_str} */"
                    )
                    continue

                elem_sz = _elem_size_for(base_t, stars)
                elem_cnt = 1
                for d in dims:
                    elem_cnt *= max(1, d)
                byte_sz = elem_sz * elem_cnt

                # Narrow guessed unverified 32-bit field if next field is only 1 or 2 bytes away
                next_off = entries[idx + 1]["off"] if idx + 1 < len(entries) else None
                if not is_ver and stars == 0 and not dims and next_off is not None:
                    gap = next_off - off
                    if 0 < gap < byte_sz:
                        if gap >= 2:
                            decl_type, byte_sz = "uint16_t", 2
                        else:
                            decl_type, byte_sz = "uint8_t", 1

                # Preserve higher verified fields if an array or external struct exceeds available span
                next_ver = next((vo for vo in ver_offsets if vo > off), None)
                if next_ver is not None and off + byte_sz > next_ver:
                    avail = next_ver - off
                    if avail > 0:
                        lines.append(
                            f"    /* +0x{off:04X} ({va_comment}{f_desc} | typed as {ent['raw_t']}, capped to fit +0x{next_ver:04X}){xref_str} */"
                        )
                        decl_type = "uint8_t"
                        dim_suffix = f"[0x{avail:X}]"
                        byte_sz = avail
                    else:
                        lines.append(
                            f"    /* [OVERLAP @ +0x{off:04X}] {decl_type} {f_name}{dim_suffix}; ({va_comment}{f_desc}){xref_str} */"
                        )
                        continue
                else:
                    lines.append(
                        f"    /* +0x{off:04X} ({va_comment}{f_desc}){xref_str} */"
                    )

                if off > cursor:
                    pad_len = off - cursor
                    lines.append(f"    uint8_t            pad_0x{cursor:04X}[0x{pad_len:X}];")
                    cursor = off

                used_names.add(f_name)
                lines.append(f"    {decl_type:<18} {f_name}{dim_suffix};")
                asserts_for_struct.append((f_name, off))
                cursor += byte_sz

            lines.append("};")
            lines.append("#pragma pack(pop)")
            for af_name, af_off in asserts_for_struct:
                lines.append(
                    f'DECOMP_STATIC_ASSERT(offsetof({cls_name}, {af_name}) == 0x{af_off:X}, "{cls_name}::{af_name} offset mismatch");'
                )
            lines.append("")
            defined_struct_sizes[cls_name] = cursor

        out_path = self.macro_dir / "reconstructed_structs.h"
        out_path.write_text("\n".join(lines), encoding="utf-8")

    def _write_global_data_xrefs(self) -> None:
        all_dats = sorted(set(self.dat_writers.keys()) | set(self.dat_readers.keys()))
        md_lines = [
            "# Global Data (`DAT_xxxxxxxx`) Cross-References & Semantic Roles",
            "",
            "| Global Address | Resolved Name / Singleton Field | Writers (Functions) | Readers (Functions) | Context Strings |",
            "| :--- | :--- | :--- | :--- | :--- |",
        ]
        json_items = []

        # Prioritize named globals and globals with writers
        def sort_key(d_va: int) -> tuple[int, int, int]:
            is_named = 0 if d_va in self.known_globals else 1
            total_refs = len(self.dat_writers.get(d_va, ())) + len(self.dat_readers.get(d_va, ()))
            return (is_named, -total_refs, d_va)

        for d_va in sorted(all_dats, key=sort_key)[:800]:
            writers = sorted(self.dat_writers.get(d_va, set()))
            readers = sorted(self.dat_readers.get(d_va, set()))
            name = self.known_globals.get(d_va, f"DAT_{d_va:08x}")

            w_names = [
                f"`{self.functions[w].resolved_name}` (`0x{w:08x}`)"
                for w in writers[:5]
                if w in self.functions
            ]
            if len(writers) > 5:
                w_names.append(f"_(+{len(writers)-5} more)_")

            r_names = [
                f"`{self.functions[r].resolved_name}` (`0x{r:08x}`)"
                for r in readers[:5]
                if r in self.functions
            ]
            if len(readers) > 5:
                r_names.append(f"_(+{len(readers)-5} more)_")

            ctx_strs = [f'`"{s[:30]}"`' for s in self.dat_context_strings.get(d_va, [])[:3]]

            md_lines.append(
                f"| `0x{d_va:08x}` | `{name}` | {', '.join(w_names) or '_(none)_'} | "
                f"{', '.join(r_names) or '_(none)_'} | {', '.join(ctx_strs) or '—'} |"
            )

            json_items.append(
                {
                    "address": f"0x{d_va:08x}",
                    "name": name,
                    "writers": [f"0x{w:08x}" for w in writers],
                    "readers": [f"0x{r:08x}" for r in readers],
                    "context_strings": self.dat_context_strings.get(d_va, []),
                }
            )

        (self.macro_dir / "global_data_xrefs.md").write_text(
            sanitize_text_for_utf8("\n".join(md_lines)), encoding="utf-8"
        )
        (self.macro_dir / "global_data_xrefs.json").write_text(
            json.dumps(json_items, indent=2), encoding="utf-8"
        )

    def _write_field_offsets_xrefs(self) -> None:
        """Write a global index of all `+ 0xOffset` struct dereferences across all functions."""
        md_lines = [
            "# Global Struct Field-Offset Cross-Reference Index (`+0xOffset`)",
            "",
            "> Indexes every `*(type *)(ptr + 0xOffset)` dereference across all functions (whether via `in_ECX` or local struct pointers like `SceneObj*`, `ESkinMesh*`, `CItem*`).",
            "> Use this table to immediately see every function that writes or reads any struct offset without scanning `.c` files.",
            "",
            "| Offset | Known Class::Field(s) | Inferred Types | Writers (Functions) | Readers (Functions) |",
            "| :--- | :--- | :--- | :--- | :--- |",
        ]
        json_items = []

        # Map offset -> all known Class::Field labels
        offset_to_labels: dict[int, list[str]] = collections.defaultdict(list)
        for cls_name, fields_map in self.struct_fields.items():
            for off, (_, f_name, _) in fields_map.items():
                offset_to_labels[off].append(f"{cls_name}::{f_name}")
        for cls_name, disc_map in self.class_fields.items():
            for off in disc_map.keys():
                if off not in self.struct_fields.get(cls_name, {}):
                    lbl = f"{cls_name}::unk_0x{off:X}"
                    if lbl not in offset_to_labels[off]:
                        offset_to_labels[off].append(lbl)

        for off in sorted(self.global_offset_xrefs.keys()):
            info = self.global_offset_xrefs[off]
            writers = sorted(info["writers"])
            readers = sorted(info["readers"])
            if not writers and not readers:
                continue

            labels = offset_to_labels.get(off, [])
            label_str = ", ".join(f"`{l}`" for l in labels[:3]) if labels else "—"
            if len(labels) > 3:
                label_str += f" (+{len(labels)-3})"

            types_str = ", ".join(f"`{t}`" for t in sorted(info["types"])[:3]) or "`uint32_t`"

            w_names = [
                f"`{self.functions[w].resolved_name}` (`0x{w:08x}`)"
                for w in writers[:6]
                if w in self.functions
            ]
            if len(writers) > 6:
                w_names.append(f"_(+{len(writers)-6} more)_")

            r_names = [
                f"`{self.functions[r].resolved_name}` (`0x{r:08x}`)"
                for r in readers[:6]
                if r in self.functions
            ]
            if len(readers) > 6:
                r_names.append(f"_(+{len(readers)-6} more)_")

            md_lines.append(
                f"| `+0x{off:04X}` | {label_str} | {types_str} | "
                f"{', '.join(w_names) or '_(none)_'} | {', '.join(r_names) or '_(none)_'} |"
            )

            json_items.append(
                {
                    "offset": f"0x{off:04X}",
                    "offset_int": off,
                    "known_fields": labels,
                    "types": sorted(info["types"]),
                    "writers": [f"0x{w:08x}" for w in writers],
                    "readers": [f"0x{r:08x}" for r in readers],
                }
            )

        (self.macro_dir / "field_offsets_xrefs.md").write_text(
            sanitize_text_for_utf8("\n".join(md_lines)), encoding="utf-8"
        )
        (self.macro_dir / "field_offsets_xrefs.json").write_text(
            json.dumps(json_items, indent=2), encoding="utf-8"
        )

    def _write_subsystem_guides(self) -> None:
        by_sub: dict[str, list[FunctionRecord]] = collections.defaultdict(list)
        for rec in self.functions.values():
            by_sub[rec.subsystem].append(rec)

        for sub_name, funcs in sorted(by_sub.items()):
            funcs.sort(key=lambda r: (0 if r.va in self.known_func_names else 1, -r.size, r.va))
            lines = [
                f"# Subsystem Atlas: `{sub_name}` ({len(funcs)} Functions)",
                "",
                "| Address | Resolved Function Name | Size | Class / `this` | Callees | Key Strings & OS/D3D APIs | Decompiled File |",
                "| :--- | :--- | :--- | :--- | :--- | :--- | :--- |",
            ]
            for r in funcs:
                cls_str = (
                    f"`{r.class_name}` (`0x{r.this_singleton:08x}`)"
                    if r.this_singleton
                    else (f"`{r.class_name}`" if r.class_name else "—")
                )
                clues: list[str] = []
                if r.iat_apis:
                    clues.append("APIs: `" + "`, `".join(a.split("!")[-1] for a in r.iat_apis[:3]) + "`")
                if r.strings:
                    s_clean = [s.replace("|", "\\|").replace("\n", " ")[:32] for s in r.strings[:3]]
                    clues.append("Strs: `" + "`, `".join(s_clean) + "`")
                clue_str = " / ".join(clues) if clues else "—"
                rel_link = f"../{r.rel_file}"
                lines.append(
                    f"| `0x{r.hex_id}` | **`{r.resolved_name}`** | {r.size}B | {cls_str} | {len(r.callees)} | {clue_str} | [`{Path(r.rel_file).name}`]({rel_link}) |"
                )

            (self.subsystems_dir / f"{sub_name}.md").write_text(
                sanitize_text_for_utf8("\n".join(lines)), encoding="utf-8"
            )

    def _write_macro_architecture_md(self) -> None:
        by_sub: dict[str, list[FunctionRecord]] = collections.defaultdict(list)
        for rec in self.functions.values():
            by_sub[rec.subsystem].append(rec)

        lines = [
            "# Macro Decompilation & Engine Architecture Atlas (`MACRO_ARCHITECTURE.md`)",
            "",
            "> **Start Here Before Reading Individual `FUN_*.c` Files!**",
            "> This atlas maps the high-level C++ classes, singletons, struct layouts, global variables, and subsystem call graphs across the entire executable.",
            "",
            "## 1. Generated Macro Artifacts",
            "",
            "- **[`reconstructed_structs.h`](reconstructed_structs.h)** — Auto-reconstructed C++ class & struct layouts with field offsets, global VAs, inferred types, and `[WRITERS]` / `[READERS]` function XREFs.",
            "- **[`field_offsets_xrefs.md`](field_offsets_xrefs.md)** — Global Struct Field-Offset Cross-Reference Index (`+0xOffset`) across ALL pointer variables (`in_ECX`, `SceneObj*`, `ESkinMesh*`, `CItem*`, etc.), listing every writer and reader function in 1 table.",
            "- **[`global_data_xrefs.md`](global_data_xrefs.md)** — Every major global variable (`DAT_xxxxxxxx`), its resolved name, which functions write to it, and which functions read it.",
            "- **[`symbols.json`](symbols.json)** — Persistent symbol database (Singletons, Functions, Globals). Re-run `macro_decompiler.py` at any time to propagate new symbols into all `.c` files in seconds.",
            "- **Enriched `../decompiled/FUN_*.c`** — Every decompiled `.c` file now includes a `[MACRO DECOMPILATION SUMMARY]` header with a **1-Hop Callee Cheat Sheet** (so you can see what all called `FUN_...` functions do without opening 30 files), inline struct field annotations, D3D9 COM vtable annotations, and decoded `.rdata` string/ASCII/float hex constants.",
            "",
            "---",
            "",
            "## 2. Discovered C++ Singletons & Engine Classes (`ECX` / `__thiscall`)",
            "",
            "| Singleton Base VA | Class Name | Subsystem | Bound Methods | Reconstructed Fields | Description |",
            "| :--- | :--- | :--- | :--- | :--- | :--- |",
        ]

        singleton_cls_names = set()
        for s_va, s_info in sorted(self.singletons.items()):
            cls_name = s_info["name"]
            singleton_cls_names.add(cls_name)
            m_count = sum(1 for r in self.functions.values() if r.class_name == cls_name)
            f_count = len(
                set(self.struct_fields.get(cls_name, {}).keys())
                | set(self.class_fields.get(cls_name, {}).keys())
            )
            lines.append(
                f"| `0x{s_va:08x}` | **`{cls_name}`** | `{s_info.get('subsystem', 'General')}` | "
                f"{m_count} | {f_count} | {s_info.get('desc', '')} |"
            )

        # Also list Dynamic / Pool C++ Classes (non-singleton classes like ESkinMesh, SceneObj, CItem, CPostac)
        dynamic_classes = sorted(
            (set(self.struct_fields.keys()) | set(self.class_fields.keys())) - singleton_cls_names
        )
        if dynamic_classes:
            lines.extend(
                [
                    "",
                    "### Dynamic / Pool-Allocated C++ Classes & Structs",
                    "",
                    "| Class / Struct Name | Bound Methods | Reconstructed Fields | Key Methods |",
                    "| :--- | :--- | :--- | :--- |",
                ]
            )
            for cls_name in dynamic_classes:
                cls_methods = [r for r in self.functions.values() if r.class_name == cls_name]
                f_count = len(
                    set(self.struct_fields.get(cls_name, {}).keys())
                    | set(self.class_fields.get(cls_name, {}).keys())
                )
                top_m = ", ".join(f"`{m.resolved_name}` (`0x{m.hex_id}`)" for m in cls_methods[:4]) or "—"
                lines.append(f"| **`{cls_name}`** | {len(cls_methods)} | {f_count} | {top_m} |")

        lines.extend(
            [
                "",
                "---",
                "",
                "## 3. Engine Subsystem Maps (`macro/subsystems/`)",
                "",
                "| Subsystem | Function Count | Key Entry Points | Subsystem Guide |",
                "| :--- | :--- | :--- | :--- |",
            ]
        )

        for sub_name, funcs in sorted(by_sub.items()):
            named = [
                f"`{r.resolved_name}` (`0x{r.hex_id}`)"
                for r in sorted(funcs, key=lambda x: (0 if x.va in self.known_func_names else 1, -x.size))[:5]
            ]
            lines.append(
                f"| **`{sub_name}`** | {len(funcs)} | {', '.join(named)} | [`subsystems/{sub_name}.md`](subsystems/{sub_name}.md) |"
            )

        (self.macro_dir / "MACRO_ARCHITECTURE.md").write_text(
            sanitize_text_for_utf8("\n".join(lines)), encoding="utf-8"
        )

    # -----------------------------------------------------------------------
    # Step 5: Rewrite / Enrich Every `decompiled/FUN_*.c` & `all_functions.c`
    # -----------------------------------------------------------------------
    def enrich_decompiled_c_files(self) -> None:
        print(f"[MacroDecompiler] Enriching {len(self.functions)} decompiled .c files with macro context...")

        # Build fast lookup maps for identifier replacement in C code
        # Replace `FUN_004598d7` -> `EGame__Update_004598d7` (when resolved_name != FUN_004598d7)
        fun_replacements: dict[str, str] = {}
        for va, rec in self.functions.items():
            raw_tok = f"FUN_{rec.hex_id}"
            if rec.resolved_name and rec.resolved_name != raw_tok:
                clean_id = to_c_ident(rec.resolved_name)
                if not clean_id.lower().endswith(rec.hex_id):
                    clean_id = f"{clean_id}_{rec.hex_id}"
                fun_replacements[raw_tok] = clean_id

        # Replace `DAT_04cd54ac` -> `g_fDeltaTime_04cd54ac`
        dat_replacements: dict[str, str] = {}
        for d_va, g_name in self.known_globals.items():
            hex_id = f"{d_va:08x}"
            raw_tok = f"DAT_{hex_id}"
            clean_id = to_c_ident(g_name)
            if not clean_id.lower().endswith(hex_id):
                clean_id = f"{clean_id}_{hex_id}"
            dat_replacements[raw_tok] = clean_id

        all_c_chunks: list[str] = [
            "/*",
            " * MACRO-ENRICHED COMBINED DECOMPILED FUNCTIONS",
            " * Generated by Decomp Engine `macro_decompiler.py`",
            " * See `macro/MACRO_ARCHITECTURE.md` and `macro/reconstructed_structs.h`",
            " */",
            "",
        ]

        self.disasm_dir.mkdir(parents=True, exist_ok=True)

        for va in sorted(self.functions.keys()):
            rec = self.functions[va]
            if not rec.file_path or not rec.file_path.exists():
                continue

            macro_header = self._build_function_macro_header(rec)
            enriched_c = self._rewrite_c_body(rec, fun_replacements, dat_replacements)

            asm_rel_name = f"../disasm/{rec.file_path.stem}.asm"
            asm_line_count = len(rec.raw_disasm.splitlines()) if rec.raw_disasm else 0
            if rec.raw_disasm:
                asm_out_path = self.disasm_dir / f"{rec.file_path.stem}.asm"
                if not asm_out_path.exists():
                    asm_out_path.write_text(sanitize_text_for_utf8(rec.raw_disasm + "\n"), encoding="utf-8")

            disasm_footer = (
                f"// ============================================================================\n"
                f"// RAW X86 DISASSEMBLY MOVED TO: {asm_rel_name} ({asm_line_count} lines)\n"
                f"// (Only open the .asm file when you need exact instruction byte offsets for binary patching)\n"
                f"// ============================================================================"
            )

            full_file_text = sanitize_text_for_utf8(
                f"{rec.raw_header}\n"
                f"{macro_header}\n\n"
                f"{enriched_c}\n\n"
                f"{disasm_footer}\n"
            )
            rec.file_path.write_text(full_file_text, encoding="utf-8")

            all_c_chunks.append(
                sanitize_text_for_utf8(
                    f"// ============================================================================\n"
                    f"// Function: {rec.resolved_name} (0x{rec.hex_id}) [{rec.size} bytes] | Subsystem: {rec.subsystem}\n"
                    f"// File: {rec.rel_file}\n"
                    f"// ============================================================================\n"
                    f"{macro_header}\n"
                    f"{enriched_c}\n"
                )
            )

        (self.dump_dir / "all_functions.c").write_text(
            "\n".join(all_c_chunks), encoding="utf-8"
        )
        try:
            from pc_tu_and_quality_scanner import build_pc_tus_and_readability_atlas

            build_pc_tus_and_readability_atlas(self)
        except Exception as exc:
            print(f"[WARNING] PC TU & Readability Scanner skipped: {exc}", file=sys.stderr)

    def _build_function_macro_header(self, rec: FunctionRecord) -> str:
        lines = [
            "// === [MACRO DECOMPILATION SUMMARY START] ===",
            f"// Resolved Name : {rec.resolved_name} (VA: 0x{rec.hex_id})",
            f"// Subsystem     : {rec.subsystem}",
        ]
        if rec.class_name:
            if rec.this_singleton:
                lines.append(
                    f"// C++ Class     : {rec.class_name} (Singleton `this` / ECX = 0x{rec.this_singleton:08x})"
                )
            else:
                lines.append(f"// C++ Class     : {rec.class_name}")

        if rec.callers:
            caller_strs = []
            for c_va in rec.callers[:12]:
                c_rec = self.functions.get(c_va)
                c_name = c_rec.resolved_name if c_rec else f"0x{c_va:08x}"
                caller_strs.append(f"{c_name}@0x{c_va:08x}")
            if len(rec.callers) > 12:
                caller_strs.append(f"... (+{len(rec.callers) - 12} more)")
            lines.append(f"// Callers ({len(rec.callers):>2})  : {', '.join(caller_strs)}")

        if rec.callees:
            lines.append(f"// 1-Hop Callee Cheat Sheet ({len(rec.callees)} callees):")
            for callee_va in rec.callees[:35]:
                callee_rec = self.functions.get(callee_va)
                if callee_rec:
                    summary = self._build_one_line_summary(callee_rec)
                    lines.append(
                        f"//   -> 0x{callee_rec.hex_id} : {callee_rec.resolved_name:<36} {summary}"
                    )
            if len(rec.callees) > 35:
                lines.append(f"//   -> ... (+{len(rec.callees) - 35} more callees)")

        # List struct offsets accessed in this function
        all_ecx_offs = sorted(set(rec.ecx_writes.keys()) | set(rec.ecx_reads.keys()))
        if all_ecx_offs:
            cls = rec.class_name or "UnknownClass"
            known_cls_fields = self.struct_fields.get(cls, {})
            off_summaries = []
            for off in all_ecx_offs[:20]:
                rw = (
                    "R/W"
                    if (off in rec.ecx_writes and off in rec.ecx_reads)
                    else ("W" if off in rec.ecx_writes else "R")
                )
                if off in known_cls_fields:
                    _, fname, _ = known_cls_fields[off]
                    off_summaries.append(f"+0x{off:X}:{fname}({rw})")
                else:
                    off_summaries.append(f"+0x{off:X}({rw})")
            if len(all_ecx_offs) > 20:
                off_summaries.append(f"(+{len(all_ecx_offs)-20} more)")
            lines.append(f"// `in_ECX` Fields: {', '.join(off_summaries)}")

        # Drift-free Call-Site ASM Arguments (solves Ghidra COM __stdcall ESP drift)
        if rec.call_sites:
            cs_lines = []
            for call_va, target_va, vtbl_info, ecx_desc, pushes in rec.call_sites:
                if target_va is not None:
                    c_rec = self.functions.get(target_va)
                    if c_rec and c_rec.resolved_name == "NoOpStub_Ret":
                        continue
                    t_name = c_rec.resolved_name if c_rec else self.known_func_names.get(target_va, f"0x{target_va:08x}")
                    push_str = f"push=[{', '.join(pushes)}]" if pushes else "push=[]"
                    cs_lines.append(f"//   @0x{call_va:08x} : {t_name} (ECX={ecx_desc}, {push_str})")
                elif vtbl_info is not None:
                    b_reg, v_off = vtbl_info
                    fx_m = D3DX_EFFECT_VTABLE.get(v_off)
                    dev_m = D3D9_DEVICE_VTABLE.get(v_off)
                    v_label = fx_m or dev_m or f"[{b_reg}+0x{v_off:x}]"
                    push_str = f"push=[{', '.join(pushes)}]" if pushes else "push=[]"
                    cs_lines.append(f"//   @0x{call_va:08x} : vtbl +0x{v_off:X} ({v_label}) ({push_str})")
            if cs_lines:
                lines.append(f"// Call-Site ASM Args ({len(cs_lines)} calls, drift-free x86 push order):")
                lines.extend(cs_lines[:22])
                if len(cs_lines) > 22:
                    lines.append(f"//   ... (+{len(cs_lines) - 22} more call sites in ../disasm/{rec.file_path.stem if rec.file_path else rec.hex_id}.asm)")

        lines.append("// === [MACRO DECOMPILATION SUMMARY END] ===")
        return "\n".join(lines)

    def _rewrite_c_body(
        self,
        rec: FunctionRecord,
        fun_replacements: dict[str, str],
        dat_replacements: dict[str, str],
    ) -> str:
        c_text = rec.raw_c_body
        if not c_text:
            return c_text

        try:
            from pc_tu_and_quality_scanner import humanize_function_c_body

            humanized = humanize_function_c_body(rec, self)
            rec.humanized_c_body = humanized  # type: ignore[attr-defined]
            return humanized
        except Exception:
            pass

        # Fallback if pc_tu_and_quality_scanner is unavailable
        cls_fields = self.struct_fields.get(rec.class_name or "", {})

        def replace_any_struct_field(m: re.Match[str]) -> str:
            full_expr = m.group(1)
            var_name = m.group(3)
            off_str = m.group(4)
            off = parse_hex_or_dec(off_str)
            if var_name == "in_ECX" and off in cls_fields:
                _, fname, _ = cls_fields[off]
                return f"{full_expr} /* {rec.class_name}::{fname} */"
            return full_expr

        c_text = RE_ANY_STRUCT_FIELD.sub(replace_any_struct_field, c_text)

        # Detect which local pointer variables in this function are ID3DXEffect* (call +0x98 SetMatrix, +0x78 SetFloat, +0x58 SetBool, or +0x50 SetValue)
        effect_vars: set[str] = set()
        for m_v in RE_COM_VTABLE_CALL.finditer(c_text):
            v_obj = m_v.group(2).strip()
            v_off = parse_hex_or_dec(m_v.group(3))
            if "6b26b4" not in v_obj.lower() and v_off in (0x50, 0x58, 0x68, 0x78, 0x80, 0x88, 0x98, 0xA0, 0xFC, 0x100):
                effect_vars.add(v_obj)

        # 2. Annotate DirectX 9 COM Vtable Calls `(**(code **)(*obj + 0xOffset))(args)`
        def replace_com_vtable(m: re.Match[str]) -> str:
            full_call = m.group(1)
            obj_expr = m.group(2).strip()
            off = parse_hex_or_dec(m.group(3))
            args_str = m.group(4)

            dev_method = D3D9_DEVICE_VTABLE.get(off)
            fx_method = D3DX_EFFECT_VTABLE.get(off)

            if not dev_method and not fx_method:
                return full_call

            # Disambiguate SetRenderState (+0xE4) and decode D3DRENDERSTATETYPE if possible
            if off == 0xE4 and dev_method and ("6b26b4" in obj_expr.lower() or "d3ddevice" in obj_expr.lower()):
                arg_parts = [a.strip() for a in args_str.split(",")]
                if len(arg_parts) >= 2:
                    try:
                        rs_id = parse_hex_or_dec(arg_parts[1])
                        rs_name = D3DRS_NAMES.get(rs_id)
                        if rs_name:
                            return f"{full_call} /* {dev_method}({rs_name}) */"
                    except Exception:
                        pass
                return f"{full_call} /* {dev_method} */"

            if "6b26b4" in obj_expr.lower() or "d3ddevice" in obj_expr.lower():
                label = dev_method or fx_method
            elif obj_expr in effect_vars or "300" in obj_expr or "354" in obj_expr or "effect" in obj_expr.lower() or "shader" in obj_expr.lower():
                label = fx_method or dev_method
            elif fx_method and not dev_method:
                label = fx_method
            elif dev_method and not fx_method:
                label = dev_method
            else:
                label = f"{fx_method} / {dev_method}"

            return f"{full_call} /* {label} */"

        c_text = RE_COM_VTABLE_CALL.sub(replace_com_vtable, c_text)

        # 3. Annotate raw `.rdata` string VAs, 4-byte packed ASCII tags, and IEEE-754 float hex literals
        def replace_hex_const(m: re.Match[str]) -> str:
            full_hex = m.group(0)
            val = int(m.group(1), 16)
            comment = decode_hex_constant_comment(val, self.strings_by_va, self.min_code_va, self.max_code_va)
            if comment:
                return f"{full_hex} /* {comment} */"
            return full_hex

        c_text = RE_HEX_CONST.sub(replace_hex_const, c_text)

        # 4. Replace `FUN_xxxxxxxx` tokens with resolved C identifiers
        def replace_fun(m: re.Match[str]) -> str:
            tok = m.group(0)
            return fun_replacements.get(tok, tok)

        c_text = RE_FUN_TOKEN.sub(replace_fun, c_text)

        # 5. Replace `DAT_xxxxxxxx` tokens with resolved global C identifiers
        def replace_dat(m: re.Match[str]) -> str:
            tok = m.group(0)
            return dat_replacements.get(tok, tok)

        c_text = RE_DAT_TOKEN.sub(replace_dat, c_text)

        return c_text

    # -----------------------------------------------------------------------
    # Step 6: Batch Digest Exporter, Live Completion Scorecard & Dataset JSONL
    # -----------------------------------------------------------------------
    def merge_external_symbols_file(self, json_path: Path) -> None:
        payload = json.loads(json_path.read_text(encoding="utf-8"))
        if isinstance(payload.get("meta"), dict):
            self.symbol_meta.update(payload["meta"])
        sg_added = 0
        fn_added = 0
        sf_added = 0
        gl_added = 0
        for k, v in payload.get("singletons", {}).items():
            va = parse_hex_or_dec(k)
            if isinstance(v, dict):
                self.singletons[va] = dict(v)
                sg_added += 1
        for k, v in payload.get("functions", {}).items():
            va = parse_hex_or_dec(k)
            self.known_func_names[va] = str(v)
            if va in self.functions:
                self.functions[va].resolved_name = str(v)
            fn_added += 1
        for k, v in payload.get("globals", {}).items():
            self.known_globals[parse_hex_or_dec(k)] = str(v)
            gl_added += 1
        for cls_name, f_map in payload.get("struct_fields", {}).items():
            for off_str, triple in f_map.items():
                if isinstance(triple, list) and len(triple) >= 3:
                    off_int = parse_hex_or_dec(off_str)
                    tup = (str(triple[0]), str(triple[1]), str(triple[2]))
                    self.struct_fields[cls_name][off_int] = tup
                    self.verified_struct_fields[cls_name][off_int] = tup
                    sf_added += 1
        print(
            f"[MacroDecompiler] Merged {fn_added} functions, {sg_added} singletons, {sf_added} struct fields, "
            f"{gl_added} globals from {json_path.name}"
        )

    def print_status_scorecard(self) -> dict[str, Any]:
        engine_limit = self.get_engine_limit()
        by_sub: dict[str, dict[str, int]] = collections.defaultdict(
            lambda: {"tot": 0, "done": 0, "large": 0, "med": 0, "tiny": 0, "bytes": 0, "done_bytes": 0}
        )
        for va, rec in self.functions.items():
            if va >= engine_limit:
                continue
            s = by_sub[rec.subsystem]
            s["tot"] += 1
            s["bytes"] += rec.size
            if va in self.known_func_names:
                s["done"] += 1
                s["done_bytes"] += rec.size
            elif rec.size > 400:
                s["large"] += 1
            elif rec.size > 64:
                s["med"] += 1
            else:
                s["tiny"] += 1

        tot_fns = sum(v["tot"] for v in by_sub.values())
        done_fns = sum(v["done"] for v in by_sub.values())
        rem_large = sum(v["large"] for v in by_sub.values())
        rem_med = sum(v["med"] for v in by_sub.values())
        rem_tiny = sum(v["tiny"] for v in by_sub.values())
        tot_ver_fields = sum(len(m) for m in self.verified_struct_fields.values())

        print("=" * 94)
        print(
            f" LAYER 3 HUMAN/SEMANTIC VERIFICATION SCORECARD: "
            f"{done_fns}/{tot_fns} Engine Fns ({done_fns / max(tot_fns, 1) * 100:.1f}%) | "
            f"{tot_ver_fields} Verified Struct Fields"
        )
        print("-" * 94)
        print(f"{'Subsystem':20s} | {'Verified':>11s} | {'%':>6s} | {'TierA(>400B)':>12s} | {'TierB(65-400)':>13s} | {'TierC(<=64B)':>12s}")
        print("-" * 94)
        for sub in sorted(by_sub.keys()):
            v = by_sub[sub]
            pct = v["done"] / max(v["tot"], 1) * 100.0
            print(
                f"{sub:20s} | {v['done']:4d} / {v['tot']:4d} | {pct:5.1f}% | "
                f"{v['large']:12d} | {v['med']:13d} | {v['tiny']:12d}"
            )
        print("-" * 94)
        print(
            f"{'TOTAL ENGINE':20s} | {done_fns:4d} / {tot_fns:4d} | {done_fns / max(tot_fns, 1) * 100:5.1f}% | "
            f"{rem_large:12d} | {rem_med:13d} | {rem_tiny:12d}"
        )
        print("=" * 94)

        bullet_fns = sum(1 for va in self.functions if self._is_bullet_va(va))
        crt_fns = sum(1 for va in self.functions if self._is_crt_va(va))
        total_code_bytes = sum(r.size for r in self.functions.values())
        engine_code_bytes = sum(v["bytes"] for v in by_sub.values())
        verified_code_bytes = sum(v["done_bytes"] for v in by_sub.values())
        quarantine_code_bytes = max(0, total_code_bytes - engine_code_bytes)
        telemetry = {
            "binary_name": self.binary_name,
            "total_binary_functions": len(self.functions),
            "engine_functions": tot_fns,
            "verified_functions": done_fns,
            "middleware_functions": bullet_fns,
            "crt_functions": crt_fns,
            "total_code_bytes": total_code_bytes,
            "engine_code_bytes": engine_code_bytes,
            "verified_code_bytes": verified_code_bytes,
            "quarantine_code_bytes": quarantine_code_bytes,
            "singletons": len(self.singletons),
            "verified_struct_fields": tot_ver_fields,
            "remaining_tiers": {"tier_a_large": rem_large, "tier_b_med": rem_med, "tier_c_tiny": rem_tiny},
            "subsystems": {k: dict(v) for k, v in sorted(by_sub.items())},
            "updated_epoch": int(time.time()),
        }
        try:
            (self.macro_dir / "observer_telemetry.json").write_text(
                json.dumps(telemetry, indent=2) + "\n", encoding="utf-8"
            )
        except OSError:
            pass

        return {"tot": tot_fns, "done": done_fns, "by_sub": dict(by_sub)}

    def export_subsystem_digests(self, subsystem_name: str) -> None:
        engine_limit = self.get_engine_limit()
        digests_dir = self.macro_dir / ".digests"
        digests_dir.mkdir(parents=True, exist_ok=True)

        sub_recs = [
            r for va, r in sorted(self.functions.items())
            if va < engine_limit and r.subsystem.lower() == subsystem_name.lower()
        ]
        if not sub_recs:
            print(f"[Digest] No engine functions found for subsystem '{subsystem_name}'")
            return

        # Collect classes in this subsystem and build struct offset summary
        sub_classes = sorted({r.class_name for r in sub_recs if r.class_name})
        struct_summary_lines = [f"# Classes & Struct Offsets in `{subsystem_name}`", ""]
        for cls in sub_classes:
            ver_map = self.verified_struct_fields.get(cls, {})
            disc_map = self.class_fields.get(cls, {})
            all_offs = sorted(set(ver_map.keys()) | set(disc_map.keys()))
            if not all_offs:
                continue
            struct_summary_lines.append(f"## Class `{cls}` ({len(all_offs)} offsets)")
            for off in all_offs:
                if off in ver_map:
                    t_s, f_n, d_s = ver_map[off]
                    struct_summary_lines.append(f"- `+0x{off:X}`: [VERIFIED] `{t_s} {f_n}` ({d_s})")
                else:
                    info = disc_map[off]
                    cur = self.struct_fields.get(cls, {}).get(off, ("uint32_t", f"off_{off:X}", ""))
                    struct_summary_lines.append(
                        f"- `+0x{off:X}`: [UNVERIFIED -> `{cur[0]} {cur[1]}`] "
                        f"types={sorted(info['types'])} W={len(info['writers'])} R={len(info['readers'])}"
                    )
            struct_summary_lines.append("")

        tier_a = [r for r in sub_recs if r.va not in self.known_func_names and r.size > 400]
        tier_b = [r for r in sub_recs if r.va not in self.known_func_names and 64 < r.size <= 400]
        tier_c = [r for r in sub_recs if r.va not in self.known_func_names and r.size <= 64]

        def _format_fn_digest(recs: list[FunctionRecord], include_structs: bool) -> str:
            out: list[str] = []
            if include_structs:
                out.extend(struct_summary_lines)
            for r in recs:
                callees_str = ", ".join(
                    f"{self.functions[c].resolved_name}@0x{c:08x}" if c in self.functions else f"0x{c:08x}"
                    for c in r.callees[:10]
                )
                callers_str = ", ".join(
                    f"{self.functions[c].resolved_name}@0x{c:08x}" if c in self.functions else f"0x{c:08x}"
                    for c in r.callers[:8]
                )
                out.append(f"=== VA: 0x{r.hex_id} | Class: {r.class_name} | Cur: {r.resolved_name} | Size: {r.size}B ===")
                if callers_str:
                    out.append(f"Callers: {callers_str}")
                if callees_str:
                    out.append(f"Callees: {callees_str}")
                if r.strings:
                    out.append(f"Strings: {r.strings[:8]}")
                if r.iat_apis:
                    out.append(f"APIs: {r.iat_apis[:6]}")
                # Enriched C body (compact)
                body_lines = (r.raw_c_body or "").splitlines()
                if len(body_lines) > 160:
                    out.extend(body_lines[:110])
                    out.append(f"  /* ... ({len(body_lines) - 145} middle lines omitted in digest) ... */")
                    out.extend(body_lines[-35:])
                else:
                    out.extend(body_lines)
                out.append("")
            return "\n".join(out)

        p_a = digests_dir / f"{subsystem_name}_tierA_large.txt"
        p_b = digests_dir / f"{subsystem_name}_tierB_med.txt"
        p_c = digests_dir / f"{subsystem_name}_tierC_tiny.txt"
        p_a.write_text(sanitize_text_for_utf8(_format_fn_digest(tier_a, True)), encoding="utf-8")
        p_b.write_text(sanitize_text_for_utf8(_format_fn_digest(tier_b, False)), encoding="utf-8")
        p_c.write_text(sanitize_text_for_utf8(_format_fn_digest(tier_c, False)), encoding="utf-8")
        print(
            f"[Digest] Exported `{subsystem_name}` digests -> "
            f"TierA(>400B): {len(tier_a)} fns ({p_a.stat().st_size // 1024}KB), "
            f"TierB(65-400B): {len(tier_b)} fns ({p_b.stat().st_size // 1024}KB), "
            f"TierC(<=64B): {len(tier_c)} fns ({p_c.stat().st_size // 1024}KB)"
        )

    def export_training_jsonl(self, out_path: Path) -> int:
        out_path.parent.mkdir(parents=True, exist_ok=True)
        engine_limit = self.get_engine_limit()
        count = 0
        with out_path.open("w", encoding="utf-8") as fh:
            for va, rec in sorted(self.functions.items()):
                if va >= engine_limit or va not in self.known_func_names:
                    continue
                cls = rec.class_name or ""
                ver_cls_fields = self.verified_struct_fields.get(cls, {})
                used_offs = sorted(set(rec.ecx_reads.keys()) | set(rec.ecx_writes.keys()))
                verified_fields_out = {
                    f"0x{off:X}": list(ver_cls_fields[off])
                    for off in used_offs
                    if off in ver_cls_fields
                }
                record = {
                    "binary": "CC.exe" if self.is_argon5 else self.dump_dir.name,
                    "va": f"0x{rec.hex_id}",
                    "size": rec.size,
                    "input": {
                        "class_name": cls,
                        "singleton_va": f"0x{rec.this_singleton:08x}" if rec.this_singleton else None,
                        "subsystem": rec.subsystem,
                        "strings": rec.strings[:10],
                        "iat_apis": rec.iat_apis[:10],
                        "ecx_reads": [f"0x{o:X}" for o in sorted(rec.ecx_reads.keys())],
                        "ecx_writes": [f"0x{o:X}" for o in sorted(rec.ecx_writes.keys())],
                        "callee_classes": [
                            self.functions[c].class_name
                            for c in rec.callees[:12]
                            if c in self.functions and self.functions[c].class_name
                        ],
                        "raw_ghidra_c": rec.raw_c_body,
                    },
                    "output": {
                        "verified_name": self.known_func_names[va],
                        "verified_struct_fields": verified_fields_out,
                        "human_readable_cpp": getattr(rec, "humanized_c_body", rec.raw_c_body),
                    },
                }
                fh.write(json.dumps(record, ensure_ascii=False) + "\n")
                count += 1
        print(f"[Dataset] Exported {count} verified Layer-3 training examples -> {out_path} ({out_path.stat().st_size // 1024} KB)")
        return count


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Ghidra Macro Decompiler & Semantic Enricher: recovers C++ classes, singletons, struct layouts, global XREFs, and enriches decompiled .c files."
    )
    parser.add_argument(
        "dump_dir",
        type=Path,
        help="Path to the Ghidra dump directory (containing functions_index.json and decompiled/)",
    )
    parser.add_argument(
        "--notes",
        type=Path,
        action="append",
        default=[],
        help="Optional Markdown technical notes file(s) to harvest documented VAs and symbols from",
    )
    parser.add_argument(
        "--cpp",
        type=Path,
        action="append",
        default=[],
        help="Optional C/C++ hook source file(s) (e.g. cc_debug.cpp) to harvest function/singleton VAs from",
    )
    parser.add_argument(
        "--query",
        type=str,
        default=None,
        help="Fast query mode: pass a function VA (e.g. 0x004bab0c) or name substring to print its macro summary & C body info without re-enriching all files",
    )
    parser.add_argument(
        "--merge-symbols",
        type=Path,
        action="append",
        default=[],
        help="Merge verified functions/struct_fields/globals from one or more JSON files into symbols.json",
    )
    parser.add_argument(
        "--export-digest",
        type=str,
        action="append",
        default=[],
        help="Export compact Tier-A/B/C class digests for the given Subsystem name(s) into macro/.digests/",
    )
    parser.add_argument(
        "--status",
        action="store_true",
        help="Print Layer 3 verified completion scorecard across all subsystems",
    )
    parser.add_argument(
        "--skip-c-rewrite",
        action="store_true",
        help="Update symbols.json, headers, digests, and scorecard without rewriting all 4,164 .c files",
    )
    parser.add_argument(
        "--export-training-jsonl",
        type=Path,
        default=None,
        help="Export verified Layer 2 -> Layer 3 function/struct pairs as JSONL training data",
    )

    args = parser.parse_args()
    dump_dir = args.dump_dir.resolve()
    if not dump_dir.exists():
        print(f"[ERROR] Ghidra dump directory not found: {dump_dir}", file=sys.stderr)
        return 1

    if args.query:
        q = args.query.strip().lower()
        q_hex = q[2:] if q.startswith("0x") else q
        decomp_dir = dump_dir / "decompiled"
        mr_path = dump_dir / "macro" / "mod_readiness.json"
        mr_contracts = {}
        if mr_path.exists():
            try:
                mr_contracts = json.loads(mr_path.read_text(encoding="utf-8")).get("function_contracts", {})
            except Exception:
                pass

        matches: list[Path] = []
        queried_mid_va: int | None = None
        for c_file in sorted(decomp_dir.glob("*.c")):
            if q_hex in c_file.name.lower():
                matches.append(c_file)

        # Resolve mid-function VAs (e.g. `0x00433391` or `0x00494fc9`) via `functions_index.json`!
        if not matches and all(ch in "0123456789abcdef" for ch in q_hex) and len(q_hex) >= 6:
            cand_va = int(q_hex, 16)
            fidx_p = dump_dir / "functions_index.json"
            if fidx_p.exists():
                fidx_list = json.loads(fidx_p.read_text(encoding="utf-8"))
                for fit in (fidx_list if isinstance(fidx_list, list) else fidx_list.get("functions", [])):
                    fva_s = str(fit.get("address", "0"))
                    fva_i = int(fva_s, 16) if fva_s.startswith("0x") else int(fva_s)
                    fsz_i = int(fit.get("size", 0))
                    if fva_i <= cand_va < fva_i + max(fsz_i, 1):
                        queried_mid_va = cand_va
                        matches.extend(sorted(decomp_dir.glob(f"*_{fva_i:08x}.c")))
                        break

        if not matches:
            for c_file in sorted(decomp_dir.glob("*.c")):
                head = c_file.read_text(encoding="utf-8", errors="ignore")[:1800]
                if q in head.lower():
                    matches.append(c_file)
        if not matches:
            print(f"[Query] No function matching '{args.query}' found in {decomp_dir}")
            return 1

        for m_file in matches[:5]:
            fva_hex_tail = m_file.stem.rsplit("_", 1)[-1].lower()
            fc = mr_contracts.get(f"0x{fva_hex_tail}", {})
            txt = m_file.read_text(encoding="utf-8", errors="ignore")
            lines = txt.splitlines()
            print(f"=== {m_file.name} ({len(lines)} total lines) ===")
            if fc:
                eh = fc.get("entry_hook", {})
                print(
                    f"// [LAYER 4 MOD & HOOK CONTRACT] ABI={fc.get('calling_convention')} "
                    f"(ret_bytes={fc.get('ret_stack_bytes')}, uses_ecx={fc.get('uses_ecx_this')}) | "
                    f"EntryHook5B={eh.get('hookable_5b')} (nop_pad={eh.get('nop_pad')}, "
                    f"assert=[{eh.get('assert_bytes')}], pcrel_hazard={eh.get('pcrel_in_stolen')})"
                )
            for i, ln in enumerate(lines[:65], 1):
                print(f"{i:3d}: {ln}")
            if len(lines) > 65:
                print(f"... ({len(lines) - 65} more C lines in {m_file.name})")

        if queried_mid_va is not None:
            mr_builder = Path(__file__).resolve().parent / "mod_readiness_builder.py"
            if mr_builder.exists():
                import subprocess as _sp

                print()
                _sp.run([sys.executable, str(mr_builder), str(dump_dir), "--inspect-va", f"0x{queried_mid_va:08x}"], check=False)
        return 0

    # Auto-detect sibling technical notes and C++ hook files if not explicitly passed
    notes_paths = list(args.notes)
    cpp_paths = list(args.cpp)
    for parent in [dump_dir.parent, dump_dir.parent.parent, dump_dir.parent.parent.parent]:
        if parent.exists():
            for md_pattern in ("*GAME_MODDING*.md", "*TECHNICAL_NOTES*.md"):
                for md_cand in parent.glob(md_pattern):
                    if md_cand not in notes_paths:
                        notes_paths.append(md_cand)
            for cpp_cand in parent.glob("*.cpp"):
                if cpp_cand not in cpp_paths:
                    cpp_paths.append(cpp_cand)

    t0 = time.time()
    decompiler = MacroDecompiler(
        dump_dir=dump_dir,
        notes_paths=notes_paths,
        cpp_paths=cpp_paths,
    )
    decompiler.load_all_inputs()
    for sym_file in args.merge_symbols:
        if sym_file.exists():
            decompiler.merge_external_symbols_file(sym_file)
    decompiler.parse_decompiled_files()
    decompiler.propagate_classes_and_subsystems()

    if args.export_digest:
        for sub_name in args.export_digest:
            decompiler.export_subsystem_digests(sub_name)

    if args.status and args.skip_c_rewrite and not args.merge_symbols and not args.export_training_jsonl:
        decompiler.print_status_scorecard()
        return 0

    decompiler.write_macro_artifacts()
    if not args.skip_c_rewrite:
        decompiler.enrich_decompiled_c_files()
    else:
        try:
            from pc_tu_and_quality_scanner import build_pc_tus_and_readability_atlas

            build_pc_tus_and_readability_atlas(decompiler)
        except Exception as exc:
            print(f"[WARNING] PC TU & Readability Scanner skipped: {exc}", file=sys.stderr)

    default_dataset = (
        Path(__file__).resolve().parents[2]
        / "training_data"
        / "games"
        / "Chernobyl Commando"
        / "dataset"
        / "cc_argon5_layer3_verified.jsonl"
        if (decompiler.is_argon5 and decompiler.binary_name.lower() == "cc.exe")
        else None
    )
    dataset_out = args.export_training_jsonl or default_dataset
    if dataset_out:
        decompiler.export_training_jsonl(dataset_out)

    decompiler.print_status_scorecard()
    elapsed = time.time() - t0

    print("=" * 72)
    print(f"[MacroDecompiler] Completed in {elapsed:.1f}s!")
    print(f"  -> Architecture Atlas : {decompiler.macro_dir / 'MACRO_ARCHITECTURE.md'}")
    print(f"  -> Reconstructed C++  : {decompiler.macro_dir / 'reconstructed_structs.h'}")
    print(f"  -> Global Data XREFs  : {decompiler.macro_dir / 'global_data_xrefs.md'}")
    print(f"  -> Subsystem Guides   : {decompiler.subsystems_dir}")
    print(f"  -> Symbol Database    : {decompiler.macro_dir / 'symbols.json'}")
    print("=" * 72)
    return 0


if __name__ == "__main__":
    sys.exit(main())
