#!/usr/bin/env python3
"""Relocation-aware aligned assembly differ and asm-differ launcher."""
from __future__ import annotations

import argparse
import difflib
import os
from pathlib import Path
import re
import subprocess
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from common import bootstrap_pydeps, build_pythonpath  # noqa: E402

R_32, R_26, R_HI16, R_LO16, R_GPREL16, R_LITERAL = 2, 4, 5, 6, 7, 8
REL_MASKS = {
    R_26: 0xFC000000,
    R_HI16: 0xFFFF0000,
    R_LO16: 0xFFFF0000,
    R_GPREL16: 0xFFFF0000,
    R_LITERAL: 0xFFFF0000,
}

REG_RE = re.compile(
    r"\$(?:zero|at|v[01]|a[0-3]|t[0-9]|s[0-8]|k[01]|gp|sp|fp|ra|f[0-9]{1,2}|[0-9]{1,2})\b"
)


def parse_symbol_addrs(path: Path) -> dict[str, int]:
    """Parse splat symbol_addrs.txt into {name: vram_addr}."""
    n2a: dict[str, int] = {}
    if not path.is_file():
        return n2a
    pat = re.compile(r"^\s*([A-Za-z_.$][A-Za-z0-9_.$]*)\s*=\s*(0x[0-9A-Fa-f]+|[0-9]+)\s*;")
    for raw in path.read_text(encoding="utf-8", errors="replace").splitlines():
        line = raw.split("//", 1)[0].split("#", 1)[0].strip()
        m = pat.match(line)
        if m:
            n2a[m.group(1)] = int(m.group(2), 0)
    return n2a


def load_retail_text(retail_elf: Path | None, retail_bin: Path | None, base_addr: int | None) -> tuple[int, bytes]:
    from elftools.elf.elffile import ELFFile

    if retail_elf is not None:
        with retail_elf.open("rb") as fh:
            ef = ELFFile(fh)
            sec = ef.get_section_by_name(".text")
            if sec is None:
                raise ValueError(f"No .text section in {retail_elf}")
            return int(sec["sh_addr"]), sec.data()
    if retail_bin is not None:
        if base_addr is None:
            raise ValueError("--base-addr is required with --retail-bin")
        return base_addr, retail_bin.read_bytes()
    raise ValueError("Provide --retail-elf or --retail-bin")


def disassemble_words(words: list[int], start_vram: int, arch: str) -> list[str]:
    try:
        import rabbitizer

        rabbitizer.config.regNames_gprAbiNames = rabbitizer.Abi.NUMERIC
        rabbitizer.config.regNames_fprAbiNames = rabbitizer.Abi.NUMERIC
        cat = rabbitizer.InstrCategory.R5900 if arch == "r5900" else rabbitizer.InstrCategory.CPU
        return [
            rabbitizer.Instruction(w, vram=start_vram + 4 * i, category=cat).disassemble()
            for i, w in enumerate(words)
        ]
    except ImportError:
        return [f".word 0x{w:08X}" for w in words]


def normalize_insn(dis: str) -> tuple[str, str]:
    parts = dis.strip().split(None, 1)
    mnem = parts[0] if parts else ""
    ops = REG_RE.sub("$R", parts[1]) if len(parts) > 1 else ""
    ops = re.sub(r"\s+", " ", ops).strip()
    return mnem, ops


