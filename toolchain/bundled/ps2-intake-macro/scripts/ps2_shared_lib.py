#!/usr/bin/env python3
"""Clean-room PS2 Shared Function & Pattern Library CLI (`PlayStation 2/shared_library/`).

Two-layer clean-room knowledge base for MIPS R5900 Emotion Engine binaries:
  - Layer 1 (`sony_sdk/`): Kernel syscall tables + relocation-masked Sony PS2 SDK / CRT signatures.
  - Layer 2 (`studios/fromsoftware_ps2/`): FromSoftware PS2 engine fingerprints & C99 templates.

Strictly clean-room: zero retail ELFs, ROMs, ISOs, or unmasked retail byte slices are stored.
All variable link-time addresses are masked (`word & mask`) from ELF `.rel.text` entries.

Runs on Windows Python 3.13+ (pure stdlib ELF32 parser) and orchestrates the portable
`PS2Decomp` WSL2 toolchain in read-only bind mounts for clean-room C/ASM compilation into `/tmp/`.
"""
from __future__ import annotations

import argparse
import base64
from collections import Counter, defaultdict
from datetime import datetime, timezone
import io
import json
import os
from pathlib import Path
import re
import struct
import subprocess
import sys
import tarfile

GOLEM_ROOT = Path(__file__).resolve().parents[4]
SHARED_ROOT = Path(os.environ.get("GOLEM_VAULT_DIR", str(GOLEM_ROOT / "vault"))) / "ps2"
PS2_HUB = GOLEM_ROOT
QEMU_ROOT = PS2_HUB / "toolchain" / "ps2" / "ps2_qemu_toolchain"
GAMES_DIR = PS2_HUB / "semantic"
KFIV_ROOT = GAMES_DIR / "King's Field 4" / "kfiv-decomp"
ICO_ROOT = GAMES_DIR / "ICO" / "ico-decomp"
ER_ROOT = GAMES_DIR / "Eternal Ring" / "er-decomp"
MACRO_SIG_DB = SHARED_ROOT / "sony_sdk" / "sce_sdk22_masked_signatures.json"

KLIB_JSON = SHARED_ROOT / "sony_sdk" / "klib_syscalls.json"
SDK22_JSON = SHARED_ROOT / "sony_sdk" / "sdk_2.2_masked_sigs.json"
SDK_ICO_JSON = SHARED_ROOT / "sony_sdk" / "sdk_ico_masked_sigs.json"
SDK16_JSON = SHARED_ROOT / "sony_sdk" / "sdk_1.6_masked_sigs.json"
SDK_RODATA_JSON = SHARED_ROOT / "sony_sdk" / "sdk_rodata_anchors.json"
FROMSOFT_JSON = SHARED_ROOT / "studios" / "fromsoftware_ps2" / "engine_patterns.json"
FROMSOFT_SRC_JSON = SHARED_ROOT / "studios" / "fromsoftware_ps2" / "source_fingerprints.json"
MIDDLEWARE_JSON = SHARED_ROOT / "middleware" / "middleware_anchors.json"
INDEX_JSON = SHARED_ROOT / "INDEX.json"

VALID_IDENT = re.compile(r"^[A-Za-z_][A-Za-z0-9_]*$")
KCALL_RE = re.compile(r"^\s*KCALL\s+([A-Za-z_][A-Za-z0-9_]*)\s*,\s*(-?\d+)")
IRX_RE = re.compile(r"([A-Za-z0-9_]+\.IRX(?:;1)?)", re.IGNORECASE)
C_FUNC_DEF_RE = re.compile(
    r"(?m)^[A-Za-z_][A-Za-z0-9_\s\*]*?\b([A-Za-z_][A-Za-z0-9_]*)\s*\([^;{}]*\)\s*\{"
)
C_KEYWORDS = {"if", "while", "for", "switch", "return", "else", "sizeof"}

SHT_SYMTAB = 2
SHT_STRTAB = 3
SHT_RELA = 4
SHT_REL = 9

STB_LOCAL = 0
STB_GLOBAL = 1
STB_WEAK = 2

STT_NOTYPE = 0
STT_FUNC = 2

# MIPS ELF relocation types -> instruction word mask (0 bits = variable field)
MIPS_REL_MASKS = {
    2: 0x00000000,   # R_MIPS_32
    4: 0xFC000000,   # R_MIPS_26 (j / jal target)
    5: 0xFFFF0000,   # R_MIPS_HI16 (%hi imm16)
    6: 0xFFFF0000,   # R_MIPS_LO16 (%lo imm16)
    7: 0xFFFF0000,   # R_MIPS_GPREL16 ($gp-rel imm16)
    8: 0xFFFF0000,   # R_MIPS_LITERAL (.lit4/.lit8 $gp-rel imm16)
    9: 0xFFFF0000,   # R_MIPS_GOT16
    10: 0xFFFF0000,  # R_MIPS_PC16
    11: 0xFFFF0000,  # R_MIPS_CALL16
    12: 0x00000000,  # R_MIPS_GPREL32
}

AS_OLD_SHA = "296af123052ee39d175e5b3254102aafca105d4f6e975b351a13867f59b04019"
AS_GAME_SHA = "0e570f69f07956aa49f4ce4aa42bc296a07890fba0f4669e577834ab77350cd2"


def utc_now_iso() -> str:
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


# ---------------------------------------------------------------------------
# Pure stdlib ELF32 (little-endian MIPS) parser
# ---------------------------------------------------------------------------

def _read_cstr(blob: bytes, off: int) -> str:
    if off < 0 or off >= len(blob):
        return ""
    end = blob.find(b"\x00", off)
    if end < 0:
        end = len(blob)
    return blob[off:end].decode("utf-8", errors="replace")


def parse_elf32_sections(elf_path: Path) -> dict[str, dict]:
    data = elf_path.read_bytes()
    if len(data) < 52 or data[:4] != b"\x7fELF" or data[4] != 1 or data[5] != 1:
        raise ValueError(f"{elf_path}: not a little-endian ELF32 file")
    (
        _ident, _e_type, _e_machine, _e_ver, _e_entry, _e_phoff,
        e_shoff, _e_flags, _e_ehsize, _e_phentsize, _e_phnum,
        e_shentsize, e_shnum, e_shstrndx,
    ) = struct.unpack_from("<16sHHIIIIIHHHHHH", data, 0)
    if e_shoff == 0 or e_shnum == 0 or e_shstrndx >= e_shnum:
        raise ValueError(f"{elf_path}: missing ELF section headers")

    raw_shdrs = []
    for i in range(e_shnum):
        sh_off = e_shoff + i * e_shentsize
        fields = struct.unpack_from("<IIIIIIIIII", data, sh_off)
        raw_shdrs.append({
            "index": i,
            "sh_name": fields[0],
            "sh_type": fields[1],
            "sh_flags": fields[2],
            "sh_addr": fields[3],
            "sh_offset": fields[4],
            "sh_size": fields[5],
            "sh_link": fields[6],
            "sh_info": fields[7],
            "sh_addralign": fields[8],
            "sh_entsize": fields[9],
        })

    shstr_hdr = raw_shdrs[e_shstrndx]
    shstr_data = data[shstr_hdr["sh_offset"]:shstr_hdr["sh_offset"] + shstr_hdr["sh_size"]]
    by_name: dict[str, dict] = {}
    for s in raw_shdrs:
        name = _read_cstr(shstr_data, s["sh_name"])
        s["name"] = name
        s["data"] = b"" if s["sh_type"] == 8 else data[s["sh_offset"]:s["sh_offset"] + s["sh_size"]]
        by_name[name] = s
    by_name["_all"] = {"list": raw_shdrs}
    return by_name


def read_elf_text(elf_path: Path) -> tuple[int, bytes, bytes]:
    """Read (text_vaddr, code_bytes, rodata_or_data_bytes) from sectioned or stripped PT_LOAD PS2 ELFs."""
    data = elf_path.read_bytes()
    if len(data) < 52 or data[:4] != b"\x7fELF" or data[4] != 1 or data[5] != 1:
        raise ValueError(f"{elf_path}: not a little-endian ELF32 file")
    (
        _ident, _e_type, _e_machine, _e_ver, _e_entry, e_phoff,
        e_shoff, _e_flags, _e_ehsize, e_phentsize, e_phnum,
        _e_shentsize, e_shnum, e_shstrndx,
    ) = struct.unpack_from("<16sHHIIIIIHHHHHH", data, 0)

    if e_shoff != 0 and e_shnum > 0 and e_shstrndx < e_shnum:
        secs = parse_elf32_sections(elf_path)
        text = secs.get(".text")
        if text is not None and len(text["data"]) > 0:
            rodata = secs.get(".rodata")
            ro_blob = rodata["data"] if rodata else b""
            if not ro_blob:
                data_sec = secs.get(".data")
                ro_blob = data_sec["data"] if data_sec else b""
            return text["sh_addr"], text["data"], ro_blob

    # Stripped or CodeWarrior combined-segment ELF fallback: inspect PT_LOAD program headers
    exec_seg: tuple[int, bytes] | None = None
    ro_parts: list[bytes] = []
    if e_phoff != 0 and e_phnum > 0:
        for i in range(e_phnum):
            p_type, p_off, p_vaddr, _paddr, p_filesz, _memsz, p_flags, _align = struct.unpack_from(
                "<IIIIIIII", data, e_phoff + i * e_phentsize
            )
            if p_type != 1 or p_filesz == 0 or p_off + p_filesz > len(data):
                continue
            seg = data[p_off:p_off + p_filesz]
            ro_parts.append(seg)
            if (p_flags & 1) != 0 and exec_seg is None:
                exec_seg = (p_vaddr, seg)

    if exec_seg is None:
        raise ValueError(f"{elf_path}: missing both .text section and executable PT_LOAD segment")
    return exec_seg[0], exec_seg[1], b"\x00".join(ro_parts)


