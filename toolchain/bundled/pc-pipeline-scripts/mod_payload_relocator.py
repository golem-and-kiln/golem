#!/usr/bin/env python3
"""
mod_payload_relocator.py — Layer 4 Deep Inner-Payload, Span Drift, Struct Offset & Hook Validator
=================================================================================================
Companion engine to `mod_patch_relocator.py` implementing the 5 deep binary-relocation invariants:
  1. Deep Instruction-Level Relocation inside raw byte payloads (`WriteBytes @(...)` & `const BYTE[]`).
  2. Intra-Function Basic-Block Jump Target & Patch-Span Drift Verifier (auto-adjusting trailing NOPs).
  3. `.text` Tail-Slack Overflow Guard -> Auto-Fallback to Reclaimable Dialog Cave or `.mod` Section.
  4. C++ Source & Inline-ASM Struct Field Offset Auditor (`struct_field_diff.json` integration).
  5. C++ `WriteJmp`/`WriteCall` `nopCount`, `kRet*`, and `Trampoline_*` Prologue Validator & Re-Generator.
"""

from __future__ import annotations

import bisect
import re
import struct
from pathlib import Path
from typing import Any, Callable

import capstone
from capstone import x86

FP32_LOAD_MNEMS = {
    "movss", "addss", "subss", "mulss", "divss", "minss", "maxss", "comiss", "ucomiss", "sqrtss",
}
FP64_LOAD_MNEMS = {
    "movsd", "addsd", "subsd", "mulsd", "divsd", "minsd", "maxsd", "comisd", "ucomisd", "sqrtsd",
}
BITWISE_IMM_MNEMS = {"and", "or", "xor", "test"}
REL_BRANCH_MNEMS = {
    "jmp", "call",
    "je", "jne", "jz", "jnz", "ja", "jae", "jb", "jbe",
    "jg", "jge", "jl", "jle", "js", "jns", "jo", "jno", "jp", "jnp",
    "jc", "jnc", "jna", "jnbe", "jnb", "jnae", "jng", "jnle", "jnl", "jnge", "jpe", "jpo",
    "jecxz", "loop", "loope", "loopne",
}

PS1_ARRAY_HDR_RE = re.compile(
    r"\b(WriteBytes|AssertBytes)\s+0x([0-9a-fA-F]{6,8})\s+@\(",
    re.MULTILINE,
)


def iter_ps1_array_calls(text: str, cmd_filter: str | None = None) -> list[tuple[int, int, str, int, str]]:
    """
    Comment-aware PowerShell `@(...)` block scanner.
    Returns `(start_pos, end_pos, cmd_name, va_int, inner_body)` without truncating on `)` inside `#` comments!
    """
    results: list[tuple[int, int, str, int, str]] = []
    n = len(text)
    pos = 0
    while pos < n:
        m = PS1_ARRAY_HDR_RE.search(text, pos)
        if not m:
            break
        cmd_nm = m.group(1)
        line_start = text.rfind("\n", 0, m.start()) + 1
        if text[line_start : m.start()].lstrip().startswith("#"):
            pos = m.end()
            continue
        va_int = int(m.group(2), 16)
        body_start = m.end()
        depth = 1
        i = body_start
        in_comment = False
        while i < n and depth > 0:
            ch = text[i]
            if in_comment:
                if ch == "\n":
                    in_comment = False
            else:
                if ch == "#":
                    in_comment = True
                elif ch == "(":
                    depth += 1
                elif ch == ")":
                    depth -= 1
                    if depth == 0:
                        break
            i += 1
        if depth == 0:
            if cmd_filter is None or cmd_nm == cmd_filter:
                results.append((m.start(), i + 1, cmd_nm, va_int, text[body_start:i]))
            pos = i + 1
        else:
            pos = m.end()
    return results


def replace_ps1_array_calls(
    text: str,
    cmd_filter: str,
    repl_fn: Callable[[int, int, str], str | None],
) -> str:
    spans = iter_ps1_array_calls(text, cmd_filter=cmd_filter)
    if not spans:
        return text
    out: list[str] = []
    last = 0
    for s_pos, e_pos, _cmd, va_int, body in spans:
        out.append(text[last:s_pos])
        rep = repl_fn(s_pos, va_int, body)
        out.append(rep if rep is not None else text[s_pos:e_pos])
        last = e_pos
    out.append(text[last:])
    return "".join(out)
CPP_BYTE_ARRAY_DECL_RE = re.compile(
    r"((?:static\s+)?(?:const\s+)?(?:BYTE|uint8_t|unsigned\s+char)\s+(\w+)\s*\[\s*(\d*)\s*\]\s*=\s*\{)([\s\S]*?)(\}\s*;)",
    re.MULTILINE,
)
CPP_KRET_DECL_RE = re.compile(
    r"\b((?:static\s+)?(?:const\s+)?(?:DWORD|uintptr_t|uint32_t)\s+(kRet\w+)\s*=\s*)0x([0-9a-fA-F]{6,8})(\s*;)"
)
CPP_TRAMPOLINE_BLOCK_RE = re.compile(
    r"(__declspec\s*\(\s*naked\s*\)[^\n{]*\b(Trampoline_\w+)\s*\([^)]*\)\s*\{)([\s\S]*?)(\n\})",
    re.MULTILINE,
)
CPP_FUNC_BLOCK_RE = re.compile(
    r"\b((?:Stub|Hook|Trampoline)_\w+)\s*\([^)]*\)\s*\{([\s\S]*?)\n\}",
    re.MULTILINE,
)
CPP_PTR_HEX_OFFSET_RE = re.compile(
    r"(?:\+\s*0x([0-9a-fA-F]{2,4})\b|\[\s*(?:eax|ecx|edx|ebx|esi|edi)\s*\+\s*0x([0-9a-fA-F]{2,4})\s*\])"
)


def _strip_ps1_comments(text: str) -> str:
    return "\n".join(ln.split("#", 1)[0] for ln in text.splitlines())


def _strip_cpp_comments(text: str) -> str:
    no_blk = re.sub(r"/\*[\s\S]*?\*/", "", text)
    return "\n".join(ln.split("//", 1)[0] for ln in no_blk.splitlines())


def parse_hex_byte_list(body: str, is_ps1: bool) -> list[int]:
    cleaned = _strip_ps1_comments(body) if is_ps1 else _strip_cpp_comments(body)
    out: list[int] = []
    for tok in re.findall(r"0x[0-9a-fA-F]{1,2}\b|\b\d{1,3}\b", cleaned):
        v = int(tok, 16) if tok.lower().startswith("0x") else int(tok, 10)
        if 0 <= v <= 255:
            out.append(v)
    return out


