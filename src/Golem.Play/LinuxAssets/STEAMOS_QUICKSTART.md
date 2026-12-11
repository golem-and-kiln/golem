# Golem Play — SteamOS / Linux Handheld Quickstart

## 1. Extract `GolemPlay` on your handheld
Extract the Linux package into `~/GolemPlayApp/` (for example via Desktop Mode, Konsole, LocalSend, or SCP).

## 2. Register Golem Play as an App (for Steam "Add a Non-Steam Game...")
In Desktop Mode → Konsole, run:
```bash
cd ~/GolemPlayApp
chmod +x install_golem_play.sh launch_golem_play.sh Golem.Play
./install_golem_play.sh
```
This installs `golem-play.desktop` into `~/.local/share/applications/` (plus a Desktop shortcut and app icon) so **Golem Play** shows up automatically in:
- **Steam → Games → Add a Non-Steam Game to My Library…** (no manual browsing required!)
- Your KDE / Desktop Application Menu (**Games → Golem Play**)

*(Launching `launch_golem_play.sh` or `Golem.Play` once also registers the `.desktop` app entry automatically, or you can click **Register Linux / Steam App Shortcut** under **Settings → Handheld & Developer Mode**.)*

## 3. Switch to Gaming Mode
1. Open Steam in Desktop Mode → **Games → Add a Non-Steam Game to My Library…**
2. Check **Golem Play** in the list and click **Add Selected Programs**.
3. Switch back to **Gaming Mode** and launch **Golem Play**.
   - Steam Input maps your handheld controls to Xbox/XInput automatically.

## 4. Updates & Token Setup (Private GitHub Repos)
- Golem Play checks **Golem Build** (over LAN) and your **GitHub Release** on launch and prompts before downloading updates, keeping `~/GolemPlay/ROMs/`, `~/GolemPlay/Saves/`, and `~/GolemPlay/controls/` untouched.
- For private GitHub repos in **Steam Gaming Mode**, `launch_golem_play.sh` automatically loads `GH_TOKEN` / `GITHUB_TOKEN` from `~/.config/environment.d/*.conf`, `~/.bash_profile`, `~/.profile`, or `~/.bashrc`. Recommended permissions: `chmod 600 ~/.config/environment.d/golem.conf`.

## 5. Games, Proton & Sacred Storage (`~/GolemPlay/`)
- On first Windows PC port launch, Golem Play prompts to download **`proton-latest`** (GE-Proton x86_64) into `~/GolemPlay/proton/`. Alternative GE-Proton versions can be selected in **Settings → Proton Runtime**.
- `ROMs/<game>/` — Read-only ROM/ISO vault
- `Saves/<game>/` — Active per-game memcard saves (never overwritten by RC/app updates)
- `controls/<game>.json` — Per-game KB/Mouse & Controller bindings
- `releases/<game>/<version>/` — Installed game builds + `mods/`
