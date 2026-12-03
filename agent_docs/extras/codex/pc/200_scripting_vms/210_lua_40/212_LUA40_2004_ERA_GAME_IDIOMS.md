# 212 — 2004-Era Game Studio Lua 4.0 Idioms & Performance Patterns

> **Dewey Shelf:** `200_scripting_vms/210_lua_40`
> **Purpose:** Write Lua 4.0 that looks, performs, and integrates like authentic 2003–2005 Crytek/AAA engine code — zero stop-the-world GC spikes, clean `mergef` inheritance, hot-reload safety, and rock-solid `OnSave`/`OnLoad` streams.

---

## 1. Zero-Allocation Frame Updates (Stop-The-World Mark & Sweep GC!)

Lua 4.0 uses a **non-incremental stop-the-world mark-and-sweep garbage collector** (incremental GC did not arrive until Lua 5.1 in 2006!).
- Allocating `{ x = 0, y = 0, z = 1 }` or concatenating strings every frame inside `OnUpdate`, `Hud:OnUpdate`, or `InventoryGrid:SyncFromPlayer` triggers visible micro-stutters whenever the GC threshold trips!
- **Era Idiom — Scratch Vector & Color Pools**:
  - Reuse global scratch vectors (`g_Vectors.temp_v1`, `g_Vectors.temp_v2`, `g_Vectors.up`, or a dedicated `self._tmpPos = { x=0, y=0, z=0 }` allocated once in `OnInit`/`OnReset`):
    ```lua
    -- GOOD (Zero per-frame table allocation):
    local vTmp = g_Vectors.temp_v1
    CopyVector(vTmp, self:GetPos())
    vTmp.z = vTmp.z + 1.5
    ```
  - Cache HUD format strings when underlying numbers (`ammo`, `health`, `armor`) haven't changed since last frame.

---

## 2. Prototype Inheritance via `merge` / `mergef` (Pre-Metatable OOP)

Without Lua 5.x `__index` metatables, 2004 CryEngine scripts build entity classes by shallow/deep copying base tables at script-load time:
```lua
Script:ReloadScript("Scripts/Default/Entities/Weapons/BaseProjectile.lua")

Rocket = {
    projectileObject = "Objects/weapons/Rockets/rocket.cgf",
    Param = { mass = 1, ... },
}
-- Copy missing methods/states from BaseProjectile into Rocket (recursive = 1):
mergef(Rocket, BaseProjectile, 1)
```
- **Crucial Consequence**: Because `mergef` copies functions at **load time**, patching a method on `BaseProjectile` *after* `Rocket` has already merged it will NOT update `Rocket` unless `Rocket.lua` is reloaded too! Edit base scripts before entity initialization or override neatly.

---

## 3. Hierarchical Server/Client Entity State Machines

CryEngine 1 entities separate multiplayer-ready authority (`Server`) and presentation (`Client`) across named states registered with `self:RegisterState("Idle")`, `self:RegisterState("Alive")`, `self:RegisterState("Dead")`, and switched via `self:GotoState("Alive")`:
```lua
MyEntity = {
    Properties = {
        bActive = 1,
        fRadius = 10.0,
    },
    Server = {
        OnInit = function(self)
            self:RegisterState("Idle")
            self:RegisterState("Active")
            self:GotoState("Idle")
        end,
        Idle = {
            OnBeginState = function(self) self:EnableUpdate(0) end,
            OnContact = function(self, collider) ... end,
        },
        Active = {
            OnBeginState = function(self) self:EnableUpdate(1) end,
            OnUpdate = function(self, dt) ... end,
        },
    },
    Client = { ... },
}
```
- **Performance Rule**: Always call `self:EnableUpdate(0)` (or `self:Activate(0)`) in idle states so thousands of dormant world entities do not run Lua `OnUpdate` every frame!

---

## 4. `OnSave(stm)` & `OnLoad(stm)` Bit-Stream Symmetry Law

`CScriptObjectStream` (`stm`) writes directly into the **bit-packed `CStream`** of the `.sav` file (`stm:WriteInt`, `stm:WriteFloat`, `stm:WriteBool`, `stm:WriteString`, `WriteToStream`/`ReadFromStream`):
1. **1-Bit Misalignment = Total Save Corruption**:
   - Every `OnLoad(self, stm)` **MUST** read the exact same types in the exact same order and count as `OnSave(self, stm)`.
   - Never add a raw `stm:ReadInt()` to `OnLoad` without preserving backward compatibility (`PATCH_1` / `OnLoadRELEASE` vs new saves), because shifting `CStream` by even **1 bit** scrambles every subsequent Huffman string and entity chunk in the `.sav` file!
2. **How to Add Mod State Safely Without Breaking Existing `.sav` Files**:
   - Pack extensible key-value tokens inside an **existing** serialized string field (such as `InventoryGrid`'s pipe-delimited `inv_str = "H=14,...|P1=1|DSS=1|DPR=1|..."`), where `DeserializeFromString` parses `KEY=VALUE` tokens by name and supplies safe defaults for older saves!
