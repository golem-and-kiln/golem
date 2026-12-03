#!/usr/bin/env python3
"""Honest Symbol Linter ("Earn the Name" Gate) & Atomic Reclassifier for PC `symbols.json`.

Usage:
    python pipeline/scripts/pc_lint_symbols.py <symbols.json> --check
    python pipeline/scripts/pc_lint_symbols.py <symbols.json> --apply-map <reclass_map.json>
"""

from __future__ import annotations

import argparse
import collections
import json
import re
import shutil
import sys
from pathlib import Path
from typing import Any

SCRIPT_DIR = Path(__file__).resolve().parent
PIPELINE_ROOT = SCRIPT_DIR.parent
PROFILES_DIR = PIPELINE_ROOT / "engine_profiles"

sys.path.insert(0, str(SCRIPT_DIR))
from pc_lint_readability import UNKNOWN_FIELD_RE  # noqa: E402

VALID_IDENT_PART_RE = re.compile(r"^[A-Za-z_][A-Za-z0-9_]*$")
GENERIC_PLACEHOLDER_RE = re.compile(
    r"(?:Update_m_dwField_|ProcessBatch|\bUnknown\b|^Func_|::Func_|^Sub_|::Sub_|^FUN_|::FUN_|^fn_00|::fn_00)"
)

INVERSION_RULES: list[tuple[str, re.Pattern[str], str]] = [
    (
        "CRT",
        re.compile(r"(?:wdl|script|jit|entity|bmap|wrs|multiplayer|server|client|renderqueues|archive|savegame)", re.I),
        "Engine/scripting/VFS method misattributed to CRT",
    ),
    (
        "CDPlayNetMgr",
        re.compile(r"(?:physics|rigidbody|geom|bsp|wmb|mdl|hmp|tga|water|ripple|inertia|(?-i:(?:^|_)ODE(?:$|_)|Ode(?=[A-Z0-9_]|$))|trimesh|aabb|lightmap|mesh|collide|polyhedron)", re.I),
        "Physics/asset/collision method misattributed to CDPlayNetMgr",
    ),
    (
        "CLevelPhysicsMgr",
        re.compile(r"(?:render|d3d|texture|mipmap|shader|effect|sky|fog|viewport|gamma|rgb|sampler|fvf|sprite|lightmap|sunlight)", re.I),
        "Rendering/D3D9 method misattributed to CLevelPhysicsMgr",
    ),
    (
        "CAudioStreamMgr",
        re.compile(r"(?:directplay|dplay|net|client|host|packet|session|render|texture)", re.I),
        "Networking/rendering method misattributed to CAudioStreamMgr",
    ),
]


def parse_va(val: Any) -> int:
    s = str(val).strip()
    return int(s, 16) if s.lower().startswith("0x") else int(s, 10)


def normalize_hex_va(va: int) -> str:
    return f"0x{va:08x}"


def is_valid_cpp_symbol(name: str) -> bool:
    if not name or any(ch in name for ch in "<>,. []()"):
        return False
    parts = name.split("::")
    if len(parts) > 2:
        return False
    return all(bool(VALID_IDENT_PART_RE.match(p)) for p in parts)


def extract_func_name(entry: Any) -> str:
    if isinstance(entry, dict):
        return str(entry.get("name") or entry.get("semantic_name") or "")
    return str(entry)


def set_func_name(entry: Any, new_name: str) -> Any:
    if isinstance(entry, dict):
        updated = dict(entry)
        updated["name"] = new_name
        return updated
    return new_name


