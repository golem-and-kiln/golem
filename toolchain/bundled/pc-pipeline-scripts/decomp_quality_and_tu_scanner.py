#!/usr/bin/env python3
r"""
decomp_quality_and_tu_scanner.py — PC & Console Silo Translation-Unit Live-Range Solver,
Anti-Machine-Output Readability Scorer & Cross-TU ABI Prototype Checker
========================================================================================
Brings the three core quality & boundary-recovery algorithms from `Voicedrew11/kfiv-decomp`
and `Voicedrew11/holyland` into the Upstream PC/Console Decomp Engine (`pipeline/scripts/`):

  1. Translation-Unit Live-Range Solver (`tu_scan.py` algorithm):
     Groups adjacent functions in `symbols.json` / `decompiled/` that share file-local
     statics, jump tables, or string literals whose live ranges overlap in address order,
     recovering original `.c` / `.cpp` translation unit boundaries on stripped binaries.
  2. Anti-Machine-Output Readability Scorer (`readability_scan.py` algorithm):
     Scans `reconstructed_structs.h`, `source/`, `native_port/`, and `decompiled/` to
     measure human-grade readability beyond function naming:
       - Structs recovered (zero `unkXX` / `field_0xXX` fields; `padXX` counted apart)
       - Struct fields named (%)
       - Struct field uses named (`->field` / `.field`) vs. raw pointer offset casts
       - Bit operations using named `UPPER_CASE` constants vs. magic hex masks
       - Machine-output debt counts (`goto`, raw casts, `unkXX` references)
  3. Cross-TU ABI Prototype Checker (`port_abi_check.py` algorithm):
     Detects functions declared with conflicting signatures across headers and `.c`/`.cpp`
     translation units.

Usage:
  python "pipeline/scripts/decomp_quality_and_tu_scanner.py" --game "Chernobyl Commando"
  python "pipeline/scripts/decomp_quality_and_tu_scanner.py" --all
"""

from __future__ import annotations

import argparse
import collections
import json
import re
import sys
from pathlib import Path
from typing import Any

SCRIPT_DIR = Path(__file__).resolve().parent
GOLEM_ROOT = SCRIPT_DIR.parents[2]
GAMES_ROOT = GOLEM_ROOT / "semantic"
VAULT_GAMES_ROOT = GOLEM_ROOT / "vault" / "pc" / "games"

sys.path.insert(0, str(SCRIPT_DIR))
from pc_lint_readability import (  # noqa: E402
    PADDING_FIELD_RE,
    UNKNOWN_FIELD_RE,
    lint_paths,
    scan_struct_and_field_metrics,
)
from pc_compile_check import check_compilation_and_abi  # noqa: E402


def find_symbols_json(silo_dir: Path) -> Path | None:
    candidates = [
        silo_dir / "decompiled" / "macro" / "symbols.json",
        silo_dir / "decompiled" / "symbols.json",
        silo_dir / "symbols.json",
    ]
    for c in candidates:
        if c.exists():
            return c
    found = list(silo_dir.glob("**/symbols.json"))
    return found[0] if found else None


def find_structs_headers(silo_dir: Path) -> list[Path]:
    headers: list[Path] = []
    for pat in ("**/reconstructed_structs.h", "decompiled/include/**/*.h", "source/engine/**/*.h", "native_port/**/*.h", "include/**/*.h"):
        for h in silo_dir.glob(pat):
            if "reference_src" not in h.parts:
                headers.append(h)
    seen: set[Path] = set()
    unique: list[Path] = []
    for h in headers:
        rp = h.resolve()
        if rp not in seen:
            seen.add(rp)
            unique.append(h)
    return unique


