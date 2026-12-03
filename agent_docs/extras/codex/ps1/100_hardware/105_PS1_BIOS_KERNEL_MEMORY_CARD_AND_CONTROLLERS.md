---
dewey_code: "105"
game_id: "shared"
shelf_tier: "100"
doc_kind: "foundation_tome"
domain_id: "ps1_hardware"
title: "105 — PlayStation 1 BIOS Kernel Calls, Memory Card Format & SIO0 Controllers"
summary: "Reference for PS1 BIOS A0h/B0h/C0h dispatch vectors and FlushCache/Events, 128 KB Memory Card physical layout and XOR checksums, and SIO0 controller packet IDs, active-low masks, and DualShock protocol."
tags:
  - "PS1"
  - "BIOS"
  - "Memory-Card"
  - "Controller"
  - "SIO0"
  - "DualShock"
---

# 105 — PlayStation 1 BIOS Kernel Calls, Memory Card Format & `SIO0` Controllers

> **Applies To:** BIOS-level RE (`A(xx)/B(xx)/C(xx)` stubs in Ghidra), save-file parsers (`bu00:`/`bu10:`), controller input hooks, and PC save/gamepad HALs.

---

## Chapter 1 — PS1 BIOS Architecture (`A0h` / `B0h` / `C0h` Tables)

The `512 KB` BIOS at `0x1FC00000` exposes C-callable kernel functions via **three vector jump tables** stored inside the first `64 KB` of Main RAM (using `$t1` = function number, jumping to fixed stub addresses `0xA0`, `0xB0`, `0xC0`):

```asm
li    $t1, 0x44      # FlushCache = A0h vector #0x44
j     0x000000A0     # Kernel copies $t1 into jump table & executes
```

### Critical BIOS Vectors Seen in Every Retail Game

| Vector | ID | Name | Hardware / Engine Significance |
| :---: | :---: | :--- | :--- |
| **`A0h`** | `0x3F` | `printf(fmt, ...)` | Writes to DUART TTY (usually stripped/noop on retail BIOS, active in devkit/emulators!) |
| **`A0h`** | `0x44` | **`FlushCache()`** | Flushes 4 KB I-Cache via cache isolation bit. **Mandatory after overlay/code loads!** |
| **`A0h`** | `0x70`/`0x72` | `_bu_init()` / `_96_remove()` | Initializes `bu:` Memory Card / `cdrom:` BIOS filesystems |
| **`A0h`** | `0x96` | `AddCDROMDevice()` | Registers CD filesystem driver into kernel device table |
| **`A0h`** | `0x9F` | `SetMemSize(mb)` | Configures `RAM_SIZE` (2 MB vs 8 MB devkit) |
| **`B0h`** | `0x07` | `DeliverEvent(class, spec)` | Triggers BIOS software event handlers |
| **`B0h`** | `0x08`/`0x0A` | `OpenEvent` / `EnableEvent` | Registers IRQ / VSync / Memory Card / Pad completion callbacks |
| **`B0h`** | `0x12`/`0x13` | `InitPad` / `StartPad` | Old BIOS controller polling (`libapi`) |
| **`B0h`** | `0x32`..`0x36` | `open`/`read`/`write`/`close` | File I/O across `cdrom:` and **`bu00:` / `bu10:`** Memory Cards |
| **`B0h`** | `0x4A`..`0x4E` | `InitCARD`..`_card_status` | Low-level 128-byte Memory Card sector commands |
| **`B0h`** | `0x5B` | `ChangeClearPad(int)` | Acknowledges VBLANK IRQ in old BIOS pad handler |
| **`C0h`** | `0x0A` | `ChangeClearRCnt(t, flag)` | Controls whether BIOS Timer IRQ acknowledges automatically (`LIBETC` / `VSync` hook!) |
| **`Syscall`** | `$a0=1/2` | `EnterCriticalSection` / `ExitCriticalSection` | Software `syscall` (`$a0=1` disables interrupts via `COP0 SR`, `$a0=2` restores) |

*(Note: Most Psy-Q `.LIB` C functions—`strcpy`, `memcpy`, `rand`, `qsort` inside `LIBC`—are thin wrappers calling `A0h`/`B0h` BIOS routines! Only `LIBC2` compiles standalone implementations in RAM.)*

---

## Chapter 2 — Memory Card Physical Layout (`128 KB` = `16` Blocks × `8 KB` = `1,024` Frames)

PS1 Memory Cards (and raw `.mcr` / `.mcd` files) are exactly **`131,072` bytes (`128 KB`)**, organized into `16` logical **8 KB Blocks**, each containing `64` **128-byte Frames**:

