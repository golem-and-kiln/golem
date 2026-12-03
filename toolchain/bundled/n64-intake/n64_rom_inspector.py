#!/usr/bin/env python3
r"""
Nintendo 64 S0 ROM Inspector (`n64_rom_inspector.py`)
=====================================================
Zero-dependency read-only S0 intake tool for `.z64`, `.v64`, and `.n64` ROMs.
Normalizes byte-order in memory to big-endian `.z64`, extracts header metadata,
CIC chip (via IPL3 CRC32), strict MIPS `.text` size & code/overlay regions,
IDO vs GCC compiler fingerprint, compression/SDK markers, and optional JSON
and starter `splat64` YAML drafts.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import re
import struct
import sys
import zlib
from pathlib import Path
from typing import Any


CIC_BY_IPL3_CRC = {
    0x6170A4A1: "CIC-6101",
    0x90BB6CB5: "CIC-6102 / 7101",
    0x0B050EE0: "CIC-6103 / 7103",
    0x98BC2C86: "CIC-6105 / 7105",
    0xACC8580A: "CIC-6106 / 7106",
}

VALID_SPECIAL = frozenset((
    0, 2, 3, 4, 6, 7, 8, 9, 12, 13, 15, 16, 17, 18, 19, 20, 22, 23,
    24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39,
    42, 43, 44, 45, 46, 47, 56, 58, 59, 60, 62, 63,
))
VALID_MAJOR = frozenset((
    0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17,
    20, 21, 22, 23, 24, 25, 26, 27, 32, 33, 34, 35, 36, 37, 38, 39,
    40, 41, 42, 43, 44, 45, 46, 47, 49, 53, 55, 57, 61, 63,
))

ROM_EXTS = {".z64", ".v64", ".n64", ".rom"}


def to_z64(raw: bytes) -> tuple[bytes, str]:
    magic = raw[:4]
    if magic == b"\x80\x37\x12\x40":
        return raw, "z64 (big-endian)"
    if magic == b"\x37\x80\x40\x12":
        ba = bytearray(len(raw))
        ba[0::2] = raw[1::2]
        ba[1::2] = raw[0::2]
        return bytes(ba), "v64 (byte-swapped)"
    if magic == b"\x40\x12\x37\x80":
        ba = bytearray(len(raw))
        ba[0::4] = raw[3::4]
        ba[1::4] = raw[2::4]
        ba[2::4] = raw[1::4]
        ba[3::4] = raw[0::4]
        return bytes(ba), "n64 (little-endian)"
    raise ValueError(f"Unrecognized N64 ROM magic: {magic.hex()}")


def _is_mips_code_block(words: tuple[int, ...]) -> tuple[bool, int, int, int, int]:
    sp_ops = 0
    valid_jal = 0
    jr_ra = 0
    prolog = 0
    invalid = 0
    nops = 0
    move_or = 0
    move_addu = 0

    for w in words:
        if w == 0:
            nops += 1
            continue
        if w == 0x03E00008:
            jr_ra += 1
            continue
        op = w >> 26
        if op not in VALID_MAJOR:
            invalid += 1
            continue
        if op == 0:
            fn = w & 63
            if fn not in VALID_SPECIAL:
                invalid += 1
                continue
            if ((w >> 16) & 31) == 0 and ((w >> 6) & 31) == 0 and ((w >> 11) & 31) != 0:
                if fn == 0x25:
                    move_or += 1
                elif fn == 0x21:
                    move_addu += 1
        elif op == 3:
            tgt = w & 0x03FFFFFF
            if tgt < 0x00400000 or tgt >= 0x01C00000:
                valid_jal += 1
            else:
                invalid += 1
        elif op in (9, 25, 35, 43, 55, 63):
            if ((w >> 21) & 31) == 29:
                sp_ops += 1
                if op == 9 and ((w >> 16) & 31) == 29 and (w & 0x8000):
                    prolog += 1

    non_zero = len(words) - nops
    if non_zero < 32:
        return False, 0, 0, 0, 0
    is_code = (
        invalid <= max(3, int(non_zero * 0.03))
        and (sp_ops >= 3 or (valid_jal >= 2 and jr_ra >= 1) or (prolog >= 1 and valid_jal >= 1))
    )
    return is_code, prolog, jr_ra, move_or, move_addu


def inspect_rom(path: Path) -> dict[str, Any]:
    raw = path.read_bytes()
    if len(raw) < 0x2000:
        raise ValueError(f"{path.name}: file too small ({len(raw)} bytes)")

    z64, fmt = to_z64(raw)
    pi_cfg, clk, entry_pc, release, crc1, crc2 = struct.unpack_from(">IIIIII", z64, 0)
    title = z64[0x20:0x34].decode("ascii", errors="replace").rstrip("\x00 ")
    game_id = z64[0x3B:0x3F].decode("ascii", errors="replace")
    rom_ver = z64[0x3F]
    ipl3_crc = zlib.crc32(z64[0x40:0x1000]) & 0xFFFFFFFF
    cic = CIC_BY_IPL3_CRC.get(ipl3_crc, f"unknown (0x{ipl3_crc:08X})")

    mv = memoryview(z64)
    n_blocks = (len(z64) - 0x1000) // 1024
    text_kb = 0
    prologs = 0
    jr_ras = 0
    move_or = 0
    move_addu = 0
    ranges: list[tuple[int, int]] = []
    in_r = False
    r_start = 0

    for b in range(n_blocks):
        off = 0x1000 + b * 1024
        words = struct.unpack_from(">256I", mv, off)
        ok, pro, jr, mor, maddu = _is_mips_code_block(words)
        if ok:
            text_kb += 1
            prologs += pro
            jr_ras += jr
            move_or += mor
            move_addu += maddu
            if not in_r:
                r_start = off
                in_r = True
        else:
            if in_r:
                ranges.append((r_start, off))
                in_r = False
    if in_r:
        ranges.append((r_start, len(z64)))

    merged: list[tuple[int, int]] = []
    for s, e in ranges:
        if merged and s - merged[-1][1] <= 8192:
            merged[-1] = (merged[-1][0], e)
        else:
            merged.append((s, e))
    code_regions = [
        {"start": f"0x{s:06X}", "end": f"0x{e:06X}", "size_kb": (e - s) // 1024}
        for s, e in merged
        if (e - s) >= 8192
    ]

    if move_or + move_addu > 50:
        ratio = move_or / (move_or + move_addu)
        compiler = "IDO" if ratio > 0.75 else ("GCC" if ratio < 0.25 else f"Mixed({ratio:.2f})")
    else:
        compiler = "unknown"

    markers: list[str] = []
    for sig, label in (
        (b"Yaz0", "Yaz0"),
        (b"Yay0", "Yay0"),
        (b"MIO0", "MIO0"),
        (b"Nisitenma-Ichigo", "Nisitenma-Ichigo"),
        (b"RNC\x01", "RNC1"),
        (b"RNC\x02", "RNC2"),
        (b"inflate 1.", "zlib"),
    ):
        cnt = z64.count(sig)
        if cnt:
            markers.append(f"{label}({cnt})" if cnt > 1 else label)

    rsp_ucodes = sorted({
        m.group(0).decode("ascii", errors="ignore").strip()
        for m in re.finditer(rb"RSP (?:Gfx|SW|Audio)[^\x00\r\n]{4,72}", z64)
    })

    return {
        "file": str(path),
        "filename": path.name,
        "format": fmt,
        "rom_bytes": len(z64),
        "rom_mb": round(len(z64) / 1048576.0, 2),
        "z64_sha1": hashlib.sha1(z64).hexdigest(),
        "z64_md5": hashlib.md5(z64).hexdigest(),
        "title": title,
        "game_id": game_id,
        "revision": f"1.{rom_ver}",
        "entry_pc": f"0x{entry_pc:08X}",
        "release": f"0x{release:08X}",
        "clock_rate": f"0x{clk:08X}",
        "pi_bsd_dom1": f"0x{pi_cfg:08X}",
        "crc1": f"0x{crc1:08X}",
        "crc2": f"0x{crc2:08X}",
        "cic": cic,
        "text_kb": text_kb,
        "prologs_nonleaf": prologs,
        "jr_ra_count": jr_ras,
        "compiler_guess": compiler,
        "markers": markers,
        "rsp_ucodes": rsp_ucodes[:8],
        "code_regions": code_regions,
    }


def make_splat_draft(info: dict[str, Any]) -> str:
    stem = Path(info["filename"]).stem
    slug = re.sub(r"[^A-Za-z0-9_]+", "_", stem).strip("_").lower() or "game"
    cc = "IDO" if info["compiler_guess"] == "IDO" else "GCC"
    entry_pc = int(info["entry_pc"], 16)
    lines = [
        f"# Starter splat64 YAML generated by N64_Intake/n64_rom_inspector.py (S0)",
        f"# Title: {info['title']} ({info['game_id']} rev {info['revision']}, {info['cic']})",
        f"name: {info['title'] or stem}",
        f"sha1: {info['z64_sha1']}",
        "options:",
        f"  basename: {slug}",
        f"  target_path: baserom.z64",
        f"  base_path: .",
        f"  platform: n64",
        f"  compiler: {cc}",
        f"  find_file_boundaries: True",
        f"  use_legacy_include_asm: False",
        f"  ld_script_path: {slug}.ld",
        f"  symbol_addrs_path: symbol_addrs.txt",
        f"  undefined_funcs_auto_path: undefined_funcs_auto.txt",
        f"  undefined_syms_auto_path: undefined_syms_auto.txt",
        f"  asm_path: asm",
        f"  src_path: src",
        f"  asset_path: assets",
        "",
        "segments:",
        "  - name: header",
        "    type: header",
        "    start: 0x0",
        "  - name: boot",
        "    type: bin",
        "    start: 0x40",
    ]
    regs = info["code_regions"]
    if regs:
        first_s = int(regs[0]["start"], 16)
        first_e = int(regs[0]["end"], 16)
        lines.extend([
            "  - name: main",
            "    type: code",
            f"    start: 0x{first_s:X}",
            f"    vram: 0x{entry_pc:08X}",
            "    subsegments:",
            f"      - [0x{first_s:X}, asm]",
        ])
        cur = first_e
        for idx, reg in enumerate(regs[1:], 1):
            rs = int(reg["start"], 16)
            re_ = int(reg["end"], 16)
            if rs > cur:
                lines.append(f"  - [0x{cur:X}, bin, data_{idx:02d}]")
            lines.extend([
                f"  - name: code_region_{idx:02d}",
                "    type: code",
                f"    start: 0x{rs:X}",
                f"    vram: 0x80000000  # TODO: refine VRAM/overlay slot",
                "    subsegments:",
                f"      - [0x{rs:X}, asm]",
            ])
            cur = re_
        if cur < info["rom_bytes"]:
            lines.append(f"  - [0x{cur:X}, bin, tail_assets]")
    else:
        lines.append("  - [0x1000, bin, rom_body]")
    lines.append(f"  - [0x{info['rom_bytes']:X}]")
    return "\n".join(lines) + "\n"


def main() -> int:
    parser = argparse.ArgumentParser(description="Nintendo 64 S0 ROM Inspector & Splat YAML Drafter")
    parser.add_argument("target", type=Path, help="Path to .z64/.v64/.n64 ROM (or directory with --dir)")
    parser.add_argument("--dir", action="store_true", help="Inspect all N64 ROMs inside target directory")
    parser.add_argument("--json", type=Path, help="Write inspection report JSON to path")
    parser.add_argument("--splat-draft", type=Path, help="Write starter splat64 YAML (single-ROM mode)")
    args = parser.parse_args()

    if args.dir:
        if not args.target.is_dir():
            parser.error(f"Not a directory: {args.target}")
        roms = sorted(p for p in args.target.rglob("*") if p.is_file() and p.suffix.lower() in ROM_EXTS)
        results = [inspect_rom(p) for p in roms]
        results.sort(key=lambda r: r["text_kb"], reverse=True)
        print(f"Inspected {len(results)} N64 ROMs in {args.target}:")
        print(f"{'Title':<22} | {'ID':>4} | {'CC':>6} | {'.text KB':>8} | {'Prologs':>7} | {'jr $ra':>6} | File")
        print("-" * 96)
        for r in results:
            print(
                f"{r['title'][:22]:<22} | {r['game_id']:>4} | {r['compiler_guess']:>6} | "
                f"{r['text_kb']:8d} | {r['prologs_nonleaf']:7d} | {r['jr_ra_count']:6d} | {r['filename']}"
            )
        if args.json:
            args.json.parent.mkdir(parents=True, exist_ok=True)
            args.json.write_text(json.dumps(results, indent=2) + "\n", encoding="utf-8")
        return 0

    if not args.target.is_file():
        parser.error(f"ROM file not found: {args.target}")
    info = inspect_rom(args.target)
    print(f"File       : {info['filename']} ({info['rom_mb']} MiB, {info['format']})")
    print(f"Title / ID : {info['title']!r} | {info['game_id']} | Rev {info['revision']} | {info['cic']}")
    print(f"z64 SHA-1  : {info['z64_sha1']}")
    print(f"Entry PC   : {info['entry_pc']} | Compiler: {info['compiler_guess']}")
    print(f"MIPS .text : ~{info['text_kb']} KB | non-leaf prologs={info['prologs_nonleaf']} | jr $ra={info['jr_ra_count']}")
    print(f"Markers    : {', '.join(info['markers']) if info['markers'] else 'none'}")
    if info["rsp_ucodes"]:
        print(f"RSP Ucodes : {'; '.join(info['rsp_ucodes'])}")
    print(f"Code spans : {len(info['code_regions'])} region(s)")
    for reg in info["code_regions"][:6]:
        print(f"  - {reg['start']}..{reg['end']} ({reg['size_kb']} KB)")

    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps(info, indent=2) + "\n", encoding="utf-8")
        print(f"Wrote JSON : {args.json}")
    if args.splat_draft:
        args.splat_draft.parent.mkdir(parents=True, exist_ok=True)
        args.splat_draft.write_text(make_splat_draft(info), encoding="utf-8")
        print(f"Wrote Splat: {args.splat_draft}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
