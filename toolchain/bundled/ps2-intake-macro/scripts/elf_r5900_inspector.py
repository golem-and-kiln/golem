#!/usr/bin/env python3
"""
elf_r5900_inspector.py — PlayStation 2 MIPS R5900 Emotion Engine ELF Analyzer
=============================================================================
Pure-Python zero-dependency analyzer for PlayStation 2 Boot ELFs (`SLUS_*`,
`SLES_*`, `SLPS_*`). Recovers:
  - ELF entry point (`e_entry`) & loadable segments (`PT_LOAD`)
  - Section map (`.text`, `.rodata`, `.data`, `.sdata`, `.sbss`, `.bss`, `.vu*`)
  - Exact `$gp` (Global Pointer) register base via `.reginfo` (`ri_gp_value`),
    `_gp` symbol, or `.sdata + 0x7FF0` ABI heuristic
  - Unstripped symbol table (`STT_FUNC` / `STT_OBJECT`) if left by studio linker
  - Fast `<0.2s` MIPS stack-frame prologue scan (`addiu $sp, $sp, -imm`)
  - Sony EE SDK (`sce*`) & middleware string fingerprint for Layer-2 quarantine

Outputs `elf_summary.json` and `ELF_ANATOMY_REPORT.md`.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import re
import struct
import sys
from pathlib import Path
from typing import Any

PROFILES_PATH = Path(__file__).resolve().parents[1] / "profiles" / "ps2_sdk_and_disc_db.json"
ASCII_STR_RE = re.compile(rb"[\x20-\x7e]{4,}")


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def read_cstring(blob: bytes, offset: int) -> str:
    if offset < 0 or offset >= len(blob):
        return ""
    end = blob.find(b"\x00", offset)
    if end == -1:
        end = len(blob)
    return blob[offset:end].decode("latin-1", errors="replace")


def analyze_ps2_elf(elf_path: Path) -> dict[str, Any]:
    data = elf_path.read_bytes()
    if len(data) < 52 or data[:4] != b"\x7fELF":
        raise ValueError(f"Not a valid ELF binary: {elf_path}")

    ei_class, ei_data = data[4], data[5]
    if ei_class != 1 or ei_data != 1:
        raise ValueError(f"Expected 32-bit Little-Endian PS2 ELF (got class={ei_class}, data={ei_data})")

    (
        e_type,
        e_machine,
        e_version,
        e_entry,
        e_phoff,
        e_shoff,
        e_flags,
        e_ehsize,
        e_phentsize,
        e_phnum,
        e_shentsize,
        e_shnum,
        e_shstrndx,
    ) = struct.unpack_from("<HHIIIIIHHHHHH", data, 16)

    segments: list[dict[str, Any]] = []
    for i in range(e_phnum):
        off = e_phoff + i * e_phentsize
        if off + 32 > len(data):
            break
        p_type, p_offset, p_vaddr, p_paddr, p_filesz, p_memsz, p_flags, p_align = struct.unpack_from(
            "<IIIIIIII", data, off
        )
        if p_type == 1:  # PT_LOAD
            segments.append(
                {
                    "index": i,
                    "vaddr": f"0x{p_vaddr:08x}",
                    "file_offset": f"0x{p_offset:08x}",
                    "file_size": p_filesz,
                    "mem_size": p_memsz,
                    "flags": (
                        ("R" if p_flags & 4 else "-")
                        + ("W" if p_flags & 2 else "-")
                        + ("X" if p_flags & 1 else "-")
                    ),
                }
            )
        elif p_type == 0x70000000 and p_filesz >= 24 and p_offset + 24 <= len(data):
            # PT_MIPS_REGINFO fallback
            pass

    shstrtab = b""
    if e_shoff and e_shnum and e_shstrndx < e_shnum:
        sh_off = e_shoff + e_shstrndx * e_shentsize
        if sh_off + 40 <= len(data):
            _, _, _, _, s_offset, s_size, *_ = struct.unpack_from("<IIIIIIIIII", data, sh_off)
            shstrtab = data[s_offset : s_offset + s_size]

    sections: list[dict[str, Any]] = []
    gp_value = 0
    gp_source = "unresolved"
    sdata_vaddr = 0
    symtab_sec: tuple[int, int, int, int] | None = None
    section_raw: list[tuple[str, int, int, int, int, int]] = []

    for i in range(e_shnum):
        off = e_shoff + i * e_shentsize
        if off + 40 > len(data):
            break
        (
            sh_name,
            sh_type,
            sh_flags,
            sh_addr,
            sh_offset,
            sh_size,
            sh_link,
            sh_info,
            sh_addralign,
            sh_entsize,
        ) = struct.unpack_from("<IIIIIIIIII", data, off)
        name = read_cstring(shstrtab, sh_name) if shstrtab else f"sec_{i}"
        section_raw.append((name, sh_type, sh_addr, sh_offset, sh_size, sh_link))
        if sh_size > 0 or name:
            sections.append(
                {
                    "index": i,
                    "name": name,
                    "vaddr": f"0x{sh_addr:08x}",
                    "file_offset": f"0x{sh_offset:08x}",
                    "size": sh_size,
                }
            )
        if name == ".reginfo" and sh_size >= 24 and sh_offset + 24 <= len(data):
            gp_value = struct.unpack_from("<I", data, sh_offset + 20)[0]
            gp_source = ".reginfo (ri_gp_value)"
        if name == ".sdata" and sh_addr:
            sdata_vaddr = sh_addr
        if sh_type == 2 and sh_entsize >= 16:  # SHT_SYMTAB
            symtab_sec = (sh_offset, sh_size, sh_entsize, sh_link)

    # Check PT_MIPS_REGINFO if .reginfo section was stripped
    if gp_value == 0:
        for i in range(e_phnum):
            off = e_phoff + i * e_phentsize
            if off + 32 <= len(data):
                p_type, p_offset, _, _, p_filesz, *_ = struct.unpack_from("<IIIIIIII", data, off)
                if p_type == 0x70000000 and p_filesz >= 24 and p_offset + 24 <= len(data):
                    gp_value = struct.unpack_from("<I", data, p_offset + 20)[0]
                    gp_source = "PT_MIPS_REGINFO"
                    break

    # Parse embedded symbol table if present (some PS2 ELFs ship unstripped!)
    func_symbols: list[dict[str, Any]] = []
    total_symbols = 0
    if symtab_sec is not None:
        sym_off, sym_sz, sym_ent, str_idx = symtab_sec
        str_blob = b""
        if 0 <= str_idx < len(section_raw):
            _, _, _, st_off, st_sz, _ = section_raw[str_idx]
            str_blob = data[st_off : st_off + st_sz]
        count = sym_sz // sym_ent
        total_symbols = count
        for idx in range(count):
            pos = sym_off + idx * sym_ent
            if pos + 16 > len(data):
                break
            st_name, st_value, st_size, st_info, st_other, st_shndx = struct.unpack_from(
                "<IIIBBH", data, pos
            )
            sname = read_cstring(str_blob, st_name)
            if sname in ("_gp", "_gp_disp") and st_value and gp_value == 0:
                gp_value = st_value
                gp_source = f"symtab ({sname})"
            st_type = st_info & 0x0F
            if st_type == 2 and st_value >= 0x00100000 and sname:  # STT_FUNC
                func_symbols.append(
                    {"name": sname, "vaddr": f"0x{st_value:08x}", "size": st_size}
                )

    if gp_value == 0 and sdata_vaddr:
        gp_value = (sdata_vaddr + 0x7FF0) & 0xFFFFFFFF
        gp_source = ".sdata + 0x7FF0 heuristic"

    # Estimate function count via MIPS stack-prologue scan (`addiu $sp, $sp, -N` => 0x27BDxxxx with negative imm)
    prologue_vas: list[str] = []
    exec_ranges: list[tuple[int, int, int]] = []
    for name, _, sh_addr, sh_offset, sh_size, _ in section_raw:
        if name in (".text", "text") and sh_size >= 4 and sh_offset + sh_size <= len(data):
            exec_ranges.append((sh_addr, sh_offset, sh_size))
    if not exec_ranges:
        for i in range(e_phnum):
            off = e_phoff + i * e_phentsize
            if off + 32 <= len(data):
                p_type, p_offset, p_vaddr, _, p_filesz, _, p_flags, _ = struct.unpack_from(
                    "<IIIIIIII", data, off
                )
                if p_type == 1 and (p_flags & 1) and p_filesz >= 4:
                    exec_ranges.append((p_vaddr, p_offset, p_filesz))

    for base_va, f_off, sz in exec_ranges:
        end = min(len(data) - 4, f_off + sz)
        for pos in range(f_off, end, 4):
            word = struct.unpack_from("<I", data, pos)[0]
            # addiu $sp, $sp, -imm  => opcode 0x09, rs=29, rt=29 => top 16 bits == 0x27BD and imm >= 0x8000
            if (word >> 16) == 0x27BD and (word & 0x8000):
                prologue_vas.append(f"0x{base_va + (pos - f_off):08x}")

    # SDK & engine string scan
    sdk_prefixes: list[str] = []
    if PROFILES_PATH.exists():
        prof = json.loads(PROFILES_PATH.read_text(encoding="utf-8"))
        for grp in prof.get("quarantine_sdk_prefixes", {}).values():
            sdk_prefixes.extend(grp)

    detected_sdk_hits: set[str] = set()
    interesting_paths: list[str] = []
    for m in ASCII_STR_RE.finditer(data):
        s = m.group(0).decode("latin-1", errors="ignore")
        for pfx in sdk_prefixes:
            if pfx in s and len(s) <= 80:
                detected_sdk_hits.add(pfx)
        if (
            any(ext in s.upper() for ext in ("CDROM0:", ".IRX", ".DAT", ".TIM", ".TM2", ".VAG", ".PSS"))
            and len(s) <= 96
            and len(interesting_paths) < 40
        ):
            if s not in interesting_paths:
                interesting_paths.append(s)

    return {
        "elf_name": elf_path.name,
        "size_bytes": len(data),
        "sha256": sha256_bytes(data),
        "e_machine": e_machine,
        "e_flags": f"0x{e_flags:08x}",
        "entry_point": f"0x{e_entry:08x}",
        "gp_value": f"0x{gp_value:08x}",
        "gp_source": gp_source,
        "is_unstripped": len(func_symbols) > 0,
        "symtab_total_entries": total_symbols,
        "symtab_function_count": len(func_symbols),
        "estimated_mips_stack_prologues": len(prologue_vas),
        "segments": segments,
        "sections": sections,
        "detected_sdk_markers": sorted(detected_sdk_hits),
        "sample_disc_and_asset_strings": interesting_paths[:25],
        "sample_unstripped_functions": func_symbols[:30],
    }


def write_anatomy_markdown(summary: dict[str, Any], out_md: Path) -> None:
    lines = [
        f"# PS2 MIPS R5900 ELF Anatomy Report — `{summary['elf_name']}`",
        "",
        f"- **SHA-256:** `{summary['sha256']}`",
        f"- **File Size:** `{summary['size_bytes']:,}` bytes",
        f"- **Entry Point (`e_entry`):** `{summary['entry_point']}`",
        f"- **Global Pointer (`$gp`):** `{summary['gp_value']}` *(via {summary['gp_source']})*",
        f"- **ELF Flags (`e_flags`):** `{summary['e_flags']}`",
        f"- **Embedded Symbol Table:** `{'UNSTRIPPED (' + str(summary['symtab_function_count']) + ' named functions!)' if summary['is_unstripped'] else 'Stripped retail ELF'}`",
        f"- **Fast MIPS Stack-Prologue Count (`addiu $sp, $sp, -N`):** `~{summary['estimated_mips_stack_prologues']:,}` functions",
        "",
        "## 1. Loadable Program Segments (`PT_LOAD`)",
        "",
        "| # | Virtual Address | File Offset | File Size | Mem Size | Perms |",
        "| :---: | :---: | :---: | ---: | ---: | :---: |",
    ]
    for seg in summary["segments"]:
        lines.append(
            f"| {seg['index']} | `{seg['vaddr']}` | `{seg['file_offset']}` | `{seg['file_size']:,}` | `{seg['mem_size']:,}` | `{seg['flags']}` |"
        )

    if summary["sections"]:
        lines.extend(
            [
                "",
                "## 2. ELF Section Headers",
                "",
                "| # | Name | Virtual Address | File Offset | Size (Bytes) |",
                "| :---: | :--- | :---: | :---: | ---: |",
            ]
        )
        for sec in summary["sections"]:
            lines.append(
                f"| {sec['index']} | `{sec['name']}` | `{sec['vaddr']}` | `{sec['file_offset']}` | `{sec['size']:,}` |"
            )

    lines.extend(
        [
            "",
            "## 3. Detected Sony EE SDK & Middleware Quarantine Markers",
            "",
            ", ".join(f"`{m}`" for m in summary["detected_sdk_markers"]) or "*None detected via ASCII scan*",
            "",
            "## 4. Sample Disc & Asset Reference Strings",
            "",
        ]
    )
    for s in summary["sample_disc_and_asset_strings"]:
        lines.append(f"- `{s}`")
    if not summary["sample_disc_and_asset_strings"]:
        lines.append("- *No `cdrom0:` / archive path strings matched.*")

    out_md.write_text("\n".join(lines) + "\n", encoding="utf-8")


def main() -> int:
    parser = argparse.ArgumentParser(description="Inspect a PlayStation 2 MIPS R5900 ELF binary.")
    parser.add_argument("elf", type=Path, help="Path to PS2 Boot ELF (e.g., SLUS_203.18)")
    parser.add_argument("-o", "--out-dir", type=Path, default=None, help="Directory for elf_summary.json & ELF_ANATOMY_REPORT.md")
    args = parser.parse_args()

    elf_path = args.elf.resolve()
    if not elf_path.exists():
        print(f"[ERROR] ELF file not found: {elf_path}", file=sys.stderr)
        return 1

    summary = analyze_ps2_elf(elf_path)
    out_dir = args.out_dir.resolve() if args.out_dir else elf_path.parent
    out_dir.mkdir(parents=True, exist_ok=True)

    json_path = out_dir / "elf_summary.json"
    md_path = out_dir / "ELF_ANATOMY_REPORT.md"
    json_path.write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    write_anatomy_markdown(summary, md_path)

    print(f"[R5900 ELF Inspector] {summary['elf_name']} | Entry={summary['entry_point']} | $gp={summary['gp_value']} | ~{summary['estimated_mips_stack_prologues']:,} fns")
    print(f"  -> Wrote {json_path}")
    print(f"  -> Wrote {md_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