def extract_object_signatures(
    obj_path: Path,
    library: str,
    sdk_version: str,
    min_words: int = 5,
    min_unmasked_nonnop: int = 4,
    extra_meta: dict | None = None,
) -> list[dict]:
    """Extract exact `.rel.text`-masked function signatures from a compiled ELF32 `.o`."""
    secs = parse_elf32_sections(obj_path)
    all_secs = secs["_all"]["list"]
    text = secs.get(".text")
    symtab = secs.get(".symtab")
    if text is None or symtab is None or len(text["data"]) < min_words * 4:
        return []

    strtab_idx = symtab["sh_link"]
    if strtab_idx < 0 or strtab_idx >= len(all_secs):
        return []
    str_blob = all_secs[strtab_idx]["data"]
    text_idx = text["index"]
    tdata = text["data"]
    n_words_total = len(tdata) // 4
    text_words = struct.unpack_from(f"<{n_words_total}I", tdata, 0)

    # Build word mask array initialized to exact instruction match
    word_masks = [0xFFFFFFFF] * n_words_total
    for rel_sec in (secs.get(".rel.text"), secs.get(".rela.text")):
        if rel_sec is None:
            continue
        is_rela = rel_sec["sh_type"] == SHT_RELA
        stride = rel_sec["sh_entsize"] or (12 if is_rela else 8)
        rblob = rel_sec["data"]
        for off in range(0, len(rblob) - (stride - 1), stride):
            if is_rela:
                r_off, r_info, _addend = struct.unpack_from("<IIi", rblob, off)
            else:
                r_off, r_info = struct.unpack_from("<II", rblob, off)
            r_type = r_info & 0xFF
            w_idx = r_off // 4
            if 0 <= w_idx < n_words_total:
                word_masks[w_idx] &= MIPS_REL_MASKS.get(r_type, 0x00000000)

    # Collect defined `.text` symbols sorted by offset
    sym_stride = symtab["sh_entsize"] or 16
    sblob = symtab["data"]
    text_syms: list[tuple[int, int, int, int, str]] = []
    for off in range(0, len(sblob) - (sym_stride - 1), sym_stride):
        st_name, st_value, st_size, st_info, _other, st_shndx = struct.unpack_from("<IIIBBH", sblob, off)
        if st_shndx != text_idx:
            continue
        name = _read_cstr(str_blob, st_name)
        st_bind = st_info >> 4
        st_type = st_info & 0xF
        if not name or name.startswith((".", "$")) or not VALID_IDENT.match(name):
            continue
        text_syms.append((st_value, st_size, st_bind, st_type, name))

    text_syms.sort(key=lambda item: item[0])
    out: list[dict] = []
    for idx, (st_val, st_size, st_bind, st_type, name) in enumerate(text_syms):
        if st_bind not in (STB_GLOBAL, STB_WEAK) and st_type != STT_FUNC:
            continue
        if st_val % 4 != 0:
            continue
        next_val = len(tdata)
        for j in range(idx + 1, len(text_syms)):
            j_val, _jsz, j_bind, j_type, _jname = text_syms[j]
            if j_val > st_val and (j_bind in (STB_GLOBAL, STB_WEAK) or j_type == STT_FUNC):
                next_val = j_val
                break
        byte_size = st_size if st_size > 0 else (next_val - st_val)
        w_start = st_val // 4
        w_count = byte_size // 4
        if w_start + w_count > n_words_total:
            w_count = n_words_total - w_start
        if w_count < min_words:
            continue

        raw_words = list(text_words[w_start:w_start + w_count])
        masks = list(word_masks[w_start:w_start + w_count])

        # Trim trailing alignment zero-pads if `.s` lacked explicit `.size`
        if st_size == 0:
            while len(raw_words) > min_words and raw_words[-1] == 0 and raw_words[-2] == 0:
                raw_words.pop()
                masks.pop()
            if len(raw_words) < min_words:
                continue

        canon_words = [w & m for w, m in zip(raw_words, masks)]
        unmasked_nonnop = sum(
            1 for w, m in zip(canon_words, masks) if m == 0xFFFFFFFF and w != 0
        )
        if unmasked_nonnop < min_unmasked_nonnop:
            continue

        entry = {
            "name": name,
            "library": library,
            "sdk_version": sdk_version,
            "word_count": len(canon_words),
            "unmasked_words": unmasked_nonnop,
            "words": canon_words,
            "masks": masks,
        }
        if extra_meta:
            entry.update(extra_meta)
        out.append(entry)

    return out


# ---------------------------------------------------------------------------
# Layer 1A: Sony EE kernel klib syscall table
# ---------------------------------------------------------------------------

def cmd_harvest_klib(_args: argparse.Namespace | None = None) -> dict:
    klib_path = KFIV_ROOT / "src" / "sce" / "libkernl" / "klib.s"
    if not klib_path.exists():
        raise FileNotFoundError(f"Missing klib.s: {klib_path}")

    by_num: dict[int, list[str]] = defaultdict(list)
    ordered_entries: list[dict] = []
    for line in klib_path.read_text(encoding="utf-8", errors="replace").splitlines():
        m = KCALL_RE.match(line)
        if not m:
            continue
        name = m.group(1)
        num = int(m.group(2))
        if name not in by_num[num]:
            by_num[num].append(name)
        ordered_entries.append({"name": name, "syscall_num": num, "source": "sdk_2.2_klib"})

    # Sony SDK 1.6.x raw alarm syscall wrappers (wrapped by SetAlarm / ReleaseAlarm in SDK 1.6 intr.c)
    sdk16_extras = [
        ("_SetAlarm", 24),
        ("_ReleaseAlarm", 25),
        ("_iSetAlarm", -30),
        ("_iReleaseAlarm", -31),
    ]
    for name, num in sdk16_extras:
        if name not in by_num[num]:
            by_num[num].append(name)
        ordered_entries.append({"name": name, "syscall_num": num, "source": "sdk_1.6_intr"})

    doc = {
        "schema_version": 1,
        "generated_at": utc_now_iso(),
        "clean_room": True,
        "architecture": "MIPS R5900 EE Kernel Stub",
        "stub_pattern": {
            "description": "addiu $v1, $zero, IMM; syscall; jr $ra; nop",
            "words": [0x24030000, 0x0000000C, 0x03E00008, 0x00000000],
            "masks": [0xFFFF0000, 0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF],
            "stride_bytes": 16,
        },
        "unique_syscall_numbers": len(by_num),
        "entry_count": len(ordered_entries),
        "by_number": {str(k): v for k, v in sorted(by_num.items())},
        "entries": ordered_entries,
    }
    KLIB_JSON.parent.mkdir(parents=True, exist_ok=True)
    KLIB_JSON.write_text(json.dumps(doc, indent=2) + "\n", encoding="utf-8")
    print(f"[harvest-klib] wrote {len(ordered_entries)} entries ({len(by_num)} syscall nums) -> {KLIB_JSON}")
    return doc


# ---------------------------------------------------------------------------
# Layer 1B & Layer 2 WSL2 Clean-Room Harvesting (never writes inside kfiv/er)
# ---------------------------------------------------------------------------

def _win_to_wsl_path(p: Path) -> str:
    resolved = str(p.resolve())
    if len(resolved) >= 3 and resolved[1:3] == ":\\":
        drive = resolved[0].lower()
        rest = resolved[3:].replace("\\", "/")
        return f"/mnt/{drive}/{rest}"
    return resolved.replace("\\", "/")


def _run_wsl_script(bash_script: str) -> None:
    b64 = base64.b64encode(bash_script.replace("\r\n", "\n").encode("utf-8")).decode("ascii")
    proc = subprocess.run(
        ["wsl.exe", "-d", "PS2Decomp", "--", "bash", "-lc", f"echo '{b64}' | base64 -d | bash"],
        check=False,
    )
    if proc.returncode != 0:
        raise RuntimeError(f"WSL2 PS2Decomp harvest script failed with exit code {proc.returncode}")


