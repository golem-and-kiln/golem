#!/usr/bin/env python3
"""
mod_patch_relocator.py — Layer 4 Deterministic Binary Patch & Hook Relocator
============================================================================
Bridges the gap between function-level decompilation (Layer 3) and mid-function
binary modding (`apply_patches.ps1` byte patches + `*.cpp` inline `__asm` / `WriteJmp`
detours) across sibling games, sequels, prequels, or game patches — in ~3 seconds
at ZERO LLM tokens and ZERO raw disassembly context bloat.

Inputs:
  - Reference Game Silo + Mod Source Files (`*.cpp`, `*.ps1`)
  - Target Game Silo (`blackbox/*.exe`, `ghidra_dump/`, `transfer.json`, `mod_readiness.json`)

Outputs:
  1. `<target>/decompiled/mod_relocation_manifest.json` : Machine-readable relocation table
     for every function pointer, singleton, global, IAT slot, cave, mid-function hook,
     mid-instruction operand VA, `AssertBytes` array, `nop_pad`, register diff, & struct shift.
  2. `<target>/decompiled/MOD_RELOCATION_LEDGER.md`     : Single canonical ledger (replaces
     scattered `scratch/*.md` dumps).
  3. Optional `--emit-draft-port <dir>`                 : Programmatically transforms source
     `.cpp` and `.ps1` files with all high-confidence (`AUTO_*`) VAs substituted and explicit
     `[DECOMP_ENGINE_ADAPT]` markers at genuine rewritten/register-shifted exceptions.
  4. Compact Stdout (`<= 60` lines)                     : Prints ONLY summary counts + exceptions!
"""

from __future__ import annotations

import argparse
import bisect
import collections
import difflib
import json
import math
import re
import struct
import subprocess
import sys
import time
from pathlib import Path
from typing import Any

import capstone

PIPELINE_SCRIPTS_DIR = Path(__file__).resolve().parent
GOLEM_ROOT = PIPELINE_SCRIPTS_DIR.parents[2]
GAMES_DIR = GOLEM_ROOT / "semantic"

if str(PIPELINE_SCRIPTS_DIR) not in sys.path:
    sys.path.insert(0, str(PIPELINE_SCRIPTS_DIR))

from mod_readiness_builder import (  # noqa: E402
    DISP_HEX_RE,
    HEX_ADDR_RE,
    find_va_operand_offset,
    is_pcrel_branch_or_call,
    parse_asm_file,
    parse_int_auto,
    resolve_silo_or_dump,
    va_to_file_offset,
)
from mod_payload_relocator import (  # noqa: E402
    CPP_BYTE_ARRAY_DECL_RE,
    CPP_TRAMPOLINE_BLOCK_RE,
    DeepPayloadRelocator,
    UniversalVAResolver,
    audit_cpp_struct_offsets,
    iter_ps1_array_calls,
    parse_hex_byte_list,
    replace_ps1_array_calls,
    validate_and_relocate_cpp_hooks,
)

MNEM_CANON = {
    "jz": "je", "jnz": "jne", "jna": "jbe", "jnbe": "ja",
    "jnb": "jae", "jnae": "jb", "jng": "jle", "jnle": "jg",
    "jnl": "jge", "jnge": "jl", "jc": "jb", "jnc": "jae",
    "jpe": "jp", "jpo": "jnp", "retn": "ret",
    "setz": "sete", "setnz": "setne", "setnb": "setae", "setnae": "setb",
    "cmovz": "cmove", "cmovnz": "cmovne", "cmovnb": "cmovae", "cmovnae": "cmovb",
}
JCC_SET = {
    "je", "jne", "ja", "jae", "jb", "jbe", "jg", "jge", "jl", "jle", "js", "jns", "jo", "jno", "jp", "jnp",
}
GP_REGS = ("eax", "ecx", "edx", "ebx", "esi", "edi")

CPP_WRITE_JMP_RE = re.compile(
    r"\b(WriteJmp|WriteCall)\s*\(\s*0x([0-9a-fA-F]{6,8})\s*,\s*([^,]+?)\s*,\s*(\d+)\s*\)"
)
CPP_WRITE_RAW_RE = re.compile(
    r"\bWriteRawBytes\s*\(\s*0x([0-9a-fA-F]{6,8})\s*,\s*([^,]+?)\s*,\s*(\d+)\s*\)"
)
CPP_FN_CONST_RE = re.compile(
    r"\bstatic\s+const\s+(\w+)\s+(\w+)\s*=\s*\([^)]+\)\s*0x([0-9a-fA-F]{6,8})\s*;"
)
CPP_VOID_CONST_RE = re.compile(
    r"\bstatic\s+void\s*\*\s*const\s+(\w+)\s*=\s*\(\s*void\s*\*\s*\)\s*0x([0-9a-fA-F]{6,8})\s*;"
)
PS1_ASSERT_RE = re.compile(
    r"\bAssertBytes\s+0x([0-9a-fA-F]{6,8})\s+@\(([^)]*)\)"
)
PS1_WRITE_INLINE_RE = re.compile(
    r"\bWriteBytes\s+0x([0-9a-fA-F]{6,8})\s+([^\r\n]+)"
)
HEX8_STRICT_RE = re.compile(r"\b0x([0-9a-fA-F]{8})\b")


def canon_mnem(m: str) -> str:
    ml = m.lower()
    return MNEM_CANON.get(ml, ml)


def extract_gp_regs(op_str: str) -> list[str]:
    ol = op_str.lower()
    return [r for r in GP_REGS if re.search(rf"\b{r}\b", ol)]


def ensure_mod_readiness(dump_dir: Path, bin_path: Path | None) -> dict[str, Any]:
    mr_path = dump_dir / "macro" / "mod_readiness.json"
    caves_path = dump_dir / "macro" / "safe_caves.json"
    if mr_path.exists():
        loaded = json.loads(mr_path.read_text(encoding="utf-8"))
        if "writable_section_boundaries" in loaded.get("safe_caves", {}):
            if not caves_path.exists():
                caves_path.write_text(json.dumps(loaded["safe_caves"], indent=2), encoding="utf-8")
            return loaded

    from mod_readiness_builder import build_mod_readiness, write_mod_readiness_markdown

    data = build_mod_readiness(dump_dir, bin_path)
    mr_path.parent.mkdir(parents=True, exist_ok=True)
    mr_path.write_text(json.dumps(data, indent=2), encoding="utf-8")
    caves_path.write_text(json.dumps(data["safe_caves"], indent=2), encoding="utf-8")
    write_mod_readiness_markdown(dump_dir / "macro" / "MOD_READINESS_ATLAS.md", data, dump_dir)
    return data


def ensure_transfer_data(ref_dump: Path, tgt_dump: Path, transfer_path: Path | None) -> dict[str, Any]:
    decompiled_dir = tgt_dump.parent
    sfd_out = decompiled_dir / "struct_field_diff.json"
    if transfer_path and transfer_path.exists():
        data = json.loads(transfer_path.read_text(encoding="utf-8"))
        if "func_va_map_r2t" in data and "global_va_map_r2t" in data and "struct_field_diff" in data:
            if not sfd_out.exists():
                sfd_out.write_text(json.dumps(data["struct_field_diff"], indent=2), encoding="utf-8")
            return data

    # Check standard transfer JSON locations in target decompiled/ folder
    for cand in sorted(decompiled_dir.glob("*transfer*.json")):
        try:
            d = json.loads(cand.read_text(encoding="utf-8"))
            if "func_va_map_r2t" in d and "global_va_map_r2t" in d and "struct_field_diff" in d:
                if not sfd_out.exists():
                    sfd_out.write_text(json.dumps(d["struct_field_diff"], indent=2), encoding="utf-8")
                return d
        except Exception:
            pass

    # Compute fresh via cross_binary_transfer with full `func_va_map_r2t` + `global_va_map_r2t` + `struct_offset_deltas`
    out_p = transfer_path or (decompiled_dir / "cross_binary_transfer.json")
    rep_p = decompiled_dir / "CROSS_BINARY_TRANSFER_REPORT.md"
    subprocess.run(
        [
            sys.executable,
            str(PIPELINE_SCRIPTS_DIR / "cross_binary_transfer.py"),
            str(ref_dump),
            str(tgt_dump),
            "-o",
            str(out_p),
            "--report",
            str(rep_p),
        ],
        check=True,
        stdout=subprocess.DEVNULL,
    )
    return json.loads(out_p.read_text(encoding="utf-8"))


