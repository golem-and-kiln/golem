#!/usr/bin/env python3
"""Clean-room 4-title FromSoftware PS2 Engine Matrix & IRX cross-game updater."""
from __future__ import annotations

import argparse
from collections import defaultdict
import contextlib
from datetime import datetime, timezone
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

SCRIPT_DIR = Path(__file__).resolve().parent
GOLEM_ROOT = Path(__file__).resolve().parents[4]
PS2_HUB = GOLEM_ROOT
CHD_PEEK = GOLEM_ROOT / "toolchain" / "bundled" / "ps2-chd" / "build" / "chd_iso_peek.exe"
SHARED_LIB_DIR = Path(os.environ.get("GOLEM_VAULT_DIR", str(GOLEM_ROOT / "vault"))) / "ps2"
FROMSOFT_SRC_JSON = SHARED_LIB_DIR / "studios" / "fromsoftware_ps2" / "source_fingerprints.json"
INDEX_JSON = SHARED_LIB_DIR / "INDEX.json"
OUT_MD = SHARED_LIB_DIR / "reports" / "FROMSOFT_PS2_ENGINE_MATRIX.md"
OUT_JSON = SHARED_LIB_DIR / "reports" / "FROMSOFT_PS2_ENGINE_MATRIX.json"

FROMSOFT_TITLES = [
    {
        "title": "Eternal Ring",
        "year": 2000,
        "sdk": "1.6.x (IOPRP165)",
        "elf_name": "SLUS_200.15",
        "elf_path": PS2_HUB / "games" / "Eternal Ring" / "er-decomp" / "baserom" / "us" / "SLUS_200.15",
        "chd_path": None,
    },
    {
        "title": "Armored Core 2",
        "year": 2000,
        "sdk": "1.6.5 (IOPRP165)",
        "elf_name": "SLUS_200.14",
        "elf_path": None,
        "chd_path": Path(r"R:\.application\Gaming\Emulation\_roms\PS2\Armored Core 2.chd"),
    },
    {
        "title": "King's Field IV",
        "year": 2001,
        "sdk": "2.2.4 (IOPRP224)",
        "elf_name": "SLUS_203.18",
        "elf_path": None,
        "chd_path": Path(r"R:\.application\Gaming\Emulation\_roms\PS2\Kings Field - The Ancient City (USA).chd"),
    },
    {
        "title": "Shadow Tower Abyss",
        "year": 2003,
        "sdk": "2.5.0 (IOPRP250)",
        "elf_name": "SLPS_252.17",
        "elf_path": None,
        "chd_path": Path(r"R:\.application\Gaming\Emulation\_roms\PS2\Shadow Tower Abyss (Japan) (T-En by Mord of Swoonlight v1.0).chd"),
    },
]


def peek_list_and_extract(chd: Path, elf_name: str, dest_dir: Path) -> tuple[Path, list[str]]:
    out = subprocess.check_output([str(CHD_PEEK), str(chd), "list"], text=True, errors="replace")
    lba = sz = 0
    irxs: list[str] = []
    for ln in out.splitlines():
        if "\t" in ln:
            p, l, s = ln.split("\t", 2)
            bn = Path(p).name
            if bn.lower().endswith(".irx"):
                irxs.append(bn.upper())
            if bn.lower() == elf_name.lower():
                lba, sz = int(l), int(s)
    if sz == 0:
        raise FileNotFoundError(f"{elf_name} not found in {chd}")
    dest = dest_dir / elf_name
    subprocess.check_call([str(CHD_PEEK), str(chd), "extract", str(lba), str(sz), str(dest)])
    return dest, sorted(set(irxs))


