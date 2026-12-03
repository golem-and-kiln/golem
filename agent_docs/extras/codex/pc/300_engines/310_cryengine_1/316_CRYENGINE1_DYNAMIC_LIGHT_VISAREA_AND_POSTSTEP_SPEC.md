---
dewey_code: "316"
game_id: "far_cry"
shelf_tier: "300"
doc_kind: "compendium"
domain_id: "entity_physics"
title: "316 — CryEngine 1 Dynamic Light Lifecycle, VisArea Portals & PhysicsPostStep Update Spec"
summary: "Exact C++ reference for C3DEngine dynamic light 1ms expiry, e_dynamic_light_exact_vis_test invisiblebox.cgf carriers, VisArea DrawVolume_NotThisAreaOnlyLights unlit-mesh pitfalls, and CryEntitySystem eUT_PhysicsPostStep / bound-hierarchy frame gating."
tags:
  - "Crytek"
  - "2004"
  - "PC"
  - "Win32-x86"
  - "CryEngine-1"
  - "CryEngine-1.34"
  - "Lua-4.0"
  - "#3dengine"
  - "#dynamic-lights"
  - "#visareas"
  - "#entity-lifecycle"
tracked_files:
  - "utilities/reference_src/Cry3DEngine/3DEngineLight.cpp"
  - "utilities/reference_src/Cry3DEngine/VisAreas.cpp"
  - "utilities/reference_src/CryEntitySystem/EntityRender.cpp"
  - "utilities/reference_src/CryEntitySystem/EntitySystem.cpp"
  - "utilities/reference_src/CrySystem/ScriptObjectEntity.cpp"
  - "SCRIPTS/Default/Entities/Lights/DynamicLight.lua"
  - "SCRIPTS/Default/Entities/Elevators/AutomaticElevator.lua"
---

# 316 — CryEngine 1 Dynamic Light Lifecycle, `VisArea` Portals & `eUT_PhysicsPostStep` Spec

> **Dewey Shelf:** `300_engines/310_cryengine_1`
> **Primary Vanilla C++ & PAK Sources:** `Cry3DEngine/3DEngineLight.cpp`, `Cry3DEngine/VisAreas.cpp`, `CryEntitySystem/EntityRender.cpp`, `Cry3DEngine/ObjManDrawEntity.cpp`, `CryEntitySystem/EntitySystem.cpp`, `CrySystem/ScriptObjectEntity.cpp`, `CryGame/GameCallbacks.cpp`, `SCRIPTS/Default/Entities/Lights/DynamicLight.lua`, `SCRIPTS/Default/Entities/Elevators/AutomaticElevator.lua`

---

## Chapter 1 — `C3DEngine` Dynamic Light Lifecycle & `1ms` Frame Expiry

### 1.1 `Entity:AddDynamicLight` $\rightarrow$ `C3DEngine::AddDynamicLightSource`
When Lua calls `self:AddDynamicLight(vPos, fRadius, r, g, b, a, sr, sg, sb, sa, fLifeTime, ProjectorFov, objFile, bAffectsThisAreaOnly, bUsedInRealTime, ...)` (`CrySystem/ScriptObjectEntity.cpp:3757–3975`):
1. `CEntity::GetLight()` lazily allocates `CEntity::m_pDynLight` (`CDLight`) on the owning entity.
2. `ScriptObjectEntity.cpp` populates `m_Origin`, `m_fRadius`, `m_fBaseRadius`, `m_Color`, `m_SpecColor`, `m_fLifeTime`, and sets `DLF_THIS_AREA_ONLY` if `bAffectsThisAreaOnly != 0`.
3. It submits `*pDynLight` via `m_pISystem->GetI3DEngine()->AddDynamicLightSource(*pDynLight, m_pEntity)` (`3DEngineLight.cpp:259`), which copies the `CDLight` into `C3DEngine::m_lstDynLights` with `m_fStartTime = GetTimer()->GetCurrTime()`.

