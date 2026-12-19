# Golem — Agent Rules & Official Cover Art Contract

Companion launcher for **Kiln** (`../Kiln/`). See workspace-wide release channel rules, batch publisher commands, and tool paths in [`../AGENTS.md`](../AGENTS.md).

---

## 1. Official Custom Game Covers (`golem_catalog.json` `coverUrl`)

Instead of ripping copyrighted retail box art into GitHub repos, every game repo can ship a custom **2:3** cover generated in the **Miniatures Art Style** blueprint (`R:\Chill Stuff\Blueprints`):

- **Repo location:** `.github/cover.jpg` (exact **2:3** portrait, original action-movie title text with no trademarked logos such as `007`).
- **Catalog link:** Set `"coverUrl"` in the game repo's `golem_catalog.json` to the raw GitHub URL:
  ```json
  "coverUrl": "https://raw.githubusercontent.com/Golem-and-Kiln/<RepoName>/main/.github/cover.jpg"
  ```
- **Golem behavior (Tier 0a):**
  - `GitHubCatalogService.ApplyCatalogManifest` hydrates `item.Metadata.CoverUrl`.
  - `BoxArtScraperService.TryFetchCoverAsync` always fetches `explicitCoverUrl` first (`SourceLabel = "Catalog Manifest"`) before SteamGridDB / IGDB / Libretro / Wikipedia.
  - `HandheldStorageManager.SaveArtwork(..., sourceUrl: ...)` persists the source URL in `{kind}_source.txt` (never `{kind}.*`, so `GetArtworkPath` only returns image files).
  - `AutoScrapeMissingCatalogCoversAsync` automatically re-fetches and overwrites any stale cached cover whenever `item.Metadata.CoverUrl` is present and differs from `GetArtworkSourceUrl(gameId, "cover")`.
- **README header:** Once `.github/cover.jpg` exists, use a centered 2-column `<table>` with `<img src=".github/cover.jpg" alt="<Title>" width="240" />` on the left and the 2×2 progress/status badges, `Vibe coded by SheeshFr`, Golem logo, and **`Play it on Golem`** on the right.
- **Org showcase:** When a game is marked **Finished**, its cover is prepended to the centered 4-per-row **Finished PC Ports** grid on `Golem-and-Kiln/.github/profile/README.md` (automated via `..\Kiln\tools\update_org_finished_showcase.ps1`).

---

## 2. README Mod Spice Scale (`scale head`) & Author Quote Block

- Finished/authored game repos replace `> [!IMPORTANT]` with `.github/badges/spice-scale.svg` up top and a Markdown quote block (`>`) directly underneath (no `Author's Note` badge/header). Every author quote block ends with `> -[SheeshFr](https://github.com/sheeshfr)`.
- The Spice Scale shows only the centered rating header (`Mostly QoL`, `Light Mods`, `Moderate Mods`, `Heavy Mods`, `Total Conversion` — no `"Mod Spice Scale"`, no `"X/5"`, no capsule) above a gently upward-arched green→red 5-notch track flanked by cartoony peppers, with the game's raw transparent Miniatures Art Style **`scale head`** floating directly above the active notch dot (no circle). Generated via `..\Kiln\tools\generate_spice_scale.py --level <1..5> --head <img_path> --out .github/badges/spice-scale.svg` (see [`../AGENTS.md`](../AGENTS.md)).

---

## 3. Release & Verification Workflow

- Bump `<GolemPlayVersion>` in `src/Golem/Golem.csproj` before each release.
- Build & run self-test:
  ```powershell
  & "R:\applications\Antigravity\Data\.dotnet\dotnet.exe" build "R:\Golem and Kiln\Golem\Golem.sln" -c Release
  ```
  Run `Golem.exe --self-test` (via `Start-Process -RedirectStandardOutput`) and require exit `0`.
- Publish GitHub Releases (`golem-v0.1.0-beta` + `golem-play-v0.1.0-beta`):
  ```powershell
  & "R:\Golem and Kiln\Golem\tools\publish_golem.ps1" -Upload -Notes "<summary>"
  ```
- Never commit `*.pdb` files or print/echo `GH_TOKEN` / `GITHUB_TOKEN`.
- License: **GNU GPL v3.0** (`LICENSE`).