def _compile_sce_tree_to_masked_sigs(
    sce_root: Path,
    base_incs: list[str],
    out_json: Path,
    tmp_root: Path,
    obj_subdir: str,
    sdk_version: str,
    source_project: str,
    unit_prefix: str,
    log_tag: str,
    extra_cflags: list[str] | None = None,
) -> None:
    """Compile a clean-room SCE tree with ee-gcc 2.9 and extract masked text signatures."""
    obj_root = tmp_root / obj_subdir
    obj_root.mkdir(parents=True, exist_ok=True)
    so_path = tmp_root / "period_obstack.so"
    cc_base = Path("/opt/ps2-decomp/cc")
    ee_gcc = cc_base / "ee-gcc2.9-991111" / "ee-gcc"
    gcc_lib = cc_base / "ee-gcc2.9-991111" / "gcc-lib" / "ee" / "2.9-ee-991111-01"
    as_old = cc_base / "ee-gcc2.9-991111" / "bin" / "as"
    as_sdk = cc_base / "ee-gcc2.96" / "bin" / "as"

    incs = list(base_incs)
    for d in sorted(sce_root.iterdir()):
        if d.is_dir():
            incs.append(f"-I{d}")

    env = {"LD_PRELOAD": str(so_path), "PATH": "/usr/local/bin:/usr/bin:/bin"}
    sources = sorted(list(sce_root.rglob("*.c")) + list(sce_root.rglob("*.s")))
    compiled_objs: list[tuple[Path, str, str]] = []
    skipped: list[str] = []

    for src in sources:
        rel = src.relative_to(sce_root)
        lib_name = rel.parts[0] if len(rel.parts) > 1 else "sce"
        use_old = lib_name in ("libc", "libm", "libgcc")
        assembler = as_old if use_old else as_sdk
        cflags = ["-O2", "-mips3", "-EL", "-nostdinc", "-G", "0", *(extra_cflags or [])]
        if use_old:
            cflags.append("-fno-builtin")

        out_o = obj_root / rel.with_suffix(rel.suffix + ".o")
        out_o.parent.mkdir(parents=True, exist_ok=True)

        if src.suffix == ".s":
            cmd = [str(assembler), "-EL", "-mcpu=5900", "-mabi=eabi", "-G", "0", "-o", str(out_o), str(src)]
            res = subprocess.run(cmd, env=env, capture_output=True, text=True)
        else:
            out_s = out_o.with_suffix(".s")
            cmd_cc = [str(ee_gcc), "-B", f"{gcc_lib}/", "-S", *cflags, *incs, "-o", str(out_s), src.name]
            res = subprocess.run(cmd_cc, cwd=str(src.parent), env=env, capture_output=True, text=True)
            if res.returncode == 0:
                cmd_as = [str(assembler), "-EL", "-mcpu=5900", "-mabi=eabi", "-G", "0", "-o", str(out_o), str(out_s)]
                res = subprocess.run(cmd_as, env=env, capture_output=True, text=True)

        unit_rel = f"{unit_prefix}/{rel.as_posix()}"
        if res.returncode == 0 and out_o.exists():
            compiled_objs.append((out_o, lib_name, unit_rel))
        else:
            skipped.append(unit_rel)

    all_sigs: list[dict] = []
    seen_names: set[str] = set()
    by_lib: Counter[str] = Counter()
    for obj_p, lib_name, unit_rel in compiled_objs:
        sigs = extract_object_signatures(
            obj_p,
            library=lib_name,
            sdk_version=sdk_version,
            min_words=5,
            min_unmasked_nonnop=4,
            extra_meta={"source_unit": unit_rel},
        )
        for s in sigs:
            key = s["name"]
            if key in seen_names:
                continue
            seen_names.add(key)
            by_lib[lib_name] += 1
            all_sigs.append(s)

    doc = {
        "schema_version": 1,
        "generated_at": utc_now_iso(),
        "clean_room": True,
        "source_project": source_project,
        "sdk_version": sdk_version,
        "compiled_units": len(compiled_objs),
        "skipped_units": len(skipped),
        "skipped_list": skipped[:25],
        "signature_count": len(all_sigs),
        "by_library": dict(sorted(by_lib.items())),
        "signatures": all_sigs,
    }
    out_json.parent.mkdir(parents=True, exist_ok=True)
    out_json.write_text(json.dumps(doc, indent=2) + "\n", encoding="utf-8")
    print(
        f"[{log_tag}] compiled {len(compiled_objs)}/{len(sources)} sce units "
        f"(skipped {len(skipped)}), extracted {len(all_sigs)} masked sigs -> {out_json}"
    )


def _harvest_kf4_sdk_in_wsl(kfiv_ws: Path, out_json: Path, tmp_root: Path) -> None:
    _compile_sce_tree_to_masked_sigs(
        sce_root=kfiv_ws / "src" / "sce",
        base_incs=[f"-I{kfiv_ws / 'include'}"],
        out_json=out_json,
        tmp_root=tmp_root,
        obj_subdir="sce_obj",
        sdk_version="2.2",
        source_project="kfiv-decomp (clean-room src/sce compiled via PS2Decomp)",
        unit_prefix="src/sce",
        log_tag="harvest-kf4-sdk",
    )


def _harvest_ico_sdk_in_wsl(ico_ws: Path, out_json: Path, tmp_root: Path) -> None:
    _compile_sce_tree_to_masked_sigs(
        sce_root=ico_ws / "sce",
        base_incs=[],
        out_json=out_json,
        tmp_root=tmp_root,
        obj_subdir="ico_sce_obj",
        sdk_version="ico-2.2",
        source_project="ico-decomp (clean-room sce/ compiled via PS2Decomp)",
        unit_prefix="sce",
        log_tag="harvest-ico-sdk",
        extra_cflags=["-DVERSION_PAL"],
    )


def _harvest_fromsoft_in_wsl(kfiv_ws: Path, er_ws: Path, out_json: Path, tmp_root: Path) -> None:
    obj_root = tmp_root / "fromsoft_obj"
    obj_root.mkdir(parents=True, exist_ok=True)
    so_path = tmp_root / "period_obstack.so"
    as_fill = tmp_root / "ee-as-2.9-fill"
    cc_base = Path("/opt/ps2-decomp/cc")
    ee_gcc = cc_base / "ee-gcc2.9-991111" / "ee-gcc"
    gcc_lib = cc_base / "ee-gcc2.9-991111" / "gcc-lib" / "ee" / "2.9-ee-991111-01"
    env = {"LD_PRELOAD": str(so_path), "PATH": "/usr/local/bin:/usr/bin:/bin"}

    targets: list[tuple[str, Path, Path, list[str]]] = []

    kfiv_incs = [f"-I{kfiv_ws / 'include'}", f"-I{kfiv_ws / 'src' / 'game'}"]
    for d in sorted((kfiv_ws / "src" / "sce").iterdir()):
        if d.is_dir():
            kfiv_incs.append(f"-I{d}")
    for sub in ("core", "gfx"):
        for src in sorted((kfiv_ws / "src" / "game" / sub).rglob("*.c")):
            targets.append(("King's Field 4", kfiv_ws, src, kfiv_incs))

    if er_ws.exists():
        er_incs = [f"-I{er_ws / 'include'}", f"-I{er_ws / 'src' / 'game'}"]
        for d in sorted((er_ws / "src" / "sce").iterdir()) if (er_ws / "src" / "sce").exists() else []:
            if d.is_dir():
                er_incs.append(f"-I{d}")
        for src in sorted((er_ws / "src" / "game").rglob("*.c")) if (er_ws / "src" / "game").exists() else []:
            targets.append(("Eternal Ring", er_ws, src, er_incs))

    compiled = 0
    skipped = 0
    all_sigs: list[dict] = []
    seen_names: set[str] = set()

    for game_title, ws_root, src, incs in targets:
        rel = src.relative_to(ws_root)
        tag = "kfiv" if game_title.startswith("King") else "er"
        out_o = obj_root / tag / rel.with_suffix(".c.o")
        out_s = out_o.with_suffix(".s")
        out_o.parent.mkdir(parents=True, exist_ok=True)
        cmd_cc = [
            str(ee_gcc), "-B", f"{gcc_lib}/", "-S",
            "-O2", "-mips3", "-EL", "-nostdinc", "-G", "8",
            *incs, "-o", str(out_s), src.name,
        ]
        res = subprocess.run(cmd_cc, cwd=str(src.parent), env=env, capture_output=True, text=True)
        if res.returncode == 0:
            cmd_as = [str(as_fill), "-EL", "-mcpu=5900", "-mabi=eabi", "-G", "8", "-o", str(out_o), str(out_s)]
            res = subprocess.run(cmd_as, env=env, capture_output=True, text=True)
        if res.returncode == 0 and out_o.exists():
            compiled += 1
            sigs = extract_object_signatures(
                out_o,
                library="fromsoftware_ps2",
                sdk_version="ee-gcc2.9",
                min_words=6,
                min_unmasked_nonnop=5,
                extra_meta={
                    "studio": "FromSoftware",
                    "source_game": game_title,
                    "source_unit": rel.as_posix(),
                },
            )
            for s in sigs:
                key = f"{tag}:{s['name']}"
                if key in seen_names:
                    continue
                seen_names.add(key)
                all_sigs.append(s)
        else:
            skipped += 1

    doc = {
        "schema_version": 1,
        "generated_at": utc_now_iso(),
        "clean_room": True,
        "studio": "FromSoftware",
        "compiler": "ee-gcc 2.9-991111 -O2 -G 8 (delay-slot fill)",
        "compiled_units": compiled,
        "skipped_units": skipped,
        "signature_count": len(all_sigs),
        "signatures": all_sigs,
    }
    out_json.parent.mkdir(parents=True, exist_ok=True)
    out_json.write_text(json.dumps(doc, indent=2) + "\n", encoding="utf-8")
    print(
        f"[harvest-fromsoft] compiled {compiled}/{len(targets)} core/gfx units "
        f"(skipped {skipped}), extracted {len(all_sigs)} patterns -> {out_json}"
    )


def _wsl_bootstrap_and_run(mode: str) -> None:
    import shlex
    shared_wsl = shlex.quote(_win_to_wsl_path(SHARED_ROOT))
    kfiv_wsl = shlex.quote(_win_to_wsl_path(KFIV_ROOT))
    ico_wsl = shlex.quote(_win_to_wsl_path(ICO_ROOT))
    er_wsl = shlex.quote(_win_to_wsl_path(ER_ROOT))
    obstack_src_wsl = shlex.quote(_win_to_wsl_path(ER_ROOT / "tools" / "period_obstack.c"))

    bash = f"""
set -euo pipefail
mkdir -p /workspace/ps2_shared /workspace/kfiv_ro /workspace/ico_ro /workspace/er_ro /tmp/ps2_lib_harvest
if ! mountpoint -q /workspace/ps2_shared; then
    mount --bind {shared_wsl} /workspace/ps2_shared
fi
if ! mountpoint -q /workspace/kfiv_ro; then
    mount --bind {kfiv_wsl} /workspace/kfiv_ro
fi
if [ -d {ico_wsl} ] && ! mountpoint -q /workspace/ico_ro; then
    mount --bind {ico_wsl} /workspace/ico_ro
fi
if ! mountpoint -q /workspace/er_ro; then
    mount --bind {er_wsl} /workspace/er_ro
fi

SO="/tmp/ps2_lib_harvest/period_obstack.so"
SRC={obstack_src_wsl}
if [ ! -f "$SO" ] || [ "$SRC" -nt "$SO" ]; then
    LIBC32=""
    for c in /lib/i386-linux-gnu/libc.so.6 /usr/lib/libc.so.6 /usr/lib32/libc.so.6 /lib/libc.so.6; do
        if [ -f "$c" ] && file -L "$c" | grep -q 'ELF 32-bit'; then LIBC32="$c"; break; fi
    done
    [ -n "$LIBC32" ] || {{ echo "No 32-bit libc found" >&2; exit 1; }}
    gcc -m32 -shared -fPIC -nostdlib -o "$SO" "$SRC" "$LIBC32"
fi

AS_OLD="/opt/ps2-decomp/cc/ee-gcc2.9-991111/bin/as"
AS_GAME="/tmp/ps2_lib_harvest/ee-as-2.9-fill"
if [ ! -x "$AS_GAME" ]; then
    cp "$AS_OLD" "$AS_GAME.tmp"
    [ "$(sha256sum "$AS_GAME.tmp" | cut -d' ' -f1)" = "{AS_OLD_SHA}" ] || exit 1
    printf '\\353' | dd of="$AS_GAME.tmp" bs=1 seek=$((0x20e0f)) conv=notrunc status=none
    [ "$(sha256sum "$AS_GAME.tmp" | cut -d' ' -f1)" = "{AS_GAME_SHA}" ] || exit 1
    chmod +x "$AS_GAME.tmp"
    mv -f "$AS_GAME.tmp" "$AS_GAME"
fi

python3 /workspace/ps2_shared/ps2_shared_lib.py --in-wsl "{mode}"
"""
    _run_wsl_script(bash)