### 1.2 The `1ms` (`0.001f`) Expiry Rule & Linear Radius Decay
Every render frame inside `C3DEngine::UpdateLightSources()` (`Cry3DEngine/3DEngineLight.cpp:645–680`):
- **Immediate Deletion for `fLifeTime = 0` (`L649`)**:
  ```cpp
  if (pLight->m_fStartTime + pLight->m_fLifeTime + 0.001f < fCurrTime)
  {
      FreeLightSourceComponents(pLight);
      m_lstDynLights.Delete(i); i--;
      continue;
  }
  ```
  Both vanilla `DynamicLight.lua:216` and `AutomaticElevator.lua:159` pass `fLifeTime = 0`. Consequently, **every script-driven `CDLight` expires after `1 millisecond` and is deleted at the start of the next render frame** unless re-submitted on that exact render frame!
- **Why `fLifeTime > 0` Cannot Be Used for Steady Lights (`L661–672`)**:
  Whenever `pLight->m_fLifeTime > 0` and `!pLight->m_pShader`, `UpdateLightSources()` linearly shrinks the light's radius toward zero over `m_fLifeTime`:
  $$r(t) = r_{\text{base}} \cdot \left(1 - \frac{t - t_{\text{start}}}{t_{\text{life}}}\right)$$
  Steady script lights **must** therefore pass `fLifeTime = 0` and re-invoke `AddDynamicLight` on **every render frame**.

### 1.3 `ProjectorFov == 0` Cubemap Destruction Trap (`ScriptObjectEntity.cpp:3857–3863`)
In `CScriptObjectEntity::AddDynamicLight`:
- If `ProjectorFov == 0`, C++ sets `pDynLight->m_fLightFrustumAngle = 0` and **unconditionally overwrites `pDynLight->m_pLightImage = NULL`**, permanently wiping any cubemap/projector texture previously initialized by `CEntity::InitLight` (`LoadLight`).
- Omnidirectional point lights rely on `ProjectorFov = 0`; projective lights (`DLF_PROJECT`) must pass a non-zero `ProjectorFov` on every frame.

### 1.4 `e_dynamic_light_exact_vis_test` & the `invisiblebox.cgf` Carrier Idiom
In `C3DEngine::AddDynamicLightSource` (`3DEngineLight.cpp:303–307`):
- When CVar `e_dynamic_light_exact_vis_test` is non-zero, `AddDynamicLightSource` **rejects** the light outright if its owner `IEntityRender* pEnt` was not drawn within `MAX_FRAME_ID_STEP_PER_FRAME` (`2` frames):
  ```cpp
  if (GetCVars()->e_dynamic_light_exact_vis_test)
      if (GetFrameID() - pEnt->GetDrawFrame(0) > MAX_FRAME_ID_STEP_PER_FRAME)
          return;
  ```
- How vanilla `DynamicLight.lua` (`lighttype = 0`, no visible bulb mesh) satisfies this without rendering triangles:
  1. `DynamicLight:DisplayLightObject` loads `Objects/Editor/invisiblebox.cgf` into slot `0` and calls `self:DrawObject(0, 0)` (clearing `ETY_OBJ_INFO_DRAW`, while keeping a valid world `RenderBBox` registered in `CObjManager` / `CVisArea`).
  2. During scene traversal, `CObjManager::RenderObject` stamps `pEnt->GetDrawFrame(0)` and calls `CEntity::DrawEntity` (`CryEntitySystem/EntityRender.cpp:103, 177`), which updates `m_nLastVisibleFrameID = GetFrameID()` *before* skipping slots that lack `ETY_OBJ_INFO_DRAW`.

---

## Chapter 2 — `VisArea` Portal Light Culling vs. `DrawVolume_NotThisAreaOnlyLights` Unlit-Mesh Trap

### 2.1 `DLF_THIS_AREA_ONLY` Portal Culling (`3DEngineLight.cpp:340, 505–526`, `EntityRender.cpp:695–702`)
CryEngine 1 partitions indoor spaces into `CVisArea` volumes connected by portal quads (`m_lstConnections`):
- If `pLight->m_Flags & DLF_THIS_AREA_ONLY` (`bAffectsThisAreaOnly = 1`), `CheckLightVisibility` calls `pEnt->IsEntityVisAreaVisible()` with `bCheckPortals = false`, testing **only** whether the entity's current `CVisArea` was directly rendered by the camera. If an elevator cab or doorway light crosses into an adjacent shaft/corridor `VisArea` while the player looks across a portal boundary, the light snaps completely off.
- If `!(pLight->m_Flags & DLF_THIS_AREA_ONLY)` (`bAffectsThisAreaOnly = 0`), `3DEngineLight.cpp:340` & `507` pass `bCheckPortals = true` (`EntityRender.cpp:695–702`), traversing `1` portal hop (`m_lstConnections`) so the light illuminates neighboring `VisArea`s seamlessly.