def check_symbols(sym_path: Path) -> dict[str, Any]:
    data = json.loads(sym_path.read_text(encoding="utf-8"))
    meta = data.get("meta", {}) if isinstance(data.get("meta"), dict) else {}
    singletons = data.get("singletons", {}) if isinstance(data.get("singletons"), dict) else {}
    functions = data.get("functions", {}) if isinstance(data.get("functions"), dict) else {}
    struct_fields = data.get("struct_fields", {}) if isinstance(data.get("struct_fields"), dict) else {}

    engine_limit = parse_va(meta["engine_limit"]) if meta.get("engine_limit") else None
    allowed_dups = set(meta.get("allowed_identical_thunks", []))

    findings: list[dict[str, str]] = []
    counts: collections.Counter[str] = collections.Counter()

    def add_finding(rule: str, loc: str, msg: str) -> None:
        counts[rule] += 1
        findings.append({"rule": rule, "location": loc, "message": msg})

    # 1. Middleware mislabel check against engine profile
    profile_id = meta.get("engine_profile")
    if profile_id and "bullet_range" in meta:
        prof_path = PROFILES_DIR / f"{profile_id}.json"
        if prof_path.exists():
            prof = json.loads(prof_path.read_text(encoding="utf-8"))
            phys_mw = str(prof.get("physics_middleware", "")).lower()
            if "bullet" not in phys_mw:
                add_finding(
                    "middleware-mislabel",
                    "meta.bullet_range",
                    f"`bullet_range` present on profile `{profile_id}` (physics: `{prof.get('physics_middleware')}`)",
                )

    # 2. Check singleton & global names & identifiers
    for va_s, s_info in sorted(singletons.items()):
        s_name = s_info.get("name", "") if isinstance(s_info, dict) else str(s_info)
        if not is_valid_cpp_symbol(s_name):
            add_finding("invalid-ident", f"singletons.{va_s}", f"Invalid C++ identifier `{s_name}`")

    globals_map = data.get("globals", {}) if isinstance(data.get("globals"), dict) else {}
    for va_s, g_name in sorted(globals_map.items()):
        if isinstance(g_name, str) and not VALID_IDENT_PART_RE.match(g_name):
            add_finding("invalid-ident", f"globals.{va_s}", f"Invalid C identifier `{g_name}`")

    # 3. Check functions (duplicates, invalid-ident, generic-placeholder, class-method-inversion)
    name_to_vas: dict[str, list[str]] = collections.defaultdict(list)
    engine_fn_count = 0
    for va_s, entry in sorted(functions.items()):
        try:
            va = parse_va(va_s)
        except ValueError:
            add_finding("invalid-ident", f"functions.{va_s}", f"Unparseable VA key `{va_s}`")
            continue

        name = extract_func_name(entry)
        allow_dup = isinstance(entry, dict) and bool(entry.get("allow_duplicate"))
        in_engine = engine_limit is None or va < engine_limit
        if in_engine:
            engine_fn_count += 1

        if not is_valid_cpp_symbol(name):
            add_finding("invalid-ident", f"functions.{va_s}", f"Invalid C++ symbol `{name}`")

        if in_engine and GENERIC_PLACEHOLDER_RE.search(name):
            add_finding("generic-placeholder", f"functions.{va_s}", f"Placeholder engine function name `{name}`")

        if "::" in name:
            cls_name, meth_name = name.split("::", 1)
            for inv_cls, inv_re, inv_msg in INVERSION_RULES:
                if cls_name == inv_cls and inv_re.search(meth_name):
                    add_finding("class-method-inversion", f"functions.{va_s}", f"{name} ({inv_msg})")
                    break

        if not allow_dup and va_s not in allowed_dups and not re.search(r"_(?:00)?[0-9a-fA-F]{6,8}$", name):
            name_to_vas[name].append(va_s)

    for name, vas in sorted(name_to_vas.items()):
        if len(vas) > 1:
            add_finding("duplicate-name", ", ".join(vas), f"`{name}` assigned to {len(vas)} VAs: {', '.join(vas)}")

    # 4. Check struct_fields (identifiers and real semantic vs. placeholder counts)
    real_fields = 0
    placeholder_fields = 0
    for cls_name, f_map in sorted(struct_fields.items()):
        if not is_valid_cpp_symbol(cls_name):
            add_finding("invalid-ident", f"struct_fields.{cls_name}", f"Invalid struct name `{cls_name}`")
        if not isinstance(f_map, dict):
            continue
        for off_s, triple in sorted(f_map.items()):
            f_name = str(triple[1]) if isinstance(triple, list) and len(triple) >= 2 else ""
            if not f_name or not VALID_IDENT_PART_RE.match(f_name):
                add_finding("invalid-ident", f"struct_fields.{cls_name}.{off_s}", f"Invalid field identifier `{f_name}`")
            elif UNKNOWN_FIELD_RE.match(f_name):
                placeholder_fields += 1
            else:
                real_fields += 1

    total_fields = real_fields + placeholder_fields
    return {
        "symbols_path": str(sym_path),
        "total_functions": len(functions),
        "engine_functions": engine_fn_count,
        "total_singletons": len(singletons),
        "struct_fields_named": real_fields,
        "struct_fields_placeholder": placeholder_fields,
        "struct_fields_named_pct": round(100.0 * real_fields / total_fields, 2) if total_fields else 100.0,
        "total_findings": len(findings),
        "counts_by_rule": dict(sorted(counts.items(), key=lambda kv: (-kv[1], kv[0]))),
        "findings": findings,
    }


