#!/usr/bin/env python3
"""Fast, stdlib-only splat assembly & symbol indexer shared across fnpack and namepack."""
from __future__ import annotations

from dataclasses import dataclass, field
from pathlib import Path
import re
import struct

SYM_ADDR_RE = re.compile(r"^\s*([A-Za-z_.$][A-Za-z0-9_.$]*)\s*=\s*(0x[0-9A-Fa-f]+|[0-9]+)\s*;")
INSN_COMMENT_RE = re.compile(r"^\s*/\*\s*[0-9A-Fa-f]+\s+([0-9A-Fa-f]{8})\s+[0-9A-Fa-f]+\s*\*/\s*(.*)$")
DATA_COMMENT_RE = re.compile(r"^\s*/\*\s*[0-9A-Fa-f]+\s+([0-9A-Fa-f]{8})(?:\s+[0-9A-Fa-f]+)?\s*\*/\s*(.*)$")
RELOC_SYM_RE = re.compile(r"%(?:hi|lo|gp_rel)\(\s*([A-Za-z_.$][A-Za-z0-9_.$]*)(?:\s*([+-])\s*(0x[0-9A-Fa-f]+|[0-9]+))?\s*\)")
MEM_SYM_RE = re.compile(r"^(?:lw|sw|lh|sh|lhu|lb|lbu|sb|ld|sd|lwu|lwc1|swc1|ldc1|sdc1|lq|sq|lqc2|sqc2)\s+\$[^,]+,\s*([A-Za-z_.$][A-Za-z0-9_.$]*)(?:\s*([+-])\s*(0x[0-9A-Fa-f]+|[0-9]+))?$")
ASCIZ_RE = re.compile(r'\.(?:asciz|ascii)\s+"((?:[^"\\]|\\.)*)"')
WORD_HEX_RE = re.compile(r"\.word\s+(0x[0-9A-Fa-f]+)")
FLOAT_LIT_RE = re.compile(r"\.float\s+([^\s,]+)")
STACK_ALLOC_RE = re.compile(r"^addiu\s+\$(?:29|sp),\s*\$(?:29|sp),\s*-(0x[0-9A-Fa-f]+|[0-9]+)$")
C_FUNC_DEF_RE = re.compile(r"^[A-Za-z_][A-Za-z0-9_*\s]*\b([A-Za-z_][A-Za-z0-9_]*)\s*\([^;{}]*\)\s*\{", re.MULTILINE)
C_CALL_RE = re.compile(r"\b([A-Za-z_][A-Za-z0-9_]*)\s*\(")

UNNAMED_FUNC_RE = re.compile(r"^func_[0-9A-Fa-f]{8}$")
UNNAMED_DATA_RE = re.compile(r"^(?:D|jtbl|RODATA|LIT4|DATA|BSS)_[0-9A-Fa-f]{6,8}$")

FPU_INSNS = {
    "lwc1", "swc1", "ldc1", "sdc1", "mtc1", "mfc1", "ctc1", "cfc1",
    "bc1t", "bc1f", "bc1tl", "bc1fl",
}
MMI_PREFIXES = ("padd", "psub", "pmul", "pmad", "pdiv", "pcpy", "pext", "pin", "pmax", "pmin", "pcgt", "pceq", "pand", "por", "pxor", "pnor", "pabsw", "pabsh", "pexch", "pexcw")
MMI_EXACT = {"lq", "sq", "prot3w", "mtsab", "mtsah", "qfsrv", "mfhi1", "mflo1", "mthi1", "mtlo1", "mult1", "multu1", "div1", "divu1", "madd1", "maddu1"}
VU0_EXACT = {"qmfc2", "qmtc2", "lqc2", "sqc2", "cfc2", "ctc2", "vcallms", "vcallmsr", "bc2t", "bc2f", "bc2tl", "bc2fl"}

