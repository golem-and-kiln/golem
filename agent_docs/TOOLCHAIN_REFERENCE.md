# Toolchain Reference (`toolchain/`)

Always read `golem_context.json` → `toolchain[]` for the exact resolved `path` and `status` (`Installed`, `BundledReady`, `DetectedExternal`, `NotInstalled`) on the user's machine.

- Managed downloads live in `toolchain/<scope>/<id>/`
- Built-in Golem scripts live in `toolchain/bundled/<id>/`
- External user-linked tools are stored in `golem_toolchain_links.json`

## Baseline (`shared`) — Required for Every Platform

| Tool ID | Name | Purpose & When to Use |
| :--- | :--- | :--- |
| `llvm-mingw` | **LLVM-MinGW (Clang C99/C++)** | Host compiler (`clang.exe`, `clang++.exe`, `lld`). Compiles `decomp/src/` C99 units with `-Wall -Wextra -Werror`, builds `recomp/` Truth Oracles, and compiles native PC ports. |
| `cmake` | **CMake** | Generates Ninja/Make build files for `recomp/`, `RT64`, `PsyCross`, `PS2Recomp`, and native `pc port/` builds. |
| `ninja` | **Ninja** | Fast parallel build runner invoked by CMake (`cmake -G Ninja`). |
| `ghidra` | **Ghidra** | NSA reverse-engineering suite (`analyzeHeadless.bat`, `ghidraRun.bat`). Used for headless disassembly, function discovery, type recovery, and lifting. |
| `jdk` | **OpenJDK 21 LTS (Temurin)** | Portable Java 21 runtime (`java.exe`) required by Ghidra headless and GUI sessions. |
| `m2c` | **m2c (`m2c.py`)** | Translates MIPS (`R3000A`, `VR4300`, `EE R5900`) assembly functions into initial C drafts for cleanup in `decomp/src/`. |
| `uv` | **uv** | Fast portable Python 3.12 runtime and package manager (`uv.exe`). Runs Python RE scripts without relying on global system Python. |
| `git` | **Git** | Version control (`git.exe`) for cloning reference repos and managing clean-room `exports/` trees. |
| `python-re` | **Python RE Packages** | `capstone`, `keystone-engine`, `pefile`, `pyelftools`, `pycparser`, `psutil`, `toml`, `colorama`, `pyyaml` used by intake, ELF/PE inspection, and bridge scripts. |
| `golem-semantic-scripts` | **Golem Semantic Suite** *(Bundled)* | Built-in scripts (`semantic_verify.py`, `semantic_bridge_gen.py`, `fnpack.py`, `namepack.py`) for generating ABI bridges, differential verification, and function/symbol packs. |

## Nintendo 64 (`n64`)

| Tool ID | Name | Purpose & When to Use |
| :--- | :--- | :--- |
| `n64-python` | **N64 Splitters** | `splat64[mips]`, `spimdisasm`, `rabbitizer`, `n64img`, `pygfxd`, `crunch64` — splits N64 ROMs into assembly/data segments and disassembles VR4300 instructions. |
| `n64recomp` | **N64Recomp & RSPRecomp** | Static N64-to-C recompilers (`N64Recomp.exe`, `RSPRecomp.exe`). Lift the retail ROM and custom RSP microcodes (e.g. MusyX) into `semantic/<RomName>/recomp/src/` and `pc port/`. |
| `n64modernruntime` | **N64ModernRuntime** | `ultramodern` + `librecomp` runtime libraries for building native Windows N64 PC ports in `pc port/<RomName>/`. |
| `rt64` | **RT64** | Modern Vulkan/SPIR-V N64 RDP/RSP hardware renderer integrated into `pc port/<RomName>/` for native widescreen, high-res, and high-FPS PC builds. |
| `n64-intake` | **N64 Intake & Bootstrap** *(Bundled)* | `n64_rom_inspector.py` and `n64_semantic_bootstrap.py` — non-destructive ROM header/CIC inspection and S0 scaffolding into `semantic/<RomName>/`. |

## PlayStation 1 (`ps1`)

| Tool ID | Name | Purpose & When to Use |
| :--- | :--- | :--- |
| `psxiso` | **mkpsxiso / dumpsxiso** | Extracts `.bin`/`.cue` disc images cleanly with LBA preservation into read-only intake (`PS-X EXE` + overlay `.BIN` files). |
| `psycross` | **PsyCross** | Open-source Psy-Q hardware abstraction layer (GPU, SPU audio, pad input, BIOS/CD) used to build native PS1 PC ports in `pc port/<RomName>/`. |
| `ps1-intake-codex` | **PS1 Intake & Codex** *(Bundled)* | `ps1_exe_inspector.py`, `ps1_semantic_bootstrap.py`, `ps1_codex.py` — inspects PS-X EXEs/overlays and bootstraps `semantic/<RomName>/`. |

## PlayStation 2 (`ps2`)

| Tool ID | Name | Purpose & When to Use |
| :--- | :--- | :--- |
| `ps2recomp` | **PS2Recomp** | Static EE R5900 recompiler (`ps2_recomp.exe`, `ps2_analyzer.exe`) + runtime. Lifts the PS2 ELF into `semantic/<RomName>/recomp/src/` as the Truth Oracle. |
| `ps2-chd` | **PS2 CHD Tools** *(Bundled)* | `chd2iso.exe` and `chd_iso_peek.exe` — reads `.chd`/`.iso` PS2 images non-destructively to inspect/extract the main ELF (`SLUS_*`, `SLES_*`, `SLPS_*`) and `.irx` IOP modules. |
| `ps2-intake-macro` | **PS2 Intake, Macro & Peripherals** *(Bundled)* | `ps2_decomp_bootstrap.py`, `ps2_macro_decompiler.py`, and `PS2_Peripherals` — bootstraps PS2 `semantic/` workspaces, macro-lifts EE routines, and wires peripheral shims. |

## Windows PC (`pc`)

| Tool ID | Name | Purpose |
| :--- | :--- | :--- |
| `minhook` | **MinHook** | x86/x64 API hooking library for non-destructive proxy DLLs and runtime patches. |
| `dxvk` | **DXVK** | Direct3D 9-to-Vulkan translation DLLs for modern GPU compatibility. |
| `sdl2` | **SDL2 Dev Libraries** | Cross-platform windowing, input, and audio development headers/libraries. |
| `quickbms` | **QuickBMS** | Scriptable archive extractor for `.pak`, `.dat`, `.wad`, `.wrs` containers. |
| `pc-pipeline-scripts` | **PC Decomp Pipeline** *(Bundled)* | `ghidra_headless_analyze.py`, `macro_decompiler.py`, `mod_readiness_builder.py`, `pc_tu_and_quality_scanner.py` (reads frozen binaries from `semantic/<Game>/intake/` and archived silos in `vault/pc/games/`), plus `templates/proxy_mod_starter/` (`CMakeLists.txt` + `MinHook` `DllMain` outputting to `pc port/<Game>/out/`). |
