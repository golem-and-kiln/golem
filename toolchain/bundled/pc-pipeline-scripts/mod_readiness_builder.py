#!/usr/bin/env python3
"""
mod_readiness_builder.py — Layer 4 Binary Modding, Cave, IAT & Hook Contract Atlas
==================================================================================
Pre-computes all byte- and instruction-level modding metadata for a Game Silo so
downstream LLMs never need to open raw `FUN_*.asm` files, count x86 prologue bytes
by hand, hunt for PE code/data caves, or dump Capstone disassembly into `scratch/`.

Generates inside `<ghidra_dump>/macro/`:
  1. `mod_readiness.json`      : Machine-readable PE sections, zero-xref `.text`/`.data`/`.bss`
                                 caves, IAT slot map, `.rdata` float/double literal xref pool
                                 (with exact `disp_va` operand addresses), and per-function
                                 ABI + 5-byte `WriteJmp` entry-hook contracts.
  2. `MOD_READINESS_ATLAS.md`  : Concise human/LLM reference summary of caves, key IAT thunks,
                                 shared float hazards, and surgical query commands.

Also provides a zero-bloat Surgical Mid-Function Site Inspector (`<= 45` lines stdout):
  python pipeline/scripts/mod_readiness_builder.py "Chernobyl Commando" --inspect-va 0x00433391
  python pipeline/scripts/mod_readiness_builder.py "Chernobyl Commando" --inspect-func EScene::CheckObjectVisible --filter-const 20.0
  python pipeline/scripts/mod_readiness_builder.py "Chernobyl Commando" --inspect-func EScene::CheckObjectVisible --filter-offset 0x78c
"""

from __future__ import annotations

import argparse
import bisect
import json
import math
import re
import struct
import sys
import time
from pathlib import Path
from typing import Any

import pefile

PIPELINE_SCRIPTS_DIR = Path(__file__).resolve().parent
GOLEM_ROOT = PIPELINE_SCRIPTS_DIR.parents[2]
GAMES_DIR = GOLEM_ROOT / "semantic"
VAULT_GAMES_DIR = GOLEM_ROOT / "vault" / "pc" / "games"

ASM_LINE_RE = re.compile(
    r"^\s*0x([0-9a-fA-F]+)(?:\s+\(\+0x([0-9a-fA-F]+)\))?\s*\|\s*([0-9a-fA-F ]+?)\s*\|\s*(\S+)(?:\s+(.*))?$"
)
HEX_ADDR_RE = re.compile(r"0x([0-9a-fA-F]{6,8})\b")
DISP_HEX_RE = re.compile(r"\[\s*(eax|ecx|edx|ebx|esi|edi|ebp|esp)\s*([+-])\s*0x([0-9a-fA-F]{1,6})\s*\]")
RET_IMM_RE = re.compile(r"^0x([0-9a-fA-F]+)$|^(\d+)$")

FP_SCALAR_F32_MNEMS = {
    "movss", "mulss", "addss", "subss", "divss", "comiss", "ucomiss", "maxss", "minss", "sqrtss",
}
FP_SCALAR_F64_MNEMS = {
    "movsd", "mulsd", "addsd", "subsd", "divsd", "comisd", "ucomisd", "maxsd", "minsd", "sqrtsd",
}
X87_MEM_MNEMS = {
    "fld", "fmul", "fadd", "fsub", "fsubr", "fdiv", "fdivr", "fcomp", "fcom", "fst", "fstp",
}
REG32_NAMES = ("eax", "ecx", "edx", "ebx", "esi", "edi", "ebp", "esp")


def parse_int_auto(val: str | int) -> int:
    if isinstance(val, int):
        return val
    s = str(val).strip().lower()
    return int(s, 16) if s.startswith("0x") else int(s)


def is_pcrel_branch_or_call(raw_bytes: bytes, mnem: str) -> bool:
    if not raw_bytes:
        return False
    b0 = raw_bytes[0]
    if b0 in (0xE8, 0xE9, 0xEB, 0xE0, 0xE1, 0xE2, 0xE3):
        return True
    if 0x70 <= b0 <= 0x7F:
        return True
    if len(raw_bytes) >= 2 and b0 == 0x0F and 0x80 <= raw_bytes[1] <= 0x8F:
        return True
    if mnem.startswith("j") or mnem == "call":
        # Indirect `call [0x...]` (`FF 15`) or `call eax` (`FF D0`) is NOT PC-relative on x86!
        if b0 == 0xFF:
            return False
    return False


def find_va_operand_offset(raw_bytes: bytes, target_va: int) -> int | None:
    le = struct.pack("<I", target_va & 0xFFFFFFFF)
    pos = raw_bytes.find(le, 1)
    if pos != -1:
        return pos
    return None


def _pick_binary_from_intake(intake_dir: Path) -> Path | None:
    manifest_p = intake_dir / "intake_manifest.json"
    if manifest_p.is_file():
        try:
            doc = json.loads(manifest_p.read_text(encoding="utf-8", errors="ignore"))
            rel = str(doc.get("main_exe_relative") or "").strip().replace("\\", "/")
            if rel:
                cand_main = intake_dir / rel
                if cand_main.is_file():
                    return cand_main
        except Exception:
            pass
    exes = sorted(
        [p for p in intake_dir.rglob("*.exe") if p.is_file()],
        key=lambda p: ("_4gb" in p.stem.lower(), -p.stat().st_size),
    )
    if exes:
        return exes[0]
    dlls = sorted([p for p in intake_dir.rglob("*.dll") if p.is_file()], key=lambda p: -p.stat().st_size)
    return dlls[0] if dlls else None


def resolve_silo_or_dump(target: str, binary_override: Path | None) -> tuple[Path, Path | None]:
    cand = Path(target)
    if not cand.exists() and (GAMES_DIR / target).exists():
        cand = GAMES_DIR / target
    elif not cand.exists() and (VAULT_GAMES_DIR / target).exists():
        cand = VAULT_GAMES_DIR / target

    cand = cand.resolve()
    if (cand / "functions_index.json").exists():
        dump_dir = cand
        silo_dir = cand.parents[1] if cand.parent.name in ("decompiled", "decomp") else None
    elif (cand / "decomp" / "ghidra_dump" / "functions_index.json").exists():
        silo_dir = cand
        dump_dir = cand / "decomp" / "ghidra_dump"
    elif (cand / "decompiled" / "ghidra_dump" / "functions_index.json").exists():
        silo_dir = cand
        dump_dir = cand / "decompiled" / "ghidra_dump"
    elif (cand / "ghidra_dump" / "functions_index.json").exists():
        silo_dir = cand.parent
        dump_dir = cand / "ghidra_dump"
    else:
        raise FileNotFoundError(f"Could not locate ghidra_dump/functions_index.json from: {target}")

    bin_path = binary_override.resolve() if binary_override else None
    if bin_path is None and silo_dir is not None:
        intake = silo_dir / "intake"
        if intake.exists():
            bin_path = _pick_binary_from_intake(intake)
        if bin_path is None:
            bb = silo_dir / "blackbox"
            if bb.exists():
                bin_path = _pick_binary_from_intake(bb)
    return dump_dir, bin_path


def parse_asm_file(asm_path: Path) -> list[tuple[int, int | None, bytes, str, str]]:
    insns: list[tuple[int, int | None, bytes, str, str]] = []
    if not asm_path.exists():
        return insns
    txt = asm_path.read_text(encoding="utf-8", errors="ignore")
    for line in txt.splitlines():
        m = ASM_LINE_RE.match(line)
        if not m:
            continue
        va = int(m.group(1), 16)
        foff = int(m.group(2), 16) if m.group(2) else None
        raw = bytes.fromhex(m.group(3).replace(" ", ""))
        mnem = m.group(4).lower()
        op_str = (m.group(5) or "").strip()
        insns.append((va, foff, raw, mnem, op_str))
    return insns