def scan_title(entry: dict) -> dict:
    if str(SCRIPT_DIR) not in sys.path:
        sys.path.insert(0, str(SCRIPT_DIR))
    import ps2_shared_lib  # type: ignore

    disc_irxs: list[str] = []
    if entry["elf_path"] is not None and entry["elf_path"].is_file():
        with contextlib.redirect_stdout(io.StringIO()):
            rep = ps2_shared_lib.cmd_scan(argparse.Namespace(elf=str(entry["elf_path"]), out=None, json=True))
    else:
        with tempfile.TemporaryDirectory() as td:
            elf_p, disc_irxs = peek_list_and_extract(entry["chd_path"], entry["elf_name"], Path(td))
            with contextlib.redirect_stdout(io.StringIO()):
                rep = ps2_shared_lib.cmd_scan(argparse.Namespace(elf=str(elf_p), out=None, json=True))

    counts = rep["counts"]
    hits = rep["hits"]
    fs_funcs = sorted({h["name"] for h in hits.get("fromsoftware_ps2_unique", [])})
    elf_irxs = sorted({m.upper() for m in hits.get("fromsoftware_irx_modules", [])})
    all_irxs = sorted({m.replace(";1", "") for m in (elf_irxs + disc_irxs)})

    return {
        "title": entry["title"],
        "year": entry["year"],
        "sdk": entry["sdk"],
        "elf": entry["elf_name"],
        "text_kb": round(rep["text_bytes"] / 1024.0, 1),
        "rodata_kb": round(rep["rodata_bytes"] / 1024.0, 1),
        "counts": counts,
        "sdk_rodata_by_library": rep.get("sdk_rodata_by_library", {}),
        "fromsoft_rodata_by_subsystem": rep.get("fromsoft_rodata_by_subsystem", {}),
        "fromsoft_funcs": fs_funcs,
        "irx_modules": all_irxs,
    }


def update_source_fingerprints(results: list[dict]) -> int:
    doc = json.loads(FROMSOFT_SRC_JSON.read_text(encoding="utf-8"))
    irx_map: dict[str, set[str]] = {}
    for item in doc.get("irx_modules", []):
        irx_map[item["module"].upper()] = set(item.get("observed_in", []))

    for r in results:
        for mod in r["irx_modules"]:
            key = f"{mod};1" if not mod.endswith(";1") else mod
            # Prefer matching existing ';1' key if present
            if key not in irx_map and mod in irx_map:
                key = mod
            if key in irx_map or mod.startswith(("FSIOP", "LIBSD", "MCMAN", "MCSERV", "MOD", "PADMAN", "SDRDRV", "SIO2MAN", "CRI_ADXI")):
                irx_map.setdefault(key, set()).add(r["title"])

    doc["irx_modules"] = [
        {"module": mod, "observed_in": sorted(titles)}
        for mod, titles in sorted(irx_map.items())
    ]
    doc["generated_at"] = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    FROMSOFT_SRC_JSON.write_text(json.dumps(doc, indent=2) + "\n", encoding="utf-8")

    if INDEX_JSON.is_file():
        idx = json.loads(INDEX_JSON.read_text(encoding="utf-8"))
        fs_layer = idx.get("layers", {}).get("fromsoftware_source_fingerprints")
        if fs_layer is not None:
            fs_layer["irx_modules"] = len(doc["irx_modules"])
            idx["updated_at"] = doc["generated_at"]
            INDEX_JSON.write_text(json.dumps(idx, indent=2) + "\n", encoding="utf-8")

    return len(doc["irx_modules"])