def apply_reclass_map(sym_path: Path, map_path: Path) -> dict[str, int]:
    """Atomically apply a reclassification map to `symbols.json` after creating `.bak`."""
    bak_path = sym_path.with_suffix(".json.bak")
    shutil.copy2(sym_path, bak_path)

    data = json.loads(sym_path.read_text(encoding="utf-8"))
    rmap = json.loads(map_path.read_text(encoding="utf-8"))
    stats = collections.Counter()

    # 1. Meta updates
    meta = data.setdefault("meta", {})
    for key in rmap.get("meta_delete", []):
        if key in meta:
            del meta[key]
            stats["meta_deleted"] += 1
    for key, val in rmap.get("meta_set", {}).items():
        meta[key] = val
        stats["meta_set"] += 1

    # 2. Singletons updates
    singletons = data.setdefault("singletons", {})
    for va_s in rmap.get("singletons_remove", []):
        norm_va = normalize_hex_va(parse_va(va_s))
        for k in [k for k in list(singletons.keys()) if normalize_hex_va(parse_va(k)) == norm_va]:
            del singletons[k]
            stats["singletons_removed"] += 1
    for va_s, info in rmap.get("singletons_set", {}).items():
        norm_va = normalize_hex_va(parse_va(va_s))
        singletons[norm_va] = info
        stats["singletons_set"] += 1

    # 3. Class prefix renames across functions, globals, and struct_fields
    cls_renames: dict[str, str] = rmap.get("class_prefix_renames", {})
    functions = data.setdefault("functions", {})
    if cls_renames:
        for va_s, entry in list(functions.items()):
            old_name = extract_func_name(entry)
            if "::" in old_name:
                cls, meth = old_name.split("::", 1)
                if cls in cls_renames:
                    functions[va_s] = set_func_name(entry, f"{cls_renames[cls]}::{meth}")
                    stats["functions_prefix_renamed"] += 1

        globals_map = data.setdefault("globals", {})
        for va_s, g_name in list(globals_map.items()):
            if not isinstance(g_name, str):
                continue
            for old_cls, new_cls in cls_renames.items():
                pfx = f"g_{old_cls}_"
                if g_name.startswith(pfx):
                    globals_map[va_s] = f"g_{new_cls}_{g_name[len(pfx):]}"
                    stats["globals_prefix_renamed"] += 1
                    break

    # 4. Exact function renames by VA
    fn_renames: dict[str, str] = rmap.get("function_renames", {})
    va_lookup = {normalize_hex_va(parse_va(k)): k for k in functions.keys()}
    for raw_va, new_name in fn_renames.items():
        norm_va = normalize_hex_va(parse_va(raw_va))
        target_key = va_lookup.get(norm_va, norm_va)
        old_entry = functions.get(target_key)
        functions[target_key] = set_func_name(old_entry, new_name) if old_entry is not None else new_name
        stats["functions_va_renamed"] += 1

    # 5. Exact global renames by VA
    globals_map = data.setdefault("globals", {})
    g_lookup = {normalize_hex_va(parse_va(k)): k for k in globals_map.keys()}
    for raw_va, new_name in rmap.get("global_renames", {}).items():
        norm_va = normalize_hex_va(parse_va(raw_va))
        globals_map[g_lookup.get(norm_va, norm_va)] = new_name
        stats["globals_va_renamed"] += 1

    # 6. Struct moves / merges and explicit field updates (snapshot first to prevent chaining)
    struct_fields = data.setdefault("struct_fields", {})
    all_struct_moves = dict(cls_renames)
    all_struct_moves.update(rmap.get("struct_moves", {}))
    moved_sources = {
        old_cls: struct_fields.pop(old_cls)
        for old_cls, new_cls in all_struct_moves.items()
        if old_cls != new_cls and old_cls in struct_fields
    }
    for old_cls, src_map in moved_sources.items():
        new_cls = all_struct_moves[old_cls]
        dst_map = struct_fields.setdefault(new_cls, {})
        for off_s, triple in src_map.items():
            dst_map.setdefault(off_s, triple)
        stats["structs_moved"] += 1

    for cls_name, f_updates in rmap.get("struct_field_updates", {}).items():
        dst_map = struct_fields.setdefault(cls_name, {})
        for off_s, triple in f_updates.items():
            dst_map[off_s] = triple
            stats["struct_fields_updated"] += 1

    sym_path.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")
    return dict(stats)


