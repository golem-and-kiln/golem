#!/usr/bin/env python3
"""Evidence-ranked naming queue (`rank`) and cross-function struct offset analyzer (`fields`)."""
from __future__ import annotations

import argparse
from collections import defaultdict
import json
from pathlib import Path
import re
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from fnpack import collect_packet_data, format_packet  # noqa: E402
from splat_index import (  # noqa: E402
    SplatIndex,
    build_index,
    is_named_data,
    is_named_func,
    resolve_data_note,
)

ABI_TO_NUM = {
    "$zero": "$0", "$at": "$1", "$v0": "$2", "$v1": "$3",
    "$a0": "$4", "$a1": "$5", "$a2": "$6", "$a3": "$7",
    "$t0": "$8", "$t1": "$9", "$t2": "$10", "$t3": "$11",
    "$t4": "$12", "$t5": "$13", "$t6": "$14", "$t7": "$15",
    "$s0": "$16", "$s1": "$17", "$s2": "$18", "$s3": "$19",
    "$s4": "$20", "$s5": "$21", "$s6": "$22", "$s7": "$23",
    "$t8": "$24", "$t9": "$25", "$k0": "$26", "$k1": "$27",
    "$gp": "$28", "$sp": "$29", "$fp": "$30", "$s8": "$30", "$ra": "$31",
}
VOLATILE_REGS = {f"${i}" for i in range(1, 16)} | {"$24", "$25"}

MEM_OP_INFO: dict[str, tuple[str, str]] = {
    "lb": ("s8", "R"), "lbu": ("u8", "R"), "sb": ("u8", "W"),
    "lh": ("s16", "R"), "lhu": ("u16", "R"), "sh": ("u16", "W"),
    "lw": ("u32", "R"), "lwu": ("u32", "R"), "lwl": ("u32", "R"), "lwr": ("u32", "R"),
    "sw": ("u32", "W"), "swl": ("u32", "W"), "swr": ("u32", "W"),
    "ld": ("u64", "R"), "ldl": ("u64", "R"), "ldr": ("u64", "R"),
    "sd": ("u64", "W"), "sdl": ("u64", "W"), "sdr": ("u64", "W"),
    "lwc1": ("f32", "R"), "swc1": ("f32", "W"),
    "ldc1": ("f64", "R"), "sdc1": ("f64", "W"),
    "lq": ("u128", "R"), "sq": ("u128", "W"),
    "lqc2": ("u128", "R"), "sqc2": ("u128", "W"),
}

LUI_HI_RE = re.compile(r"^lui\s+(\$[A-Za-z0-9]+),\s*%hi\(\s*([A-Za-z_.$][A-Za-z0-9_.$]*)(?:\s*([+-])\s*(0x[0-9A-Fa-f]+|[0-9]+))?\s*\)$")
ADDIU_LO_RE = re.compile(r"^addiu\s+(\$[A-Za-z0-9]+),\s*(\$[A-Za-z0-9]+),\s*%lo\(\s*([A-Za-z_.$][A-Za-z0-9_.$]*)(?:\s*([+-])\s*(0x[0-9A-Fa-f]+|[0-9]+))?\s*\)$")
ADDIU_IMM_RE = re.compile(r"^addiu\s+(\$[A-Za-z0-9]+),\s*(\$[A-Za-z0-9]+),\s*(-?(?:0x[0-9A-Fa-f]+|[0-9]+))$")
MOV_ZERO_RE = re.compile(r"^(?:addu|daddu|or)\s+(\$[A-Za-z0-9]+),\s*(\$[A-Za-z0-9]+),\s*\$(?:0|zero)$")
MOVE_PSEUDO_RE = re.compile(r"^move\s+(\$[A-Za-z0-9]+),\s*(\$[A-Za-z0-9]+)$")
MEM_LO_RE = re.compile(r"^([a-z0-9]+)\s+(\$[A-Za-z0-9]+),\s*%lo\(\s*([A-Za-z_.$][A-Za-z0-9_.$]*)(?:\s*([+-])\s*(0x[0-9A-Fa-f]+|[0-9]+))?\s*\)\((\$[A-Za-z0-9]+)\)$")
MEM_IMM_RE = re.compile(r"^([a-z0-9]+)\s+(\$[A-Za-z0-9]+),\s*(-?(?:0x[0-9A-Fa-f]+|[0-9]+))\((\$[A-Za-z0-9]+)\)$")
DEST_REG_RE = re.compile(r"^\s*(\$[A-Za-z0-9]+)\s*,")


