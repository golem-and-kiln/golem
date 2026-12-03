#!/usr/bin/env python3
"""Clean-room PS2 CHD Library Census: inspects SYSTEM.CNF, IOPRP/IRX, and Boot ELFs in-place."""
from __future__ import annotations

import argparse
from collections import Counter, defaultdict
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import re
import struct
import subprocess
import sys
import tempfile

SCRIPT_DIR = Path(__file__).resolve().parent
GOLEM_ROOT = Path(__file__).resolve().parents[4]
PS2_HUB = GOLEM_ROOT
CHD_PEEK = GOLEM_ROOT / "toolchain" / "bundled" / "ps2-chd" / "build" / "chd_iso_peek.exe"
SHARED_LIB_DIR = Path(os.environ.get("GOLEM_VAULT_DIR", str(GOLEM_ROOT / "vault"))) / "ps2"
DEFAULT_ROM_DIR = GOLEM_ROOT / "roms" / "ps2"
DEFAULT_OUT_MD = SHARED_LIB_DIR / "reports" / "PS2_LIBRARY_CENSUS.md"
DEFAULT_OUT_JSON = SHARED_LIB_DIR / "reports" / "PS2_LIBRARY_CENSUS.json"

IOPRP_RE = re.compile(r"IOPRP(\d+)", re.IGNORECASE)
GCC_COMMENT_RE = re.compile(rb"GCC:\s*\([^)]*\)\s*[0-9A-Za-z._-]+")
METROWERKS_RE = re.compile(rb"(?:Metrowerks|CodeWarrior|MW\s+C/C\+\+)", re.IGNORECASE)
SN_PRODG_RE = re.compile(rb"(?:SN\s+Systems|ProDG)", re.IGNORECASE)
LIB_VER_RE = re.compile(rb"(?:lib(?:graph|cdvd|pad|mc|dma|ipu|mpeg|vu0|scf)|IOPRP)\s*[0-9.]{3,}", re.IGNORECASE)

MIDDLEWARE_RULES: list[tuple[str, list[bytes], set[str]]] = [
    ("RenderWare", [b"RwEngine", b"RpWorld", b"RpClump", b"RpAtomic", b"RwStream", b"RenderWare"], {".rws", ".txd", ".dff", ".bsp"}),
    ("CRI ADX/Sofdec", [b"CRI ADX", b"CRISofdec", b"CRI Middleware", b"ADXF", b"CRI_ADXI", b"cri_adxi"], {".adx", ".afs", ".sfd", ".adp"}),
    ("Bink", [b"BinkOpen", b"RAD Game Tools", b"BinkSet"], {".bik"}),
    ("Miles Sound", [b"Miles Sound", b"AIL_open_stream", b"AIL_startup"], {".m3d", ".asi"}),
    ("Havok", [b"hkWorld", b"hkpRigidBody", b"hkRigidBody", b"Havok"], {".hkx"}),
    ("FMOD", [b"FSOUND_", b"FMOD"], set()),
    ("zlib", [b"inflate 1.", b"deflate 1."], set()),
    ("Lua", [b"lua_push", b"luaL_", b"Lua 4.", b"Lua 5."], {".lua", ".luc"}),
    ("idTech3/Q3", [b"Cvar_Get", b"Com_Printf", b"CL_Init", b"SV_Init", b"Cmd_AddCommand"], {".pk3", ".iwd"}),
    ("Treyarch/NGL", [b"nalAnim", b"nglInit", b"nglMesh", b"Treyarch"], set()),
    ("FromSoftware", [b"FSIOPSND", b"FromSoftware", b"FSIOP"], {".bnd"}),
    ("Pandemic", [b"Pandemic", b"ZeroEngine"], {".lvl"}),
    ("LithTech", [b"LithTech", b"ILTClient", b"ILTServer"], {".rez"}),
    ("Rockstar/Angel", [b"Angel Studios", b"rage::", b"audManager"], {".rpf"}),
    ("Free Radical", [b"Free Radical", b"TimeSplitters"], set()),
    ("EA/EAGL", [b"EAGL", b"SNDI", b"Electronic Arts"], {".viv", ".big"}),
    ("DNAS/Net", [b"sceDnas", b"DNAS"], set()),
]


