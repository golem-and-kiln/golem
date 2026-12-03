---
dewey_code: "101"
game_id: "shared"
shelf_tier: "100"
doc_kind: "foundation_tome"
domain_id: "ps1_hardware"
title: "101 — PlayStation 1 Memory Map, MIPS R3000A CPU, Caches, IRQs & Root Counters"
summary: "Complete PS1 address map (KUSEG/KSEG0/KSEG1, 2 MB Main RAM, 1 KB Scratchpad, MMIO, 512 KB BIOS), LSI CW33300 R3000A pipeline rules, I-Cache FlushCache(), COP0 exceptions, IRQ0-IRQ10, and Root Counters 0-2."
tags:
  - "PS1"
  - "PSX"
  - "MIPS-R3000A"
  - "Memory-Map"
  - "Scratchpad"
  - "COP0"
  - "IRQ"
---

# 101 — PlayStation 1 Memory Map, MIPS R3000A CPU, Caches, IRQs & Root Counters

> **Applies To:** Every PlayStation 1 retail binary (`SLUS`/`SLES`/`SLPS`/`SCUS`/`SCES`/`SCPS`), BIOS routine, and fixed-address overlay.

---

## Chapter 1 — System Address Space & Memory Map (`2 MB RAM + 1 KB Scratchpad + 512 KB BIOS`)

The PlayStation 1 has **no hardware MMU/TLB** (COP0 contains status/exception/breakpoint registers only). Address translation consists solely of fixed top-3-bit windowing into a 29-bit physical bus:

| Virtual Window | Physical Range | Size | Caching | Purpose & Hardware Notes |
| :--- | :--- | :--- | :--- | :--- |
| `0x00000000..0x001FFFFF` (`KUSEG`) | `0x00000000..0x001FFFFF` | `2 MB` | Cached (I$) | Main RAM (mirrored up to `8 MB` bus space if unmasked; retail units have `2 MB`). |
| `0x00000000..0x0000FFFF` | `0x00000000..0x0000FFFF` | `64 KB` | Cached | Kernel, BIOS vectors (`0x80000080` exception stub), TCB/Event/EvCB tables. Do not overwrite! |
| `0x80000000..0x801FFFFF` (`KSEG0`) | `0x00000000..0x001FFFFF` | `2 MB` | Cached (I$) | **Primary user execution & link space** (`t_addr` typically `0x80010000`; stack commonly `0x801FFF00`). |
| `0xA0000000..0xA01FFFFF` (`KSEG1`) | `0x00000000..0x001FFFFF` | `2 MB` | Uncached | DMA/BIOS uncached RAM mirror. Note: PS1 has no D-cache for RAM, so KSEG0/KSEG1 differ mainly on BIOS/I-cache fetch! |
| `0x1F000000..0x1F0FFFFF` | `0x1F000000..` | `1 MB` | Uncached | Expansion Region 1 (Parallel port ROM / Action Replay / GameShark carts). |
| `0x1F800000..0x1F8003FF` | Inside CPU | `1 KB` | Fast SRAM | **Scratchpad (D-Cache SRAM):** zero-wait-state scratch RAM (`0x1F800000` or `0x9F800000`). **Trap:** CANNOT be accessed via `KSEG1` (`0xBF800000` fails/does not route to internal SRAM)! Only `KUSEG`/`KSEG0` reach Scratchpad! |
| `0x1F801000..0x1F802FFF` | I/O Bus | `8 KB` | Uncached | Memory-mapped hardware I/O registers (`KSEG1` `0xBF801000..` also aliases I/O). |
| `0x1FC00000..0x1FC7FFFF` | ROM | `512 KB` | Uncached (`0xBFC00000`) / Cached (`0x9FC00000`) | **Boot BIOS ROM.** CPU reset vector starts at `0xBFC00000`. |
| `0xFFFE0130` (`KSEG2`) | Inside CPU | `4 B` | — | Cache Control register (`0x0001E988` normal enabled state; controls I-cache + Scratchpad enable). |

### Key Hardware MMIO Base Addresses (`0x1F801000` Region)