def norm_reg(r: str) -> str:
    return ABI_TO_NUM.get(r, r)


def parse_addend(sign: str | None, val: str | None) -> int:
    if not val:
        return 0
    num = int(val, 0)
    return -num if sign == "-" else num


def cmd_rank(idx: SplatIndex, args: argparse.Namespace) -> int:
    ranked: list[dict] = []
    callee_filter = args.filter_callee.lower() if args.filter_callee else None
    caller_filter = args.filter_caller.lower() if args.filter_caller else None

    for fn in idx.funcs.values():
        if is_named_func(fn.name):
            continue
        if fn.num_insns < args.min_insns or fn.num_insns > args.max_insns:
            continue

        all_callers = idx.callers.get(fn.name, [])
        if callee_filter and not any(callee_filter in c.lower() for c in fn.callees):
            continue
        if caller_filter and not any(caller_filter in c.lower() for c in all_callers):
            continue

        named_callers = [c for c in all_callers if is_named_func(c)]
        named_callees = [c for c in fn.callees if is_named_func(c)]
        named_globals = [g for g in fn.globals_ref if is_named_data(g)]

        strings: list[str] = []
        seen_s: set[str] = set()
        for sym, off in fn.sym_offsets_ref:
            note = resolve_data_note(idx, sym, off)
            if note and note.startswith('"') and note not in seen_s:
                seen_s.add(note)
                strings.append(note)

        if args.require_string and not strings:
            continue

        score = (
            min(len(strings), 4) * 30
            + min(len(named_callers), 6) * 15
            + min(len(named_callees), 8) * 12
            + min(len(named_globals), 5) * 6
        )
        if 8 <= fn.num_insns <= 80:
            score += 8
        elif fn.num_insns > 250 or fn.num_insns <= 3:
            score -= 10

        if score <= 0 and not (callee_filter or caller_filter):
            continue

        preview_parts: list[str] = []
        if strings:
            preview_parts.append("str:" + strings[0][:36])
        if named_callees:
            preview_parts.append("calls:" + ",".join(named_callees[:2]))
        if named_callers:
            preview_parts.append("by:" + ",".join(named_callers[:2]))

        ranked.append({
            "name": fn.name,
            "addr": f"0x{fn.addr:08X}" if fn.addr is not None else "?",
            "score": score,
            "insns": fn.num_insns,
            "strings": len(strings),
            "named_callers": len(named_callers),
            "named_callees": len(named_callees),
            "named_globals": len(named_globals),
            "preview": " | ".join(preview_parts),
        })

    ranked.sort(key=lambda r: (-r["score"], r["insns"], r["name"]))
    top_rows = ranked[: args.top]

    if args.json:
        print(json.dumps(top_rows, indent=2))
        return 0

    print(f"Unnamed candidates matching filters: {len(ranked)} (showing top {len(top_rows)})")
    print(f"{'Rank':>4}  {'Score':>5}  {'Function':<16}  {'Insns':>5}  {'Str':>3}  {'NCall':>5}  {'NClle':>5}  Evidence")
    print("-" * 100)
    for i, r in enumerate(top_rows, 1):
        print(
            f"{i:>4}  {r['score']:>5}  {r['name']:<16}  {r['insns']:>5}  "
            f"{r['strings']:>3}  {r['named_callers']:>5}  {r['named_callees']:>5}  {r['preview']}"
        )

    if args.pack_top > 0 and top_rows:
        print("\n=== Top Function Context Packets ===")
        for r in top_rows[: args.pack_top]:
            pkt = collect_packet_data(idx, r["name"])
            if pkt:
                print(format_packet(idx, pkt))
    return 0