def infer_ecx_this_usage(insns: list[tuple[int, int | None, bytes, str, str]]) -> bool:
    """True if ECX is read before being overwritten in the function prologue/entry block."""
    for idx, (_va, _foff, _raw, mnem, op_str) in enumerate(insns[:16]):
        ops_low = op_str.lower()
        if "ecx" not in ops_low and "cl" not in ops_low and "cx" not in ops_low:
            if mnem in ("call", "ret", "retn"):
                break
            continue
        parts = [p.strip() for p in ops_low.split(",")]
        if mnem in ("xor", "sub") and len(parts) == 2 and parts[0] == "ecx" and parts[1] == "ecx":
            return False
        if mnem == "pop" and parts[0] == "ecx":
            # `push ecx` used as `sub esp, 4` local slot allocation in `/O1`!
            continue
        if mnem == "push" and parts[0] == "ecx":
            # Wait: `push ecx` as very first instruction before `mov ebp, esp` or `sub esp`
            # in MSVC `/O1` is often fast 4-byte stack frame allocation UNLESS `[ebp-4]` is read!
            # Check if `mov [ebp-4], ecx` or `[ecx + ...]` appears, or if `ecx` is used later before write.
            if idx <= 2:
                continue
            return True
        if len(parts) >= 2:
            dst, src = parts[0], ", ".join(parts[1:])
            if "ecx" in src or "[ecx" in dst:
                return True
            if dst == "ecx":
                return False
        elif "[ecx" in ops_low:
            return True
        if mnem in ("call", "ret", "retn"):
            break
    return False


def extract_pe_sections_and_iat(
    bin_path: Path | None,
) -> tuple[int, bytes, list[dict[str, Any]], dict[str, dict[str, Any]]]:
    if bin_path is None or not bin_path.exists():
        return 0x00400000, b"", [], {}

    file_bytes = bin_path.read_bytes()
    pe = pefile.PE(data=file_bytes, fast_load=True)
    pe.parse_data_directories(directories=[pefile.DIRECTORY_ENTRY["IMAGE_DIRECTORY_ENTRY_IMPORT"]])
    image_base = int(pe.OPTIONAL_HEADER.ImageBase)
    pe_hdr_off = int(pe.DOS_HEADER.e_lfanew)
    opt_hdr_size = int(pe.FILE_HEADER.SizeOfOptionalHeader)
    sec_table_off = pe_hdr_off + 24 + opt_hdr_size
    size_of_headers = int(pe.OPTIONAL_HEADER.SizeOfHeaders)
    sec_align = int(pe.OPTIONAL_HEADER.SectionAlignment)
    file_align = int(pe.OPTIONAL_HEADER.FileAlignment)
    header_used_end = sec_table_off + 40 * len(pe.sections)
    header_free_bytes = max(0, size_of_headers - header_used_end)

    sections: list[dict[str, Any]] = []
    for idx, sec in enumerate(pe.sections):
        name = sec.Name.decode("utf-8", errors="replace").rstrip("\x00")
        vaddr = int(sec.VirtualAddress)
        vsize = int(sec.Misc_VirtualSize)
        roff = int(sec.PointerToRawData)
        rsize = int(sec.SizeOfRawData)
        chars = int(sec.Characteristics)
        is_exec = bool(chars & 0x20000000)
        is_write = bool(chars & 0x80000000)
        v_lt_r = vsize < rsize and rsize > 0
        sec_entry_off = sec_table_off + idx * 40
        raw_slice = file_bytes[roff : roff + rsize] if (rsize > 0 and roff + rsize <= len(file_bytes)) else b""
        nz_len = len(raw_slice.rstrip(b"\x00"))
        last_nz_va = (image_base + vaddr + nz_len - 1) if nz_len > 0 else (image_base + vaddr)
        sections.append({
            "name": name,
            "va_start": f"0x{image_base + vaddr:08x}",
            "va_end_virtual": f"0x{image_base + vaddr + vsize:08x}",
            "va_end_raw": f"0x{image_base + vaddr + rsize:08x}",
            "rva": f"0x{vaddr:08x}",
            "virtual_size": vsize,
            "virtual_size_hex": f"0x{vsize:08x}",
            "raw_offset": f"0x{roff:08x}",
            "raw_size": rsize,
            "raw_size_hex": f"0x{rsize:08x}",
            "executable": is_exec,
            "writable": is_write,
            "virtual_lt_raw_hazard": v_lt_r,
            "pe_vsize_field_file_offset": f"0x{sec_entry_off + 8:04x}",
            "max_safe_raw_vsize_hex": f"0x{rsize:08x}" if v_lt_r else None,
            "last_nonzero_byte_va": f"0x{last_nz_va:08x}",
            "raw_tail_zero_bytes": max(0, rsize - nz_len),
            "_pe_header_free_bytes": header_free_bytes,
            "_section_alignment": sec_align,
            "_file_alignment": file_align,
        })

    iat_slots: dict[str, dict[str, Any]] = {}
    if hasattr(pe, "DIRECTORY_ENTRY_IMPORT"):
        for entry in pe.DIRECTORY_ENTRY_IMPORT:
            dll_name = entry.dll.decode("utf-8", errors="replace") if entry.dll else "UNKNOWN.dll"
            for imp in entry.imports:
                fn_name = (
                    imp.name.decode("utf-8", errors="replace")
                    if imp.name
                    else f"Ordinal_{imp.ordinal}"
                )
                iat_va = int(imp.address)
                le_va = struct.pack("<I", iat_va & 0xFFFFFFFF)
                call_hex = " ".join(f"{b:02X}" for b in (b"\xFF\x15" + le_va))
                key = f"{dll_name}!{fn_name}"
                iat_slots[key] = {
                    "dll": dll_name,
                    "func": fn_name,
                    "iat_va": f"0x{iat_va:08x}",
                    "call_indirect_x86": call_hex,
                }
    return image_base, file_bytes, sections, iat_slots


def va_to_file_offset(va: int, image_base: int, sections: list[dict[str, Any]]) -> int | None:
    rva = va - image_base
    if rva < 0:
        return None
    for s in sections:
        sva = int(s["rva"], 16)
        rsize = int(s["raw_size"])
        roff = int(s["raw_offset"], 16)
        if sva <= rva < sva + rsize:
            return roff + (rva - sva)
    return None


def collect_full_binary_xrefs(
    image_base: int,
    file_bytes: bytes,
    sections: list[dict[str, Any]],
    max_va: int,
) -> set[int]:
    """Scan `.rdata`/`.data` pointer tables, raw `.text` 32-bit VA operands, and PE `.reloc` targets."""
    xrefs: set[int] = set()
    if not file_bytes or not sections:
        return xrefs

    lo_va = image_base + 0x1000
    for s in sections:
        roff = int(s["raw_offset"], 16)
        rsize = int(s["raw_size"])
        if rsize <= 0 or roff < 0 or roff + rsize > len(file_bytes):
            continue
        buf = file_bytes[roff : roff + rsize]
        if s["executable"]:
            # Fast C-speed regex scan for 32-bit little-endian VAs (`b2 >= 0x40`, `b3 <= max_hi`) across all `.text` bytes
            hi_max = min(0x7F, (max_va >> 24) & 0xFF)
            va_rx = re.compile(rb"..[\x40-\xFF][\x00-" + bytes([hi_max]) + rb"]", re.DOTALL)
            for m_v in va_rx.finditer(buf):
                val = int.from_bytes(m_v.group(0), "little")
                if lo_va <= val <= max_va:
                    xrefs.add(val)
        elif s["name"] in (".rdata", ".data") or s["writable"] or not s["executable"]:
            # Fast `iter_unpack` over 4-byte aligned pointer tables (vtables, CRT _onexit/atexit, static struct pointers)
            aligned_len = len(buf) & ~3
            for (val,) in struct.iter_unpack("<I", buf[:aligned_len]):
                if lo_va <= val <= max_va:
                    xrefs.add(val)

    try:
        pe = pefile.PE(data=file_bytes, fast_load=True)
        pe.parse_data_directories(directories=[pefile.DIRECTORY_ENTRY["IMAGE_DIRECTORY_ENTRY_BASERELOC"]])
        if hasattr(pe, "DIRECTORY_ENTRY_BASERELOC"):
            for base_reloc in pe.DIRECTORY_ENTRY_BASERELOC:
                for entry in base_reloc.entries:
                    if entry.type == 3:  # IMAGE_REL_BASED_HIGHLOW
                        r_va = image_base + int(entry.rva)
                        xrefs.add(r_va)
                        fo = va_to_file_offset(r_va, image_base, sections)
                        if fo is not None and fo + 4 <= len(file_bytes):
                            t_va = int.from_bytes(file_bytes[fo : fo + 4], "little")
                            if lo_va <= t_va <= max_va:
                                xrefs.add(t_va)
    except Exception:
        pass

    return xrefs