| Base Address | Subsystem | Key Registers |
| :--- | :--- | :--- |
| `0x1F801000..0x1F801020` | Memory Control 1 & 2 | Expansion bases/delays, BIOS/CD/SPU waitstates, `0x1F801060` RAM_SIZE |
| `0x1F801040..0x1F80104E` | `SIO0` Controller / Memory Card | `JOY_DATA` (`+0`), `JOY_STAT` (`+4`), `JOY_MODE` (`+8`), `JOY_CTRL` (`+A`), `JOY_BAUD` (`+E`) |
| `0x1F801050..0x1F80105E` | `SIO1` Serial Link Cable | `SIO_DATA`, `SIO_STAT`, `SIO_MODE`, `SIO_CTRL`, `SIO_BAUD` |
| `0x1F801070` / `0x1F801074` | Interrupt Controller | **`I_STAT`** (status bits, acknowledge by writing `0` to target bit!) & **`I_MASK`** (enable mask) |
| `0x1F801080..0x1F8010FF` | DMA Controller (`DMA0`–`DMA6`) | 7 channels × `0x10` bytes + `DPCR` (`0x1F8010F0`) + `DICR` (`0x1F8010F4`) |
| `0x1F801100..0x1F80112F` | Root Counters (Timers `0..2`) | Timer 0 (`0x1F801100`), Timer 1 (`0x1F801110`), Timer 2 (`0x1F801120`) |
| `0x1F801800..0x1F801803` | CD-ROM Drive Controller | 4 banked 8-bit ports (`INDEX`/status, param/FIFO, request/mask, ack/IRQ) |
| `0x1F801810` / `0x1F801814` | **GPU** | `GP0` (commands/VRAM, write & read `GPUREAD`) / `GP1` (display control & `GPUSTAT`) |
| `0x1F801820` / `0x1F801824` | **MDEC** | Command/data parameter (`MDEC0`) & Control/Status (`MDEC1`) |
| `0x1F801C00..0x1F801FFF` | **SPU** | 24 voices × `0x10` bytes (`0x1F801C00..0x1F801D7F`) + global/reverb regs (`0x1F801D80+`) |

---

## Chapter 2 — MIPS R3000A Core (`CW33300`), Pipeline Hazards & Cache Realities

