#!/usr/bin/env python3
"""
build_combined_dataset.py — Game Silo Counter & Unified ML JSONL Builder
========================================================================
Audits every game silo inside `training_data/games/*/` (reporting total game
count and per-game JSONL record counts) and optionally concatenates all
per-game `dataset/*.jsonl` files into a single training file for QLoRA / SFT.

Usage:
  # Print live scoreboard of all siloed games & training record counts:
  python pipeline/scripts/build_combined_dataset.py --summary

  # Build combined JSONL across all game silos:
  python pipeline/scripts/build_combined_dataset.py -o scratch/all_games_layer3.jsonl
"""

from __future__ import annotations

import argparse
import sys
from pathlib import Path

GOLEM_ROOT = Path(__file__).resolve().parents[2]
GAMES_DIR = GOLEM_ROOT / "semantic"
VAULT_GAMES_DIR = GOLEM_ROOT / "vault" / "pc" / "games"


def main() -> int:
    parser = argparse.ArgumentParser(description="Audit siloed games and optionally merge per-game JSONL datasets.")
    parser.add_argument("-o", "--output", type=Path, default=None, help="Optional output path for merged .jsonl")
    parser.add_argument("--summary", action="store_true", help="Print per-silo training summary")
    args = parser.parse_args()

    silos = sorted(
        [p for base in (GAMES_DIR, VAULT_GAMES_DIR) if base.exists() for p in base.iterdir() if p.is_dir()],
        key=lambda p: p.name.lower(),
    )
    print("=" * 84)
    print(f" GOLEM — SILOED GAMES AUDIT ({len(silos)} Games)")
    print("-" * 84)
    print(f"{'#':>2} | {'Game Silo':<30} | {'Blackbox':<8} | {'Decompiled':<10} | {'JSONL Pairs':>11}")
    print("-" * 84)

    total_records = 0
    all_jsonl_files: list[Path] = []

    for idx, silo in enumerate(silos, start=1):
        has_bb = "YES" if (silo / "blackbox").exists() and any((silo / "blackbox").iterdir()) else "NO"
        has_dec = "YES" if (silo / "decompiled").exists() and any((silo / "decompiled").iterdir()) else "NO"
        jsonls = sorted((silo / "dataset").glob("*.jsonl")) if (silo / "dataset").exists() else []
        rec_count = 0
        for jf in jsonls:
            all_jsonl_files.append(jf)
            with jf.open("r", encoding="utf-8") as f:
                rec_count += sum(1 for line in f if line.strip())
        total_records += rec_count
        print(f"{idx:>2} | {silo.name:<30} | {has_bb:<8} | {has_dec:<10} | {rec_count:>11,}")

    print("-" * 84)
    print(f"TOTAL SILOED GAMES: {len(silos)}   |   TOTAL SUPERVISED JSONL PAIRS: {total_records:,}")
    print("=" * 84)

    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        written = 0
        with args.output.open("w", encoding="utf-8", newline="\n") as out_f:
            for jf in all_jsonl_files:
                with jf.open("r", encoding="utf-8") as in_f:
                    for line in in_f:
                        if line.strip():
                            out_f.write(line if line.endswith("\n") else line + "\n")
                            written += 1
        print(f"[Merged] Wrote {written:,} records across {len(all_jsonl_files)} game dataset(s) -> {args.output}")

    return 0


if __name__ == "__main__":
    sys.exit(main())
