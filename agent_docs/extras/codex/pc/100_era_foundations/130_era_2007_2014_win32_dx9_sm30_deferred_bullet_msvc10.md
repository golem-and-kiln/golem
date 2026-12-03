---
dewey_code: "130"
game_id: "shared"
shelf_tier: "100"
doc_kind: "foundation_tome"
domain_id: "shared_era"
title: "130 — Era Foundations (2007–2014): Direct3D 9c Shader Model 3.0, Deferred Shading, Static Bullet Physics & MSVC 9/10"
summary: "Engineering realities of 2007–2014 Win32 x86 PC shooters: monolithic static-linked executables, MSVC 9.0/10.0 /O1-/O2 codegen, ID3DXEffect (.fxc) Shader Model 3.0 cascades/deferred passes, and Bullet Physics 2.x static libraries."
tags:
  - "PC"
  - "Win32-x86"
  - "2007-2014"
  - "MSVC-9.0"
  - "MSVC-10.0"
  - "Direct3D-9"
  - "Shader-Model-3.0"
  - "Bullet-Physics"
  - "#thiscall-ecx-singleton"
  - "#d3d9-com-esp-drift"
  - "#bss-boundary-cave-hazard"
---

# 130 — Era Foundations (2007–2014): Direct3D 9c SM3.0, Deferred Passes, Bullet Physics & MSVC 9/10

## Chapter 1 — Monolithic Static-Linked Win32 PE Executables (`MSVC 9.0` / `MSVC 10.0`)

Mid-budget European PC shooters between 2007 and 2014 (such as Silden's *Argon 4 / 5 / 5.1* titles) frequently shipped as a **single monolithic 32-bit `x86` `.exe`** (`ImageBase = 0x00400000`, `ASLR` disabled) statically linking:
- Proprietary C++ game/engine translation units at the front of `.text` (`0x00401000 .. ~0x004FA000`), often compiled with **`/O1` (Minimize Size, 1-byte packed prologues without padding)**.
- Statically linked middleware libraries (`BulletCollision` / `BulletDynamics` / `LinearMath` `16`-byte aligned, `libogg` / `libvorbis`, `zlib`) in the middle of `.text`.
- Static `LIBCMT` (`MSVC 9.0` VS2008 or `MSVC 10.0` VS2010) at the tail of `.text`.
- Massive `.data` + `.bss` segments (`50–140 MB` virtual span) holding fixed-size C++ global singletons (`mov ecx, 0x04CD5460 ; call Class::Method`).

## Chapter 2 — Ghidra Decompilation Traps & Binary Hook Contracts in `/O1` Binaries

1. **Direct3D 9 COM `__stdcall` Stack-Pointer (`ESP`) Drift**:
   - Indirect vtable calls (`call dword ptr [eax + 0x148]` for `IDirect3DDevice9::DrawIndexedPrimitive`, `SetTexture`, `SetRenderTarget`) frequently lose their `__stdcall` stack purge metadata in stripped binaries, causing raw Ghidra C output to shift subsequent arguments. Always trust `macro_decompiler.py` Call-Site ASM argument recovery.
2. **1-Byte Packed `/O1` Prologues & `ret imm16`**:
   - Unlike `/O2` (`16`-byte `CC`/`90` padded functions), `/O1` functions sit back-to-back with zero alignment bytes and `__thiscall` callees clean stack args via `ret 0x0004` / `ret 0x000C`. Every MinHook / 5-byte `E9` trampoline MUST verify instruction boundaries via `mod_readiness.json`.
3. **`.bss` Virtual-Size Cave Hazard**:
   - In PE headers where `.data` `VirtualSize` (`~130 MB`) vastly exceeds `SizeOfRawData` (`~200 KB`), bytes past `FileOffset + SizeOfRawData` are zero-initialized OS `.bss` pages that do **not** exist on disk. Binary patches must live inside file-backed `.text` slack (`VirtualSize` bumped safely within `SizeOfRawData`) or a dedicated `.mod` PE section (`mod_readiness_builder.py --add-mod-section`).

## Chapter 3 — Direct3D 9c `ID3DXEffect` (`.fxc`) & Cascaded / Light-Pre-Pass Shading

- Compiled HLSL effect binaries (`fx/*.fxc`) expose named techniques and constant registers (`SetMatrix`, `SetVector`, `SetFloat`, `SetBool`, `CommitChanges`).
- Directional sun shadows typically use 3–4 orthographic shadow cascades where post-process/DoF shaders hardcode world-space distance cutoffs (requiring CPU cascade sphere radii and texel-snapped light-space origins to stay synchronized with `.fxc` constants).
