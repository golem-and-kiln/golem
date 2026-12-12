#!/usr/bin/env bash
set -euo pipefail
DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

chmod +x "$DIR/Golem.Play" 2>/dev/null || true

# Ensure Golem Play is registered in ~/.local/share/applications for Steam Non-Steam Games
_APPS_DIR="$HOME/.local/share/applications"
_DESKTOP_FILE="$_APPS_DIR/golem-play.desktop"
_ICON_DIR="$HOME/.local/share/icons/hicolor/256x256/apps"
_ICON_FILE="$_ICON_DIR/golem-play.png"

mkdir -p "$_APPS_DIR" "$_ICON_DIR" 2>/dev/null || true
if [ -f "$DIR/golem-play.png" ]; then
  cp -f "$DIR/golem-play.png" "$_ICON_FILE" 2>/dev/null || true
fi

if [ ! -f "$_DESKTOP_FILE" ] || ! grep -Fq "Exec=\"$DIR/launch_golem_play.sh\"" "$_DESKTOP_FILE" 2>/dev/null; then
  cat > "$_DESKTOP_FILE" <<EOF
[Desktop Entry]
Version=1.0
Type=Application
Name=Golem Play
GenericName=Golem Handheld Launcher
Comment=Play and sync Golem PC ports over LAN
Exec="$DIR/launch_golem_play.sh"
Path=$DIR
Icon=${_ICON_FILE}
Terminal=false
Categories=Game;Utility;
StartupNotify=true
StartupWMClass=Golem.Play
EOF
  chmod +x "$_DESKTOP_FILE" 2>/dev/null || true
  command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$_APPS_DIR" >/dev/null 2>&1 || true
fi

exec "$DIR/Golem.Play" "$@"
