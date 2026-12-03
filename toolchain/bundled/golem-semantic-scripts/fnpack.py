#!/usr/bin/env python3
"""Single-shot compact function context packet (inspired by CoD2-BRO-Decomp fnpack)."""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import subprocess
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from common import find_decomp_tools_root  # noqa: E402
from splat_index import (  # noqa: E402
    RELOC_SYM_RE,
    SplatIndex,
    build_index,
    is_named_data,
    is_named_func,
    resolve_data_note,
)


def collect_packet_data(idx: SplatIndex, fn_name: str) -> dict | None:
    fn = idx.funcs.get(fn_name)
    if fn is None:
        return None

    rel_path = str(fn.path.relative_to(idx.repo_root))
    all_callers = idx.callers.get(fn_name, [])
    named_callers = [c for c in all_callers if is_named_func(c)]
    unnamed_callers = [c for c in all_callers if not is_named_func(c)]

    callee_rows = []
    for c in fn.callees:
        c_addr = idx.n2a.get(c)
        if c_addr is None and c in idx.funcs:
            c_addr = idx.funcs[c].addr
        callee_rows.append({
            "name": c,
            "addr": f"0x{c_addr:08X}" if c_addr is not None else "?",
            "named": is_named_func(c),
        })

    strings_found: list[tuple[str, str]] = []
    floats_found: list[tuple[str, str]] = []
    other_globals: list[tuple[str, str]] = []
    seen_notes: set[str] = set()

    for sym, off in fn.sym_offsets_ref:
        label = sym if off == 0 else f"{sym}{'+' if off > 0 else '-'}0x{abs(off):X}"
        note = resolve_data_note(idx, sym, off)
        if note:
            if note.startswith('"'):
                if label not in seen_notes:
                    seen_notes.add(label)
                    strings_found.append((label, note))
            else:
                if label not in seen_notes:
                    seen_notes.add(label)
                    floats_found.append((label, note))

    for sym in fn.globals_ref:
        if sym in seen_notes:
            continue
        note = resolve_data_note(idx, sym, 0)
        if note:
            if note.startswith('"'):
                strings_found.append((sym, note))
            else:
                floats_found.append((sym, note))
        else:
            g_addr = idx.n2a.get(sym)
            other_globals.append((sym, f"0x{g_addr:08X}" if g_addr is not None else "?"))

    return {
        "name": fn.name,
        "addr": f"0x{fn.addr:08X}" if fn.addr is not None else "?",
        "file": rel_path,
        "num_insns": fn.num_insns,
        "size_bytes": fn.size_bytes,
        "stack_size": fn.stack_size,
        "arg_regs_in": fn.arg_regs_in,
        "ret_hint": fn.ret_hint,
        "traps": fn.traps,
        "named_callers": named_callers,
        "unnamed_callers": unnamed_callers,
        "callees": callee_rows,
        "strings": strings_found,
        "floats": floats_found,
        "globals": other_globals,
        "fn": fn,
    }


def format_packet(
    idx: SplatIndex,
    pkt: dict,
    *,
    max_insns_inline: int = 250,
    full: bool = False,
    m2c_code: str | None = None,
) -> str:
    fn = pkt["fn"]
    lines: list[str] = []
    lines.append(
        f"=== {pkt['name']} @ {pkt['addr']} "
        f"({pkt['num_insns']} insns, {pkt['size_bytes']} B, stack=0x{pkt['stack_size']:X}) ==="
    )
    lines.append(f"Source   : {pkt['file']}")
    args_s = ", ".join(pkt["arg_regs_in"]) if pkt["arg_regs_in"] else "none inferred"
    traps_s = ", ".join(pkt["traps"]) if pkt["traps"] else "none"
    lines.append(f"Sig Hint : args=[{args_s}] | ret={pkt['ret_hint']} | traps=[{traps_s}]")

    nc = pkt["named_callers"]
    uc = pkt["unnamed_callers"]
    caller_parts = nc + uc[:10]
    extra_uc = len(uc) - 10
    if extra_uc > 0:
        caller_parts.append(f"... (+{extra_uc} unnamed)")
    lines.append(f"Callers  : {len(nc) + len(uc)} total ({len(nc)} named): {', '.join(caller_parts) if caller_parts else 'none'}")

    callees_s = ", ".join(
        f"{c['name']}@{c['addr']}{'' if c['named'] else '?'}" for c in pkt["callees"]
    )
    lines.append(f"Callees  : {len(pkt['callees'])}: {callees_s if callees_s else 'none'}")

    if pkt["strings"]:
        lines.append("Strings  :")
        for sym, val in pkt["strings"]:
            lines.append(f"  - {sym}: {val}")
    if pkt["floats"]:
        fl_s = ", ".join(f"{sym}={val}" for sym, val in pkt["floats"])
        lines.append(f"Floats   : {fl_s}")
    if pkt["globals"]:
        gl_s = ", ".join(
            f"{sym}({addr}){'*' if is_named_data(sym) else ''}" for sym, addr in pkt["globals"][:20]
        )
        if len(pkt["globals"]) > 20:
            gl_s += f" ... (+{len(pkt['globals']) - 20} more)"
        lines.append(f"Globals  : {gl_s}")

    lines.append("--- Disassembly ---")
    insns = fn.insns if (full or len(fn.insns) <= max_insns_inline) else fn.insns[:max_insns_inline]
    for insn in insns:
        notes: list[str] = []
        for rm in RELOC_SYM_RE.finditer(insn.operands):
            sym = rm.group(1)
            sign = rm.group(2)
            off_s = rm.group(3)
            off = int(off_s, 0) * (-1 if sign == "-" else 1) if off_s else 0
            note = resolve_data_note(idx, sym, off)
            if note and note not in notes:
                notes.append(note)
        suffix = f"  ; {' | '.join(notes)}" if notes else ""
        addr_col = insn.addr or "????????"
        lines.append(f"  {addr_col}: {insn.raw_asm}{suffix}")

    if not full and len(fn.insns) > max_insns_inline:
        lines.append(f"  ... ({len(fn.insns) - max_insns_inline} more instructions; pass --full to show all)")

    if m2c_code is not None:
        lines.append("--- m2c draft ---")
        lines.append(m2c_code.rstrip())

    return "\n".join(lines) + "\n"


