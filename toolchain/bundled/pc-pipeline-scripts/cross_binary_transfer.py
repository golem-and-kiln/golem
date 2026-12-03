#!/usr/bin/env python3
"""
Cross-Binary Symbol, Singleton & Struct Transfer Engine (`cross_binary_transfer.py`)
====================================================================================
Layer 2 Zero-Token Sibling BinDiff & Call-Graph Propagation tool for Decomp Engine.

Transfers human/semantic Layer-3 verified function names, `ECX` C++ singletons,
middleware (`Bullet` / `CRT`) boundaries, and verified C++ struct fields from a
reference Ghidra+Macro dump (e.g., `CC.exe` at 100% Layer-3 verification) onto a
related target binary dump (sequel, prequel, patch, or sibling engine game).

Multi-Pass Deterministic Matching Pipeline:
  - Pass 1 (Exact Relocated x86 Hash): Masks relocated 32-bit global/string VAs
    and inter-function `E8`/`E9` displacements while keeping all opcodes, registers,
    struct member offsets (`[ecx + 0x184]`), and intra-function branch offsets intact.
  - Pass 2 (Distinctive String-XREF Anchors): Matches functions sharing unique
    non-CRT engine strings (Polish/English logs, shader handles, script keys).
  - Pass 3 (Call-Slot Positional Propagation & Twin Disambiguation — 4 Rounds):
    When caller `(S, T)` matched via identical relocated x86 bytecode (`norm_hash`),
    every `CALL` slot `0..K-1` inside `S` maps positionally 1-to-1 onto `T`, voting
    unanimously on modified/tiny callees and extracting `mov ecx, 0xSingleton` pairs!
  - Pass 4 (Call-Graph Neighborhood + Mnemonic/String Similarity): Matches evolved
    functions (e.g., Argon 4 -> Argon 5) anchored by >= 2 matched neighbors/strings.
  - Pass 5 (Singleton Address Voting & Safe Struct-Field Transfer): Resolves target
    `.data` singleton addresses by majority vote and exports a ready-to-merge JSON
    for `macro_decompiler.py --merge-symbols` plus a Markdown transfer report.

Usage:
  python scripts/cross_binary_transfer.py <ref_dump_dir> <target_dump_dir> \
      -o <transfer_symbols.json> [--report <transfer_report.md>] [--apply-singletons]
"""

from __future__ import annotations

import argparse
import bisect
import collections
import difflib
import hashlib
import json
import os
import re
import struct
import sys
import time
from pathlib import Path
from typing import Any

ASM_LINE_RE = re.compile(
    r"^\s*0x([0-9a-fA-F]+)(?:\s+\(\+0x[0-9a-fA-F]+\))?\s*\|\s*([0-9a-fA-F ]+?)\s*\|\s*(\S+)(?:\s+(.*))?$"
)
HEX_ADDR_RE = re.compile(r"0x([0-9a-fA-F]{6,8})\b")
IAT_CALLER_RE = re.compile(r"@0x([0-9a-fA-F]+)")
STRUCT_DISP_RE = re.compile(
    r"\[\s*(eax|ecx|edx|ebx|esi|edi)(?:\s*\+\s*(?:eax|ecx|edx|ebx|esi|edi)(?:\*\d+)?)?\s*\+\s*(?:0x([0-9a-fA-F]{1,5})|([1-9]\d?))\s*\]"
)
THIS_ALIAS_RE = re.compile(r"^\s*(ebx|esi|edi)\s*,\s*ecx\s*$")

MNEM_CANON = {
    "jz": "je",
    "jnz": "jne",
    "jna": "jbe",
    "jnbe": "ja",
    "jnb": "jae",
    "jnae": "jb",
    "jng": "jle",
    "jnle": "jg",
    "jnl": "jge",
    "jnge": "jl",
    "jc": "jb",
    "jnc": "jae",
    "jpe": "jp",
    "jpo": "jnp",
}

GENERIC_CRT_STRINGS = {
    "bad allocation",
    "string too long",
    "invalid string position",
    "vector<T> too long",
    "list<T> too long",
    "map/set<T> too long",
    "deque<T> too long",
    "Unknown exception",
    "bad exception",
    "(null)",
}


def parse_va(val: str | int) -> int:
    if isinstance(val, int):
        return val
    s = str(val).strip().lower()
    return int(s, 16) if s.startswith("0x") else int(s)


class FuncSig:
    __slots__ = (
        "va",
        "name",
        "size",
        "norm_hash",
        "skel_hash",
        "mnem_seq",
        "mnem_bigrams",
        "callees",
        "callers",
        "strings",
        "apis",
        "ecx_before_call",
        "va_operands",
        "struct_offsets",
        "disp_ops",
        "this_regs",
        "insn_count",
    )

    def __init__(self, va: int, name: str, size: int) -> None:
        self.va = va
        self.name = name
        self.size = size
        self.norm_hash: str = ""
        self.skel_hash: str = ""
        self.mnem_seq: list[str] = []
        self.mnem_bigrams: set[tuple[str, str]] = set()
        self.callees: list[int] = []
        self.callers: set[int] = set()
        self.strings: set[str] = set()
        self.apis: list[str] = []
        # call_slot_idx -> imm32 loaded into ECX shortly before CALL
        self.ecx_before_call: dict[int, int] = {}
        # (insn_idx, va_val) for relocated 32-bit VA operands
        self.va_operands: list[tuple[int, int]] = []
        self.struct_offsets: set[int] = set()
        # (insn_idx, mnem, base_reg, disp_val)
        self.disp_ops: list[tuple[int, str, str, int]] = []
        self.this_regs: set[str] = {"ecx"}
        self.insn_count: int = 0


