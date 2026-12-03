# 312 — CryEngine 1 Entity Binding, Physics Types, Vehicles & Weapon System Spec

> **Dewey Shelf:** `300_engines/310_cryengine_1`

---

## 1. `IEntity` World vs Bound-Local Coordinates (`CEntity::Bind`)

One of the sharpest traps in `CryEntitySystem` (`Entity.cpp` & `EntityPesistence.cpp`):
- When an entity is **unbound** (`!pEnt->IsBound()`), `pEnt->GetPos(true)` and `pEnt->GetPos(false)` both return **world-space coordinates** `(x, y, z)`.
- When an entity is **bound** to a parent (`pParent->Bind(childId, cBind)` — such as `_localplayer` sitting in `Humvee0` (`id=318`)):
  - `m_bIsBound = 1`, `m_idBoundTo = 318`.
  - **`pEnt->GetPos(false)` returns LOCAL parent-relative seat offset** (e.g. `(-0.620, 0.194, 1.088)` for the Humvee driver seat!), whereas `pEnt->GetPos(true)` (default!) returns `m_realcenter` (world position computed by `CalculateInWorld()`).
  - **CRITICAL LOAD-TIME TRAP**: During `CEntity::LoadPATCH1`, `m_idBoundTo` is read from `CHUNK_ENTITY`, **but `m_bIsBound` remains `0` until `CEntity::PostLoad()` runs after ALL entities are spawned!**
  - Therefore, between `LoadPATCH1` and `PostLoad()`, calling `pEnt->GetPos()` on a bound entity returns the raw **local seat offset `(-0.62, 0.19, 1.08)`** while pretending it is world-space `(0, 0)`! Never clamp an entity's terrain elevation before `PostLoad()` completes and `!pEnt->IsBound()` is verified!

---

## 2. `CryPhysics` Entity Types (`pe_type`) & Ragdoll Transitions

| Constant | Value | Used By | Save/Gameplay Notes |
| :--- | :---: | :--- | :--- |
| `PE_NONE` | `0` | Triggers, non-physical markers | |
| `PE_STATIC` | `1` | Brushes, static props | |
| `PE_LIVING` | `2` | Alive `CPlayer` (human & AI puppets) | **When a player/AI dies**, `CreateLivingEntity` is replaced by **`PE_ARTICULATED` (ragdoll)**! Note: inside a vehicle, a player's `PE_LIVING` collider may be deactivated while bound. |
| `PE_RIGID` | `3` | Crates, barrels,boats | |
| `PE_WHEELEDVEHICLE` | `4` | `Humvee`, `Buggy`, `Forklift` | Driven by `CVehicle`; engine health tracked in Lua `self.fEngineHealth` AND C++ `CVehicle::m_fEngineHealth` (`SetVehicleEngineHealth`). |
| `PE_PARTICLE` | `5` | `Rocket`, `MutantRocket`, `Grenade`, `MortarShell` | Single-point ballistic/propelled physics (`BaseProjectile` / `BaseHandGrenade`). |
| `PE_ARTICULATED` | `6` | Dead ragdolls, hanging physics | `GameLoading.cpp` skips saving `CPlayer` entities whose physics type `!= PE_LIVING`! |

---

## 3. Weapon Class IDs & `CWeaponSystemEx::IsProjectileClass`

From `ClassRegistry.lua` (full 325-row catalog in [`411_CLASS_REGISTRY_AND_ENTITY_CATALOG.md`](../../400_game_indexes/410_far_cry/411_CLASS_REGISTRY_AND_ENTITY_CATALOG.md)):
- **Handheld Weapons**: `9=Machete` (`13` in weapon slot IDs — check `WeaponClassesEx` vs `ClassRegistry`), `10=Falcon`, `11=AG36`/`Shotgun` *(note: weapon class IDs in `m_mapPlayerWeapons` come from `CWeaponSystemEx` registration order: e.g., `10=Falcon`, `11=Shotgun`, `12=MP5`, `13=Machete`, `14=AG36`, `15=SniperRifle`, `16=OICW`, `18=RL`, `19=P90`, `20=M4`, `21=Shocker`, `22=Wrench`, `27=M249`)*.
- **Mounted & Vehicle Turret Weapon IDs (`29..34`)**:
  - `29 = Mortar`
  - `30 = MG` (standalone mounted minigun/vulcan)
  - `31 = VehicleMountedMG`
  - `32 = VehicleMountedRocketMG` (`Humvee`)
  - `33 = VehicleMountedRocket`
  - `34 = VehicleMountedAutoMG` (`BoatPatrol` / `Buggy`)
  - **Rule**: Class IDs `29..34` must **never** persist as handheld player weapons when on foot (`!m_pVehicle && !m_pMountedWeapon`).