def is_printable_cstring_payload(raw: bytes) -> bool:
    if len(raw) < 4 or raw[-1] != 0:
        return False
    core = raw.rstrip(b"\x00")
    if len(core) < 3:
        return False
    return all(32 <= b <= 126 for b in core)


class UniversalVAResolver:
    """
    Resolves ANY inner 32-bit VA encountered inside raw byte patches, shellcode caves, or hooks:
      - Manifest top-level sites, function entries, IAT slots, voted globals
      - Derived interior global / singleton array indexing (`base_symbol + offset`, e.g. `g_InputKeyboard + 0x10A`)
      - Value-matched `.rdata` `float32`, `float64`, and C-string literals (even with 0 existing xrefs)
    """

    def __init__(
        self,
        ref_ctx: Any,
        tgt_ctx: Any,
        manifest_sites: dict[str, dict[str, Any]],
        func_map_r2t: dict[int, tuple[int, str, float]],
        glob_map_r2t: dict[int, int],
        ref_sing_ranges: list[tuple[int, int, str, int]],
        singleton_field_delta: dict[tuple[str, int], int],
        align_fn: Callable[[int, int, int], dict[str, Any]],
        max_ref_va: int,
        unindexed_text_fn: Callable[[int], tuple[int | None, str]] | None = None,
    ) -> None:
        self.ref_ctx = ref_ctx
        self.tgt_ctx = tgt_ctx
        self.manifest_sites = manifest_sites
        self.func_map_r2t = func_map_r2t
        self.glob_map_r2t = glob_map_r2t
        self.singleton_field_delta = singleton_field_delta
        self.align_fn = align_fn
        self.unindexed_text_fn = unindexed_text_fn
        self.min_ptr_va = ref_ctx.image_base + 0x1000  # Excludes 0x00400000 (WS_DLGFRAME Win32 style flag!)
        self.max_ptr_va = max_ref_va

        # Build comprehensive sorted interior global/singleton intervals `[r_start, r_end, name, t_start)`
        intervals: dict[int, tuple[int, str, int]] = {}
        for rb, re_v, sname, tb in ref_sing_ranges:
            intervals[rb] = (max(re_v, rb + 0x400), sname, tb)

        # Include all voted globals & named globals as base anchors for derived array/struct indexing (`sym + off`)
        all_ref_anchors = sorted(
            set(glob_map_r2t.keys())
            | set(ref_ctx.symbols.get("globals", {}).keys() if isinstance(next(iter(ref_ctx.symbols.get("globals", {}).keys()), None), int) else [int(k, 16) for k in ref_ctx.symbols.get("globals", {}).keys() if str(k).startswith("0x")])
            | {rb for rb, _, _, _ in ref_sing_ranges}
        )
        ref_glob_names = {
            (k if isinstance(k, int) else int(str(k), 16)): str(v)
            for k, v in ref_ctx.symbols.get("globals", {}).items()
        }
        for idx, g_va in enumerate(all_ref_anchors):
            sec = ref_ctx.section_for_va(g_va)
            if not sec or not sec["writable"]:
                continue
            t_base = glob_map_r2t.get(g_va)
            if t_base is None and g_va in intervals:
                t_base = intervals[g_va][2]
            if t_base is None:
                continue
            next_anchor = all_ref_anchors[idx + 1] if idx + 1 < len(all_ref_anchors) else (g_va + 0x1000)
            # Cap derived array span at min(next_anchor, g_va + 0x1000) unless singleton declared larger
            span_end = min(next_anchor, g_va + 0x1000)
            if g_va in intervals:
                prev_end, sname, prev_tb = intervals[g_va]
                # Allow singleton/input state arrays (like `g_InputKeyboard` `0x0069C8F8 + 0x10A = 0x0069CA02`) up to `next_anchor`
                intervals[g_va] = (max(prev_end, min(next_anchor, g_va + 0x1000)), sname, prev_tb)
            elif span_end > g_va + 4:
                gname = ref_glob_names.get(g_va, f"g_0x{g_va:08x}")
                intervals[g_va] = (span_end, gname, t_base)

        self.global_intervals: list[tuple[int, int, str, int]] = [
            (rb, intervals[rb][0], intervals[rb][1], intervals[rb][2]) for rb in sorted(intervals.keys())
        ]
        self.interval_starts: list[int] = [x[0] for x in self.global_intervals]

        # Pre-cache `.rdata` slices for fast value-based constant matching
        self.ref_rdata_secs = [s for s in ref_ctx.sections if not s["executable"] and not s["writable"]]
        self.tgt_rdata_secs = [s for s in tgt_ctx.sections if not s["executable"] and not s["writable"]]

    def is_candidate_va(self, val: int) -> bool:
        if not (self.min_ptr_va <= val <= self.max_ptr_va):
            return False
        return self.ref_ctx.section_for_va(val) is not None

    def _in_ref_rdata(self, va: int) -> dict[str, Any] | None:
        for s in self.ref_rdata_secs:
            v0 = int(s["va_start"], 16)
            v1 = int(s["va_end_raw"], 16)
            if v0 <= va < v1:
                return s
        return None

    def match_rdata_by_exact_value(self, ref_va: int, mnem: str, op_str: str) -> tuple[int | None, str]:
        ref_sec = self._in_ref_rdata(ref_va)
        if ref_sec is None or not self.tgt_rdata_secs:
            return None, ""

        # Determine constant width from instruction semantics
        ml = mnem.lower()
        ol = op_str.lower()
        if ml in FP64_LOAD_MNEMS or "qword" in ol:
            width = 8
        elif ml in FP32_LOAD_MNEMS or "dword" in ol or "float" in ol:
            width = 4
        else:
            # Check if printable C-string first
            raw64 = self.ref_ctx.read_va_bytes(ref_va, 64)
            if raw64 and b"\x00" in raw64:
                s_part = raw64.split(b"\x00", 1)[0]
                if len(s_part) >= 3 and all(32 <= b <= 126 for b in s_part):
                    needle_s = s_part + b"\x00"
                    for ts in self.tgt_rdata_secs:
                        tro = int(ts["raw_offset"], 16)
                        trs = int(ts["raw_size"])
                        t_buf = self.tgt_ctx.file_bytes[tro : tro + trs]
                        pos = t_buf.find(needle_s)
                        if pos != -1:
                            t_va = int(ts["va_start"], 16) + pos
                            return t_va, f'rdata_string="{s_part[:24].decode("ascii", "ignore")}"'
            width = 4

        needle = self.ref_ctx.read_va_bytes(ref_va, width)
        if not needle or len(needle) != width:
            return None, ""
        # Reject all-zero constant matches unless explicitly float 0.0 in FP scalar op
        if needle == b"\x00" * width and ml not in (FP32_LOAD_MNEMS | FP64_LOAD_MNEMS):
            return None, ""

        # Prefer `.text`-referenced compiler float constants in `tgt_ctx.num_by_va` when bit-exact!
        ref_rel = ref_va - int(ref_sec["va_start"], 16)
        val_desc = (
            f"f64={struct.unpack('<d', needle)[0]:.6g}"
            if width == 8
            else f"f32={struct.unpack('<f', needle)[0]:.6g}"
        )
        num_cands: list[tuple[int, int]] = []
        for t_nva in getattr(self.tgt_ctx, "num_by_va", {}).keys():
            tb_n = self.tgt_ctx.read_va_bytes(t_nva, width)
            if tb_n == needle:
                t_sec = self.tgt_ctx.section_for_va(t_nva)
                t_rel = (t_nva - int(t_sec["va_start"], 16)) if t_sec else 0
                num_cands.append((abs(t_rel - ref_rel), t_nva))
        if num_cands:
            num_cands.sort()
            return num_cands[0][1], f"rdata_float_xref({val_desc})"

        cands: list[tuple[int, int, int]] = []  # (align_penalty, distance, tgt_va)
        for ts in self.tgt_rdata_secs:
            tro = int(ts["raw_offset"], 16)
            trs = int(ts["raw_size"])
            t_va0 = int(ts["va_start"], 16)
            t_buf = self.tgt_ctx.file_bytes[tro : tro + trs]
            start = 0
            while True:
                pos = t_buf.find(needle, start)
                if pos == -1:
                    break
                align_pen = 0 if (pos % width == 0) else 1
                cands.append((align_pen, abs(pos - ref_rel), t_va0 + pos))
                start = pos + 1

        if not cands:
            return None, ""
        cands.sort()
        return cands[0][2], f"rdata_value_match({val_desc})"

    def resolve(self, ref_va: int, mnem: str = "", op_str: str = "") -> tuple[int | None, str]:
        # 1. Already resolved in `manifest_sites` with a concrete `target_va`?
        mrec = self.manifest_sites.get(f"0x{ref_va:08x}")
        if mrec and mrec.get("target_va"):
            st = mrec.get("status", "")
            if not st.startswith("EXCEPTION_"):
                return int(mrec["target_va"], 16), f"manifest:{st}"

        # 2. IAT slot?
        if ref_va in self.ref_ctx.iat_by_va:
            dll_l, fn_n = self.ref_ctx.iat_by_va[ref_va]
            t_iat = self.tgt_ctx.iat_by_key.get((dll_l, fn_n)) or self.tgt_ctx.iat_by_func_only.get(fn_n)
            if t_iat is not None:
                return t_iat, f"iat:{dll_l}!{fn_n}"

        # 3. Direct function entry?
        if ref_va in self.func_map_r2t:
            return self.func_map_r2t[ref_va][0], "func_entry"

        # 4. Direct voted global / singleton base?
        if ref_va in self.glob_map_r2t:
            return self.glob_map_r2t[ref_va], "global_voted"

        # 5. Derived interior global / singleton array offset (`base_symbol + offset`)!
        idx = bisect.bisect_right(self.interval_starts, ref_va) - 1
        if idx >= 0:
            rb, re_v, sname, tb = self.global_intervals[idx]
            if rb <= ref_va < re_v:
                off = ref_va - rb
                delta = self.singleton_field_delta.get((sname, off), 0)
                return tb + off + delta, f"interior:{sname}+0x{off:x}"

        # 6. Exact value-matched `.rdata` float / double / string constant!
        t_rd, rd_note = self.match_rdata_by_exact_value(ref_va, mnem, op_str)
        if t_rd is not None:
            return t_rd, rd_note

        # 7. Mid-function code target inside a matched function?
        cfunc = self.ref_ctx.find_containing_func(ref_va)
        if cfunc is not None:
            rfva, _rfsz, _rfnm = cfunc
            if rfva in self.func_map_r2t:
                tfva = self.func_map_r2t[rfva][0]
                aln = self.align_fn(ref_va, rfva, tfva)
                if aln.get("tgt_va") is not None and aln.get("confidence", 0.0) >= 0.70:
                    return int(aln["tgt_va"]), f"mid_func(conf={aln['confidence']})"

        # 8. Unindexed `.text` code (CRT / WinMain / DialogProc / D3DX thunks)?
        sec = self.ref_ctx.section_for_va(ref_va)
        if sec and sec["executable"] and self.unindexed_text_fn is not None:
            t_ut, ut_note = self.unindexed_text_fn(ref_va)
            if t_ut is not None:
                return t_ut, f"unindexed_text({ut_note})"

        return None, "UNRESOLVED"