class BinaryCorpus:
    def __init__(self, dump_dir: Path) -> None:
        self.dump_dir = dump_dir.resolve()
        self.funcs: dict[int, FuncSig] = {}
        self.sorted_vas: list[int] = []
        self.min_va: int = 0x00401000
        self.max_va: int = 0x09FFFFFF
        self.symbols: dict[str, Any] = {
            "singletons": {},
            "functions": {},
            "globals": {},
            "struct_fields": {},
        }
        self._load()

    def _find_containing_func(self, insn_va: int) -> int | None:
        idx = bisect.bisect_right(self.sorted_vas, insn_va) - 1
        if idx < 0:
            return None
        fva = self.sorted_vas[idx]
        fsig = self.funcs[fva]
        if fva <= insn_va < fva + max(fsig.size, 1):
            return fva
        return None

    def _mask_insn_bytes(
        self, insn_va: int, raw_bytes: bytes, mnem: str, op_str: str, fstart: int, fend: int
    ) -> bytes:
        n = len(raw_bytes)
        if n == 0:
            return b""
        b0 = raw_bytes[0]

        # Direct near CALL (E8 rel32) or JMP (E9 rel32)
        if b0 in (0xE8, 0xE9) and n == 5:
            rel = struct.unpack("<i", raw_bytes[1:5])[0]
            target = (insn_va + 5 + rel) & 0xFFFFFFFF
            if b0 == 0xE9 and fstart <= target < fend:
                # Intra-function jump: keep exact relative offset!
                return raw_bytes
            return bytes([b0, 0, 0, 0, 0])

        # Conditional near Jcc (0F 80..8F rel32)
        if n == 6 and b0 == 0x0F and 0x80 <= raw_bytes[1] <= 0x8F:
            rel = struct.unpack("<i", raw_bytes[2:6])[0]
            target = (insn_va + 6 + rel) & 0xFFFFFFFF
            if fstart <= target < fend:
                return raw_bytes
            return bytes([b0, raw_bytes[1], 0, 0, 0, 0])

        # Mask any 32-bit absolute VA immediate/displacement present in op_str
        # (e.g., [0x061685c8], mov ecx, 0x04cd5460, push 0x00564120, call [0x005631e0])
        # while keeping small struct offsets like [ecx + 0x184] untouched!
        if n >= 5 and "0x" in op_str:
            buf = bytearray(raw_bytes)
            for m in HEX_ADDR_RE.finditer(op_str):
                addr_val = int(m.group(1), 16)
                if self.min_va <= addr_val <= self.max_va:
                    le = struct.pack("<I", addr_val)
                    # Mask from byte index 1 onward (preserve primary opcode byte)
                    pos = buf.find(le, 1)
                    if pos != -1:
                        buf[pos : pos + 4] = b"\x00\x00\x00\x00"
            return bytes(buf)

        return raw_bytes

    def _load(self) -> None:
        fidx_path = self.dump_dir / "functions_index.json"
        fidx = json.loads(fidx_path.read_text(encoding="utf-8"))
        for item in fidx:
            va = parse_va(item["address"])
            self.funcs[va] = FuncSig(va, item.get("name", f"FUN_{va:08x}"), int(item.get("size", 0)))
        self.sorted_vas = sorted(self.funcs.keys())
        if self.sorted_vas:
            img_base = self.sorted_vas[0] & 0xFFF00000
            self.min_va = max(img_base + 0x1000, 0x00401000)
            self.max_va = max(self.sorted_vas[-1], img_base) + 0x09FFFFFF

        sym_path = self.dump_dir / "macro" / "symbols.json"
        if sym_path.exists():
            raw_sym = json.loads(sym_path.read_text(encoding="utf-8"))
            self.symbols["meta"] = raw_sym.get("meta", {})
            self.symbols["singletons"] = {parse_va(k): v for k, v in raw_sym.get("singletons", {}).items()}
            self.symbols["functions"] = {parse_va(k): str(v) for k, v in raw_sym.get("functions", {}).items()}
            self.symbols["globals"] = {parse_va(k): str(v) for k, v in raw_sym.get("globals", {}).items()}
            self.symbols["struct_fields"] = raw_sym.get("struct_fields", {})

        # Automatically include PE exported / PDB / Ghidra-named functions from functions_index.json
        for va, fsig in self.funcs.items():
            if va not in self.symbols["functions"]:
                nm = fsig.name.strip()
                if nm and not nm.startswith(("FUN_", "thunk_FUN_", "entry")):
                    self.symbols["functions"][va] = nm

        # Map string XREFs into containing functions
        sxref_path = self.dump_dir / "strings_xrefs.json"
        if sxref_path.exists():
            for entry in json.loads(sxref_path.read_text(encoding="utf-8")):
                sval = str(entry.get("value", "")).strip()
                if len(sval) < 3 or sval in GENERIC_CRT_STRINGS:
                    continue
                for x in entry.get("xrefs", []):
                    xs = str(x)
                    m_at = IAT_CALLER_RE.search(xs)
                    if m_at:
                        fva = int(m_at.group(1), 16)
                        if fva in self.funcs:
                            self.funcs[fva].strings.add(sval)
                        continue
                    m_hex = HEX_ADDR_RE.search(xs)
                    if m_hex:
                        xva = int(m_hex.group(1), 16)
                        fva = self._find_containing_func(xva)
                        if fva is not None:
                            self.funcs[fva].strings.add(sval)

        # Map IAT API callers
        iat_path = self.dump_dir / "iat_callers.json"
        if iat_path.exists():
            for entry in json.loads(iat_path.read_text(encoding="utf-8")):
                api = f"{entry.get('library', '').upper()}:{entry.get('function', '')}"
                for caller_str in entry.get("callers", []):
                    m = IAT_CALLER_RE.search(caller_str)
                    if m:
                        fva = int(m.group(1), 16)
                        if fva in self.funcs:
                            self.funcs[fva].apis.append(api)

        # Parse disasm/*.asm for normalized bytecode hashes, call slots, and ECX loads
        disasm_dir = self.dump_dir / "disasm"
        if disasm_dir.exists():
            for asm_file in disasm_dir.glob("*.asm"):
                # Filename ends with _<8hex>.asm
                stem = asm_file.stem
                hex_part = stem.rsplit("_", 1)[-1]
                try:
                    fva = int(hex_part, 16)
                except ValueError:
                    continue
                fsig = self.funcs.get(fva)
                if fsig is None:
                    continue

                fend = fva + max(fsig.size, 1)
                norm_chunks: list[bytes] = []
                skel_chunks: list[bytes] = []
                recent_ecx_imm: int | None = None
                recent_ecx_age: int = 99
                call_slot = 0

                for line in asm_file.read_text(encoding="utf-8", errors="replace").splitlines():
                    m = ASM_LINE_RE.match(line)
                    if not m:
                        continue
                    iva = int(m.group(1), 16)
                    rbytes = bytes.fromhex(m.group(2))
                    raw_mnem = m.group(3).lower()
                    mnem = MNEM_CANON.get(raw_mnem, raw_mnem)
                    ops = (m.group(4) or "").strip()
                    ops_lc = ops.lower()

                    insn_idx = fsig.insn_count
                    fsig.insn_count += 1
                    fsig.mnem_seq.append(mnem)
                    masked = self._mask_insn_bytes(iva, rbytes, mnem, ops_lc, fva, fend)
                    norm_chunks.append(masked)

                    # Record relocated 32-bit VA operands for exact instruction-slot singleton/global voting
                    if len(rbytes) >= 5 and "0x" in ops_lc and rbytes[0] not in (0xE8, 0xE9):
                        if not (len(rbytes) == 6 and rbytes[0] == 0x0F and 0x80 <= rbytes[1] <= 0x8F):
                            for hm in HEX_ADDR_RE.finditer(ops_lc):
                                aval = int(hm.group(1), 16)
                                if self.min_va <= aval <= self.max_va:
                                    le = struct.pack("<I", aval)
                                    if rbytes.find(le, 1) != -1:
                                        fsig.va_operands.append((insn_idx, aval))

                    if insn_idx <= 12 and mnem == "mov":
                        m_ta = THIS_ALIAS_RE.match(ops_lc)
                        if m_ta:
                            fsig.this_regs.add(m_ta.group(1))

                    # Build skeleton chunk (masks non-stack struct displacements `[reg + 0x...]` for Argon 4 <-> 5)
                    skel_buf = bytearray(masked)
                    for om in STRUCT_DISP_RE.finditer(ops_lc):
                        breg = om.group(1)
                        off_v = int(om.group(2), 16) if om.group(2) else int(om.group(3), 10)
                        if 0 < off_v <= 0x20000:
                            fsig.struct_offsets.add(off_v)
                            fsig.disp_ops.append((insn_idx, mnem, breg, off_v))
                            if off_v <= 0x7F and len(skel_buf) >= 3:
                                pos1 = skel_buf.rfind(bytes([off_v]), 2)
                                if pos1 != -1:
                                    skel_buf[pos1] = 0
                            elif len(skel_buf) >= 6:
                                le4 = struct.pack("<I", off_v)
                                pos4 = skel_buf.rfind(le4, 2)
                                if pos4 != -1:
                                    skel_buf[pos4 : pos4 + 4] = b"\x00\x00\x00\x00"
                    skel_chunks.append(bytes(skel_buf))

                    # Track `mov ecx, 0xSingleton` (`B9 imm32`) or `lea ecx, [0xSingleton]` (`8D 0D imm32`)
                    if len(rbytes) == 5 and rbytes[0] == 0xB9:
                        imm = struct.unpack("<I", rbytes[1:5])[0]
                        if (self.min_va + 0x000F0000) <= imm <= self.max_va:
                            recent_ecx_imm = imm
                            recent_ecx_age = 0
                    elif len(rbytes) == 6 and rbytes[0] == 0x8D and rbytes[1] == 0x0D:
                        imm = struct.unpack("<I", rbytes[2:6])[0]
                        if (self.min_va + 0x000F0000) <= imm <= self.max_va:
                            recent_ecx_imm = imm
                            recent_ecx_age = 0
                    elif mnem in ("ret", "jmp", "je", "jne", "jg", "jl", "ja", "jb", "jge", "jle", "jae", "jbe"):
                        recent_ecx_imm = None
                    elif "ecx" in ops_lc.split(",")[0] and mnem in ("mov", "lea", "xor", "pop", "add", "sub"):
                        recent_ecx_imm = None
                    else:
                        recent_ecx_age += 1

                    # Direct `CALL rel32` (`E8`)
                    if len(rbytes) == 5 and rbytes[0] == 0xE8:
                        rel = struct.unpack("<i", rbytes[1:5])[0]
                        callee_va = (iva + 5 + rel) & 0xFFFFFFFF
                        fsig.callees.append(callee_va)
                        if callee_va in self.funcs:
                            self.funcs[callee_va].callers.add(fva)
                        if recent_ecx_imm is not None and recent_ecx_age <= 10:
                            fsig.ecx_before_call[call_slot] = recent_ecx_imm
                        recent_ecx_imm = None
                        call_slot += 1

                if norm_chunks:
                    fsig.norm_hash = hashlib.sha1(b"".join(norm_chunks)).hexdigest()
                    fsig.skel_hash = hashlib.sha1(b"".join(skel_chunks)).hexdigest()
                if len(fsig.mnem_seq) >= 2:
                    fsig.mnem_bigrams = {
                        (fsig.mnem_seq[i], fsig.mnem_seq[i + 1]) for i in range(len(fsig.mnem_seq) - 1)
                    }