ARG_REG_ALIASES = {
    "$4": "$a0", "$a0": "$a0",
    "$5": "$a1", "$a1": "$a1",
    "$6": "$a2", "$a2": "$a2",
    "$7": "$a3", "$a3": "$a3",
    "$f12": "$f12", "$f13": "$f13", "$f14": "$f14", "$f15": "$f15",
}
REG_NUM_RE = re.compile(r"\$(?:zero|at|v[01]|a[0-3]|t[0-9]|s[0-8]|k[01]|gp|sp|fp|ra|f[0-9]{1,2}|[0-9]{1,2})\b")
RET_INT_REGS = {"$2", "$v0"}
RET_FLOAT_REGS = {"$f0"}

# Instruction -> dest reg index or special handling for arg/ret inference
STORE_OPS = {"sb", "sh", "sw", "swl", "swr", "sd", "sdl", "sdr", "sq", "swc1", "sdc1", "sqc2"}
BRANCH_OPS = {"beq", "bne", "beql", "bnel", "bgez", "bgtz", "blez", "bltz", "bgezl", "bgtzl", "blezl", "bltzl", "b", "beqz", "bnez", "bc1t", "bc1f", "bc1tl", "bc1fl", "bc2t", "bc2f"}


@dataclass
class InsnLine:
    addr: str
    mnemonic: str
    operands: str
    raw_asm: str


@dataclass
class FuncInfo:
    name: str
    path: Path
    addr: int | None
    insns: list[InsnLine] = field(default_factory=list)
    callees: list[str] = field(default_factory=list)
    globals_ref: list[str] = field(default_factory=list)
    sym_offsets_ref: list[tuple[str, int]] = field(default_factory=list)
    stack_size: int = 0
    arg_regs_in: list[str] = field(default_factory=list)
    ret_hint: str = "void/unknown"
    traps: list[str] = field(default_factory=list)

    @property
    def num_insns(self) -> int:
        return len(self.insns)

    @property
    def size_bytes(self) -> int:
        return len(self.insns) * 4


@dataclass
class SplatIndex:
    repo_root: Path
    n2a: dict[str, int]
    a2n: dict[int, str]
    strings_by_sym: dict[str, str]
    strings_by_addr: dict[int, str]
    floats_by_sym: dict[str, str]
    floats_by_addr: dict[int, str]
    funcs: dict[str, FuncInfo]
    callers: dict[str, list[str]]
    c_funcs: set[str]


def is_named_func(name: str) -> bool:
    return not UNNAMED_FUNC_RE.match(name)


def is_named_data(name: str) -> bool:
    return not UNNAMED_DATA_RE.match(name)


def parse_symbol_files(repo_root: Path) -> tuple[dict[str, int], dict[int, str]]:
    n2a: dict[str, int] = {}
    a2n: dict[int, str] = {}
    for rel in ("config/symbol_addrs.txt", "build/symbol_addrs.carve.txt"):
        p = repo_root / rel
        if not p.is_file():
            continue
        for raw in p.read_text(encoding="utf-8", errors="replace").splitlines():
            line = raw.split("//", 1)[0].split("#", 1)[0].strip()
            m = SYM_ADDR_RE.match(line)
            if m:
                name = m.group(1)
                addr = int(m.group(2), 0)
                n2a[name] = addr
                a2n.setdefault(addr, name)
    return n2a, a2n


def _decode_c_escapes(raw: str) -> str:
    if len(raw) > 96:
        raw = raw[:93] + "..."
    return raw


