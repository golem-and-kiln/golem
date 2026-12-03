---
dewey_code: "320"
game_id: "shared"
shelf_tier: "300"
doc_kind: "engine_spec"
domain_id: "core_architecture"
title: "320 — Silden Argon Engine (Argon 4 / 5 / 5.1) Master Architecture & Singleton Atlas"
summary: "Shared engine encyclopedia for Silden's Argon 4/5/5.1 x86 engine family (Chernobyl: Terrorist Attack, Chernobyl Commando, Chernobyl Underground): static ECX singletons, EScene fixed object pools, VFS !opt cache rules, and binary config schemas."
tags:
  - "Silden"
  - "Play Publishing"
  - "Argon-Engine"
  - "Argon-4"
  - "Argon-5"
  - "Argon-5.1"
  - "PC"
  - "Win32-x86"
  - "MSVC-10.0"
  - "Direct3D-9"
  - "Bullet-Physics"
  - "#thiscall-ecx-singleton"
  - "#opt-xvx-cache-override"
---

# 320 — Silden Argon Engine (`Argon 4` / `5` / `5.1`) Architecture & Singleton Encyclopedia

## Chapter 1 — Engine Lineage & Static `ECX` Singleton Paradigm

Polish studio **Silden** evolved its proprietary **Argon Engine** across a tight x86 lineage:
- **Argon 4 (2011 — *Chernobyl: Terrorist Attack*)**: MSVC 9.0 (`/O2`), forward + bloom DX9 renderer, custom `ERigidBodyGauss` / `RagDoll` physics (`2,337` engine functions, `75` singletons).
- **Argon 5 (2013 — *Chernobyl Commando*)**: MSVC 10.0 (`/O1`), 4-cascade shadow mapping + HDR post-process, statically linked **Bullet Physics 2.x** (`2,290` engine functions, `73` singletons).
- **Argon 5.1 / `"Chernobyl 3"` (May 2013 — *Chernobyl Underground*)**: MSVC 10.0 (`/O1`), Light Pre-Pass deferred spotlight projector shadows + 64 volumetric cones + 3D curved Exosuit Visor HUD + tunnel critter AI (`2,356` engine functions, `71` singletons; `93.2%` binary-identical function graph to Argon 5).

Every subsystem is instantiated as a **fixed-address C++ global singleton in `.data`/`.bss`**, invoked via `mov ecx, <SingletonVA> ; call Class::Method`:
- **`EScene`**: Master scene graph (`203+` methods, `268` reconstructed fields). Owns **Slots `0..3399`** (`3,400` static/streamed `SceneObj` meshes) and **Slots `3400..3799`** (`400` skeletal `ESkinMesh` characters, weapons, and rotor rigs).
- **`EGame`**, **`EConsole`** (`!console.txt` logger), **`ERenderer`**, **`EShaderMgr`**, **`ETextureMgr`**, **`EFXMgr`**, **`CPhysics`**, **`CPlayerBase` / `CPlayer`**, **`CWeaponMgr`**, **`CItemMgr`** (`512` `CItem` slots), **`CBotMgr`** (`256` `CPostac` NPC slots), **`CQuestSystem`**, **`CTriggerMgr`**, **`CHud`**, **`CMenu`**, **`CSaveMgr`**, and **`CSoundMgr`**.

## Chapter 2 — Virtual File System (VFS) & The `!opt` Cache Trap

Argon resolves assets directly from loose game-root subdirectories (`scripts\`, `worlds\`, `models\`, `prefabs\`, `fx\`, `skins\`, `textures\`, `misc\`, `sprites\`, `sounds\`, `voices\`, `music\`, `save\`):
- **Critical `!opt\` Override Invariant**: Pre-optimized DirectX mesh caches (`!opt\*.xvx.x`) and prebaked lightmaps/bitmaps (`!opt\*.bm`) shadow loose `prefabs\*.X` meshes at load time. Whenever a `prefabs\*.X` mesh is modified, its matching `!opt\*.xvx.x` entry MUST be updated or removed or the engine will silently render stale geometry.
- **Plaintext Script Encodings**: `scripts\items.txt`, `scripts\multiple_objects.txt`, `scripts\postacie\*.txt`, and `scripts\quests\Level*.txt` are line-parsed by `CTextParser` (`CP1250` Polish comments/identifiers such as `bronie` = weapons, `postacie` = characters, `celuje` = ADS, `niesie` = hipfire, `opady` = precipitation).

## Chapter 3 — Startup Dialog Chain, `ar.cfg` & `save\video.cfg`

At startup (`WinMain` -> `EGame::MainLoopStep`), Argon executes `ar.cfg`, loads the `29`-byte binary `save\video.cfg` (`ERenderer::LoadVideoConfig`), and invokes two modal Win32 launcher dialogs (`EGame::ShowConfigDialog` `0x00402DE4` + `EGame::ShowOptionsDialog` `0x0040346E`, identical VAs in both `CC.exe` and `ChUnder.exe` because `0x00401000..0x00403800` precedes all modified translation units). Bypassing those two calls + calling `SetProcessDPIAware` and `GetSystemMetrics` in a file-backed `.text` cave delivers instant native-resolution borderless launch.
