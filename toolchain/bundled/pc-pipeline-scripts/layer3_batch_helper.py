#!/usr/bin/env python3
"""
layer3_batch_helper.py — Reusable Digest Sharder & JSON Symbol Validator/Sanitizer
for the Decomp Engine 3-Tier Layer-3 (`100%` Human/Semantic Verification) Pipeline.

Subcommands:
  1. prep:
     Compacts `<dump_dir>/macro/.digests/<Sub>_tierA_large.txt` (~45-55% smaller by
     stripping Ghidra local variable boilerplate) for Carbon, and shards
     `<Sub>_tierB_med.txt` (<=55 fns/shard) + `<Sub>_tierC_tiny.txt` (<=65 fns/shard)
     into bounded chunks for parallel `Flash` (`tier_b_namer`) subagents.

     Usage:
       python layer3_batch_helper.py prep "<dump_dir>" --subsystems "Scene_Renderer" --out-dir "<scratch_dir>" --prefix move78

  2. validate:
     Merges, normalizes, and sanitizes all `<out_dir>/<prefix>_tier*.json` shard outputs
     against `<dump_dir>/macro/symbols.json`, enforcing 7 C++ & symbol hygiene gates:
       - Warns on hex address suffixes (`_004xxxxx`) or generic names (`FUN_`, `::Unk`, `fn_`)
       - Auto-pads 2-element `[type, name]` struct fields to `["type", "name", ""]`
       - Sanitizes invalid C++ identifier chars in field names (e.g. `m_vPos.x` -> `m_vPos_x`)
       - Strips placeholder field names (`m_dwField_*`, `field_*`, `unk_*`)
       - Flags massive array-overlap hazards (`[N > 64]` at low offsets overlapping scalar fields)
       - Handles both string and dict metadata in `symbols["singletons"]`
       - Outputs `<out_dir>/<prefix>_all_normalized.json` ready for `macro_decompiler.py --merge-symbols`

     Usage:
       python layer3_batch_helper.py validate "<dump_dir>" --out-dir "<scratch_dir>" --prefix move78 [--drop-structs ETexture]
"""

import argparse
import glob
import json
import math
import os
import pathlib
import re
import sys


LOCAL_DECL_RE = re.compile(
    r"^\s+(undefined\d*|int|uint|float\d*|char|void|double|short|byte|bool|long|ulong|ushort|uchar|DWORD|BYTE|WORD)\s+\**[a-zA-Z0-9_]+\s*(\[\d+\])?;\s*$"
)
HEX_SUFFIX_RE = re.compile(r"_[0-9a-fA-F]{6,8}$")
VALID_C_IDENT_RE = re.compile(r"^[A-Za-z_][A-Za-z0-9_]*$")
ARRAY_LEN_RE = re.compile(r"\[(\d+)\]")


