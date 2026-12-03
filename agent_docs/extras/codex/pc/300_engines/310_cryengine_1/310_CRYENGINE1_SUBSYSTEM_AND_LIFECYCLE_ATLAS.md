# 310 — CryEngine 1 Subsystem Architecture, Module Bases & Per-Frame Update Order

> **Dewey Shelf:** `300_engines/310_cryengine_1`
> **Companion API Bible:** [`311_CRYENGINE1_CPP_TO_LUA_API_BIBLE.md`](311_CRYENGINE1_CPP_TO_LUA_API_BIBLE.md) (`1,120` C++ $\rightarrow$ Lua methods + `394` C++ globals)
> **Companion Rendering & PostStep Spec:** [`316_CRYENGINE1_DYNAMIC_LIGHT_VISAREA_AND_POSTSTEP_SPEC.md`](316_CRYENGINE1_DYNAMIC_LIGHT_VISAREA_AND_POSTSTEP_SPEC.md) (`CDLight` `1ms` expiry, `VisArea` portals & `eUT_PhysicsPostStep` gating)

---

## 1. 32-Bit Retail Module Map & Crash Triage Preferred Bases

| Binary | Preferred Image Base | Source Directory | Core Interfaces |
| :--- | :--- | :--- | :--- |
| `Editor.exe` | `0x00400000` | *(Patched via `patch_sandbox_editor.py`)* | Sandbox 1 Editor host |
| `CryAISystem.dll` | `0x31000000` | `CryAISystem/` | `IAISystem`, `CAIObject`, `CPipeUser`, `CPuppet` |
| `CryEntitySystem.dll` | `0x32000000` *(verify per log)* | `CryEntitySystem/` | `IEntitySystem`, `CEntity` |
| `CryNetwork.dll` | `0x33000000` | `CryNetwork/` | `INetwork`, `IBitStream`, `CStaticCharCompressor` |
| `CryPhysics.dll` | `0x34000000` | `CryPhysics/` | `IPhysicalWorld`, `IPhysicalEntity` |
| `CryScriptSystem.dll` | `0x35500000` | `CryScriptSystem/` | `IScriptSystem`, `CScriptObject` (Lua 4.0 VM) |
| `CrySystem.dll` | `0x36500000` | `CrySystem/` | `ISystem`, `IConsole`, `ICryPak`, `ILog` |
| `FarCry.exe` | `0x37000000` | `FARCRY/` | `WinMain` bootstrapper |
| `XRenderD3D9.dll` | `0x38000000` | `RenderDll/XRenderD3D9/` | `IRenderer` Direct3D 9 backend (+ DXVK `d3d9.dll`) |
| `CryGame.dll` | Dynamic (`~0x59F00000`) | `utilities/src/CryGame/` *(compiled x86 + `.pdb`)* | `IGame`, `CXGame`, `CPlayer`, `CVehicle`, `CWeaponSystemEx` |

---

## 2. Exact Per-Frame Engine & Gameplay Update Sequence

Understanding **when** each subsystem ticks within a single frame prevents race conditions between C++ camera/weapon updates and Lua `Hud:OnUpdate`:

1. **`CSystem::Update` (`CrySystem/System.cpp`)**:
   - Updates `ITimer` (`_time`, `_frametime`), polls `CryInput` (`IInput` DirectInput8 events $\rightarrow$ `CGame::OnInputEvent` action map triggers).
   - Steps `CryMovie` (`IMovieSystem` active cutscenes).
   - Steps `CryPhysics` (`IPhysicalWorld::TimeStep`) $\rightarrow$ dispatches physics collision events (`EVENT_PHYS_COLLISION` $\rightarrow$ entity `OnContact` / `BaseProjectile`).
2. **`CEntitySystem::Update` (`CryEntitySystem/EntitySystem.cpp`)**:
   - Iterates active entities:
     - Calls Lua `Server:<State>:OnUpdate(dt)` and `Client:<State>:OnUpdate(dt)`.
     - Calls C++ container `IEntityContainer::Update()`:
       - For `CPlayer` (`XPlayer.cpp`): `ProcessMovements` $\rightarrow$ `UpdateWeapon` $\rightarrow$ `UpdateFirstPersonView` / `UpdateThirdPersonView` (camera & 3D FP weapon/phone/bandage animation update).
       - For `CVehicle` (`XVehicle.cpp`): wheel/buoyancy step, `UpdateWeaponPosAngl`.
     -Resolves hierarchy bindings (`CalculateInWorld` for children bound via `IEntity::Bind`, e.g., driver/gunner bound to `CVehicle`).
3. **`CAISystem::Update` (`CryAISystem/CAISystem.cpp`)**:
   - Evaluates sensory perception (sight/sound), selects goalpipes, calls `IPuppetProxy::UpdateMind` (`XPuppetProxy.cpp` $\rightarrow$ `CAIHandler` $\rightarrow$ Lua `Scripts/AI/Behaviors/*.lua` signals & `StartAnimation` movement/idle layers).
4. **`CXGame::Update` $\rightarrow$ `CClient::Update` $\rightarrow$ Lua `ClientStuff` & `Hud:OnUpdate` (`HudCommon.lua`)**:
   - Runs **after** entity & player updates, right before/during 2D HUD overlay pass:
     - `InventoryGrid:SyncFromPlayer(_localplayer)`
     - `Hud:UpdatePlayerHealthRegen` / `Hud:DrawRedEyeEffect` / `InventoryGrid:DrawQuickSlotHudBar`
     - `ClientStuff.vlayers:Update()` (`TacticalPhone`, `Binoculars`, `WeaponScope` overlays).
5. **3D Scene & First-Person Overlay Render (`Cry3DEngine::RenderScene` $\rightarrow$ `CPlayer::OnDraw`)**:
   - Draws terrain/visareas/entities, then draws 1st-person weapon (`m_stats.drawfpweapon`) and/or 3D `g_pTacticalPhoneChar` / `g_pBandageChar` in camera space.
