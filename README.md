<div align="center">
  <img src="src/Assets/golem-logo.png" alt="Golem Logo" width="128" />
  <h1>Golem</h1>
  <p>A local-first desktop workbench for multi-platform semantic C99 decompilation, native Windows PC ports, and game preservation across N64, PlayStation 1, PlayStation 2, and Win32 PC titles.</p>
  <p>Vibe coded by <a href="https://github.com/sheeshfr"><b>SheeshFr</b></a></p>
</div>

---

## Features

- **Multi-Platform Semantic Decompilation:** End-to-end workspace tracking and verification across **Nintendo 64**, **PlayStation 1**, **PlayStation 2**, and **Win32 PC** targets (`semantic/<Game>/`), enforcing clean, typed, human-readable C99 grounded against read-only truth oracles (`recomp/`).
- **Native Windows PC Port Workspace & Capability Auditor:** Dedicated port orchestration (`pc port/<Game>/`) with codebase wiring progress, automated boilerplate/stub auditing, and live smoke-test workflows.
- **Built-In Toolchain Manager:** One-click download, version checking, and external tool linking for **Ghidra**, **LLVM-MinGW**, **N64Recomp / RT64**, **PsyCross**, **PS2Recomp**, **CMake / Ninja**, and bundled Python analysis pipelines.
- **Reference Library & Bug Reports:** Read-only upstream reference repository browser (`reference_library/`) and structured port bug-report unpacking and triage.
- **Agent-First Design:** Live machine-readable state (`golem_context.json`), task-scoped agent documentation (`FOR_AGENTS.md` + `agent_docs/`), CLI automation hooks (`--status-json`, `--export-decomp`, `--focus`), and one-click autonomous mission prompt builders.
- **Clean-Room Sanitized Exports:** Built-in sanitizer (`PublishSanitizerService`) that strips local paths, build artifacts, and retail media before exporting clean C99 decompilation trees.
- **100% Local-First & Private:** Zero telemetry, cloud accounts, or external tracking. Retail ROMs, disc images, and derived local databases stay strictly on your own hardware.

---

## Repository Structure

- **[`src/`](src/)**: Cross-platform desktop application built with **C#**, **.NET 8**, and **Avalonia 11.2.4** (UI views, platform providers, toolchain manager, port auditor, and clean-room export sanitizer).
- **[`agent_docs/`](agent_docs/)**: Modular AI workflow guides (`SEMANTIC_WORKFLOW.md`, `PC_PORT_WORKFLOW.md`, `TOOLCHAIN_REFERENCE.md`, `CLI_AND_SYNC.md`) and Dewey-Decimal PS1/PC engine codex references under `extras/`.
- **[`toolchain/bundled/`](toolchain/bundled/)**: Bundled Python semantic verification, intake, and macro-decompilation scripts (`golem-semantic-scripts/`, `n64-intake/`, `pc-pipeline-scripts/`, `ps1-intake-codex/`, `ps2-intake-macro/`) plus `ps2-chd` C wrapper sources.
- **[`AGENTS.md`](AGENTS.md) & [`FOR_AGENTS.md`](FOR_AGENTS.md)**: Hard workspace boundaries, anti-cheat semantic decompilation rules, and agent routing table.
- **[`vault/legal_warning.txt`](vault/legal_warning.txt)**: Local-only knowledge vault isolation notice.

---

## Building from Source

### Prerequisites
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

### Build & Run
```bash
dotnet build src/Golem.csproj
dotnet run --project src/Golem.csproj
```

> **Note:** Local working directories (`roms/`, `semantic/`, `pc port/`, `reference_library/`, `exports/`, `vault/`, downloaded `toolchain/` binaries, and `golem_*.json` state files) are intentionally excluded via `.gitignore` and managed locally by Golem at runtime.

---

## Legal & Clean-Room Notice

No retail ROMs, disc images (`.iso`, `.chd`, `.bin`, `.cue`, `.z64`, `.v64`, `.n64`), copyrighted game assets, executable binaries, or user-derived local `vault/` databases are included in this repository. Golem is a clean-room engineering workbench; users must supply their own lawfully owned game media locally.

---

## License

This project is licensed under the [GNU General Public License v3.0](LICENSE).