def peek_list(chd_path: Path) -> tuple[str, int, str, list[tuple[str, int, int]]]:
    proc = subprocess.run(
        [str(CHD_PEEK), str(chd_path), "list"],
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    )
    if proc.returncode != 0:
        raise RuntimeError(proc.stderr.strip() or f"chd_iso_peek list failed ({proc.returncode})")
    media_type = "UNKNOWN"
    total_frames = 0
    vol_id = ""
    files: list[tuple[str, int, int]] = []
    for line in proc.stdout.splitlines():
        if line.startswith("# MEDIA "):
            parts = line.split(" ", 4)
            if len(parts) >= 4:
                media_type = parts[2]
                total_frames = int(parts[3])
            if len(parts) >= 5:
                vol_id = parts[4].strip()
        elif "\t" in line:
            p, lba_s, sz_s = line.split("\t", 2)
            files.append((p, int(lba_s), int(sz_s)))
    return media_type, total_frames, vol_id, files


def peek_extract(chd_path: Path, lba: int, size: int, dest: Path) -> None:
    proc = subprocess.run(
        [str(CHD_PEEK), str(chd_path), "extract", str(lba), str(size), str(dest)],
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    )
    if proc.returncode != 0:
        raise RuntimeError(proc.stderr.strip() or f"chd_iso_peek extract failed ({proc.returncode})")


def parse_system_cnf(text: str) -> dict[str, str]:
    out: dict[str, str] = {}
    for raw in text.splitlines():
        if "=" in raw:
            k, v = raw.split("=", 1)
            out[k.strip().upper()] = v.strip()
    return out


def normalize_cdrom_path(boot2: str) -> str:
    s = boot2.strip()
    s = re.sub(r"^cdrom\d*:", "", s, flags=re.IGNORECASE)
    s = s.replace("\\", "/").lstrip("/")
    if ";" in s:
        s = s.split(";", 1)[0]
    return s


def count_mips_prologues(buf: bytes) -> int:
    # Match addiu $sp, $sp, -imm16 -> opcode 0x27BDxxxx with bit 15 set (negative imm)
    cnt = 0
    for i in range(0, len(buf) - 3, 4):
        w = struct.unpack_from("<I", buf, i)[0]
        if (w & 0xFFFF8000) == 0x27BD8000:
            cnt += 1
    return cnt


def detect_compiler(blob: bytes, comment_bytes: bytes, combined_exec: bool = False) -> str:
    hits: list[str] = []
    search_buf = comment_bytes + b"\n" + blob
    m_gcc = sorted({m.decode("latin-1", errors="replace").strip() for m in GCC_COMMENT_RE.findall(search_buf)})
    if m_gcc:
        for g in m_gcc:
            hits.append(g.replace("GCC: (GNU) ", "gcc "))
    if METROWERKS_RE.search(search_buf):
        hits.append("CodeWarrior/MWCC")
    if SN_PRODG_RE.search(search_buf):
        hits.append("SN/ProDG")
    if not hits and comment_bytes:
        strs = [m.decode("latin-1", errors="replace").strip() for m in re.findall(rb"[\x20-\x7e]{4,48}", comment_bytes)]
        if strs:
            hits.append(strs[0])
    if not hits and combined_exec:
        hits.append("CodeWarrior/combined-seg (inferred)")
    if not hits:
        return "stripped/unknown"
    return "; ".join(dict.fromkeys(hits[:2]))


def infer_sdk_version(files: list[tuple[str, int, int]], elf_blob: bytes) -> str:
    ioprps = []
    for p, _, _ in files:
        m = IOPRP_RE.search(p)
        if m:
            ioprps.append(m.group(1))
    if not ioprps:
        for m in re.finditer(rb"IOPRP(\d+)", elf_blob, re.IGNORECASE):
            ioprps.append(m.group(1).decode("ascii"))
    if ioprps:
        # Pick highest version number found
        best = max(ioprps, key=lambda x: (len(x), x))
        if len(best) == 3:
            return f"{best[0]}.{best[1]}.{best[2]} (IOPRP{best})"
        if len(best) == 2:
            return f"{best[0]}.{best[1]} (IOPRP{best})"
        return f"IOPRP{best}"
    m_lib = LIB_VER_RE.search(elf_blob)
    if m_lib:
        return m_lib.group(0).decode("latin-1", errors="replace")
    return "unknown"


