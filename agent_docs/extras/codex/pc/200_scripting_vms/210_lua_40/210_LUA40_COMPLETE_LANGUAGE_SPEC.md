# 210 — Lua 4.0 Complete Language, Scoping, Tag-Method & Standard Library Specification

> **Dewey Shelf:** `200_scripting_vms/210_lua_40`
> **Reusable Across:** *Far Cry* (CryEngine 1), *Homeworld 2*, *Grim Fandango* / *Escape from Monkey Island*, *Psychonauts*, *Painkiller*, *MDK2*, *Baldur's Gate* Lua consoles, and all 2000–2004 Lua 4.0 titles.
> **Static Linter:** Always validate edited scripts with `R:\AI Coding\Decompilation\PC Games\utilities\scripts\lua_and_pak\lint_lua40.py`.

---

## 1. The 7 Fatal Lua 5.x Habits That Break Lua 4.0 Instantly

Modern LLMs are heavily pre-trained on Lua 5.1–5.4 / Luau. Writing any of the 7 constructs below in a Lua 4.0 engine causes **immediate parse errors or silent `nil` bugs**:

| # | Forbidden Lua 5.x Habit | What Happens in Lua 4.0 | Mandatory Lua 4.0 Syntax |
| :-: | :--- | :--- | :--- |
| **1** | `true` / `false` keywords | **There is NO boolean type in Lua 4.0!** `true` and `false` are uninitialized global variables evaluating to **`nil`**! `if flag == false` actually tests `if flag == nil`! | Use **`1`** for truthy and **`nil`** for falsy (`0` is **TRUTHY** in `if 0 then`! Only `nil` is falsy!). |
| **2** | Accessing outer `local` variables inside a nested `function` | **Compile Error:** `error: cannot access a variable in outer function`! Lua 4.0 does **NOT** have full lexical closures! | Store shared module/helper state in a **uniquely named global table** (e.g. `DamPhoneState.triggered = 1` or `MySystem._helper = function(...)`), OR pass values explicitly as parameters, OR use read-only `%var` upvalues (Section 2). |
| **3** | `local function Foo()` | **Syntax Error!** Lua 4.0 has no `local function` sugar (and even `local Foo = function()` cannot call `Foo` recursively OR be called from inner nested functions!). | Define module helpers as global functions or methods on a global namespace table: `function MyModule:Foo(...)` or `function MyModule_Foo(...)`. |
| **4** | Mixing list items and `key = val` with `,` in `{ "a", "b", k = 1 }` | **Syntax Error:** `'}' expected; last token read: '='`! | Separate the positional list part and record `key = val` part with a **semicolon `;`**: `{ "a", "b" ; k = 1 }`. |
| **5** | `#tbl` length operator | **Syntax Error!** `#` does not exist. | Use **`getn(tbl)`**! |
| **6** | `pairs(t)` / `ipairs(t)` | **Runtime Error:** `attempt to call global 'pairs' (a nil value)`! | Iterate tables directly: **`for k, v in tbl do ... end`** or numeric **`for i = 1, getn(tbl) do ... end`**. |
| **7** | `string.find`, `math.floor`, `table.insert`, `os.clock` | **Runtime Error:** stdlib namespace tables do NOT exist! | Use Lua 4.0 top-level globals: `strfind`, `strsub`, `strlen`, `format`, `gsub`, `floor`, `ceil`, `sqrt`, `sin`, `cos`, `abs`, `min`, `max`, `random`, `tinsert`, `tremove`, `sort`. |

---

## 2. Deep Scoping & Upvalue Rules (`%var`) in Lua 4.0

Understanding *why* Lua 4.0 rejects outer locals saves hours of debugging:

1. **Chunk-Level `local`s Are "Outer Locals" Too!**
   - In Lua 4.0, every `.lua` file is compiled as an anonymous top-level function ("main of file").
   - Therefore, writing at the top of a `.lua` file:
     ```lua
     -- BROKEN IN LUA 4.0:
     local MyState = { count = 0 }
     function Mission:OnInit()
         MyState.count = 1 -- ERROR: cannot access a variable in outer function; last token read: `MyState`
     end
     ```
     **fails at `ReloadScript` compile time!** Because `MyState` is a `local` of the file chunk, and `Mission:OnInit` is an inner function!
