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

if [ -n "${GAMESCOPE_WAYLAND_DISPLAY:-}" ] || [ "${SteamGamepadUI:-0}" = "1" ] || [ "${SteamTenfoot:-0}" = "1" ]; then
  if [ -z "${AVALONIA_GLOBAL_SCALE_FACTOR:-}" ]; then
    _GOLEM_SETTINGS="${XDG_DATA_HOME:-$HOME/.local/share}/GolemPlay/settings.json"
    _UI_MODE=""
    if [ -f "$_GOLEM_SETTINGS" ]; then
      _UI_MODE=$(awk -F'"' '/"UiScaleMode"/ { print tolower($4); exit }' "$_GOLEM_SETTINGS" 2>/dev/null || true)
    fi
    _GOLEM_SCALE=""
    case "$_UI_MODE" in
      100) _GOLEM_SCALE="1.0" ;;
      115) _GOLEM_SCALE="1.15" ;;
      125) _GOLEM_SCALE="1.25" ;;
      140) _GOLEM_SCALE="1.4" ;;
      150) _GOLEM_SCALE="1.5" ;;
      175) _GOLEM_SCALE="1.75" ;;
      188) _GOLEM_SCALE="1.875" ;;
      200) _GOLEM_SCALE="2.0" ;;
      *)
        if command -v xrandr >/dev/null 2>&1; then
          _RES=$(xrandr --current 2>/dev/null | sed -n 's/.*current \([0-9][0-9]*\) x \([0-9][0-9]*\).*/\1 \2/p' | head -n 1 || true)
          if [ -n "$_RES" ]; then
            _W=${_RES%% *}
            _H=${_RES##* }
            _GOLEM_SCALE=$(awk -v w="$_W" -v h="$_H" 'BEGIN {
              if (w <= 0 || h <= 0) exit;
              sx = w / 1024.0;
              sy = h / 640.0;
              raw = (sx < sy) ? sx : sy;
              q = int(raw * 16.0 + 0.5) / 16.0;
              if (q < 1.0) q = 1.0;
              if (q > 3.0) q = 3.0;
              printf "%.4f", q;
            }' 2>/dev/null || true)
          fi
        fi
        ;;
    esac
    if [ -n "${_GOLEM_SCALE:-}" ]; then
      export AVALONIA_GLOBAL_SCALE_FACTOR="$_GOLEM_SCALE"
    fi
  fi
fi

exec "$DIR/Golem.Play" "$@"