def inspect_elf(elf_path: Path) -> dict:
    data = elf_path.read_bytes()
    if len(data) < 52 or data[:4] != b"\x7fELF" or data[4] != 1 or data[5] != 1:
        raise ValueError("Not an ELF32-LE file")

    (
        _e_type, _e_machine, _e_ver, e_entry, e_phoff, e_shoff,
        _e_flags, _e_ehsize, e_phentsize, e_phnum, e_shentsize, e_shnum, e_shstrndx,
    ) = struct.unpack_from("<HHIIIIIHHHHHH", data, 16)

    text_size = 0
    rodata_size = 0
    data_size = 0
    bss_size = 0
    comment_bytes = b""
    func_sym_count = 0
    total_sym_count = 0
    has_shdrs = bool(e_shoff and e_shnum and e_shstrndx < e_shnum)
    text_bytes = b""

    if has_shdrs:
        sh_str = e_shoff + e_shstrndx * e_shentsize
        _, _, _, _, s_off, s_sz, *_ = struct.unpack_from("<IIIIIIIIII", data, sh_str)
        shstrtab = data[s_off : s_off + s_sz]

        def sh_name(idx: int) -> str:
            end = shstrtab.find(b"\x00", idx)
            return shstrtab[idx:end].decode("latin-1", errors="replace") if idx < len(shstrtab) else ""

        shdrs = []
        for i in range(e_shnum):
            off = e_shoff + i * e_shentsize
            if off + 40 > len(data):
                break
            fields = struct.unpack_from("<IIIIIIIIII", data, off)
            shdrs.append((sh_name(fields[0]), fields))

        combined_exec = False
        exec_shdr_bytes = b""
        exec_shdr_size = 0
        for name, f in shdrs:
            _, sh_type, sh_flags, _, sh_off, sh_sz, _, _, _, sh_entsize = f
            if name == ".text":
                text_size = sh_sz
                text_bytes = data[sh_off : sh_off + sh_sz]
            elif name == ".rodata":
                rodata_size = sh_sz
            elif name == ".data":
                data_size = sh_sz
            elif name in (".bss", ".sbss"):
                bss_size += sh_sz
            elif name == ".comment":
                comment_bytes = data[sh_off : sh_off + sh_sz]
            elif sh_type == 2 and sh_entsize >= 16:  # SHT_SYMTAB
                n = sh_sz // sh_entsize
                total_sym_count += n
                for j in range(n):
                    st_info = data[sh_off + j * sh_entsize + 12]
                    if (st_info & 0x0F) == 2:  # STT_FUNC
                        func_sym_count += 1
            if sh_type == 1 and (sh_flags & 0x4) and sh_sz > 0:
                exec_shdr_size += sh_sz
                exec_shdr_bytes += data[sh_off : sh_off + sh_sz]
                if (sh_flags & 0x7) == 0x7 and name in ("main", ""):
                    combined_exec = True

        if text_size == 0 and exec_shdr_size > 0:
            text_size = exec_shdr_size
            text_bytes = exec_shdr_bytes
    else:
        combined_exec = False
        # Fallback to PT_LOAD executable segment (or all PT_LOAD if PF_X is omitted)
        pt_loads = []
        for i in range(e_phnum):
            off = e_phoff + i * e_phentsize
            if off + 32 > len(data):
                break
            p_type, p_offset, _p_vaddr, _p_paddr, p_filesz, p_memsz, p_flags, _ = struct.unpack_from("<IIIIIIII", data, off)
            if p_type == 1:
                pt_loads.append((p_offset, p_filesz, p_memsz, p_flags))
        exec_loads = [seg for seg in pt_loads if seg[3] & 1]
        use_loads = exec_loads if exec_loads else pt_loads
        for p_offset, p_filesz, p_memsz, _ in use_loads:
            text_size += p_filesz
            text_bytes += data[p_offset : p_offset + p_filesz]
            bss_size += max(0, p_memsz - p_filesz)

    return {
        "elf_bytes": len(data),
        "entry": f"0x{e_entry:08X}",
        "has_shdrs": has_shdrs,
        "text_kb": round(text_size / 1024.0, 1),
        "rodata_kb": round(rodata_size / 1024.0, 1),
        "data_kb": round(data_size / 1024.0, 1),
        "bss_kb": round(bss_size / 1024.0, 1),
        "est_funcs": count_mips_prologues(text_bytes),
        "symtab_funcs": func_sym_count,
        "symtab_total": total_sym_count,
        "compiler": detect_compiler(data, comment_bytes, combined_exec=combined_exec),
        "raw_blob": data,
    }


