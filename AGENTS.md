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
- **README header:** Replace the game's `<h1>` title text with `<p><img src=".github/cover.jpg" alt="<Title>" width="280" /></p>`, keep the 2×2 progress/status badges underneath, and link with **`Play it on Golem`**.

---

## 2. README "Author's Note" & Mod Spice Scale (1–5)

- Finished/authored game repos replace `> [!IMPORTANT]` with a custom GitHub-purple (`#8957E5`) `.github/badges/authors-note.svg` header, a tight voice-faithful bulleted note blending casual intent with technical port changes, and a `.github/badges/spice-scale.svg` **Mod Spice Scale (`1` = Mostly QoL → `5` = Total Conversion)**.
- The Spice Scale uses a gently upward-arched green→red 5-notch track flanked by cartoony spicy peppers (green jalapeño left, flaming red chili right) with a unique **Miniatures Art Style** character head or iconic item medallion on the active notch — generated via `..\Kiln\tools\generate_spice_scale.py` (see full rules in [`../AGENTS.md`](../AGENTS.md)).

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