def append_pe_mod_section(
    in_exe: Path,
    out_exe: Path,
    section_name: str = ".mod",
    section_size: int = 0x2000,
    executable: bool = True,
    writable: bool = True,
) -> dict[str, Any]:
    """Append a clean isolated `.mod` PE section so binary patches/caves never share vanilla `.text`/`.data` slack."""
    data = bytearray(in_exe.read_bytes())
    pe = pefile.PE(data=bytes(data), fast_load=True)
    pe_off = int(pe.DOS_HEADER.e_lfanew)
    num_sec = int(pe.FILE_HEADER.NumberOfSections)
    opt_size = int(pe.FILE_HEADER.SizeOfOptionalHeader)
    sec_table_off = pe_off + 24 + opt_size
    new_hdr_off = sec_table_off + 40 * num_sec
    size_of_headers = int(pe.OPTIONAL_HEADER.SizeOfHeaders)
    if new_hdr_off + 40 > size_of_headers:
        raise ValueError(
            f"Insufficient PE header room for new section '{section_name}': need {new_hdr_off + 40}, SizeOfHeaders={size_of_headers}"
        )

    def _align(v: int, a: int) -> int:
        return (v + a - 1) & ~(a - 1)

    sec_align = int(pe.OPTIONAL_HEADER.SectionAlignment)
    file_align = int(pe.OPTIONAL_HEADER.FileAlignment)
    image_base = int(pe.OPTIONAL_HEADER.ImageBase)

    last_v_end = max(int(s.VirtualAddress) + max(int(s.Misc_VirtualSize), int(s.SizeOfRawData)) for s in pe.sections)
    last_r_end = max(int(s.PointerToRawData) + int(s.SizeOfRawData) for s in pe.sections)
    new_vaddr = _align(last_v_end, sec_align)
    new_roff = _align(max(last_r_end, len(data)), file_align)
    raw_sz = _align(max(section_size, 0x200), file_align)
    virt_sz = max(section_size, raw_sz)

    chars = 0x40000000  # IMAGE_SCN_MEM_READ
    if executable:
        chars |= 0x20000020  # IMAGE_SCN_MEM_EXECUTE | IMAGE_SCN_CNT_CODE
    else:
        chars |= 0x00000040  # IMAGE_SCN_CNT_INITIALIZED_DATA
    if writable:
        chars |= 0x80000000  # IMAGE_SCN_MEM_WRITE

    if len(data) < new_roff:
        data.extend(b"\x00" * (new_roff - len(data)))
    fill_b = b"\x00" * raw_sz
    data.extend(fill_b)

    name_b = section_name.encode("ascii", errors="ignore")[:8].ljust(8, b"\x00")
    sec_hdr = struct.pack(
        "<8sIIIIIIHHI",
        name_b,
        virt_sz,
        new_vaddr,
        raw_sz,
        new_roff,
        0,
        0,
        0,
        0,
        chars,
    )
    data[new_hdr_off : new_hdr_off + 40] = sec_hdr
    struct.pack_into("<H", data, pe_off + 6, num_sec + 1)  # NumberOfSections
    new_sizeof_image = _align(new_vaddr + virt_sz, sec_align)
    struct.pack_into("<I", data, pe_off + 24 + 56, new_sizeof_image)  # OptionalHeader.SizeOfImage
    struct.pack_into("<I", data, pe_off + 24 + 64, 0)  # Clear CheckSum so loader ignores stale checksum

    out_exe.parent.mkdir(parents=True, exist_ok=True)
    out_exe.write_bytes(bytes(data))
    return {
        "section_name": section_name,
        "va_start": f"0x{image_base + new_vaddr:08x}",
        "va_end": f"0x{image_base + new_vaddr + raw_sz:08x}",
        "file_offset": f"0x{new_roff:08x}",
        "size_bytes": raw_sz,
        "characteristics": f"0x{chars:08x}",
        "output_exe": str(out_exe),
    }


