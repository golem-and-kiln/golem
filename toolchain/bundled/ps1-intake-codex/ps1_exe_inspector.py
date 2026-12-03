#!/usr/bin/env python3
r"""
PlayStation 1 (PSX) S0 Disc & PS-X EXE Inspector (`ps1_exe_inspector.py`)
=========================================================================
Read-only Zero-Base S0 intake tool accepting either:
  - A PS1 CD image (raw 2352-byte Mode 2/1 .bin OR cooked 2048-byte .iso)
  - A standalone `PS-X EXE` executable (`SLUS_*`, `SLES_*`, `PSX.EXE`, etc.)

Extracts `SYSTEM.CNF`, ISO9660 file layout, `PS-X EXE` header fields (`pc0`,
`gp0`, `t_addr`, `t_size`, license region, SHA-1/SHA-256), Psy-Q SDK/compiler
fingerprints, and optionally writes JSON + starter `splat` YAML drafts.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import re
import struct
import sys
from pathlib import Path
from typing import Any, BinaryIO, Dict, List, Optional, Tuple

PSYQ_PATTERNS = [
    "LIBAPI", "LIBC2", "LIBC", "LIBETC", "LIBGPU", "LIBGS", "LIBGTE",
    "LIBCD", "LIBDS", "LIBSPU", "LIBSND", "LIBPRESS", "LIBPAD", "LIBCARD",
    "LIBMCRD", "LIBMATH", "LIBSN", "LIBHMD",
    "ClearOTag", "ClearOTagR", "DrawOTag", "DrawSync", "LoadImage", "VSync",
    "ResetGraph", "ResetCallback", "CdInit", "CdRead", "CdSearchFile",
    "DsInit", "DsRead", "SpuInit", "SsInit", "SsVabOpen", "DecDCTReset",
    "PadInitDirect", "PadStartCom", "MemCardInit", "InitCARD", "FlushCache",
]


def detect_sector_geometry(f: BinaryIO) -> Optional[Tuple[int, int]]:
    """Return (sector_stride, user_data_offset) or None if not ISO9660."""
    # Check raw 2352-byte sectors (Mode 2 data @ +24, Mode 1 data @ +16)
    f.seek(0)
    sec0 = f.read(16)
    if len(sec0) == 16 and sec0[:12] == b"\x00" + b"\xff" * 10 + b"\x00":
        mode = sec0[15]
        data_off = 24 if mode == 2 else 16
        f.seek(16 * 2352 + data_off)
        if f.read(6) == b"\x01CD001":
            return 2352, data_off

    # Check cooked 2048-byte ISO sectors
    f.seek(16 * 2048)
    if f.read(6) == b"\x01CD001":
        return 2048, 0
    return None


def read_iso_bytes(f: BinaryIO, start_lba: int, size: int, stride: int, data_off: int) -> bytes:
    if size <= 0:
        return b""
    n_sec = math.ceil(size / 2048)
    out = bytearray()
    for i in range(n_sec):
        f.seek((start_lba + i) * stride + data_off)
        out.extend(f.read(2048))
    return bytes(out[:size])


def walk_iso_files(f: BinaryIO, stride: int, data_off: int) -> Tuple[str, List[Tuple[str, int, int]]]:
    pvd = read_iso_bytes(f, 16, 2048, stride, data_off)
    if len(pvd) < 200 or pvd[:6] != b"\x01CD001":
        raise ValueError("Invalid ISO9660 Primary Volume Descriptor at LBA 16.")

    vol_id = pvd[40:72].decode("ascii", errors="replace").strip()
    root_rec = pvd[156 : 156 + 34]
    root_lba = struct.unpack_from("<I", root_rec, 2)[0]
    root_len = struct.unpack_from("<I", root_rec, 10)[0]

    files: List[Tuple[str, int, int]] = []

    def _walk(lba: int, dsize: int, prefix: str = "", depth: int = 0) -> None:
        if depth > 8 or dsize <= 0 or dsize > 4_000_000:
            return
        data = read_iso_bytes(f, lba, dsize, stride, data_off)
        pos = 0
        while pos < len(data):
            rlen = data[pos]
            if rlen == 0:
                next_sec = ((pos // 2048) + 1) * 2048
                if next_sec >= len(data):
                    break
                pos = next_sec
                continue
            rec = data[pos : pos + rlen]
            if len(rec) < 34:
                break
            elba = struct.unpack_from("<I", rec, 2)[0]
            esz = struct.unpack_from("<I", rec, 10)[0]
            flags = rec[25]
            nlen = rec[32]
            raw_name = rec[33 : 33 + nlen]
            pos += rlen
            if raw_name in (b"\x00", b"\x01"):
                continue
            name = raw_name.decode("ascii", errors="replace").split(";")[0]
            full = f"{prefix}/{name}" if prefix else name
            if flags & 2:
                _walk(elba, esz, full, depth + 1)
            else:
                files.append((full, elba, esz))

    _walk(root_lba, root_len)
    return vol_id, files


def parse_system_cnf(text: str) -> Dict[str, str]:
    info: Dict[str, str] = {}
    for line in text.splitlines():
        clean = line.strip()
        if not clean or "=" not in clean:
            continue
        k, v = clean.split("=", 1)
        info[k.strip().upper()] = v.strip()
    return info


def parse_psx_exe(blob: bytes, name: str) -> Dict[str, Any]:
    if len(blob) < 0x800 or blob[:8] != b"PS-X EXE":
        raise ValueError(f"{name}: missing 'PS-X EXE' magic header.")

    pc0, gp0, t_addr, t_size = struct.unpack_from("<IIII", blob, 0x10)
    d_addr, d_size, b_addr, b_size = struct.unpack_from("<IIII", blob, 0x20)
    s_addr, s_size = struct.unpack_from("<II", blob, 0x30)
    license_raw = blob[0x4C:0xCC].split(b"\x00", 1)[0].decode("ascii", errors="replace").strip()

    body_text = blob[0x800:]
    # Fingerprint readable ASCII SDK / compiler hints without mutating or dumping binaries
    found_sdk = []
    for pat in PSYQ_PATTERNS:
        if pat.encode("ascii") in body_text or pat.lower().encode("ascii") in body_text:
            found_sdk.append(pat)

    rcs_ids = []
    for m in re.finditer(rb"\$Id:[^\x00\r\n]{4,100}\$", body_text):
        rcs_ids.append(m.group(0).decode("ascii", errors="replace"))
    compiler_hints = []
    for kw in (b"gcc", b"cygnus", b"SN Systems", b"CodeWarrior", b"Metrowerks", b"PSX"):
        if kw in body_text and kw.decode("ascii") not in compiler_hints:
            compiler_hints.append(kw.decode("ascii"))

    return {
        "exe_name": name,
        "file_size": len(blob),
        "sha1": hashlib.sha1(blob).hexdigest(),
        "sha256": hashlib.sha256(blob).hexdigest(),
        "pc0": f"0x{pc0:08X}",
        "gp0": f"0x{gp0:08X}",
        "t_addr": f"0x{t_addr:08X}",
        "t_size": t_size,
        "vram_end": f"0x{(t_addr + t_size):08X}",
        "d_addr": f"0x{d_addr:08X}",
        "d_size": d_size,
        "b_addr": f"0x{b_addr:08X}",
        "b_size": b_size,
        "s_addr": f"0x{s_addr:08X}",
        "s_size": s_size,
        "license": license_raw,
        "psyq_fingerprints": found_sdk[:25],
        "rcs_ids": rcs_ids[:10],
        "compiler_hints": compiler_hints,
    }


def make_splat_draft(exe_info: Dict[str, Any]) -> str:
    base = exe_info["exe_name"].split("/")[-1]
    t_size = exe_info["t_size"]
    end_off = 0x800 + t_size
    return f"""# Starter Splat YAML generated by PlayStation 1/utilities/PS1_Intake/ps1_exe_inspector.py (S0)
