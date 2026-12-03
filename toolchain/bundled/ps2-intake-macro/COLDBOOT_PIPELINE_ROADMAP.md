# PlayStation 2 — Automated Cold-Boot Convergence Architecture (`COLDBOOT_PIPELINE_ROADMAP.md`)

**Owner:** `PlayStation 2/utilities/` (`PS2Recomp` + `PS2_Intake` + `PS2_Macro` + `PS2_Observer`)  
**Originating Case Study:** *King's Field 4* (`SLES-50920`, PAL v1.30 — stripped retail ELF, `3,261` functions)

---

## 1. Why "Compile & Launch" Fails on Stripped Retail PS2 Games Today

Nearly 95%+ of commercial PlayStation 2 retail ELFs (`SLUS_*`, `SLES_*`, `SLPS_*`) ship **completely stripped of symbol tables**. When *King's Field 4* compiled cleanly into a `38.8 MB` `kf4.exe` (`0` errors, `0` warnings) and ran for the first time, it initialized OpenGL 3.3, WASAPI audio, ISO9660 disc mounting, CRT `_start`, `SetupHeap`, and `SifInitRpc` — and then **spun forever on a black window** inside `sub_0022E498` (`_CdCheckSCmd` at `pc=0x0022E560`).

### The Structural "Split-Brain" Failure Mode
`PS2Recomp` currently straddles two incomplete HLE layers:
1. **Incomplete EE-Side Heuristic Stubbing (`ps2_analyzer`):**
   - On stripped ELFs, `ps2_analyzer` uses instruction-pattern heuristics to populate `config.toml` (`stubs = [...]`).
   - It catches ~70–80% of Sony's EE SDK (`sceCdInit`, `sceCdSearchFile`, `sceCdRead`), **but misses sibling functions inside the exact same linked `.a` archive block** (e.g., `sceCdDiskReady@0x0022E8E8` in *King's Field 4*).
   - Any missed Sony SDK function is emitted as raw recompiled MIPS C++ instead of routing to `ps2_stubs::*`.
2. **Missing IOP-Side BIOS ROM RPC Providers (`ps2xIOP`):**
   - When an unstubbed Sony EE SDK function executes natively, it behaves like real PS2 hardware: it calls `sceSifBindRpc(cd, sid, 0)` and spins in `while (cd->server == 0)` waiting for the IOP BIOS ROM server to answer.
   - Currently, `ps2xIOP` (`iop_subsystem.cpp`) only provides HLE RPC servers for **3** modules (`mcserv`, `dbcman`, `libsd`). It lacks HLE RPC servers for the core PS2 BIOS ROM services:
     - `CDVDFSV` (`0x80000592` Init, `0x80000593` S-Cmd, `0x80000595` N-Cmd, `0x80000596` SearchFile, `0x80000597` DiskReady)
     - `FILEIO` (`0x80000001`)
     - `LOADFILE` / `MODLOAD` (`0x80000006`)
     - `PADMAN` / `XPADMAN` (`0x80000100`, `0x8000010F`, `0x00000100`..)
   - Because `canBindRpc(0x80000593)` returns `false`, `SifBindRpc` sets `client->server = 0`, trapping the game in an infinite SDK retry loop before `main()` even finishes booting!

**Why Per-Game Fixes Are Not Enough:**  
If we only patch `0x0022E8E8` inside *King's Field 4*, the very next PS2 ISO dropped into `games/ISO/` will hit the exact same wall on a different SDK revision (`SDK 1.6` vs. `2.4` vs. `3.0`). This must be solved **once, systemically, inside `utilities/`**.

---

## 2. The New 4-Pillar Path Forward ("Zero-Spin Cold-Boot Pipeline")