def run_m2c_for_func(repo_root: Path, func_name: str, context: str | None, target: str) -> str:
    tools_root = find_decomp_tools_root()
    cmd = [
        sys.executable,
        str(tools_root / "scripts" / "m2c_run.py"),
        "--repo",
        str(repo_root),
        "--func",
        func_name,
        "-t",
        target,
    ]
    if context:
        cmd.extend(["--context", context])
    proc = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if proc.returncode == 0:
        return proc.stdout
    return f"/* m2c returned exit {proc.returncode}:\n{proc.stderr.strip()}\n*/\n{proc.stdout}"


def main() -> int:
    parser = argparse.ArgumentParser(description="Generate compact function context packets from splat ASM.")
    parser.add_argument("funcs_pos", nargs="*", help="Function name(s)")
    parser.add_argument("--repo", default=".", help="Project root containing asm/")
    parser.add_argument("-f", "--func", dest="funcs_opt", action="append", default=[], help="Function name(s)")
    parser.add_argument("--with-m2c", action="store_true", help="Include m2c C draft in packet")
    parser.add_argument("--context", help="Preprocessed C context for --with-m2c")
    parser.add_argument("-t", "--target", default="mipsee-gcc-c", help="m2c target triple")
    parser.add_argument("--max-insns-inline", type=int, default=250)
    parser.add_argument("--full", action="store_true", help="Do not truncate long disassemblies")
    parser.add_argument("--json", action="store_true", help="Output JSON instead of formatted text")
    parser.add_argument("-o", "--out", help="Write output to file")

    args = parser.parse_args()
    funcs = list(dict.fromkeys(args.funcs_opt + args.funcs_pos))
    if not funcs:
        parser.error("Provide at least one function name")

    repo_root = Path(args.repo).resolve()
    idx = build_index(repo_root)

    json_rows = []
    text_blocks = []
    missing = 0
    for fn_name in funcs:
        pkt = collect_packet_data(idx, fn_name)
        if pkt is None:
            print(f"[fnpack] Function '{fn_name}' not found under {repo_root / 'asm'}", file=sys.stderr)
            missing += 1
            continue
        m2c_out = run_m2c_for_func(repo_root, fn_name, args.context, args.target) if args.with_m2c else None
        if args.json:
            row = {k: v for k, v in pkt.items() if k != "fn"}
            row["disasm"] = [{"addr": i.addr, "asm": i.raw_asm} for i in pkt["fn"].insns]
            if m2c_out is not None:
                row["m2c"] = m2c_out
            json_rows.append(row)
        else:
            text_blocks.append(
                format_packet(
                    idx,
                    pkt,
                    max_insns_inline=args.max_insns_inline,
                    full=args.full,
                    m2c_code=m2c_out,
                )
            )

    out_text = json.dumps(json_rows, indent=2) + "\n" if args.json else "\n".join(text_blocks)
    if args.out:
        out_path = Path(args.out)
        if not out_path.is_absolute():
            out_path = repo_root / out_path
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(out_text, encoding="utf-8")
    else:
        sys.stdout.write(out_text)

    return 1 if missing and not (json_rows or text_blocks) else (2 if missing else 0)


if __name__ == "__main__":
    raise SystemExit(main())
