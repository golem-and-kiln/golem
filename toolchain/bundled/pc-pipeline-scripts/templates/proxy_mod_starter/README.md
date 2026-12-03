# Golem PC Mod / Proxy DLL Starter

Clean starter template that keeps all C++ source code inside `pc port/<Game>/` and emits built DLLs straight into `pc port/<Game>/out/`.

## Quick Start
1. Link your game via **Workspace → + Link PC Game** (creates `semantic/<Game>/intake/` and `pc port/<Game>/`).
2. Copy `CMakeLists.txt` and `src/` from this folder into `pc port/<Game>/`.
3. Build with `cmake` + `ninja` + `llvm-mingw` (match `-m32` for 32-bit `x86` games or default 64-bit for `x64`):
   ```powershell
   cmake -B build -G Ninja -DCMAKE_CXX_COMPILER=clang++
   cmake --build build
   ```
4. Built files land in `pc port/<Game>/out/`. In Golem's **PC Port** tab, click:
   - **Deploy to Game** to copy cleanly into the linked install folder (with automatic vanilla backup).
   - **Restore Vanilla** at any time to revert the game folder 1:1.
   - **Export Clean Release (.zip)** to package only your mod binaries with zero retail files.
