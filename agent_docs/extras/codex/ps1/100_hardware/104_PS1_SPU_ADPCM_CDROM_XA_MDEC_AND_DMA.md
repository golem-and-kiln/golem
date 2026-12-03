---
dewey_code: "104"
game_id: "shared"
shelf_tier: "100"
doc_kind: "foundation_tome"
domain_id: "ps1_hardware"
title: "104 — PlayStation 1 SPU ADPCM, CD-ROM (XA/Mode 2), MDEC Video & 7-Channel DMA"
summary: "Hardware specs for PS1 24-voice SPU (512 KB Sound RAM, 16-byte BRR/ADPCM, ADSR/reverb), 2x CD-ROM Mode 2 Form 1/2 sectors and LBA/MSF math, MDEC 16x16 macroblock decoder, and DMA channels 0-6."
tags:
  - "PS1"
  - "SPU"
  - "ADPCM"
  - "CD-ROM"
  - "MDEC"
  - "DMA"
---

# 104 — PlayStation 1 SPU ADPCM, CD-ROM (`XA`/Mode 2), `MDEC` Video & 7-Channel `DMA`

> **Applies To:** Soundbanks (`.VAB`/`.VAG`), CD streaming engines, FMV playback (`.STR`), and DMA packet/VRAM profiling.

---

## Chapter 1 — SPU (`0x1F801C00..0x1F801FFF`): 24 Voices & `512 KB` Sound RAM

- **Specs:** 24 independent hardware ADPCM voices mixed at `44,100 Hz` (`16-bit` stereo out), dedicated **`512 KB` Sound RAM** (CPU cannot map SPU RAM directly — must upload via PIO or **`DMA4`**!), hardware stereo reverb processor occupying the **tail** of Sound RAM (`mBASE`), plus hardware pitch modulation (`PMON`) and white noise generator (`NON`).
- **Voice Register Map (`0x1F801C00 + v * 0x10`, `v = 0..23`):**
  - `+0x00`/`+0x02`: Left/Right Volume (bit 15 = `0` normal linear, `1` sweep mode)
  - `+0x04`: **Pitch (`u16`):** `sample_rate = (pitch * 44100) / 0x1000` (`0x1000 = 44.1 kHz`, `0x0800 = 22.05 kHz`)
  - `+0x06`: **Start Address ÷ 8 (`u16`)** inside 512 KB SPU RAM (every block starts on an 8-byte boundary!)
  - `+0x08`/`+0x0A`: **ADSR1 / ADSR2** hardware Attack-Decay-Sustain-Release envelope parameters
  - `+0x0E`: **Loop Repeat Address ÷ 8 (`u16`)**
- **Global Key Triggers (`32-bit` bitmasks over bits `0..23`):**
  - `KON` (`0x1F801D88`): Write bitmask to trigger Key-On (**Trap:** must wait ~`2` `VSync`s or `~44.1 kHz` sample period before writing `KOFF`/`KON` again on the same voice!).
  - `KOFF` (`0x1F801D8C`): Key-Off (starts Release envelope phase).
  - `ENDX` (`0x1F801D9C`): Read-only bitmask set when a voice reaches a non-looping ADPCM end block.

### 16-Byte Sony SPU-ADPCM Block Layout (Decompresses to `28` `16-bit` PCM Samples)
```text
Byte 0x00: [Filter (bits 6..4, 0..4)] | [Shift (bits 3..0, 0..12)]   (shift > 12 clamped to 9 by HW)
Byte 0x01: Flags -> bit 0 = Loop End (1=stop/jump), bit 1 = Loop Repeat (keep playing!), bit 2 = Loop Start (save RepeatAddr!)
Bytes 0x02..0x0F: 14 bytes = 28 signed 4-bit nibbles (Low nibble first = even sample, High nibble = odd sample)
```
*(16 bytes $\rightarrow$ 28 samples = **3.5:1 compression** relative to 16-bit mono PCM.)*

---

## Chapter 2 — CD-ROM Drive (`0x1F801800..0x1F801803`) & Sector Framing

- **Speeds:** `1×` = `75 sectors/sec` (`150 KB/s` Form 1 data); `2×` = `150 sectors/sec` (`300 KB/s`).
- **Physical Raw Sector Size = `2,352` Bytes (CD-XA Mode 2):**