- **Projectile Entity Class IDs (`ClassRegistry.lua` `50..63`)**:
  - Transient in-flight projectiles: `50=Rocket`, `51=Grenade`, `52=OICWGrenade`, `53=SmokeGrenade`, `54=HandGrenade`, `55=FlareGrenade`, `56=FlashbangGrenade`, `57=GlowStick`, `58=Rock`, `59=MutantRocket`, `60=MortarShell`, `61=AG36Grenade`, `63=VehicleRocket`.
  - Placed charge: `62=StickyExplosive` (throwable/placeable C4 explosive objective charge — preserve `62` across saves, purge transient flying projectiles!).

---

## 4. Vanilla `Game:CreateExplosion` -> `CXGame::CreateExplosion` Pipeline & Attribution Quirks

Every explosion in CryEngine 1 (`BaseProjectile`, `BaseHandGrenade`, `MutantRocket`, `PlaceableExplo`, `DestroyableObject`, `VehicleCommon:BlowUpServer`, `HeliCommon`, mines) passes an `ExplosionParams` table to `CScriptObjectGame::CreateExplosion` (`ScriptObjectGame.cpp:3071–3135` in `reference_src`) -> `CXGame::CreateExplosion` (`GameMisc.cpp:225–406` in `reference_src`):

1. **Linear Falloff & Hardcoded `mat_flesh` Hit Material (`GameMisc.cpp`)**:
   - Physics blast occlusion and impulse run twice via `IPhysicalWorld::SimulateExplosion` (first building the occlusion map at `nOccRes`, then after `OnDamage` reusing `nOccRes = -1` so ragdolls spawned during `OnDamage` receive blast impulse!).
   - Damage queries `GetEntitiesInBox` (`radius` AABB), measures surface distance `fDistance = max(0, (pos - pIEntity->GetPos()).Length() - pIEntity->GetRadiusPhys())`, and computes linear falloff `curDamage = fDamage * (1.0f - fDistance / radius)`.
   - Every explosion `pTable` hardcodes `explosion = true`, `damage_type = "normal"`, `ipart = -1`, and `target_material = m_XSurfaceMgr.GetMaterialByName("mat_flesh")`.
2. **Three Sharp Vanilla Attribution & Stack-Garbage Bugs**:
   - **Bug A — Uninitialized `nID` & Null `pShooter` Dereference (`ScriptObjectGame.cpp:3084–3116`, `GameMisc.cpp:403`)**:
     - Vanilla `CScriptObjectGame::CreateExplosion` declares `int nID;` uninitialized on the stack and calls `pObj->GetValue("shooter", *pTempObj); pTempObj->GetValue("id", nID); shooter = m_pEntitySystem->GetEntity(nID);` unconditionally! Whenever `ExplosionParams.shooter` is `nil`, `nID` retains stack garbage, and if `fTerrainDefSize > 0` while `shooter == NULL`, `GameMisc.cpp` executes `(pShooter->GetPos() - pos)` — an unguarded null-pointer dereference!
   - **Bug B — Missing `ExplosionParams.shooter` in `BaseHandGrenade:Launch` (`BaseHandGrenade.lua:252`)**:
     - Unlike `BaseProjectile:Launch` (`ExplosionParams.shooter = shooter`), vanilla `BaseHandGrenade:Launch` only sets `ExplosionParams.shooterid = shooter.id` (`ExplosionParams.shooter` remains `nil`)! As a result, player-thrown `HandGrenade`s arrive in `GameRules:OnDamage` with `hit.shooter == nil`, falling back to `ai_to_player_damage[6] = 0.5` instead of `player_to_ai_damage[6] = 1.0`.
   - **Bug C — Driven Vehicle Chassis Blowup Rewrites `shooter` to Driver (`VehicleCommon.lua:1824–1830`)**:
     - In `VC:BlowUpServer`, if a vehicle blows up without `self.shooterSSID` while occupied by a driver (`self.driverT.entity`), vanilla sets `ExplosionParams.shooter = self.driverT.entity` AND `ExplosionParams.weapon = self` (where `weapon` is the `CVehicle` container `CIT_IVEHICLE`). Any C++ logic inspecting `shooter == GetMyPlayer()` inside `CreateExplosion` must verify that `weapon` does **not** implement `CIT_IVEHICLE`, or an AI-destroyed vehicle will treat its own chassis explosion as a player-fired weapon!
