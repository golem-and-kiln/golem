---
dewey_code: "202"
game_id: "shared"
shelf_tier: "200"
doc_kind: "sdk_decomp_spec"
domain_id: "ps1_decomp"
title: "202 — PS1 Compilers (Psy-Q CC1PSX / GCC 2.7.2 / 2.8.1), MASPSX & O32 ABI Matching"
summary: "Compiler flags, -funsigned-char and -fpcc-struct-return traps, MIPS O32 calling convention, -G8 vs -G0 small-data $gp layout, maspsx vs ASPSX transforms, and proven GCC 2.x byte-matching patterns."
tags:
  - "PS1"
  - "GCC-PSX"
  - "MASPSX"
  - "O32-ABI"
  - "Byte-Matching"
  - "Decompilation"
---

# 202 — PS1 Compilers (`CC1PSX` / `GCC 2.7.2` / `2.8.1`), `maspsx` & O32 ABI Matching

> **Applies To:** Byte-matching C compilation (`S3`) with vintage Cygnus/Psy-Q `cc1psx` / `gcc-2.7.2-cdk` / `gcc-2.8.1-psx` + `maspsx.py` (installed in `PC Games\utilities\bin\psx_tools\`).

---

## Chapter 1 — PS1 Compiler Zoo & Proven Retail Flag Sets

Most PlayStation 1 games were compiled with Sony's **Psy-Q `CCPSX`** (modified Cygnus **GCC `2.5.7`, `2.6.0`, `2.6.3`, `2.7.2`, `2.8.1`, or `2.95.2`**) targeting MIPS I little-endian (`-mips1 -mcpu=3000 -msoft-float`). A smaller subset used **Metrowerks CodeWarrior (`mwccpsx`)** or **SN Systems** C++ builds.

### Verified Working Flag Set (e.g. *Silent Hill* / Late Psy-Q 4.x)
```text
cc1psx.exe -O2 -mips1 -mcpu=3000 -w -funsigned-char -fpeephole -ffunction-cse \
           -fpcc-struct-return -fcommon -fverbose-asm -msoft-float -mgas -fgnu-linker -quiet
```
- **`-funsigned-char` (CRITICAL):** Psy-Q `cc1psx` treats bare `char` as **unsigned** (`lbu`) by default! If a modern header or decomp writes `char c` assuming signed (`lb` / `< 0`), byte-matching fails immediately—use explicit `s8` (`signed char`) vs `u8`/`char` (`unsigned`).
- **`-fpcc-struct-return`:** Functions returning structs larger than 4 bytes (or structs in general on old MIPS GCC) receive a hidden destination pointer in `$a0`, shifting user parameters to `$a1..$a3`!
- **`-ffunction-cse`:** Hoists repeated function addresses (or virtual/table calls) into `$s`-registers across calls.
- **`-G8` (Main EXE) vs `-G0` (Overlays):**
  - Resident executables commonly compile with **`-G8`** (`-G 8`), packing scalars/globals $\le 8$ bytes into `.sdata` / `.sbss` accessed in a single `lw $v0, off($gp)` instruction!
  - Relocatable overlays (`MAP0_S00.BIN`) commonly compile with **`-G0`** (`-G 0`) so overlays don't share mutable `$gp` small-data slots with the main EXE or with other overlays, forcing `lui`/`addiu` full 32-bit addressing inside overlays!
- **`gcc-2.7.2-win\cc1psx.exe` Quirk:** Requires `TMPDIR` set to a writable local scratch folder (e.g., `build\tmp`) on Windows, or compilation fails silently/errors on temp files.
- **Optimization Levels:** Early games / SDK debug leftovers sometimes use **`-O1`** or **`-O0`** (recognizable by excessive stack frame spills `$sp + 0x10` right after `$a0..$a3` arguments and zero instruction scheduling).

---

## Chapter 2 — MIPS O32 Calling Convention & Stack Frame Anatomy

| Registers | Name | Role in O32 ABI | Preserved Across `jal`? |
| :--- | :--- | :--- | :---: |
| **`$0`** | `$zero` | Hardwired constant `0` | — |
| **`$1`** | `$at` | Assembler temporary (used by `li`, `la`, `lw` macro expansion!) | Scratch |
| **`$2..$3`** | `$v0..$v1` | Return values (`64-bit` low=`$v0`, high=`$v1`) & scratch | No |
| **`$4..$7`** | `$a0..$a3` | First 4 32-bit arguments (args `5+` pushed at `$sp + 0x10`, `$sp + 0x14`, ...) | No |
| **`$8..$15, $24..$25`** | `$t0..$t9` | Caller-saved temporaries | No |
| **`$16..$23`** | **`$s0..$s7`** | Callee-saved locals (pushed in ascending order in prologue!) | **Yes** |
| **`$26..$27`** | `$k0..$k1` | Kernel / exception handler reserved (NEVER touch in user C!) | Kernel |
| **`$28`** | **`$gp`** | Global Pointer (`_gp`, base of `.sdata`/`.sbss` +/- `32 KB` window) | **Yes** |
| **`$29`** | **`$sp`** | Stack Pointer (`8-byte` aligned at call boundaries) | **Yes** |
| **`$30`** | **`$fp` / `$s8`** | Frame Pointer (or extra callee-saved `$s8` under `-fomit-frame-pointer` / `-O2`) | **Yes** |
| **`$31`** | **`$ra`** | Return Address (saved on stack by non-leaf functions) | **Yes** |

### O32 Argument Home Area (`0x10` Bytes Reserved by Caller!)
In O32, EVERY caller allocating a stack frame for a `jal` **always reserves at least `16` bytes (`0x00..0x0F`) at the bottom of its frame** (`addiu $sp, $sp, -(16 + locals)`), even when passing 0–4 arguments! Callees that take `&arg0` or spill `$a0..$a3` write them directly into `caller_sp + 0x00 .. 0x0C` (which equals `callee_sp + frame_size + 0x00` inside the callee!). When disassembly accesses `[frame_size + 0x0]($sp)`, it is reading or spilling **`arg0`**!

---

## Chapter 3 — Why **`maspsx`** Exists (Reproducing `ASPSX.EXE` Over GNU `gas`)

Sony's Psy-Q `ASPSX.EXE` assembler performed silent machine-level transforms on `cc1psx`'s `.s` assembly output that modern GNU `mips-linux-gnu-as` either does differently or omits:

1. **MIPS I Load-Delay Slot `nop`s:** Inserting mandatory `nop` after `lw`/`lh`/`lb` when the next instruction touches the loaded register (or disabling `gas` reorder traps).
2. **`div` / `divu` Divide-by-Zero `break` Expansion:** `ASPSX` expands integer division pseudo-ops into `bne $rt, $zero, +8; div ...; break 7` (controlled in `maspsx` via `--expand-div` / `--aspsx-version`).
3. **`$at` / Large-Offset Memory & `li` Expansions:** Turning `lw $v0, 0x8009ABCD` or `32-bit` immediates into exact `lui $at` + `ori`/`addu`/`lw` sequences matching `ASPSX`.
4. **GTE `cop2` Macro & Delay Handling:** Protecting `mfc2`/`mtc2` and `swc2`/`lwc2` timing around delay slots and `DIV` hazards.
5. **Section & `.rdata`/`.sdata` Alignment:** Matching Psy-Q's read-only string/float literal pooling and Shift-JIS encoding (`iconv`) quirks.

---

## Chapter 4 — Battle-Tested GCC `2.7.2` / `2.8.1` Matching Recipes

When `objdiff` shows only a register swap, extra `andi 0xFFFF`, or inverted branch, try these proven GCC `2.x` idioms before blaming the compiler version:

- **`s16` / `u16` Wrap-Around Arithmetic (`andi 0xFFFF` / `sll 16; sra 16`):**
  - If assembly computes `sll $v0, $v0, 16; sra $v0, $v0, 16`, a value was cast to `(s16)` mid-expression—not stored in an `s32`!
  - Conversely, extra `andi 0xFFFF` inside loops often disappears by using **`s32` / `int` loop counters** and casting `(u16)` only at array/struct stores.
- **`lbu` vs `lb` Boolean Tests (`(u8)x < 5` vs `(s8)x >= 0`):**
  - GCC `2.8` frequently compiles negative checks (`x < 0` on `s8`) with `lb` + `bltz` / `bgez`, while range checks `(u8)x < N` emit `lbu` + `sltiu`. Check `// match:` notes to record forced casts!
- **Loop Rotation (`do { ... } while (++i < n)` vs `for`):**
  - GCC `-O2` turns `while` / `for` loops into top-tested branches (`beq ...; nop`) + bottom `bne` back-edges OR skips the top guard entirely if the compiler proves `n > 0` (`do { ... } while (...)`). Swapping `for`/`do-while` transforms loop header layout instantly.
- **`switch` Statement Cutoff (`>= 4` vs `< 4` Dense Cases):**
  - `switch` with `>= 4–5` dense cases emits a `.rodata` jump table (`sltiu $at, ...; sll 2; lui/addu/lw; jr`). Missing `case` holes shift jump-table offsets—make sure `default:` and fallthroughs match exact `.rodata` word count!
- **Constant Multiplication Strength Reduction:**
  - Multiplying by `3, 5, 6, 9, 10, 12, ...` compiles into `sll` + `addu`/`subu` chains rather than `mult`. Keep clean source arithmetic (`idx * 28`), never hand-write `((idx << 3) - idx) << 2`!
- **Stubborn Regalloc & `decomp-permuter`:**
  - **Comma expressions, ternary `? :` vs `if/else`, declaration order of locals, and inline helpers** control GCC `2.8` register coloring (`$s0..$s7` vs `$t0..$t9`). When manually stuck after 3 tries, run **`decomp-permuter`** on `decomp.me` / locally rather than wasting hours guessing regalloc!