def index_data_sections(repo_root: Path) -> tuple[dict[str, str], dict[int, str], dict[str, str], dict[int, str]]:
    strings_by_sym: dict[str, str] = {}
    strings_by_addr: dict[int, str] = {}
    floats_by_sym: dict[str, str] = {}
    floats_by_addr: dict[int, str] = {}

    asm_dir = repo_root / "asm"
    if not asm_dir.is_dir():
        return strings_by_sym, strings_by_addr, floats_by_sym, floats_by_addr

    data_files: list[Path] = []
    if (asm_dir / "data").is_dir():
        data_files.extend(sorted((asm_dir / "data").rglob("*.s")))
    for pat in ("*rodata*.s", "*lit4*.s", "*sdata*.s", "*data*.s"):
        for p in sorted(asm_dir.glob(pat)):
            if p not in data_files:
                data_files.append(p)

    for path in data_files:
        cur_sym: str | None = None
        is_lit4 = "lit4" in path.name
        try:
            text = path.read_text(encoding="utf-8", errors="replace")
        except OSError:
            continue
        for raw in text.splitlines():
            s = raw.strip()
            if s.startswith("dlabel "):
                cur_sym = s.split()[1]
                continue
            if s.startswith("enddlabel "):
                cur_sym = None
                continue
            if ".section .lit4" in s:
                is_lit4 = True
                continue
            if ".section " in s and ".lit4" not in s:
                is_lit4 = False
                continue

            m_data = DATA_COMMENT_RE.match(raw)
            vram: int | None = int(m_data.group(1), 16) if m_data else None
            body = m_data.group(2).strip() if m_data else s

            m_str = ASCIZ_RE.search(body)
            if m_str:
                val = _decode_c_escapes(m_str.group(1))
                if cur_sym and cur_sym not in strings_by_sym:
                    strings_by_sym[cur_sym] = val
                if vram is not None and vram not in strings_by_addr:
                    strings_by_addr[vram] = val
                continue

            if is_lit4:
                m_w = WORD_HEX_RE.search(body)
                if m_w:
                    uval = int(m_w.group(1), 16)
                    fval = struct.unpack("<f", struct.pack("<I", uval))[0]
                    fstr = f"{fval:g}f"
                    if cur_sym and cur_sym not in floats_by_sym:
                        floats_by_sym[cur_sym] = fstr
                    if vram is not None and vram not in floats_by_addr:
                        floats_by_addr[vram] = fstr
                else:
                    m_fl = FLOAT_LIT_RE.search(body)
                    if m_fl:
                        fstr = m_fl.group(1) + "f"
                        if cur_sym and cur_sym not in floats_by_sym:
                            floats_by_sym[cur_sym] = fstr
                        if vram is not None and vram not in floats_by_addr:
                            floats_by_addr[vram] = fstr

    return strings_by_sym, strings_by_addr, floats_by_sym, floats_by_addr


def _parse_insn_line(raw: str) -> InsnLine | None:
    m = INSN_COMMENT_RE.match(raw)
    if m:
        addr = m.group(1)
        body = m.group(2).strip()
    else:
        addr = ""
        body = raw.strip()
    if not body or body.startswith(".") or body.startswith("/*") or body.endswith(":"):
        return None
    if body.startswith(("glabel ", "endlabel ", "alabel ", "jlabel ", "ehlabel ", "dlabel ", "enddlabel ", "nonmatching ")):
        return None
    parts = body.split(None, 1)
    mnem = parts[0]
    ops = parts[1].strip() if len(parts) > 1 else ""
    return InsnLine(addr=addr, mnemonic=mnem, operands=ops, raw_asm=body)