| Offset | Length | Field | Form 1 (Data / EXE) | Form 2 (CD-XA Audio / `.STR` Video) |
| :--- | :---: | :--- | :--- | :--- |
| `+0` | `12 B` | **Sync Pattern** | `00 FF FF FF FF FF FF FF FF FF FF 00` | `00 FF FF FF FF FF FF FF FF FF FF 00` |
| `+12` | `4 B` | **BCD Header** | `MM:SS:FF` (sector address) + `Mode = 0x02` | `MM:SS:FF` + `Mode = 0x02` |
| **`+16`** | **`8 B`** | **XA Subheader** | `File, Channel, Submode, Coding` (`Submode & 0x20 == 0`) | `File, Channel, Submode, Coding` (`Submode & 0x20 != 0`) |
| **`+24`** | **`2048` / `2324 B`** | **User Payload** | **`2,048 B`** user data + `280 B` EDC/ECC at `+2072` | **`2,324 B`** XA audio or MDEC frame chunk + `4 B` EDC |

### MSF $\leftrightarrow$ LBA Conversion (`150`-Sector Pregap Law!)
- ISO9660 `LBA 0` corresponds to physical CD address **`00:02:00`** (`0 * 60 + 2` seconds $\times 75 = \mathbf{150}$ sectors!).
- **`LBA = (MM * 60 + SS) * 75 + FF - 150`** (remember `MM, SS, FF` inside CD commands are **BCD encoded** bytes, converted via `CdlPOS` / `CdPosToInt`!).
- **Single-Track Data Read Rule (`psx_exe_inspector`):** On a raw `.bin` image (`2352` bytes/sec), file sector `LBA` starts at byte **`LBA * 2352 + 24`**, NOT `LBA * 2048`! Reading sequentially across sectors must step `+2352` per sector and slice `[24 : 2072]` each time.

---

## Chapter 3 — `MDEC` Motion Decoder (`0x1F801820..0x1F801824`)

- Dedicated DCT hardware accelerator decompressing JPEG-like `16×16` pixel macroblocks (`YCbCr` 4:2:0 or monochrome) into `16-bit` (`BGR555 + STP`) or `24-bit` (`RGB888`) strips.
- **`DMA0` (`MDECin`)** feeds Run-Length-Encoded (`RLE`) quantized DCT words from RAM into `MDEC`; CPU must send the 64-entry Luminance/Chrominance Quantization Tables (`MDEC(2)`) and 64-entry Inverse DCT Scale Table (`MDEC(3)`) first.
- **`DMA1` (`MDECout`)** streams decoded vertical `16×16` macroblock strips (`16 * H` pixels) out to RAM, which the CPU then queues via `LoadImage` (`DMA2`) to GPU VRAM during active frame vblanks!
- **`STP` Bit Control:** Bits `0..24` output depth (`2` = 24-bit, `3` = 15-bit) plus bit `25` (`STP` bit value set on every decoded 15-bit texel so `0x0000` black video blocks don't vanish if drawn as textured quads!).

---

## Chapter 4 — All 7 DMA Channels (`0x1F801080..0x1F8010FF`)

Each channel `n` (`0..6`) has `MADR` (`+0` base RAM address), `BCR` (`+4` block count & words/block), and `CHCR` (`+8` direction, step +/-4, sync mode `0`=burst, `1`=slice, `2`=linked list, bit `24` start/busy, bit `28` trigger). Master registers: `DPCR` (`0x1F8010F0`, enable bit `3` per channel + priority) & `DICR` (`0x1F8010F4`, IRQ masks & flags).

| Ch | Name | Direction | Typical Sync Mode | Game Role |
| :---: | :--- | :--- | :---: | :--- |
| **`0`** | `MDECin` | RAM $\rightarrow$ MDEC | `1` (Request) | Streams RLE `.STR` macroblocks into MDEC |
| **`1`** | `MDECout` | MDEC $\rightarrow$ RAM | `1` (Request) | Writes decoded `16×N` FMV strips to RAM buffer |
| **`2`** | **`GPU`** | RAM $\leftrightarrow$ GP0 | `1` (Image) / **`2` (Linked List)** | **VRAM uploads (`LoadImage`) + `DrawOTag` OT chain execution!** |
| **`3`** | **`CDROM`** | CD $\rightarrow$ RAM | `0` (Burst after IRQ) | Fast sector payload copies from CD sector buffer |
| **`4`** | **`SPU`** | RAM $\leftrightarrow$ SPU | `1` (Slice) | Uploads `.VB` VAG wavebanks into 512 KB Sound RAM |
| **`5`** | `PIO` | Exp1 $\leftrightarrow$ RAM | `0` | Expansion hardware (unused by retail games) |
| **`6`** | **`OTC`** | **OTC $\rightarrow$ RAM** | `0` (Burst, bit 28 trigger) | **`ClearOTagR`: clears `N` OT linked-list entries in reverse + `0xFFFFFF` terminator!** |
