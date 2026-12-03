---
dewey_code: "322"
game_id: "shared"
shelf_tier: "300"
doc_kind: "engine_spec"
domain_id: "physics_world_formats"
title: "322 — Silden Argon Engine Bullet Physics, World Formats (.w / .w.om / .bzr) & Quest Script VM"
summary: "Specification for Argon 5/5.1 Bullet Physics integration, 2D spatial bullet raycasting, .w level loader, CObjectMgr .w.om prop streaming & 4096x4096 impostor atlas, .bzr Bezier splines, Waynet .w.ai navigation, and scripts/quests/*.txt VM."
tags:
  - "Silden"
  - "Argon-Engine"
  - "Argon-5"
  - "Argon-5.1"
  - "Bullet-Physics"
  - "Quest-VM"
  - "#bullet-bvh-raycast"
  - "#impostor-atlas-streaming"
  - "#declarative-quest-script"
---

# 322 — Silden Argon Engine Bullet Physics, World Formats & Quest Script VM

## Chapter 1 — Dual Collision Architecture: `CPhysics` (Bullet 2.x) + `EIntersectSegment`

Argon 5/5.1 pairs two complementary collision engines:
1. **`CPhysics` (`btDiscreteDynamicsWorld` at `+0x58514`)**: Statically linked Bullet Physics 2.x (`btBvhTriangleMeshShape`, `btBoxShape`, `btRigidBody`) driving player capsule movement, grenade rigid bodies, and `CVehiclePhysics` wheel raycasts. Non-uniformly scaled `SceneObj` instances require scale-aware collision shapes so hitboxes match visual `.X` meshes.
2. **`EIntersectSegment` + `CAABBMgr` + `CCollisionMgr`**: Argon's fast 2D spatial grid and 100-triangle chunk AABB raycaster (`RaycastReq` / `RaycastHit`) used by hitscan bullets, AI line-of-sight checks, `EFXMgr::RaycastIntersection` floor hugging, and `CHud::UpdateShelterCheck` ceiling probes.

## Chapter 2 — World File Family (`.w`, `.w.om`, `.w.gen`, `.w.ai`, `.w.def`, `.bzr`)

`LoadLevelFile` (`23KB+` master loader) ingests a coordinated multi-file world package inside `worlds\`:
- **`Lxx.w`**: Primary binary/text hybrid scene graph, terrain sectors (`CTerrainMgr`), static `SceneObj` placements, and portal/light links.
- **`Lxx.w.om` (`CObjectMgr`)**: Streamed foliage/prop placement table governed by `scripts\multiple_objects.txt` distance radii; `flag=1` trees bake into a `4096x4096` impostor render-target atlas.
- **`Lxx.w.ai` & `Lxx.w.pth` (`CAINavDataMgr` / `Waynet`)**: AI waypoint connectivity graphs and patrol/tactical cover paths.
- **`Lxx.w.def` (`CLightDefMgr`)**, **`Lxx.w.grs` (`CGrassMgr` / `CGrassEngine`)**, **`Lxx.w.dst`**, and **`Lxx.bzr` (`CBezierMgr` / `CBezierPath` / `CBezierCam`)** for cutscene cameras and on-rails `drezin` / metro vehicles (`CMetroTrainMgr`).

## Chapter 3 — Declarative Mission Quest VM (`CQuestSystem` & `CTriggerMgr`)

`CQuestSystem` (`37` methods) + `CTriggerMgr` (`49` methods) + `CScriptVarsMgr` execute plaintext mission scripts in `scripts\quests\Level01.txt`..`Level10.txt`, evaluating declarative opcodes (`goto`, `set_warzone`, `enemies_dead`, `move_character`, `use`, dialogue WAV triggers via `CDialogueMgr`, and checkpoint triggers via `CSaveMgr`).