def _finalize_func(fn: FuncInfo) -> None:
    written: set[str] = set()
    arg_seen: list[str] = []
    traps: set[str] = set()
    callees_seen: set[str] = set()
    globals_seen: set[str] = set()
    sym_off_seen: set[tuple[str, int]] = set()
    ret_int = False
    ret_float = False
    first_block = True

    for insn in fn.insns:
        mnem = insn.mnemonic
        ops = insn.operands
        raw = insn.raw_asm

        if mnem == "addiu":
            ms = STACK_ALLOC_RE.match(raw)
            if ms and fn.stack_size == 0:
                fn.stack_size = int(ms.group(1), 0)

        # Trap classification
        if mnem.endswith(".s") or mnem in FPU_INSNS:
            traps.add("FLOAT")
        if mnem in MMI_EXACT or mnem.startswith(MMI_PREFIXES):
            traps.add("EE_MMI")
        if mnem in VU0_EXACT or mnem.startswith("v"):
            if mnem not in {"vor"}:
                traps.add("VU0_COP2")
        if mnem == "jr" and ops not in ("$31", "$ra"):
            traps.add("SWITCH_JTABLE")

        # Callees
        if mnem in ("jal", "jalr"):
            if mnem == "jal" and ops and not ops.startswith("."):
                tgt = ops.split(",")[0].strip()
                if tgt not in callees_seen:
                    callees_seen.add(tgt)
                    fn.callees.append(tgt)
        elif mnem == "j" and ops and not ops.startswith("."):
            tgt = ops.split(",")[0].strip()
            traps.add("TAIL_CALL")
            if tgt not in callees_seen:
                callees_seen.add(tgt)
                fn.callees.append(tgt)

        # Globals via %hi/%lo/%gp_rel or direct mem ops
        for rm in RELOC_SYM_RE.finditer(ops):
            sym = rm.group(1)
            sign = rm.group(2)
            off_s = rm.group(3)
            off = int(off_s, 0) * (-1 if sign == "-" else 1) if off_s else 0
            if not sym.startswith("."):
                if sym not in globals_seen:
                    globals_seen.add(sym)
                    fn.globals_ref.append(sym)
                if (sym, off) not in sym_off_seen:
                    sym_off_seen.add((sym, off))
                    fn.sym_offsets_ref.append((sym, off))

        mm = MEM_SYM_RE.match(raw)
        if mm:
            sym = mm.group(1)
            sign = mm.group(2)
            off_s = mm.group(3)
            off = int(off_s, 0) * (-1 if sign == "-" else 1) if off_s else 0
            if not sym.startswith(".") and sym not in globals_seen:
                globals_seen.add(sym)
                fn.globals_ref.append(sym)
                if (sym, off) not in sym_off_seen:
                    sym_off_seen.add((sym, off))
                    fn.sym_offsets_ref.append((sym, off))

        # Heuristic arg/ret register scan
        regs = REG_NUM_RE.findall(ops)
        if first_block and regs:
            if mnem in STORE_OPS or mnem in BRANCH_OPS:
                read_regs = regs
                dest_reg = None
            else:
                dest_reg = regs[0]
                read_regs = regs[1:]
            for r in read_regs:
                if r not in written and r in ARG_REG_ALIASES:
                    alias = ARG_REG_ALIASES[r]
                    if alias not in arg_seen:
                        arg_seen.append(alias)
            if dest_reg:
                written.add(dest_reg)
        elif regs and mnem not in STORE_OPS and mnem not in BRANCH_OPS:
            dest_reg = regs[0]
        else:
            dest_reg = None

        if dest_reg in RET_INT_REGS:
            ret_int = True
        if dest_reg in RET_FLOAT_REGS:
            ret_float = True
        if mnem in ("jal", "jalr"):
            first_block = False
            written.update({"$2", "$3", "$4", "$5", "$6", "$7", "$v0", "$v1", "$a0", "$a1", "$a2", "$a3"})

    fn.arg_regs_in = arg_seen
    if ret_float and not ret_int:
        fn.ret_hint = "float ($f0)"
    elif ret_int and ret_float:
        fn.ret_hint = "int/ptr or float ($v0/$f0)"
    elif ret_int:
        fn.ret_hint = "int/ptr ($v0)"
    fn.traps = sorted(traps)