def detect_middleware(files: list[tuple[str, int, int]], elf_blob: bytes) -> list[str]:
    exts = {Path(p).suffix.lower() for p, _, _ in files}
    names_blob = "\n".join(Path(p).name for p, _, _ in files).lower().encode("latin-1", errors="replace")
    low_blob = elf_blob.lower() + b"\n" + names_blob
    detected: list[str] = []
    for label, patterns, ext_hints in MIDDLEWARE_RULES:
        hit = bool(exts & ext_hints)
        if not hit:
            for pat in patterns:
                if pat.lower() in low_blob:
                    hit = True
                    break
        if hit:
            detected.append(label)
    if b"agesnd.irx" in names_blob and "Rockstar/Angel" not in detected:
        detected.append("Rockstar/Angel")
    if b"cri_adxi.irx" in names_blob and "CRI ADX/Sofdec" not in detected:
        detected.append("CRI ADX/Sofdec")
    if (b"eenetctl.irx" in names_blob or b"inet.irx" in names_blob) and "DNAS/Net" not in detected:
        detected.append("DNAS/Net")
    return detected


def run_shared_lib_scan(elf_path: Path) -> dict[str, int]:
    import contextlib
    import io

    if str(SCRIPT_DIR) not in sys.path:
        sys.path.insert(0, str(SCRIPT_DIR))
    import ps2_shared_lib  # type: ignore

    try:
        with contextlib.redirect_stdout(io.StringIO()):
            rep = ps2_shared_lib.cmd_scan(argparse.Namespace(elf=str(elf_path), out=None, json=True))
        c = rep.get("counts", {})
        return {
            "klib": c.get("klib_syscalls", 0),
            "sdk16": c.get("sdk_1.6_unique", 0),
            "sdk22": c.get("sdk_2.2_unique", 0),
            "sdk_ico": c.get("sdk_ico_unique", 0),
            "fromsoft": c.get("fromsoftware_ps2_unique", 0),
            "dedup_total": c.get("dedup_unique_addresses", 0),
        }
    except Exception:
        return {"klib": 0, "sdk16": 0, "sdk22": 0, "sdk_ico": 0, "fromsoft": 0, "dedup_total": 0}