class DeepPayloadRelocator:
    """Disassembles & relocates raw machine-code payloads (`WriteBytes @(...)` & C++ `const BYTE[]`)."""

    def __init__(
        self,
        ref_ctx: Any,
        tgt_ctx: Any,
        resolver: UniversalVAResolver,
        func_map_r2t: dict[int, tuple[int, str, float]],
        align_fn: Callable[[int, int, int], dict[str, Any]],
        canon_mnem_fn: Callable[[str], str],
    ) -> None:
        self.ref_ctx = ref_ctx
        self.tgt_ctx = tgt_ctx
        self.resolver = resolver
        self.func_map_r2t = func_map_r2t
        self.align_fn = align_fn
        self.canon_mnem = canon_mnem_fn
        self.md = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_32)
        self.md.detail = True

    def relocate_payload(
        self,
        src_va: int,
        dst_va: int,
        raw_bytes: list[int],
        intra_insn_offset: int = 0,
    ) -> dict[str, Any]:
        b_in = bytes(raw_bytes)
        src_len = len(b_in)
        if src_len == 0:
            return {"status": "EMPTY", "bytes": [], "notes": [], "unresolved": []}

        # Case 1: 1-byte opcode flip (e.g. `0x74 -> 0xEB`, `0xC3` ret, `0x01` imm8) -> no 32-bit VAs inside 1 byte!
        if src_len == 1:
            return {"status": "OK_1B", "bytes": list(b_in), "notes": [], "unresolved": []}

        # Case 2: Pure NOP fill (`0x90, 0x90, ...`) -> adjust span length against target instruction boundary!
        if set(b_in) == {0x90} and intra_insn_offset == 0:
            adj_len, span_note, span_err = self._compute_adjusted_span_len(src_va, dst_va, src_len, min_code_len=0)
            if span_err:
                return {"status": "EXCEPTION_PATCH_SPAN_OVERFLOW", "bytes": list(b_in), "notes": [span_err], "unresolved": [span_err]}
            notes = [span_note] if span_note else []
            return {"status": "OK_NOP_SPAN", "bytes": [0x90] * adj_len, "notes": notes, "unresolved": []}

        # Case 3: Mid-instruction 4-byte VA operand overwrite (`intra_insn_offset > 0`, `src_len == 4`)
        if intra_insn_offset > 0 and src_len == 4:
            ptr_val = struct.unpack("<I", b_in)[0]
            if self.resolver.is_candidate_va(ptr_val):
                host_mnem, host_ops = "", ""
                host_iva = src_va - intra_insn_offset
                cfunc_h = self.ref_ctx.find_containing_func(host_iva)
                if cfunc_h is not None:
                    for iva_h, _fo_h, _rb_h, mn_h, op_h in self.ref_ctx.get_insns(cfunc_h[0]):
                        if iva_h == host_iva:
                            host_mnem, host_ops = mn_h, op_h
                            break
                t_ptr, r_note = self.resolver.resolve(ptr_val, host_mnem, host_ops)
                if t_ptr is None:
                    err = f"Unresolved 4B mid-insn operand VA 0x{ptr_val:08x} at 0x{src_va:08x}"
                    return {"status": "EXCEPTION_UNRESOLVED_INNER_OPERAND", "bytes": list(b_in), "notes": [err], "unresolved": [err]}
                return {
                    "status": "OK_MID_OPERAND_RELOCATED",
                    "bytes": list(struct.pack("<I", t_ptr & 0xFFFFFFFF)),
                    "notes": [f"0x{ptr_val:08x}->0x{t_ptr:08x} ({r_note})"],
                    "unresolved": [],
                }
            return {"status": "OK_MID_SCALAR", "bytes": list(b_in), "notes": [], "unresolved": []}

        # Case 4: Printable ASCII string in code/data cave (e.g. `"cc_debug.dll\0"`)
        if is_printable_cstring_payload(b_in):
            s_val = b_in.rstrip(b"\x00").decode("ascii", errors="ignore")
            return {"status": "OK_CSTRING", "bytes": list(b_in), "notes": [f'cstring="{s_val}"'], "unresolved": []}

        # Case 5: Non-executable `.data` / `.rdata` write (float constants or pointer slots)
        sec = self.ref_ctx.section_for_va(src_va)
        if sec and not sec["executable"]:
            if src_len == 4:
                ptr_val = struct.unpack("<I", b_in)[0]
                if self.resolver.is_candidate_va(ptr_val):
                    t_ptr, r_note = self.resolver.resolve(ptr_val)
                    if t_ptr is not None:
                        return {
                            "status": "OK_DATA_PTR_RELOCATED",
                            "bytes": list(struct.pack("<I", t_ptr & 0xFFFFFFFF)),
                            "notes": [f"data_ptr 0x{ptr_val:08x}->0x{t_ptr:08x} ({r_note})"],
                            "unresolved": [],
                        }
            return {"status": "OK_DATA_LITERAL", "bytes": list(b_in), "notes": [], "unresolved": []}

        # Case 6: Executable x86 machine-code payload! Disassemble with Capstone (`detail=True`) at `src_va`.
        insns = list(self.md.disasm(b_in, src_va))
        decoded_len = sum(len(i.bytes) for i in insns)
        if not insns or decoded_len < src_len:
            # Check if unread tail is purely `0x00`/`0x90`/`0xCC` padding after `ret`/`jmp`
            tail = b_in[decoded_len:]
            if not insns or any(b not in (0x00, 0x90, 0xCC) for b in tail):
                # Could be raw float table stored inside `.text` slack cave (e.g. 4B/8B floats)!
                if src_va >= int(sec["va_end_virtual"], 16) if sec else False:
                    return {"status": "OK_CAVE_DATA_BLOB", "bytes": list(b_in), "notes": ["raw cave data"], "unresolved": []}

        # Separate trailing `nop` (`0x90`) padding instructions from active payload instructions
        core_insns = list(insns)
        trailing_nop_count = src_len - decoded_len if decoded_len < src_len else 0
        while core_insns and core_insns[-1].mnemonic == "nop" and bytes(core_insns[-1].bytes) == b"\x90":
            core_insns.pop()
            trailing_nop_count += 1

        patch_src_end = src_va + src_len
        cfunc = self.ref_ctx.find_containing_func(src_va)
        ref_fva = cfunc[0] if cfunc else None
        ref_fend = (cfunc[0] + cfunc[1]) if cfunc else None
        tgt_fva = self.func_map_r2t[ref_fva][0] if (ref_fva is not None and ref_fva in self.func_map_r2t) else None

        out_buf = bytearray()
        notes: list[str] = []
        unresolved: list[str] = []

        # Map internal instruction source VAs -> output offsets (for intra-payload short jumps)
        src_insn_to_dst_off: dict[int, int] = {}
        cur_off = 0
        for ins in core_insns:
            src_insn_to_dst_off[ins.address] = cur_off
            cur_off += len(ins.bytes)
        src_insn_to_dst_off[src_va + cur_off] = cur_off

        for ins in core_insns:
            ib = bytearray(ins.bytes)
            ins_src_va = int(ins.address)
            ins_dst_va = dst_va + len(out_buf)
            mnem_l = ins.mnemonic.lower()
            enc = ins.encoding

            # 6A. Relative branch or call (`E8`, `E9`, `0F 80..8F`, `EB`, `70..7F`)?
            if mnem_l in REL_BRANCH_MNEMS and ins.operands and ins.operands[0].type == x86.X86_OP_IMM:
                src_tgt = int(ins.operands[0].imm) & 0xFFFFFFFF
                # Internal jump within the patch buffer itself?
                if src_va <= src_tgt < src_va + cur_off and src_tgt in src_insn_to_dst_off:
                    dst_tgt = dst_va + src_insn_to_dst_off[src_tgt]
                # Intra-function jump to a basic block / instruction outside the patch?
                elif ref_fva is not None and ref_fend is not None and ref_fva <= src_tgt < ref_fend and tgt_fva is not None:
                    aln_b = self.align_fn(src_tgt, ref_fva, tgt_fva)
                    dst_tgt_cand = aln_b.get("tgt_va")
                    if dst_tgt_cand is None or aln_b.get("intra_insn_offset", 0) != 0 or aln_b.get("confidence", 0.0) < 0.70:
                        err = f"Intra-func {mnem_l} 0x{src_tgt:08x} at 0x{ins_src_va:08x} failed basic-block alignment"
                        unresolved.append(err)
                        out_buf.extend(ib)
                        continue
                    # Verify mnemonic parity at target instruction (`pop == pop`, `mov == mov`, etc.)
                    r_m0 = self.canon_mnem((aln_b.get("ref_insn") or "").split()[0]) if aln_b.get("ref_insn") else ""
                    t_m0 = self.canon_mnem((aln_b.get("tgt_insn") or "").split()[0]) if aln_b.get("tgt_insn") else ""
                    if r_m0 and t_m0 and r_m0 != t_m0:
                        err = f"Intra-func {mnem_l} target mnemonic mismatch ({r_m0} != {t_m0}) at 0x{src_tgt:08x}->0x{dst_tgt_cand:08x}"
                        unresolved.append(err)
                        out_buf.extend(ib)
                        continue
                    dst_tgt = int(dst_tgt_cand)
                    if (dst_tgt - ins_dst_va) != (src_tgt - ins_src_va):
                        notes.append(
                            f"{mnem_l} target BB aligned 0x{src_tgt:08x}->0x{dst_tgt:08x} (rel {src_tgt - ins_src_va:+d}->{dst_tgt - ins_dst_va:+d})"
                        )
                else:
                    # External function / cave target!
                    dst_tgt_ext, ext_note = self.resolver.resolve(src_tgt, mnem_l, ins.op_str)
                    if dst_tgt_ext is None:
                        err = f"Unresolved {mnem_l} target 0x{src_tgt:08x} inside payload @ 0x{ins_src_va:08x}"
                        unresolved.append(err)
                        out_buf.extend(ib)
                        continue
                    dst_tgt = dst_tgt_ext
                    notes.append(f"{mnem_l} 0x{src_tgt:08x}->0x{dst_tgt:08x} ({ext_note})")

                rel_new = dst_tgt - (ins_dst_va + len(ib))
                if enc.imm_size == 1:
                    if not (-128 <= rel_new <= 127):
                        err = f"Short jump {mnem_l} overflow (rel8={rel_new}) at 0x{ins_dst_va:08x}->0x{dst_tgt:08x}"
                        unresolved.append(err)
                    else:
                        ib[enc.imm_offset] = rel_new & 0xFF
                elif enc.imm_size == 4:
                    ib[enc.imm_offset : enc.imm_offset + 4] = struct.pack("<i", rel_new)
                out_buf.extend(ib)
                continue

            # 6B. 32-bit absolute memory displacement (`[0x061685BC]`, `[0x0069CA02]`, `[0x005674EC]`, `call [IAT]`)?
            if enc.disp_size == 4 and enc.disp_offset > 0:
                disp_u32 = struct.unpack_from("<I", ib, enc.disp_offset)[0]
                # Check if memory operand has NO base register (or scaled index over global array) and `disp_u32` is a VA!
                has_mem_va = False
                for op in ins.operands:
                    if op.type == x86.X86_OP_MEM and op.mem.base == 0 and self.resolver.is_candidate_va(disp_u32):
                        has_mem_va = True
                        break
                if has_mem_va:
                    t_disp, d_note = self.resolver.resolve(disp_u32, mnem_l, ins.op_str)
                    if t_disp is None:
                        err = f"Unresolved inner MEM VA [0x{disp_u32:08x}] in `{mnem_l} {ins.op_str}` @ 0x{ins_src_va:08x}"
                        unresolved.append(err)
                    else:
                        struct.pack_into("<I", ib, enc.disp_offset, t_disp & 0xFFFFFFFF)
                        notes.append(f"[0x{disp_u32:08x}]->[0x{t_disp:08x}] ({d_note})")

            # 6C. 32-bit immediate pointer (`mov ecx, 0x00402CA0`, `push 0x005627F2`, `mov [ebp-0xC], 0x00564530`)?
            if enc.imm_size == 4 and enc.imm_offset > 0 and mnem_l not in REL_BRANCH_MNEMS and mnem_l not in BITWISE_IMM_MNEMS:
                imm_u32 = struct.unpack_from("<I", ib, enc.imm_offset)[0]
                if self.resolver.is_candidate_va(imm_u32):
                    # Heuristic guard: avoid misclassifying IEEE-754 floats pushed via `push 0x3F800000` (`0x3F800000 > max_ptr_va` anyway!)
                    t_imm, i_note = self.resolver.resolve(imm_u32, mnem_l, ins.op_str)
                    if t_imm is None:
                        err = f"Unresolved inner IMM VA 0x{imm_u32:08x} in `{mnem_l} {ins.op_str}` @ 0x{ins_src_va:08x}"
                        unresolved.append(err)
                    else:
                        struct.pack_into("<I", ib, enc.imm_offset, t_imm & 0xFFFFFFFF)
                        notes.append(f"imm 0x{imm_u32:08x}->0x{t_imm:08x} ({i_note})")

            out_buf.extend(ib)

        # 6D. Intra-Function Patch-Span Drift Verification & Auto-NOP Adjustment (Priority 2)!
        min_code_len = len(out_buf)
        is_early_ret_stub = bool(core_insns and core_insns[-1].mnemonic in ("ret", "retn") and trailing_nop_count <= 1 and src_len <= 12)
        if not is_early_ret_stub and ref_fva is not None and tgt_fva is not None and intra_insn_offset == 0:
            adj_total_len, span_note, span_err = self._compute_adjusted_span_len(
                src_va=src_va,
                dst_va=dst_va,
                src_len=src_len,
                min_code_len=min_code_len,
            )
            if span_err:
                unresolved.append(span_err)
                out_buf.extend(b"\x90" * trailing_nop_count)
            else:
                new_nops = max(0, adj_total_len - min_code_len)
                out_buf.extend(b"\x90" * new_nops)
                if span_note:
                    notes.append(span_note)
        else:
            out_buf.extend(b"\x90" * trailing_nop_count)

        if unresolved:
            return {
                "status": "EXCEPTION_UNRESOLVED_INNER_OPERAND",
                "bytes": list(out_buf),
                "notes": notes + unresolved,
                "unresolved": unresolved,
            }
        return {
            "status": "OK_DEEP_RELOCATED",
            "bytes": list(out_buf),
            "notes": notes,
            "unresolved": [],
        }

    def _compute_adjusted_span_len(
        self, src_va: int, dst_va: int, src_len: int, min_code_len: int
    ) -> tuple[int, str | None, str | None]:
        """Match post-patch resume instruction `src_va + src_len` -> `dst_end_va` and compute exact target span."""
        cfunc = self.ref_ctx.find_containing_func(src_va)
        if cfunc is None:
            return src_len, None, None
        ref_fva, ref_fsz, _rfnm = cfunc
        if ref_fva not in self.func_map_r2t:
            return src_len, None, None
        tgt_fva = self.func_map_r2t[ref_fva][0]
        src_end_va = src_va + src_len
        if not (ref_fva < src_end_va < ref_fva + ref_fsz):
            return src_len, None, None

        # Check that `src_end_va` is an exact instruction boundary in `F_src`
        r_insns = self.ref_ctx.get_insns(ref_fva)
        if not any(iva == src_end_va for (iva, _fo, _rw, _mn, _op) in r_insns):
            return src_len, None, None

        aln_end = self.align_fn(src_end_va, ref_fva, tgt_fva)
        dst_end_va = aln_end.get("tgt_va")
        if dst_end_va is None or aln_end.get("intra_insn_offset", 0) != 0 or aln_end.get("confidence", 0.0) < 0.72:
            return src_len, None, None

        dst_span = int(dst_end_va) - dst_va
        if dst_span <= 0 or dst_span > src_len + 64:
            return src_len, None, None
        if min_code_len > dst_span:
            return (
                src_len,
                None,
                f"Patch span overflow at 0x{dst_va:08x}: code requires {min_code_len}B, but target resume @ 0x{dst_end_va:08x} is only +{dst_span}B!",
            )
        if dst_span != src_len:
            return dst_span, f"span_adjusted {src_len}B->{dst_span}B (resume @ 0x{dst_end_va:08x})", None
        return src_len, None, None


