<div align="center">
  <img src="src/Assets/golem-logo.png" alt="Golem Logo" width="128" />
  <h1>Golem</h1>
  <p>Controller-first handheld and living-room launcher for <a href="https://github.com/Golem-and-Kiln/kiln"><b>Kiln</b></a> native PC ports across N64, PlayStation 1, PlayStation 2, and Win32 PC titles.</p>
  <p>Vibe coded by <a href="https://github.com/sheeshfr"><b>SheeshFr</b></a></p>
</div>

---

## SteamOS / Steam Deck / Linux Handheld Quickstart

Open **Konsole** in Desktop Mode and run:

``bash
curl -fsSL https://github.com/Golem-and-Kiln/golem/releases/download/golem-v0.1.0-beta/install-steamdeck.sh | bash
``

Or download the latest archive from **[Releases](https://github.com/Golem-and-Kiln/golem/releases)**, extract anywhere, and double-click **Install Golem.desktop**.

### Key Features
- **Gamepad-First Library & Catalog:** Scaled cleanly for Steam Deck (800p) and Legion Go S (1200p), navigable 100% with Stick/D-Pad (A/B, R-Stick scroll, L1/R1 tab toggle).
- **Direct Public Catalog + Read-Only ROM Pairing:** Drop your lawfully owned ROMs/ISOs into ROMs/ (~/Golem/ROMs/ or ~/GolemPlay/ROMs/). Golem appraises them strictly read-only without dumping or modifying files.
- **Built-In GE-Proton & Steam Shortcuts:** One-click **Add Steam Shortcut** for Gaming Mode + automatic single-slot **proton-latest** updates.
- **Developer Mode (Kiln Sync):** Optional wireless PIN pairing or wired USB-to-Ethernet sync with **[Kiln](https://github.com/Golem-and-Kiln/kiln)** for active decompilation & port testing.

---

## Building from Source

``bash
dotnet build Golem.sln -c Release
dotnet run --project src/Golem/Golem.csproj -c Release
``

---

## Repository Contents

- **[src/Golem/](src/Golem/)**: Avalonia 11.2.4 handheld & desktop frontend launcher (Golem / Golem.exe).
- **[src/Golem.Sync/](src/Golem.Sync/)**: Shared protocol, LAN/wired discovery, Kestrel sync server/client, and handheld storage manager.
- **[data/game_metadata_catalog.json](data/game_metadata_catalog.json)**: Curated game metadata catalog (no copyrighted artwork or retail ROMs).
- **[	ools/publish_golem.ps1](tools/publish_golem.ps1)**: Cross-platform release bundler for Linux x64 and Windows x64.

---

## Legal & Clean-Room Notice

No retail ROMs, disc images, copyrighted game artwork, or compiled binaries escape local storage. Golem is a clean-room launcher; players supply their own lawfully owned copies locally.

## License

This project is licensed under the [GNU General Public License v3.0](LICENSE).