def jaccard(a: set[Any], b: set[Any]) -> float:
    if not a and not b:
        return 1.0
    if not a or not b:
        return 0.0
    inter = len(a & b)
    return inter / float(len(a) + len(b) - inter)


def run_transfer(
    ref: BinaryCorpus,
    tgt: BinaryCorpus,
    ref_engine_limit: int | None = None,
) -> dict[str, Any]:
    if ref_engine_limit is None:
        meta_lim = ref.symbols.get("meta", {}).get("engine_limit")
        if meta_lim:
            ref_engine_limit = parse_va(meta_lim)
        elif ref.min_va >= 0x01000000:
            ref_engine_limit = (ref.sorted_vas[-1] + 0x1000) if ref.sorted_vas else 0x1FFFFFFF
        else:
            ref_engine_limit = 0x004EFC00
    # matched_r2t: ref_va -> (tgt_va, pass_name, confidence)
    matched_r2t: dict[int, tuple[int, str, float]] = {}
    matched_t2r: dict[int, int] = {}

    def link(rva: int, tva: int, tag: str, conf: float) -> bool:
        if rva in matched_r2t or tva in matched_t2r:
            return False
        matched_r2t[rva] = (tva, tag, conf)
        matched_t2r[tva] = rva
        return True

    # ------------------------------------------------------------------
    # PASS 1: Unique Exact Relocated Bytecode Hash (`size >= 14` bytes)
    # ------------------------------------------------------------------
    ref_by_hash: dict[str, list[int]] = collections.defaultdict(list)
    tgt_by_hash: dict[str, list[int]] = collections.defaultdict(list)
    for va, f in ref.funcs.items():
        if f.norm_hash and f.size >= 14:
            ref_by_hash[f.norm_hash].append(va)
    for va, f in tgt.funcs.items():
        if f.norm_hash and f.size >= 14:
            tgt_by_hash[f.norm_hash].append(va)

    p1_count = 0
    for h, r_list in ref_by_hash.items():
        t_list = tgt_by_hash.get(h)
        if t_list and len(r_list) == 1 and len(t_list) == 1:
            if link(r_list[0], t_list[0], "Pass1_ExactRelocASM", 1.00):
                p1_count += 1

    # ------------------------------------------------------------------
    # PASS 2: Distinctive String-XREF Fingerprint Anchors
    # ------------------------------------------------------------------
    ref_by_strset: dict[tuple[str, ...], list[int]] = collections.defaultdict(list)
    tgt_by_strset: dict[tuple[str, ...], list[int]] = collections.defaultdict(list)
    ref_str_freq: collections.Counter[str] = collections.Counter()
    tgt_str_freq: collections.Counter[str] = collections.Counter()

    for va, f in ref.funcs.items():
        if f.strings:
            ref_by_strset[tuple(sorted(f.strings))].append(va)
            for s in f.strings:
                ref_str_freq[s] += 1
    for va, f in tgt.funcs.items():
        if f.strings:
            tgt_by_strset[tuple(sorted(f.strings))].append(va)
            for s in f.strings:
                tgt_str_freq[s] += 1

    p2_count = 0
    # 2a: Exact identical string-set (1-to-1)
    for skey, r_list in ref_by_strset.items():
        t_list = tgt_by_strset.get(skey)
        if t_list and len(r_list) == 1 and len(t_list) == 1:
            if link(r_list[0], t_list[0], "Pass2_ExactStringSet", 0.98):
                p2_count += 1

    # 2b: Unique rare string (freq == 1 in ref AND freq == 1 in tgt)
    ref_rare_str = {s for s, c in ref_str_freq.items() if c == 1 and tgt_str_freq.get(s) == 1}
    rare_r_map: dict[str, int] = {}
    rare_t_map: dict[str, int] = {}
    for va, f in ref.funcs.items():
        for s in f.strings & ref_rare_str:
            rare_r_map[s] = va
    for va, f in tgt.funcs.items():
        for s in f.strings & ref_rare_str:
            rare_t_map[s] = va

    pair_rare_votes: collections.Counter[tuple[int, int]] = collections.Counter()
    for s in ref_rare_str:
        pair_rare_votes[(rare_r_map[s], rare_t_map[s])] += 1

    for (rva, tva), votes in pair_rare_votes.most_common():
        if rva in matched_r2t or tva in matched_t2r:
            continue
        rf, tf = ref.funcs[rva], tgt.funcs[tva]
        size_ratio = min(rf.size, tf.size) / float(max(rf.size, tf.size, 1))
        msim = jaccard(rf.mnem_bigrams, tf.mnem_bigrams)
        if votes >= 2 or (size_ratio >= 0.35 and msim >= 0.35):
            if link(rva, tva, "Pass2_UniqueRareString", 0.94):
                p2_count += 1

    # ------------------------------------------------------------------
    # PASS 3: Iterative Call-Slot Positional Propagation & Hash Twin Resolution
    # ------------------------------------------------------------------
    p3_count = 0
    for _round in range(5):
        added_this_round = 0

        # 3a: Call-slot positional votes from callers that matched with IDENTICAL norm_hash
        slot_votes: dict[int, collections.Counter[int]] = collections.defaultdict(collections.Counter)
        for r_caller, (t_caller, _tag, _conf) in list(matched_r2t.items()):
            rc = ref.funcs[r_caller]
            tc = tgt.funcs[t_caller]
            if rc.norm_hash and rc.norm_hash == tc.norm_hash and len(rc.callees) == len(tc.callees):
                for idx in range(len(rc.callees)):
                    rcal = rc.callees[idx]
                    tcal = tc.callees[idx]
                    if rcal in ref.funcs and tcal in tgt.funcs:
                        if rcal not in matched_r2t and tcal not in matched_t2r:
                            slot_votes[rcal][tcal] += 1

        for rcal, counter in slot_votes.items():
            best_tcal, best_v = counter.most_common(1)[0]
            tot_v = sum(counter.values())
            # Require unanimous vote across exact-hash callers, or >= 2 votes with >= 80% agreement
            if (tot_v == best_v and best_v >= 1) or (best_v >= 2 and best_v / float(tot_v) >= 0.80):
                rf, tf = ref.funcs[rcal], tgt.funcs[best_tcal]
                # Sanity check: either tiny stub or reasonable mnemonic/size overlap
                sratio = min(rf.size, tf.size) / float(max(rf.size, tf.size, 1))
                msim = jaccard(rf.mnem_bigrams, tf.mnem_bigrams)
                if rf.size <= 32 or sratio >= 0.25 or msim >= 0.30 or best_v >= 2:
                    if link(rcal, best_tcal, f"Pass3_CallSlot_R{_round+1}", 0.92):
                        added_this_round += 1
                        p3_count += 1

        # 3b: Disambiguate duplicate `norm_hash` groups (including tiny <= 14B getters/thunks) via matched callers/callees
        all_ref_hashes: dict[str, list[int]] = collections.defaultdict(list)
        all_tgt_hashes: dict[str, list[int]] = collections.defaultdict(list)
        for va, f in ref.funcs.items():
            if va not in matched_r2t and f.norm_hash:
                all_ref_hashes[f.norm_hash].append(va)
        for va, f in tgt.funcs.items():
            if va not in matched_t2r and f.norm_hash:
                all_tgt_hashes[f.norm_hash].append(va)

        for h, r_cands in all_ref_hashes.items():
            t_cands = all_tgt_hashes.get(h)
            if not t_cands:
                continue
            if len(r_cands) == 1 and len(t_cands) == 1 and ref.funcs[r_cands[0]].size >= 8:
                if link(r_cands[0], t_cands[0], f"Pass3_UniqueRemHash_R{_round+1}", 0.95):
                    added_this_round += 1
                    p3_count += 1
                    continue
            for rva in r_cands:
                if rva in matched_r2t:
                    continue
                rf = ref.funcs[rva]
                r_mapped_neighbors = {
                    matched_r2t[c][0] for c in (set(rf.callees) | rf.callers) if c in matched_r2t
                }
                if not r_mapped_neighbors:
                    continue
                scored = []
                for tva in t_cands:
                    if tva in matched_t2r:
                        continue
                    tf = tgt.funcs[tva]
                    overlap = len(r_mapped_neighbors & (set(tf.callees) | tf.callers))
                    if overlap > 0:
                        scored.append((overlap, tva))
                scored.sort(reverse=True)
                if len(scored) == 1 or (len(scored) >= 2 and scored[0][0] > scored[1][0]):
                    if link(rva, scored[0][1], f"Pass3_TwinDisambig_R{_round+1}", 0.90):
                        added_this_round += 1
                        p3_count += 1

        # 3c: Opcode-Skeleton Hash (`skel_hash`, masking shifted struct member displacements for Argon 4 <-> 5)
        rem_ref_skel: dict[tuple[str, int, int], list[int]] = collections.defaultdict(list)
        rem_tgt_skel: dict[tuple[str, int, int], list[int]] = collections.defaultdict(list)
        for va, f in ref.funcs.items():
            if va not in matched_r2t and f.skel_hash and f.size >= 36 and f.insn_count >= 12:
                rem_ref_skel[(f.skel_hash, f.insn_count, len(f.callees))].append(va)
        for va, f in tgt.funcs.items():
            if va not in matched_t2r and f.skel_hash and f.size >= 36 and f.insn_count >= 12:
                rem_tgt_skel[(f.skel_hash, f.insn_count, len(f.callees))].append(va)

        for sk_key, r_cands in rem_ref_skel.items():
            t_cands = rem_tgt_skel.get(sk_key)
            if not t_cands:
                continue
            if len(r_cands) == 1 and len(t_cands) == 1:
                if link(r_cands[0], t_cands[0], f"Pass3_SkeletonASM_R{_round+1}", 0.91):
                    added_this_round += 1
                    p3_count += 1

        if added_this_round == 0:
            break

    # ------------------------------------------------------------------
    # PASS 4: Call-Graph Neighborhood + Mnemonic/String/API Similarity
    #         (Captures refactored Argon 4 <-> Argon 5 methods!)
    # ------------------------------------------------------------------
    p4_count = 0
    for _round in range(3):
        cand_pairs: list[tuple[float, int, int]] = []
        for rva, rf in ref.funcs.items():
            if rva in matched_r2t or rf.size < 20:
                continue
            mapped_callees = {matched_r2t[c][0] for c in rf.callees if c in matched_r2t}
            mapped_callers = {matched_r2t[c][0] for c in rf.callers if c in matched_r2t}
            if len(mapped_callees) + len(mapped_callees and mapped_callers) + len(mapped_callers) < 2 and not rf.strings:
                if len(mapped_callees) + len(mapped_callers) < 2:
                    continue

            # Gather candidate target functions connected to those mapped neighbors
            t_pool: set[int] = set()
            for mc in mapped_callees:
                if mc in tgt.funcs:
                    t_pool.update(tgt.funcs[mc].callers)
            for mcr in mapped_callers:
                if mcr in tgt.funcs:
                    t_pool.update(tgt.funcs[mcr].callees)

            for tva in t_pool:
                if tva in matched_t2r or tva not in tgt.funcs:
                    continue
                tf = tgt.funcs[tva]
                if tf.size < 20:
                    continue
                sratio = min(rf.size, tf.size) / float(max(rf.size, tf.size, 1))
                if sratio < 0.35:
                    continue
                shared_callees = len(mapped_callees & set(tf.callees))
                shared_callers = len(mapped_callers & tf.callers)
                shared_strings = len(rf.strings & tf.strings)
                if shared_callees + shared_callers + shared_strings < 2:
                    continue
                msim = jaccard(rf.mnem_bigrams, tf.mnem_bigrams)
                api_sim = jaccard(set(rf.apis), set(tf.apis)) if (rf.apis or tf.apis) else msim
                neighbor_sim = (shared_callees + shared_callers) / float(
                    max(len(mapped_callees) + len(mapped_callers), 1)
                )
                score = 0.45 * msim + 0.25 * neighbor_sim + 0.15 * sratio + 0.15 * api_sim
                if shared_strings > 0:
                    score += min(0.15, 0.06 * shared_strings)
                if msim >= 0.52 and score >= 0.66:
                    cand_pairs.append((score, rva, tva))

        cand_pairs.sort(reverse=True)
        added_p4 = 0
        for score, rva, tva in cand_pairs:
            if link(rva, tva, f"Pass4_GraphMnemonic_R{_round+1}", round(min(score, 0.89), 2)):
                added_p4 += 1
                p4_count += 1

        # 4b: Unique Call+API+String Signature (handles `/O1` <-> `/O2` compiler flag shifts across Argon 4 -> 5!)
        r_csigs: dict[Any, list[int]] = collections.defaultdict(list)
        t_csigs: dict[Any, list[int]] = collections.defaultdict(list)
        for rva, rf in ref.funcs.items():
            if rva < ref_engine_limit and rva not in matched_r2t and rf.size >= 24:
                mc = tuple(matched_r2t[c][0] for c in rf.callees if c in matched_r2t)
                if len(set(mc)) >= 2 or (len(set(mc)) >= 1 and (rf.apis or rf.strings)):
                    sig = (mc, tuple(sorted(set(rf.apis))), tuple(sorted(rf.strings)))
                    if len(mc) + len(sig[1]) + len(sig[2]) >= 3:
                        r_csigs[sig].append(rva)
        for tva, tf in tgt.funcs.items():
            if tva not in matched_t2r and tf.size >= 24:
                mc = tuple(c for c in tf.callees if c in matched_t2r)
                if len(set(mc)) >= 2 or (len(set(mc)) >= 1 and (tf.apis or tf.strings)):
                    sig = (mc, tuple(sorted(set(tf.apis))), tuple(sorted(tf.strings)))
                    if len(mc) + len(sig[1]) + len(sig[2]) >= 3:
                        t_csigs[sig].append(tva)
        for sig, rl in r_csigs.items():
            tl = t_csigs.get(sig)
            if tl and len(rl) == 1 and len(tl) == 1:
                rf, tf = ref.funcs[rl[0]], tgt.funcs[tl[0]]
                sr = min(rf.size, tf.size) / float(max(rf.size, tf.size, 1))
                ms = jaccard(rf.mnem_bigrams, tf.mnem_bigrams)
                if sr >= 0.30 and ms >= 0.28:
                    if link(rl[0], tl[0], f"Pass4_UniqueCallSig_R{_round+1}", 0.87):
                        added_p4 += 1
                        p4_count += 1

        if added_p4 == 0:
            break

    # ------------------------------------------------------------------
    # PASS 5: Singleton (`ECX`) & Global Address Voting + Middleware Range Detection
    # ------------------------------------------------------------------
    singleton_votes: dict[int, collections.Counter[int]] = collections.defaultdict(collections.Counter)
    global_votes: dict[int, collections.Counter[int]] = collections.defaultdict(collections.Counter)
    all_va_operand_votes: dict[int, collections.Counter[int]] = collections.defaultdict(collections.Counter)

    for r_caller, (t_caller, _tag, _conf) in matched_r2t.items():
        rc = ref.funcs[r_caller]
        tc = tgt.funcs[t_caller]

        # 5a: Exact instruction-slot VA operand correspondence inside exact-hash or skeleton-hash matches
        if (
            rc.insn_count == tc.insn_count
            and len(rc.va_operands) == len(tc.va_operands)
            and (
                (rc.norm_hash and rc.norm_hash == tc.norm_hash)
                or (rc.skel_hash and rc.skel_hash == tc.skel_hash)
            )
        ):
            for (r_idx, r_op_va), (t_idx, t_op_va) in zip(rc.va_operands, tc.va_operands):
                if r_idx == t_idx:
                    all_va_operand_votes[r_op_va][t_op_va] += 2
                    if r_op_va in ref.symbols["singletons"]:
                        singleton_votes[r_op_va][t_op_va] += 2
                    if r_op_va in ref.symbols["globals"]:
                        global_votes[r_op_va][t_op_va] += 2

        # 5b: Call-slot positional ECX voting (equal callee counts)
        if len(rc.callees) == len(tc.callees):
            for slot_idx, r_ecx in rc.ecx_before_call.items():
                t_ecx = tc.ecx_before_call.get(slot_idx)
                if t_ecx is not None and r_ecx in ref.symbols["singletons"]:
                    singleton_votes[r_ecx][t_ecx] += 1

        # 5c: Matched-callee ECX voting (works even when caller gained/lost calls across Argon 4 -> 5!)
        t_callee_ecx: dict[int, list[int]] = collections.defaultdict(list)
        for t_slot, t_ecx in tc.ecx_before_call.items():
            if t_slot < len(tc.callees):
                t_callee_ecx[tc.callees[t_slot]].append(t_ecx)
        for r_slot, r_ecx in rc.ecx_before_call.items():
            if r_ecx in ref.symbols["singletons"] and r_slot < len(rc.callees):
                rcal = rc.callees[r_slot]
                if rcal in matched_r2t:
                    tcal = matched_r2t[rcal][0]
                    cands = set(t_callee_ecx.get(tcal, []))
                    if len(cands) == 1:
                        singleton_votes[r_ecx][next(iter(cands))] += 1

    transferred_singletons: dict[str, dict[str, Any]] = {}
    singleton_map_report: list[tuple[int, int, str, int, int]] = []
    used_tgt_singletons: set[int] = set()
    for r_sing, counter in sorted(singleton_votes.items(), key=lambda kv: -kv[1].most_common(1)[0][1]):
        best_t_sing, best_v = counter.most_common(1)[0]
        tot_v = sum(counter.values())
        if best_t_sing in used_tgt_singletons:
            continue
        if best_v >= 1 and best_v / float(tot_v) >= 0.70:
            used_tgt_singletons.add(best_t_sing)
            s_info = dict(ref.symbols["singletons"][r_sing])
            transferred_singletons[f"0x{best_t_sing:08x}"] = s_info
            singleton_map_report.append((r_sing, best_t_sing, s_info.get("name", ""), best_v, tot_v))

    transferred_globals: dict[str, str] = {}
    used_tgt_globals: set[int] = set()
    for r_glob, counter in sorted(global_votes.items(), key=lambda kv: -kv[1].most_common(1)[0][1]):
        best_t_glob, best_v = counter.most_common(1)[0]
        tot_v = sum(counter.values())
        if best_t_glob in used_tgt_globals or best_t_glob in used_tgt_singletons:
            continue
        if best_v >= 2 and best_v / float(tot_v) >= 0.80:
            used_tgt_globals.add(best_t_glob)
            transferred_globals[f"0x{best_t_glob:08x}"] = ref.symbols["globals"][r_glob]

    # Build transferred functions & classify engine vs Bullet/CRT middleware in target
    transferred_functions: dict[str, str] = {}
    engine_matches = 0
    bullet_vas: list[int] = []
    crt_vas: list[int] = []
    matched_classes_exact: collections.Counter[str] = collections.Counter()

    for rva, (tva, tag, _conf) in sorted(matched_r2t.items(), key=lambda kv: kv[1][0]):
        if rva < ref_engine_limit:
            fname = ref.symbols["functions"].get(rva)
            if fname and not fname.startswith("FUN_"):
                transferred_functions[f"0x{tva:08x}"] = fname
                engine_matches += 1
                if "::" in fname and tag == "Pass1_ExactRelocASM":
                    matched_classes_exact[fname.split("::")[0]] += 1
        elif 0x004F06A0 <= rva < 0x00534000:
            bullet_vas.append(tva)
        else:
            crt_vas.append(tva)

    # Disambiguate any duplicate method names transferred onto distinct target VAs
    seen_names: collections.Counter[str] = collections.Counter(transferred_functions.values())
    dup_idx: collections.Counter[str] = collections.Counter()
    for tva_hex in sorted(transferred_functions.keys()):
        nm = transferred_functions[tva_hex]
        if seen_names[nm] > 1:
            dup_idx[nm] += 1
            if dup_idx[nm] > 1:
                transferred_functions[tva_hex] = f"{nm}_Alt{dup_idx[nm]}"

    # ------------------------------------------------------------------
    # PASS 5D: Instruction-Aligned Struct Offset & Displacement Delta Analysis
    #          Detects shifted fields (e.g. +0x78C -> +0x7A8 when a struct grew!)
    #          instead of blindly copying stale struct layouts across builds.
    # ------------------------------------------------------------------
    class_known_offs: dict[str, dict[int, tuple[str, Any]]] = {}
    unique_high_off_owner: dict[int, list[str]] = collections.defaultdict(list)
    for cls_name, fields in ref.symbols["struct_fields"].items():
        if not isinstance(fields, dict):
            continue
        parsed_map: dict[int, tuple[str, Any]] = {}
        for off_k, fval in fields.items():
            try:
                off_i = parse_va(off_k)
                parsed_map[off_i] = (off_k, fval)
                if off_i >= 0x80:
                    unique_high_off_owner[off_i].append(cls_name)
            except ValueError:
                pass
        if parsed_map:
            class_known_offs[cls_name] = parsed_map

    # (cls_name, ref_off) -> Counter[tgt_off]
    struct_disp_votes: dict[tuple[str, int], collections.Counter[int]] = collections.defaultdict(collections.Counter)
    struct_disp_witness: dict[tuple[str, int, int], str] = {}
    # Raw unnamed/general shifted displacements across matched functions: (func_name, ref_off, tgt_off) -> count
    raw_shifted_disps: collections.Counter[tuple[str, int, int]] = collections.Counter()

    for rva, (tva, _tag, _conf) in matched_r2t.items():
        if rva >= ref_engine_limit:
            continue
        rc = ref.funcs[rva]
        tc = tgt.funcs[tva]
        if not rc.disp_ops or not tc.disp_ops:
            continue

        fname = ref.symbols["functions"].get(rva, rc.name)
        method_cls = fname.split("::")[0] if "::" in fname else None

        # Group disps by instruction index (only keep unambiguous 1-disp instructions)
        r_by_idx: dict[int, list[tuple[str, str, int]]] = collections.defaultdict(list)
        t_by_idx: dict[int, list[tuple[str, str, int]]] = collections.defaultdict(list)
        r_reg_offs: dict[str, set[int]] = collections.defaultdict(set)
        for idx_i, mn_i, reg_i, d_i in rc.disp_ops:
            r_by_idx[idx_i].append((mn_i, reg_i, d_i))
            if d_i >= 8:
                r_reg_offs[reg_i].add(d_i)
        for idx_i, mn_i, reg_i, d_i in tc.disp_ops:
            t_by_idx[idx_i].append((mn_i, reg_i, d_i))

        # Infer `this` usage: `ecx` is only `method_cls` if read before any `call` or overwrite in prologue!
        ecx_is_this = False
        for idx_p, mn_p in enumerate(rc.mnem_seq[:14]):
            if any(rg == "ecx" for (_ii, _mn, rg, _dv) in rc.disp_ops if _ii == idx_p) or (len(rc.this_regs) > 1):
                ecx_is_this = True
                break
            if mn_p in ("call", "ret"):
                break
        eff_this_regs = (rc.this_regs - {"ecx"}) | ({"ecx"} if ecx_is_this else set())

        # Infer struct owner for each register used in `rc`
        reg_to_cls: dict[str, str] = {}
        for reg_i, offs_set in r_reg_offs.items():
            if reg_i in eff_this_regs and method_cls and method_cls not in ("CRT", "Bullet", "Unknown", "Global"):
                best_other = [
                    (len(offs_set & set(c_map.keys())), c_nm)
                    for c_nm, c_map in class_known_offs.items()
                    if c_nm != method_cls and len(offs_set & set(c_map.keys())) >= 3
                ]
                my_ov = len(offs_set & set(class_known_offs.get(method_cls, {}).keys()))
                if not best_other or my_ov >= 1:
                    reg_to_cls[reg_i] = method_cls
                    continue
            best_c: list[tuple[int, str]] = []
            for c_nm, c_map in class_known_offs.items():
                ov = len(offs_set & set(c_map.keys()))
                if ov >= 2:
                    best_c.append((ov, c_nm))
            best_c.sort(reverse=True)
            if len(best_c) == 1 or (len(best_c) >= 2 and best_c[0][0] >= best_c[1][0] + 2):
                reg_to_cls[reg_i] = best_c[0][1]

        aligned_idx_pairs: list[tuple[int, int]] = []
        if rc.insn_count == tc.insn_count and (
            (rc.norm_hash and rc.norm_hash == tc.norm_hash)
            or (rc.skel_hash and rc.skel_hash == tc.skel_hash)
        ):
            aligned_idx_pairs = [(k, k) for k in r_by_idx.keys() if k in t_by_idx]
        elif rc.insn_count <= 2500 and tc.insn_count <= 2500:
            sm = difflib.SequenceMatcher(None, rc.mnem_seq, tc.mnem_seq, autojunk=False)
            for blk in sm.get_matching_blocks():
                if blk.size >= 3:
                    for k in range(blk.size):
                        ri = blk.a + k
                        ti = blk.b + k
                        if ri in r_by_idx and ti in t_by_idx:
                            aligned_idx_pairs.append((ri, ti))

        for ri, ti in aligned_idx_pairs:
            rl = r_by_idx[ri]
            tl = t_by_idx[ti]
            if len(rl) != 1 or len(tl) != 1:
                continue
            r_mn, r_rg, r_d = rl[0]
            t_mn, t_rg, t_d = tl[0]
            if r_mn != t_mn:
                continue
            # Reject wildly implausible jumps (> 0x400 shift on small offsets) unless large singleton offset
            if abs(t_d - r_d) > 0x400 and min(r_d, t_d) < 0x400:
                continue

            # Always record function-local displacement shift whenever `r_d != t_d` (even if `r_rg` is a scratch pointer to another struct!)
            if r_d != t_d and r_d >= 4:
                raw_shifted_disps[(fname, r_d, t_d)] += 1

            owner_cls = reg_to_cls.get(r_rg)
            # Note: `ecx` after index 16 is caller-saved scratch across calls unless no calls precede it
            if r_rg == "ecx" and ri > 16 and "call" in rc.mnem_seq[:ri]:
                owner_cls = None
            if owner_cls is None and r_d >= 0x80 and len(unique_high_off_owner.get(r_d, [])) == 1:
                owner_cls = unique_high_off_owner[r_d][0]

            if owner_cls:
                struct_disp_votes[(owner_cls, r_d)][t_d] += 1
                struct_disp_witness.setdefault((owner_cls, r_d, t_d), f"{fname}@0x{tva:08x}")

    # Build relocated `transferred_structs`, `struct_offset_deltas` & comprehensive `struct_field_diff`
    transferred_structs: dict[str, Any] = {}
    struct_offset_deltas: list[dict[str, Any]] = []
    sf_count = 0
    shifted_fields_count = 0

    all_observed_classes = sorted(
        set(ref.symbols["struct_fields"].keys()) | {c for (c, _o) in struct_disp_votes.keys()}
    )

    for cls_name in all_observed_classes:
        fields = ref.symbols["struct_fields"].get(cls_name, {})
        if not isinstance(fields, dict):
            fields = {}
        observed_r_offs = sorted(
            set(class_known_offs.get(cls_name, {}).keys())
            | {o for (c, o) in struct_disp_votes.keys() if c == cls_name}
        )
        if not observed_r_offs:
            continue
        has_any_vote = any(c == cls_name for (c, _o) in struct_disp_votes.keys())
        if matched_classes_exact[cls_name] < 1 and not has_any_vote:
            continue

        # Collect confident direct field resolutions for this class
        resolved_off_map: dict[int, tuple[int, int, int, str]] = {}  # r_off -> (t_off, best_v, tot_v, witness)
        for r_off in observed_r_offs:
            cnt = struct_disp_votes.get((cls_name, r_off))
            if not cnt:
                continue
            best_t, best_v = cnt.most_common(1)[0]
            tot_v = sum(cnt.values())
            if best_v / float(tot_v) >= 0.65 and (best_t == r_off or best_v >= 1):
                wit = struct_disp_witness.get((cls_name, r_off, best_t), "")
                resolved_off_map[r_off] = (best_t, best_v, tot_v, wit)

        new_cls_fields: dict[str, Any] = {}
        known_cls_map = class_known_offs.get(cls_name, {})
        anchored_list = [(ro, resolved_off_map[ro][0] - ro) for ro in observed_r_offs if ro in resolved_off_map]

        for r_off in observed_r_offs:
            is_named = r_off in known_cls_map
            if is_named:
                orig_key, fval = known_cls_map[r_off]
                fname_field = fval[1] if isinstance(fval, list) and len(fval) >= 2 else str(fval)
            else:
                orig_key, fval = f"0x{r_off:x}", None
                fname_field = f"field_0x{r_off:x}"

            if r_off in resolved_off_map:
                t_off, bv, tv, wit = resolved_off_map[r_off]
                delta = t_off - r_off
                consistent_with_cls = any(d2 == delta and ro2 != r_off for (ro2, d2) in anchored_list)
                if delta != 0 and (is_named or bv >= 2 or consistent_with_cls):
                    shifted_fields_count += 1
                    struct_offset_deltas.append({
                        "class": cls_name,
                        "field": fname_field,
                        "ref_offset": f"0x{r_off:x}",
                        "target_offset": f"0x{t_off:x}",
                        "delta": f"{'+' if delta >= 0 else '-'}0x{abs(delta):x}",
                        "delta_int": delta,
                        "status": "SHIFTED_VERIFIED" if is_named else "SHIFTED_UNNAMED_VERIFIED",
                        "votes": f"{bv}/{tv}",
                        "witness": wit,
                    })
                if is_named:
                    new_key = f"0x{t_off:x}" if orig_key.lower().startswith("0x") else str(t_off)
                    new_cls_fields.setdefault(new_key, fval)
            elif is_named:
                # Piecewise-constant interpolation if sandwiched between two anchors sharing identical non-zero delta!
                lower_anc = [d for (ro, d) in anchored_list if ro < r_off]
                upper_anc = [d for (ro, d) in anchored_list if ro > r_off]
                interp_delta = 0
                if lower_anc and upper_anc and lower_anc[-1] == upper_anc[0] and lower_anc[-1] != 0:
                    interp_delta = lower_anc[-1]
                t_off = r_off + interp_delta
                if interp_delta != 0:
                    shifted_fields_count += 1
                    struct_offset_deltas.append({
                        "class": cls_name,
                        "field": fname_field,
                        "ref_offset": f"0x{r_off:x}",
                        "target_offset": f"0x{t_off:x}",
                        "delta": f"{'+' if interp_delta >= 0 else '-'}0x{abs(interp_delta):x}",
                        "delta_int": interp_delta,
                        "status": "SHIFTED_INTERPOLATED",
                        "votes": "sandwich",
                        "witness": "piecewise_struct_shift",
                    })
                new_key = f"0x{t_off:x}" if orig_key.lower().startswith("0x") else str(t_off)
                new_cls_fields.setdefault(new_key, fval)

        if new_cls_fields:
            transferred_structs[cls_name] = new_cls_fields
            sf_count += len(new_cls_fields)

    # Build signature map `delta_int -> class_name` when a unique named class exhibits a distinct structural size shift (`abs(delta) >= 0x10`)
    delta_to_named_classes: dict[int, collections.Counter[str]] = collections.defaultdict(collections.Counter)
    for d_item in struct_offset_deltas:
        d_val = int(d_item["delta_int"])
        if abs(d_val) >= 0x10 and not d_item["class"].startswith("<"):
            delta_to_named_classes[d_val][d_item["class"]] += 1

    unique_delta_owner: dict[int, str] = {}
    for d_val, c_cnt in delta_to_named_classes.items():
        top_c, top_n = c_cnt.most_common(1)[0]
        tot_n = sum(c_cnt.values())
        if top_n >= 3 and top_n / float(tot_n) >= 0.65:
            unique_delta_owner[d_val] = top_c

    already_recorded_cls_off: set[tuple[str, int]] = {
        (d_item["class"], int(d_item["ref_offset"], 16)) for d_item in struct_offset_deltas
    }

    func_local_shifts: dict[str, dict[str, str]] = collections.defaultdict(dict)
    for (fn_w, r_d, t_d), cnt_w in raw_shifted_disps.most_common():
        func_local_shifts[fn_w][f"0x{r_d:x}"] = f"0x{t_d:x}"
        if cnt_w >= 1 and abs(t_d - r_d) <= 0x300:
            delta_w = t_d - r_d
            sig_cls = unique_delta_owner.get(delta_w)
            if sig_cls and (sig_cls, r_d) not in already_recorded_cls_off:
                already_recorded_cls_off.add((sig_cls, r_d))
                struct_offset_deltas.append({
                    "class": sig_cls,
                    "field": f"inferred_0x{r_d:x}",
                    "ref_offset": f"0x{r_d:x}",
                    "target_offset": f"0x{t_d:x}",
                    "delta": f"{'+' if delta_w >= 0 else '-'}0x{abs(delta_w):x}",
                    "delta_int": delta_w,
                    "status": "SHIFTED_BY_CLASS_DELTA_SIGNATURE",
                    "votes": str(cnt_w),
                    "witness": fn_w,
                })
            else:
                struct_offset_deltas.append({
                    "class": "<Unmapped_Or_LocalStruct>",
                    "field": f"disp_0x{r_d:x}",
                    "ref_offset": f"0x{r_d:x}",
                    "target_offset": f"0x{t_d:x}",
                    "delta": f"{'+' if delta_w >= 0 else '-'}0x{abs(delta_w):x}",
                    "delta_int": delta_w,
                    "status": "RAW_FUNC_DISP_SHIFT",
                    "votes": str(cnt_w),
                    "witness": fn_w,
                })

    # Build structured `struct_field_diff` table (`classes` + `by_ref_offset`)
    diff_classes: dict[str, Any] = {}
    diff_by_ref_off: dict[str, list[dict[str, Any]]] = collections.defaultdict(list)
    for d_item in struct_offset_deltas:
        c_nm = d_item["class"]
        r_hex = d_item["ref_offset"]
        c_rec = diff_classes.setdefault(c_nm, {"shifted_count": 0, "dominant_delta": None, "fields": {}})
        c_rec["shifted_count"] += 1
        c_rec["fields"][r_hex] = {
            "field": d_item["field"],
            "target_offset": d_item["target_offset"],
            "delta": d_item["delta"],
            "delta_int": d_item["delta_int"],
            "status": d_item["status"],
            "votes": d_item["votes"],
            "witness": d_item["witness"],
        }
        diff_by_ref_off[r_hex].append({
            "class": c_nm,
            "field": d_item["field"],
            "target_offset": d_item["target_offset"],
            "delta": d_item["delta"],
            "delta_int": d_item["delta_int"],
            "votes": d_item["votes"],
            "witness": d_item["witness"],
        })
    for c_nm, c_rec in diff_classes.items():
        d_counts = collections.Counter(v["delta"] for v in c_rec["fields"].values())
        if d_counts:
            c_rec["dominant_delta"] = d_counts.most_common(1)[0][0]
    struct_field_diff = {
        "total_shifted_entries": len(struct_offset_deltas),
        "classes": diff_classes,
        "by_ref_offset": dict(diff_by_ref_off),
        "function_local_shifts": dict(func_local_shifts),
    }

    # Estimate target Silden engine function range (before Bullet / trailing CRT block)
    inferred_engine_end = max(tgt.sorted_vas) + 0x1000 if tgt.sorted_vas else 0x00500000
    b_range_clean: tuple[int, int] | None = None
    c_range_clean: tuple[int, int] | None = None

    if len(bullet_vas) >= 100:
        bullet_sorted = [v for v in sorted(bullet_vas) if v > 0x00480000]
        if bullet_sorted:
            b_start = bullet_sorted[0]
            for i in range(len(bullet_sorted) - 10):
                if bullet_sorted[i + 10] - bullet_sorted[i] < 0x2000:
                    b_start = bullet_sorted[i]
                    break
            b_end = bullet_sorted[-1]
            b_range_clean = (b_start, b_end)
            inferred_engine_end = b_start
    elif len(crt_vas) >= 20:
        crt_sorted = [v for v in sorted(crt_vas) if v > 0x00480000]
        if crt_sorted:
            # Skip any isolated inlined CRT helper inside `.text` by finding the contiguous CRT start
            for i in range(len(crt_sorted) - 5):
                if crt_sorted[i + 5] - crt_sorted[i] < 0x2000:
                    inferred_engine_end = crt_sorted[i]
                    break
            else:
                inferred_engine_end = crt_sorted[0]

    if crt_vas:
        crt_high = [v for v in sorted(crt_vas) if v >= inferred_engine_end]
        if crt_high:
            c_range_clean = (crt_high[0], crt_high[-1])
        else:
            c_range_clean = (min(crt_vas), max(crt_vas))

    tgt_engine_total = sum(1 for va in tgt.sorted_vas if va < inferred_engine_end)
    tgt_engine_matched = sum(
        1 for k in transferred_functions.keys() if parse_va(k) < inferred_engine_end
    )

    meta_info: dict[str, Any] = {
        "engine_limit": f"0x{inferred_engine_end:08x}",
        "bullet_range": [f"0x{b_range_clean[0]:08x}", f"0x{b_range_clean[1]:08x}"] if b_range_clean else None,
        "crt_range": [f"0x{c_range_clean[0]:08x}", f"0x{c_range_clean[1]:08x}"] if c_range_clean else None,
    }

    func_va_map_r2t: dict[str, list[Any]] = {
        f"0x{rva:08x}": [f"0x{tva:08x}", tag, conf]
        for rva, (tva, tag, conf) in sorted(matched_r2t.items())
    }
    global_va_map_r2t: dict[str, str] = {}
    for r_s, t_s, _sn, _bv, _tv in singleton_map_report:
        global_va_map_r2t[f"0x{r_s:08x}"] = f"0x{t_s:08x}"
    for r_op, cnt_op in sorted(all_va_operand_votes.items()):
        if f"0x{r_op:08x}" in global_va_map_r2t:
            continue
        best_top, b_v = cnt_op.most_common(1)[0]
        tot_op = sum(cnt_op.values())
        if b_v >= 2 and b_v / float(tot_op) >= 0.75:
            global_va_map_r2t[f"0x{r_op:08x}"] = f"0x{best_top:08x}"

    return {
        "stats": {
            "ref_total_funcs": len(ref.funcs),
            "tgt_total_funcs": len(tgt.funcs),
            "total_matched_all": len(matched_r2t),
            "pass1_exact_reloc_asm": p1_count,
            "pass2_string_anchors": p2_count,
            "pass3_call_slot_and_twins": p3_count,
            "pass4_graph_mnemonic": p4_count,
            "engine_functions_transferred": len(transferred_functions),
            "inferred_tgt_engine_limit": f"0x{inferred_engine_end:08x}",
            "tgt_engine_total_est": tgt_engine_total,
            "tgt_engine_matched_in_range": tgt_engine_matched,
            "tgt_engine_coverage_pct": round(tgt_engine_matched / float(max(tgt_engine_total, 1)) * 100.0, 1),
            "bullet_middleware_matched": len(bullet_vas),
            "crt_middleware_matched": len(crt_vas),
            "singletons_transferred": len(transferred_singletons),
            "globals_transferred": len(transferred_globals),
            "all_relocated_va_operands": len(global_va_map_r2t),
            "struct_classes_transferred": len(transferred_structs),
            "struct_fields_transferred": sf_count,
            "shifted_struct_fields_detected": shifted_fields_count,
        },
        "payload": {
            "meta": meta_info,
            "singletons": transferred_singletons,
            "functions": transferred_functions,
            "globals": transferred_globals,
            "struct_fields": transferred_structs,
            "struct_offset_deltas": struct_offset_deltas,
            "struct_field_diff": struct_field_diff,
            "func_va_map_r2t": func_va_map_r2t,
            "global_va_map_r2t": global_va_map_r2t,
        },
        "matched_r2t": matched_r2t,
        "singleton_map_report": singleton_map_report,
        "struct_offset_deltas": struct_offset_deltas,
        "struct_field_diff": struct_field_diff,
        "bullet_range": b_range_clean,
        "crt_range": c_range_clean,
    }