def find_safe_caves(
    image_base: int,
    file_bytes: bytes,
    sections: list[dict[str, Any]],
    func_spans: list[tuple[int, int]],
    referenced_vas: set[int],
    symbols: dict[str, Any],
    fn_names_by_va: dict[int, str] | None = None,
) -> dict[str, Any]:
    code_ready: list[dict[str, Any]] = []
    code_raw_slack: list[dict[str, Any]] = []
    reclaimable_dialogs: list[dict[str, Any]] = []
    data_file_backed: list[dict[str, Any]] = []
    bss_runtime: list[dict[str, Any]] = []
    writable_boundaries: list[dict[str, Any]] = []

    if not file_bytes or not sections:
        return {
            "code_caves_ready": code_ready,
            "code_caves_raw_slack": code_raw_slack,
            "reclaimable_dialog_caves": reclaimable_dialogs,
            "data_caves_file_backed": data_file_backed,
            "bss_caves_runtime": bss_runtime,
            "writable_section_boundaries": writable_boundaries,
            "recommended_mod_section": {"can_append_section": False},
        }

    # Build sorted forbidden intervals from functions + singletons + globals + ALL full-binary xref targets
    forbidden: list[tuple[int, int]] = list(func_spans)
    for v_hex, s_info in symbols.get("singletons", {}).items():
        sva = parse_int_auto(v_hex)
        sz = int(s_info.get("size", 0x100)) if isinstance(s_info, dict) else 0x100
        forbidden.append((sva, sva + max(sz, 32)))
    for v_hex in symbols.get("globals", {}).keys():
        gva = parse_int_auto(v_hex)
        forbidden.append((gva, gva + 32))
    for rva_target in referenced_vas:
        forbidden.append((rva_target - 16, rva_target + 32))

    forbidden.sort()
    merged_forb: list[tuple[int, int]] = []
    for a, b in forbidden:
        if not merged_forb or a > merged_forb[-1][1]:
            merged_forb.append((a, b))
        else:
            merged_forb[-1] = (merged_forb[-1][0], max(merged_forb[-1][1], b))
    forb_starts = [iv[0] for iv in merged_forb]

    def is_range_free(va0: int, va1: int) -> bool:
        idx = bisect.bisect_right(forb_starts, va0) - 1
        if idx >= 0 and merged_forb[idx][1] > va0:
            return False
        if idx + 1 < len(merged_forb) and merged_forb[idx + 1][0] < va1:
            return False
        return True

    def scan_uniform_padding(
        va_begin: int, va_limit: int, roff_base: int, sec_va_base: int, allowed_bytes: set[int], min_len: int
    ) -> list[dict[str, Any]]:
        caves: list[dict[str, Any]] = []
        cur = (va_begin + 15) & ~15
        while cur + min_len <= va_limit:
            foff = roff_base + (cur - sec_va_base)
            if foff < 0 or foff >= len(file_bytes):
                break
            b0 = file_bytes[foff]
            if b0 not in allowed_bytes:
                cur += 16
                continue
            end = cur
            while end < va_limit:
                fo = roff_base + (end - sec_va_base)
                if fo >= len(file_bytes) or file_bytes[fo] != b0:
                    break
                end += 1
            c_start = (cur + 15) & ~15
            c_end = end & ~15
            if c_end - c_start >= min_len:
                probe = c_start
                while probe + min_len <= c_end:
                    if not is_range_free(probe, probe + min_len):
                        probe += 16
                        continue
                    sub_end = probe + min_len
                    while sub_end + 16 <= c_end and is_range_free(probe, sub_end + 16):
                        sub_end += 16
                    caves.append({
                        "va_start": f"0x{probe:08x}",
                        "va_end": f"0x{sub_end:08x}",
                        "file_offset": f"0x{roff_base + (probe - sec_va_base):08x}",
                        "size_bytes": sub_end - probe,
                        "fill_byte": f"0x{b0:02x}",
                    })
                    probe = sub_end + 16
            cur = max(cur + 16, (end + 15) & ~15)
        caves.sort(key=lambda c: (-int(c["size_bytes"]), c["va_start"]))
        return caves[:16]

    # Identify reclaimable startup config/setup dialog procedures inside `.text` if dialog is bypassed
    if fn_names_by_va:
        for fva, f_end in func_spans:
            f_sz = f_end - fva
            if f_sz < 64:
                continue
            fnm = fn_names_by_va.get(fva, "")
            fnm_l = fnm.lower()
            if any(tok in fnm_l for tok in ("dialogproc", "setupdialog", "videosetup", "configdialog", "launcherproc")):
                fo_d = va_to_file_offset(fva, image_base, sections)
                c_va0 = (fva + 15) & ~15
                c_va1 = f_end & ~15
                if c_va1 - c_va0 >= 48 and fo_d is not None:
                    reclaimable_dialogs.append({
                        "func_name": fnm,
                        "func_va": f"0x{fva:08x}",
                        "va_start": f"0x{c_va0:08x}",
                        "va_end": f"0x{c_va1:08x}",
                        "file_offset": f"0x{fo_d + (c_va0 - fva):08x}",
                        "size_bytes": c_va1 - c_va0,
                        "condition": f"Safe ONLY if caller dialog ({fnm}) is entry-stubbed / bypassed at startup",
                    })

    for s in sections:
        sec_va = int(s["va_start"], 16)
        vsize = int(s["virtual_size"])
        rsize = int(s["raw_size"])
        roff = int(s["raw_offset"], 16)
        sname = s["name"]
        last_nz_va = parse_int_auto(s.get("last_nonzero_byte_va", s["va_start"]))

        if s["executable"]:
            eff_v_end = sec_va + min(vsize, rsize)
            code_ready.extend(scan_uniform_padding(sec_va, eff_v_end, roff, sec_va, {0xCC, 0x90, 0x00}, 32))
            if rsize > vsize:
                raw_end = sec_va + rsize
                # Start strictly after max(vsize, last_nz_va + 1)
                slack_begin = max(sec_va + vsize, last_nz_va + 1)
                slack = scan_uniform_padding(slack_begin, raw_end, roff, sec_va, {0xCC, 0x90, 0x00}, 32)
                for item in slack:
                    item["requires_text_vsize_at_least"] = s["max_safe_raw_vsize_hex"]
                    item["pe_vsize_field_file_offset"] = s["pe_vsize_field_file_offset"]
                code_raw_slack.extend(slack)
        elif sname in (".data", ".rdata") or s["writable"]:
            eff_backed_end = sec_va + min(vsize, rsize)
            if s["writable"]:
                # CRITICAL `.bss` BOUNDARY SAFETY:
                # Never scan interior zero runs `< last_nz_va` inside `.data` (those are zero-init fields of live CRT/engine structs,
                # e.g. `0x005B2DF0` causing `RtlFreeHeap(0x3E800000)` crash!).
                # Also find `first_bss_xref_va` (`> last_nz_va`) because MSVC merges `.bss` directly after `last_nz_va` BEFORE `SizeOfRawData`!
                bss_xrefs_after_nz = [x for x in referenced_vas if last_nz_va < x < sec_va + vsize]
                first_bss_xref = min(bss_xrefs_after_nz) if bss_xrefs_after_nz else (sec_va + rsize)
                safe_post_init_start = (last_nz_va + 1 + 15) & ~15
                safe_post_init_end = min(eff_backed_end, first_bss_xref) & ~15
                safe_post_bytes = max(0, safe_post_init_end - safe_post_init_start)
                merged_bss_in_tail = first_bss_xref < eff_backed_end
                writable_boundaries.append({
                    "section": sname,
                    "va_start": s["va_start"],
                    "last_nonzero_initialized_va": f"0x{last_nz_va:08x}",
                    "first_bss_xref_va": f"0x{first_bss_xref:08x}",
                    "va_end_raw": s["va_end_raw"],
                    "va_end_virtual": s["va_end_virtual"],
                    "raw_tail_zero_bytes": int(s.get("raw_tail_zero_bytes", 0)),
                    "merged_bss_starts_inside_raw_tail": merged_bss_in_tail,
                    "safe_file_backed_post_init_bytes": safe_post_bytes,
                })
                if safe_post_bytes >= 32:
                    fb = scan_uniform_padding(safe_post_init_start, safe_post_init_end, roff, sec_va, {0x00}, 32)
                    for item in fb:
                        item["section"] = sname
                        item["writable_at_runtime"] = True
                        item["file_backed"] = True
                    data_file_backed.extend(fb)
            else:
                # Read-only `.rdata`: ONLY scan post-last-nonzero alignment tail `[align16(last_nz_va + 1) .. eff_backed_end)`
                ro_tail_start = (last_nz_va + 1 + 15) & ~15
                if eff_backed_end - ro_tail_start >= 32:
                    fb = scan_uniform_padding(ro_tail_start, eff_backed_end, roff, sec_va, {0x00}, 32)
                    for item in fb:
                        item["section"] = sname
                        item["writable_at_runtime"] = False
                        item["file_backed"] = True
                    data_file_backed.extend(fb)

            if s["writable"] and vsize > rsize + 0x100:
                bss_start = (max(sec_va + rsize, last_nz_va + 0x100) + 0x40 + 15) & ~15
                bss_end = sec_va + vsize - 0x40
                probe = bss_start
                while probe + 64 <= bss_end and len(bss_runtime) < 12:
                    if is_range_free(probe - 64, probe + 256):
                        sub_end = min(probe + 512, bss_end)
                        while sub_end + 256 <= min(probe + 4096, bss_end) and is_range_free(probe - 64, sub_end + 256):
                            sub_end += 256
                        bss_runtime.append({
                            "section": sname,
                            "va_start": f"0x{probe:08x}",
                            "va_end": f"0x{sub_end:08x}",
                            "file_offset": None,
                            "size_bytes": sub_end - probe,
                            "writable_at_runtime": True,
                            "file_backed": False,
                        })
                        probe = sub_end + 0x200
                    else:
                        probe += 64

    # Compute `.mod` PE section recommendation so patches never have to share vanilla `.text`/`.data` slack
    hdr_free = int(sections[0].get("_pe_header_free_bytes", 0))
    sec_align = int(sections[0].get("_section_alignment", 0x1000))
    file_align = int(sections[0].get("_file_alignment", 0x200))
    last_v = max(parse_int_auto(s["va_end_virtual"]) for s in sections)
    last_r = max(int(s["raw_offset"], 16) + int(s["raw_size"]) for s in sections)
    next_mod_va = ((last_v - image_base + sec_align - 1) & ~(sec_align - 1)) + image_base
    next_mod_foff = (max(last_r, len(file_bytes)) + file_align - 1) & ~(file_align - 1)
    rec_mod_sec = {
        "can_append_section": hdr_free >= 40,
        "pe_header_free_bytes": hdr_free,
        "section_name": ".mod",
        "next_section_va": f"0x{next_mod_va:08x}",
        "next_raw_file_offset": f"0x{next_mod_foff:08x}",
        "default_size_bytes": 0x2000,
        "cli_example": "--add-mod-section <Modded\\Game.exe> --mod-section-size 0x2000",
    }

    return {
        "code_caves_ready": code_ready[:16],
        "code_caves_raw_slack": code_raw_slack[:16],
        "reclaimable_dialog_caves": reclaimable_dialogs[:8],
        "data_caves_file_backed": data_file_backed[:16],
        "bss_caves_runtime": bss_runtime[:12],
        "writable_section_boundaries": writable_boundaries,
        "recommended_mod_section": rec_mod_sec,
    }