class SiloContext:
    def __init__(self, dump_dir: Path, bin_path: Path | None) -> None:
        self.dump_dir = dump_dir
        self.bin_path = bin_path
        self.file_bytes = bin_path.read_bytes() if (bin_path and bin_path.exists()) else b""
        self.mr = ensure_mod_readiness(dump_dir, bin_path)
        self.image_base = parse_int_auto(self.mr["meta"]["image_base"])
        self.sections = self.mr["pe_sections"]
        sym_path = dump_dir / "macro" / "symbols.json"
        self.symbols = json.loads(sym_path.read_text(encoding="utf-8")) if sym_path.exists() else {}
        self.sym_funcs = {parse_int_auto(k): v for k, v in self.symbols.get("functions", {}).items()}
        self.singletons = {parse_int_auto(k): v for k, v in self.symbols.get("singletons", {}).items()}

        fidx = json.loads((dump_dir / "functions_index.json").read_text(encoding="utf-8"))
        fn_list = fidx if isinstance(fidx, list) else fidx.get("functions", [])
        self.funcs: dict[int, tuple[int, str]] = {}
        for it in fn_list:
            va = parse_int_auto(it["address"])
            sz = int(it.get("size", 0))
            nm = self.sym_funcs.get(va, it.get("name", f"FUN_{va:08x}"))
            self.funcs[va] = (sz, nm)
        self.sorted_fvas = sorted(self.funcs.keys())

        self.iat_by_va: dict[int, tuple[str, str]] = {}
        self.iat_by_key: dict[tuple[str, str], int] = {}
        self.iat_by_func_only: dict[str, int] = {}
        for _k, v in self.mr.get("iat_slots", {}).items():
            iva = parse_int_auto(v["iat_va"])
            dll_l = v["dll"].lower()
            fn_n = v["func"]
            self.iat_by_va[iva] = (dll_l, fn_n)
            self.iat_by_key[(dll_l, fn_n)] = iva
            self.iat_by_func_only.setdefault(fn_n, iva)

        self.num_by_va: dict[int, dict[str, Any]] = {
            parse_int_auto(c["rdata_va"]): c for c in self.mr.get("numeric_constants", [])
        }
        self._asm_cache: dict[int, list[tuple[int, int | None, bytes, str, str]]] = {}
        self._asm_paths: dict[int, Path] = {}
        disasm_dir = dump_dir / "disasm"
        if disasm_dir.exists():
            for p in disasm_dir.glob("*.asm"):
                try:
                    self._asm_paths[int(p.stem.rsplit("_", 1)[-1], 16)] = p
                except ValueError:
                    pass

    def find_containing_func(self, va: int) -> tuple[int, int, str] | None:
        idx = bisect.bisect_right(self.sorted_fvas, va) - 1
        if idx < 0:
            return None
        fva = self.sorted_fvas[idx]
        fsz, fnm = self.funcs[fva]
        if fva <= va < fva + max(fsz, 1):
            return fva, fsz, fnm
        return None

    def get_insns(self, fva: int) -> list[tuple[int, int | None, bytes, str, str]]:
        if fva not in self._asm_cache:
            p = self._asm_paths.get(fva)
            self._asm_cache[fva] = parse_asm_file(p) if p else []
        return self._asm_cache[fva]

    def read_va_bytes(self, va: int, length: int) -> bytes | None:
        fo = va_to_file_offset(va, self.image_base, self.sections)
        if fo is None or fo < 0 or fo + length > len(self.file_bytes):
            return None
        return self.file_bytes[fo : fo + length]

    def section_for_va(self, va: int) -> dict[str, Any] | None:
        for s in self.sections:
            v0 = parse_int_auto(s["va_start"])
            v1 = max(parse_int_auto(s["va_end_virtual"]), parse_int_auto(s["va_end_raw"]))
            if v0 <= va < v1:
                return s
        return None


def parse_mod_sources(cpp_files: list[Path], ps1_files: list[Path], min_va: int, max_va: int) -> dict[int, dict[str, Any]]:
    sites: dict[int, dict[str, Any]] = {}

    def touch(va: int, role: str, src_file: Path, line_no: int, label: str = "", extra: dict[str, Any] | None = None) -> None:
        if not (min_va <= va <= max_va):
            return
        rec = sites.get(va)
        if rec is None:
            rec = {
                "ref_va": va,
                "roles": [],
                "labels": [],
                "locations": [],
                "hook_nop_pad": None,
                "hook_target_expr": None,
                "raw_write_len": None,
                "assert_expected": None,
                "ps1_write_no_assert": False,
            }
            sites[va] = rec
        if role not in rec["roles"]:
            rec["roles"].append(role)
        if label and label not in rec["labels"]:
            rec["labels"].append(label)
        loc_s = f"{src_file.name}:{line_no}"
        if len(rec["locations"]) < 6 and loc_s not in rec["locations"]:
            rec["locations"].append(loc_s)
        if extra:
            for k, v in extra.items():
                if v is not None and rec.get(k) is None:
                    rec[k] = v

    for cf in cpp_files:
        lines = cf.read_text(encoding="utf-8", errors="replace").splitlines()
        for idx, line in enumerate(lines, 1):
            stripped = line.strip()
            if stripped.startswith("//"):
                continue
            code_part = line.split("//", 1)[0]

            for m in CPP_FN_CONST_RE.finditer(code_part):
                touch(int(m.group(3), 16), "CPP_FN_PTR", cf, idx, label=m.group(2))
            for m in CPP_VOID_CONST_RE.finditer(code_part):
                touch(int(m.group(2), 16), "CPP_GLOBAL_PTR", cf, idx, label=m.group(1))
            for m in CPP_WRITE_JMP_RE.finditer(code_part):
                kind = "HOOK_JMP" if m.group(1) == "WriteJmp" else "HOOK_CALL"
                va = int(m.group(2), 16)
                tgt_expr = m.group(3).strip()
                npad = int(m.group(4))
                touch(va, kind, cf, idx, label=tgt_expr, extra={"hook_nop_pad": npad, "hook_target_expr": tgt_expr})
                for hm in HEX8_STRICT_RE.finditer(tgt_expr):
                    touch(int(hm.group(1), 16), "JMP_TARGET_VA", cf, idx, label=f"target_of_0x{va:08x}")
            for m in CPP_WRITE_RAW_RE.finditer(code_part):
                va = int(m.group(1), 16)
                wlen = int(m.group(3))
                touch(va, "CPP_RAW_WRITE", cf, idx, label=m.group(2).strip(), extra={"raw_write_len": wlen})
            for m in HEX8_STRICT_RE.finditer(code_part):
                va = int(m.group(1), 16)
                if va not in sites or not any(loc.endswith(f":{idx}") for loc in sites[va]["locations"]):
                    touch(va, "CPP_INLINE_VA", cf, idx)

    asserted_ps1_vas: set[int] = set()
    ps1_writes: list[tuple[int, Path, int]] = []
    for pf in ps1_files:
        full_ptxt = pf.read_text(encoding="utf-8", errors="replace")
        for s_pos, _e_pos, _cmd_n, va_a, body_a in iter_ps1_array_calls(full_ptxt, cmd_filter="AssertBytes"):
            ln_a = full_ptxt.count("\n", 0, s_pos) + 1
            raw_list = parse_hex_byte_list(body_a, is_ps1=True)
            if raw_list:
                asserted_ps1_vas.add(va_a)
                touch(va_a, "PS1_ASSERT", pf, ln_a, extra={"assert_expected": raw_list})

        lines = full_ptxt.splitlines()
        for idx, line in enumerate(lines, 1):
            stripped = line.strip()
            if stripped.startswith("#"):
                continue
            code_part = line.split("#", 1)[0]
            for m in PS1_WRITE_INLINE_RE.finditer(code_part):
                va = int(m.group(1), 16)
                ps1_writes.append((va, pf, idx))
                touch(va, "PS1_WRITE", pf, idx)
            for m in HEX8_STRICT_RE.finditer(code_part):
                va = int(m.group(1), 16)
                if va not in sites or not any(loc.endswith(f":{idx}") for loc in sites[va]["locations"]):
                    touch(va, "PS1_INLINE_VA", pf, idx)

    for va, _pf, _idx in ps1_writes:
        # Check if neither `va` nor `va - 4..va` had an AssertBytes guard
        if not any((va - d) in asserted_ps1_vas for d in range(0, 8)):
            sites[va]["ps1_write_no_assert"] = True

    return sites


def compute_site_hook_info(insns: list[tuple[int, int | None, bytes, str, str]], idx: int) -> dict[str, Any]:
    start_va = insns[idx][0]
    cum = 0
    expected = start_va
    stolen_b = bytearray()
    stolen_s: list[str] = []
    pcrel = False
    for j in range(idx, min(idx + 8, len(insns))):
        if cum >= 5:
            break
        va, _fo, raw, mnem, ops = insns[j]
        if va != expected:
            return {"hookable_5b": False}
        cum += len(raw)
        expected = va + len(raw)
        stolen_b.extend(raw)
        stolen_s.append(f"{mnem} {ops}".strip())
        if is_pcrel_branch_or_call(raw, mnem):
            pcrel = True
    if cum < 5:
        return {"hookable_5b": False}
    return {
        "hookable_5b": True,
        "patch_len": cum,
        "nop_pad": cum - 5,
        "assert_bytes": " ".join(f"{b:02X}" for b in stolen_b),
        "stolen_insns": "; ".join(stolen_s),
        "pcrel_in_stolen": pcrel,
        "resume_va": f"0x{start_va + cum:08x}",
    }


