---
dewey_code: "301"
game_id: "shared"
shelf_tier: "300"
doc_kind: "format_and_porting_spec"
domain_id: "ps1_formats"
title: "301 — PS1 Executables (PS-X EXE), SYSTEM.CNF, Overlays & CD-ROM Archive Containers"
summary: "Byte-exact 2048-byte PS-X EXE header format, SYSTEM.CNF boot rules, fixed-address & XOR/LZ-encrypted overlay architectures, and CD-ROM container patterns (ISO9660, compiled-in LBA filetables, .HED/.WAD, aligned sectors)."
tags:
  - "PS1"
  - "PS-X-EXE"
  - "SYSTEM.CNF"
  - "Overlays"
  - "CD-ROM"
  - "Containers"
---

# 301 — PS1 Executables (`PS-X EXE`), `SYSTEM.CNF`, Overlays & CD-ROM Archive Containers

> **Applies To:** `S0`–`S2` disc intake (`ps1_exe_inspector.py`), ISO extraction (`dumpsxiso`), and overlay/container RE.

---

## Chapter 1 — `SYSTEM.CNF` & The `2,048`-Byte `PS-X EXE` Header

### 1. `SYSTEM.CNF` Boot Configuration
Found at the root of every retail PS1 ISO9660 filesystem (Mode 2 Form 1). Key fields:
- **`BOOT = cdrom:\SLUS_007.07;1`** *(or `SLES_*`, `SLPS_*`, `SCUS_*`, `SCES_*`, `SCPS_*`)*: Boot binary path (forward or backward slashes, `;1` ISO version suffix optional when parsed).
- **`TCB = 4` / `EVENT = 10` (hex `0x10`!):** Max BIOS Task Control Blocks & Events (read in hex by BIOS).
- **`STACK = 801FFF00`:** Initial `$sp` address assigned before jumping to `pc0`.
- *(If `SYSTEM.CNF` is missing on very early 1995 titles, the BIOS falls back to `cdrom:PSX.EXE;1`.)*

### 2. Byte-Exact `PS-X EXE` Header (`0x000..0x7FF`, `2,048` Bytes = 1 CD Sector)

| Offset | Type | Field | Description |
| :---: | :---: | :--- | :--- |
| `0x00` | `8 B` | **Magic** | **`"PS-X EXE"`** (`50 53 2D 58 20 45 58 45`) |
| `0x10` | `u32` | **`pc0`** | Initial Program Counter (`entry`, usually in `0x8001xxxx`) |
| `0x14` | `u32` | **`gp0`** | Initial `$gp` (`_gp` base for `.sdata`/`.sbss`, critical for Ghidra & `splat`!) |
| `0x18` | `u32` | **`t_addr`** | Destination RAM load address (commonly **`0x80010000`** or `0x80012000`) |
| `0x1C` | `u32` | **`t_size`** | Body byte size (`file_size - 0x800`), **must be multiple of `2048`** on hardware! |
| `0x20..0x27` | `2×u32` | `d_addr`, `d_size` | Usually `0` (`PS-X EXE` packs text+rodata+data contiguously at `t_addr`) |
| `0x28..0x2F` | `2×u32` | `b_addr`, `b_size` | `.bss` region hint (often `0`; BIOS does NOT always clear `.bss` automatically — check `crt0` / `__main` clearing loop!) |
| `0x30` | `u32` | **`s_addr`** | Stack top base (`0x801FFF00` override if non-zero) |
| `0x34` | `u32` | `s_size` | Stack size hint |
| `0x4C` | `ASCII` | **Region License** | `"Sony Computer Entertainment Inc. for North America area"` / `Japan area` / `Europe area` |
| **`0x800`** | `raw` | **Binary Payload** | Loaded straight into RAM at `t_addr` (`t_size` bytes)! |

---

## Chapter 2 — Fixed-Address, Encrypted & Compressed Overlays

Because `2 MB` Main RAM holds OS + frame buffers + heaps + audio/meshes, PS1 games swap code dynamically via **overlays**:

1. **Headerless Fixed-Address Binaries (`BODYPROG.BIN`, `MAP0_S00.BIN`, `OVL_*.BIN`):**
   - Have **NO `0x800` PS-X EXE header**! Byte `0x0` in the decrypted overlay maps directly to its fixed link RAM address (e.g., `0x80024000` for resident game engine, `0x800C0000` for current stage/screen).
   - Compiled with `-G0` so overlays don't collide in `$gp` small-data slots, yet link against absolute RAM symbol addresses of resident `MAIN` + Psy-Q (`lib_externs.ld`).
   - **Cache Trap:** Every overlay load **must** execute `FlushCache()` before calling the entry table!
2. **Header Tables at Offset `0` of Stage Overlays:**
   - Look at byte `0x00` of any area overlay: studios almost always place a dispatch `struct` of function pointers (`init`, `update`, `draw`, `cleanup`, event tables, `.rodata` area IDs) at `base + 0x00` so the core engine calls any loaded overlay identically through a single typed struct pointer!
3. **Encrypted or Compressed Overlays:**
   - Anti-tamper or CD-speed optimizations frequently XOR-mask or LZSS/RLE-compress overlays on disc (e.g. *Silent Hill*'s LCG XOR over `BODYPROG.BIN` and `B_KONAMI.BIN`: `seed = (seed + 0x01309125) * 0x03a452f7`, `word ^= seed`).
   - **Rule:** Either reverse the ~15-instruction decrypt loop right before `FlushCache()` in the boot `.exe`, or snapshot decrypted `2 MB` RAM directly from PCSX-Redux / DuckStation during runtime!

---

## Chapter 3 — Common CD-ROM Container & VFS Patterns

2x CD-ROM drives (`150 sectors/sec`) suffer multi-hundred-millisecond seek penalties when opening ISO9660 paths by name, driving four classic PS1 disc architectures:

| Container Archetype | Structure | How to Locate TOC / Extract |
| :--- | :--- | :--- |
| **1. Compiled-In LBA Filetable + Headerless Container (`SILENT.` / `HILL.`)** | Zero TOC inside archive! Filetable `(LBA, size_or_blocks, compressed_name, dir_idx)` is compiled straight into boot `.exe` `.data`! | Find sequential ascending LBA integers in `.data` of `SLUS_*` starting around CD data sector `24+`; reverse obfuscation/name packing (e.g. 6-bit packed 8-char names in *Silent Hill*). |
| **2. Paired `.HED` / `.WAD` or `.DIR` / `.BIN`** | Lightweight TOC header (`filename_hash`/`name`, `lba_or_byte_offset`, `size`) cached once at boot in RAM + single contiguous binary stream. | Parse index table in boot EXE / small `.HED` file; watch out for **2048-byte sector padding** between entries! |
| **3. Custom Sector Packs (`.DAT` / `.PAK` / `.PKB` / `.IMG`)** | Magic-free or 4-char FourCC container sliced into `2048`-byte LBA chunks (`u32 lba_start`, `u32 size`). | Watch `CdRead(lba, count, buf, ...)` arguments (`sector << 11` size math!). Keep exact sector alignment if re-inserting modded files via `mkpsxiso`. |
| **4. Loose ISO9660 Tree + XA/STR Interleave** | Standard files readable by `dumpsxiso`, plus real-time Form 2 XA/STR streams ordered physically via `mkpsxiso` XML `<directory_tree>`. | Always extract/rebuild using **`dumpsxiso`** / **`mkpsxiso`** (`PC Games/utilities/bin/psx_tools/psxiso/`) so LBA order and Form 2 Mode 2 sectors never corrupt! |