def build_mod_readiness(dump_dir: Path, bin_path: Path | None) -> dict[str, Any]:
    t0 = time.time()
    fidx_path = dump_dir / "functions_index.json"
    sym_path = dump_dir / "macro" / "symbols.json"
    disasm_dir = dump_dir / "disasm"

    raw_fidx = json.loads(fidx_path.read_text(encoding="utf-8"))
    fn_list = raw_fidx if isinstance(raw_fidx, list) else raw_fidx.get("functions", [])
    symbols = json.loads(sym_path.read_text(encoding="utf-8")) if sym_path.exists() else {}
    sym_funcs: dict[int, str] = {parse_int_auto(k): v for k, v in symbols.get("functions", {}).items()}
    engine_limit = parse_int_auto(symbols.get("meta", {}).get("engine_limit", "0x09FFFFFF"))

    image_base, file_bytes, sections, iat_slots = extract_pe_sections_and_iat(bin_path)
    max_va = image_base + 0x0A000000
    for s in sections:
        end_v = max(int(s["va_end_virtual"], 16), int(s["va_end_raw"], 16))
        if end_v > max_va:
            max_va = end_v

    # Identify read-only `.rdata` ranges for numeric literal pool extraction
    rdata_ranges: list[tuple[int, int]] = []
    for s in sections:
        if not s["executable"] and not s["writable"]:
            rdata_ranges.append((int(s["va_start"], 16), int(s["va_end_raw"], 16)))
    if not rdata_ranges and sections:
        for s in sections:
            if s["name"] == ".rdata":
                rdata_ranges.append((int(s["va_start"], 16), int(s["va_end_raw"], 16)))

    def in_rdata(va: int) -> bool:
        return any(a <= va < b for a, b in rdata_ranges)

    func_spans: list[tuple[int, int]] = []
    fn_names_by_va: dict[int, str] = {}
    referenced_vas: set[int] = collect_full_binary_xrefs(image_base, file_bytes, sections, max_va)
    numeric_pool: dict[int, dict[str, Any]] = {}
    function_contracts: dict[str, dict[str, Any]] = {}

    asm_by_va: dict[int, Path] = {}
    if disasm_dir.exists():
        for p in disasm_dir.glob("*.asm"):
            parts = p.stem.split("_")
            try:
                asm_by_va[int(parts[-1], 16)] = p
            except ValueError:
                pass

    hookable_engine_count = 0
    engine_fn_count = 0
    pcrel_prologue_count = 0

    for item in fn_list:
        fva = parse_int_auto(item["address"])
        fsize = int(item.get("size", 0))
        raw_name = item.get("name", f"FUN_{fva:08x}")
        resolved_name = sym_funcs.get(fva, raw_name)
        func_spans.append((fva, fva + max(fsize, 1)))
        fn_names_by_va[fva] = resolved_name
        is_engine_fn = (
            fva < engine_limit
            and not resolved_name.startswith(("Bullet::", "CRT::", "bt"))
        )
        if is_engine_fn:
            engine_fn_count += 1

        asm_path = asm_by_va.get(fva)
        insns = parse_asm_file(asm_path) if asm_path else []
        foff_entry = insns[0][1] if insns and insns[0][1] is not None else va_to_file_offset(fva, image_base, sections)

        ret_imms: set[int] = set()
        has_plain_ret = False
        for insn_va, _fo, raw_b, mnem, op_str in insns:
            # Collect global/code VA references
            if "0x" in op_str:
                for hm in HEX_ADDR_RE.finditer(op_str):
                    t_va = int(hm.group(1), 16)
                    if image_base <= t_va <= max_va:
                        referenced_vas.add(t_va)
                        # Check `.rdata` float/double literal reference (supports both Capstone `dword/qword` and Ghidra `float/double`)
                        if is_engine_fn and in_rdata(t_va) and "[" in op_str:
                            op_low = op_str.lower()
                            is_f32 = mnem in FP_SCALAR_F32_MNEMS or (
                                mnem in X87_MEM_MNEMS and ("dword" in op_low or "float" in op_low)
                            )
                            is_f64 = mnem in FP_SCALAR_F64_MNEMS or (
                                mnem in X87_MEM_MNEMS and ("qword" in op_low or "double" in op_low)
                            )
                            if is_f32 or is_f64:
                                lit_foff = va_to_file_offset(t_va, image_base, sections)
                                width = 8 if is_f64 else 4
                                if lit_foff is not None and lit_foff + width <= len(file_bytes):
                                    val = (
                                        struct.unpack_from("<d", file_bytes, lit_foff)[0]
                                        if is_f64
                                        else struct.unpack_from("<f", file_bytes, lit_foff)[0]
                                    )
                                    if math.isfinite(val):
                                        disp_pos = find_va_operand_offset(raw_b, t_va)
                                        disp_va = (insn_va + disp_pos) if disp_pos is not None else None
                                        rec = numeric_pool.get(t_va)
                                        if rec is None:
                                            rec = {
                                                "rdata_va": f"0x{t_va:08x}",
                                                "file_offset": f"0x{lit_foff:08x}",
                                                "type": "float64" if is_f64 else "float32",
                                                "value": round(float(val), 8),
                                                "xref_count": 0,
                                                "shared_hazard": False,
                                                "xrefs": [],
                                            }
                                            numeric_pool[t_va] = rec
                                        rec["xref_count"] += 1
                                        rec["shared_hazard"] = rec["xref_count"] > 1
                                        if len(rec["xrefs"]) < 16:
                                            rec["xrefs"].append({
                                                "func_va": f"0x{fva:08x}",
                                                "func_name": resolved_name,
                                                "insn_va": f"0x{insn_va:08x}",
                                                "disp_va": f"0x{disp_va:08x}" if disp_va is not None else None,
                                                "mnem": mnem,
                                            })
            if mnem in ("ret", "retn"):
                if not op_str:
                    has_plain_ret = True
                else:
                    rm = RET_IMM_RE.match(op_str.strip())
                    if rm:
                        imm_v = int(rm.group(1), 16) if rm.group(1) else int(rm.group(2))
                        ret_imms.add(imm_v)

        entry_idx = next((idx_e for idx_e, x_e in enumerate(insns) if x_e[0] == fva), 0)
        entry_slice = insns[entry_idx:]
        uses_ecx = infer_ecx_this_usage(entry_slice)
        ret_bytes = sorted(ret_imms)[0] if len(ret_imms) == 1 and not has_plain_ret else (0 if has_plain_ret else None)
        if not has_plain_ret and not ret_imms:
            cc = "thunk_or_noreturn"
        elif uses_ecx:
            cc = "__thiscall"
        elif ret_bytes and ret_bytes > 0:
            cc = "__stdcall"
        else:
            cc = "__cdecl"

        # Compute clean 5-byte entry hook boundary starting strictly at `fva` (`entry_slice`)
        cum = 0
        stolen_bytes = bytearray()
        stolen_str_parts: list[str] = []
        pcrel_stolen = False
        contiguous_ok = True
        expected_next = fva
        for insn_va, _fo, raw_b, mnem, op_str in entry_slice:
            if cum >= 5:
                break
            if insn_va != expected_next:
                contiguous_ok = False
                break
            cum += len(raw_b)
            expected_next = insn_va + len(raw_b)
            stolen_bytes.extend(raw_b)
            stolen_str_parts.append(f"{mnem} {op_str}".strip())
            if is_pcrel_branch_or_call(raw_b, mnem):
                pcrel_stolen = True

        hookable_5b = contiguous_ok and cum >= 5 and cum <= max(fsize, cum)
        if is_engine_fn and hookable_5b:
            hookable_engine_count += 1
            if pcrel_stolen:
                pcrel_prologue_count += 1

        function_contracts[f"0x{fva:08x}"] = {
            "name": resolved_name,
            "size": fsize,
            "file_offset": f"0x{foff_entry:08x}" if foff_entry is not None else None,
            "calling_convention": cc,
            "uses_ecx_this": uses_ecx,
            "ret_stack_bytes": ret_bytes,
            "entry_hook": {
                "hookable_5b": hookable_5b,
                "patch_len": cum if hookable_5b else None,
                "nop_pad": (cum - 5) if hookable_5b else None,
                "assert_bytes": " ".join(f"{b:02X}" for b in stolen_bytes) if hookable_5b else None,
                "stolen_insns": "; ".join(stolen_str_parts) if hookable_5b else None,
                "pcrel_in_stolen": pcrel_stolen if hookable_5b else None,
            },
        }

    safe_caves = find_safe_caves(image_base, file_bytes, sections, func_spans, referenced_vas, symbols, fn_names_by_va)
    # Strip internal `_` helper keys from `pe_sections` before JSON serialization
    for s in sections:
        for k_priv in [k for k in list(s.keys()) if k.startswith("_")]:
            del s[k_priv]
    sorted_consts = [
        numeric_pool[k] for k in sorted(numeric_pool.keys())
    ]
    elapsed = round(time.time() - t0, 2)

    return {
        "meta": {
            "binary_name": bin_path.name if bin_path else None,
            "image_base": f"0x{image_base:08x}",
            "total_functions": len(fn_list),
            "engine_functions": engine_fn_count,
            "hookable_engine_functions_5b": hookable_engine_count,
            "hookable_engine_pct": round(hookable_engine_count / max(engine_fn_count, 1) * 100.0, 1),
            "pcrel_prologue_hazards": pcrel_prologue_count,
            "iat_imports_indexed": len(iat_slots),
            "numeric_rdata_constants_indexed": len(sorted_consts),
            "code_caves_ready_count": len(safe_caves["code_caves_ready"]),
            "code_caves_raw_slack_count": len(safe_caves["code_caves_raw_slack"]),
            "data_caves_file_backed_count": len(safe_caves["data_caves_file_backed"]),
            "bss_caves_runtime_count": len(safe_caves["bss_caves_runtime"]),
            "build_seconds": elapsed,
        },
        "pe_sections": sections,
        "safe_caves": safe_caves,
        "iat_slots": iat_slots,
        "numeric_constants": sorted_consts,
        "function_contracts": function_contracts,
    }