def _qemu_is_ready() -> bool:
    return (
        sys.platform == "win32"
        and (QEMU_ROOT / "ps2_vm_client.py").exists()
        and (QEMU_ROOT / "rootfs.qcow2").exists()
        and (QEMU_ROOT / "qemu" / "qemu-system-x86_64.exe").exists()
    )


def _add_dir_files_to_tar(
    tf: tarfile.TarFile,
    src_root: Path,
    arc_prefix: str,
    exts: tuple[str, ...] | None = None,
) -> int:
    if not src_root.exists():
        return 0
    added = 0
    for p in sorted(src_root.rglob("*")):
        if not p.is_file():
            continue
        if exts and p.suffix.lower() not in exts:
            continue
        rel = p.relative_to(src_root).as_posix()
        ti = tarfile.TarInfo(name=f"{arc_prefix}/{rel}")
        st = p.stat()
        ti.size = st.st_size
        ti.mtime = st.st_mtime
        ti.mode = 0o755 if p.suffix == ".sh" else 0o644
        with p.open("rb") as fh:
            tf.addfile(ti, fh)
        added += 1
    return added


def _qemu_bootstrap_and_run(mode: str) -> None:
    if str(QEMU_ROOT) not in sys.path:
        sys.path.insert(0, str(QEMU_ROOT))
    import ps2_vm_client as vm

    was_running = vm.ping() is not None
    vm.start_vm(wait_timeout=90)
    try:
        bio = io.BytesIO()
        staged_files = 0
        with tarfile.open(fileobj=bio, mode="w:gz", format=tarfile.PAX_FORMAT) as tf:
            if mode in ("kf4-sdk", "both", "all"):
                staged_files += _add_dir_files_to_tar(tf, KFIV_ROOT / "include", "kfiv_ro/include")
                staged_files += _add_dir_files_to_tar(tf, KFIV_ROOT / "src" / "sce", "kfiv_ro/src/sce")
            if mode in ("ico-sdk", "all"):
                staged_files += _add_dir_files_to_tar(tf, ICO_ROOT / "sce", "ico_ro/sce")
            if mode in ("fromsoft", "both", "all"):
                staged_files += _add_dir_files_to_tar(tf, KFIV_ROOT / "src" / "game", "kfiv_ro/src/game", (".h",))
                for sub in ("core", "gfx"):
                    staged_files += _add_dir_files_to_tar(tf, KFIV_ROOT / "src" / "game" / sub, f"kfiv_ro/src/game/{sub}", (".c",))
                staged_files += _add_dir_files_to_tar(tf, ER_ROOT / "include", "er_ro/include")
                staged_files += _add_dir_files_to_tar(tf, ER_ROOT / "src" / "game", "er_ro/src/game")
            obstack_src = ER_ROOT / "tools" / "period_obstack.c"
            if obstack_src.exists():
                ti = tarfile.TarInfo(name="er_ro/tools/period_obstack.c")
                st = obstack_src.stat()
                ti.size = st.st_size
                ti.mtime = st.st_mtime
                ti.mode = 0o644
                with obstack_src.open("rb") as fh:
                    tf.addfile(ti, fh)
                staged_files += 1
            script_self = Path(__file__).resolve()
            ti = tarfile.TarInfo(name="ps2_shared/ps2_shared_lib.py")
            st = script_self.stat()
            ti.size = st.st_size
            ti.mtime = st.st_mtime
            ti.mode = 0o755
            with script_self.open("rb") as fh:
                tf.addfile(ti, fh)
            staged_files += 1

        resp, _ = vm.rpc("PUT_TAR", {"root": "ps2_harvest", "delete": []}, payload=bio.getvalue())
        if not resp.get("ok"):
            raise RuntimeError(f"QEMU stage PUT_TAR failed: {resp}")
        print(f"[ps2_qemu] staged {staged_files} clean-room files -> /tmp/work/repos/ps2_harvest")

        bash = f"""
set -euo pipefail
HBASE="/tmp/work/repos/ps2_harvest"
TMPH="/tmp/work/harvest"
mkdir -p "$TMPH" "$HBASE/ps2_shared/sony_sdk" "$HBASE/ps2_shared/studios/fromsoftware_ps2"

SO="$TMPH/period_obstack.so"
SRC="$HBASE/er_ro/tools/period_obstack.c"
if [ ! -f "$SO" ] || [ "$SRC" -nt "$SO" ]; then
    LIBC32=""
    for c in /lib/i386-linux-gnu/libc.so.6 /usr/lib/libc.so.6 /usr/lib32/libc.so.6 /lib/libc.so.6; do
        if [ -f "$c" ] && file -L "$c" | grep -q 'ELF 32-bit'; then LIBC32="$c"; break; fi
    done
    [ -n "$LIBC32" ] || {{ echo "No 32-bit libc found" >&2; exit 1; }}
    gcc -m32 -shared -fPIC -nostdlib -o "$SO" "$SRC" "$LIBC32"
fi

AS_OLD="/opt/ps2-decomp/cc/ee-gcc2.9-991111/bin/as"
AS_GAME="$TMPH/ee-as-2.9-fill"
if [ ! -x "$AS_GAME" ]; then
    cp "$AS_OLD" "$AS_GAME.tmp"
    [ "$(sha256sum "$AS_GAME.tmp" | cut -d' ' -f1)" = "{AS_OLD_SHA}" ] || exit 1
    printf '\\353' | dd of="$AS_GAME.tmp" bs=1 seek=$((0x20e0f)) conv=notrunc status=none
    [ "$(sha256sum "$AS_GAME.tmp" | cut -d' ' -f1)" = "{AS_GAME_SHA}" ] || exit 1
    chmod +x "$AS_GAME.tmp"
    mv -f "$AS_GAME.tmp" "$AS_GAME"
fi

/opt/ps2-decomp/venv/bin/python3 "$HBASE/ps2_shared/ps2_shared_lib.py" \\
    --in-wsl "{mode}" \\
    --kfiv-dir "$HBASE/kfiv_ro" \\
    --ico-dir "$HBASE/ico_ro" \\
    --er-dir "$HBASE/er_ro" \\
    --shared-dir "$HBASE/ps2_shared" \\
    --tmp-dir "$TMPH"
"""
        eresp, _ = vm.rpc("EXEC", {"cwd": "ps2_harvest", "cmd": bash}, timeout=1800.0)
        if eresp.get("stdout"):
            sys.stdout.write(eresp["stdout"])
        if eresp.get("stderr"):
            sys.stderr.write(eresp["stderr"])
        if not eresp.get("ok"):
            raise RuntimeError(f"QEMU harvest failed rc={eresp.get('returncode')}")

        want_pull = []
        if mode in ("kf4-sdk", "both", "all"):
            want_pull.append("ps2_shared/sony_sdk/sdk_2.2_masked_sigs.json")
        if mode in ("ico-sdk", "all"):
            want_pull.append("ps2_shared/sony_sdk/sdk_ico_masked_sigs.json")
        if mode in ("fromsoft", "both", "all"):
            want_pull.append("ps2_shared/studios/fromsoftware_ps2/engine_patterns.json")

        gresp, gpayload = vm.rpc("GET_TAR", {"root": "ps2_harvest", "paths": want_pull})
        if not gresp.get("ok"):
            raise RuntimeError(f"QEMU pull GET_TAR failed: {gresp}")
        target_map = {
            "ps2_shared/sony_sdk/sdk_2.2_masked_sigs.json": SDK22_JSON,
            "ps2_shared/sony_sdk/sdk_ico_masked_sigs.json": SDK_ICO_JSON,
            "ps2_shared/studios/fromsoftware_ps2/engine_patterns.json": FROMSOFT_JSON,
        }
        with tarfile.open(fileobj=io.BytesIO(gpayload), mode="r:gz") as tf:
            for m in tf.getmembers():
                if m.isfile() and m.name in target_map:
                    dest = target_map[m.name]
                    dest.parent.mkdir(parents=True, exist_ok=True)
                    with tf.extractfile(m) as sf:
                        dest.write_bytes(sf.read())
                    print(f"[ps2_qemu] pulled -> {dest}")
    finally:
        if not was_running:
            vm.stop_vm(15)


def cmd_harvest_kf4_sdk(_args: argparse.Namespace | None = None) -> None:
    if sys.platform == "win32":
        if _wsl_is_ready():
            _wsl_bootstrap_and_run("kf4-sdk")
        elif _qemu_is_ready():
            _qemu_bootstrap_and_run("kf4-sdk")
        else:
            raise RuntimeError("Neither WSL2 PS2Decomp nor Portable QEMU is ready on this host.")
    else:
        _harvest_kf4_sdk_in_wsl(Path("/workspace/kfiv_ro"), Path("/workspace/ps2_shared/sony_sdk/sdk_2.2_masked_sigs.json"), Path("/tmp/ps2_lib_harvest"))