def validate_and_relocate_cpp_hooks(
    cpp_files: list[Path],
    ref_ctx: Any,
    tgt_ctx: Any,
    manifest_sites: dict[str, dict[str, Any]],
    func_map_r2t: dict[int, tuple[int, str, float]],
    align_fn: Callable[[int, int, int], dict[str, Any]],
    resolver: UniversalVAResolver,
) -> dict[str, Any]:
    """
    Priority 5 Validator:
      1. Verifies every `WriteJmp(va, stub, nop)` / `WriteCall(va, fn, nop)` stolen span `[va .. va + 5 + nop)`
         aligns to an exact instruction boundary `[dst_va .. dst_resume_va)` in target, updating `nop` accurately!
      2. Resolves all `kRet*` constants (`EXACT_RESUME` = `dst_va + 5 + dst_nop` vs `BRANCH_RESUME` = BB-aligned VA)
         and guarantees `kRet*` NEVER points mid-instruction!
      3. Audits & regenerates `__declspec(naked) ... Trampoline_*` stolen prologues from target binary instructions!
    """
    krets_out: dict[str, dict[str, Any]] = {}
    trampolines_out: dict[str, dict[str, Any]] = {}
    hook_span_updates: dict[int, dict[str, Any]] = {}

    for cf in cpp_files:
        text = cf.read_text(encoding="utf-8", errors="replace")

        # 1. Collect all `kRet*` declarations
        kret_decls: dict[str, tuple[int, int]] = {}  # name -> (ref_va, line_no)
        for idx, ln in enumerate(text.splitlines(), 1):
            if ln.strip().startswith("//"):
                continue
            for m in CPP_KRET_DECL_RE.finditer(ln.split("//", 1)[0]):
                kret_decls[m.group(2)] = (int(m.group(3), 16), idx)

        # 2. Map `Stub_*` / `Hook_*` / `Trampoline_*` function bodies -> referenced `kRet*` & `Trampoline_*` names
        fn_to_krets: dict[str, list[str]] = {}
        fn_to_tramps: dict[str, list[str]] = {}
        for m in CPP_FUNC_BLOCK_RE.finditer(text):
            fn_nm, body = m.group(1), m.group(2)
            clean_b = _strip_cpp_comments(body)
            uk = sorted(set(re.findall(r"\bkRet\w+\b", clean_b)))
            ut = sorted(set(re.findall(r"\bTrampoline_\w+\b", clean_b)))
            if uk:
                fn_to_krets[fn_nm] = uk
            if ut:
                fn_to_tramps[fn_nm] = ut

        # 3. Parse `WriteJmp` / `WriteCall` sites and link to `Stub_*` / `Hook_*` -> `Trampoline_*` -> `kRet*`
        wjmp_re = re.compile(r"\b(WriteJmp|WriteCall)\s*\(\s*0x([0-9a-fA-F]{6,8})\s*,\s*([^,]+?)\s*,\s*(\d+)\s*\)")
        tramp_hook_owner: dict[str, tuple[int, int]] = {}  # tramp_name -> (ref_hook_va, src_nop)

        for idx, ln in enumerate(text.splitlines(), 1):
            if ln.strip().startswith("//"):
                continue
            code_l = ln.split("//", 1)[0]
            for m in wjmp_re.finditer(code_l):
                kind, hex_va, expr, np_s = m.group(1), m.group(2), m.group(3).strip(), int(m.group(4))
                src_va = int(hex_va, 16)
                sym = re.sub(r"^\(\s*void\s*\*\s*\)\s*&?", "", expr).strip().lstrip("&")
                mrec = manifest_sites.get(f"0x{src_va:08x}")
                if not mrec or not mrec.get("target_va"):
                    continue
                dst_va = int(mrec["target_va"], 16)

                # Compute true target stolen-instruction span matching `[src_va .. src_va + 5 + src_nop)`!
                src_resume_va = src_va + 5 + np_s
                cfunc = ref_ctx.find_containing_func(src_va)
                dst_nop = mrec.get("target_hook_nop_pad", np_s)
                dst_resume_va: int | None = None
                span_status = "OK"

                if cfunc is not None and cfunc[0] in func_map_r2t:
                    rfva = cfunc[0]
                    tfva = func_map_r2t[rfva][0]
                    t_insns = tgt_ctx.get_insns(tfva)
                    t_boundaries = {iva for (iva, _fo, _rw, _mn, _op) in t_insns}
                    # For entry hooks calling a `Trampoline_*`, minimum `>= 5` byte prologue boundary is optimal;
                    # for mid-function `Stub_*` hooks that manually re-emit `[src_va .. src_resume_va)`, align `src_resume_va`!
                    uses_tramp = sym in fn_to_tramps
                    if not uses_tramp:
                        aln_res = align_fn(src_resume_va, rfva, tfva)
                        cand_res = aln_res.get("tgt_va")
                        if (
                            cand_res is not None
                            and aln_res.get("intra_insn_offset", 0) == 0
                            and cand_res in t_boundaries
                            and 5 <= (int(cand_res) - dst_va) <= 24
                        ):
                            dst_resume_va = int(cand_res)
                            dst_nop = dst_resume_va - dst_va - 5
                            span_status = "EXACT_SPAN_ALIGNED"

                    if dst_resume_va is None:
                        # Fall back to minimum clean `>= 5` byte boundary starting at `dst_va`
                        t_idx = next((i for i, x in enumerate(t_insns) if x[0] == dst_va), None)
                        if t_idx is not None:
                            cum = 0
                            exp = dst_va
                            for j in range(t_idx, min(t_idx + 8, len(t_insns))):
                                if cum >= 5:
                                    break
                                if t_insns[j][0] != exp:
                                    break
                                cum += len(t_insns[j][2])
                                exp += len(t_insns[j][2])
                            if cum >= 5:
                                dst_nop = cum - 5
                                dst_resume_va = dst_va + cum
                                span_status = "MIN_5B_BOUNDARY" if uses_tramp else "EXPANDED_TO_5B_BOUNDARY"

                if dst_resume_va is None:
                    dst_resume_va = dst_va + 5 + (dst_nop if dst_nop is not None else np_s)

                # Update `manifest_sites` with the span-verified `target_hook_nop_pad` & `target_resume_va`!
                mrec["target_hook_nop_pad"] = dst_nop
                mrec["target_resume_va"] = f"0x{dst_resume_va:08x}"
                hook_span_updates[src_va] = {
                    "symbol": sym,
                    "kind": kind,
                    "ref_va": f"0x{src_va:08x}",
                    "target_va": f"0x{dst_va:08x}",
                    "ref_nop": np_s,
                    "target_nop": dst_nop,
                    "target_resume_va": f"0x{dst_resume_va:08x}",
                    "span_status": span_status,
                }

                # Collect all `kRet*` symbols used directly in `sym` OR inside `Trampoline_*` called by `sym`
                linked_krets = list(fn_to_krets.get(sym, []))
                for tr_nm in fn_to_tramps.get(sym, []):
                    tramp_hook_owner[tr_nm] = (src_va, dst_nop)
                    for kr2 in fn_to_krets.get(tr_nm, []):
                        if kr2 not in linked_krets:
                            linked_krets.append(kr2)

                for kr_name in linked_krets:
                    if kr_name not in kret_decls:
                        continue
                    kr_src_va, kr_line = kret_decls[kr_name]
                    if kr_src_va == src_resume_va:
                        # EXACT post-hook resume invariant: `kRet == dst_va + 5 + dst_nop`!
                        kr_dst_va = dst_resume_va
                        kr_mode = "EXACT_POST_HOOK_RESUME"
                        kr_status = "AUTO_KRET_VERIFIED"
                    else:
                        # Alternate intra-function basic-block branch target!
                        kr_dst_va, kr_note = resolver.resolve(kr_src_va)
                        if kr_dst_va is not None and cfunc is not None and cfunc[0] in func_map_r2t:
                            tfva = func_map_r2t[cfunc[0]][0]
                            t_bounds = {iva for (iva, _fo, _rw, _mn, _op) in tgt_ctx.get_insns(tfva)}
                            if kr_dst_va not in t_bounds:
                                kr_status = "EXCEPTION_KRET_MID_INSTRUCTION"
                            else:
                                kr_status = "AUTO_KRET_BRANCH_ALIGNED"
                        elif kr_dst_va is not None:
                            kr_status = "AUTO_KRET_RESOLVED"
                        else:
                            kr_status = "EXCEPTION_KRET_UNRESOLVED"
                        kr_mode = "INTRA_FUNC_BRANCH_TARGET"

                    krets_out[kr_name] = {
                        "name": kr_name,
                        "hook_symbol": sym,
                        "line": f"{cf.name}:{kr_line}",
                        "mode": kr_mode,
                        "status": kr_status,
                        "ref_va": f"0x{kr_src_va:08x}",
                        "target_va": f"0x{kr_dst_va:08x}" if kr_dst_va is not None else None,
                    }
                    # Also sync into `manifest_sites` so `--emit-draft-port` substitutes the exact `kRet*` VA!
                    kr_hex = f"0x{kr_src_va:08x}"
                    if kr_hex in manifest_sites and kr_dst_va is not None:
                        manifest_sites[kr_hex]["target_va"] = f"0x{kr_dst_va:08x}"
                        manifest_sites[kr_hex]["status"] = kr_status
                        manifest_sites[kr_hex]["note"] = f"{kr_name} ({kr_mode} for {sym})"

        # 3B. Also validate & relocate any standalone `kRet*` constants not linked to an active `WriteJmp` call!
        for kr_name, (kr_src_va, kr_line) in sorted(kret_decls.items()):
            if kr_name in krets_out:
                continue
            kr_dst_va, _kr_n = resolver.resolve(kr_src_va)
            cfunc_k = ref_ctx.find_containing_func(kr_src_va)
            if kr_dst_va is not None and cfunc_k is not None and cfunc_k[0] in func_map_r2t:
                tfva_k = func_map_r2t[cfunc_k[0]][0]
                t_bounds_k = {iva for (iva, _fo, _rw, _mn, _op) in tgt_ctx.get_insns(tfva_k)}
                kr_status = "AUTO_KRET_STANDALONE_ALIGNED" if kr_dst_va in t_bounds_k else "EXCEPTION_KRET_MID_INSTRUCTION"
            elif kr_dst_va is not None:
                kr_status = "AUTO_KRET_RESOLVED"
            else:
                kr_status = "EXCEPTION_KRET_UNRESOLVED"
            krets_out[kr_name] = {
                "name": kr_name,
                "hook_symbol": "<standalone>",
                "line": f"{cf.name}:{kr_line}",
                "mode": "STANDALONE_RESUME_TARGET",
                "status": kr_status,
                "ref_va": f"0x{kr_src_va:08x}",
                "target_va": f"0x{kr_dst_va:08x}" if kr_dst_va is not None else None,
            }
            kr_hex = f"0x{kr_src_va:08x}"
            if kr_hex in manifest_sites and kr_dst_va is not None:
                manifest_sites[kr_hex]["target_va"] = f"0x{kr_dst_va:08x}"
                manifest_sites[kr_hex]["status"] = kr_status
                manifest_sites[kr_hex]["note"] = f"{kr_name} (STANDALONE_RESUME_TARGET)"

        # 4. Validate & regenerate `Trampoline_*` stolen-prologue blocks!
        for m in CPP_TRAMPOLINE_BLOCK_RE.finditer(text):
            hdr, tr_name, body, ftr = m.group(1), m.group(2), m.group(3), m.group(4)
            used_kr = fn_to_krets.get(tr_name, [])
            kr_sym = used_kr[0] if used_kr else "kRet_UNKNOWN"
            owner = tramp_hook_owner.get(tr_name)
            if owner is None:
                continue
            src_hva, dst_nop = owner
            mrec = manifest_sites.get(f"0x{src_hva:08x}", {})
            if not mrec.get("target_va"):
                continue
            dst_hva = int(mrec["target_va"], 16)
            stolen_len = 5 + dst_nop

            cfunc_t = tgt_ctx.find_containing_func(dst_hva)
            if cfunc_t is None:
                continue
            t_insns = tgt_ctx.get_insns(cfunc_t[0])
            t_idx = next((i for i, x in enumerate(t_insns) if x[0] == dst_hva), None)
            if t_idx is None:
                continue

            stolen_asm_lines: list[str] = []
            cum = 0
            pcrel_warn = False
            for j in range(t_idx, min(t_idx + 8, len(t_insns))):
                if cum >= stolen_len:
                    break
                iva, _fo, raw_b, mn_s, op_s = t_insns[j]
                cum += len(raw_b)
                if mn_s.lower() in REL_BRANCH_MNEMS:
                    pcrel_warn = True
                stolen_asm_lines.append(f"{mn_s} {op_s}".strip())

            # Compare normalized stolen instructions against existing `Trampoline_*` `__asm` lines
            src_asm_m = re.search(r"__asm\s*\{([\s\S]*?)\}", body)
            existing_insns: list[str] = []
            if src_asm_m:
                for aln_l in _strip_cpp_comments(src_asm_m.group(1)).splitlines():
                    s_cl = aln_l.strip().rstrip(";")
                    if s_cl and not s_cl.lower().startswith("jmp"):
                        existing_insns.append(re.sub(r"\s+", " ", s_cl.lower()).replace(" ,", ","))

            norm_new = [re.sub(r"\s+", " ", x.lower()).replace(", ", ",") for x in stolen_asm_lines]
            norm_old = [x.replace(", ", ",") for x in existing_insns]
            changed = norm_new != norm_old
            regen_asm = (
                "    __asm {\n"
                + "".join(f"        {ins_l}\n" for ins_l in stolen_asm_lines)
                + f"        jmp [{kr_sym}]\n"
                + "    }"
            )
            trampolines_out[tr_name] = {
                "trampoline": tr_name,
                "hook_ref_va": f"0x{src_hva:08x}",
                "hook_target_va": f"0x{dst_hva:08x}",
                "stolen_bytes_len": stolen_len,
                "kret_symbol": kr_sym,
                "kret_target_va": krets_out.get(kr_sym, {}).get("target_va"),
                "prologue_changed": changed,
                "pcrel_hazard": pcrel_warn,
                "target_stolen_insns": stolen_asm_lines,
                "regenerated_asm_block": regen_asm,
            }

    return {
        "krets": krets_out,
        "trampolines": trampolines_out,
        "hook_span_updates": hook_span_updates,
    }