def write_markdown_report(
    report_path: Path,
    ref: BinaryCorpus,
    tgt: BinaryCorpus,
    res: dict[str, Any],
) -> None:
    st = res["stats"]
    lines = [
        f"# Cross-Binary Symbol Transfer Report (`{tgt.dump_dir.parent.parent.name}`)",
        "",
        f"- **Reference Corpus:** `{ref.dump_dir}` (`{st['ref_total_funcs']}` functions)",
        f"- **Target Corpus:** `{tgt.dump_dir}` (`{st['tgt_total_funcs']}` functions)",
        f"- **Inferred Target Engine Code Boundary:** `< {st['inferred_tgt_engine_limit']}` (`{st['tgt_engine_total_est']}` Silden engine functions)",
        f"- **Zero-Token Engine Coverage Achieved:** **`{st['tgt_engine_matched_in_range']} / {st['tgt_engine_total_est']}` (`{st['tgt_engine_coverage_pct']}%`)**",
        f"- **Singletons Relocated:** `{st['singletons_transferred']}`",
        f"- **Verified C++ Struct Fields Transferred:** `{st['struct_fields_transferred']}` across `{st['struct_classes_transferred']}` classes (**`{st.get('shifted_struct_fields_detected', 0)}` cross-build shifted fields auto-relocated!**)",
        "",
        "## 1. Multi-Pass Match Breakdown",
        "",
        "| Pass | Strategy | Matched Functions |",
        "| :--- | :--- | :---: |",
        f"| **Pass 1** | Exact Relocated x86 Bytecode (`norm_hash`) | `{st['pass1_exact_reloc_asm']}` |",
        f"| **Pass 2** | Distinctive String-XREF Fingerprint Anchors | `{st['pass2_string_anchors']}` |",
        f"| **Pass 3** | Call-Slot Positional Propagation & Hash Twin Resolution | `{st['pass3_call_slot_and_twins']}` |",
        f"| **Pass 4** | Call-Graph Neighborhood + Mnemonic/API Similarity | `{st['pass4_graph_mnemonic']}` |",
        f"| **Total** | **All Matched Functions (Engine + Bullet + CRT)** | **`{st['total_matched_all']}`** |",
        "",
    ]

    if res["bullet_range"]:
        b0, b1 = res["bullet_range"]
        lines.append(f"- **Detected Bullet Physics Range in Target:** `0x{b0:08x} .. 0x{b1:08x}` (`{st['bullet_middleware_matched']}` matched functions)")
    if res["crt_range"]:
        c0, c1 = res["crt_range"]
        lines.append(f"- **Detected CRT / OggVorbis Range in Target:** `0x{c0:08x} .. 0x{c1:08x}` (`{st['crt_middleware_matched']}` matched functions)")
    lines.append("")

    lines.extend([
        "## 2. Relocated Engine Singletons (`ECX` Bases)",
        "",
        "| Singleton Class | Ref VA (`CC.exe`) | Target VA | Call-Site Votes |",
        "| :--- | :---: | :---: | :---: |",
    ])
    for r_s, t_s, sname, bv, tv in sorted(res["singleton_map_report"], key=lambda x: x[2]):
        lines.append(f"| `{sname}` | `0x{r_s:08x}` | `0x{t_s:08x}` | `{bv}/{tv}` |")

    deltas = res.get("struct_offset_deltas", [])
    lines.extend([
        "",
        f"## 2.5 Cross-Build Struct Offset & Displacement Deltas (Count = `{len(deltas)}`)",
        "",
        "CRITICAL FOR C++ HOOKS & INLINE ASM: Fields below shifted byte offsets between Reference and Target builds:",
        "",
        "| Class / Context | Field | Ref Offset | Target Offset | Delta | Status | Votes / Witness |",
        "| :--- | :--- | :---: | :---: | :---: | :---: | :--- |",
    ])
    if deltas:
        for d in deltas[:80]:
            lines.append(
                f"| `{d['class']}` | `{d['field']}` | `{d['ref_offset']}` | **`{d['target_offset']}`** | **`{d['delta']}`** | `{d['status']}` | `{d['votes']}` ({d['witness']}) |"
            )
    else:
        lines.append("| *(None)* | *(All observed struct offsets matched 1:1)* | - | - | `0x0` | `IDENTICAL` | - |")

    # List unmatched target engine functions > 250B (the "Game-Specific Delta"!)
    eng_lim = parse_va(st["inferred_tgt_engine_limit"])
    matched_t = {v[0] for v in res["matched_r2t"].values()}
    unmatched_large = [
        f for va, f in sorted(tgt.funcs.items())
        if va < eng_lim and va not in matched_t and f.size >= 250
    ]
    lines.extend([
        "",
        f"## 3. Top Unmatched Target-Specific Engine Functions (`>= 250B`, Count = `{len(unmatched_large)}`)",
        "",
        "These functions represent **new, rewritten, or game-specific mechanics** relative to *Chernobyl Commando*:",
        "",
        "| Target VA | Size (Bytes) | Sample Strings / APIs |",
        "| :---: | :---: | :--- |",
    ])
    for f in unmatched_large[:60]:
        hints = list(sorted(f.strings))[:3] + f.apis[:2]
        hint_str = ", ".join(f"`{h[:48]}`" for h in hints) if hints else "*(pure logic / math / state machine)*"
        lines.append(f"| `0x{f.va:08x}` | `{f.size}` | {hint_str} |")

    report_path.parent.mkdir(parents=True, exist_ok=True)
    report_path.write_text("\n".join(lines) + "\n", encoding="utf-8")