2. **Lua 4.0 `%upvalue` Syntax (Read-Only Snapshot)**:
   - Lua 4.0 only permits reading an immediately enclosing function's `local` by prefixing `%` (`local x = 5; f = function() return %x end`).
   - **Limitations of `%x`**:
     1. `%x` **cannot be assigned to** (`%x = 6` is a syntax error; though `%tbl.field = 6` mutates the table snapshot).
     2. `%x` **only reaches ONE enclosing function level** (cannot cross two nested functions!).
     3. `%x` binds the **value at function-creation time**, NOT a mutable box.
   - **Best Practice**: In multi-file game scripts that may also be hot-reloaded via `Script:ReloadScript(...)`, avoid chunk-level `local` state completely; use an explicit idempotent global table:
     ```lua
     MyFeatureState = MyFeatureState or { initialized = nil, count = 0 }
     ```
3. **Other Syntax Differences from Lua 5.x**:
   - **Long strings / block comments**: Only `[[ ... ]]` exists (and **cannot nest**; `--[=[ ... ]=]` with `=` signs does NOT exist in Lua 4.0!).
   - **Variadic functions (`...`)**: In `function Foo(a, ...)`, you **cannot** evaluate `...` directly as an expression! Lua 4.0 automatically packs variadic arguments into an implicit local table named **`arg`** (`arg[1]`, `arg[2]`, ..., `arg.n`). Forward varargs with `call(fn, arg)`.
   - **Single-line expressions / Ambiguous Call**: If a statement ends before `(`, Lua 4.0 parses `a = b \n (c).x()` as `a = b(c).x()`. Use `;` when in doubt.
   - **Bitwise operators**: Lua 4.0 has **no native `&`, `|`, `~`, `<<`, `>>`** operators (`^` is exponentiation!). Check whether the host engine exposes C globals (e.g., CryEngine 1 exposes `bor(a, b)`, `band(a, b)`, `bxor(a, b)`, or arithmetic powers of 2).
   - **Numeric truthiness trap**: **`if 0 then` is TRUE in Lua 4.0!** C++ bindings sometimes return `0` vs `1` (int) and sometimes `nil` vs `1` (`EndFunctionNull()` vs `EndFunction(true)`). Always write explicit numeric comparisons (`if (val and val ~= 0) then` or `if (hp <= 0) then`) when a C++ getter can return `0`!

---

## 3. Complete Lua 4.0 Standard Library Reference

### 3.1 Basic & Table Functions (`baselib`)
| Signature | Behavior & Notes |
| :--- | :--- |
| `type(v)` | Returns `"nil"`, `"number"`, `"string"`, `"table"`, `"function"`, or `"userdata"`. (Never `"boolean"`!) |
| `tonumber(e [, base])` | Converts string/number to number, or returns `nil`. |
| `tostring(e)` | Converts value to string. |
| `getn(t)` | Returns table length (`t.n` if number, else highest integer key count). |
| `tinsert(t, [pos,] val)` | Appends `val` (or inserts at `pos`) and updates `t.n`! |
| `tremove(t [, pos])` | Removes element (default last), shifts down, updates `t.n`, returns value. |
| `sort(t [, comp_fn])` | In-place sort (`comp_fn(a, b)` returns non-`nil` when `a < b`!). **Trap**: returning `false` (`nil`) works, returning `0` means **TRUE** (`a < b`) and corrupts `sort`! Always use `return a < b` (which evaluates to `1` or `nil` in Lua 4.0!). |
| `next(t, idx)` | Low-level table iterator (`idx = nil` for first key). |
| `foreach(t, fn)` | Calls `fn(k, v)` for all pairs; stops early if `fn` returns non-`nil`. |
| `foreachi(t, fn)` | Calls `fn(i, v)` for `i = 1..getn(t)`. |
| `getglobal(name)` / `setglobal(name, v)` | Dynamic global variable read/write (`globals()` returns the global table). |
| `rawget(t, k)` / `rawset(t, k, v)` | Bypasses tag methods (`gettable` / `settable`). |
| `call(fn, arg_table [, mode, errhandler])` | Protected/dynamic call (Lua 4.0 equivalent of `pcall` + `unpack`!). |
| `dostring(str)` / `dofile(path)` | Compiles & executes string/file *(often restricted/replaced by engine `Script:LoadScript`)*. |

