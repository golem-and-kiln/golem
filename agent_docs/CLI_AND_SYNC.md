# CLI & Live Sync Reference

## Headless CLI Commands

All CLI verbs run without launching a window and write updated `golem_context.json`:

- **Dump full live context JSON:**
  ```powershell
  .\Golem.exe --status-json [--out path\to\out.json]
  ```
- **Link an external 3rd-party tool into Toolchain:**
  ```powershell
  .\Golem.exe --link-tool <toolId> "<path>"
  ```
- **Connect an existing custom project folder:**
  ```powershell
  .\Golem.exe --connect-game "<folder>" [--platform n64|ps1|ps2|pc] [--title "<name>"] [--no-manifest]
  ```
- **Add a watched workspace root:**
  ```powershell
  .\Golem.exe --add-root "<folder>"
  ```
- **Create a clean-room sanitized decomp export (`exports/<game>-decomp/`):**
  ```powershell
  .\Golem.exe --export-decomp "<Game>"
  ```

## Summoning the Live GUI

If Golem is already running, this focuses and switches the active window via named pipe:

```powershell
.\Golem.exe --platform <n64|ps1|ps2|pc> --game "<RomName>" [--view projects|reference|observer|pcport|bugreports|workspace|toolchain|help] --focus
```

## `golem_context.json` Top-Level Keys

- `golem_root`, `toolchain_root`, `roms_root`, `semantic_root`, `pc_port_root`, `reference_library_root`, `for_agents_path`
- `rom_source_folders[]` — user's read-only external ROM source bookmarks
- `reference_library[]` — read-only vanilla upstream decomps and PC ports
- `toolchain[]` — every tool (`id`, `scope`, `status`, `path`, `version`)
- `agent_notes` — source organization standard and user LLM notes
- `projects[]` — every connected project (`title`, `platform`, `source`, `is_rom_copied`, `is_disconnected`, `rom_path`, `semantic_dir`, `pc_port_dir`, `decomp_pct`, `port_pct`, `slots`, `steps`, `bug_reports[]`)