def main() -> int:
    parser = argparse.ArgumentParser(description="Cross-Binary Symbol, Singleton & Struct Transfer Engine")
    parser.add_argument("ref_dump", type=Path, help="Reference ghidra_dump directory (e.g. Chernobyl Commando)")
    parser.add_argument("target_dump", type=Path, help="Target ghidra_dump directory")
    parser.add_argument("-o", "--output", type=Path, required=True, help="Output symbols JSON path for --merge-symbols")
    parser.add_argument("--report", type=Path, default=None, help="Optional Markdown report path")
    parser.add_argument(
        "--apply-singletons",
        action="store_true",
        help="Directly inject relocated singletons into <target_dump>/macro/symbols.json before running macro_decompiler.py",
    )
    args = parser.parse_args()

    t0 = time.time()
    print(f"[CrossBinaryTransfer] Loading reference corpus: {args.ref_dump}")
    ref = BinaryCorpus(args.ref_dump)
    print(f"[CrossBinaryTransfer] Loading target corpus   : {args.target_dump}")
    tgt = BinaryCorpus(args.target_dump)

    res = run_transfer(ref, tgt)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(res["payload"], indent=2), encoding="utf-8")
    struct_diff_path = args.output.parent / "struct_field_diff.json"
    struct_diff_path.write_text(json.dumps(res["struct_field_diff"], indent=2), encoding="utf-8")

    if args.apply_singletons:
        tgt_sym_path = args.target_dump / "macro" / "symbols.json"
        if tgt_sym_path.exists():
            cur_sym = json.loads(tgt_sym_path.read_text(encoding="utf-8"))
        else:
            tgt_sym_path.parent.mkdir(parents=True, exist_ok=True)
            cur_sym = {"singletons": {}, "functions": {}, "globals": {}, "struct_fields": {}}
        cur_sym["meta"] = res["payload"]["meta"]
        cur_sym.setdefault("singletons", {}).update(res["payload"]["singletons"])
        cur_sym.setdefault("globals", {}).update(res["payload"]["globals"])
        tgt_sym_path.write_text(json.dumps(cur_sym, indent=2), encoding="utf-8")
        print(
            f"[CrossBinaryTransfer] Applied {len(res['payload']['singletons'])} singletons & "
            f"{len(res['payload']['globals'])} globals into {tgt_sym_path}"
        )

    if args.report:
        write_markdown_report(args.report, ref, tgt, res)
        print(f"[CrossBinaryTransfer] Wrote transfer report   : {args.report}")

    elapsed = time.time() - t0
    st = res["stats"]
    print("=" * 78)
    print(f"[CrossBinaryTransfer] Completed in {elapsed:.1f}s!")
    print(
        f"  -> Engine Functions Matched : {st['tgt_engine_matched_in_range']} / {st['tgt_engine_total_est']} "
        f"({st['tgt_engine_coverage_pct']}%) [Boundary < {st['inferred_tgt_engine_limit']}]"
    )
    print(
        f"  -> Pass Breakdown           : P1(ASM)={st['pass1_exact_reloc_asm']}, "
        f"P2(Str)={st['pass2_string_anchors']}, P3(Slot/Twin/Skel)={st['pass3_call_slot_and_twins']}, "
        f"P4(Graph)={st['pass4_graph_mnemonic']}"
    )
    print(
        f"  -> Middleware Identified    : Bullet={st['bullet_middleware_matched']}, CRT={st['crt_middleware_matched']}"
    )
    print(
        f"  -> Singletons, Globals, C++ : {st['singletons_transferred']} singletons, "
        f"{st['globals_transferred']} globals, {st['struct_fields_transferred']} struct fields ({st['struct_classes_transferred']} classes)"
    )
    print("=" * 78)
    return 0


if __name__ == "__main__":
    sys.exit(main())