def write_mod_readiness_markdown(atlas_md_path: Path, data: dict[str, Any], dump_dir: Path) -> None:
    m = data["meta"]
    caves = data["safe_caves"]
    lines = [
        f"# Binary Modding & Hook Readiness Atlas (`MOD_READINESS_ATLAS.md`)",
        "",
        f"- **Binary:** `{m['binary_name']}` (ImageBase `{m['image_base']}`)",
        f"- **5-Byte Entry-Hookable Engine Functions:** **`{m['hookable_engine_functions_5b']} / {m['engine_functions']}` (`{m['hookable_engine_pct']}%`)** (`{m['pcrel_prologue_hazards']}` with PC-relative prologue instructions requiring relocation/MinHook)",
        f"- **IAT Function Pointers Indexed:** `{m['iat_imports_indexed']}`",
        f"- **`.rdata` Float/Double Constants Indexed:** `{m['numeric_rdata_constants_indexed']}`",
        f"- **Verified Zero-Xref Caves:** `{m['code_caves_ready_count']}` `.text` ready, `{m['code_caves_raw_slack_count']}` `.text` raw-slack, `{m['data_caves_file_backed_count']}` file-backed `.data`/`.rdata`, `{m['bss_caves_runtime_count']}` runtime `.bss`",
        "",
        "## 1. PE Sections & VirtualSize Hazards",
        "",
        "| Section | VA Start | VirtualSize | RawOffset | RawSize | Exec | Write | Hazard |",
        "| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :--- |",
    ]
    for s in data["pe_sections"]:
        haz = (
            f"`VirtualSize < RawSize` (patch file `{s['pe_vsize_field_file_offset']}` -> `{s['max_safe_raw_vsize_hex']}` to unlock raw slack)"
            if s["virtual_lt_raw_hazard"]
            else "OK"
        )
        lines.append(
            f"| `{s['name']}` | `{s['va_start']}` | `{s['virtual_size_hex']}` | `{s['raw_offset']}` | `{s['raw_size_hex']}` | "
            f"`{'Y' if s['executable'] else 'N'}` | `{'Y' if s['writable'] else 'N'}` | {haz} |"
        )

    lines.extend([
        "",
        "## 2. Top Verified Zero-Xref Caves (Safe for Trampolines, Shellcode & Custom Globals)",
        "",
        "| Category | VA Range | File Offset | Size | Notes |",
        "| :--- | :---: | :---: | :---: | :--- |",
    ])
    for c in caves["code_caves_ready"][:6]:
        lines.append(
            f"| `.text` Ready Cave | `{c['va_start']} .. {c['va_end']}` | `{c['file_offset']}` | `{c['size_bytes']} B` | Ready immediately (`fill={c['fill_byte']}`) |"
        )
    for c in caves["code_caves_raw_slack"][:4]:
        lines.append(
            f"| `.text` Raw Slack | `{c['va_start']} .. {c['va_end']}` | `{c['file_offset']}` | `{c['size_bytes']} B` | Bump `.text` VirtualSize to `{c['requires_text_vsize_at_least']}` (`@{c['pe_vsize_field_file_offset']}`) |"
        )
    for c in caves.get("reclaimable_dialog_caves", [])[:4]:
        lines.append(
            f"| `.text` Reclaimable Dialog | `{c['va_start']} .. {c['va_end']}` | `{c['file_offset']}` | `{c['size_bytes']} B` | {c['condition']} |"
        )
    for c in caves["data_caves_file_backed"][:6]:
        lines.append(
            f"| `{c['section']}` Post-Init Slack | `{c['va_start']} .. {c['va_end']}` | `{c['file_offset']}` | `{c['size_bytes']} B` | Verified post-`last_nonzero` & pre-`.bss` (`writable={c['writable_at_runtime']}`) |"
        )
    for c in caves["bss_caves_runtime"][:4]:
        lines.append(
            f"| `{c['section']}` Runtime `.bss` | `{c['va_start']} .. {c['va_end']}` | `N/A (RAM only)` | `{c['size_bytes']} B` | Safe for runtime state (DO NOT pass to `VaToOff`!) |"
        )
    rec_ms = caves.get("recommended_mod_section", {})
    if rec_ms.get("can_append_section"):
        lines.append(
            f"| **`.mod` Appended PE Section** | `{rec_ms['next_section_va']} ..` | `{rec_ms['next_raw_file_offset']}` | `{rec_ms['default_size_bytes']} B+` | **RECOMMENDED**: zero collision risk (`{rec_ms['pe_header_free_bytes']} B` PE header room free; `{rec_ms['cli_example']}`) |"
        )
    for wb in caves.get("writable_section_boundaries", []):
        if wb.get("merged_bss_starts_inside_raw_tail"):
            lines.append("")
            lines.append(
                f"> **MERGED `.data`/`.bss` HAZARD (`{wb['section']}`):** Last initialized byte is `{wb['last_nonzero_initialized_va']}`, "
                f"and live `.bss` globals start at `{wb['first_bss_xref_va']}` *inside* `va_end_raw` (`{wb['va_end_raw']}`)! "
                f"Never place static floats inside `{wb['va_start']}..{wb['last_nonzero_initialized_va']}` or `>= {wb['first_bss_xref_va']}`."
            )

    lines.extend([
        "",
        "## 3. Key Win32 / Loader IAT Slots (Ready for Shellcode & IAT Hooks)",
        "",
        "| Import (`DLL!Function`) | IAT Slot VA | x86 `CALL [IAT]` Bytes |",
        "| :--- | :---: | :--- |",
    ])
    key_imports = {
        "LoadLibraryA", "LoadLibraryW", "GetProcAddress", "GetModuleHandleA", "VirtualProtect",
        "GetSystemMetrics", "CreateWindowExA", "SetWindowPos", "ShowCursor", "SendMessageA",
        "Direct3DCreate9", "DirectInput8Create", "QueryPerformanceCounter", "Sleep",
    }
    for k, v in sorted(data["iat_slots"].items()):
        if v["func"] in key_imports:
            lines.append(f"| `{k}` | `{v['iat_va']}` | `{v['call_indirect_x86']}` |")

    lines.extend([
        "",
        "## 4. Surgical Mid-Function Inspection Commands (Zero `FUN_*.asm` Reading!)",
        "",
        "Never open `disasm/FUN_*.asm` or dump Capstone tables into `scratch/*.md`. Query exact byte/hook sites directly:",
        "```powershell",
        f'python "{PIPELINE_SCRIPTS_DIR / "mod_readiness_builder.py"}" "{dump_dir}" --inspect-va 0x00433391',
        f'python "{PIPELINE_SCRIPTS_DIR / "mod_readiness_builder.py"}" "{dump_dir}" --inspect-func EScene::CheckObjectVisible --filter-const 20.0',
        f'python "{PIPELINE_SCRIPTS_DIR / "mod_readiness_builder.py"}" "{dump_dir}" --inspect-func EScene::CheckObjectVisible --filter-offset 0x78c',
        "```",
    ])
    atlas_md_path.parent.mkdir(parents=True, exist_ok=True)
    atlas_md_path.write_text("\n".join(lines) + "\n", encoding="utf-8")