def solve_tu_groups_from_symbols(silo_dir: Path, sym_path: Path | None) -> dict[str, Any]:
    """Recover translation-unit groups from `symbols.json` class prefixes & shared globals/callees."""
    if not sym_path or not sym_path.exists():
        return {
            "total_functions": 0,
            "total_tu_groups": 0,
            "multi_function_tu_groups": 0,
            "functions_in_multi_groups": 0,
            "largest_tu_group_size": 0,
            "top_tu_groups": [],
        }

    data = json.loads(sym_path.read_text(encoding="utf-8", errors="ignore"))
    raw_funcs = data.get("functions", {})
    funcs: list[tuple[int, str, str, dict[str, Any]]] = []

    if isinstance(raw_funcs, dict):
        for k, v in raw_funcs.items():
            va_s = v.get("address", k) if isinstance(v, dict) else k
            try:
                va = int(str(va_s), 16)
            except ValueError:
                continue
            name = (v.get("name") or v.get("semantic_name") or k) if isinstance(v, dict) else str(v)
            subsys = (v.get("subsystem") or v.get("category") or "") if isinstance(v, dict) else ""
            funcs.append((va, name, subsys, v if isinstance(v, dict) else {}))
    elif isinstance(raw_funcs, list):
        for v in raw_funcs:
            if not isinstance(v, dict):
                continue
            va_s = v.get("address") or v.get("va") or "0x0"
            try:
                va = int(str(va_s), 16)
            except ValueError:
                continue
            name = v.get("semantic_name") or v.get("name") or f"sub_{va:08x}"
            subsys = v.get("subsystem") or v.get("category") or ""
            funcs.append((va, name, subsys, v))

    funcs.sort(key=lambda x: x[0])
    n = len(funcs)
    if n == 0:
        return {
            "total_functions": 0,
            "total_tu_groups": 0,
            "multi_function_tu_groups": 0,
            "functions_in_multi_groups": 0,
            "largest_tu_group_size": 0,
            "top_tu_groups": [],
        }

    tie: list[str | None] = [None] * n

    def join_span(a: int, b: int, why: str) -> None:
        if b - a > 95:
            return
        for c in range(a, b):
            if tie[c] is None:
                tie[c] = why

    # 1. Group by C++ class / module prefix (`Class::Method` or `Module_Verb`) when contiguous/overlapping
    prefix_users: dict[str, list[int]] = collections.defaultdict(list)
    for idx, (_, name, _, _) in enumerate(funcs):
        if "::" in name:
            pfx = name.split("::", 1)[0]
            if not pfx.startswith(("FUN_", "sub_", "thunk_")):
                prefix_users[pfx].append(idx)
        elif "_" in name and not name.startswith(("FUN_", "sub_", "thunk_", " crt_", "loc_")):
            pfx = name.split("_", 1)[0]
            if len(pfx) >= 3:
                prefix_users[pfx].append(idx)

    for pfx, indices in prefix_users.items():
        # Connect runs separated by at most 6 helper functions
        for i in range(len(indices) - 1):
            a, b = indices[i], indices[i + 1]
            if b - a <= 6:
                join_span(a, b, f"module/class `{pfx}` span ({funcs[a][1]} .. {funcs[b][1]})")

    # 2. Group by shared static globals / string references in `globals_accessed` or `strings`
    item_users: dict[str, list[int]] = collections.defaultdict(list)
    for idx, (_, _, _, meta) in enumerate(funcs):
        for g in meta.get("globals", []) or meta.get("globals_accessed", []):
            item_users[f"global:{g}"].append(idx)
        for s in meta.get("strings", []):
            if isinstance(s, str) and len(s) >= 4:
                item_users[f"str:{s[:32]}"].append(idx)

    for item_key, indices in item_users.items():
        if 2 <= len(indices) <= 30:
            first, last = min(indices), max(indices)
            if last - first <= 50:
                join_span(first, last, f"shared {item_key} ({funcs[first][1]} .. {funcs[last][1]})")

    groups: list[dict[str, Any]] = []
    start = 0
    for c in range(n):
        if c == n - 1 or tie[c] is None:
            cnt = c - start + 1
            why = tie[start] if start < c and tie[start] else "contiguous symbol unit"
            groups.append({
                "start_va": f"0x{funcs[start][0]:08x}",
                "end_va": f"0x{funcs[c][0]:08x}",
                "function_count": cnt,
                "first_func": funcs[start][1],
                "last_func": funcs[c][1],
                "reason": why,
            })
            start = c + 1

    multi = [g for g in groups if g["function_count"] >= 2]
    return {
        "total_functions": n,
        "total_tu_groups": len(groups),
        "multi_function_tu_groups": len(multi),
        "functions_in_multi_groups": sum(g["function_count"] for g in multi),
        "largest_tu_group_size": max((g["function_count"] for g in groups), default=0),
        "top_tu_groups": sorted(multi, key=lambda g: g["function_count"], reverse=True)[:15],
    }


