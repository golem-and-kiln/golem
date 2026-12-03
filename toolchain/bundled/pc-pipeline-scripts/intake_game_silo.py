#!/usr/bin/env python3
"""
intake_game_silo.py — Turnkey Game Silo Creator & Upstream Decompilation Runner
===============================================================================
Creates a self-contained Game Silo inside `training_data/games/<Game Title>/`,
snapshots clean binaries into `blackbox/`, runs Headless Ghidra 12.2 + Macro
Decompiler into `decompiled/ghidra_dump/`, optionally runs Layer-2 zero-token
cross-binary symbol transfer from an existing sibling Game Silo, and writes a
ready-to-reference `GAME_SILO.md` for downstream modding/porting projects.

Usage:
  python pipeline/scripts/intake_game_silo.py "Sniper: Art of Victory" "C:/Games/Sniper/Sniper.exe" \
      --year 2008 --developer "City Interactive" --engine "Argon / Chrome" \
      --ref-game "Chernobyl: Terrorist Attack"
"""

from __future__ import annotations

import argparse
import hashlib
import shutil
import subprocess
import sys
from pathlib import Path

PIPELINE_SCRIPTS_DIR = Path(__file__).resolve().parent
GOLEM_ROOT = PIPELINE_SCRIPTS_DIR.parents[2]
GAMES_DIR = GOLEM_ROOT / "semantic"
VAULT_GAMES_DIR = GOLEM_ROOT / "vault" / "pc" / "games"


def _resolve_existing_silo(name: str) -> Path:
    if (GAMES_DIR / name).exists():
        return GAMES_DIR / name
    if (VAULT_GAMES_DIR / name).exists():
        return VAULT_GAMES_DIR / name
    return GAMES_DIR / name