def _compute_site_hook(insns: list[tuple[int, int | None, bytes, str, str]], idx: int) -> dict[str, Any]:
    start_va = insns[idx][0]
    cum = 0
    expected = start_va
    stolen_b = bytearray()
    stolen_s: list[str] = []
    pcrel = False
    ok = True
    for j in range(idx, min(idx + 8, len(insns))):
        if cum >= 5:
            break
        va, _fo, raw, mnem, ops = insns[j]
        if va != expected:
            ok = False
            break
        cum += len(raw)
        expected = va + len(raw)
        stolen_b.extend(raw)
        stolen_s.append(f"{mnem} {ops}".strip())
        if is_pcrel_branch_or_call(raw, mnem):
            pcrel = True
    if not ok or cum < 5:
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


def run_surgical_inspect(
    dump_dir: Path,
    bin_path: Path | None,
    inspect_va: str | None,
    inspect_func: str | None,
    filter_offset: str | None,
    filter_const: float | None,
    filter_call: str | None,
    filter_jcc: bool,
    window: int,
    max_hits: int,
) -> int:
    fidx = json.loads((dump_dir / "functions_index.json").read_text(encoding="utf-8"))
    fn_list = fidx if isinstance(fidx, list) else fidx.get("functions", [])
    sym_path = dump_dir / "macro" / "symbols.json"
    mr_path = dump_dir / "macro" / "mod_readiness.json"
    symbols = json.loads(sym_path.read_text(encoding="utf-8")) if sym_path.exists() else {}
    mr_data = json.loads(mr_path.read_text(encoding="utf-8")) if mr_path.exists() else {}
    img_base = parse_int_auto(mr_data.get("meta", {}).get("image_base", "0x00400000"))
    pe_secs = mr_data.get("pe_sections", [])

    def eff_fo(va_i: int, fo_i: int | None) -> int:
        if fo_i is not None:
            return fo_i
        calc = va_to_file_offset(va_i, img_base, pe_secs)
        return calc if calc is not None else 0

    sym_funcs = {parse_int_auto(k): v for k, v in symbols.get("functions", {}).items()}
    num_by_va = {parse_int_auto(c["rdata_va"]): c for c in mr_data.get("numeric_constants", [])}
    iat_by_va = {parse_int_auto(v["iat_va"]): k for k, v in mr_data.get("iat_slots", {}).items()}

    sorted_fns: list[tuple[int, int, str]] = []
    for item in fn_list:
        va = parse_int_auto(item["address"])
        sz = int(item.get("size", 0))
        nm = sym_funcs.get(va, item.get("name", f"FUN_{va:08x}"))
        sorted_fns.append((va, sz, nm))
    sorted_fns.sort()
    starts = [x[0] for x in sorted_fns]

    target_fva: int | None = None
    target_fsz: int = 0
    target_fnm: str = ""
    q_va: int | None = None

    if inspect_va:
        q_va = parse_int_auto(inspect_va)
        idx = bisect.bisect_right(starts, q_va) - 1
        if idx < 0 or not (sorted_fns[idx][0] <= q_va < sorted_fns[idx][0] + max(sorted_fns[idx][1], 1)):
            print(f"[Inspect] VA 0x{q_va:08x} is outside all indexed functions in {dump_dir}", file=sys.stderr)
            return 1
        target_fva, target_fsz, target_fnm = sorted_fns[idx]
    elif inspect_func:
        qf = inspect_func.strip().lower()
        if qf.startswith("0x") or all(c in "0123456789abcdef" for c in qf) and len(qf) >= 6:
            cand_va = parse_int_auto(qf if qf.startswith("0x") else f"0x{qf}")
            idx = bisect.bisect_right(starts, cand_va) - 1
            if idx >= 0 and sorted_fns[idx][0] <= cand_va < sorted_fns[idx][0] + max(sorted_fns[idx][1], 1):
                target_fva, target_fsz, target_fnm = sorted_fns[idx]
        if target_fva is None:
            exact = [x for x in sorted_fns if x[2].lower() == qf]
            sub = exact or [x for x in sorted_fns if qf in x[2].lower()]
            if not sub:
                print(f"[Inspect] No function matching '{inspect_func}'", file=sys.stderr)
                return 1
            target_fva, target_fsz, target_fnm = sub[0]
            if len(sub) > 1 and not exact:
                print(f"[Inspect] Matched {len(sub)} functions; showing {target_fnm} (0x{target_fva:08x}):")

    assert target_fva is not None
    disasm_dir = dump_dir / "disasm"
    asm_matches = list(disasm_dir.glob(f"*_{target_fva:08x}.asm"))
    if not asm_matches:
        print(f"[Inspect] Disassembly file not found for 0x{target_fva:08x}", file=sys.stderr)
        return 1

    insns = parse_asm_file(asm_matches[0])
    fc = mr_data.get("function_contracts", {}).get(f"0x{target_fva:08x}", {})
    eh = fc.get("entry_hook", {})
    print(
        f"=== [SURGICAL SITE INSPECTOR] {target_fnm} @ 0x{target_fva:08x} ({target_fsz}B) | "
        f"ABI: {fc.get('calling_convention', '?')} (ret={fc.get('ret_stack_bytes')}) | "
        f"EntryHook: 5B+{eh.get('nop_pad')}nop [{eh.get('assert_bytes')}] pcrel={eh.get('pcrel_in_stolen')} ==="
    )

    if q_va is not None:
        hit_idx = 0
        for i, (iva, _fo, raw, _m, _o) in enumerate(insns):
            if iva <= q_va < iva + max(len(raw), 1):
                hit_idx = i
                break
        iva, fo, raw, mnem, ops = insns[hit_idx]
        intra = q_va - iva
        sh = _compute_site_hook(insns, hit_idx)
        print(
            f"Target Site : 0x{q_va:08x} -> Insn @ 0x{iva:08x}{f' (+{intra}B mid-insn operand!)' if intra else ''} "
            f"(File +0x{eff_fo(iva, fo):06x} | {len(raw)}B: {' '.join(f'{b:02X}' for b in raw)}) | {mnem} {ops}"
        )
        if sh.get("hookable_5b"):
            print(
                f"5B Splice   : WriteJmp(0x{iva:08x}, Stub, {sh['nop_pad']}) -> resume {sh['resume_va']} | "
                f"Assert=[{sh['assert_bytes']}] | Stolen=[{sh['stolen_insns']}] | pcrel={sh['pcrel_in_stolen']}"
            )
        for hm in HEX_ADDR_RE.finditer(ops):
            ova = int(hm.group(1), 16)
            dpos = find_va_operand_offset(raw, ova)
            if dpos is not None:
                extra = ""
                if ova in num_by_va:
                    nc = num_by_va[ova]
                    extra = f" ({nc['type']}={nc['value']}, xrefs={nc['xref_count']}, shared_hazard={nc['shared_hazard']})"
                elif ova in iat_by_va:
                    extra = f" (IAT {iat_by_va[ova]})"
                elif ova in sym_funcs:
                    extra = f" ({sym_funcs[ova]})"
                print(f"Operand VA  : 0x{ova:08x} encoded at disp_va=0x{iva + dpos:08x} (+{dpos}B){extra}")
        lo = max(0, hit_idx - window)
        hi = min(len(insns), hit_idx + window + 1)
        print("Window:")
        for j in range(lo, hi):
            jva, jfo, jraw, jmn, jop = insns[j]
            mark = ">>" if j == hit_idx else "  "
            print(f" {mark} 0x{jva:08x} (+0x{eff_fo(jva, jfo):06x}) | {' '.join(f'{b:02X}' for b in jraw):<24} | {jmn:<7} {jop}")
        return 0

    want_off = parse_int_auto(filter_offset) if filter_offset else None
    want_call = filter_call.lower() if filter_call else None
    hits: list[int] = []
    for i, (iva, _fo, raw, mnem, ops) in enumerate(insns):
        matched = False
        if want_off is not None:
            for dm in DISP_HEX_RE.finditer(ops.lower()):
                if int(dm.group(3), 16) == want_off:
                    matched = True
                    break
        if filter_const is not None and not matched:
            for hm in HEX_ADDR_RE.finditer(ops):
                ova = int(hm.group(1), 16)
                if ova in num_by_va and abs(float(num_by_va[ova]["value"]) - filter_const) <= max(1e-4, abs(filter_const) * 0.01):
                    matched = True
                    break
        if want_call is not None and mnem == "call" and not matched:
            annot = ops.lower()
            for hm in HEX_ADDR_RE.finditer(ops):
                ova = int(hm.group(1), 16)
                annot += " " + sym_funcs.get(ova, "").lower() + " " + iat_by_va.get(ova, "").lower()
            if want_call in annot:
                matched = True
        if filter_jcc and is_pcrel_branch_or_call(raw, mnem) and mnem != "call":
            matched = True
        if want_off is None and filter_const is None and want_call is None and not filter_jcc:
            # Default summary mode: show calls, `.rdata` numeric constants, and high struct offsets (`>= 0x40`)
            for hm in HEX_ADDR_RE.finditer(ops):
                ova = int(hm.group(1), 16)
                if ova in num_by_va or mnem == "call":
                    matched = True
            for dm in DISP_HEX_RE.finditer(ops.lower()):
                if dm.group(1) != "ebp" and dm.group(1) != "esp" and int(dm.group(3), 16) >= 0x40:
                    matched = True
        if matched:
            hits.append(i)

    print(f"Matched {len(hits)} instruction site(s) (showing up to {max_hits}):")
    for idx_h in hits[:max_hits]:
        iva, fo, raw, mnem, ops = insns[idx_h]
        sh = _compute_site_hook(insns, idx_h)
        notes: list[str] = []
        for hm in HEX_ADDR_RE.finditer(ops):
            ova = int(hm.group(1), 16)
            dpos = find_va_operand_offset(raw, ova)
            d_str = f"disp_va=0x{iva + dpos:08x}" if dpos is not None else ""
            if ova in num_by_va:
                nc = num_by_va[ova]
                notes.append(f"{nc['type']}={nc['value']} ({d_str}, xrefs={nc['xref_count']})")
            elif ova in sym_funcs:
                notes.append(f"callee={sym_funcs[ova]}")
            elif ova in iat_by_va:
                notes.append(f"iat={iat_by_va[ova]} ({d_str})")
        if sh.get("hookable_5b"):
            notes.append(f"WriteJmp_nop={sh['nop_pad']}")
        note_str = f"  // {' | '.join(notes)}" if notes else ""
        print(
            f"  0x{iva:08x} (+0x{eff_fo(iva, fo):06x}) | {' '.join(f'{b:02X}' for b in raw):<24} | {mnem:<7} {ops}{note_str}"
        )
    if len(hits) > max_hits:
        print(f"  ... ({len(hits) - max_hits} more hits; narrow with --filter-offset / --filter-const / --filter-call)")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Build Layer 4 Binary Modding & Hook Readiness Atlas or query surgical mid-function sites."
    )
    parser.add_argument("target", type=str, help="Game Silo title/folder or ghidra_dump path")
    parser.add_argument("--binary", "--exe", dest="binary", type=Path, default=None, help="Explicit path to PE .exe/.dll (auto-detected from blackbox/ if omitted)")
    parser.add_argument("--add-mod-section", type=Path, default=None, help="Append a clean isolated .mod PE section and write patched binary to this output path (never mutates blackbox/)")
    parser.add_argument("--mod-section-name", type=str, default=".mod", help="Section name for --add-mod-section (default: .mod)")
    parser.add_argument("--mod-section-size", type=str, default="0x2000", help="Section size in bytes for --add-mod-section (default: 0x2000)")
    parser.add_argument("--inspect-va", type=str, default=None, help="Inspect exact mid-function VA (or mid-instruction operand VA)")
    parser.add_argument("--inspect-func", type=str, default=None, help="Inspect surgical sites inside a function (by name or VA)")
    parser.add_argument("--filter-offset", type=str, default=None, help="Filter instructions accessing struct offset (e.g. 0x78c)")
    parser.add_argument("--filter-const", type=float, default=None, help="Filter instructions referencing float/double value (e.g. 20.0)")
    parser.add_argument("--filter-call", type=str, default=None, help="Filter CALL instructions matching substring")
    parser.add_argument("--filter-jcc", action="store_true", help="Filter conditional/unconditional branch instructions")
    parser.add_argument("--window", type=int, default=4, help="Context instruction window around --inspect-va (default: 4)")
    parser.add_argument("--max-hits", type=int, default=20, help="Max lines returned by --inspect-func (default: 20)")
    args = parser.parse_args()

    dump_dir, bin_path = resolve_silo_or_dump(args.target, args.binary)
    if args.add_mod_section:
        if bin_path is None or not bin_path.exists():
            print("[ERROR] Binary path required for --add-mod-section", file=sys.stderr)
            return 1
        if "blackbox" in [p.lower() for p in args.add_mod_section.resolve().parts]:
            print("[ERROR] Refusing to write --add-mod-section output inside read-only blackbox/!", file=sys.stderr)
            return 1
        info = append_pe_mod_section(
            in_exe=bin_path,
            out_exe=args.add_mod_section,
            section_name=args.mod_section_name,
            section_size=parse_int_auto(args.mod_section_size),
        )
        print(f"[ModSection] Added {info['section_name']} ({info['size_bytes']}B) @ VA {info['va_start']}..{info['va_end']} (File {info['file_offset']}) -> {info['output_exe']}")
        return 0
    if args.inspect_va or args.inspect_func:
        return run_surgical_inspect(
            dump_dir=dump_dir,
            bin_path=bin_path,
            inspect_va=args.inspect_va,
            inspect_func=args.inspect_func,
            filter_offset=args.filter_offset,
            filter_const=args.filter_const,
            filter_call=args.filter_call,
            filter_jcc=args.filter_jcc,
            window=args.window,
            max_hits=args.max_hits,
        )

    data = build_mod_readiness(dump_dir, bin_path)
    out_json = dump_dir / "macro" / "mod_readiness.json"
    out_caves = dump_dir / "macro" / "safe_caves.json"
    out_md = dump_dir / "macro" / "MOD_READINESS_ATLAS.md"
    out_json.parent.mkdir(parents=True, exist_ok=True)
    out_json.write_text(json.dumps(data, indent=2), encoding="utf-8")
    out_caves.write_text(json.dumps(data["safe_caves"], indent=2), encoding="utf-8")
    write_mod_readiness_markdown(out_md, data, dump_dir)

    m = data["meta"]
    print(
        f"[ModReadiness] {m['binary_name']} built in {m['build_seconds']}s -> {out_json.name} | "
        f"Hookable5B: {m['hookable_engine_functions_5b']}/{m['engine_functions']} ({m['hookable_engine_pct']}%) | "
        f"IAT: {m['iat_imports_indexed']} | Floats: {m['numeric_rdata_constants_indexed']} | "
        f"Caves(text/raw/data/bss): {m['code_caves_ready_count']}/{m['code_caves_raw_slack_count']}/"
        f"{m['data_caves_file_backed_count']}/{m['bss_caves_runtime_count']}"
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