### 2.2 The `CVisArea::DrawVolume_NotThisAreaOnlyLights` Black-Mesh Trap (`VisAreas.cpp:896–908`)
Whenever a rendered `CVisArea` (`pParent`) has an adjacent connected `CVisArea` whose connecting portal was not directly entered during portal traversal, `CVisArea::DrawVolume_NotThisAreaOnlyLights` scans `m_lstEntities[DYNAMIC_ENTITIES]` inside that neighbor:
```cpp
CDLight * pLight = pEntityRender->GetEntityRS()->pLight;
if (pLight && !(pLight->m_Flags & DLF_THIS_AREA_ONLY))
{
    Vec3d vBoxMin, vBoxMax;
    pEntityRender->GetRenderBBox(vBoxMin, vBoxMax);
    if (pParent->IsBoxOverlapVisArea(vBoxMin, vBoxMax))
        pObjManager->RenderObject(pEntityRender, 0, 0, false, rCam, 0, 0, 0, true, eSMapType);
}
```
Look closely at those arguments passed into `CObjManager::RenderObject` (`ObjManDrawEntity.cpp:624–625`):
- `nFogVolumeId = 0`, **`nDLightMask = 0`**, **`pvAmbColor = NULL` (`0,0,0`)**, **`pvDynAmbColor = NULL` (`0,0,0`)**!
- Crytek wrote this helper assuming only invisible `DynamicLight` entities (`DrawObject(0, 0)`) would own non-`DLF_THIS_AREA_ONLY` lights (solely to refresh their `GetDrawFrame(0)` timestamp).
- **If an entity with visible 3D geometry (`DrawObject(0, 1)`, such as `AutomaticElevator`'s `.cgf` cabin) owns a non-`DLF_THIS_AREA_ONLY` `CDLight`**, `DrawVolume_NotThisAreaOnlyLights` renders its 3D `.cgf` mesh into the frame buffer with **zero dynamic lights and zero ambient color — turning the entire 3D mesh pitch-black**!
- **Engine Architecture Law**: Never attach a non-`DLF_THIS_AREA_ONLY` `CDLight` directly to an entity that draws visible `.cgf`/`.cga` geometry. Always emit area-crossing dynamic lights from a separate `invisiblebox.cgf` (`DrawObject(0, 0)`) carrier entity.

---

## Chapter 3 — `CryEntitySystem` `eUT_PhysicsPostStep` & Bound-Hierarchy Gating

### 3.1 `CEntitySystem::UpdateEntity` Early-Out Gates (`CryEntitySystem/EntitySystem.cpp:689–708`)
During the main per-render-frame `CEntitySystem::Update()` pass (`EntitySystem.cpp:685–745`):
```cpp
if (ce->m_bIsBound)
    return;
if (ce->m_eUpdateVisLevel == eUT_PhysicsPostStep)
    return;
```
1. **Line `689` (`m_bIsBound`)**: Bound child entities are skipped in the top-level entity loop; they are updated **only** when their root parent executes `ce->UpdateHierarchy(ctx)` (`EntitySystem.cpp:708`).
2. **Line `691` (`eUT_PhysicsPostStep`)**: Entities configured with `self:SetUpdateType(eUT_PhysicsPostStep)` skip **both** `ce->Update(ctx)` **and** `ce->UpdateHierarchy(ctx)` on normal render frames!

### 3.2 High-Refresh-Rate Physics-vs-Render Starvation (`CryGame/GameCallbacks.cpp:119`)
`eUT_PhysicsPostStep` entities are updated exclusively inside `CXGame::OnPostStep` (`GameCallbacks.cpp:119`), a callback invoked by `CryPhysics` (`IPhysicalWorld::TimeStep`) only when a fixed physics sub-step completes (`~50–100 Hz`):
- At 2004-era `60 FPS`, `CryPhysics` stepped roughly once per render frame, masking the `1ms` `CDLight` expiry.
- At modern `120–500+ Hz` frame rates, `2` to `8` render frames execute between consecutive `OnPostStep` ticks. On every intermediate render frame where `CryPhysics` does not step:
  1. An `eUT_PhysicsPostStep` entity's Lua `OnUpdate` (`AutomaticElevator.lua:341` -> `DoWarnLight`) does **not** run, so its `fLifeTime = 0` `CDLight` is purged by `UpdateLightSources()` -> **violent strobe/flicker while moving**.
  2. Its `UpdateHierarchy(ctx)` **also** does not run, starving any bound child entities (e.g., `Levels/Archive` `AutomaticElevator12` `id=2976` with bound child `DynamicLight2991` `id=2991`) of their per-render-frame `OnUpdate` -> **bound cabin lights flicker whenever the parent `eUT_PhysicsPostStep` entity is active**.

---

## Chapter 4 — Vanilla Far Cry Elevator `.cgf` & `eUT_PhysicsPostStep` Census

Across all `881` scripts in `Vanilla/FCData/Scripts.pak` and all `20` Singleplayer campaign `mission_*.xml` archives:
- **`AutomaticElevator.lua` is the sole entity class in Vanilla Far Cry that calls `self:SetUpdateType(eUT_PhysicsPostStep)`** (`AutomaticElevator.lua:101`).
- None (`0 / 6`) of Far Cry's elevator `.cgf` models contain embedded static `ChunkType_Light` (`0xCCCC0009`) chunks; warning lights rely exclusively on a `'warnlight'` `ChunkType_Helper` node queried via `self:GetHelperPos("warnlight", 0)`:

| Elevator `.cgf` Asset (`FCData/Objects*.pak`) | `ChunkType_Light` | `'warnlight'` Helper | Notes |
| :--- | :---: | :---: | :--- |
| `Objects/indoor/lift/corp_lift.cgf` | `0` | Yes | Standard corporate/bunker cabin lift |
| `Objects/indoor/lift/lift_3x3x3m_button.cgf` | `0` | Yes | Industrial `3x3x3m` lift with `'warnlight'` |
| `Objects/indoor/lift/lift_3x3x3m_button_nolight.cgf` | `0` | **No** | Used by `Volcano` `AutomaticElevator5` (`id=33`); `bHasWarnLight="1"` is a silent vanilla no-op (`GetHelperPos` returns `nil`) |
| `Objects/indoor/lift/lift_3x3x3m_b.cgf` | `0` | Yes | Industrial `3x3x3m` variant B |
| `Objects/indoor/lift/superlift_7x7y.cgf` | `0` | Yes | Heavy cargo platform lift |
| `Objects/glm/ww2_indust_set1/lifts/reseach_lift.cgf` | `0` | Yes | WWII / Research cave freight lift |

---

## Chapter 5 — Z-Fail Stencil Shadow Volumes (`CStencilShadowEdgeDetector`, `ERF_SELFSHADOW`, & `DrawEntitiesLightPass`)

### 5.1 Z-Pass vs. Z-Fail Polarity Inversion in `CheckOrphanEdgeType` (`StencilShadowEdgeDetector.cpp:74–80, 291–312`)
- `CStencilShadowEdgeDetector::detectShadowFaces()` (`L74–80`) constructs **Carmack's Reverse (Z-Fail)** near and far shadow caps exclusively from **back-facing (`bit == 0`)** triangles (`AddFace(v0, v2, v1)`).
- However, `CStencilShadowEdgeDetector::CheckOrphanEdgeType(nFace0)` (`L291–312`, `Cry3DEngine.dll` VA `0x3003B1FC`, file offset `0x3B1FC`) retained legacy **Z-Pass** polarity:
  - `bit == 0` -> `nET_Interior` (`3`): emitted Z-Fail near/far caps **without** side quads along open mesh boundaries ($\partial V \neq \emptyset$).
  - `bit != 0` -> `nET_Boundary` (`0`): extruded uncapped side fins along front-facing open edges **without** near/far caps ($\partial V \neq \emptyset$).
- Mapping `bit == 0 -> nET_ReverseBoundary (1)` (`AddEdge(rEdge[1], rEdge[0])`) and `bit != 0 -> nET_Interior (3)` (`83 e0 fd 83 c0 03` -> `83 e0 02 83 c0 01`) matches `CheckEdgeType(bit0, bit1)` (`L257–271`) and closes every open-edged `.ccg`/`.cgf` shadow volume topologically ($\partial V = 0$).

### 5.2 Close-Range Multi-Shell Extrusion & `ERF_SELFSHADOW` Shadow-LOD Chord Artifacts
1. **Multi-Shell `.ccg` Point-Light Shattering (`ObjManDrawEntity.cpp:1306–1339`)**:
   - When a `DLF_CASTSHADOW_VOLUME` point light sits inside or centimeters from a multi-shell character mesh without a dedicated welded shadow hull (e.g., `hero.ccg` `LOD 0` = `2,450` faces with intersecting `hero_hair` hair cards and 2-sided `s_hero_tornsleeve` shirt shells, lit by `Volcano` `cs_light` at `z = 93.215m`), `CalculateEntityShadowVolumeExtent` clamps `fObjLightDist` to `0.01f` and saturates `fShadowVolumeExtent = 20.0f`, projecting self-overlapping sub-volumes (`stencil +2/+1/0/-1`) `20x`-magnified across the entire room.
   - Across all `20` Vanilla Far Cry campaign levels, `Training`, `Steam`, and `Dam` set `CastShadows="0" CastShadowMaps="1"` on their cutscene face lights; `Volcano`'s `cs_light` (`EntityId=334` in `doyle_dies`) is the **only** shadow-mapped cutscene light where `CastShadows="1"` (`ERF_CASTSHADOWVOLUME`) was accidentally left enabled. Notice also that `CScriptObjectEntity::AddDynamicLight` (`ScriptObjectEntity.cpp:3849–3850`) re-ORs `DLF_CASTSHADOW_VOLUME` from `m_pEntity->GetRndFlags() & ERF_CASTSHADOWVOLUME` every frame using `|=`, so disabling stencil shadows on a `DynamicLight` at runtime requires clearing **both** `ERF_CASTSHADOWVOLUME` on the `IEntity` and `DLF_CASTSHADOW_VOLUME` on `CDLight::m_Flags`.
2. **Shadow-LOD Chord Self-Shadowing (`CryModel.cpp:820`, `ObjManDrawEntity.cpp:789, 861`)**:
   - Character `.ccg` models with `2` LODs (e.g., `harlan.ccg`: `LOD 0 = 1,360` faces rendered, `LOD 1 = 668` faces extruded for stencil volumes) suffer chordal intersection when `ERF_SELFSHADOW` (`SelfShadowing="1"`) is enabled: coarse `LOD 1` triangles bulge outside curved `LOD 0` surfaces (`z_LOD1 < z_LOD0`), so `LOD 1`'s Z-Fail near cap `Z-Passes` (`KEEP`) while its far cap `Z-Fails` (`+1`), stamping triangular facets directly onto the lit character mesh.
3. **Runtime `e_stencil_shadows = 0` Lighting Blackout Trap (`3DEngineRender.cpp:387` & `ObjManDrawEntity.cpp:659`)**:
   - Never set `e_stencil_shadows = 0` at runtime after `DLF_CASTSHADOW_VOLUME` lights exist! `ObjManDrawEntity.cpp:659` strips `DLF_CASTSHADOW_VOLUME` light bits out of the base `DrawParams.nDLightMask` whenever `pLight->m_Flags & DLF_CASTSHADOW_VOLUME` **only** when `e_stencil_shadows != 0` — wait: `3DEngineRender.cpp:387` gates `DrawEntitiesLightPass()` on `if (GetCVars()->e_stencil_shadows)` while `CDLight::m_Flags` is cached per-frame; clearing `ERF_CASTSHADOWVOLUME` / `DLF_CASTSHADOW_VOLUME` directly on the light/entity instead keeps `nDLightMask` intact for full single-pass per-pixel Dot3 lighting.
