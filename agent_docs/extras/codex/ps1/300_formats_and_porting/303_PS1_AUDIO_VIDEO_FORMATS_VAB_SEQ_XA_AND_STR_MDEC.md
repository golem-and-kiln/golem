---
dewey_code: "303"
game_id: "shared"
shelf_tier: "300"
doc_kind: "format_and_porting_spec"
domain_id: "ps1_formats"
title: "303 — PS1 Audio & FMV Formats: VAB Soundbanks, VAG, SEQ/SEP MIDI, CD-XA & STR Video"
summary: "Specifications for Sony .VAB (.VH/.VB 'pBAV' soundbanks), .VAG ADPCM streams, .SEQ/.SEP/.KDT sequences, CD-XA Mode 2 Form 2 audio channels, and .STR (0x8001/0x3800) MDEC FMV multiplexing."
tags:
  - "PS1"
  - "VAB"
  - "VAG"
  - "SEQ"
  - "CD-XA"
  - "STR"
  - "Audio"
---

# 303 — PS1 Audio & FMV Formats: `.VAB`, `.VAG`, `.SEQ`/`.SEP`, `CD-XA` & `.STR` Video

> **Applies To:** SPU soundbanks, sequence parsers, XA music extraction, MDEC `.STR` FMV players, and OpenAL/PC audio bridges.

---

## Chapter 1 — `.VAB` Soundbanks (`.VH` Header + `.VB` Body) & `.VAG` Samples

### 1. `.VAB` / `.VH` Header (`"pBAV"` LE vs `"VABp"` BE)
Sony's `LIBSND` (`SsVabOpenHead` / `SsVabTransBody`) separates `.VAB` into metadata header (`.VH`, in Main RAM) and raw ADPCM waveforms (`.VB`, uploaded via `DMA4` to `512 KB` SPU Sound RAM):
- **Header (`32 B`):** `magic = "pBAV"` (`0x56414270` in LE!), version (`5`/`7`), VAB ID, total `.VB` waveform size, program count (`max 128`), tone count, VAG sample count (`max 254`), master volume/pan.
- **Program Table (`128 × 16 B` = `2,048 B` fixed):** Maps MIDI program numbers (`0..127`) $\rightarrow$ `tones` count, volume, pan, priority.
- **Tone Table (`16 × 32 B` per active program):** Maps MIDI note ranges (`min..max` note, `center` unity note, `shift` fine cents, **`adsr1`/`adsr2`**, pitch bend limits, pan, **`vag` 1-based sample ID**).
- **VAG Offset Table (`256 × u16` = `512 B`):** Stores **each VAG sample's size ÷ 8** inside `.VB`! Multiplying each entry by `8` walks the exact SPU RAM byte offset of every ADPCM waveform (`VAG[1..N]`).

### 2. Standalone `.VAG` Sample Header (`48 B`, Big-Endian!)
- Magic **`"VAGp"`** (`0x56414770`), version, **big-endian `u32` data size** at `+0x0C`, **big-endian `u32` sample rate** (`22050`/`44100`) at `+0x10`, `16-byte` name at `+0x20`, followed by `16-byte` Sony ADPCM blocks (`28` samples/block, starting with 16 zero padding bytes!).

---

## Chapter 2 — `.SEQ` / `.SEP` MIDI & Custom Studio Trackers

- **`.SEQ` (`"pQES"`, `0x53455170` LE):** Stripped Standard MIDI Format 0: `version`, `resolution` (`PPQN`), `tempo` (3-byte big-endian microseconds per quarter note), time signature, then raw running-status MIDI stream mapped directly onto a `.VAB`'s programs and tones (`SsSeqOpen`/`SsSeqPlay`).
- **`.SEP`:** Multi-sequence bank packing multiple `.SEQ` streams under one header (`"pQES"` + sub-sequence table) to share one `.VAB` across a level.
- **Custom Trackers (e.g., `.KDT`, Konami/Studio Drivers):** Late PS1 studios often replace `LIBSND` with lightweight `.LIBSPU`-direct sequencers (`KDT` in *Silent Hill*, *AKAO* in Square, custom *FSIOPSND*-predecessor drivers) using Timer 2 (`~120–240 Hz`) ticks and direct `SpuSetVoiceAttr`/`SpuSetKey` writes to shave CPU & RAM overhead!

---

## Chapter 3 — `CD-XA` Interleaved Streaming Audio (`Mode 2 Form 2`)

Retail discs cannot redistributable-seek during gameplay while playing SFX, so streamed music/dialogue uses **hardware CD-ROM real-time XA ADPCM** (decoded directly in the CD controller DSP and mixed straight into SPU CD Audio input without touching Main RAM!):
- **Channel Interleaving:** At `2×` speed (`150 sectors/sec`), `37.8 kHz` stereo XA uses only `18.75` sectors/sec (**1 in 8 sectors**!), `18.9 kHz` mono uses **1 in 16 sectors**!
- **XA Subheader (`+0x10..+0x17` inside 2352-byte sector):**
  - `File Number` (`+0x10`), **`Channel` (`+0x11`, `0..31`)**, `Submode` (`+0x12`: bit 2 `Audio=0x04`, bit 5 `Form2=0x20`, bit 6 `RealTime=0x40`, bit 7 `EOF=0x80`), **`Coding` (`+0x13`: mono/stereo, `37.8` vs `18.9 kHz`, `4-bit` vs `8-bit` ADPCM)**.
- **Multi-Track Trick:** One physical `.XA` file interleaves `8` (`37.8` stereo) or `16` (`18.9` stereo / `37.8` mono) songs across channels `0..7/15`, selected live by sending `CdlSetfilter` (`File, Channel`) to the CD controller!
- **PC Extract Pitfall:** Extracting an `.XA` file via generic ISO tools that strip the `24`-byte header to `2048` bytes **DESTROYS all XA headers and 2,324-byte Form 2 audio!** Always extract `.XA`/`.STR` with **`dumpsxiso` (preserving 2352-byte raw/XA framing)**!

---

## Chapter 4 — `.STR` FMV Video Streams (`MDEC` + `CD-XA`)

PlayStation FMVs interleave `2,324`-byte Form 2 Video Sectors (`Submode & 0x08` Video bit set, `Channel = 0/1`) alongside `Audio` sectors (typically **7 video sectors : 1 audio sector** at `15 FPS` or `~29.97 FPS` depending on bitrate):
- **32-Byte `.STR` Video Sector Header (`+0x18..+0x37` inside raw sector):**
  - `+0x00 (u32)`: Chunk type (`0x80010160` standard video frame; `0x00010160` if pre-stripped `0x8001` variants; first `u16 == 0x0160` in `libpress` `StGetNext`!)
  - `+0x04 (u16)`/`+0x06 (u16)`: Chunk index within frame (`0..N-1`) & total chunks in this frame
  - `+0x08 (u32)`: Frame number (`1, 2, ...`)
  - `+0x10 (u16)`/`+0x12 (u16)`: Video **width** & **height** in pixels
  - `+0x14 (u16)`: Demuxed MDEC bitstream byte size (`u32` MDEC header at `+0x20`: `magic = 0x3800`, quantization scale `qscale`, MDEC version `2` or `3`)!
- **Decode Order:** Reassemble `chunks[0..N-1]` payload bytes $\rightarrow$ feed `DecDCTvlc` Huffman VLC table to unpack RLE halfwords $\rightarrow$ run IDCT over `16×16` YCbCr macroblocks (`MDEC`) $\rightarrow$ convert to display framebuffer (`Upload` / OpenGL texture upload on PC ports at proper aspect ratio / integer scale!).