def cmd_prep(args: argparse.Namespace) -> None:
    dump_dir = pathlib.Path(args.dump_dir)
    digests_dir = dump_dir / "macro" / ".digests"
    if not digests_dir.exists():
        sys.exit(f"[ERROR] Digests directory not found: {digests_dir} (run macro_decompiler.py --export-digest first)")

    out_dir = pathlib.Path(args.out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    sub_names = [s.strip() for s in args.subsystems.split(",") if s.strip()]

    out_a = []
    fns_b = []
    fns_c = []
    cnt_a = 0

    for sub_name in sub_names:
        src_a = digests_dir / f"{sub_name}_tierA_large.txt"
        if src_a.exists():
            txt_a = src_a.read_text(encoding="utf-8")
            parts_a = txt_a.split("=== VA: ")
            if parts_a[0].strip():
                out_a.append(parts_a[0].rstrip())
            for blk in parts_a[1:]:
                cnt_a += 1
                lines = ("=== VA: " + blk).splitlines()
                meta = [l for l in lines[:8] if l.startswith(("=== VA:", "Callers:", "Callees:", "Strings:", "APIs:"))]
                body = [
                    l for l in lines
                    if not l.startswith(("=== VA:", "Callers:", "Callees:", "Strings:", "APIs:", "/* WARNING:"))
                ]
                code = [l for l in body if not LOCAL_DECL_RE.match(l)]
                if len(code) > args.max_tier_a_lines:
                    interesting = [
                        l for l in code[30:-12]
                        if ('"' in l or "in_ECX" in l or "vftable" in l or "FUN_" in l or "D3DX" in l)
                    ][:18]
                    code = code[:30] + ["  /* ... */"] + interesting + ["  /* ... */"] + code[-12:]
                out_a.append("\n".join(meta + code))

        src_b = digests_dir / f"{sub_name}_tierB_med.txt"
        if src_b.exists():
            parts_b = src_b.read_text(encoding="utf-8").split("=== VA: ")
            fns_b.extend("=== VA: " + b for b in parts_b[1:])

        src_c = digests_dir / f"{sub_name}_tierC_tiny.txt"
        if src_c.exists():
            parts_c = src_c.read_text(encoding="utf-8").split("=== VA: ")
            fns_c.extend("=== VA: " + c for c in parts_c[1:])

    dst_a = out_dir / f"{args.prefix}_tierA_compact.txt"
    res_a = "\n\n".join(out_a)
    dst_a.write_text(res_a, encoding="utf-8")
    print(f"[prep] TierA compact: {cnt_a} fns ({len(res_a.splitlines())} lines) -> {dst_a}")

    def write_shards(items: list[str], tier_tag: str, max_per_shard: int) -> None:
        if not items:
            print(f"[prep] {tier_tag}: 0 fns")
            return
        n_shards = max(1, math.ceil(len(items) / max_per_shard))
        chunk_sz = math.ceil(len(items) / n_shards)
        for i in range(n_shards):
            chunk = items[i * chunk_sz : (i + 1) * chunk_sz]
            p = out_dir / f"{args.prefix}_{tier_tag}_part{i + 1}.txt"
            txt = "\n".join(chunk)
            p.write_text(txt, encoding="utf-8")
            print(f"[prep] {tier_tag} shard {i + 1}/{n_shards}: {len(chunk)} fns ({len(txt.splitlines())} lines) -> {p}")

    write_shards(fns_b, "tierB", args.max_tier_b)
    write_shards(fns_c, "tierC", args.max_tier_c)


def cmd_validate(args: argparse.Namespace) -> None:
    dump_dir = pathlib.Path(args.dump_dir)
    symbols_path = dump_dir / "macro" / "symbols.json"
    if not symbols_path.exists():
        sys.exit(f"[ERROR] symbols.json not found: {symbols_path}")

    out_dir = pathlib.Path(args.out_dir)
    pattern = str(out_dir / f"{args.prefix}_tier*.json")
    files = sorted(f for f in glob.glob(pattern) if not f.endswith("_normalized.json"))
    if not files:
        sys.exit(f"[ERROR] No shard files matching {pattern}")

    sym = json.loads(symbols_path.read_text(encoding="utf-8"))
    sing_vals = {
        (v if isinstance(v, str) else v.get("name", v.get("class", "")))
        for v in sym.get("singletons", {}).values()
    }
    known_structs = set(sym.get("structs", {}).keys()) | set(sym.get("struct_fields", {}).keys()) | sing_vals

    drop_structs = {s.strip() for s in (args.drop_structs or "").split(",") if s.strip()}
    renames = {}
    for pair in (args.rename_class or []):
        if "=" in pair:
            old_c, new_c = pair.split("=", 1)
            renames[old_c.strip()] = new_c.strip()

    merged_fns: dict[str, str] = {}
    merged_fields: dict[str, dict[str, list[str]]] = {}
    bad_fns = []
    auto_sanitized_idents = []
    overlap_warnings = []

    for fpath in files:
        fname = os.path.basename(fpath)
        data = json.loads(pathlib.Path(fpath).read_text(encoding="utf-8"))
        fns = data.get("functions", {})
        fields = dict(data.get("structs", {}))
        for k, v in data.get("struct_fields", {}).items():
            fields.setdefault(k, {}).update(v)
        print(f"[validate] {fname}: {len(fns)} functions, {len(fields)} structs")

        for addr, name in fns.items():
            norm_addr = addr.lower().strip()
            if norm_addr.startswith(("fun_", "sub_")):
                norm_addr = "0x" + norm_addr[4:]
            elif not norm_addr.startswith("0x") and re.fullmatch(r"[0-9a-f]{6,16}", norm_addr):
                norm_addr = "0x" + norm_addr
            if (
                HEX_SUFFIX_RE.search(name)
                or "FUN_" in name
                or "::Unk" in name
                or "::Sub_" in name
                or "::fn_" in name
                or "::Update_m_" in name
            ):
                bad_fns.append((fname, norm_addr, name))
            if "::" in name:
                cls, meth = name.split("::", 1)
                cls = renames.get(cls, cls)
                name = f"{cls}::{meth}"
            merged_fns[norm_addr] = name

        for sname, sdict in fields.items():
            sname = renames.get(sname, sname)
            if sname in drop_structs:
                continue
            merged_fields.setdefault(sname, {})
            for off, val in sdict.items():
                try:
                    off_int = int(off, 16) if isinstance(off, str) and off.lower().startswith("0x") else int(off)
                except ValueError:
                    continue
                norm_off = f"0x{off_int:X}"
                if not (isinstance(val, list) and len(val) >= 2):
                    continue
                ctype, mname = str(val[0]).strip(), str(val[1]).strip()
                comment = str(val[2]).strip() if len(val) >= 3 else ""

                # Skip auto-generated generic member names
                if mname.startswith(("m_dwField_", "field_", "unk_", "m_unk")):
                    continue

                # Sanitize invalid C++ identifier characters (e.g. m_vLastCamPos.x -> m_vLastCamPos_x)
                if not VALID_C_IDENT_RE.match(mname):
                    clean_mname = re.sub(r"[^A-Za-z0-9_]", "_", mname)
                    if not re.match(r"^[A-Za-z_]", clean_mname):
                        clean_mname = "m_" + clean_mname
                    auto_sanitized_idents.append((sname, norm_off, mname, clean_mname))
                    mname = clean_mname

                merged_fields[sname][norm_off] = [ctype, mname, comment]

    # Check for large array declarations at low offsets that may overlap scalar fields
    for sname, sdict in list(merged_fields.items()):
        offsets_sorted = sorted(int(k, 16) for k in sdict.keys())
        max_off = offsets_sorted[-1] if offsets_sorted else 0
        for off_hex, val in list(sdict.items()):
            off_int = int(off_hex, 16)
            m = ARRAY_LEN_RE.search(val[0])
            if m:
                arr_len = int(m.group(1))
                # Estimate minimum 4-byte stride unless char/byte/uint8
                elem_sz = 1 if any(t in val[0].lower() for t in ("char", "byte", "uint8", "int8")) else 4
                if arr_len > 64 and (off_int + arr_len * elem_sz) > max_off and off_int < max_off:
                    overlap_warnings.append((sname, off_hex, val[0], val[1], f"spans past 0x{max_off:X}"))
                    if args.strip_overlapping_arrays:
                        del sdict[off_hex]

    if bad_fns:
        print(f"[WARN] Generic or hex-suffixed function names ({len(bad_fns)}): {bad_fns[:10]}")
    if auto_sanitized_idents:
        print(f"[INFO] Auto-sanitized C++ field identifiers ({len(auto_sanitized_idents)}): {auto_sanitized_idents}")
    if overlap_warnings:
        action = "STRIPPED" if args.strip_overlapping_arrays else "REVIEW"
        print(f"[WARN:{action}] Large array fields potentially overlapping higher offsets ({len(overlap_warnings)}): {overlap_warnings}")

    classes = sorted({n.split("::")[0] for n in merged_fns.values() if "::" in n})
    new_classes = [c for c in classes if c not in known_structs]
    total_fields = sum(len(v) for v in merged_fields.values())
    print(f"[validate] TOTAL UNIQUE FUNCTIONS : {len(merged_fns)}")
    print(f"[validate] TOTAL MERGED STRUCTS   : {len(merged_fields)} ({total_fields} fields)")
    print(f"[validate] NEW CLASSES ({len(new_classes)})       : {new_classes}")

    out_path = out_dir / f"{args.prefix}_all_normalized.json"
    out_path.write_text(json.dumps({"functions": merged_fns, "struct_fields": merged_fields}, indent=2), encoding="utf-8")
    print(f"[validate] Wrote -> {out_path}")


def main() -> None:
    parser = argparse.ArgumentParser(description="Layer-3 Digest Sharder & Symbol Batch Validator")
    sub = parser.add_subparsers(dest="cmd", required=True)

    p_prep = sub.add_parser("prep", help="Compact Tier-A digest and shard Tier-B/C digests")
    p_prep.add_argument("dump_dir", help="Path to ghidra_dump directory")
    p_prep.add_argument("--subsystems", required=True, help="Comma-separated subsystem names")
    p_prep.add_argument("--out-dir", required=True, help="Scratch directory for compacted/sharded files")
    p_prep.add_argument("--prefix", required=True, help="Move prefix (e.g. move1, move6, move78)")
    p_prep.add_argument("--max-tier-a-lines", type=int, default=48, help="Max code lines per Tier-A fn before middle elision")
    p_prep.add_argument("--max-tier-b", type=int, default=55, help="Max functions per Tier-B Flash shard")
    p_prep.add_argument("--max-tier-c", type=int, default=65, help="Max functions per Tier-C Flash shard")
    p_prep.set_defaults(func=cmd_prep)

    p_val = sub.add_parser("validate", help="Validate, sanitize, and merge shard JSON outputs")
    p_val.add_argument("dump_dir", help="Path to ghidra_dump directory")
    p_val.add_argument("--out-dir", required=True, help="Directory containing <prefix>_tier*.json files")
    p_val.add_argument("--prefix", required=True, help="Move prefix (e.g. move1, move6, move78)")
    p_val.add_argument("--drop-structs", default="", help="Comma-separated struct names to omit from struct_fields")
    p_val.add_argument("--rename-class", action="append", help="Optional OldClass=NewClass mapping (repeatable)")
    p_val.add_argument("--strip-overlapping-arrays", action="store_true", help="Automatically remove >64-elem array fields that overlap higher offsets")
    p_val.set_defaults(func=cmd_validate)

    args = parser.parse_args()
    args.func(args)


if __name__ == "__main__":
    main()
