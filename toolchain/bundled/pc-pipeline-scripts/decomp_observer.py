#!/usr/bin/env python3
"""Unified Multi-Platform Golem Launcher (N64 / PS2 / PC / PS1).

Writes `pipeline/observer_state.json` and launches (or live-updates via single-instance Named Pipe)
`Golem/Golem.exe`.
"""

from __future__ import annotations

import argparse
from datetime import datetime, timezone
import json
from pathlib import Path
import subprocess
import sys

PC_ROOT = Path(__file__).resolve().parents[2]
HUB_ROOT = PC_ROOT.parent
STATE_PATH = PC_ROOT / "pipeline" / "observer_state.json"
GOLEM_EXE = HUB_ROOT / "Golem" / "Golem.exe"
OBSERVER_EXE = GOLEM_EXE


def normalize_platform(raw: str | None, game: str | None = None) -> str:
    if raw:
        t = raw.strip().lower()
        if t in {"n64", "nintendo 64", "vr4300"}:
            return "n64"
        if t in {"ps2", "playstation 2", "ee"}:
            return "ps2"
        if t in {"pc", "win32", "x86"}:
            return "pc"
        if t in {"ps1", "psx", "playstation 1"}:
            return "ps1"
    if game:
        g = game.lower()
        if any(k in g for k in ("legacy of darkness", "castlevania", "goldeneye", "body harvest", "jet force")):
            return "n64"
        n64_dir = HUB_ROOT / "Nintedo 64"
        if n64_dir.is_dir():
            for d in n64_dir.iterdir():
                if d.is_dir() and d.name.lower() not in {"docs", "utilities", "iso"} and g in d.name.lower():
                    return "n64"
        if any(k in g for k in ("king's field", "eternal ring", "shadow tower", "ico")):
            return "ps2"
        if "silent hill" in g:
            return "ps1"
    return "pc"


def write_state(platform: str, game: str | None, status: str | None, bring_to_front: bool) -> dict:
    payload = {
        "updatedAt": datetime.now(timezone.utc).isoformat(),
        "activePlatform": platform,
        "activeGame": game or "",
        "liveStatus": status or "",
        "bringToFront": bool(bring_to_front),
    }
    STATE_PATH.parent.mkdir(parents=True, exist_ok=True)
    STATE_PATH.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
    return payload


def print_summary() -> None:
    print("=" * 72)
    print(" GOLEM :: HUB SNAPSHOT (SEMANTIC-FIRST)")
    print("=" * 72)
    n64_dir = HUB_ROOT / "Nintedo 64"
    if n64_dir.is_dir():
        n64_names = [d.name for d in sorted(n64_dir.iterdir()) if d.is_dir() and d.name.lower() not in {"docs", "utilities", "iso", "games"}]
        if (n64_dir / "games").is_dir():
            n64_names.extend(d.name for d in sorted((n64_dir / "games").iterdir()) if d.is_dir())
        print(f"  {'N64':<4}: {len(n64_names)} project(s) -> {', '.join(n64_names)}")
    for plat, rel in [("PS2", Path("PlayStation 2") / "games"), ("PC", Path("PC Games") / "training_data" / "games"), ("PS1", Path("PlayStation 1") / "games")]:
        gdir = HUB_ROOT / rel
        if not gdir.is_dir():
            continue
        names = [d.name for d in sorted(gdir.iterdir()) if d.is_dir() and d.name.lower() != "iso"]
        print(f"  {plat:<4}: {len(names)} project(s) -> {', '.join(names)}")
    print("=" * 72)


def main() -> int:
    ap = argparse.ArgumentParser(description="Unified Multi-Platform Decomp Observer Launcher")
    ap.add_argument("--platform", default=None, help="ps2 | pc | ps1")
    ap.add_argument("--game", default=None, help="Target game title")
    ap.add_argument("--status", default=None, help="Optional concise status banner text")
    ap.add_argument("--popup", action="store_true", help="Launch or update DecompObserver.exe UI")
    ap.add_argument("--focus", action="store_true", help="Bring Observer window to front")
    ap.add_argument("--pin", action="store_true", help="Pin Observer topmost")
    ap.add_argument("--summary", action="store_true", help="Print compact hub summary")
    ap.add_argument("--view", default=None, help="observer | pcport | publish | settings")
    ap.add_argument("--render-png", default=None, help="Render UI headlessly to PNG and exit")
    ap.add_argument("--tab", default=None, help="Legacy alias ignored (use --platform)")
    args = ap.parse_args()

    plat = normalize_platform(args.platform, args.game)
    write_state(plat, args.game, args.status, args.focus)

    if args.summary or (not args.popup and not args.render_png):
        print_summary()
        print(f"[golem] state updated: platform={plat} game={args.game or '(default)'}")

    if not args.popup and not args.render_png:
        return 0

    exe_path = GOLEM_EXE
    if not exe_path.is_file():
        print(f"[golem] executable not found: {exe_path}", file=sys.stderr)
        return 1

    cmd = [str(exe_path), "--platform", plat, "--hub-root", str(HUB_ROOT)]
    if args.game:
        cmd.extend(["--game", args.game])
    if args.view:
        cmd.extend(["--view", args.view])
    if args.focus:
        cmd.append("--focus")
    if args.pin:
        cmd.append("--pin")
    if args.render_png:
        cmd.extend(["--render-png", args.render_png])
        return subprocess.call(cmd)

    flags = getattr(subprocess, "DETACHED_PROCESS", 0) | getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0)
    subprocess.Popen(cmd, creationflags=flags)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