def scan_readability_and_abi(silo_dir: Path) -> dict[str, Any]:
    """Scan structs, Pass-2 drafts / FUN_*.c, and authored L5 C/C++ sources separately without masking."""
    headers = find_structs_headers(silo_dir)
    reconstructed_h = [h for h in headers if h.name == "reconstructed_structs.h"]
    struct_scan_targets = reconstructed_h if reconstructed_h else headers
    hdr_metrics = scan_struct_and_field_metrics(struct_scan_targets)

    # Check compilation of reconstructed_structs.h if present
    structs_compiles = False
    if reconstructed_h:
        chk = check_compilation_and_abi(reconstructed_h[:1], arch="x86", cpp_headers=False)
        structs_compiles = chk["compile_failed"] == 0

    # Draft layer: prefer macro/tu_sources/*.cpp, else decompiled/**/FUN_*.c
    tu_sources_dir = silo_dir / "decompiled" / "ghidra_dump" / "macro" / "tu_sources"
    tu_cpp_files = sorted(tu_sources_dir.glob("*.cpp")) if tu_sources_dir.exists() else []
    if tu_cpp_files:
        draft_report = lint_paths(tu_cpp_files)
        draft_kind = "tu_sources"
    else:
        fun_c_files = sorted((silo_dir / "decompiled").glob("**/FUN_*.c"))[:250] if (silo_dir / "decompiled").exists() else []
        draft_report = lint_paths(fun_c_files)
        draft_kind = "decompiled_fun_c"

    draft_sm = draft_report["struct_and_field_metrics"]
    draft_rules = draft_report["counts_by_rule"]

    # Authored Layer-5 engine source (strictly engine L5 directories, never external plugin extras)
    l5_dirs: list[Path] = []
    for cand in (
        silo_dir / "source" / "engine",
        silo_dir / "native_port",
    ):
        if cand.exists():
            l5_dirs.append(cand)
    l5_summary: dict[str, Any] = {
        "present": bool(l5_dirs),
        "paths": [str(p.relative_to(silo_dir)) for p in l5_dirs],
        "files": 0,
        "clean_files": 0,
        "lint_findings": 0,
        "compile_passed": 0,
        "compile_failed": 0,
        "abi_mismatch_count": 0,
    }
    if l5_dirs:
        l5_lint = lint_paths(l5_dirs)
        l5_summary["files"] = l5_lint["files_scanned"]
        l5_summary["clean_files"] = l5_lint["clean_files"]
        l5_summary["lint_findings"] = l5_lint["total_findings"]
        # Run compiler syntax + ABI check on source/engine and native_port
        eng_dir = silo_dir / "source" / "engine"
        if eng_dir.exists():
            inc_extra = [silo_dir / "decompiled" / "include"] if (silo_dir / "decompiled" / "include").exists() else []
            l5_cc = check_compilation_and_abi([eng_dir], arch="x86", include_dirs=inc_extra, strict_c=True)
            l5_summary["compile_passed"] = l5_cc["compile_passed"]
            l5_summary["compile_failed"] = l5_cc["compile_failed"]
            l5_summary["abi_mismatch_count"] = l5_cc["abi_mismatch_count"]

    return {
        "headers_scanned": len(struct_scan_targets),
        "reconstructed_structs_compiles": structs_compiles,
        "structs_recovered": f"{hdr_metrics['structs_zero_unk']} / {hdr_metrics['structs_total']} ({hdr_metrics['structs_recovered_pct']:.2f}%)",
        "struct_fields_named": f"{hdr_metrics['struct_fields_named']} / {hdr_metrics['struct_fields_total']} ({hdr_metrics['struct_fields_named_pct']:.2f}%)",
        "struct_fields_placeholder": hdr_metrics["struct_fields_placeholder"],
        "padding_fields_excluded": hdr_metrics["padding_fields_excluded"],
        "draft_layer": {
            "kind": draft_kind,
            "files_scanned": draft_report["files_scanned"],
            "clean_files": draft_report["clean_files"],
            "total_lint_findings": draft_report["total_findings"],
            "field_uses_named": f"{draft_sm['field_uses_named']} / {draft_sm['field_uses_named'] + draft_sm['field_uses_placeholder']} ({draft_sm['field_uses_named_pct']:.2f}%)",
            "raw_pointer_offset_casts": draft_rules.get("offset-cast", 0),
            "gotos": draft_rules.get("goto-stmt", 0),
            "machine_vars": draft_rules.get("ghidra-var", 0) + draft_rules.get("cosmetic-var", 0),
        },
        "authored_l5_source": l5_summary,
        "cross_tu_abi_mismatch_count": l5_summary["abi_mismatch_count"],
    }