def cmd_harvest_ico_sdk(_args: argparse.Namespace | None = None) -> None:
    if sys.platform == "win32":
        if not ICO_ROOT.exists():
            raise FileNotFoundError(f"Missing {ICO_ROOT}")
        if _wsl_is_ready():
            _wsl_bootstrap_and_run("ico-sdk")
        elif _qemu_is_ready():
            _qemu_bootstrap_and_run("ico-sdk")
        else:
            raise RuntimeError("Neither WSL2 PS2Decomp nor Portable QEMU is ready on this host.")
    else:
        _harvest_ico_sdk_in_wsl(Path("/workspace/ico_ro"), Path("/workspace/ps2_shared/sony_sdk/sdk_ico_masked_sigs.json"), Path("/tmp/ps2_lib_harvest"))


def cmd_harvest_fromsoft(_args: argparse.Namespace | None = None) -> None:
    if sys.platform == "win32":
        if _wsl_is_ready():
            _wsl_bootstrap_and_run("fromsoft")
        elif _qemu_is_ready():
            _qemu_bootstrap_and_run("fromsoft")
        else:
            raise RuntimeError("Neither WSL2 PS2Decomp nor Portable QEMU is ready on this host.")
    else:
        _harvest_fromsoft_in_wsl(
            Path("/workspace/kfiv_ro"),
            Path("/workspace/er_ro"),
            Path("/workspace/ps2_shared/studios/fromsoftware_ps2/engine_patterns.json"),
            Path("/tmp/ps2_lib_harvest"),
        )


# ---------------------------------------------------------------------------
# Layer 1C: Clean-Room SDK 1.6.x Hardware / COP2 / Wrapper Rules
# ---------------------------------------------------------------------------

def cmd_harvest_sdk16_rules(_args: argparse.Namespace | None = None) -> dict:
    # Exact R5900 COP2 (VU0/VU1 VI28 bit-set) and MMIO reset instruction rules (zero retail bytes)
    sigs = [
        {
            "name": "sceDevVu0Reset",
            "library": "libdev",
            "sdk_version": "1.6",
            "word_count": 3,
            "unmasked_words": 3,
            "rule_note": "cfc2.ni $2,$vi28; ori $2,$2,2; ctc2.ni $2,$vi28 (prologue COP2 VU0 reset sequence)",
            "words": [0x4842E000, 0x34420002, 0x48C2E000],
            "masks": [0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF],
        },
        {
            "name": "sceDevVu1Reset",
            "library": "libdev",
            "sdk_version": "1.6",
            "word_count": 3,
            "unmasked_words": 3,
            "rule_note": "cfc2.ni $2,$vi28; ori $2,$2,0x200; ctc2.ni $2,$vi28 (prologue COP2 VU1 reset sequence)",
            "words": [0x4842E000, 0x34420200, 0x48C2E000],
            "masks": [0xFFFFFFFF, 0xFFFFFFFF, 0xFFFFFFFF],
        },
        {
            "name": "sceFsReset",
            "library": "libkernl",
            "sdk_version": "1.6",
            "word_count": 4,
            "unmasked_words": 2,
            "rule_note": "lui $3,%hi(init_flag); daddu $2,$0,$0; jr $31; sw $0,%lo(init_flag)($3)",
            "words": [0x3C030000, 0x0000102D, 0x03E00008, 0xAC600000],
            "masks": [0xFFFF0000, 0xFFFFFFFF, 0xFFFFFFFF, 0xFFFF0000],
        },
    ]
    doc = {
        "schema_version": 1,
        "generated_at": utc_now_iso(),
        "clean_room": True,
        "sdk_version": "1.6",
        "signature_count": len(sigs),
        "signatures": sigs,
    }
    SDK16_JSON.parent.mkdir(parents=True, exist_ok=True)
    SDK16_JSON.write_text(json.dumps(doc, indent=2) + "\n", encoding="utf-8")
    print(f"[harvest-sdk16-rules] wrote {len(sigs)} SDK 1.6 rules -> {SDK16_JSON}")
    return doc


# ---------------------------------------------------------------------------
# Layer 1D & Layer 2B: Clean-Room Cross-Compiler String & Source Anchors
# ---------------------------------------------------------------------------

def _unescape_c_str(raw: str) -> str:
    out: list[str] = []
    i = 0
    n = len(raw)
    simple = {"n": "\n", "r": "\r", "t": "\t", "b": "\b", "f": "\f", "a": "\a", "v": "\v", "\\": "\\", '"': '"', "'": "'"}
    while i < n:
        ch = raw[i]
        if ch == "\\" and i + 1 < n:
            nxt = raw[i + 1]
            if nxt in simple:
                out.append(simple[nxt])
                i += 2
                continue
            if nxt == "x" and i + 3 < n:
                hx = raw[i + 2:i + 4]
                if all(c in "0123456789abcdefABCDEF" for c in hx):
                    out.append(chr(int(hx, 16)))
                    i += 4
                    continue
            if nxt in "01234567":
                j = i + 1
                while j < n and j < i + 4 and raw[j] in "01234567":
                    j += 1
                out.append(chr(int(raw[i + 1:j], 8)))
                i = j
                continue
        out.append(ch)
        i += 1
    return "".join(out)


def _extract_c_literals_and_funcs(src_text: str) -> tuple[list[str], list[str]]:
    """Scan C source ignoring comments and `#include` lines, returning (decoded_strings, func_names)."""
    # Strip `#include ...` lines before parsing literals/functions
    no_inc = "\n".join(
        line for line in src_text.splitlines() if not line.lstrip().startswith("#include")
    )
    literals: list[str] = []
    scrubbed: list[str] = []
    i = 0
    n = len(no_inc)
    while i < n:
        ch = no_inc[i]
        if ch == "/" and i + 1 < n and no_inc[i + 1] == "/":
            nl = no_inc.find("\n", i)
            i = n if nl < 0 else nl
            scrubbed.append("\n")
        elif ch == "/" and i + 1 < n and no_inc[i + 1] == "*":
            end = no_inc.find("*/", i + 2)
            i = n if end < 0 else end + 2
            scrubbed.append(" ")
        elif ch == '"':
            j = i + 1
            while j < n:
                if no_inc[j] == "\\":
                    j += 2
                    continue
                if no_inc[j] == '"':
                    break
                j += 1
            raw_lit = no_inc[i + 1:j]
            literals.append(_unescape_c_str(raw_lit))
            scrubbed.append('""')
            i = j + 1
        elif ch == "'":
            j = i + 1
            while j < n:
                if no_inc[j] == "\\":
                    j += 2
                    continue
                if no_inc[j] == "'":
                    break
                j += 1
            scrubbed.append("' '")
            i = j + 1
        else:
            scrubbed.append(ch)
            i += 1

    funcs: list[str] = []
    seen_fn: set[str] = set()
    for m in C_FUNC_DEF_RE.finditer("".join(scrubbed)):
        fn = m.group(1)
        if fn not in C_KEYWORDS and fn not in seen_fn:
            seen_fn.add(fn)
            funcs.append(fn)
    return literals, funcs


def _is_meaningful_anchor(text: str, min_len: int) -> bool:
    stripped = text.strip()
    if len(stripped) < min_len or len(text) > 160:
        return False
    # Reject control/non-ASCII or pure format/punctuation noise
    if any(ord(c) < 0x09 or ord(c) > 0x7E for c in text):
        return False
    alnum = sum(1 for c in stripped if c.isalnum())
    if alnum < 4:
        return False
    if stripped.lower() in {"error", "warning", "default", "unknown", "none", "null", "true", "false"}:
        return False
    return True


def _wsl_is_ready() -> bool:
    if sys.platform != "win32":
        return Path("/opt/ps2-decomp/cc/ee-gcc2.9-991111/ee-gcc").exists()
    proc = subprocess.run(["wsl.exe", "-l", "-q"], capture_output=True, check=False)
    if proc.returncode != 0:
        return False
    # wsl.exe prints UTF-16LE on Windows
    text = proc.stdout.decode("utf-16-le", errors="ignore").replace("\x00", "")
    return any(ln.strip() == "PS2Decomp" for ln in text.splitlines())


def cmd_harvest_sdk_anchors(_args: argparse.Namespace | None = None) -> dict:
    sources: list[tuple[str, Path, Path]] = []
    kfiv_sce = KFIV_ROOT / "src" / "sce"
    if kfiv_sce.exists():
        sources.append(("kfiv-decomp", KFIV_ROOT, kfiv_sce))
    ico_sce = ICO_ROOT / "sce"
    if ico_sce.exists():
        sources.append(("ico-decomp", ICO_ROOT, ico_sce))
    if not sources:
        raise FileNotFoundError(f"Missing {kfiv_sce} and {ico_sce}")

    occ_by_str: dict[str, list[dict]] = defaultdict(list)
    files_scanned = 0
    for proj_name, proj_root, sce_dir in sources:
        for c_path in sorted(sce_dir.rglob("*.c")):
            files_scanned += 1
            rel = f"{proj_name}/{c_path.relative_to(proj_root).as_posix()}"
            lib = c_path.relative_to(sce_dir).parts[0]
            literals, funcs = _extract_c_literals_and_funcs(c_path.read_text(encoding="utf-8", errors="replace"))
            seen_in_file: set[str] = set()
            for lit in literals:
                if lit in seen_in_file or not _is_meaningful_anchor(lit, min_len=6):
                    continue
                seen_in_file.add(lit)
                occ_by_str[lit].append({
                    "library": lib,
                    "source_unit": rel,
                    "exported_funcs": funcs[:12],
                })

    anchors: list[dict] = []
    by_lib: Counter[str] = Counter()
    for s, occs in sorted(occ_by_str.items()):
        libs = sorted({o["library"] for o in occs})
        primary = occs[0]
        if len(libs) == 1:
            by_lib[libs[0]] += 1
        anchors.append({
            "string": s,
            "library": libs[0],
            "libraries": libs,
            "unique_to_library": len(libs) == 1,
            "source_unit": primary["source_unit"],
            "exported_funcs": primary["exported_funcs"],
        })

    doc = {
        "schema_version": 1,
        "generated_at": utc_now_iso(),
        "clean_room": True,
        "compiler_independent": True,
        "source_project": "kfiv-decomp/src/sce + ico-decomp/sce (C literal metadata)",
        "files_scanned": files_scanned,
        "anchor_count": len(anchors),
        "unique_library_anchors": sum(1 for a in anchors if a["unique_to_library"]),
        "by_library": dict(sorted(by_lib.items())),
        "anchors": anchors,
    }
    SDK_RODATA_JSON.parent.mkdir(parents=True, exist_ok=True)
    SDK_RODATA_JSON.write_text(json.dumps(doc, indent=2) + "\n", encoding="utf-8")
    print(f"[harvest-sdk-anchors] scanned {files_scanned} C files -> {len(anchors)} anchors -> {SDK_RODATA_JSON}")
    return doc