### Pillar 1 — First-Class BIOS ROM RPC Services in `ps2xIOP` *(Eliminates Split-Brain)*
Instead of praying that `ps2_analyzer` recognizes 100% of stripped EE SDK functions across every Sony SDK release from 2000–2008, make the IOP side complete for all standard PS2 BIOS ROM RPC servers inside `utilities/PS2Recomp/ps2xIOP/src/modules/`:
- **`cdvdfsv.cpp` (`0x80000592`, `0x80000593`, `0x80000595`, `0x80000596`, `0x80000597`, `0x8000059A`):** Route S-Commands (`DiskReady`, `GetDiskType`, `Status`, `ReadClock`, `Mmode`), N-Commands (`Read`, `Seek`, `Standby`, `Stop`, `Pause`), and `SearchFile` directly to `IopHost` / ISO9660 sector streaming.
- **`fileio.cpp` (`0x80000001`):** Route `open`, `close`, `read`, `write`, `lseek`, `ioctl`, `getstat` to `PS2Vfs`.
- **`loadfile.cpp` (`0x80000006`):** Route `LoadModule`, `LoadModuleBuffer`, and `SearchModuleByName` to `IopSubsystem::loadModule`.
- **`padman.cpp` (`0x80000100`, `0x8000010F`, `0x00000100`, `0x0000010F`):** Route DualShock 2 port open / DMA descriptor sync to `ps2_peripherals_bridge.h`.
- **Auto-Registration Rule:** Core BIOS ROM modules (`cdvdfsv`, `fileio`, `loadfile`) are resident in real PS2 IOP ROM at reset and after `sceSifRebootIop`, so `canBindRpc()` succeeds immediately without spinning!

### Pillar 2 — `.rodata` + SIF-SID + Archive-Island SDK Scanner (`PS2_Macro` v2)
Sony's static SDK libraries (`.a` archives linked into `0x00210000..0x00250000` on most PS2 ELFs) contain three deterministic fingerprints even when 100% stripped:
1. **Diagnostic `.rodata` Strings:** e.g. `"DiskReady 0\n"`, `"Libcdvd bind err CdDiskReady\n"`, `"scePadPortOpen"`, `"sceMpeg*"`, `"libmc*"`.
2. **Hardcoded `0x8000xxxx` SIF Server IDs:** `lui $reg, 0x8000; ori $reg, $reg, 0x0593` uniquely identifies the exact Sony SDK subsystem.
3. **Contiguous Linker `.o` Islands:** Functions situated strictly between two known `sceCd*` stubs (`0x0022D8B8..0x0022F418`) belong to `libcdvd.a`.
- **Action:** Add `sdk_signature_hunter.py` to `PS2_Macro` / `PS2_Intake` so `intake_ps2_iso.py` automatically emits `decomp/src/sdk_auto_bindings.cpp` (using `PS2_REGISTER_GAME_OVERRIDE` / `bindAddressHandler`) and feeds missed stubs back into `config.toml` **before** the first compile!

### Pillar 3 — Turnkey Build + Automated Headless Cold-Boot Doctor (`PS2_Intake` + `ps2xRuntime`)
Make compiling and diagnosing cold-boot **fully automatic** on every new game:
1. **Upstream `ps2_recomp` Codegen Fixes:**
   - Patch `ps2xRecomp` so `vcallmsr $vi27` emits `ctx->vu0_cmsar0 & 0x1FFu` instead of out-of-bounds `ctx->vi[27]`.
2. **Auto-Generated `decomp/CMakeLists.txt` in `intake_ps2_iso.py`:**
   - Pre-configured with shared `PS2Recomp/out/build` static libs, Unity Build (`BATCH_SIZE=64`), PCH, `-O0` on `register_functions.cpp`, and `SKIP_UNITY_BUILD_INCLUSION TRUE` on `decomp/src/*.cpp` so override rebuilds take **~1.5 seconds** instead of recompiling unity batches.