def load_obj_text(obj_path: Path):
    from elftools.elf.elffile import ELFFile
    from elftools.elf.relocation import RelocationSection

    with obj_path.open("rb") as fh:
        ef = ELFFile(fh)
        text_idx = ef.get_section_index(".text")
        if text_idx is None:
            raise ValueError(f"No .text section in {obj_path}")
        text_sec = ef.get_section(text_idx)
        data = text_sec.data()
        mask = [0xFFFFFFFF] * (len(data) // 4)
        for sec in ef.iter_sections():
            if isinstance(sec, RelocationSection) and sec["sh_info"] == text_idx:
                for rel in sec.iter_relocations():
                    wi = rel["r_offset"] // 4
                    if wi < len(mask):
                        mask[wi] &= REL_MASKS.get(rel["r_info_type"], 0)

        symtab = ef.get_section_by_name(".symtab")
        funcs: list[tuple[int, int, str]] = []
        if symtab is not None:
            raw_funcs = sorted(
                (int(s["st_value"]), int(s["st_size"]), s.name)
                for s in symtab.iter_symbols()
                if s["st_info"]["type"] == "STT_FUNC"
                and isinstance(s["st_shndx"], int)
                and s["st_shndx"] == text_idx
            )
            for idx, (off, sz, name) in enumerate(raw_funcs):
                if sz == 0:
                    nxt = raw_funcs[idx + 1][0] if idx + 1 < len(raw_funcs) else len(data)
                    sz = max(0, nxt - off)
                funcs.append((off, sz, name))
    return data, mask, funcs


def cmd_aligned(args: argparse.Namespace) -> int:
    use_color = (sys.stdout.isatty() and not args.no_color) or args.color
    if use_color:
        import colorama

        colorama.init()
        C_RESET = colorama.Style.RESET_ALL
        C_DIM = colorama.Style.DIM
        C_GREEN = colorama.Fore.GREEN
        C_YELLOW = colorama.Fore.YELLOW
        C_RED = colorama.Fore.RED
    else:
        C_RESET = C_DIM = C_GREEN = C_YELLOW = C_RED = ""

    ours_path = Path(args.ours_obj).resolve()
    data, mask, funcs = load_obj_text(ours_path)
    tbase, tdata = load_retail_text(
        Path(args.retail_elf).resolve() if args.retail_elf else None,
        Path(args.retail_bin).resolve() if args.retail_bin else None,
        int(args.base_addr, 0) if args.base_addr else None,
    )
    n2a = parse_symbol_addrs(Path(args.symbols).resolve()) if args.symbols else {}

    target_funcs = [f for f in funcs if not args.func or f[2] in args.func]
    if args.func and not target_funcs:
        print(f"[diff_run] Requested function(s) {args.func} not found in {ours_path}", file=sys.stderr)
        return 2

    bad = 0
    for off, sz, name in target_funcs:
        addr = int(args.addr, 0) if (args.addr and len(target_funcs) == 1) else n2a.get(name)
        if addr is None and re.fullmatch(r"func_[0-9A-F]{8}", name):
            addr = int(name[5:], 16)
        if addr is None:
            print(f"{name}: no retail address (add to symbol_addrs.txt or pass --addr)")
            bad += 1
            continue

        n_ours = sz // 4
        ours_words = [int.from_bytes(data[off + 4 * i : off + 4 * i + 4], "little") for i in range(n_ours)]
        ours_masks = [mask[off // 4 + i] for i in range(n_ours)]
        ours_dis = disassemble_words(ours_words, addr, args.arch)

        ret_off = addr - tbase
        if ret_off < 0 or ret_off >= len(tdata):
            print(f"{name}: retail addr 0x{addr:08X} outside .text (0x{tbase:08X}+0x{len(tdata):X})")
            bad += 1
            continue

        # Estimate retail function length from sorted symbol_addrs or fall back to n_ours
        next_addrs = sorted(a for a in n2a.values() if a > addr)
        max_ret_bytes = min(len(tdata) - ret_off, (next_addrs[0] - addr) if next_addrs else sz)
        # Keep window tight around n_ours unless next_addr is close; trim trailing nops after jr $ra
        n_ret = max(n_ours, min(max_ret_bytes // 4, n_ours + 32))
        if next_addrs and (next_addrs[0] - addr) // 4 <= n_ours + 64:
            n_ret = (next_addrs[0] - addr) // 4
        else:
            n_ret = n_ours

        ret_words = [int.from_bytes(tdata[ret_off + 4 * i : ret_off + 4 * i + 4], "little") for i in range(n_ret)]
        ret_dis = disassemble_words(ret_words, addr, args.arch)

        # Fast exact check when lengths match
        if n_ours == n_ret and all(((ours_words[i] ^ ret_words[i]) & ours_masks[i]) == 0 for i in range(n_ours)):
            print(f"{C_GREEN}{name}: OK ({n_ours} instructions){C_RESET}")
            continue

        bad += 1
        ours_keys = [f"{m} {o}" for m, o in (normalize_insn(d) for d in ours_dis)]
        ret_keys = [f"{m} {o}" for m, o in (normalize_insn(d) for d in ret_dis)]

        sm = difflib.SequenceMatcher(None, ours_keys, ret_keys, autojunk=False)
        opcodes = sm.get_opcodes()

        diff_count = 0
        rows: list[tuple[str, str, str, str]] = []
        for tag, i1, i2, j1, j2 in opcodes:
            if tag == "equal":
                for k in range(i2 - i1):
                    oi, rj = i1 + k, j1 + k
                    exact = ((ours_words[oi] ^ ret_words[rj]) & ours_masks[oi]) == 0
                    if exact:
                        rows.append((" ", C_DIM, f"{addr + 4*oi:08X} {ours_dis[oi]}", f"{addr + 4*rj:08X} {ret_dis[rj]}"))
                    else:
                        diff_count += 1
                        rows.append(("~", C_YELLOW, f"{addr + 4*oi:08X} {ours_dis[oi]}", f"{addr + 4*rj:08X} {ret_dis[rj]}"))
            elif tag == "replace":
                span = max(i2 - i1, j2 - j1)
                for k in range(span):
                    oi = i1 + k if i1 + k < i2 else None
                    rj = j1 + k if j1 + k < j2 else None
                    diff_count += 1
                    lhs = f"{addr + 4*oi:08X} {ours_dis[oi]}" if oi is not None else "---"
                    rhs = f"{addr + 4*rj:08X} {ret_dis[rj]}" if rj is not None else "---"
                    mark = "!" if (oi is not None and rj is not None) else ("+" if rj is None else "-")
                    rows.append((mark, C_RED, lhs, rhs))
            elif tag == "delete":
                for oi in range(i1, i2):
                    diff_count += 1
                    rows.append(("+", C_GREEN, f"{addr + 4*oi:08X} {ours_dis[oi]}", "---"))
            elif tag == "insert":
                for rj in range(j1, j2):
                    diff_count += 1
                    rows.append(("-", C_RED, "---", f"{addr + 4*rj:08X} {ret_dis[rj]}"))

        print(f"{C_YELLOW}{name}: {diff_count} diff slot(s) (ours {n_ours} vs retail {n_ret} insns){C_RESET}")
        print(f"  {'yours':46} retail")
        for mark, col, lhs, rhs in rows:
            print(f"{col}{mark} {lhs:46} {rhs}{C_RESET}")

    return 1 if bad else 0


def cmd_asmdiff(root: Path, rest: list[str]) -> int:
    parser = argparse.ArgumentParser(description="Launch asm-differ with shared pydeps.")
    parser.add_argument("--repo", default=".", help="Project root containing diff_settings.py")
    args, diff_args = parser.parse_known_args(rest)

    repo_root = Path(args.repo).resolve()
    asm_differ_dir = root / "asm-differ"
    env = os.environ.copy()
    env["PYTHONPATH"] = build_pythonpath([asm_differ_dir], root)
    cmd = [sys.executable, str(asm_differ_dir / "diff.py"), *diff_args]
    return subprocess.call(cmd, cwd=repo_root, env=env)


def main() -> int:
    root = bootstrap_pydeps()
    if len(sys.argv) < 2 or sys.argv[1] not in ("aligned", "asmdiff"):
        print("usage: diff_run.py <aligned|asmdiff> ...", file=sys.stderr)
        return 2

    sub = sys.argv[1]
    if sub == "asmdiff":
        return cmd_asmdiff(root, sys.argv[2:])

    p = argparse.ArgumentParser(description="Relocation-aware aligned MIPS/R5900 object differ.")
    p.add_argument("--ours-obj", required=True, help="Compiled .o file")
    p.add_argument("--retail-elf", help="Retail ELF (e.g. SLUS_200.15)")
    p.add_argument("--retail-bin", help="Raw retail .text binary")
    p.add_argument("--base-addr", help="Base VRAM address for --retail-bin")
    p.add_argument("--symbols", help="Path to symbol_addrs.txt")
    p.add_argument("--func", action="append", default=[], help="Function name(s) to diff")
    p.add_argument("--addr", help="Override retail hex address for single function")
    p.add_argument("--arch", default="r5900", choices=["r5900", "mips"], help="Disassembler architecture")
    p.add_argument("--color", action="store_true", help="Force ANSI colors")
    p.add_argument("--no-color", action="store_true", help="Disable ANSI colors")
    return cmd_aligned(p.parse_args(sys.argv[2:]))


if __name__ == "__main__":
    raise SystemExit(main())