def analyze_struct_fields(idx: SplatIndex) -> dict[str, dict[int, dict]]:
    """Scan all asm functions and aggregate (sym -> offset -> stats)."""
    # sym -> offset -> {types: set, rw: set, count: int, funcs: set}
    fields: dict[str, dict[int, dict]] = defaultdict(
        lambda: defaultdict(lambda: {"types": set(), "rw": set(), "count": 0, "funcs": set()})
    )

    for fn in idx.funcs.values():
        hi_reg: dict[str, tuple[str, int]] = {}
        base_reg: dict[str, tuple[str, int]] = {}

        for insn in fn.insns:
            raw = insn.raw_asm
            mnem = insn.mnemonic

            m_lui = LUI_HI_RE.match(raw)
            if m_lui:
                rd = norm_reg(m_lui.group(1))
                sym = m_lui.group(2)
                off = parse_addend(m_lui.group(3), m_lui.group(4))
                hi_reg[rd] = (sym, off)
                base_reg.pop(rd, None)
                continue

            m_lo = ADDIU_LO_RE.match(raw)
            if m_lo:
                rd = norm_reg(m_lo.group(1))
                sym = m_lo.group(3)
                off = parse_addend(m_lo.group(4), m_lo.group(5))
                hi_reg.pop(rd, None)
                base_reg[rd] = (sym, off)
                continue

            m_ai = ADDIU_IMM_RE.match(raw)
            if m_ai:
                rd = norm_reg(m_ai.group(1))
                rs = norm_reg(m_ai.group(2))
                imm = int(m_ai.group(3), 0)
                hi_reg.pop(rd, None)
                if rs in base_reg and rs not in ("$29", "$0"):
                    sym, delta = base_reg[rs]
                    base_reg[rd] = (sym, delta + imm)
                else:
                    base_reg.pop(rd, None)
                continue

            m_mv = MOV_ZERO_RE.match(raw) or MOVE_PSEUDO_RE.match(raw)
            if m_mv:
                rd = norm_reg(m_mv.group(1))
                rs = norm_reg(m_mv.group(2))
                if rs in hi_reg:
                    hi_reg[rd] = hi_reg[rs]
                else:
                    hi_reg.pop(rd, None)
                if rs in base_reg:
                    base_reg[rd] = base_reg[rs]
                else:
                    base_reg.pop(rd, None)
                continue

            if mnem in MEM_OP_INFO:
                ftype, rw = MEM_OP_INFO[mnem]
                m_mlo = MEM_LO_RE.match(raw)
                if m_mlo:
                    rt = norm_reg(m_mlo.group(2))
                    sym = m_mlo.group(3)
                    off = parse_addend(m_mlo.group(4), m_mlo.group(5))
                    rec = fields[sym][off]
                    rec["types"].add(ftype)
                    rec["rw"].add(rw)
                    rec["count"] += 1
                    rec["funcs"].add(fn.name)
                    if rw == "R":
                        hi_reg.pop(rt, None)
                        base_reg.pop(rt, None)
                    continue

                m_mimm = MEM_IMM_RE.match(raw)
                if m_mimm:
                    rt = norm_reg(m_mimm.group(2))
                    imm = int(m_mimm.group(3), 0)
                    rb = norm_reg(m_mimm.group(4))
                    if rb in base_reg:
                        sym, delta = base_reg[rb]
                        rec = fields[sym][delta + imm]
                        rec["types"].add(ftype)
                        rec["rw"].add(rw)
                        rec["count"] += 1
                        rec["funcs"].add(fn.name)
                    if rw == "R":
                        hi_reg.pop(rt, None)
                        base_reg.pop(rt, None)
                    continue

            if mnem in ("jal", "jalr"):
                for vr in VOLATILE_REGS:
                    hi_reg.pop(vr, None)
                    base_reg.pop(vr, None)
                continue

            # Invalidate destination register for other instructions
            if mnem not in ("sw", "sh", "sb", "sd", "sq", "swc1", "sdc1", "sqc2", "nop", "jr", "j", "b") and not mnem.startswith("b"):
                md = DEST_REG_RE.match(insn.operands)
                if md:
                    rd = norm_reg(md.group(1))
                    hi_reg.pop(rd, None)
                    base_reg.pop(rd, None)

    return fields