def cmd_harvest_fromsoft_anchors(_args: argparse.Namespace | None = None) -> dict:
    sources: list[tuple[str, Path]] = []
    for title, root in (("King's Field 4", KFIV_ROOT), ("Eternal Ring", ER_ROOT)):
        gdir = root / "src" / "game"
        if not gdir.exists():
            continue
        for c_path in sorted(gdir.rglob("*.c")):
            sources.append((title, c_path))

    occ_by_str: dict[str, list[dict]] = defaultdict(list)
    irx_by_name: dict[str, set[str]] = defaultdict(set)
    for title, c_path in sources:
        root = KFIV_ROOT if title.startswith("King") else ER_ROOT
        rel = c_path.relative_to(root).as_posix()
        parts = c_path.relative_to(root / "src" / "game").parts
        subsys = parts[0] if len(parts) > 1 else "root"
        literals, funcs = _extract_c_literals_and_funcs(c_path.read_text(encoding="utf-8", errors="replace"))
        seen_in_file: set[str] = set()
        for lit in literals:
            for im in IRX_RE.finditer(lit):
                irx_by_name[im.group(1).upper()].add(title)
            if lit in seen_in_file or not _is_meaningful_anchor(lit, min_len=5):
                continue
            seen_in_file.add(lit)
            occ_by_str[lit].append({
                "source_game": title,
                "subsystem": subsys,
                "source_unit": rel,
                "exported_funcs": funcs[:12],
            })

    fingerprints: list[dict] = []
    for s, occs in sorted(occ_by_str.items()):
        subsystems = sorted({o["subsystem"] for o in occs})
        games = sorted({o["source_game"] for o in occs})
        primary = occs[0]
        fingerprints.append({
            "string": s,
            "subsystem": subsystems[0],
            "subsystems": subsystems,
            "unique_to_subsystem": len(subsystems) == 1,
            "source_games": games,
            "source_unit": primary["source_unit"],
            "exported_funcs": primary["exported_funcs"],
        })

    templates_dir = SHARED_ROOT / "studios" / "fromsoftware_ps2" / "templates"
    templates = sorted(p.name for p in templates_dir.glob("*")) if templates_dir.exists() else []
    irx_catalog = [
        {"module": mod, "observed_in": sorted(games)}
        for mod, games in sorted(irx_by_name.items())
    ]

    doc = {
        "schema_version": 1,
        "generated_at": utc_now_iso(),
        "clean_room": True,
        "studio": "FromSoftware",
        "compiler_independent": True,
        "files_scanned": len(sources),
        "fingerprint_count": len(fingerprints),
        "irx_modules": irx_catalog,
        "templates": templates,
        "fingerprints": fingerprints,
    }
    FROMSOFT_SRC_JSON.parent.mkdir(parents=True, exist_ok=True)
    FROMSOFT_SRC_JSON.write_text(json.dumps(doc, indent=2) + "\n", encoding="utf-8")
    print(
        f"[harvest-fromsoft-anchors] scanned {len(sources)} C files -> "
        f"{len(fingerprints)} fingerprints, {len(irx_catalog)} IRX refs -> {FROMSOFT_SRC_JSON}"
    )
    return doc


# ---------------------------------------------------------------------------
# Sync utilities/PS2_Macro DB + INDEX.json
# ---------------------------------------------------------------------------

def _load_json(path: Path) -> dict:
    if not path.exists():
        return {}
    return json.loads(path.read_text(encoding="utf-8"))


def cmd_sync_macro_db(_args: argparse.Namespace | None = None) -> dict:
    sdk22 = _load_json(SDK22_JSON)
    sdk_ico = _load_json(SDK_ICO_JSON)
    klib = _load_json(KLIB_JSON)
    sdk16 = _load_json(SDK16_JSON)
    sdk_ro = _load_json(SDK_RODATA_JSON)
    fromsoft = _load_json(FROMSOFT_JSON)
    fromsoft_src = _load_json(FROMSOFT_SRC_JSON)

    # Export clean high-confidence subset (>= 6 instructions & >= 5 unmasked non-NOP words)
    # to `utilities/PS2_Macro/sce_sdk22_masked_signatures.json` for `er-decomp` consumer compatibility.
    exported_sigs = []
    seen_sig_keys: set[tuple] = set()
    for src_doc, default_ver in ((sdk22, "2.2"), (sdk_ico, "ico-2.2")):
        for sig in src_doc.get("signatures", []):
            if sig.get("word_count", len(sig.get("words", []))) >= 6 and sig.get("unmasked_words", 0) >= 5:
                key = (sig["name"], tuple(sig["words"]), tuple(sig["masks"]))
                if key in seen_sig_keys:
                    continue
                seen_sig_keys.add(key)
                exported_sigs.append({
                    "name": sig["name"],
                    "library": sig.get("library", "sce"),
                    "sdk_version": sig.get("sdk_version", default_ver),
                    "words": sig["words"],
                    "masks": sig["masks"],
                })

    if exported_sigs:
        macro_doc = {
            "source_game": "Clean-Room Sony PS2 SDK (kfiv-decomp src/sce + ico-decomp sce/ via PS2Decomp)",
            "generated_at": utc_now_iso(),
            "clean_room": True,
            "status": "ready",
            "signature_count": len(exported_sigs),
            "signatures": exported_sigs,
        }
    else:
        macro_doc = {
            "source_game": "Clean-Room Sony PS2 SDK 2.2 (pending PS2Decomp WSL2 harvest)",
            "generated_at": utc_now_iso(),
            "clean_room": True,
            "status": "pending_wsl_harvest",
            "signature_count": 0,
            "signatures": [],
        }
    MACRO_SIG_DB.parent.mkdir(parents=True, exist_ok=True)
    MACRO_SIG_DB.write_text(json.dumps(macro_doc, indent=2) + "\n", encoding="utf-8")

    sdk22_count = sdk22.get("signature_count", 0)
    sdk_ico_count = sdk_ico.get("signature_count", 0)
    fs_code_count = fromsoft.get("signature_count", 0)
    index_doc = {
        "schema_version": 1,
        "updated_at": utc_now_iso(),
        "clean_room": True,
        "layers": {
            "sony_sdk_klib": {
                "path": "sony_sdk/klib_syscalls.json",
                "entries": klib.get("entry_count", 0),
                "unique_syscalls": klib.get("unique_syscall_numbers", 0),
            },
            "sony_sdk_2.2": {
                "path": "sony_sdk/sdk_2.2_masked_sigs.json",
                "signatures": sdk22_count,
                "macro_db_exported": len(exported_sigs),
                "wsl_compile_pending": sdk22_count == 0,
                "by_library": sdk22.get("by_library", {}),
            },
            "sony_sdk_ico": {
                "path": "sony_sdk/sdk_ico_masked_sigs.json",
                "signatures": sdk_ico_count,
                "by_library": sdk_ico.get("by_library", {}),
            },
            "sony_sdk_1.6": {
                "path": "sony_sdk/sdk_1.6_masked_sigs.json",
                "signatures": sdk16.get("signature_count", 0),
            },
            "sony_sdk_rodata_anchors": {
                "path": "sony_sdk/sdk_rodata_anchors.json",
                "signatures": sdk_ro.get("anchor_count", 0),
                "unique_library_anchors": sdk_ro.get("unique_library_anchors", 0),
                "by_library": sdk_ro.get("by_library", {}),
            },
            "fromsoftware_ps2": {
                "path": "studios/fromsoftware_ps2/engine_patterns.json",
                "signatures": fs_code_count,
                "wsl_compile_pending": fs_code_count == 0,
            },
            "fromsoftware_source_fingerprints": {
                "path": "studios/fromsoftware_ps2/source_fingerprints.json",
                "signatures": fromsoft_src.get("fingerprint_count", 0),
                "irx_modules": len(fromsoft_src.get("irx_modules", [])),
                "templates": fromsoft_src.get("templates", []),
            },
        },
        "total_signatures": (
            klib.get("entry_count", 0)
            + sdk22_count
            + sdk_ico_count
            + sdk16.get("signature_count", 0)
            + sdk_ro.get("anchor_count", 0)
            + fs_code_count
            + fromsoft_src.get("fingerprint_count", 0)
        ),
    }
    INDEX_JSON.write_text(json.dumps(index_doc, indent=2) + "\n", encoding="utf-8")
    print(f"[sync-macro-db] exported {len(exported_sigs)} compiled SDK signatures -> {MACRO_SIG_DB}")
    print(f"[sync-macro-db] updated {INDEX_JSON} (total clean-room entries: {index_doc['total_signatures']})")
    return index_doc


def cmd_harvest_portable(_args: argparse.Namespace | None = None) -> None:
    cmd_harvest_klib()
    cmd_harvest_sdk16_rules()
    cmd_harvest_sdk_anchors()
    cmd_harvest_fromsoft_anchors()
    cmd_sync_macro_db()


