<div align="center">
  <img src="src/Assets/golem-logo.png" alt="Golem Logo" width="112" />
  <h1>Golem</h1>
  <p>A local-first desktop engineering workbench and handheld companion ecosystem for multi-platform semantic C99 decompilation, native PC ports, mods, and game preservation across N64, PlayStation 1, PlayStation 2, and Win32 PC titles.</p>
  <p>Vibe coded by <a href="https://github.com/sheeshfr"><b>SheeshFr</b></a></p>
</div>

---

## One Ecosystem, Two Apps

Golem splits **making** clean-room decomps & PC ports from **playing** them on your handheld or living-room PC, connected over `Golem.Sync`:

<table>
  <tr>
    <th align="center" width="50%">
      <img src="src/Assets/golem-build-logo.png" alt="Golem Build" width="112" /><br/>
      Golem Build (<code>src/Golem.Build/</code>)
    </th>
    <th align="center" width="50%">
      <img src="src/Assets/golem-play-logo.png" alt="Golem Play" width="112" /><br/>
      Golem Play (<code>src/Golem.Play/</code>)
    </th>
  </tr>
  <tr>
    <td valign="top">
      <b>Role:</b> Desktop studio &amp; build host (Windows)<br/>
      <b>Does:</b>
      <ul>
        <li>Tracks semantic C99 decompilation across N64, PS1, PS2, and Win32 PC against read-only truth oracles</li>
        <li>Builds &amp; smoke-tests native PC ports and siloed A→Z <code>mods/</code></li>
        <li>Manages toolchains (Ghidra, LLVM-MinGW, N64Recomp/RT64, PsyCross, PS2Recomp)</li>
        <li>Unifies clean-room decomp + PC port source into <code>Published/&lt;game&gt;-golem/</code></li>
        <li>Hosts release zips, artwork, saves, and pairing over <code>Golem.Sync</code></li>
      </ul>
    </td>
    <td valign="top">
      <b>Role:</b> Handheld &amp; living-room companion launcher (SteamOS / Linux &amp; Windows)<br/>
      <b>Does:</b>
      <ul>
        <li>Presents controller-first <b>Library</b> and <b>Catalog</b> views scaled for <code>1200p</code> / <code>16:10</code></li>
        <li>Installs &amp; updates PC port builds, mods, and artwork from Golem Build</li>
        <li>Manages GE-Proton runtimes &amp; Steam Non-Steam shortcuts on Linux / SteamOS</li>
        <li>Keeps retail <code>ROMs/</code>, <code>Saves/</code>, and click-to-bind <code>controls/</code> safe across updates</li>
        <li>Pushes Developer Mode logs &amp; bug bundles back to Golem Build</li>
      </ul>
    </td>
  </tr>
</table>

> Both apps communicate via **[`src/Golem.Sync/`](src/Golem.Sync/)**, a shared cross-platform .NET library containing the wire DTOs, LAN/link-local discovery, Kestrel HTTP server/client, and handheld storage manager.

---

## Features

- **Multi-Platform Semantic Decompilation (`semantic/<Game>/`):** End-to-end workspace tracking and verification across **Nintendo 64**, **PlayStation 1**, **PlayStation 2**, and **Win32 PC** targets, enforcing clean, typed, human-readable C99 grounded against read-only truth oracles (`recomp/`).
- **Native Windows PC Ports & Mods (`pc port/<Game>/`):** Dedicated port orchestration with codebase wiring progress, automated boilerplate/stub auditing, tracked `mods/` bundles, and live smoke-test workflows.
- **Unified Git Publishing (`Published/<game>-golem/`):** Stages clean-room semantic decompilation (`decomp/`) and clean-room PC port source & mods (`pc-port/`) together inside a single local directory per game and surfaces **`Published on GitHub`** badges across Home cards and Game Detail views.
- **Built-In Toolchain Manager:** One-click download, version checking, and external tool linking for **Ghidra**, **LLVM-MinGW**, **N64Recomp / RT64**, **PsyCross**, **PS2Recomp**, **CMake / Ninja**, and bundled Python analysis pipelines.
- **Agent-First Design:** Live machine-readable state (`golem_context.json`), task-scoped agent documentation (`FOR_AGENTS.md` + `agent_docs/`), CLI automation hooks (`--status-json`, `--export-decomp`, `--focus`), and one-click autonomous mission prompt builders.
- **100% Local-First & Private:** Zero telemetry or tracking. Retail ROMs, disc images, and derived local databases stay strictly on your own hardware.

---

## Repository Structure

- **[`Golem.sln`](Golem.sln)**: Root .NET 8 solution uniting all three projects.
- **[`src/Golem.Build/`](src/Golem.Build/)**: Desktop workbench (**Golem Build**, C# / .NET 8 / Avalonia 11.2.4) — UI views, platform providers, toolchain manager, port auditor, clean-room export sanitizer, and `PublishedWorkspaceService`. See [`src/Golem.Build/README.md`](src/Golem.Build/README.md).
- **[`src/Golem.Play/`](src/Golem.Play/)**: Handheld/living-room companion launcher (**Golem Play**) for SteamOS/Linux & Windows. See [`src/Golem.Play/README.md`](src/Golem.Play/README.md).
- **[`src/Golem.Sync/`](src/Golem.Sync/)**: Shared protocol, discovery, HTTP sync, and handheld vault library. See [`src/Golem.Sync/README.md`](src/Golem.Sync/README.md).
- **[`src/Assets/`](src/Assets/)**: Shared app icons and mascot logos (`golem-logo.png`, `golem-build-logo.png`, `golem-play-logo.png`).
- **[`agent_docs/`](agent_docs/)**: Modular AI workflow guides (`SEMANTIC_WORKFLOW.md`, `PC_PORT_WORKFLOW.md`, `TOOLCHAIN_REFERENCE.md`, `CLI_AND_SYNC.md`) and Dewey-Decimal PS1/PC engine codex references under `extras/`.
- **[`toolchain/bundled/`](toolchain/bundled/)**: Bundled Python semantic verification, intake, and macro-decompilation scripts plus `ps2-chd` C wrapper sources.
- **[`AGENTS.md`](AGENTS.md) & [`FOR_AGENTS.md`](FOR_AGENTS.md)**: Hard workspace boundaries, anti-cheat semantic decompilation rules, and agent routing table.
- **[`vault/legal_warning.txt`](vault/legal_warning.txt)**: Local-only knowledge vault isolation notice.

---

## Building from Source

### Prerequisites
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

### Build Everything
```bash
dotnet build Golem.sln
```

### Run Golem Build (Desktop Workbench)
```bash
dotnet run --project src/Golem.Build/Golem.Build.csproj
```

### Run Golem Play (Handheld / Companion Launcher)
```bash
dotnet run --project src/Golem.Play/Golem.Play.csproj
```

> **Note:** Local working directories (`roms/`, `semantic/`, `pc port/`, `reference_library/`, `Published/`, `exports/`, `vault/`, downloaded `toolchain/` binaries, and `golem_*.json` state files) are intentionally excluded via `.gitignore` and managed locally by Golem at runtime.

---

## Legal & Clean-Room Notice

No retail ROMs, disc images (`.iso`, `.chd`, `.bin`, `.cue`, `.z64`, `.v64`, `.n64`), copyrighted game assets, executable binaries, or user-derived local `vault/` databases are included in this repository. Golem is a clean-room engineering workbench; users must supply their own lawfully owned game media locally.

---

## License

This project is licensed under the [GNU General Public License v3.0](LICENSE).