def audit_cpp_struct_offsets(
    cpp_files: list[Path],
    struct_field_diff: dict[str, Any],
) -> list[dict[str, Any]]:
    """
    Priority 4 C++ Source & Inline-ASM Struct Offset Auditor:
    Scans `*.cpp` lines for struct hex offsets (`+ 0x1AC`, `[ecx + 0x1E8]`, etc.) that shifted in `struct_field_diff.json`.
    """
    by_ref = struct_field_diff.get("by_ref_offset", {})
    if not by_ref:
        return []

    audits: list[dict[str, Any]] = []
    seen: set[tuple[str, int, int]] = set()

    for cf in cpp_files:
        cur_fn = "<module>"
        for line_no, raw_ln in enumerate(cf.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
            stripped = raw_ln.strip()
            if stripped.startswith("//"):
                continue
            m_fn = re.match(r"^(?:static\s+|__declspec\([^)]+\)\s+|inline\s+|void\s+|bool\s+|int\s+|float\s+|DWORD\s+|__fastcall\s+)+(\w+)\s*\(", stripped)
            if m_fn:
                cur_fn = m_fn.group(1)

            code_part = raw_ln.split("//", 1)[0]
            # Ignore 8-digit full VAs (`0x004.....`)
            for m in CPP_PTR_HEX_OFFSET_RE.finditer(code_part):
                hex_s = m.group(1) or m.group(2)
                if not hex_s or len(hex_s) >= 6:
                    continue
                off_val = int(hex_s, 16)
                if off_val < 0x10:
                    continue
                key_h = f"0x{off_val:x}"
                cand_shifts = by_ref.get(key_h)
                if not cand_shifts:
                    continue
                # Pick named/verified class shifts (`!= <Unmapped_Or_LocalStruct>`) first, or high-vote local shifts
                named_hits = [c for c in cand_shifts if not c["class"].startswith("<")]
                chosen = named_hits if named_hits else cand_shifts[:2]
                sig = (cf.name, line_no, off_val)
                if sig in seen:
                    continue
                seen.add(sig)
                audits.append({
                    "location": f"{cf.name}:{line_no}",
                    "enclosing_func": cur_fn,
                    "ref_offset": key_h,
                    "candidates": [
                        f"{c['class']}->{c['target_offset']} ({c['delta']})" for c in chosen[:3]
                    ],
                    "code_snippet": stripped[:110],
                })
    return audits