def build_markdown(rows: list[dict], rom_dir: Path) -> str:
    now = datetime.now(timezone.utc).strftime("%Y-%m-%d %H:%M UTC")
    lines: list[str] = [
        "# PlayStation 2 Clean-Room Library Census",
        "",
        f"**Scanned:** `{rom_dir}` ({len(rows)} CHD images)  ",
        f"**Generated:** {now}  ",
        "**Clean-Room Guarantee:** Only metadata, symbol counts, compiler/SDK/middleware fingerprints, and `shared_library` match counts are recorded. Zero retail code or disc bytes are stored.",
        "",
        "---",
        "",
        "## 1. Master 24-Game Census",
        "",
        "| Title | Boot ELF | Media | SDK (`IOPRP`) | Compiler | `.text` | Est. Funcs | Symtab Funcs | `shared_lib` Hits | Engine / Middleware |",
        "| :--- | :--- | :--- | :--- | :--- | ---: | ---: | ---: | ---: | :--- |",
    ]
    for r in rows:
        mw = ", ".join(r["middleware"]) if r["middleware"] else "—"
        sl = r["shared_lib"]
        sl_str = f"{sl['dedup_total']} (k:{sl['klib']})" if sl else "0"
        lines.append(
            f"| {r['title']} | `{r['boot_id']}` | {r['media_type']} | {r['sdk']} | {r['compiler']} | "
            f"{r['text_kb']:.0f} KB | {r['est_funcs']} | {r['symtab_funcs']} | {sl_str} | {mw} |"
        )

    # Group by Sony SDK version
    by_sdk: dict[str, list[str]] = defaultdict(list)
    for r in rows:
        by_sdk[r["sdk"]].append(f"{r['title']} (`{r['boot_id']}`)")

    lines.extend(["", "## 2. By Sony SDK / `IOPRP` Version", ""])
    for sdk in sorted(by_sdk.keys()):
        lines.append(f"- **{sdk}** ({len(by_sdk[sdk])}): " + ", ".join(by_sdk[sdk]))

    # Group by Middleware / Engine
    by_mw: dict[str, list[str]] = defaultdict(list)
    for r in rows:
        for m in r["middleware"]:
            by_mw[m].append(r["title"])

    lines.extend(["", "## 3. By Detected Engine & Middleware", ""])
    for m in sorted(by_mw.keys(), key=lambda k: (-len(by_mw[k]), k)):
        lines.append(f"- **{m}** ({len(by_mw[m])}): " + ", ".join(by_mw[m]))

    # Unstripped symbol jackpots
    sym_games = [r for r in rows if r["symtab_funcs"] > 0]
    lines.extend(["", "## 4. Unstripped Debug Symbols (`.symtab`)", ""])
    if sym_games:
        for r in sorted(sym_games, key=lambda x: -x["symtab_funcs"]):
            lines.append(f"- **{r['title']}** (`{r['boot_id']}`): **{r['symtab_funcs']}** `STT_FUNC` symbols ({r['symtab_total']} total `.symtab` entries)")
    else:
        lines.append("- None of the scanned retail ELFs contain an unstripped `.symtab`.")

    lines.append("")
    return "\n".join(lines)


