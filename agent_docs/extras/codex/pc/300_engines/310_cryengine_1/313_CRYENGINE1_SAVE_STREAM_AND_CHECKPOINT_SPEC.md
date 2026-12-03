# 313 — CryEngine 1 `.sav` Binary Stream Format & Checkpoint Save/Load Specification

> **Dewey Shelf:** `300_engines/310_cryengine_1`
> **Forensic Decoder CLI:** `R:\AI Coding\Decompilation\PC Games\utilities\scripts\codex\cry_sav_inspector.py`
> **Primary C++ Source:** `utilities/src/CryGame/GameLoading.cpp`, `ScriptObjectGame.cpp`, `XPlayer.cpp`, `CryEntitySystem/EntityPesistence.cpp`

---

## 1. Exact Binary `.sav` Container & Bitstream Layout

Every Far Cry `.sav` file (`checkpoint_<level>_<mission>_<n>.sav`, `quicksave.sav`) is a **gzip-compressed `CStream` bit buffer** accompanied by an optional sibling `<savename>.jpg` screenshot:

| Offset / Stage | Encoding | Field | Notes |
| :--- | :--- | :--- | :--- |
| Outer Container | `gzip` (`RFC 1952`) | Compressed stream | Decompress with standard `gzip.decompress(raw_bytes)`. |
| Bytes `0..3` (`bits 0..31`) | `uint32` LE | `dwBitSize` | Total valid bits written into `CStream`. **`CStream` payload begins at `bit 32`!** |
| `CStream` Header | Huffman `str` | `SAVEMAGIC` | `"CRYLEVELSAVE"` (encoded via `CStaticCharCompressor` `dwCharStats` static Huffman tree, MSB-first bit reading). |
| | `int32` | `nVersion` | `PATCH2_SAVEVERSION` = `36` (`0x24`); `PATCH1_SAVEVERSION` = `35` (`0x23`). |
| | Huffman `str` x2 | `sLevel`, `sMission` | Lowercase level & mission names (e.g. `"dam"`, `"dam"`). |
| | `u8` x5 + `u16` | `hh, mm, ss, dd, mo, yyyy` | Local save wall-clock timestamp (`7` bytes). |
| | Huffman `str` | `sFilename` | Logical save name (e.g. `"checkpoint_dam_Dam_5"`). |
| | `int32` + Cookie `0x22` | `nEnt` | World entity count for loading progress bar. |
| Audio & CVars | `int32` (+ optional `CS_REVERB_PROPERTIES`) + Cookie `0x12` | `nPreset` | Current FMOD/EAX reverb environment. |
| | `int32 nCount` + `(str name, str val)` x `nCount` | `VF_SAVEGAME` CVars | Dumped by `CCVarSerializeGameSave` (~10 CVars: difficulty, AI accuracy, spec). |
| | `int32` + Cookie `0x3c` | `stats.nAllowedDeaths` | AI AutoBalance allowed-deaths counter. |
| Dynamic IDs | `int32 nDyn` + `int32 id` x `nDyn` + Cookie `61` | `dynSaveableEntities` | Reserves dynamic entity IDs (`~65470..65534`) via `MarkId` before spawning so dynamic entities keep their exact IDs! |
| Entity Chunks | Repeated `u8 CHUNK_ENTITY (1)` | Per-Entity Stream | `ClassId` (`IBitStream`), `EntityId` (`0` for `_localplayer`), `CEntity::Save` (local/world pos, angles, `m_idBoundTo`, physics, Lua `Properties`, Lua `OnSave(stm)`), plus `CPlayer::SaveGame` (`m_stats`, weapons, `OnSaveOverall`). |
| Player Camera | `u8 CHUNK_PLAYER (2)` | Local Player View | `EntityId` (`0`), `m_bFirstPerson` (`bool`), **world camera `Pos` & `Angles`** (`Vec3d` x2). |
| AI Chunks | Repeated `u8 CHUNK_AI (3)` | `SaveAIState` | Saved AFTER all entities so target references exist on `LoadAIState`. |

---

## 2. Exact `LoadFromStream_PATCH_1` Execution Order (`GameLoading.cpp:2792–3462`)

1. **Same-Level Entity Purge (`bSameLevel == true`, `lines 2940–2970`)**:
   - Iterates existing world entities and removes dynamic/killed entities before reconstructing saved state.
2. **Reserve `dynSaveableEntities` IDs (`MarkId`)**.
3. **Read `CHUNK_ENTITY` Loop (`lines 3060–3275`)**:
   - Spawns missing entities, calls `pEnt->LoadPATCH1(...)` (invokes Lua `OnLoad` / `OnLoadOverall`), and for `CPlayer` calls `pPlayer->LoadGame_PATCH_1(stm)` (invokes `BasicPlayer:OnPostLoadGame`).
   - **NOTE**: At this point, `pEnt->IsBound()` is **STILL FALSE** (`0`) even for entities saved inside vehicles (`m_idBoundTo != 0`)!
4. **Read `CHUNK_PLAYER` (`lines 3280–3340`)**:
   - Restores `m_bFirstPerson` and camera `Pos`/`Angles`.
5. **`PostLoad()` Loop (`lines 3428–3435`)**:
   - Calls `pEnt->PostLoad()` on every entity $\rightarrow$ **finally binds children to parents (`Bind(child, cBind)` $\rightarrow$ Lua `VC:OnBind` $\rightarrow$ `SetUser` $\rightarrow$ `CPlayer::EnterVehicle`)**!
6. **Read `CHUNK_AI` Loop (`LoadAIState`)**.

---