def cmd_harvest_all(args: argparse.Namespace) -> None:
    cmd_harvest_portable(args)
    mode = "all" if ICO_ROOT.exists() else "both"
    if _wsl_is_ready():
        if sys.platform == "win32":
            _wsl_bootstrap_and_run(mode)
        else:
            cmd_harvest_kf4_sdk()
            if ICO_ROOT.exists():
                cmd_harvest_ico_sdk()
            cmd_harvest_fromsoft()
    elif _qemu_is_ready():
        print("[harvest-all] WSL2 not enabled on host — using Portable QEMU runner...")
        _qemu_bootstrap_and_run(mode)
    else:
        print(
            "[harvest-all] Notice: Neither WSL2 nor Portable QEMU is ready on this host — "
            "skipping .rel.text C compilation (sdk_2.2 & fromsoftware code layers)."
        )
        return
    cmd_sync_macro_db()


# ---------------------------------------------------------------------------
# Fast Masked-Signature, `.rodata` Anchor & Kernel Syscall ELF Scanner
# ---------------------------------------------------------------------------

def _build_word_index(twords: tuple[int, ...]) -> tuple[dict[int, list[int]], Counter[int]]:
    idx: dict[int, list[int]] = defaultdict(list)
    counts: Counter[int] = Counter()
    for i, w in enumerate(twords):
        idx[w].append(i)
        counts[w] += 1
    return idx, counts


def _scan_masked_db(
    sigs: list[dict],
    tbase: int,
    twords: tuple[int, ...],
    idx: dict[int, list[int]],
    counts: Counter[int],
    min_words: int = 4,
    min_unmasked: int = 3,
    allow_short_cop2: bool = False,
) -> tuple[list[dict], list[dict]]:
    unique_hits: list[dict] = []
    multi_hits: list[dict] = []
    n_t = len(twords)

    for sig in sigs:
        words = sig.get("words", [])
        masks = sig.get("masks", [])
        n = len(words)
        if n == 0 or n != len(masks):
            continue
        is_cop2 = allow_short_cop2 and n == 3 and all(m == 0xFFFFFFFF for m in masks)
        if not is_cop2:
            if n < min_words:
                continue
            unmasked_nonnop = sum(1 for w, m in zip(words, masks) if m == 0xFFFFFFFF and w != 0)
            if unmasked_nonnop < min_unmasked:
                continue

        anchor_candidates = [k for k, m in enumerate(masks) if m == 0xFFFFFFFF and words[k] != 0]
        if not anchor_candidates:
            continue
        anc = min(anchor_candidates, key=lambda k: counts.get(words[k], 0))
        positions = idx.get(words[anc], [])
        if not positions:
            continue

        matches = []
        for pos in positions:
            st = pos - anc
            if st < 0 or st + n > n_t:
                continue
            if all((twords[st + k] & masks[k]) == words[k] for k in range(n)):
                matches.append(tbase + st * 4)

        if len(matches) == 1:
            unique_hits.append({
                "va": f"0x{matches[0]:08X}",
                "addr": matches[0],
                "name": sig["name"],
                "library": sig.get("library", ""),
                "sdk_version": sig.get("sdk_version", ""),
                "words": n,
                "source_unit": sig.get("source_unit", ""),
            })
        elif len(matches) > 1:
            multi_hits.append({
                "name": sig["name"],
                "library": sig.get("library", ""),
                "match_count": len(matches),
                "sample_vas": [f"0x{a:08X}" for a in matches[:5]],
            })

    unique_hits.sort(key=lambda h: h["addr"])
    return unique_hits, multi_hits


def _rodata_contains_cstr(rodata: bytes, raw_str: str) -> bool:
    if not rodata:
        return False
    b = raw_str.encode("ascii", errors="ignore")
    if not b:
        return False
    needle = b + b"\x00"
    return rodata.startswith(needle) or (b"\x00" + needle) in rodata


def _scan_rodata_anchors(
    rodata: bytes,
    sdk_ro_doc: dict,
    fs_src_doc: dict,
) -> tuple[list[dict], list[dict], list[str]]:
    sdk_hits: list[dict] = []
    for a in sdk_ro_doc.get("anchors", []):
        if _rodata_contains_cstr(rodata, a["string"]):
            sdk_hits.append({
                "string": a["string"],
                "library": a["library"],
                "unique_to_library": a.get("unique_to_library", True),
                "source_unit": a.get("source_unit", ""),
                "exported_funcs": a.get("exported_funcs", []),
            })

    fs_hits: list[dict] = []
    for fp in fs_src_doc.get("fingerprints", []):
        if _rodata_contains_cstr(rodata, fp["string"]):
            fs_hits.append({
                "string": fp["string"],
                "subsystem": fp["subsystem"],
                "source_games": fp.get("source_games", []),
                "source_unit": fp.get("source_unit", ""),
            })

    irx_hits: list[str] = []
    if rodata:
        ro_upper = rodata.upper()
        for entry in fs_src_doc.get("irx_modules", []):
            mod = entry["module"]
            if mod.encode("ascii", errors="ignore") in ro_upper:
                irx_hits.append(mod)

    return sdk_hits, fs_hits, irx_hits


def _scan_klib_stubs(klib_doc: dict, tbase: int, twords: tuple[int, ...]) -> list[dict]:
    by_num: dict[int, list[str]] = {int(k): v for k, v in klib_doc.get("by_number", {}).items()}
    if not by_num:
        return []

    stub_indices: list[int] = []
    n_t = len(twords)
    i = 0
    while i <= n_t - 4:
        if (
            (twords[i] & 0xFFFF0000) == 0x24030000
            and twords[i + 1] == 0x0000000C
            and twords[i + 2] == 0x03E00008
            and twords[i + 3] == 0x00000000
        ):
            stub_indices.append(i)
            i += 4
        else:
            i += 1

    klib_positions: list[int] = []
    run: list[int] = []
    for pos in stub_indices:
        if not run or pos - run[-1] <= 8:
            run.append(pos)
        else:
            if len(run) >= 8:
                klib_positions.extend(run)
            run = [pos]
    if len(run) >= 8:
        klib_positions.extend(run)

    seen_num: dict[int, int] = defaultdict(int)
    hits: list[dict] = []
    for pos in klib_positions:
        imm = twords[pos] & 0xFFFF
        num = imm - 0x10000 if imm >= 0x8000 else imm
        occ = seen_num[num]
        seen_num[num] += 1
        cands = by_num.get(num, [])
        if occ < len(cands):
            va = tbase + pos * 4
            hits.append({
                "va": f"0x{va:08X}",
                "addr": va,
                "name": cands[occ],
                "syscall_num": num,
                "library": "libkernl",
            })
    return hits