- **Clock & ISA:** `33.8688 MHz` (`768 × 44,100 Hz`), **MIPS I** little-endian, **zero hardware FPU (`COP1` absent — floats are `libgcc` software emulation!)**, hardware multiply/divide unit (`HI`/`LO`), plus **COP2 (GTE)** 3D vector engine.
- **Branch Delay Slot:** Every jump/branch (`j`, `jal`, `jr`, `jalr`, `beq`, `bne`, `bgez`, etc.) executes the instruction immediately following it **before** branching. Putting another jump/branch or `mfc0` hazard in a delay slot yields unpredictable hardware behavior.
- **Load Delay Slot (CRITICAL MIPS I RULE!):** Unlike R5900 (PS2) or MIPS II+, `lw`/`lh`/`lb`/`lhu`/`lbu` takes **1 cycle** before the loaded value is valid in the destination register. The instruction immediately following a load CANNOT safely read the loaded register (the hardware either sees the *old* value or, in `gcc`/`maspsx`, inserts a `nop` or schedules an independent instruction). Decompilers (`m2c`) sometimes confuse load-delay interleaving; `maspsx` explicitly emulates `ASPSX`'s load-delay slot scheduling!
- **Multiplier/Divider Asynchrony:** `mult`/`multu` (`~12–13` cycles) and `div`/`divu` (`~35` cycles) run asynchronously in the multiply/divide unit while the CPU continues executing non-`HI`/`LO` instructions. Reading `mfhi`/`mflo` before completion stalls the CPU automatically — compilers often fill slots between `div` and `mflo` or emit `break 7` / `break 0x1C00` divide-by-zero traps (on PS1, dividing by zero does **not** raise a CPU trap; `div` sets dummy results, so Sony's compiler emits explicit `bne $rt, $zero` + `break` guards).
- **No Native 64-Bit Registers, Unaligned Loads:** Only 32-bit GPRs (`$zero`..`$ra`); 64-bit types (`long long`) use GPR pairs. Unaligned 32-bit reads/writes compile to `lwl`/`lwr` and `swl`/`swr` pairs.
- **4 KB Instruction Cache & Overlay Coherency (`FlushCache()` Trap!):**
  - Main RAM writes from CPU stores or DMA updates **do NOT invalidate the 4 KB I-Cache**.
  - **Rule:** After loading a new stage overlay (e.g., `MAP0_S00.BIN`) from CD-ROM or decompressing code into `0x800C0000`, the game **MUST** call BIOS `FlushCache()` (`A(44h)`) or Psy-Q `EnterCriticalSection`+`FlushCache` before jumping to the new code! Skipping `FlushCache()` causes silent crashes on real PS1 hardware while often appearing to work in non-icache emulators!

---

## Chapter 3 — COP0 System Control, Exceptions & Hardware Interrupts (`I_STAT`/`I_MASK`)

### COP0 Registers Implemented on PS1
Only a subset of MIPS R3000A COP0 registers exist:
- `COP0 R3` (`BPC`), `R5` (`BDA`), `R6` (`JUMPDEST`), `R7` (`DCIC`), `R9` (`BDAM`), `R11` (`BPCM`): Hardware execution/data watchpoint breakpoint unit (widely used by debuggers and CodeBreaker/Action Replay).
- `COP0 R12` (`SR`): Status Register (`IEc` bit 0 = current interrupt enable, `KUc` bit 1, `SwC` bit 17 = Isolate Cache / Scratchpad bit used by `FlushCache`, `CU0`/`CU2` coprocessor enables). Note: `CU2` (bit 30) **MUST** be `1` or GTE (`COP2`) instructions throw Reserved Instruction exceptions!
- `COP0 R13` (`CAUSE`): Exception code (`bits 2..6`: `0` = Int, `4` = AdEL, `5` = AdES, `8` = Syscall, `9` = Breakpoint, `10` = RI, `12` = Overflow) and `BD` (bit 31 = exception occurred in branch delay slot!).
- `COP0 R14` (`EPC`): Return PC (subtract 4 if `CAUSE.BD == 1`).
- `COP0 R15` (`PRID`): Processor ID (`0x00000002`).

### Interrupt Status (`0x1F801070`) & Mask (`0x1F801074`) Bits

| Bit | IRQ | Source | Trigger Type | Common SDK Handler |
| :---: | :--- | :--- | :--- | :--- |
| `0` | `IRQ0` | **VBLANK** (~60 Hz NTSC / ~50 Hz PAL) | Edge (0$\rightarrow$1) | `VSyncCallback`, `VSync` |
| `1` | `IRQ1` | GPU (`GP0(1Fh)` command) | Edge | Rare custom GPU fences |
| `2` | `IRQ2` | **CD-ROM** (`INT1..INT5`) | Edge | `CdInit` / `CdRead` callbacks |
| `3` | `IRQ3` | **DMA** (ch completion when `DICR` enabled) | Edge | `DrawSyncCallback` |
| `4` | `IRQ4` | **Timer 0** (dotclock / pixel clock) | Edge | `RCnt` root counter 0 |
| `5` | `IRQ5` | **Timer 1** (Hblank / scanline) | Edge | `RCnt` root counter 1 |
| `6` | `IRQ6` | **Timer 2** (sysclock / sysclock÷8) | Edge | `RCnt` root counter 2, `StopCallback`/`SwEnterCriticalSection` profiling |
| `7` | `IRQ7` | Controller & Memory Card (`SIO0`) | Edge | Pad / MC polling |
| `8` | `IRQ8` | Serial Port (`SIO1`) | Edge | Link cable |
| `9` | `IRQ9` | **SPU** (Sound RAM address IRQ match) | Edge | Streamed SPU ring buffer triggers |
| `10` | `IRQ10` | Lightpen / Controller PIO | Edge | Guncon / Justifier |

**Hardware Ack Trap:** To acknowledge bit `k` in `I_STAT` (`0x1F801070`), write `~(1 << k)` (writing `1` does NOT clear it, and bitwise read-modify-write `I_STAT &= ~(1<<k)` risks accidentally clearing other pending IRQs!).

---

## Chapter 4 — Root Counters (`Timer 0`–`Timer 2`: `0x1F801100..0x1F80112F`)

Each of the 3 16-bit timers at `BASE = 0x1F801100 + N * 0x10` exposes:
- `BASE + 0x0`: **Counter Value** (`0..0xFFFF`, read/write low 16 bits)
- `BASE + 0x4`: **Counter Mode** (Bit 0 sync enable; Bits 1–2 sync mode; Bit 3 reset to 0 on Target vs `0xFFFF`; Bit 4 IRQ on Target; Bit 5 IRQ on `0xFFFF`; Bit 6 Repeat vs One-shot IRQ; Bits 8–9 clock source; Bit 11 reached target; Bit 12 reached `0xFFFF`)
- `BASE + 0x8`: **Target Value** (`0..0xFFFF`)

| Timer | Clock Sources (`Mode[8:9]`) | Typical Game Use |
| :--- | :--- | :--- |
| **Timer 0** | `0/2`: Sysclock (`33.87 MHz`), `1/3`: Dotclock | High-precision micro-profiling |
| **Timer 1** | `0/2`: Sysclock (`33.87 MHz`), `1/3`: **Hblank** (~`15.7 kHz` NTSC) | `VSync(mode)` frame-time tracking, scanline raster effects |
| **Timer 2** | `0/1`: Sysclock, `2/3`: **Sysclock ÷ 8 (`4.2336 MHz`)** | Audio/music sequencer tick (`Vsync` ÷ N or 60–240 Hz MIDI tick via `RCnt` `SetRCnt`/`StartRCnt`) |