### Card Header (`Block 0`, `8 KB`)
- **Frame `0` (`0x0000..0x007F`):** Magic `"MC"` (`0x4D, 0x43`), zero-padded, final byte `0x7F` = XOR checksum of bytes `0x00..0x7E`.
- **Frames `1..15` (`0x0080..0x07FF`):** Directory entries for Save Blocks `1..15` (`128` bytes each):
  - `+0x00 (u32)`: Allocation state (`0x51` = Start block in use, `0x52` = Link mid, `0x53` = Link end, `0xA0` = Free, `0xA1..A3` = Deleted)
  - `+0x04 (u32)`: File size in bytes (`multiples of 8192`)
  - `+0x08 (u16)`: Next linked block index (`0xFFFF` if last/single block)
  - `+0x0A (21 B)`: ASCII filename (`BASLUS-00707...`, starts with `BI`/`BA`/`BE` region + product ID!)
  - `+0x7F (u8)`: XOR checksum across bytes `0x00..0x7E`.

### Save Data Block (`Block 1..15`, Starts at `0x2000 * block_idx`)
- **`+0x000..0x07F` (`128 B` Save Header Frame):**
  - `+0x00 (2 B)`: Magic **`"SC"`** (`0x53, 0x43`)
  - `+0x02 (1 B)`: Icon frame count (`0x11` = 1 static, `0x12` = 2 frames, `0x13` = 3 frames)
  - `+0x03 (1 B)`: Block count (`1..15`)
  - `+0x04 (64 B)`: **Shift-JIS** game title string (`32` full-width Shift-JIS chars, null/space padded)
  - `+0x60 (32 B)`: **`16` × `ABGR1555` CLUT** shared by the save's `16×16` icons!
- **`+0x080..+0x1FF` (`1`–`3` × `128 B` Icon Frames):** `16×16` 4-bpp icon (`8` bytes/row $\times$ `16` = `128 B`, low nibble = left pixel).
- **`+0x200..end`:** Raw game save payload (typically includes an engine CRC/checksum inside game data!).
- **SDK Note (`libcard` vs `libmcrd`):** Older games use async BIOS events (`LIBCARD` / `InitCARD` / `StartCARD`), while post-1997 titles frequently use Psy-Q's cleaner `LIBMCRD` (`MemCardInit` / `MemCardReadFile` / `MemCardWriteFile`).

---

## Chapter 3 — `SIO0` Controllers & DualShock Protocol (`0x1F801040`)

PS1 speaks SPI-like serial bytes at `250 kHz` over `SIO0` (`PadInit` / `libpad`):

| Byte | Host $\rightarrow$ Controller | Controller $\rightarrow$ Host |
| :---: | :--- | :--- |
| `0` | `0x01` (Addr: Pad) *(or `0x81` = MemCard!)* | `0xFF` (Hi-Z) |
| `1` | `0x42` (Read Data + Motors) | **`ID` (`0x41` Digital, `0x73` DualShock Analog Red, `0x53` DualAnalog Green, `0x23` NegCon, `0x12` Mouse)** |
| `2` | `0x00` | `0x5A` (Ready sync byte) |
| `3..4` | Rumble Motor 1 (`00/01` small), Motor 2 (`00..FF` large) | **Buttons Low (`+3`) & High (`+4`) — ACTIVE LOW (`0` = Pressed, `1` = Released!)** |
| `5..8` | `0x00` (Multi-tap / DualShock) | `RX` (`+5`), `RY` (`+6`), `LX` (`+7`), `LY` (`+8`), centered at `0x80` (`0x00..0xFF`) |

### Standard 16-Bit Button Bitmask *(After Bitwise Inversion `~raw`)*
- `Bit 0` `SELECT`, `Bit 1` `L3`, `Bit 2` `R3`, `Bit 3` `START`
- `Bit 4` `UP`, `Bit 5` `RIGHT`, `Bit 6` `DOWN`, `Bit 7` `LEFT`
- `Bit 8` `L2`, `Bit 9` `R2`, `Bit 10` `L1`, `Bit 11` `R1`
- `Bit 12` `TRIANGLE`, `Bit 13` `CIRCLE`, `Bit 14` `CROSS`, `Bit 15` `SQUARE`

> **Active-Low Signature in Disassembly:** Reading raw BIOS `InitPad` buffers yields **`0xFFFF`** when nothing is pressed! Decompiled input loops almost always immediately invert (`pad = ~(*buf ^ 0)` or `^ 0xFFFF`) before edge-trigger math (`pressed = pad & ~prev_pad`).