## 3. The 5 CryEngine 1 Checkpoint & Save Hazards (And Mandatory Safeguards)

1. **Hazard 1 — In-Flight Rockets Survive Checkpoint Reloads (`GameLoading.cpp:958, 2367, 2956`)**:
   - Vanilla Crytek code wrote `if (m_pWeaponSystemEx->IsProjectileClass(pClass->ClassId)) continue;` inside the `bSameLevel` entity purge loop, **leaving live rockets/grenades/mortar shells from before death flying in mid-air** on the reloaded checkpoint, AND serialized `BaseProjectile` (`EnableSave(1)`) into `.sav`!
   - **Rule**: Always destroy transient projectiles (`ClassId` `50..61, 63`, preserving `62=StickyExplosive`) on checkpoint load AND skip serializing them in `SaveToStream`.
2. **Hazard 2 — Dying During `GameEvent`'s 100ms Timer Creates Corpse/Playerless `.sav` (`GameEvent.lua:25`, `ScriptObjectGame.cpp:1821`, `GameLoading.cpp:399`)**:
   - `GameEvent:Event_Save` waits `100ms` (`SetTimer(100)`). If the player dies during those `100ms`, vanilla `TouchCheckPoint` overwrote `pPlayer->m_stats.health = 150` *before* calling `Save()`, bypassing `SaveToStream`'s `health <= 0` guard! Then `SaveToStream` saw `GetPhysics()->GetType() != PE_LIVING` (ragdoll) and **skipped writing `_localplayer` (`id=0`)**, creating a corrupt `.sav` (`player id=0 NOT FOUND`), OR saved a `"Dead"`-state zombie player inside an exploding vehicle!
   - **Rule**: `TouchCheckPoint` and `GameEvent:OnTimer` MUST abort if `!pPlayer->IsAlive() || pPlayer->m_stats.health <= 0` BEFORE modifying `health`, and `SaveToStream` MUST `return false` (never `continue`!) if `pPlayer->IsMyPlayer()` cannot be saved.
3. **Hazard 3 — Bound-Vehicle Local Seat Offset Clamped to Terrain Sky (`GameLoading.cpp:1234, 3228`)**:
   - Running `GetTerrainElevation(pos.x, pos.y)` on `id == 0` *before* `PostLoad()` treats local driver-seat offset `(-0.62, 0.19, 1.08)` as world `(0,0)` (elevation `449.75m` on `Dam`!), corrupting player coordinates to `+449.85m`.
   - **Rule**: Only run the local-player under-terrain clamp **after `PostLoad()`** and **only when `!pLocalPlayerEnt->IsBound()`**.
4. **Hazard 4 — 3D Overlay Globals & Vehicle Engine Health Desync on Load**:
   - Reset `g_bTacticalPhoneActive` / `g_bBandageAnimActive` instantaneously on `LoadFromStream*`, strip `29..34` mounted weapon IDs before `OnPostLoadGame` when unbound, and call `self.cnt:SetVehicleEngineHealth(self.fEngineHealth)` inside `VC:LoadCommon`.
5. **Hazard 5 — Ambush / Lethal-Impact Checkpoints**:
   - Defer `GameEvent` checkpoint saves briefly while the player's vehicle is exploding or an incoming rocket is within lethal blast radius, and grant a short post-checkpoint-load spawn grace (`_CheckpointSpawnGrace`) on both `_localplayer` and `_localplayer.theVehicle` so mid-combat checkpoints remain 100% survivable.


---

## 4. `CEntity::Save` / `Load` / `LoadPATCH1` State Persistence & Callback Dispatch (`EntityPesistence.cpp:502–633`)

1. **Both `OnSave` and `OnLoad` Must Exist (`EntityPesistence.cpp:530, 569`)**:
   - `CEntity::Save` checks `if (pStream && m_pSaveFunc && m_pLoadFunc)` before invoking Lua `OnSave(stm)`. Defining only one of the two silently skips **both** Lua callbacks while still writing C++ entity state!
2. **Automatic C++ State-Machine Index Persistence (`EntityPesistence.cpp:540–541, 580–581`)**:
   - Immediately **after** Lua `OnSave(stm)` returns, `CEntity::Save` writes `int nState = GetStateIdx()` to `stream`, and `CEntity::Load` calls `GotoState(nState)` immediately **after** Lua `OnLoad(stm)` returns.
   - Consequence: Multi-state Lua entities (such as `ProximityTrigger` with states `"Inactive"`, `"Empty"`, `"Occupied"`, `"OccupiedUse"`) automatically preserve their enabled/disabled state across `.sav` checkpoints even when `OnSave(stm)` only serializes `bTriggered` and `WhoID`.
3. **`Load` (`v0x24`) vs. `LoadPATCH1` (`v0x23`) Callback Precedence (`EntityPesistence.cpp:569–575, 610–623`)**:
   - Patch 1.3+ saves (`PATCH2_SAVEVERSION = 0x24`, loaded via `LoadFromStream_PATCH_1` -> `CEntity::Load`) unconditionally invoke `m_pLoadFunc` (`OnLoad`).
   - Patch 1.1 saves (`PATCH1_SAVEVERSION = 0x23`, loaded via `CEntity::LoadPATCH1`) check `m_pLoadPATCH1Func`, else `m_pLoadRELEASEFunc`, else `m_pLoadFunc` — meaning if an entity defines `OnLoadRELEASE` (1-field legacy reader, as in `ProximityTrigger.lua:89`) without `OnLoadPATCH1`, `LoadPATCH1` calls `OnLoadRELEASE` instead of `OnLoad`!