def main() -> int:
    parser = argparse.ArgumentParser(description="Honest Symbol Linter & Reclassifier for PC symbols.json")
    parser.add_argument("symbols_json", type=Path, help="Path to macro/symbols.json")
    parser.add_argument("--check", action="store_true", help="Run symbol hygiene checks and exit 1 on findings")
    parser.add_argument("--apply-map", type=Path, default=None, help="Apply reclassification JSON map atomically")
    parser.add_argument("--json", type=Path, default=None, help="Write lint report JSON")
    parser.add_argument("--max-details", type=int, default=30, help="Max sample findings to display")
    args = parser.parse_args()

    if not args.symbols_json.exists():
        print(f"[ERROR] File not found: {args.symbols_json}", file=sys.stderr)
        return 2

    if args.apply_map:
        if not args.apply_map.exists():
            print(f"[ERROR] Map file not found: {args.apply_map}", file=sys.stderr)
            return 2
        stats = apply_reclass_map(args.symbols_json, args.apply_map)
        print(f"[SymbolReclass] Applied {args.apply_map.name} -> {args.symbols_json} | stats={json.dumps(stats)}")

    report = check_symbols(args.symbols_json)
    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps(report, indent=2), encoding="utf-8")

    print("=" * 72)
    print(
        f"PC Symbol Lint | Engine fns: {report['engine_functions']} (total {report['total_functions']})"
        f" | Singletons: {report['total_singletons']}"
        f" | Named struct fields: {report['struct_fields_named']}/{report['struct_fields_named'] + report['struct_fields_placeholder']}"
        f" ({report['struct_fields_named_pct']:.1f}%)"
    )
    print(f"Total symbol findings: {report['total_findings']}")
    if report["counts_by_rule"]:
        print("-" * 72)
        for rule_id, cnt in report["counts_by_rule"].items():
            print(f"  {rule_id:<26s}: {cnt}")
        if args.max_details > 0:
            print("-" * 72)
            for item in report["findings"][: args.max_details]:
                print(f"  [{item['rule']}] {item['location']}: {item['message']}")
    else:
        print("  All symbol hygiene checks passed with 0 findings!")
    print("=" * 72)

    if (args.check or not args.apply_map) and report["total_findings"] > 0:
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