def _scan_c_callers(repo_root: Path, asm_funcs: dict[str, FuncInfo], callers: dict[str, set[str]]) -> set[str]:
    c_funcs: set[str] = set()
    src_dir = repo_root / "src"
    if not src_dir.is_dir():
        return c_funcs
    asm_names = set(asm_funcs.keys())
    for c_file in src_dir.rglob("*.c"):
        try:
            text = c_file.read_text(encoding="utf-8", errors="replace")
        except OSError:
            continue
        defs = list(C_FUNC_DEF_RE.finditer(text))
        for i, m in enumerate(defs):
            fn_name = m.group(1)
            c_funcs.add(fn_name)
            start = m.end()
            end = defs[i + 1].start() if i + 1 < len(defs) else len(text)
            body = text[start:end]
            for cm in C_CALL_RE.finditer(body):
                callee = cm.group(1)
                if callee != fn_name and callee in asm_names:
                    callers.setdefault(callee, set()).add(fn_name)
    return c_funcs


def build_index(repo_root: Path, scan_c: bool = True) -> SplatIndex:
    repo_root = repo_root.resolve()
    n2a, a2n = parse_symbol_files(repo_root)
    strings_by_sym, strings_by_addr, floats_by_sym, floats_by_addr = index_data_sections(repo_root)

    funcs: dict[str, FuncInfo] = {}
    asm_dir = repo_root / "asm"
    if asm_dir.is_dir():
        asm_files = sorted(
            p for p in asm_dir.rglob("*.s")
            if "data" not in p.relative_to(asm_dir).parts[:1]
        )
        for path in asm_files:
            try:
                lines = path.read_text(encoding="utf-8", errors="replace").splitlines()
            except OSError:
                continue
            cur: FuncInfo | None = None
            for raw in lines:
                s = raw.strip()
                if s.startswith("glabel "):
                    if cur is not None:
                        _finalize_func(cur)
                        funcs.setdefault(cur.name, cur)
                    name = s.split()[1]
                    addr = n2a.get(name)
                    if addr is None and UNNAMED_FUNC_RE.match(name):
                        addr = int(name[5:], 16)
                    cur = FuncInfo(name=name, path=path, addr=addr)
                    continue
                if s.startswith("endlabel ") and cur is not None:
                    _finalize_func(cur)
                    funcs.setdefault(cur.name, cur)
                    cur = None
                    continue
                if cur is not None:
                    insn = _parse_insn_line(raw)
                    if insn is not None:
                        if cur.addr is None and insn.addr:
                            cur.addr = int(insn.addr, 16)
                        cur.insns.append(insn)
            if cur is not None:
                _finalize_func(cur)
                funcs.setdefault(cur.name, cur)

    raw_callers: dict[str, set[str]] = {}
    for fn in funcs.values():
        for callee in fn.callees:
            raw_callers.setdefault(callee, set()).add(fn.name)

    c_funcs = _scan_c_callers(repo_root, funcs, raw_callers) if scan_c else set()
    callers = {k: sorted(v) for k, v in raw_callers.items()}

    return SplatIndex(
        repo_root=repo_root,
        n2a=n2a,
        a2n=a2n,
        strings_by_sym=strings_by_sym,
        strings_by_addr=strings_by_addr,
        floats_by_sym=floats_by_sym,
        floats_by_addr=floats_by_addr,
        funcs=funcs,
        callers=callers,
        c_funcs=c_funcs,
    )


def resolve_data_note(idx: SplatIndex, sym: str, offset: int = 0) -> str | None:
    if offset == 0:
        if sym in idx.strings_by_sym:
            return f'"{idx.strings_by_sym[sym]}"'
        if sym in idx.floats_by_sym:
            return idx.floats_by_sym[sym]
    base = idx.n2a.get(sym)
    if base is None:
        m = re.match(r"^(?:D|RODATA|LIT4|DATA)_([0-9A-Fa-f]{6,8})$", sym)
        if m:
            base = int(m.group(1), 16)
    if base is not None:
        target_addr = base + offset
        if target_addr in idx.strings_by_addr:
            return f'"{idx.strings_by_addr[target_addr]}"'
        if target_addr in idx.floats_by_addr:
            return idx.floats_by_addr[target_addr]
    return None