sha1: {exe_info["sha1"]}
options:
  basename: {base}
  target_path: rom/{base}
  base_path: .
  platform: psx
  compiler: GCC
  gp_value: {exe_info["gp0"]}
  ld_script_path: configs/{base}.ld
  symbol_addrs_path: configs/symbol_addrs.txt
  undefined_funcs_auto_path: configs/undefined_funcs_auto.txt
  undefined_syms_auto_path: configs/undefined_syms_auto.txt
  asm_path: asm/main
  src_path: src/main
  asset_path: assets/main
  o_as_suffix: True
  use_legacy_include_asm: False
  migrate_rodata_to_functions: True

segments:
  - name: header
    type: header
    start: 0x0
  - name: main
    type: code
    start: 0x800
    vram: {exe_info["t_addr"]}
    follows_vram: header
    subsegments:
      - [0x800, text]
      # Refine exact rodata / data / sdata / bss splits after S2 Ghidra & objdump survey
  - [0x{end_off:X}]
"""


def main() -> None:
    ap = argparse.ArgumentParser(description="PlayStation 1 S0 Disc & PS-X EXE Inspector")
    ap.add_argument("target", help="Path to PS1 .bin/.iso disc image OR standalone PS-X EXE binary")
    ap.add_argument("--json", default="", help="Optional output path for JSON inspection report")
    ap.add_argument("--splat-draft", default="", help="Optional output path for starter splat YAML")
    ap.add_argument("--max-files", type=int, default=20, help="Max ISO9660 file entries to print (default: 20)")
    args = ap.parse_args()

    tpath = Path(args.target)
    if not tpath.exists() or not tpath.is_file():
        sys.stderr.write(f"ERROR: Target file not found: {tpath}\n")
        sys.exit(1)

    report: Dict[str, Any] = {"target": str(tpath).replace("\\", "/")}

    with tpath.open("rb") as f:
        head = f.read(8)
        if head == b"PS-X EXE":
            f.seek(0)
            blob = f.read()
            report["input_kind"] = "psx_exe"
            report["boot_exe"] = parse_psx_exe(blob, tpath.name)
        else:
            geom = detect_sector_geometry(f)
            if not geom:
                sys.stderr.write("ERROR: Unrecognized file (neither 'PS-X EXE' nor Mode 1/2 ISO9660 CD001).\n")
                sys.exit(1)
            stride, data_off = geom
            vol_id, files = walk_iso_files(f, stride, data_off)
            report["input_kind"] = f"disc_{stride}"
            report["sector_stride"] = stride
            report["data_offset"] = data_off
            report["volume_id"] = vol_id
            report["iso_file_count"] = len(files)
            report["iso_files"] = [{"path": p, "lba": l, "size": s} for p, l, s in files]

            by_low = {p.lower(): (p, l, s) for p, l, s in files}
            cnf_data = {}
            if "system.cnf" in by_low:
                _, clba, csz = by_low["system.cnf"]
                cnf_txt = read_iso_bytes(f, clba, csz, stride, data_off).decode("ascii", errors="replace")
                cnf_data = parse_system_cnf(cnf_txt)
            report["system_cnf"] = cnf_data

            boot_val = cnf_data.get("BOOT", "cdrom:\\PSX.EXE;1")
            boot_rel = boot_val.replace("cdrom:", "").lstrip("\\/").split(";")[0].replace("\\", "/")
            boot_entry = by_low.get(boot_rel.lower())
            if not boot_entry:
                # Fallback search by basename
                bn = boot_rel.split("/")[-1].lower()
                for k, v in by_low.items():
                    if k.split("/")[-1] == bn:
                        boot_entry = v
                        break
            if boot_entry:
                bpath, blba, bsz = boot_entry
                exe_blob = read_iso_bytes(f, blba, bsz, stride, data_off)
                report["boot_exe"] = parse_psx_exe(exe_blob, bpath)
                report["boot_exe"]["lba"] = blba

    # Print bounded S0 summary (<= 55 lines)
    print("=" * 76)
    print(f"PS1 S0 INTAKE REPORT :: {tpath.name}")
    print(f"Input Kind : {report['input_kind']}")
    if "volume_id" in report:
        print(f"Volume ID  : {report['volume_id']} | Sector={report['sector_stride']}B (+{report['data_offset']}) | ISO Files={report['iso_file_count']}")
    if report.get("system_cnf"):
        cnf_line = " | ".join(f"{k}={v}" for k, v in report["system_cnf"].items())
        print(f"SYSTEM.CNF : {cnf_line}")
    if "boot_exe" in report:
        be = report["boot_exe"]
        lba_s = f" (LBA {be['lba']})" if "lba" in be else ""
        print(f"Boot EXE   : {be['exe_name']}{lba_s} | {be['file_size']:,} B")
        print(f"SHA-256    : {be['sha256']}")
        print(f"SHA-1      : {be['sha1']}")
        print(f"Entry/GP   : pc0={be['pc0']} | gp0={be['gp0']} | sp={be['s_addr']}")
        print(f"Load Span  : {be['t_addr']} .. {be['vram_end']} (t_size=0x{be['t_size']:X})")
        print(f"License    : {be['license']}")
        print(f"Psy-Q Hits : {', '.join(be['psyq_fingerprints']) or 'none detected'}")
        if be["rcs_ids"]:
            print(f"RCS $Id$   : {' ; '.join(be['rcs_ids'][:3])}")
    if "iso_files" in report:
        shown = report["iso_files"][: max(1, args.max_files)]
        print(f"\nISO9660 Root/Tree ({len(shown)}/{report['iso_file_count']} shown):")
        for ent in shown:
            print(f"  LBA {ent['lba']:6d} | {ent['size']:10,d} B | {ent['path']}")
    print("=" * 76)

    if args.json:
        jp = Path(args.json)
        jp.parent.mkdir(parents=True, exist_ok=True)
        jp.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
        print(f"[ps1_exe_inspector] Wrote JSON -> {jp}")

    if args.splat_draft and "boot_exe" in report:
        sp = Path(args.splat_draft)
        sp.parent.mkdir(parents=True, exist_ok=True)
        sp.write_text(make_splat_draft(report["boot_exe"]), encoding="utf-8")
        print(f"[ps1_exe_inspector] Wrote splat YAML draft -> {sp}")


if __name__ == "__main__":
    main()