def align_mid_function_site(
    ref_va: int,
    ref_fva: int,
    tgt_fva: int,
    ref_ctx: SiloContext,
    tgt_ctx: SiloContext,
    func_map_r2t: dict[int, tuple[int, str, float]],
    glob_map_r2t: dict[int, int],
    struct_delta_lookup: set[tuple[int, int]],
) -> dict[str, Any]:
    r_insns = ref_ctx.get_insns(ref_fva)
    t_insns = tgt_ctx.get_insns(tgt_fva)
    if not r_insns or not t_insns:
        return {"status": "EXCEPTION_NO_DISASM", "confidence": 0.0, "tgt_va": None}

    r_idx = None
    for i, (iva, _fo, raw, _mn, _op) in enumerate(r_insns):
        if iva <= ref_va < iva + max(len(raw), 1):
            r_idx = i
            break
    if r_idx is None:
        return {"status": "EXCEPTION_INSN_NOT_FOUND", "confidence": 0.0, "tgt_va": None}

    r_iva, _rfo, r_raw, r_mnem, r_ops = r_insns[r_idx]
    intra_off = ref_va - r_iva
    r_cm = canon_mnem(r_mnem)

    # Check if every instruction mnemonic & length matches 1-to-1 across the entire function!
    same_len_and_mnems = (
        len(r_insns) == len(t_insns)
        and all(
            canon_mnem(r_insns[k][3]) == canon_mnem(t_insns[k][3]) and len(r_insns[k][2]) == len(t_insns[k][2])
            for k in range(len(r_insns))
        )
    )
    same_mnem_seq = (
        len(r_insns) == len(t_insns)
        and all(canon_mnem(r_insns[k][3]) == canon_mnem(t_insns[k][3]) for k in range(len(r_insns)))
    )

    best_t_idx: int | None = None
    best_conf: float = 0.0
    match_method = ""

    if same_len_and_mnems:
        best_t_idx = r_idx
        best_conf = 1.00
        match_method = "exact_1to1_insns"
    elif same_mnem_seq:
        best_t_idx = r_idx
        best_conf = 0.97
        match_method = "skeleton_1to1_insns"
    else:
        # Build SequenceMatcher anchor map + score candidate instructions in `t_insns`
        r_mseq = [canon_mnem(x[3]) for x in r_insns]
        t_mseq = [canon_mnem(x[3]) for x in t_insns]
        sm_map: dict[int, int] = {}
        if len(r_mseq) <= 1200 and len(t_mseq) <= 1200:
            sm = difflib.SequenceMatcher(None, r_mseq, t_mseq, autojunk=False)
            for blk in sm.get_matching_blocks():
                if blk.size >= 2:
                    for k in range(blk.size):
                        sm_map[blk.a + k] = blk.b + k

        def insn_similarity(ri: int, ti: int) -> float:
            _riva, _rfo2, rraw2, rmn2, rops2 = r_insns[ri]
            _tiva, _tfo2, traw2, tmn2, tops2 = t_insns[ti]
            rcm2, tcm2 = canon_mnem(rmn2), canon_mnem(tmn2)
            if rcm2 != tcm2:
                if rcm2 in JCC_SET and tcm2 in JCC_SET:
                    s = 0.5
                elif {rcm2, tcm2} == {"mov", "lea"}:
                    s = 0.85
                else:
                    return 0.0
            else:
                s = 1.5

            if len(rraw2) == len(traw2) and rraw2[0:1] == traw2[0:1]:
                s += 0.6

            # Check CALL target correspondence
            if rcm2 == "call":
                r_hexs = [int(x, 16) for x in HEX_ADDR_RE.findall(rops2)]
                t_hexs = [int(x, 16) for x in HEX_ADDR_RE.findall(tops2)]
                if r_hexs and t_hexs:
                    rh, th = r_hexs[0], t_hexs[0]
                    if rh in func_map_r2t and func_map_r2t[rh][0] == th:
                        s += 4.5
                    elif rh in ref_ctx.iat_by_va and th in tgt_ctx.iat_by_va and ref_ctx.iat_by_va[rh] == tgt_ctx.iat_by_va[th]:
                        s += 4.5
                    else:
                        s -= 1.5

            # Check global / `.rdata` float literal correspondence
            for rh_s in HEX_ADDR_RE.findall(rops2):
                rh = int(rh_s, 16)
                if rh in glob_map_r2t:
                    expected_th = glob_map_r2t[rh]
                    if any(int(th_s, 16) == expected_th for th_s in HEX_ADDR_RE.findall(tops2)):
                        s += 3.5
                elif rh in ref_ctx.num_by_va:
                    rval = float(ref_ctx.num_by_va[rh]["value"])
                    for th_s in HEX_ADDR_RE.findall(tops2):
                        th = int(th_s, 16)
                        if th in tgt_ctx.num_by_va and abs(float(tgt_ctx.num_by_va[th]["value"]) - rval) <= 1e-5:
                            s += 3.5

            # Check struct displacement correspondence (identical or verified shifted delta!)
            r_disps = [int(m.group(3), 16) for m in DISP_HEX_RE.finditer(rops2.lower()) if m.group(1) not in ("ebp", "esp")]
            t_disps = [int(m.group(3), 16) for m in DISP_HEX_RE.finditer(tops2.lower()) if m.group(1) not in ("ebp", "esp")]
            if r_disps and t_disps:
                if r_disps[0] == t_disps[0]:
                    s += 2.2
                elif (r_disps[0], t_disps[0]) in struct_delta_lookup:
                    s += 2.2
            return max(0.0, s)

        scored_cands: list[tuple[float, int]] = []
        rel_r = r_idx / float(max(len(r_insns), 1))
        for ti in range(len(t_insns)):
            center_sim = insn_similarity(r_idx, ti)
            if center_sim <= 0.0:
                continue
            win_score = center_sim * 2.0
            if sm_map.get(r_idx) == ti:
                win_score += 4.0
            for delta in (-5, -4, -3, -2, -1, 1, 2, 3, 4, 5):
                rj = r_idx + delta
                tj = ti + delta
                if 0 <= rj < len(r_insns) and 0 <= tj < len(t_insns):
                    w = 1.0 / (1.0 + 0.25 * abs(delta))
                    win_score += w * insn_similarity(rj, tj)
            rel_t = ti / float(max(len(t_insns), 1))
            pos_bonus = max(0.0, 1.5 * (1.0 - 2.5 * abs(rel_r - rel_t)))
            win_score += pos_bonus
            scored_cands.append((win_score, ti))

        if not scored_cands:
            return {
                "status": "EXCEPTION_REWRITTEN",
                "confidence": 0.0,
                "tgt_va": None,
                "ref_insn": f"0x{r_iva:08x}: {r_mnem} {r_ops}",
            }

        scored_cands.sort(reverse=True)
        top_score, best_t_idx = scored_cands[0]
        second_score = scored_cands[1][0] if len(scored_cands) > 1 else 0.0
        margin_pen = 0.08 if (second_score > 0 and (top_score - second_score) < 1.5 and sm_map.get(r_idx) != best_t_idx) else 0.0
        raw_conf = min(0.95, top_score / 18.0) - margin_pen
        best_conf = round(max(0.10, raw_conf), 2)
        match_method = "sm_anchor+window" if sm_map.get(r_idx) == best_t_idx else "window_align"

    assert best_t_idx is not None
    t_iva, _tfo, t_raw, t_mnem, t_ops = t_insns[best_t_idx]

    # Compute exact target VA (preserving mid-instruction 4-byte VA/imm operand offset if `intra_off > 0`!)
    tgt_va = t_iva
    if intra_off > 0:
        if len(t_raw) == len(r_raw):
            tgt_va = t_iva + intra_off
        else:
            # Locate the 4-byte VA operand in `t_raw`
            t_hexs = [int(x, 16) for x in HEX_ADDR_RE.findall(t_ops)]
            if t_hexs:
                dpos = find_va_operand_offset(t_raw, t_hexs[0])
                tgt_va = t_iva + (dpos if dpos is not None else intra_off)
            else:
                tgt_va = t_iva + min(intra_off, max(len(t_raw) - 1, 0))

    r_regs = extract_gp_regs(r_ops)
    t_regs = extract_gp_regs(t_ops)
    reg_changed = r_regs != t_regs

    r_disps = [f"{m.group(1)}+0x{int(m.group(3), 16):x}" for m in DISP_HEX_RE.finditer(r_ops.lower()) if m.group(1) not in ("ebp", "esp")]
    t_disps = [f"{m.group(1)}+0x{int(m.group(3), 16):x}" for m in DISP_HEX_RE.finditer(t_ops.lower()) if m.group(1) not in ("ebp", "esp")]
    disp_changed = [x.split("+")[1] for x in r_disps] != [x.split("+")[1] for x in t_disps]

    r_hook = compute_site_hook_info(r_insns, r_idx) if intra_off == 0 else {}
    t_hook = compute_site_hook_info(t_insns, best_t_idx) if intra_off == 0 else {}

    return {
        "status": "AUTO_MID_FUNC" if best_conf >= 0.85 else ("REVIEW_LOW_CONF" if best_conf >= 0.65 else "EXCEPTION_REWRITTEN"),
        "confidence": best_conf,
        "match_method": match_method,
        "tgt_va": tgt_va,
        "tgt_insn_va": t_iva,
        "intra_insn_offset": intra_off,
        "ref_insn": f"{r_mnem} {r_ops}".strip(),
        "tgt_insn": f"{t_mnem} {t_ops}".strip(),
        "ref_bytes": " ".join(f"{b:02X}" for b in r_raw),
        "tgt_bytes": " ".join(f"{b:02X}" for b in t_raw),
        "reg_changed": reg_changed,
        "ref_regs": r_regs,
        "tgt_regs": t_regs,
        "disp_changed": disp_changed,
        "ref_disps": r_disps,
        "tgt_disps": t_disps,
        "ref_hook": r_hook,
        "tgt_hook": t_hook,
    }