def main() -> int:
    parser = argparse.ArgumentParser(description="Run clean-room census across a folder of PS2 .chd files.")
    parser.add_argument("--dir", default=str(DEFAULT_ROM_DIR), help="Directory containing .chd files")
    parser.add_argument("--out-md", default=str(DEFAULT_OUT_MD))
    parser.add_argument("--out-json", default=str(DEFAULT_OUT_JSON))
    args = parser.parse_args()

    if not CHD_PEEK.is_file():
        print(f"[census] Missing chd_iso_peek.exe at {CHD_PEEK}", file=sys.stderr)
        return 2

    rom_dir = Path(args.dir)
    chds = sorted(p for p in rom_dir.iterdir() if p.is_file() and p.suffix.lower() == ".chd")
    if not chds:
        print(f"[census] No .chd files found in {rom_dir}", file=sys.stderr)
        return 2

    rows: list[dict] = []
    for chd in chds:
        title = chd.stem
        try:
            media_type, total_frames, vol_id, files = peek_list(chd)
            file_map = {p.lower(): (p, lba, sz) for p, lba, sz in files}
            if "system.cnf" not in file_map:
                raise RuntimeError("SYSTEM.CNF not found")

            with tempfile.TemporaryDirectory() as tmpdir:
                tmp = Path(tmpdir)
                _, cnf_lba, cnf_sz = file_map["system.cnf"]
                cnf_path = tmp / "SYSTEM.CNF"
                peek_extract(chd, cnf_lba, cnf_sz, cnf_path)
                cnf = parse_system_cnf(cnf_path.read_text(encoding="latin-1", errors="replace"))
                boot2 = cnf.get("BOOT2", "")
                boot_rel = normalize_cdrom_path(boot2)
                boot_key = boot_rel.lower()
                if boot_key not in file_map:
                    # Try basename match
                    bn = Path(boot_rel).name.lower()
                    matches = [v for k, v in file_map.items() if Path(k).name == bn]
                    if not matches:
                        raise RuntimeError(f"BOOT2 target '{boot_rel}' missing from disc")
                    orig_path, elf_lba, elf_sz = matches[0]
                else:
                    orig_path, elf_lba, elf_sz = file_map[boot_key]

                elf_path = tmp / Path(orig_path).name
                peek_extract(chd, elf_lba, elf_sz, elf_path)

                info = inspect_elf(elf_path)
                raw_blob = info.pop("raw_blob")
                sdk = infer_sdk_version(files, raw_blob)
                mw = detect_middleware(files, raw_blob)
                sl = run_shared_lib_scan(elf_path)
                irxs = sorted(Path(p).name for p, _, _ in files if p.lower().endswith(".irx"))

                # Check for secondary *.ELF engine binary on loader-stub discs
                boot_bn = Path(orig_path).name.lower()
                sec_candidates = sorted(
                    ((p, lba, sz) for p, lba, sz in files
                     if p.lower().endswith(".elf") and Path(p).name.lower() != boot_bn and sz >= 524288),
                    key=lambda x: -x[2],
                )
                secondary_info = None
                if sec_candidates:
                    sec_p, sec_lba, sec_sz = sec_candidates[0]
                    sec_path = tmp / Path(sec_p).name
                    try:
                        peek_extract(chd, sec_lba, sec_sz, sec_path)
                        if sec_path.read_bytes()[:4] == b"\x7fELF":
                            sec_info = inspect_elf(sec_path)
                            sec_blob = sec_info.pop("raw_blob")
                            sec_mw = detect_middleware(files, sec_blob)
                            sec_sl = run_shared_lib_scan(sec_path)
                            secondary_info = {"name": sec_p, "shared_lib": sec_sl, **sec_info}
                            mw = sorted(set(mw) | set(sec_mw))
                            if sec_info["text_kb"] > info["text_kb"]:
                                info["text_kb"] = sec_info["text_kb"]
                                info["est_funcs"] = sec_info["est_funcs"]
                                info["symtab_funcs"] = max(info["symtab_funcs"], sec_info["symtab_funcs"])
                                info["symtab_total"] = max(info["symtab_total"], sec_info["symtab_total"])
                                if info["compiler"] == "stripped/unknown" and sec_info["compiler"] != "stripped/unknown":
                                    info["compiler"] = sec_info["compiler"]
                            if sec_sl["dedup_total"] > sl["dedup_total"]:
                                sl = sec_sl
                    except Exception:
                        pass

                boot_label = Path(orig_path).name
                if secondary_info:
                    boot_label = f"{boot_label} -> {Path(secondary_info['name']).name}"

                rows.append({
                    "title": title,
                    "chd_mb": round(chd.stat().st_size / (1024 * 1024), 1),
                    "media_type": media_type,
                    "disc_mb": round((total_frames * 2048) / (1024 * 1024), 1),
                    "volume_id": vol_id,
                    "boot_id": boot_label,
                    "secondary_elf": secondary_info,
                    "ver": cnf.get("VER", ""),
                    "vmode": cnf.get("VMODE", ""),
                    "sdk": sdk,
                    "irx_count": len(irxs),
                    "irxs": irxs[:20],
                    "middleware": mw,
                    "shared_lib": sl,
                    **info,
                })
                print(f"[ok] {title:<48} | {boot_label:<26} | {sdk:<18} | text={info['text_kb']:.0f}KB | sl={sl['dedup_total']} | mw={','.join(mw[:3])}")
        except Exception as exc:
            print(f"[err] {title}: {exc}", file=sys.stderr)
            rows.append({
                "title": title,
                "boot_id": "ERROR",
                "media_type": "?",
                "sdk": "error",
                "compiler": str(exc),
                "text_kb": 0.0,
                "est_funcs": 0,
                "symtab_funcs": 0,
                "symtab_total": 0,
                "shared_lib": {"dedup_total": 0, "klib": 0},
                "middleware": [],
            })

    out_json = Path(args.out_json)
    out_json.parent.mkdir(parents=True, exist_ok=True)
    out_json.write_text(json.dumps({"scanned_at": datetime.now(timezone.utc).isoformat(), "games": rows}, indent=2) + "\n", encoding="utf-8")

    out_md = Path(args.out_md)
    out_md.parent.mkdir(parents=True, exist_ok=True)
    out_md.write_text(build_markdown(rows, rom_dir), encoding="utf-8")
    print(f"[census] Wrote {out_md} and {out_json}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