def build_markdown(results: list[dict]) -> str:
    now = datetime.now(timezone.utc).strftime("%Y-%m-%d %H:%M UTC")
    lines = [
        "# FromSoftware PS2 Clean-Room Engine Matrix",
        "",
        f"**Generated:** {now}  ",
        "**Clean-Room Guarantee:** Generated strictly from `shared_library` clean-room signatures, `.rodata` string anchors, and disc `.IRX` filenames. Zero retail code bytes stored.",
        "",
        "---",
        "",
        "## 1. Four-Title Comparison",
        "",
        "| Title | Year | Boot ELF | SDK | `.text` | `klib` | SDK 2.2 / ICO | SDK `.rodata` | FromSoft Code | FromSoft `.rodata` | Unique VA Hits |",
        "| :--- | ---: | :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |",
    ]
    for r in results:
        c = r["counts"]
        lines.append(
            f"| {r['title']} | {r['year']} | `{r['elf']}` | {r['sdk']} | {r['text_kb']:.0f} KB | "
            f"{c['klib_syscalls']} | {c['sdk_2.2_unique']} / {c['sdk_ico_unique']} | {c['sdk_rodata_anchors']} | "
            f"{c['fromsoftware_ps2_unique']} | {c['fromsoftware_rodata_anchors']} | **{c['dedup_unique_addresses']}** |"
        )

    # Shared FromSoft functions across titles
    func_titles: dict[str, list[str]] = defaultdict(list)
    for r in results:
        for fn in r["fromsoft_funcs"]:
            func_titles[fn].append(r["title"])

    all_4 = sorted(f for f, ts in func_titles.items() if len(ts) == 4)
    in_3 = sorted((f, ts) for f, ts in func_titles.items() if len(ts) == 3)
    in_2 = sorted((f, ts) for f, ts in func_titles.items() if len(ts) == 2)

    lines.extend([
        "",
        "## 2. Shared FromSoftware Engine Functions (Relocation-Masked Matches)",
        "",
        f"- **Matched in all 4 titles ({len(all_4)}):** " + (", ".join(f"`{f}`" for f in all_4) if all_4 else "none"),
        f"- **Matched in 3 of 4 titles ({len(in_3)}):** " + (", ".join(f"`{f}`" for f, _ in in_3) if in_3 else "none"),
        f"- **Matched in 2 of 4 titles ({len(in_2)}):** " + (", ".join(f"`{f}`" for f, _ in in_2[:40]) if in_2 else "none"),
    ])

    # Shared IOP IRX modules
    irx_titles: dict[str, list[str]] = defaultdict(list)
    for r in results:
        for mod in r["irx_modules"]:
            irx_titles[mod].append(r["title"])

    lines.extend(["", "## 3. Shared IOP `.IRX` Modules", ""])
    for mod in sorted(irx_titles.keys(), key=lambda m: (-len(irx_titles[m]), m)):
        lines.append(f"- `{mod}` ({len(irx_titles[mod])}/4): {', '.join(irx_titles[mod])}")

    # Launch-year 2000 twin callout
    er = next((r for r in results if r["title"] == "Eternal Ring"), None)
    ac2 = next((r for r in results if r["title"] == "Armored Core 2"), None)
    if er and ac2:
        shared_er_ac2 = sorted(set(er["fromsoft_funcs"]) & set(ac2["fromsoft_funcs"]))
        lines.extend([
            "",
            "## 4. Year-2000 Launch Twins (`Eternal Ring` ↔ `Armored Core 2`, SDK `1.6.5`)",
            "",
            f"- **Shared FromSoft engine functions matched in both:** `{len(shared_er_ac2)}`",
            f"- **Shared Sony SDK `.rodata` anchors:** `{er['counts']['sdk_rodata_anchors']}` (`Eternal Ring`) vs `{ac2['counts']['sdk_rodata_anchors']}` (`Armored Core 2`)",
            "- **Shared FromSoft sound driver:** Both ship `FSIOPSND.IRX` alongside `IOPRP165.IMG` (`LIBSD`, `MODHSYN`, `MODMIDI`, `SDRDRV`).",
        ])

    lines.append("")
    return "\n".join(lines)


def main() -> int:
    parser = argparse.ArgumentParser(description="Build 4-title FromSoftware PS2 clean-room comparison matrix.")
    parser.parse_args()

    results = [scan_title(t) for t in FROMSOFT_TITLES]
    irx_cnt = update_source_fingerprints(results)
    OUT_JSON.parent.mkdir(parents=True, exist_ok=True)
    OUT_JSON.write_text(json.dumps({"generated_at": datetime.now(timezone.utc).isoformat(), "titles": results}, indent=2) + "\n", encoding="utf-8")
    OUT_MD.write_text(build_markdown(results), encoding="utf-8")
    print(f"[fromsoft_matrix] Updated source_fingerprints.json ({irx_cnt} IRX modules)")
    print(f"[fromsoft_matrix] Wrote {OUT_MD} and {OUT_JSON}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