def cmd_fields(idx: SplatIndex, args: argparse.Namespace) -> int:
    fields = analyze_struct_fields(idx)

    if args.all_globals or not args.symbol:
        summaries = []
        for sym, off_map in fields.items():
            if len(off_map) < args.min_offsets:
                continue
            all_funcs = sorted({f for rec in off_map.values() for f in rec["funcs"]})
            if len(all_funcs) < args.min_funcs:
                continue
            total_acc = sum(rec["count"] for rec in off_map.values())
            sample = ", ".join(f"+0x{o:X}" for o in sorted(off_map.keys())[:6])
            summaries.append({
                "symbol": sym,
                "addr": f"0x{idx.n2a[sym]:08X}" if sym in idx.n2a else "?",
                "distinct_offsets": len(off_map),
                "total_accesses": total_acc,
                "num_funcs": len(all_funcs),
                "sample_offsets": sample,
            })
        summaries.sort(key=lambda r: (-r["distinct_offsets"], -r["total_accesses"], r["symbol"]))
        top_rows = summaries[: args.top]
        if args.json:
            print(json.dumps(top_rows, indent=2))
            return 0
        print(f"Multi-field global structs: {len(summaries)} (showing top {len(top_rows)})")
        print(f"{'Symbol':<24}  {'Offsets':>7}  {'Accesses':>8}  {'Funcs':>5}  Sample Offsets")
        print("-" * 92)
        for r in top_rows:
            print(f"{r['symbol']:<24}  {r['distinct_offsets']:>7}  {r['total_accesses']:>8}  {r['num_funcs']:>5}  {r['sample_offsets']}")
        return 0

    sym = args.symbol
    if sym not in fields:
        print(f"[namepack fields] No struct offset accesses recorded for '{sym}'", file=sys.stderr)
        return 1

    off_map = fields[sym]
    rows = []
    for off in sorted(off_map.keys()):
        rec = off_map[off]
        funcs_sorted = sorted(rec["funcs"])
        rows.append({
            "offset": off,
            "offset_hex": f"+0x{off:04X}" if off >= 0 else f"-0x{-off:04X}",
            "types": sorted(rec["types"]),
            "rw": "".join(sorted(rec["rw"])),
            "count": rec["count"],
            "funcs": funcs_sorted,
        })

    if args.json:
        print(json.dumps({"symbol": sym, "fields": rows}, indent=2))
        return 0

    sym_addr = f" @ 0x{idx.n2a[sym]:08X}" if sym in idx.n2a else ""
    print(f"=== Fields accessed on {sym}{sym_addr} ({len(rows)} offsets) ===")
    print(f"{'Offset':<9}  {'Type':<10}  {'RW':<3}  {'Hits':>4}  Functions")
    print("-" * 92)
    for r in rows:
        t_str = ",".join(r["types"])
        f_preview = ", ".join(r["funcs"][:6])
        if len(r["funcs"]) > 6:
            f_preview += f" (+{len(r['funcs']) - 6})"
        print(f"{r['offset_hex']:<9}  {t_str:<10}  {r['rw']:<3}  {r['count']:>4}  {f_preview}")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="Evidence-ranked naming queue and struct field offset analyzer.")
    sub = parser.add_subparsers(dest="subcmd", required=True)

    sp_rank = sub.add_parser("rank", help="Rank unnamed functions by naming evidence")
    sp_rank.add_argument("--repo", default=".")
    sp_rank.add_argument("--top", type=int, default=25)
    sp_rank.add_argument("--min-insns", type=int, default=4)
    sp_rank.add_argument("--max-insns", type=int, default=400)
    sp_rank.add_argument("--filter-callee")
    sp_rank.add_argument("--filter-caller")
    sp_rank.add_argument("--require-string", action="store_true")
    sp_rank.add_argument("--pack-top", type=int, default=0, help="Also print full fnpack packets for top K")
    sp_rank.add_argument("--json", action="store_true")

    sp_fields = sub.add_parser("fields", help="Show accessed struct offsets for a global symbol or top globals")
    sp_fields.add_argument("symbol", nargs="?", help="Global symbol name (e.g. D_001FF890)")
    sp_fields.add_argument("--repo", default=".")
    sp_fields.add_argument("--all-globals", action="store_true")
    sp_fields.add_argument("--top", type=int, default=20)
    sp_fields.add_argument("--min-offsets", type=int, default=2)
    sp_fields.add_argument("--min-funcs", type=int, default=1)
    sp_fields.add_argument("--json", action="store_true")

    args = parser.parse_args()
    idx = build_index(Path(args.repo).resolve())
    if args.subcmd == "rank":
        return cmd_rank(idx, args)
    return cmd_fields(idx, args)


if __name__ == "__main__":
    raise SystemExit(main())