3. **Runtime Cold-Boot Watchdog (`PS2X_BOOT_DIAGNOSTICS=1` in `ps2xRuntime`):**
   - Immediately log **Unbound SIF RPCs** (`[BOOT-BLOCKER] Unbound SIF RPC sid=0x80000593 at pc=0x...`) the very first time `SifBindRpc` returns `server = 0`!
   - Detect **PC Spin Loops** (same basic block / `ra` executed $> N$ times with `gif=0, dma=0, vsync=0`), dump the active call stack (`pc`, `ra`, stack return frames, waiting semaphore/RPC), and fail fast instead of hanging silently on a black screen.
   - Emit structured `decomp/docs/COLDBOOT_REPORT.json` tracking exact milestones passed:
     `[1] ELF_LOADED -> [2] CRT_START -> [3] HEAP_SETUP -> [4] SIF_INIT -> [5] IOP_MODULES_READY -> [6] DISC_ASSET_OPENED -> [7] GS_DISPLAY_INIT -> [8] FIRST_VSYNC_FRAME`.

### Pillar 4 — Zero-Base Pure-Integer Pipeline Stage Gates (`S0` $\rightarrow$ `S6`) in `PS2_Observer`
Separate **"Code Generated"**, **"Native Build"**, and **"Boot Verified"** as distinct whole-integer milestones starting at `S0` (never fractional `.5` stages):
- **`S0` — Disc ISO:** Retail `.iso` indexed (read-only), Boot ELF & `.IRX` modules cataloged, EE ELF & Sony SDK Makeup computed.
- **`S1` — Static Recomp:** `ps2_recomp` C++ generated in `recomp/src/` + `.rodata`/SIF SDK gap bindings verified.
- **`S2` — PS2 Macro & ML Corpus:** `symbols.json` + `reconstructed_structs.h` + `PS2_HARDWARE_ATLAS.json` + `decomp/dataset/*.jsonl`.
- **`S3` — Native Build:** `<game>.exe` compiled and linked cleanly (`0` errors) against `ps2xRuntime` + `ps2xIOP`.
- **`S4` — Cold-Boot Gate:** Headless Cold-Boot Doctor confirms IOP RPC bind, disc archive read, and **live GS frame rendering** (`COLDBOOT_REPORT.json`).
- **`S5` — Semantic Decomp:** Studio R5900 engine functions semantically named across the 10 subsystems + verified ML training pairs.
- **`S6` — Overrides & Mods (`decomp/src/`):** Upgraded C++ overrides (`OVERRIDE_MANIFEST.json`), 60/120 FPS, mouse/twin-stick, widescreen HUD, and DualShock 2 / Memory Card bindings (`peripherals.json`).

---

## 3. Execution Order for Next Session

1. **Step 1 (`ps2xRuntime` + `ps2xRecomp` Quick Wins):**
   - Fix `vcallmsr $vi27` upstream in `ps2xRecomp`.
   - Add `[BOOT-BLOCKER]` instant logging in `SifBindRpc` (`RPC.cpp`), `SifLoadModule`, and `WaitSema` + fast spin-loop stack dump in `PS2Runtime::run()`.
2. **Step 2 (`ps2xIOP` BIOS ROM Services):**
   - Add `cdvdfsv.cpp`, `fileio.cpp`, `loadfile.cpp`, and `padman.cpp` HLE RPC services to `ps2xIOP` so unstubbed EE SDK wrappers never spin on `0x8000059x` / `0x80000001` / `0x80000006` / `0x80000100`.
3. **Step 3 (`PS2_Macro` / `PS2_Intake` SDK Signature Hunter + CMake Template):**
   - Auto-scan `.rodata` SDK strings & SIF SIDs to generate `decomp/src/sdk_auto_bindings.cpp` and auto-scaffold `decomp/CMakeLists.txt`.
4. **Step 4 (*King's Field 4* Cold-Boot Proof):**
   - Run the upgraded Cold-Boot Doctor on `kf4.exe` through `FSIOPSND.IRX`, `KF4_ENG.DAT`, `KF4OP_E.PSS`, and capture the first rendered Title Screen frame!