def analyze_game(silo_dir: Path) -> dict[str, Any]:
    sym_path = find_symbols_json(silo_dir)
    tu_res = solve_tu_groups_from_symbols(silo_dir, sym_path)
    qual_res = scan_readability_and_abi(silo_dir)
    report = {
        "game": silo_dir.name,
        "symbols_path": str(sym_path.relative_to(silo_dir)) if sym_path else None,
        "tu_scan": tu_res,
        "readability_and_abi": qual_res,
    }

    out_dir = silo_dir / "decompiled" / "macro"
    if not out_dir.exists():
        out_dir = silo_dir / "decompiled" if (silo_dir / "decompiled").exists() else silo_dir
    out_dir.mkdir(parents=True, exist_ok=True)
    (out_dir / "readability_and_tu_report.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    return report


def main() -> None:
    ap = argparse.ArgumentParser(description="PC & Console Silo TU Live-Range & Readability Scanner")
    ap.add_argument("--game", help="Game folder under training_data/games/")
    ap.add_argument("--all", action="store_true", help="Scan all silos in training_data/games/")
    args = ap.parse_args()

    targets: list[Path] = []
    if args.all or not args.game:
        targets = sorted(d for d in GAMES_ROOT.iterdir() if d.is_dir()) if GAMES_ROOT.exists() else []
    else:
        cand = (GAMES_ROOT / args.game) if (GAMES_ROOT / args.game).exists() else (VAULT_GAMES_ROOT / args.game)
        targets = [cand]

    print(f"{'Game Silo':<28} | {'Fns':>5} | {'TU Grps':>7} | {'Real Fields Named':<22} | {'Draft Lint Debt':>15} | {'L5 C Clean':>10}")
    print("-" * 106)
    for t in targets:
        r = analyze_game(t)
        tu = r["tu_scan"]
        q = r["readability_and_abi"]
        dl = q["draft_layer"]
        l5 = q["authored_l5_source"]
        l5_str = f"{l5['clean_files']}/{l5['files']}" if l5["files"] else "0/0"
        print(
            f"{r['game']:<28} | {tu['total_functions']:>5} | {tu['multi_function_tu_groups']:>7} | "
            f"{q['struct_fields_named']:<22} | {dl['total_lint_findings']:>15,} | {l5_str:>10}",
            flush=True,
        )


if __name__ == "__main__":
    main()