def cmd_scan(args: argparse.Namespace) -> dict:
    elf_path = Path(args.elf).resolve()
    tbase, tdata, rodata = read_elf_text(elf_path)
    n_words = len(tdata) // 4
    twords = struct.unpack_from(f"<{n_words}I", tdata, 0)
    idx, counts = _build_word_index(twords)

    klib_doc = _load_json(KLIB_JSON)
    sdk22_doc = _load_json(SDK22_JSON)
    sdk_ico_doc = _load_json(SDK_ICO_JSON)
    sdk16_doc = _load_json(SDK16_JSON)
    sdk_ro_doc = _load_json(SDK_RODATA_JSON)
    fromsoft_doc = _load_json(FROMSOFT_JSON)
    fromsoft_src_doc = _load_json(FROMSOFT_SRC_JSON)

    klib_hits = _scan_klib_stubs(klib_doc, tbase, twords)
    sdk22_unique, sdk22_multi = _scan_masked_db(
        sdk22_doc.get("signatures", []), tbase, twords, idx, counts, min_words=6, min_unmasked=5
    )
    sdk_ico_unique, sdk_ico_multi = _scan_masked_db(
        sdk_ico_doc.get("signatures", []), tbase, twords, idx, counts, min_words=6, min_unmasked=5
    )
    sdk16_unique, _sdk16_multi = _scan_masked_db(
        sdk16_doc.get("signatures", []), tbase, twords, idx, counts, min_words=4, min_unmasked=2, allow_short_cop2=True
    )
    fs_unique, fs_multi = _scan_masked_db(
        fromsoft_doc.get("signatures", []), tbase, twords, idx, counts, min_words=6, min_unmasked=5
    )
    sdk_ro_hits, fs_ro_hits, irx_hits = _scan_rodata_anchors(rodata, sdk_ro_doc, fromsoft_src_doc)
    mw_hits: list[dict] = []
    if MIDDLEWARE_JSON.exists():
        mw_doc = _load_json(MIDDLEWARE_JSON)
        scan_blob = rodata if rodata else tdata
        low_blob = scan_blob.lower()
        for fam_id, fam in mw_doc.get("families", {}).items():
            matched_strs = [s for s in fam.get("strings", []) if s.lower().encode("latin-1") in low_blob]
            if matched_strs:
                mw_hits.append({"family": fam_id, "label": fam.get("label", fam_id), "matches": matched_strs})

    by_va: dict[int, dict] = {}
    for h in klib_hits:
        by_va.setdefault(h["addr"], {**h, "layer": "klib"})
    for h in sdk16_unique:
        by_va.setdefault(h["addr"], {**h, "layer": "sdk_1.6"})
    for h in sdk22_unique:
        by_va.setdefault(h["addr"], {**h, "layer": "sdk_2.2"})
    for h in sdk_ico_unique:
        by_va.setdefault(h["addr"], {**h, "layer": "sdk_ico"})
    for h in fs_unique:
        by_va.setdefault(h["addr"], {**h, "layer": "fromsoftware_ps2"})

    sdk_ro_by_lib = Counter(h["library"] for h in sdk_ro_hits)
    fs_ro_by_subsys = Counter(h["subsystem"] for h in fs_ro_hits)

    report = {
        "elf": elf_path.name,
        "text_base": f"0x{tbase:08X}",
        "text_bytes": len(tdata),
        "rodata_bytes": len(rodata),
        "scanned_at": utc_now_iso(),
        "counts": {
            "klib_syscalls": len(klib_hits),
            "sdk_2.2_unique": len(sdk22_unique),
            "sdk_2.2_multi_ambiguous": len(sdk22_multi),
            "sdk_ico_unique": len(sdk_ico_unique),
            "sdk_ico_multi_ambiguous": len(sdk_ico_multi),
            "sdk_1.6_unique": len(sdk16_unique),
            "sdk_rodata_anchors": len(sdk_ro_hits),
            "fromsoftware_ps2_unique": len(fs_unique),
            "fromsoftware_ps2_multi_ambiguous": len(fs_multi),
            "fromsoftware_rodata_anchors": len(fs_ro_hits),
            "fromsoftware_irx_modules": len(irx_hits),
            "middleware_families": len(mw_hits),
            "dedup_unique_addresses": len(by_va),
        },
        "sdk_rodata_by_library": dict(sorted(sdk_ro_by_lib.items())),
        "fromsoft_rodata_by_subsystem": dict(sorted(fs_ro_by_subsys.items())),
        "middleware_by_family": {h["family"]: h["matches"] for h in mw_hits},
        "hits": {
            "klib_syscalls": klib_hits,
            "sdk_2.2_unique": sdk22_unique,
            "sdk_ico_unique": sdk_ico_unique,
            "sdk_1.6_unique": sdk16_unique,
            "sdk_rodata_anchors": sdk_ro_hits,
            "fromsoftware_ps2_unique": fs_unique,
            "fromsoftware_rodata_anchors": fs_ro_hits,
            "fromsoftware_irx_modules": irx_hits,
            "middleware_anchors": mw_hits,
        },
    }

    if args.out:
        out_p = Path(args.out)
        out_p.parent.mkdir(parents=True, exist_ok=True)
        out_p.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")

    if args.json:
        print(json.dumps(report, indent=2))
    else:
        c = report["counts"]
        print(
            f"=== PS2 Shared Library Scan: {elf_path.name} "
            f"(.text @ 0x{tbase:08X}, {len(tdata):,} B | .rodata {len(rodata):,} B) ==="
        )
        print(f"  klib syscalls           : {c['klib_syscalls']:4d}")
        print(f"  Sony SDK 1.6 (unique)   : {c['sdk_1.6_unique']:4d}")
        print(f"  Sony SDK 2.2 (unique)   : {c['sdk_2.2_unique']:4d}  ({c['sdk_2.2_multi_ambiguous']} ambiguous)")
        print(f"  Sony SDK ICO (unique)   : {c['sdk_ico_unique']:4d}  ({c['sdk_ico_multi_ambiguous']} ambiguous)")
        print(f"  Sony SDK .rodata anchors: {c['sdk_rodata_anchors']:4d}  ({dict(sorted(sdk_ro_by_lib.items()))})")
        print(f"  FromSoft code (unique)  : {c['fromsoftware_ps2_unique']:4d}  ({c['fromsoftware_ps2_multi_ambiguous']} ambiguous)")
        print(f"  FromSoft .rodata anchors: {c['fromsoftware_rodata_anchors']:4d}  ({dict(sorted(fs_ro_by_subsys.items()))})")
        print(f"  Middleware families     : {c['middleware_families']:4d}  ({list(report['middleware_by_family'].keys())})")
        print(f"  FromSoft IOP IRX refs   : {c['fromsoftware_irx_modules']:4d}  {irx_hits}")
        print(f"  TOTAL unique VA hits    : {c['dedup_unique_addresses']:4d}")
        if sdk_ro_hits:
            print("  Sample SDK anchors      :", "; ".join(f"{h['library']}:{h['string']!r}" for h in sdk_ro_hits[:5]))
        if sdk22_unique:
            print("  Sample SDK 2.2 matches  :", ", ".join(f"{h['name']}@{h['va']}" for h in sdk22_unique[:10]))
        if sdk_ico_unique:
            print("  Sample SDK ICO matches  :", ", ".join(f"{h['name']}@{h['va']}" for h in sdk_ico_unique[:10]))
        if fs_unique:
            print("  Sample FromSoft matches :", ", ".join(f"{h['name']}@{h['va']}" for h in fs_unique[:10]))

    return report


def cmd_stats(_args: argparse.Namespace) -> None:
    if not INDEX_JSON.exists():
        print("INDEX.json not generated yet — run harvest-portable or harvest-all first.")
        return
    doc = _load_json(INDEX_JSON)
    print(f"=== PS2 Shared Library ({SHARED_ROOT}) ===")
    print(f"Clean-room : {doc.get('clean_room')}  |  Updated: {doc.get('updated_at')}")
    for key, info in doc.get("layers", {}).items():
        cnt = info.get("signatures", info.get("entries", 0))
        notes = []
        if "macro_db_exported" in info:
            notes.append(f"macro_db exported: {info['macro_db_exported']}")
        if info.get("wsl_compile_pending"):
            notes.append("WSL2 compile pending")
        if "irx_modules" in info:
            notes.append(f"irx: {info['irx_modules']}")
        extra = f" ({', '.join(notes)})" if notes else ""
        print(f"  {key:<32s}: {cnt:4d}{extra}")
    print(f"  TOTAL CLEAN-ROOM ENTRIES        : {doc.get('total_signatures', 0)}")


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(description="Clean-Room PS2 Shared Function & Pattern Library CLI")
    p.add_argument("--in-wsl", choices=("kf4-sdk", "ico-sdk", "fromsoft", "both", "all"), help=argparse.SUPPRESS)
    p.add_argument("--kfiv-dir", default="/workspace/kfiv_ro", help=argparse.SUPPRESS)
    p.add_argument("--ico-dir", default="/workspace/ico_ro", help=argparse.SUPPRESS)
    p.add_argument("--er-dir", default="/workspace/er_ro", help=argparse.SUPPRESS)
    p.add_argument("--shared-dir", default="/workspace/ps2_shared", help=argparse.SUPPRESS)
    p.add_argument("--tmp-dir", default="/tmp/ps2_lib_harvest", help=argparse.SUPPRESS)
    sub = p.add_subparsers(dest="cmd")
    sub.add_parser("harvest-klib", help="Harvest EE kernel syscall table from kfiv-decomp klib.s")
    sub.add_parser("harvest-kf4-sdk", help="Compile kfiv-decomp/src/sce/ into /tmp and extract masked sigs")
    sub.add_parser("harvest-ico-sdk", help="Compile ico-decomp/sce/ into /tmp and extract masked sigs")
    sub.add_parser("harvest-sdk16-rules", help="Generate clean-room SDK 1.6 hardware/COP2 rules")
    sub.add_parser("harvest-sdk-anchors", help="Harvest compiler-independent SDK .rodata anchors from kfiv-decomp & ico-decomp")
    sub.add_parser("harvest-fromsoft-anchors", help="Harvest FromSoftware .rodata/IRX fingerprints from kfiv-decomp & er-decomp")
    sub.add_parser("harvest-fromsoft", help="Compile FromSoftware core/gfx C modules into /tmp and extract patterns")
    sub.add_parser("sync-macro-db", help="Export SDK signatures to utilities/PS2_Macro & rebuild INDEX.json")
    sub.add_parser("harvest-portable", help="Run all WSL-free clean-room harvesters and sync INDEX.json")
    sub.add_parser("harvest-all", help="Run portable harvesters plus WSL2 PS2Decomp .rel.text compilation when available")
    scan_p = sub.add_parser("scan", help="Scan a retail PS2 ELF (.text + .rodata) read-only for known signatures")
    scan_p.add_argument("elf", help="Path to PS2 ELF (e.g., SLUS_200.15 or SLPS_252.17)")
    scan_p.add_argument("--out", help="Write full JSON scan report to path")
    scan_p.add_argument("--json", action="store_true", help="Print JSON report to stdout")
    sub.add_parser("stats", help="Print shared library summary from INDEX.json")
    return p


def main() -> int:
    parser = build_parser()
    args = parser.parse_args()
    if args.in_wsl:
        kfiv_dir = Path(args.kfiv_dir)
        ico_dir = Path(args.ico_dir)
        er_dir = Path(args.er_dir)
        shared_dir = Path(args.shared_dir)
        tmp_dir = Path(args.tmp_dir)
        if args.in_wsl in ("kf4-sdk", "both", "all"):
            _harvest_kf4_sdk_in_wsl(
                kfiv_dir,
                shared_dir / "sony_sdk" / "sdk_2.2_masked_sigs.json",
                tmp_dir,
            )
        if args.in_wsl in ("ico-sdk", "all") and (ico_dir / "sce").exists():
            _harvest_ico_sdk_in_wsl(
                ico_dir,
                shared_dir / "sony_sdk" / "sdk_ico_masked_sigs.json",
                tmp_dir,
            )
        if args.in_wsl in ("fromsoft", "both", "all"):
            _harvest_fromsoft_in_wsl(
                kfiv_dir,
                er_dir,
                shared_dir / "studios" / "fromsoftware_ps2" / "engine_patterns.json",
                tmp_dir,
            )
        return 0

    handlers = {
        "harvest-klib": cmd_harvest_klib,
        "harvest-kf4-sdk": cmd_harvest_kf4_sdk,
        "harvest-ico-sdk": cmd_harvest_ico_sdk,
        "harvest-sdk16-rules": cmd_harvest_sdk16_rules,
        "harvest-sdk-anchors": cmd_harvest_sdk_anchors,
        "harvest-fromsoft-anchors": cmd_harvest_fromsoft_anchors,
        "harvest-fromsoft": cmd_harvest_fromsoft,
        "sync-macro-db": cmd_sync_macro_db,
        "harvest-portable": cmd_harvest_portable,
        "harvest-all": cmd_harvest_all,
        "scan": cmd_scan,
        "stats": cmd_stats,
    }
    if not args.cmd:
        parser.print_help()
        return 1
    handlers[args.cmd](args)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