def emit_draft_ported_files(
    out_dir: Path,
    cpp_files: list[Path],
    ps1_files: list[Path],
    manifest_sites: dict[str, dict[str, Any]],
    ps1_payload_map: dict[tuple[str, int], dict[str, Any]] | None = None,
    cpp_array_map: dict[str, dict[str, Any]] | None = None,
    cpp_raw_len_map: dict[tuple[int, str], int] | None = None,
    trampoline_map: dict[str, dict[str, Any]] | None = None,
) -> list[Path]:
    out_dir.mkdir(parents=True, exist_ok=True)
    written: list[Path] = []
    ps1_payload_map = ps1_payload_map or {}
    cpp_array_map = cpp_array_map or {}
    cpp_raw_len_map = cpp_raw_len_map or {}
    trampoline_map = trampoline_map or {}

    # Build safe 8-hex replacement map (`AUTO_*` sites + `REVIEW_*` sites with high-confidence VA + warning comment)
    va_sub_map: dict[int, tuple[int, str | None]] = {}
    nop_sub_map: dict[int, int] = {}
    assert_sub_map: dict[int, list[int]] = {}

    for k_hex, rec in manifest_sites.items():
        rva = parse_int_auto(k_hex)
        tva_hex = rec.get("target_va")
        st = rec.get("status", "")
        if not tva_hex:
            va_sub_map[rva] = (rva, f"UNRESOLVED {st}: {rec.get('note', '')}")
            continue
        tva = parse_int_auto(tva_hex)
        warn = None
        if st.startswith(("REVIEW_", "EXCEPTION_")):
            warn = f"{st}: {rec.get('note', '')}"
        va_sub_map[rva] = (tva, warn)
        if rec.get("target_hook_nop_pad") is not None:
            nop_sub_map[rva] = int(rec["target_hook_nop_pad"])
        if rec.get("target_assert_bytes_list"):
            assert_sub_map[rva] = list(rec["target_assert_bytes_list"])

    def transform_line(line: str, is_ps1: bool) -> str:
        stripped = line.strip()
        comment_tok = "#" if is_ps1 else "//"
        if stripped.startswith(comment_tok):
            return line

        warnings: list[str] = []

        if not is_ps1:
            def repl_jmp(m: re.Match[str]) -> str:
                fn_k, hex_v, tgt_e, old_pad = m.group(1), m.group(2), m.group(3), int(m.group(4))
                rva = int(hex_v, 16)
                new_pad = nop_sub_map.get(rva, old_pad)
                if new_pad != old_pad:
                    warnings.append(f"nop_pad {old_pad}->{new_pad}")
                return f"{fn_k}(0x{rva:08X}, {tgt_e}, {new_pad})"

            def repl_raw_write(m: re.Match[str]) -> str:
                hex_v, arr_expr, old_len = m.group(1), m.group(2).strip(), int(m.group(3))
                rva = int(hex_v, 16)
                new_len = cpp_raw_len_map.get((rva, arr_expr), old_len)
                if new_len != old_len:
                    warnings.append(f"raw_len {old_len}->{new_len}")
                return f"WriteRawBytes(0x{rva:08X}, {arr_expr}, {new_len})"

            line = CPP_WRITE_JMP_RE.sub(repl_jmp, line)
            line = CPP_WRITE_RAW_RE.sub(repl_raw_write, line)

        # Substitute all 8-digit VAs in code portion (leave trailing comments untouched or annotated)
        parts = line.split(comment_tok, 1)
        code_p = parts[0]
        comm_p = (comment_tok + parts[1]) if len(parts) > 1 else ""

        def repl_va(m: re.Match[str]) -> str:
            orig_s = m.group(1)
            rva = int(orig_s, 16)
            if rva not in va_sub_map:
                return m.group(0)
            tva, warn = va_sub_map[rva]
            if warn and warn not in warnings:
                warnings.append(f"0x{rva:08X}: {warn}")
            fmt = f"0x{tva:08X}" if orig_s.isupper() or orig_s != orig_s.lower() else f"0x{tva:08x}"
            return fmt

        new_code = HEX8_STRICT_RE.sub(repl_va, code_p)
        out_line = new_code + comm_p
        if warnings:
            out_line += f" {comment_tok} [DECOMP_ENGINE_ADAPT] " + " | ".join(warnings)
        return out_line

    for cf in cpp_files:
        dst = out_dir / f"ported_{cf.name}"
        full_cpp = cf.read_text(encoding="utf-8", errors="replace")

        # 1. Rewrite deep-relocated C++ `const BYTE kName[...] = { ... };` arrays
        def _repl_cpp_arr(m: re.Match[str]) -> str:
            prefix, arr_name, old_sz_s, _body, suffix = m.group(1), m.group(2), m.group(3), m.group(4), m.group(5)
            rec_a = cpp_array_map.get(arr_name)
            if not rec_a or not rec_a.get("relocated_bytes"):
                return m.group(0)
            b_list = rec_a["relocated_bytes"]
            new_prefix = re.sub(rf"\b{re.escape(arr_name)}\s*\[\s*\d*\s*\]", f"{arr_name}[{len(b_list)}]", prefix) if old_sz_s else prefix
            rows = [", ".join(f"0x{b:02X}" for b in b_list[i : i + 12]) for i in range(0, len(b_list), 12)]
            body_fmt = "\n        " + ",\n        ".join(rows) + "\n    "
            tag = (
                f" // [DECOMP_ENGINE_ADAPT] {'; '.join(rec_a['unresolved'])}"
                if rec_a.get("unresolved")
                else (f" // [DECOMP_ENGINE_PAYLOAD] {'; '.join(rec_a['notes'][:3])}" if rec_a.get("notes") else "")
            )
            return f"{new_prefix}{body_fmt}{suffix}{tag}"

        full_cpp = CPP_BYTE_ARRAY_DECL_RE.sub(_repl_cpp_arr, full_cpp)

        # 2. Rewrite changed `Trampoline_*` `__asm` stolen-prologue blocks
        def _repl_tramp(m: re.Match[str]) -> str:
            hdr, tr_name, _body, ftr = m.group(1), m.group(2), m.group(3), m.group(4)
            trec = trampoline_map.get(tr_name)
            if not trec or not trec.get("prologue_changed"):
                return m.group(0)
            return f"{hdr}\n{trec['regenerated_asm_block']} // [DECOMP_ENGINE_TRAMPOLINE_REGEN]{ftr}"

        full_cpp = CPP_TRAMPOLINE_BLOCK_RE.sub(_repl_tramp, full_cpp)

        out_lines = [transform_line(ln, is_ps1=False) for ln in full_cpp.splitlines()]
        dst.write_text("\n".join(out_lines) + "\n", encoding="utf-8")
        written.append(dst)

    for pf in ps1_files:
        dst = out_dir / f"ported_{pf.name}"
        full_ps1 = pf.read_text(encoding="utf-8", errors="replace")

        # Rewrite `AssertBytes 0xVA @(...)` & deep-relocated `WriteBytes 0xVA @(...)` blocks BEFORE line-level VA substitution!
        # Keep `0xREF_VA` on the header so `transform_line` maps it to `0xTGT_VA` cleanly.
        def _repl_ps1_ab(_s_pos: int, rva: int, body_s: str) -> str | None:
            if rva not in assert_sub_map:
                return None
            b_list = assert_sub_map[rva]
            if "\n" not in body_s and len(b_list) <= 16:
                arr_s = ", ".join(f"0x{b:02X}" for b in b_list)
                return f"AssertBytes 0x{rva:08X} @({arr_s})"
            rows = [", ".join(f"0x{b:02X}" for b in b_list[i : i + 12]) for i in range(0, len(b_list), 12)]
            return f"AssertBytes 0x{rva:08X} @(\n    " + ",\n    ".join(rows) + "\n)"

        full_ps1 = replace_ps1_array_calls(full_ps1, "AssertBytes", _repl_ps1_ab)

        occ_counter: dict[int, int] = collections.defaultdict(int)

        def _repl_ps1_wb(_s_pos: int, rva: int, body_s: str) -> str | None:
            occ_idx = occ_counter[rva]
            occ_counter[rva] += 1
            prec = ps1_payload_map.get((f"{pf.name}#occ{occ_idx}", rva))
            if not prec or not prec.get("relocated_bytes"):
                return None
            b_list = prec["relocated_bytes"]
            is_multiline = "\n" in body_s
            note_tail = ""
            if prec.get("unresolved"):
                note_tail = f" # [DECOMP_ENGINE_ADAPT] UNRESOLVED INNER OPERAND: {'; '.join(prec['unresolved'])}"
            elif prec.get("notes"):
                note_tail = f" # [DECOMP_ENGINE_PAYLOAD] {'; '.join(prec['notes'][:3])}"
            if not is_multiline and len(b_list) <= 16:
                arr_s = ", ".join(f"0x{b:02X}" for b in b_list)
                return f"WriteBytes 0x{rva:08X} @({arr_s}){note_tail}"
            rows = [", ".join(f"0x{b:02X}" for b in b_list[i : i + 12]) for i in range(0, len(b_list), 12)]
            arr_ml = "\n    " + ",\n    ".join(rows) + "\n"
            return f"WriteBytes 0x{rva:08X} @({arr_ml}){note_tail}"

        full_ps1 = replace_ps1_array_calls(full_ps1, "WriteBytes", _repl_ps1_wb)
        out_lines = [transform_line(ln, is_ps1=True) for ln in full_ps1.splitlines()]
        dst.write_text("\n".join(out_lines) + "\n", encoding="utf-8")
        written.append(dst)

    return written


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Layer 4 Deterministic Binary Mod Patch & Hook Relocator (Zero-ASM-Bloat Handoff)."
    )
    parser.add_argument("--ref-silo", required=True, type=str, help="Reference Game Silo title/folder or ghidra_dump")
    parser.add_argument("--target-silo", required=True, type=str, help="Target Game Silo title/folder or ghidra_dump")
    parser.add_argument("--cpp", nargs="*", type=Path, default=[], help="Source C++ hook file(s) (auto-discovered from ref verified_hooks_and_patches/ if omitted)")
    parser.add_argument("--ps1", nargs="*", type=Path, default=[], help="Source PowerShell patch script(s) (auto-discovered if omitted)")
    parser.add_argument("--transfer", type=Path, default=None, help="Optional transfer.json path")
    parser.add_argument("-o", "--manifest", type=Path, default=None, help="Output relocation manifest JSON path")
    parser.add_argument("--ledger", type=Path, default=None, help="Output single canonical Markdown ledger path")
    parser.add_argument("--emit-draft-port", type=Path, default=None, help="Optional directory to emit mechanically relocated draft .cpp/.ps1 files")
    args = parser.parse_args()

    t0 = time.time()
    ref_dump, ref_bin = resolve_silo_or_dump(args.ref_silo, None)
    tgt_dump, tgt_bin = resolve_silo_or_dump(args.target_silo, None)

    cpp_files = [p.resolve() for p in args.cpp if p.exists()]
    ps1_files = [p.resolve() for p in args.ps1 if p.exists()]
    if not cpp_files and not ps1_files:
        hooks_dir = ref_dump.parent / "verified_hooks_and_patches"
        if hooks_dir.exists():
            cpp_files = sorted(hooks_dir.glob("*.cpp"))
            ps1_files = sorted(hooks_dir.glob("*.ps1"))
    if not cpp_files and not ps1_files:
        print("[ERROR] No --cpp or --ps1 mod files provided or found in verified_hooks_and_patches/.", file=sys.stderr)
        return 1

    ref_ctx = SiloContext(ref_dump, ref_bin)
    tgt_ctx = SiloContext(tgt_dump, tgt_bin)
    transfer = ensure_transfer_data(ref_dump, tgt_dump, args.transfer)

    func_map_r2t: dict[int, tuple[int, str, float]] = {
        parse_int_auto(k): (parse_int_auto(v[0]), str(v[1]), float(v[2]))
        for k, v in transfer.get("func_va_map_r2t", {}).items()
    }
    glob_map_r2t: dict[int, int] = {
        parse_int_auto(k): parse_int_auto(v)
        for k, v in transfer.get("global_va_map_r2t", {}).items()
    }
    for k, v in transfer.get("globals", {}).items():
        # Reverse-match named globals between ref and tgt
        pass

    struct_deltas = transfer.get("struct_offset_deltas", [])
    struct_delta_lookup: set[tuple[int, int]] = set()
    singleton_field_delta: dict[tuple[str, int], int] = {}
    for sd in struct_deltas:
        ro = parse_int_auto(sd["ref_offset"])
        to = parse_int_auto(sd["target_offset"])
        struct_delta_lookup.add((ro, to))
        singleton_field_delta[(sd["class"], ro)] = to - ro

    # Build singleton range map for interior singleton member resolution (`SingletonBase + off`)
    ref_sing_ranges: list[tuple[int, int, str, int]] = []
    tgt_sing_by_name: dict[str, int] = {}
    for t_hex, sinfo in transfer.get("singletons", {}).items():
        if isinstance(sinfo, dict) and sinfo.get("name"):
            tgt_sing_by_name[sinfo["name"]] = parse_int_auto(t_hex)
    for t_va, sinfo in tgt_ctx.singletons.items():
        if isinstance(sinfo, dict) and sinfo.get("name"):
            tgt_sing_by_name.setdefault(sinfo["name"], t_va)
    for r_va, sinfo in ref_ctx.singletons.items():
        if isinstance(sinfo, dict) and sinfo.get("name"):
            sname = sinfo["name"]
            sz = int(sinfo.get("size", 0x100))
            if sname in tgt_sing_by_name:
                ref_sing_ranges.append((r_va, r_va + max(sz, 16), sname, tgt_sing_by_name[sname]))
    ref_sing_ranges.sort()

    # Identify `.text` cave base in target with `.text` Tail-Slack Overflow Guard (Priority 3)!
    ref_text_sec = next((s for s in ref_ctx.sections if s["executable"]), None)
    tgt_caves = tgt_ctx.mr["safe_caves"]

    max_ref_va = max(
        [parse_int_auto(s["va_end_virtual"]) for s in ref_ctx.sections] + [0x09FFFFFF]
    )
    sites = parse_mod_sources(cpp_files, ps1_files, ref_ctx.image_base + 0x1000, max_ref_va)

    # Detect contiguous `.text` tail slack cave anchor in `sites` (after last Ghidra-indexed function or >= VirtualSize)
    ref_slack_vas: list[int] = []
    last_ref_func_end = (
        ref_ctx.sorted_fvas[-1] + max(ref_ctx.funcs[ref_ctx.sorted_fvas[-1]][0], 1)
        if ref_ctx.sorted_fvas
        else 0
    )
    if ref_text_sec:
        ref_v_end = parse_int_auto(ref_text_sec["va_end_virtual"])
        ref_r_end = parse_int_auto(ref_text_sec["va_end_raw"])
        slack_threshold = min(ref_v_end, last_ref_func_end) if last_ref_func_end > 0 else ref_v_end
        ref_slack_vas = sorted(va for va in sites.keys() if slack_threshold <= va < ref_r_end)
    ref_slack_min = ref_slack_vas[0] if ref_slack_vas else None
    ref_cave_span_needed = (ref_slack_vas[-1] - ref_slack_vas[0] + 64) if ref_slack_vas else 64

    tgt_slack_base: int | None = None
    cave_strategy_note = "none"
    raw_slack_cands = [c for c in tgt_caves.get("code_caves_raw_slack", []) if int(c["size_bytes"]) >= ref_cave_span_needed]
    ready_cands = [c for c in tgt_caves.get("code_caves_ready", []) if int(c["size_bytes"]) >= ref_cave_span_needed]
    dialog_cands = [c for c in tgt_caves.get("reclaimable_dialog_caves", []) if int(c["size_bytes"]) >= ref_cave_span_needed]
    rec_mod_sec = tgt_caves.get("recommended_mod_section", {})

    if raw_slack_cands:
        tgt_slack_base = parse_int_auto(raw_slack_cands[0]["va_start"])
        cave_strategy_note = f".text raw slack @ 0x{tgt_slack_base:08x} ({raw_slack_cands[0]['size_bytes']}B >= {ref_cave_span_needed}B needed)"
    elif ready_cands:
        tgt_slack_base = parse_int_auto(ready_cands[0]["va_start"])
        cave_strategy_note = f".text ready cave @ 0x{tgt_slack_base:08x} ({ready_cands[0]['size_bytes']}B)"
    elif dialog_cands:
        # Automatic `.text` tail-slack overflow fallback -> dead/bypassed startup dialog `.text`!
        tgt_slack_base = parse_int_auto(dialog_cands[0]["va_start"])
        cave_strategy_note = (
            f"TAIL-SLACK OVERFLOW FALLBACK -> reclaimable dialog {dialog_cands[0]['func_name']} @ 0x{tgt_slack_base:08x} "
            f"({dialog_cands[0]['size_bytes']}B; stub caller dialog first, or use .mod section @ {rec_mod_sec.get('next_section_va')})"
        )
    elif rec_mod_sec.get("can_append_section") and rec_mod_sec.get("next_section_va"):
        tgt_slack_base = parse_int_auto(rec_mod_sec["next_section_va"])
        cave_strategy_note = f"APPENDED .mod SECTION @ 0x{tgt_slack_base:08x} (run mod_readiness_builder.py --add-mod-section)"

    tgt_bss_base: int | None = (
        parse_int_auto(tgt_caves["bss_caves_runtime"][0]["va_start"])
        if tgt_caves["bss_caves_runtime"]
        else None
    )
    bss_bump = 0

    # Pre-load target `.text` raw slice + Capstone decoder for unindexed `.text` callback/thunk matching
    md32 = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_32)
    tgt_text_sec = next((s for s in tgt_ctx.sections if s["executable"]), None)
    tgt_text_va0 = parse_int_auto(tgt_text_sec["va_start"]) if tgt_text_sec else 0
    tgt_text_roff = int(tgt_text_sec["raw_offset"], 16) if tgt_text_sec else 0
    tgt_text_rsize = int(tgt_text_sec["raw_size"]) if tgt_text_sec else 0
    tgt_text_bytes = tgt_ctx.file_bytes[tgt_text_roff : tgt_text_roff + tgt_text_rsize] if tgt_text_sec else b""

    def match_unindexed_text_va(r_va: int) -> tuple[int | None, str]:
        """Match unindexed `.text` code (e.g. DialogProc callbacks, D3DX thunks) via masked x86 bytecode regex."""
        r_slice = ref_ctx.read_va_bytes(r_va, 28)
        if not r_slice or len(r_slice) < 10 or not tgt_text_bytes:
            return None, ""
        # Check if `r_slice` is pure 0xCC / 0x00 padding (meaning custom mod cave in `.text`, NOT vanilla code!)
        if all(b in (0xCC, 0x00, 0x90) for b in r_slice[:12]):
            return None, "PADDING_CAVE"
        pat_parts: list[bytes] = []
        tot_b = 0
        for ins in md32.disasm(r_slice, r_va):
            ib = bytes(ins.bytes)
            if not ib:
                break
            b0 = ib[0]
            if b0 in (0xE8, 0xE9) and len(ib) == 5:
                pat_parts.append(re.escape(bytes([b0])) + b"....")
            elif len(ib) == 6 and b0 == 0x0F and 0x80 <= ib[1] <= 0x8F:
                pat_parts.append(re.escape(ib[:2]) + b"....")
            elif len(ib) >= 5 and "0x" in ins.op_str:
                buf_p = re.escape(ib[:1]) + b".".join(b"" for _ in range(0))
                # Mask 4-byte high VA immediates/displacements while keeping opcode & reg/modrm
                m_hexes = [int(x, 16) for x in HEX_ADDR_RE.findall(ins.op_str) if ref_ctx.image_base <= int(x, 16) <= max_ref_va]
                if m_hexes:
                    le = struct.pack("<I", m_hexes[0] & 0xFFFFFFFF)
                    pos = ib.find(le, 1)
                    if pos != -1:
                        pat_parts.append(re.escape(ib[:pos]) + b"...." + re.escape(ib[pos + 4 :]))
                    else:
                        pat_parts.append(re.escape(ib))
                else:
                    pat_parts.append(re.escape(ib))
            else:
                pat_parts.append(re.escape(ib))
            tot_b += len(ib)
            if tot_b >= 14:
                break
        if tot_b < 8:
            return None, ""
        rx = re.compile(b"".join(pat_parts), re.DOTALL)
        hits = [m.start() for m in rx.finditer(tgt_text_bytes)]
        if len(hits) == 1:
            return tgt_text_va0 + hits[0], f"Unique masked .text signature ({tot_b}B)"
        if len(hits) > 1:
            # Pick hit closest in RVA to `r_va - ref_image_base`
            r_rva_rel = r_va - parse_int_auto(ref_text_sec["va_start"]) if ref_text_sec else 0
            hits.sort(key=lambda off: abs(off - r_rva_rel))
            if abs(hits[0] - r_rva_rel) < 0x4000 and (len(hits) == 1 or abs(hits[1] - r_rva_rel) > abs(hits[0] - r_rva_rel) * 2):
                return tgt_text_va0 + hits[0], f"Nearest masked .text signature ({tot_b}B, {len(hits)} cands)"
        return None, ""

    manifest_sites: dict[str, dict[str, Any]] = {}
    counts: collections.Counter[str] = collections.Counter()
    exceptions_list: list[dict[str, Any]] = []

    for ref_va in sorted(sites.keys()):
        srec = sites[ref_va]
        roles = srec["roles"]
        labels = srec["labels"]
        locs = srec["locations"]
        out: dict[str, Any] = {
            "ref_va": f"0x{ref_va:08x}",
            "roles": roles,
            "labels": labels,
            "locations": locs,
            "category": None,
            "status": None,
            "confidence": 0.0,
            "target_va": None,
            "note": "",
        }

        # 1. IAT Slot?
        if ref_va in ref_ctx.iat_by_va:
            dll_l, fn_n = ref_ctx.iat_by_va[ref_va]
            t_iat = tgt_ctx.iat_by_key.get((dll_l, fn_n)) or tgt_ctx.iat_by_func_only.get(fn_n)
            out["category"] = "IAT_IMPORT_SLOT"
            if t_iat is not None:
                out["status"] = "AUTO_IAT"
                out["confidence"] = 1.0
                out["target_va"] = f"0x{t_iat:08x}"
                out["note"] = f"{dll_l}!{fn_n}"
            else:
                out["status"] = "EXCEPTION_MISSING_IAT"
                out["note"] = f"Import {dll_l}!{fn_n} not present in target IAT"

        # 2. Custom `.text` Raw-Slack Code/Data Cave (`>= .text VirtualSize`)?
        elif ref_slack_min is not None and ref_va in ref_slack_vas and tgt_slack_base is not None:
            rel_off = ref_va - ref_slack_min
            t_va = tgt_slack_base + rel_off
            out["category"] = "CUSTOM_CODE_CAVE"
            out["status"] = "AUTO_CAVE_PACKED"
            out["confidence"] = 0.99
            out["target_va"] = f"0x{t_va:08x}"
            out["note"] = f"Relocated cave (+0x{rel_off:x} from cave base 0x{tgt_slack_base:08x}; ensure target .text VirtualSize covers cave)"

        # 3. Exact Function Entry VA?
        elif ref_va in ref_ctx.funcs:
            _fsz, fnm = ref_ctx.funcs[ref_va]
            out["category"] = "FUNCTION_ENTRY"
            if ref_va in func_map_r2t:
                t_fva, pass_tag, f_conf = func_map_r2t[ref_va]
                out["target_va"] = f"0x{t_fva:08x}"
                out["confidence"] = f_conf
                out["note"] = f"{fnm} ({pass_tag})"
                if any(r in ("HOOK_JMP", "HOOK_CALL") for r in roles):
                    t_fc = tgt_ctx.mr["function_contracts"].get(f"0x{t_fva:08x}", {})
                    t_eh = t_fc.get("entry_hook", {})
                    if t_eh.get("hookable_5b"):
                        t_npad = int(t_eh["nop_pad"])
                        out["target_hook_nop_pad"] = t_npad
                        out["target_assert_bytes"] = t_eh["assert_bytes"]
                        if srec["hook_nop_pad"] is not None and srec["hook_nop_pad"] != t_npad:
                            out["status"] = "AUTO_ENTRY_NOP_ADJUSTED"
                            out["note"] += f" | nop_pad {srec['hook_nop_pad']} -> {t_npad}"
                        elif t_eh.get("pcrel_in_stolen"):
                            out["status"] = "REVIEW_PCREL_PROLOGUE"
                            out["note"] += " | PC-relative insn in first 5B!"
                        else:
                            out["status"] = "AUTO_FUNC_ENTRY"
                    else:
                        out["status"] = "REVIEW_TINY_ENTRY"
                        out["note"] += " | Target function < 5B!"
                elif srec["assert_expected"]:
                    tb = tgt_ctx.read_va_bytes(t_fva, len(srec["assert_expected"]))
                    if tb is not None:
                        out["target_assert_bytes_list"] = list(tb)
                        out["target_assert_bytes"] = " ".join(f"{b:02X}" for b in tb)
                    out["status"] = "AUTO_FUNC_ENTRY"
                else:
                    out["status"] = "AUTO_FUNC_ENTRY"
            else:
                out["status"] = "EXCEPTION_UNMATCHED_FUNC"
                out["note"] = f"Function {fnm} (0x{ref_va:08x}) has no direct match in target binary (rewritten/removed)"

        # 4. Inside a Function (`Mid-Function Hook / Patch / Jump Target / Custom Cave-In-Bypassed-Dialog`)?
        elif ref_ctx.find_containing_func(ref_va) is not None:
            ref_fva, _rfsz, rfnm = ref_ctx.find_containing_func(ref_va)  # type: ignore[misc]
            out["category"] = "MID_FUNCTION_SITE"
            out["containing_func"] = f"{rfnm}@0x{ref_fva:08x}"
            if ref_fva not in func_map_r2t:
                out["status"] = "EXCEPTION_UNMATCHED_FUNC"
                out["note"] = f"Containing function {rfnm} (0x{ref_fva:08x}) was rewritten or removed in target"
            else:
                t_fva, pass_tag, _fconf = func_map_r2t[ref_fva]
                out["target_containing_func"] = f"0x{t_fva:08x}"
                # Check if this VA was a custom unasserted shellcode cave written inside a bypassed dialog (e.g. `0x00402CC7` / `0x004031C0`)
                if srec["ps1_write_no_assert"] and pass_tag == "Pass1_ExactRelocASM":
                    t_va = t_fva + (ref_va - ref_fva)
                    out["status"] = "AUTO_EXACT_FUNC"
                    out["confidence"] = 1.0
                    out["target_va"] = f"0x{t_va:08x}"
                    out["note"] = f"In identical function {rfnm} (+0x{ref_va - ref_fva:x})"
                else:
                    aln = align_mid_function_site(
                        ref_va=ref_va,
                        ref_fva=ref_fva,
                        tgt_fva=t_fva,
                        ref_ctx=ref_ctx,
                        tgt_ctx=tgt_ctx,
                        func_map_r2t=func_map_r2t,
                        glob_map_r2t=glob_map_r2t,
                        struct_delta_lookup=struct_delta_lookup,
                    )
                    out["confidence"] = aln.get("confidence", 0.0)
                    t_va_i = aln.get("tgt_va")
                    if t_va_i is not None:
                        out["target_va"] = f"0x{t_va_i:08x}"
                        out["ref_insn"] = aln.get("ref_insn")
                        out["tgt_insn"] = aln.get("tgt_insn")
                        st_a = aln["status"]
                        notes_p = [f"{rfnm} ({aln.get('match_method')}, conf={out['confidence']})"]

                        if any(r in ("HOOK_JMP", "HOOK_CALL") for r in roles):
                            thk = aln.get("tgt_hook", {})
                            if thk.get("hookable_5b"):
                                out["target_hook_nop_pad"] = thk["nop_pad"]
                                out["target_assert_bytes"] = thk["assert_bytes"]
                                out["target_resume_va"] = thk["resume_va"]
                                if srec["hook_nop_pad"] is not None and srec["hook_nop_pad"] != thk["nop_pad"]:
                                    notes_p.append(f"nop_pad {srec['hook_nop_pad']}->{thk['nop_pad']}")
                                if thk.get("pcrel_in_stolen"):
                                    notes_p.append("pcrel_in_stolen=True")
                            if aln.get("reg_changed"):
                                st_a = "REVIEW_REG_CHANGED"
                                notes_p.append(f"REGS {aln.get('ref_regs')} -> {aln.get('tgt_regs')} (update inline __asm!)")
                            if aln.get("disp_changed"):
                                st_a = "REVIEW_STRUCT_OFFSET_CHANGED" if st_a.startswith("AUTO_") else st_a
                                notes_p.append(f"DISP {aln.get('ref_disps')} -> {aln.get('tgt_disps')}")

                        if srec["assert_expected"]:
                            tb = tgt_ctx.read_va_bytes(t_va_i, len(srec["assert_expected"]))
                            if tb is not None:
                                out["target_assert_bytes_list"] = list(tb)
                                out["target_assert_bytes"] = " ".join(f"{b:02X}" for b in tb)

                        out["status"] = st_a
                        out["note"] = " | ".join(notes_p)
                    else:
                        out["status"] = aln["status"]
                        out["note"] = f"Could not align {aln.get('ref_insn', hex(ref_va))} inside {rfnm}@0x{t_fva:08x}"

        # 5. Global / Singleton / `.rdata` Constant / `.bss` Cave?
        else:
            out["category"] = "DATA_OR_GLOBAL"
            if ref_va in glob_map_r2t:
                t_gva = glob_map_r2t[ref_va]
                out["status"] = "AUTO_GLOBAL_VOTED"
                out["confidence"] = 0.99
                out["target_va"] = f"0x{t_gva:08x}"
                out["note"] = "Relocated via matched-function VA operand voting"
            else:
                # Check Singleton interior `[r_base, r_end)`
                sing_hit = None
                for rb, re_v, sname, tb in ref_sing_ranges:
                    if rb <= ref_va < re_v:
                        sing_hit = (rb, sname, tb)
                        break
                if sing_hit is not None:
                    rb, sname, tb = sing_hit
                    off = ref_va - rb
                    delta = singleton_field_delta.get((sname, off), 0)
                    t_gva = tb + off + delta
                    out["status"] = "AUTO_SINGLETON_MEMBER" if delta == 0 else "AUTO_SINGLETON_SHIFTED"
                    out["confidence"] = 0.94
                    out["target_va"] = f"0x{t_gva:08x}"
                    out["note"] = f"{sname}+0x{off:x}" + (f" (shifted {'+' if delta>0 else '-'}0x{abs(delta):x})" if delta else "")
                elif ref_va in ref_ctx.num_by_va:
                    r_num = ref_ctx.num_by_va[ref_va]
                    r_val = float(r_num["value"])
                    r_typ = r_num["type"]
                    cands_n = [
                        (abs(float(c["value"]) - r_val), parse_int_auto(c["rdata_va"]))
                        for c in tgt_ctx.mr.get("numeric_constants", [])
                        if c["type"] == r_typ and abs(float(c["value"]) - r_val) <= 1e-6
                    ]
                    if cands_n:
                        cands_n.sort()
                        out["status"] = "AUTO_RDATA_CONST"
                        out["confidence"] = 0.92
                        out["target_va"] = f"0x{cands_n[0][1]:08x}"
                        out["note"] = f"{r_typ}={r_val}"
                    else:
                        out["status"] = "REVIEW_UNMAPPED_CONST"
                        out["note"] = f"No identical {r_typ}={r_val} found in target .rdata"
                else:
                    sec = ref_ctx.section_for_va(ref_va)
                    if sec and sec["writable"] and ref_va >= parse_int_auto(sec["va_end_raw"]) and tgt_bss_base is not None:
                        # Unreferenced `.bss` scratch slot (or unmapped global)
                        if srec["ps1_write_no_assert"] or "PS1_INLINE_VA" in roles:
                            t_bva = tgt_bss_base + bss_bump
                            bss_bump += 16
                            out["status"] = "AUTO_BSS_CAVE"
                            out["confidence"] = 0.90
                            out["target_va"] = f"0x{t_bva:08x}"
                            out["note"] = "Allocated clean runtime .bss slot (verify if engine global vs custom mod scratch)"
                        else:
                            out["status"] = "REVIEW_UNMAPPED_GLOBAL"
                            out["note"] = f"Unmatched .bss/.data VA in {sec['name']}"
                    else:
                        # Check if string literal in `.rdata` matches a string literal in `strings_xrefs.json`
                        r_bytes_s = ref_ctx.read_va_bytes(ref_va, 64)
                        matched_str_va = None
                        if r_bytes_s and b"\x00" in r_bytes_s:
                            s_lit = r_bytes_s.split(b"\x00", 1)[0].decode("ascii", errors="ignore")
                            if len(s_lit) >= 3 and s_lit.isprintable():
                                needle = s_lit.encode("ascii") + b"\x00"
                                pos_f = tgt_ctx.file_bytes.find(needle)
                                if pos_f != -1:
                                    # Convert file offset back to VA in target
                                    for ts in tgt_ctx.sections:
                                        tro = int(ts["raw_offset"], 16)
                                        trs = int(ts["raw_size"])
                                        if tro <= pos_f < tro + trs:
                                            matched_str_va = parse_int_auto(ts["va_start"]) + (pos_f - tro)
                                            out["note"] = f'String "{s_lit[:32]}"'
                                            break
                        if matched_str_va is not None:
                            out["status"] = "AUTO_STRING_LITERAL"
                            out["confidence"] = 0.98
                            out["target_va"] = f"0x{matched_str_va:08x}"
                        elif sec and sec["executable"]:
                            # Unindexed `.text` address (either unindexed callback/thunk OR custom shellcode in dead dialog/padding)
                            sig_va, sig_note = match_unindexed_text_va(ref_va)
                            if sig_va is not None:
                                out["category"] = "UNINDEXED_TEXT_CODE"
                                out["status"] = "AUTO_TEXT_SIG"
                                out["confidence"] = 0.94
                                out["target_va"] = f"0x{sig_va:08x}"
                                out["note"] = sig_note
                                if srec["assert_expected"]:
                                    tb = tgt_ctx.read_va_bytes(sig_va, len(srec["assert_expected"]))
                                    if tb is not None:
                                        out["target_assert_bytes_list"] = list(tb)
                                        out["target_assert_bytes"] = " ".join(f"{b:02X}" for b in tb)
                            elif (sig_note == "PADDING_CAVE" or srec["ps1_write_no_assert"]) and tgt_slack_base is not None:
                                out["category"] = "CUSTOM_CODE_CAVE"
                                out["status"] = "REVIEW_CUSTOM_SHELLCODE_CAVE"
                                out["confidence"] = 0.88
                                out["target_va"] = f"0x{tgt_slack_base + 0x180 + bss_bump:08x}"
                                bss_bump += 32
                                out["note"] = "Custom mod shellcode/cave inside unindexed .text; place contiguously in target safe cave"
                            else:
                                out["status"] = "REVIEW_UNINDEXED_TEXT"
                                out["note"] = "Unindexed .text address (custom shellcode interior or rewritten callback)"
                        elif ref_va < ref_ctx.sorted_fvas[0] and tgt_slack_base is not None:
                            # Pre-entry `.text` dead-padding slot
                            t_bva = tgt_slack_base + 0x200 + bss_bump
                            bss_bump += 16
                            out["status"] = "REVIEW_TEXT_PAD_CAVE"
                            out["confidence"] = 0.85
                            out["target_va"] = f"0x{t_bva:08x}"
                            out["note"] = "Pre-code padding cave -> redirected to target safe cave"
                        else:
                            out["status"] = "REVIEW_UNMAPPED_GLOBAL"
                            out["note"] = "Unmatched address; inspect caller function in ledger"

        counts[out["status"]] += 1
        manifest_sites[f"0x{ref_va:08x}"] = out
        if not out["status"].startswith("AUTO_"):
            exceptions_list.append(out)

    # =========================================================================
    # PASS 2: Deep Inner-Payload Relocation, Span Drift, Hook/kRet/Trampoline & Struct Diffs!
    # =========================================================================
    def _bound_align(r_va: int, r_fva: int, t_fva: int) -> dict[str, Any]:
        return align_mid_function_site(
            ref_va=r_va,
            ref_fva=r_fva,
            tgt_fva=t_fva,
            ref_ctx=ref_ctx,
            tgt_ctx=tgt_ctx,
            func_map_r2t=func_map_r2t,
            glob_map_r2t=glob_map_r2t,
            struct_delta_lookup=struct_delta_lookup,
        )

    resolver = UniversalVAResolver(
        ref_ctx=ref_ctx,
        tgt_ctx=tgt_ctx,
        manifest_sites=manifest_sites,
        func_map_r2t=func_map_r2t,
        glob_map_r2t=glob_map_r2t,
        ref_sing_ranges=ref_sing_ranges,
        singleton_field_delta=singleton_field_delta,
        align_fn=_bound_align,
        max_ref_va=max_ref_va,
        unindexed_text_fn=match_unindexed_text_va,
    )
    deep_reloc = DeepPayloadRelocator(
        ref_ctx=ref_ctx,
        tgt_ctx=tgt_ctx,
        resolver=resolver,
        func_map_r2t=func_map_r2t,
        align_fn=_bound_align,
        canon_mnem_fn=canon_mnem,
    )

    # 2A. Priority 5: Validate & relocate C++ `WriteJmp`/`WriteCall` `nopCount`, `kRet*`, and `Trampoline_*` stubs!
    cpp_hook_validation = validate_and_relocate_cpp_hooks(
        cpp_files=cpp_files,
        ref_ctx=ref_ctx,
        tgt_ctx=tgt_ctx,
        manifest_sites=manifest_sites,
        func_map_r2t=func_map_r2t,
        align_fn=_bound_align,
        resolver=resolver,
    )

    # 2B. Priority 1 & 2: Deep-relocate every PowerShell `WriteBytes 0xVA @(...)` block & adjust span/AssertBytes!
    ps1_payload_records: list[dict[str, Any]] = []
    ps1_payload_by_occ: dict[Any, dict[str, Any]] = {}
    deep_payload_ok = 0
    deep_payload_unresolved = 0

    for pf in ps1_files:
        p_text = pf.read_text(encoding="utf-8", errors="replace")
        occ_cnt: dict[int, int] = collections.defaultdict(int)
        for s_pos, _e_pos, _cmd_w, src_va, body_w in iter_ps1_array_calls(p_text, cmd_filter="WriteBytes"):
            occ_i = occ_cnt[src_va]
            occ_cnt[src_va] += 1
            line_no = p_text.count("\n", 0, s_pos) + 1
            raw_b_list = parse_hex_byte_list(body_w, is_ps1=True)
            if not raw_b_list:
                continue

            mrec = manifest_sites.get(f"0x{src_va:08x}")
            if not mrec or not mrec.get("target_va"):
                continue
            dst_va = int(mrec["target_va"], 16)
            # Determine if `src_va` is a mid-instruction operand site (`intra_insn_offset > 0`)
            intra_off = 0
            cfunc = ref_ctx.find_containing_func(src_va)
            if cfunc is not None:
                for iva, _fo, r_ins_b, _mn, _op in ref_ctx.get_insns(cfunc[0]):
                    if iva <= src_va < iva + max(len(r_ins_b), 1):
                        intra_off = src_va - iva
                        break

            res_p = deep_reloc.relocate_payload(src_va, dst_va, raw_b_list, intra_insn_offset=intra_off)
            reloc_bytes = res_p["bytes"]
            # If span length changed (`len(reloc_bytes) != len(raw_b_list)`) and `AssertBytes` was guarding `src_va`, update `target_assert_bytes_list`!
            if len(reloc_bytes) != len(raw_b_list) and mrec.get("target_assert_bytes_list") and len(mrec["target_assert_bytes_list"]) == len(raw_b_list):
                tb_adj = tgt_ctx.read_va_bytes(dst_va, len(reloc_bytes))
                if tb_adj is not None:
                    mrec["target_assert_bytes_list"] = list(tb_adj)
                    mrec["target_assert_bytes"] = " ".join(f"{b:02X}" for b in tb_adj)

            prec_item = {
                "location": f"{pf.name}:{line_no}",
                "ref_va": f"0x{src_va:08x}",
                "target_va": f"0x{dst_va:08x}",
                "src_len": len(raw_b_list),
                "dst_len": len(reloc_bytes),
                "status": res_p["status"],
                "relocated_bytes": reloc_bytes,
                "relocated_hex": " ".join(f"{b:02X}" for b in reloc_bytes),
                "notes": res_p["notes"],
                "unresolved": res_p["unresolved"],
            }
            ps1_payload_records.append(prec_item)
            ps1_payload_by_occ[(pf.name, s_pos)] = prec_item
            ps1_payload_by_occ[(f"{pf.name}#occ{occ_i}", src_va)] = prec_item

            if res_p["unresolved"]:
                deep_payload_unresolved += 1
                mrec["status"] = "EXCEPTION_UNRESOLVED_INNER_OPERAND"
                mrec["note"] = (mrec.get("note", "") + " | INNER: " + "; ".join(res_p["unresolved"])).strip(" |")
            else:
                deep_payload_ok += 1

    # 2C. Deep-relocate C++ `static const BYTE kName[...] = { ... };` + `WriteRawBytes(0xVA, kName, len)`!
    cpp_array_map: dict[str, dict[str, Any]] = {}
    cpp_raw_len_map: dict[tuple[int, str], int] = {}
    for cf in cpp_files:
        c_text = cf.read_text(encoding="utf-8", errors="replace")
        decl_bytes: dict[str, list[int]] = {}
        for m in CPP_BYTE_ARRAY_DECL_RE.finditer(c_text):
            arr_nm = m.group(2)
            b_vals = parse_hex_byte_list(m.group(4), is_ps1=False)
            if b_vals:
                decl_bytes[arr_nm] = b_vals

        for ln_no, raw_ln in enumerate(c_text.splitlines(), 1):
            if raw_ln.strip().startswith("//"):
                continue
            for m in CPP_WRITE_RAW_RE.finditer(raw_ln.split("//", 1)[0]):
                src_va = int(m.group(1), 16)
                arr_expr = m.group(2).strip()
                w_len = int(m.group(3))
                arr_nm = arr_expr.lstrip("&").strip()
                if arr_nm not in decl_bytes or len(decl_bytes[arr_nm]) < 2:
                    continue
                mrec = manifest_sites.get(f"0x{src_va:08x}")
                if not mrec or not mrec.get("target_va"):
                    continue
                dst_va = int(mrec["target_va"], 16)
                res_c = deep_reloc.relocate_payload(src_va, dst_va, decl_bytes[arr_nm][:w_len], intra_insn_offset=0)
                rel_b = res_c["bytes"]
                cpp_raw_len_map[(src_va, arr_expr)] = len(rel_b)
                cpp_array_map[arr_nm] = {
                    "array_name": arr_nm,
                    "location": f"{cf.name}:{ln_no}",
                    "ref_va": f"0x{src_va:08x}",
                    "target_va": f"0x{dst_va:08x}",
                    "src_len": w_len,
                    "dst_len": len(rel_b),
                    "status": res_c["status"],
                    "relocated_bytes": rel_b,
                    "relocated_hex": " ".join(f"{b:02X}" for b in rel_b),
                    "notes": res_c["notes"],
                    "unresolved": res_c["unresolved"],
                }
                if res_c["unresolved"]:
                    deep_payload_unresolved += 1
                    mrec["status"] = "EXCEPTION_UNRESOLVED_INNER_OPERAND"
                    mrec["note"] = (mrec.get("note", "") + " | INNER: " + "; ".join(res_c["unresolved"])).strip(" |")
                else:
                    deep_payload_ok += 1

    # 2D. Priority 4: Audit C++ & inline-ASM struct field offsets against `struct_field_diff.json`!
    struct_field_diff = transfer.get("struct_field_diff", {})
    cpp_struct_audits = audit_cpp_struct_offsets(cpp_files, struct_field_diff)

    # Recompute final `counts` & `exceptions_list` after Pass 2 (`kRet*` promotions + inner-operand exceptions)
    counts.clear()
    exceptions_list.clear()
    for _k_hex, rec_s in manifest_sites.items():
        counts[rec_s["status"]] += 1
        if not rec_s["status"].startswith("AUTO_"):
            exceptions_list.append(rec_s)

    auto_total = sum(v for k, v in counts.items() if k.startswith("AUTO_"))
    review_total = sum(v for k, v in counts.items() if k.startswith("REVIEW_"))
    exc_total = sum(v for k, v in counts.items() if k.startswith("EXCEPTION_"))
    total_sites = len(manifest_sites)
    elapsed = round(time.time() - t0, 2)

    decompiled_dir = tgt_dump.parent
    manifest_path = args.manifest or (decompiled_dir / "mod_relocation_manifest.json")
    ledger_path = args.ledger or (decompiled_dir / "MOD_RELOCATION_LEDGER.md")

    payload = {
        "meta": {
            "ref_binary": ref_bin.name if ref_bin else None,
            "target_binary": tgt_bin.name if tgt_bin else None,
            "source_files": [p.name for p in (cpp_files + ps1_files)],
            "total_unique_vas": total_sites,
            "auto_relocated": auto_total,
            "auto_pct": round(auto_total / max(total_sites, 1) * 100.0, 1),
            "review_adapt_count": review_total,
            "rewritten_exception_count": exc_total,
            "struct_offset_deltas_count": len(struct_deltas),
            "cpp_struct_offset_hazard_lines": len(cpp_struct_audits),
            "deep_payloads_relocated_ok": deep_payload_ok,
            "deep_payloads_unresolved": deep_payload_unresolved,
            "krets_validated": len(cpp_hook_validation["krets"]),
            "trampolines_validated": len(cpp_hook_validation["trampolines"]),
            "cave_allocation_strategy": cave_strategy_note,
            "status_breakdown": dict(counts),
            "elapsed_seconds": elapsed,
        },
        "target_safe_caves": tgt_ctx.mr["safe_caves"],
        "struct_offset_deltas": struct_deltas,
        "cpp_hook_validations": cpp_hook_validation,
        "ps1_payload_relocations": ps1_payload_records,
        "cpp_byte_array_relocations": cpp_array_map,
        "cpp_struct_offset_audits": cpp_struct_audits,
        "sites": manifest_sites,
    }
    manifest_path.parent.mkdir(parents=True, exist_ok=True)
    manifest_path.write_text(json.dumps(payload, indent=2), encoding="utf-8")

    # Write single canonical Markdown ledger (compact, structured — replaces scattered `scratch/*.md`!)
    md_lines = [
        f"# Canonical Mod Relocation Ledger (`{tgt_bin.name if tgt_bin else tgt_dump.name}`)",
        "",
        f"- **Source Mod Files:** {', '.join(f'`{p.name}`' for p in (cpp_files + ps1_files))}",
        f"- **Total Hardcoded VAs & Patch/Hook Sites Analyzed:** **`{total_sites}`** *(resolved in `{elapsed}s`, 0 LLM tokens)*",
        f"- **Auto-Relocated (`AUTO_*`):** **`{auto_total} / {total_sites}` (`{payload['meta']['auto_pct']}%`)**",
        f"- **Deep Inner-Payload Byte Arrays Relocated (`WriteBytes` + `const BYTE[]`):** **`{deep_payload_ok}` OK / `{deep_payload_unresolved}` Unresolved**",
        f"- **C++ `kRet*` & `Trampoline_*` Validated:** **`{len(cpp_hook_validation['krets'])}` `kRet*` constants, `{len(cpp_hook_validation['trampolines'])}` `Trampoline_*` prologues**",
        f"- **Target Cave Allocation Strategy:** `{cave_strategy_note}`",
        f"- **Register / Offset Adaptation Needed (`REVIEW_*`):** **`{review_total}`**",
        f"- **Developer-Rewritten / Missing Exceptions (`EXCEPTION_*`):** **`{exc_total}`**",
        f"- **Cross-Build Shifted Struct Fields Detected:** **`{len(struct_deltas)}`** (`struct_field_diff.json`; `{len(cpp_struct_audits)}` C++ lines flagged)",
        "",
        "## 1. Actionable Exceptions & Adaptation Sites (`REVIEW_*` + `EXCEPTION_*`)",
        "",
        "| Ref VA | Target VA | Status | Roles | Source Loc | Details / Adaptation Required |",
        "| :---: | :---: | :--- | :--- | :--- | :--- |",
    ]
    for ex in exceptions_list:
        md_lines.append(
            f"| `{ex['ref_va']}` | `{ex.get('target_va') or 'NONE'}` | **`{ex['status']}`** | "
            f"`{','.join(ex['roles'][:2])}` | `{ex['locations'][0] if ex['locations'] else ''}` | {ex['note']} |"
        )

    md_lines.extend([
        "",
        "## 2. Auto-Relocated Hook & Entry Summary (`HOOK_JMP` / `HOOK_CALL` / `CPP_FN_PTR`)",
        "",
        "| Ref VA | Target VA | Status | `nop_pad` | Roles / Symbol | Details |",
        "| :---: | :---: | :--- | :---: | :--- | :--- |",
    ])
    for _k, rec in manifest_sites.items():
        if rec["status"].startswith("AUTO_") and any(
            r in ("HOOK_JMP", "HOOK_CALL", "CPP_FN_PTR", "CPP_GLOBAL_PTR") for r in rec["roles"]
        ):
            lbl = rec["labels"][0] if rec["labels"] else ",".join(rec["roles"][:2])
            np_s = str(rec["target_hook_nop_pad"]) if rec.get("target_hook_nop_pad") is not None else "-"
            md_lines.append(
                f"| `{rec['ref_va']}` | **`{rec['target_va']}`** | `{rec['status']}` | `{np_s}` | `{lbl[:38]}` | {rec['note']} |"
            )

    if cpp_struct_audits:
        md_lines.extend([
            "",
            "## 3. Cross-Build Struct Field Offset Hazards (`struct_field_diff.json`)",
            "",
            "| Source Location | Function | Ref Offset | Shifted Class Candidates | Snippet |",
            "| :--- | :--- | :---: | :--- | :--- |",
        ])
        for aud in cpp_struct_audits[:80]:
            sn = aud.get("code_snippet", "").replace("|", "\\|")
            cands = ", ".join(aud.get("candidates", []))
            md_lines.append(
                f"| `{aud['location']}` | `{aud.get('enclosing_func', '')}` | `{aud['ref_offset']}` | "
                f"`{cands}` | `{sn}` |"
            )

    ledger_path.write_text("\n".join(md_lines) + "\n", encoding="utf-8")

    ported_files: list[Path] = []
    if args.emit_draft_port:
        ported_files = emit_draft_ported_files(
            args.emit_draft_port,
            cpp_files,
            ps1_files,
            manifest_sites,
            ps1_payload_map=ps1_payload_by_occ,
            cpp_array_map=cpp_array_map,
            cpp_raw_len_map=cpp_raw_len_map,
            trampoline_map=cpp_hook_validation["trampolines"],
        )

    # STRICT <= 60 LINES STDOUT SUMMARY (Zero Context Bloat!)
    print("=" * 78)
    print(f"[ModPatchRelocator] {ref_bin.name if ref_bin else 'Ref'} -> {tgt_bin.name if tgt_bin else 'Target'} ({elapsed}s, 0 tokens)")
    print(f"  Unique Mod VAs Analyzed : {total_sites} ({', '.join(p.name for p in (cpp_files + ps1_files))})")
    print(f"  Auto-Relocated (READY)  : {auto_total}/{total_sites} ({payload['meta']['auto_pct']}%)")
    print(f"  Deep Inner Payloads     : {deep_payload_ok} OK / {deep_payload_unresolved} Unresolved  |  Cave: {cave_strategy_note}")
    print(f"  C++ kRet / Trampolines  : {len(cpp_hook_validation['krets'])} kRets / {len(cpp_hook_validation['trampolines'])} Trampolines validated")
    print(f"  Needs Register/Off Adapt: {review_total}  |  Rewritten Exceptions: {exc_total}")
    print(f"  Shifted Struct Offsets  : {len(struct_deltas)} auto-detected ({len(cpp_struct_audits)} C++ lines audited)")
    print(f"  Manifest JSON           : {manifest_path}")
    print(f"  Canonical Ledger MD     : {ledger_path}")
    if ported_files:
        print(f"  Draft Ported Files      : {', '.join(str(p) for p in ported_files)}")
    print("-" * 78)
    if exceptions_list:
        cap = 32
        print(f"Exceptions & Adaptations ({min(len(exceptions_list), cap)} of {len(exceptions_list)}):")
        for ex in exceptions_list[:cap]:
            loc0 = ex["locations"][0] if ex["locations"] else "?"
            t_s = ex.get("target_va") or "UNMATCHED "
            print(f"  [{ex['status']:<28}] {ex['ref_va']} -> {t_s} ({loc0}) | {ex['note'][:85]}")
        if len(exceptions_list) > cap:
            print(f"  ... (+{len(exceptions_list) - cap} more in {ledger_path.name}; DO NOT dump raw ASM to scratch/)")
    else:
        print("  100% of mod VAs relocated cleanly with zero exceptions!")
    print("=" * 78)
    return 0


if __name__ == "__main__":
    sys.exit(main())