def sha256_of(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def notify_observer(title: str, status: str, popup: bool = True) -> None:
    observer_script = PIPELINE_SCRIPTS_DIR / "decomp_observer.py"
    if not observer_script.exists():
        return
    cmd = [sys.executable, str(observer_script), "--game", title, "--status", status, "--state-only"]
    if popup:
        cmd.append("--popup")
    subprocess.call(cmd)


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Ingest and decompile a new game into a self-contained Decomp Engine Game Silo."
    )
    parser.add_argument("title", type=str, help="Clean folder title under training_data/games/<Title>")
    parser.add_argument("binary", type=Path, help="Primary executable or DLL to decompile")
    parser.add_argument("--extra-binaries", nargs="*", type=Path, default=[], help="Optional companion DLLs/EXEs")
    parser.add_argument("--year", type=str, default="Unknown", help="Release year")
    parser.add_argument("--developer", type=str, default="Unknown", help="Original developer")
    parser.add_argument("--publisher", type=str, default="Unknown", help="Original publisher")
    parser.add_argument("--engine", type=str, default="Unknown", help="Engine name / family")
    parser.add_argument(
        "--ref-game",
        type=str,
        default=None,
        help="Optional existing silo name in training_data/games/ for Layer-2 zero-token sibling symbol transfer",
    )
    parser.add_argument("--skip-ghidra", action="store_true", help="Only stage blackbox/ and scaffold without running Ghidra yet")
    parser.add_argument("--no-popup", action="store_true", help="Do not auto-launch the Avalonia Milestone Observer popup window")
    args = parser.parse_args()

    primary_bin = args.binary.resolve()
    if not primary_bin.exists():
        print(f"[ERROR] Primary binary not found: {primary_bin}", file=sys.stderr)
        return 1

    silo_dir = GAMES_DIR / args.title
    intake_dir = silo_dir / "intake"
    blackbox_dir = intake_dir if not (silo_dir / "blackbox").exists() else (silo_dir / "blackbox")
    decompiled_dir = silo_dir / "decomp" if (silo_dir / "decomp").exists() else (silo_dir / "decompiled")
    dump_dir = decompiled_dir / "ghidra_dump"
    docs_dir = decompiled_dir / "engine_docs"
    dataset_dir = silo_dir / "dataset"

    for d in (blackbox_dir, decompiled_dir, docs_dir, dataset_dir):
        d.mkdir(parents=True, exist_ok=True)

    # 1. Copy clean blackbox binaries
    copied_bins: list[Path] = []
    for b in [primary_bin, *[p.resolve() for p in args.extra_binaries]]:
        if b.exists():
            dst = blackbox_dir / b.name
            shutil.copy2(b, dst)
            copied_bins.append(dst)

    primary_copy = blackbox_dir / primary_bin.name
    bin_hash = sha256_of(primary_copy)
    bin_size = primary_copy.stat().st_size

    print("=" * 76)
    print(f"[Game Silo Intake] Silo Folder : {silo_dir}")
    print(f"[Game Silo Intake] Binary      : {primary_copy.name} ({bin_size:,} bytes | SHA256: {bin_hash[:16]}...)")
    print("=" * 76)

    show_popup = not args.no_popup
    notify_observer(
        args.title,
        "Layer 0 Staged — Starting Headless Ghidra Layer-1 lift..." if not args.skip_ghidra else "Layer 0 Blackbox staged.",
        popup=show_popup,
    )

    # 2. Run Layer 1 + Layer 2 (Headless Ghidra + Macro Decompiler)
    if not args.skip_ghidra:
        ghidra_runner = PIPELINE_SCRIPTS_DIR / "ghidra_headless_analyze.py"
        rc = subprocess.call([sys.executable, str(ghidra_runner), str(primary_copy), "-o", str(dump_dir)])
        if rc != 0:
            print(f"[WARNING] Ghidra runner exited with code {rc}", file=sys.stderr)
        notify_observer(
            args.title,
            "Layer 1+2 Complete — Skeleton & singletons recovered.",
            popup=show_popup,
        )

        # 3. Optional Layer 2 Sibling Cross-Binary Transfer
        if args.ref_game:
            ref_silo = _resolve_existing_silo(args.ref_game)
            ref_dump = ref_silo / "decomp" / "ghidra_dump"
            if not ref_dump.exists():
                ref_dump = ref_silo / "decompiled" / "ghidra_dump"
            if ref_dump.exists():
                notify_observer(
                    args.title,
                    f"Running Layer 2 Sibling Cross-Binary Symbol Transfer from {args.ref_game}...",
                    popup=show_popup,
                )
                transfer_json = decompiled_dir / "cross_binary_transfer.json"
                transfer_md = decompiled_dir / "CROSS_BINARY_TRANSFER_REPORT.md"
                transfer_script = PIPELINE_SCRIPTS_DIR / "cross_binary_transfer.py"
                macro_script = PIPELINE_SCRIPTS_DIR / "macro_decompiler.py"
                subprocess.call([
                    sys.executable,
                    str(transfer_script),
                    str(ref_dump),
                    str(dump_dir),
                    "-o",
                    str(transfer_json),
                    "--report",
                    str(transfer_md),
                    "--apply-singletons",
                ])
                if transfer_json.exists():
                    subprocess.call([
                        sys.executable,
                        str(macro_script),
                        str(dump_dir),
                        "--merge-symbols",
                        str(transfer_json),
                        "--status",
                    ])
                mr_script = PIPELINE_SCRIPTS_DIR / "mod_readiness_builder.py"
                if mr_script.exists():
                    subprocess.call([sys.executable, str(mr_script), str(dump_dir), "--binary", str(primary_copy)])
                ref_hooks_dir = _resolve_existing_silo(args.ref_game) / "decompiled" / "verified_hooks_and_patches"
                if not ref_hooks_dir.exists():
                    ref_hooks_dir = _resolve_existing_silo(args.ref_game) / "decomp" / "verified_hooks_and_patches"
                reloc_script = PIPELINE_SCRIPTS_DIR / "mod_patch_relocator.py"
                if ref_hooks_dir.exists() and reloc_script.exists():
                    notify_observer(
                        args.title,
                        f"Running Layer 4 Binary Patch & Hook Relocator from {args.ref_game}...",
                        popup=show_popup,
                    )
                    subprocess.call([
                        sys.executable,
                        str(reloc_script),
                        "--ref-silo",
                        args.ref_game,
                        "--target-silo",
                        args.title,
                        "--transfer",
                        str(transfer_json),
                    ])
            else:
                print(f"[WARNING] Reference game dump not found at: {ref_dump}", file=sys.stderr)

    # 4. Generate GAME_SILO.md if not already present
    silo_md = silo_dir / "GAME_SILO.md"
    if not silo_md.exists():
        notes_name = f"{args.title.upper().replace(' ', '_').replace(':', '')}_TECHNICAL_NOTES.md"
        notes_path = decompiled_dir / notes_name
        if not notes_path.exists():
            notes_path.write_text(f"# {args.title} — Technical Reverse-Engineering Notes\n\n", encoding="utf-8")

        silo_md.write_text(
            f"# Game Silo — {args.title} ({args.year})\n\n"
            f"- **Developer:** {args.developer}\n"
            f"- **Engine:** {args.engine}\n"
            f"- **Primary Binary:** [`blackbox/{primary_copy.name}`](blackbox/{primary_copy.name}) "
            f"(`{bin_size:,}` bytes | SHA-256: `{bin_hash}`)\n"
            f"- **Decompilation Status:** {'Staged (Ghidra pending)' if args.skip_ghidra else 'Layer 1+2+4 Atlas Scaffolded (Complete Layer-3 Naming Before Mod Handoff)'}\n\n"
            f"---\n\n"
            f"## 1. How This Game Assisted `Decomp Engine`\n\n"
            f"- *Record new engine profiles, foreign-language glossary terms, middleware signatures, or JSONL pairs yielded by this game here.*\n\n"
            f"---\n\n"
            f"## 2. Downstream Project Reference & Copy/Paste Kit\n\n"
            f"| Need | Silo Path to Copy / Reference |\n"
            f"| :--- | :--- |\n"
            f"| **C++ Class & Struct Headers** | [`decompiled/ghidra_dump/macro/reconstructed_structs.h`](decompiled/ghidra_dump/macro/reconstructed_structs.h) |\n"
            f"| **Verified VAs, Singletons & Symbol Table** | [`decompiled/ghidra_dump/macro/symbols.json`](decompiled/ghidra_dump/macro/symbols.json) & [`MACRO_ARCHITECTURE.md`](decompiled/ghidra_dump/macro/MACRO_ARCHITECTURE.md) |\n"
            f"| **Layer 4 Caves, IAT, Floats & 5B Hook Contracts** | [`decompiled/ghidra_dump/macro/MOD_READINESS_ATLAS.md`](decompiled/ghidra_dump/macro/MOD_READINESS_ATLAS.md) & [`mod_readiness.json`](decompiled/ghidra_dump/macro/mod_readiness.json) |\n"
            f"| **Cross-Build Mod Relocation Ledger *(if sibling)* ** | [`decompiled/MOD_RELOCATION_LEDGER.md`](decompiled/MOD_RELOCATION_LEDGER.md) & [`mod_relocation_manifest.json`](decompiled/mod_relocation_manifest.json) |\n"
            f"| **Technical Notes & Offsets** | [`decompiled/{notes_name}`](decompiled/{notes_name}) |\n"
            f"| **Engine Architecture & Modding Docs** | [`decompiled/engine_docs/`](decompiled/engine_docs/) |\n"
            f"| **Enriched C Functions & Disassembly** | [`decompiled/ghidra_dump/decompiled/`](decompiled/ghidra_dump/decompiled/) & [`disasm/`](decompiled/ghidra_dump/disasm/) |\n"
            f"| **Clean Baseline Binary** | [`blackbox/{primary_copy.name}`](blackbox/{primary_copy.name}) |\n",
            encoding="utf-8",
        )

    notify_observer(args.title, "", popup=show_popup)
    total_games = sum(1 for p in GAMES_DIR.iterdir() if p.is_dir())
    print(f"[Game Silo Intake] Done! Total siloed games in training_data/games/: {total_games}")
    print(f"[Game Silo Intake] Remember to add a row to training_data/GAME_ROSTER.md and update CORPUS_MANIFEST.json.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
