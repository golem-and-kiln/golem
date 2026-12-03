# 211 — Lua 4.0 C/C++ Embedding, Stack Marshalling & `ScriptObject` Dispatch

> **Dewey Shelf:** `200_scripting_vms/210_lua_40`
> **Purpose:** Prevents subtle parameter-shift crashes, `self = nil` errors, userdata tag corruption, and C++ $\leftrightarrow$ Lua memory leaks when writing C++ bindings or Lua callbacks.

---

## 1. The #1 C++ $\leftrightarrow$ Lua Dispatch Trap: `Table:Method(...)` vs `Table.Method(...)`

In Lua 4.0, `function Mission:OnInit()` is syntactic sugar for `function Mission.OnInit(self)` — **it expects `self` as hidden argument #1 on the Lua stack**.

However, C++ engine callers invoke Lua functions in **two completely different ways**:

1. **Method Call (Pushes `self` Table First — Entity & UI Callbacks)**:
   ```cpp
   pScriptSystem->BeginCall(pEntityTable, "OnInit");
   pScriptSystem->PushFuncParam(pEntityTable); // <-- param 1 = self!
   pScriptSystem->EndCall();
   ```
   - Lua definition **MUST** use colon `:` (`function MyEntity:OnInit()`) or explicit `(self)`.
2. **Namespace / Static Function Call (Does NOT Push `self` — e.g. CryEngine `Mission.OnInit` & `Mission.OnUpdate`!)**:
   ```cpp
   // In CXGame / CrySystem mission loading:
   pScriptSystem->BeginCall("Mission", "OnInit");
   pScriptSystem->EndCall(); // <-- ZERO params pushed! `self` is nil!
   ```
   - If you define `function Mission:OnInit()` with a colon `:`, **`self` is `nil`**, and writing `self.foo = 1` crashes during level load with:
     `attempt to index local 'self' (a nil value)`!
   - **Rule**: Always check how C++ (`BeginCall`) or existing scripts define a callback! For CryEngine `Mission` scripts (`Levels/<Map>/<Map>.lua`), `Mission` callbacks (`function Mission.OnInit()`, `function Mission.OnUpdate()`) are called **without `self`** (use dot `.` or guard `if self then`), whereas `Mission:Event_*(sender)` flowgraph handlers ARE called with `Mission` or check existing level `.lua` conventions!

---

## 2. How `_ScriptableEx<T>` & `IFunctionHandler` Work (`1`-Based Params!)

When Lua calls `Game:SetTacticalPhoneState(1, "fp", "instant")`:
1. Lua's `:` syntax pushes `Game` (`self`) onto Lua stack slot `1`, followed by `1`, `"fp"`, `"instant"` at Lua stack slots `2, 3, 4`.
2. `_ScriptableEx<CScriptObjectGame>::Thunk` intercepts the call, extracts `this` from `Game`'s hidden userdata tag, and shifts the visible `IFunctionHandler` index so that inside C++:
   - **`pH->GetParamCount()` == `3`** (excludes `self` ONLY when called with `:`; if Lua accidentally called `Game.SetTacticalPhoneState(1)` with a dot `.`, `Param1` shifts and `GetParamCount()` is off by 1!).
   - **`pH->GetParam(1, nActive)`** reads the **first user argument** (`1`).
   - **`pH->GetParam(2, szMode)`** reads `"fp"`.
   - **`pH->GetParam(3, szAnim)`** reads `"instant"`.
3. **Return Values**:
   - `return pH->EndFunction();` $\rightarrow$ returns `0` values (`nil` in Lua).
   - `return pH->EndFunctionNull();` $\rightarrow$ explicitly pushes `nil` (`1` return value).
   - `return pH->EndFunction(true);` $\rightarrow$ pushes integer/number `1` (`true` in C++ becomes truthy `1` in Lua 4.0; `false` in C++ becomes **`nil`** in `CryScriptSystem::EndFunction(bool)` — verify per overload because `EndFunction((int)0)` pushes **`0` which is TRUTHY in Lua 4.0**!).

---

## 3. Safe Table Iteration & Reference Lifetime in C++

1. **Always Release `HSCRIPTFUNCTION` Handles**:
   - Calling `pObj->GetValue("MyCallback", hFunc)` allocates a Lua registry reference. Failing to call `m_pScriptSystem->ReleaseFunc(hFunc)` leaks registry slots every call!
2. **`_SmartScriptObject` Stack Discipline**:
   - Construct `_SmartScriptObject pObj(m_pScriptSystem, true)` (`bCreateEmpty = true`) when reading an existing subtable via `GetValue("Properties", pObj)` so you don't allocate and immediately leak an unused Lua table on every lookup!
3. **`BeginSetGetChain()` / `EndSetGetChain()`**:
   - Batching multiple `SetValueChain` / `GetValueChain` calls keeps the Lua table pinned on the C stack and avoids `N` hash-table tag-method lookups per frame.