### 3.2 String Library (`strlib`)
| Signature | Behavior & Notes |
| :--- | :--- |
| `strlen(s)` | Byte length of string `s`. |
| `strsub(s, i [, j])` | 1-based inclusive substring (negative indices count from end). |
| `strlower(s)` / `strupper(s)` | Case conversion. |
| `strbyte(s [, i])` / `strchar(c1, ...)` | ASCII byte $\leftrightarrow$ character conversion. |
| `strrep(s, n)` | Repeats string `s` `n` times. |
| `strfind(s, pattern [, init [, plain]])` | Returns `start_idx, end_idx [, captures...]`, or `nil`. Pass `1` as 4th arg for plain substring match! |
| `gsub(s, pat, repl [, max_n])` | Pattern replacement; returns `new_str, count`. *(Note: Lua 4.0 uses `%1..%9` in replacement strings and `%d`, `%a`, `%s`, `%w`, `%-` in patterns — NO `%f[]` frontier pattern).* |
| `format(fmt, ...)` | `sprintf`-style formatting (`%d`, `%f`, `%.2f`, `%s`, `%x`, `%q`). |

### 3.3 Math Library (`mathlib`) — **NOTE: Trigonometric Functions Use DEGREES in Vanilla Lua 4.0!**
> **CRITICAL LUA 4.0 TRAP**: In standard Lua 4.0 (`lmathlib.c`), **`sin(x)`, `cos(x)`, `tan(x)`, `asin(x)`, `acos(x)`, `atan(x)`, and `atan2(y, x)` operate in DEGREES (`0..360`), NOT radians**, unless overridden by the host engine! Always check `sin(90)` vs `sin(1.5707)` or `deg`/`rad` in the engine (`CryScriptSystem` keeps standard Lua 4.0 degree trig; `PI` is `3.14159...` and `rad(deg)` / `deg(rad)` convert between them!).

| Functions | Notes |
| :--- | :--- |
| `abs(x)`, `floor(x)`, `ceil(x)`, `mod(x, y)` | Note: `%` modulo operator does **NOT** exist on numbers in Lua 4.0 (`%` is only upvalue prefix)! Always use **`mod(x, y)`**! |
| `sqrt(x)`, `exp(x)`, `log(x)`, `log10(x)` | Standard floating-point math (`x ^ y` is exponentiation). |
| `min(x, ...)`, `max(x, ...)` | Multi-argument minimum / maximum. |
| `sin(deg)`, `cos(deg)`, `tan(deg)`, `asin(v)`, `acos(v)`, `atan(v)`, `atan2(y, x)` | **Degrees** in Lua 4.0! |
| `deg(r)` / `rad(d)` | Radians $\leftrightarrow$ degrees conversion. |
| `random([m [, n]])`, `randomseed(s)` | Pseudo-random generator (`random()` $\in [0,1)$, `random(n)` $\in [1..n]`, `random(m,n)` $\in [m..n]$). |

---

## 4. Tag System (Lua 4.0's Predecessor to Metatables)

Lua 4.0 has **no `setmetatable` / `getmetatable` / `__index` tables**! Instead, it uses integer **Tags**:
- `newtag()` allocates a new unique integer tag ID.
- `settag(tbl, tag_id)` assigns that tag to a table; `tag(val)` returns a value's integer tag.
- `settagmethod(tag_id, event_name, fn)` / `gettagmethod(tag_id, event_name)` hooks operations (`"index"`, `"gettable"`, `"settable"`, `"add"`, `"sub"`, `"mul"`, `"div"`, `"pow"`, `"unm"`, `"lt"`, `"concat"`, `"gc"`, `"function"`).
- **C++ Host Engines** (including CryEngine 1's `CryScriptSystem`) heavily use custom tags + `"gettable"`/`"settable"`/`"gc"` tag methods on userdata/tables to bind C++ `IScriptObject` wrappers (`_localplayer.cnt`, `Game`, `System`, `g_Vectors`). Never call `settag` on an engine-owned entity or script object!
