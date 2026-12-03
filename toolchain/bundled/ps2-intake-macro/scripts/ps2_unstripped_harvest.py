#!/usr/bin/env python3
"""Clean-room symbol catalog & syscall harvester for unstripped retail PS2 ELFs.

Extracts strictly clean-room metadata (symbol names, demangled signatures, library
classifications, function byte sizes, canonical EE syscall numbers, and SDK/middleware
diagnostic strings) from unstripped PS2 ELFs into ephemeral temp directories, never
persisting any retail ELF or instruction byte slices.
"""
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
DECOMP_ROOT = GOLEM_ROOT
CHD_PEEK = GOLEM_ROOT / "toolchain" / "bundled" / "ps2-chd" / "build" / "chd_iso_peek.exe"
SHARED_LIB_DIR = Path(os.environ.get("GOLEM_VAULT_DIR", str(GOLEM_ROOT / "vault"))) / "ps2"
SONY_SDK_DIR = SHARED_LIB_DIR / "sony_sdk"
KLIB_JSON = SONY_SDK_DIR / "klib_syscalls.json"
INDEX_JSON = SHARED_LIB_DIR / "INDEX.json"
ER_DIR = GOLEM_ROOT / "semantic" / "Eternal Ring"
OUT_MD = SHARED_LIB_DIR / "reports" / "UNSTRIPPED_SYMBOL_HARVEST.md"

PYDEPS_DIR = DECOMP_ROOT / "utilities" / "decomp_tools" / "pydeps"
if PYDEPS_DIR.is_dir() and str(PYDEPS_DIR) not in sys.path:
    sys.path.insert(0, str(PYDEPS_DIR))

try:
    import cxxfilt  # type: ignore
except Exception:
    cxxfilt = None

DEFAULT_TARGETS = [
    {
        "key": "sdk_1.6",
        "title": "TimeSplitters (USA) (v2.00)",
        "chd": Path(r"R:\.application\Gaming\Emulation\_roms\PS2\TimeSplitters (USA) (v2.00).chd"),
        "elf_name": "SLUS_200.90",
        "sdk_version": "1.6.x (libgraph1620)",
        "out_json": SONY_SDK_DIR / "sdk_1.6_symbol_catalog.json",
    },
    {
        "key": "sdk_2.4",
        "title": "SWAT - Global Strike Team (USA)",
        "chd": Path(r"R:\.application\Gaming\Emulation\_roms\PS2\SWAT - Global Strike Team (USA).chd"),
        "elf_name": "SLUS_204.33",
        "sdk_version": "2.4.3 (IOPRP243)",
        "out_json": SONY_SDK_DIR / "sdk_2.4_symbol_catalog.json",
    },
]

# Known CRT / libgcc / libm symbol patterns
LIBGCC_SET = {
    "__main", "__do_global_dtors", "__do_global_ctors", "__gcc_bcmp",
    "__eprintf", "__clear_cache", "__builtin_delete", "__builtin_new",
    "__builtin_vec_new", "__builtin_vec_delete", "__pure_virtual",
    "__rtti_user", "__rtti_si", "__rtti_class", "__throw", "__rethrow",
    "__sjthrow", "__terminate", "__get_eh_context",
}
LIBGCC_PREFIXES = (
    "__add", "__sub", "__mul", "__div", "__mod", "__udiv", "__umod",
    "__ashl", "__ashr", "__lshr", "__neg", "__cmp", "__ucmp",
    "__fix", "__float", "__trunc", "__extend", "__eq", "__ne", "__lt", "__le", "__gt", "__ge",
    "__unord", "__dp", "__fp", "__pack", "__unpack", "__thenan", "__make",
    "dpadd", "dpsub", "dpmul", "dpdiv", "dpcmp", "dptofp", "fptodp", "litodp", "dptoli",
    "fpadd", "fpsub", "fpmul", "fpdiv", "fpcmp",
)
LIBC_SET = {
    "printf", "fprintf", "sprintf", "snprintf", "vprintf", "vfprintf", "vsprintf", "vsnprintf",
    "sscanf", "puts", "putchar", "gets", "fopen", "fclose", "fread", "fwrite", "fseek", "ftell",
    "fflush", "feof", "ferror", "malloc", "calloc", "realloc", "free", "memalign",
    "memcpy", "memmove", "memset", "memcmp", "memchr", "bcopy", "bzero",
    "strlen", "strcpy", "strncpy", "strcat", "strncat", "strcmp", "strncmp", "strchr", "strrchr",
    "strstr", "strtok", "strtol", "strtoul", "atoi", "atol", "atof", "strtod",
    "qsort", "bsearch", "rand", "srand", "abs", "labs", "div", "ldiv",
    "exit", "_exit", "abort", "atexit", "setjmp", "longjmp", "toupper", "tolower",
    "isalnum", "isalpha", "isdigit", "isspace", "isprint", "isupper", "islower", "isxdigit",
    "_ctype_", "_impure_ptr", "errno", "__errno",
}
LIBM_SET = {
    "sin", "cos", "tan", "asin", "acos", "atan", "atan2", "sinh", "cosh", "tanh",
    "sinf", "cosf", "tanf", "asinf", "acosf", "atanf", "atan2f", "sinhf", "coshf", "tanhf",
    "exp", "log", "log10", "pow", "sqrt", "ceil", "floor", "fabs", "fmod", "frexp", "ldexp", "modf",
    "expf", "logf", "log10f", "powf", "sqrtf", "ceilf", "floorf", "fabsf", "fmodf", "frexpf", "ldexpf", "modff",
    "isnan", "isnanf", "isinf", "isinff", "finite", "finitef", "scalbn", "scalbnf", "copysign", "copysignf",
    "floorf", "roundf", "truncf", "hypotf", "hypot",
}
ZLIB_PREFIXES = ("inflate", "deflate", "adler32", "crc32", "zError", "zlibVersion", "uncompress", "compress")
FMOD_PREFIXES = ("FSOUND_", "FMUSIC_", "FMOD_")


def demangle_name(sym: str) -> str:
    if cxxfilt is None or not sym.startswith("_Z") and "__" not in sym:
        return sym
    try:
        return cxxfilt.demangle(sym)
    except Exception:
        return sym


def classify_symbol(sym: str, syscall_num: int | None) -> tuple[str, str]:
    """Return (bucket, library) where bucket in {sony_sdk, crt_runtime, middleware, game}."""
    low = sym.lower()

    # 1. Canonical syscalls / RFU stubs -> libkernl
    if syscall_num is not None or sym.startswith("RFU"):
        if sym.startswith(("sceSif", "_sceSif", "isceSif")):
            return "sony_sdk", "libkernl_sif"
        if sym.startswith(("sceGs", "iGs")):
            return "sony_sdk", "libkernl_gs"
        return "sony_sdk", "libkernl"

    # 2. Sony SDK sce* / _sce* / i* kernel aliases
    if sym.startswith(("sce", "_sce", "Sce")):
        if "Graph" in sym or "Gs" in sym or sym.startswith(("sceGs", "_sceGs")):
            return "sony_sdk", "libgraph"
        if "Dma" in sym or sym.startswith(("sceDma", "_sceDma")):
            return "sony_sdk", "libdma"
        if "Cd" in sym or sym.startswith(("sceCd", "_sceCd")):
            return "sony_sdk", "libcdvd"
        if "Pad" in sym or sym.startswith(("scePad", "_scePad")):
            return "sony_sdk", "libpad"
        if "Mc" in sym or sym.startswith(("sceMc", "_sceMc")):
            return "sony_sdk", "libmc"
        if "Vu0" in sym or "Vif" in sym or "Vu1" in sym:
            return "sony_sdk", "libvu0"
        if "Ipu" in sym:
            return "sony_sdk", "libipu"
        if "Mpeg" in sym:
            return "sony_sdk", "libmpeg"
        if "Scf" in sym:
            return "sony_sdk", "libscf"
        if "Sd" in sym or "Sdr" in sym:
            return "sony_sdk", "libsdr"
        if "Snd" in sym or "Mod" in sym or "Midi" in sym:
            return "sony_sdk", "libsnd"
        if "Dev" in sym or "Gif" in sym or "Vif" in sym:
            return "sony_sdk", "libdev"
        if "Pkt" in sym:
            return "sony_sdk", "libpkt"
        if "Deci2" in sym:
            return "sony_sdk", "libdeci2"
        if "Sif" in sym or "Rpc" in sym or "Fs" in sym or "Thread" in sym or "Sema" in sym or "Intc" in sym or "Alarm" in sym or "Cache" in sym:
            return "sony_sdk", "libkernl"
        return "sony_sdk", "other_sce"

    # 3. C/C++ runtime & compiler support
    if sym in LIBGCC_SET or sym.startswith(LIBGCC_PREFIXES) or sym.startswith("__gnu_"):
        return "crt_runtime", "libgcc"
    if sym in LIBM_SET or sym.startswith("__ieee754_") or sym.startswith("__kernel_"):
        return "crt_runtime", "libm"
    if sym in LIBC_SET or sym.startswith(("_reent", "_malloc", "_free", "_calloc", "_realloc", "_stdio", "_sbrk", "_fstat", "_read", "_write", "_open", "_close", "_lseek")):
        return "crt_runtime", "libc"
    if sym in ("_start", "__start", "crt0"):
        return "crt_runtime", "crt0"
    if sym.startswith(("_Z", "__tf", "__ti")):
        # Could be C++ stdlib or game C++
        dem = demangle_name(sym)
        if dem.startswith(("std::", "type_info", "__gnu_cxx::")):
            return "crt_runtime", "libstdc++"

    # 4. Open-source / third-party middleware
    if sym.startswith(ZLIB_PREFIXES) or sym in ("_tr_init", "_tr_align", "_tr_flush_block", "_tr_tally", "longest_match"):
        return "middleware", "zlib"
    if sym.startswith(FMOD_PREFIXES):
        return "middleware", "fmod"
    if low.startswith(("cri", "adx", "adxf", "adxt")):
        return "middleware", "cri_adx"

    return "game", "game"


def extract_elf_from_chd(chd_path: Path, elf_name: str, dest_dir: Path) -> Path:
    out = subprocess.check_output([str(CHD_PEEK), str(chd_path), "list"], text=True, errors="replace")
    lba = size = 0
    for ln in out.splitlines():
        if "\t" in ln:
            p, l, s = ln.split("\t", 2)
            if Path(p).name.lower() == elf_name.lower():
                lba, size = int(l), int(s)
                break
    if size == 0:
        raise FileNotFoundError(f"{elf_name} not found in {chd_path}")
    dest = dest_dir / elf_name
    subprocess.check_call([str(CHD_PEEK), str(chd_path), "extract", str(lba), str(size), str(dest)])
    return dest


def harvest_elf(target: dict) -> dict:
    with tempfile.TemporaryDirectory() as td:
        elf_path = extract_elf_from_chd(target["chd"], target["elf_name"], Path(td))
        data = elf_path.read_bytes()

    e_shoff = struct.unpack_from("<I", data, 32)[0]
    e_shentsize, e_shnum, e_shstrndx = struct.unpack_from("<HHH", data, 46)
    shdrs = [struct.unpack_from("<IIIIIIIIII", data, e_shoff + i * e_shentsize) for i in range(e_shnum)]
    s_off, s_sz = shdrs[e_shstrndx][4], shdrs[e_shstrndx][5]
    shstrtab = data[s_off : s_off + s_sz]

    def get_sh_name(idx: int) -> str:
        end = shstrtab.find(b"\x00", idx)
        return shstrtab[idx:end].decode("latin-1", errors="replace") if idx < len(shstrtab) else ""

    text_addr = 0
    text_bytes = b""
    rodata_bytes = b""
    symtab_hdr = None
    for f in shdrs:
        name = get_sh_name(f[0])
        if name == ".text":
            text_addr, text_bytes = f[3], data[f[4] : f[4] + f[5]]
        elif name == ".rodata":
            rodata_bytes = data[f[4] : f[4] + f[5]]
        elif f[1] == 2:  # SHT_SYMTAB
            symtab_hdr = f

    if symtab_hdr is None:
        raise RuntimeError(f"No SHT_SYMTAB in {target['elf_name']}")

    st_off, st_sz, st_link, st_ent = symtab_hdr[4], symtab_hdr[5], symtab_hdr[6], symtab_hdr[9]
    str_off, str_sz = shdrs[st_link][4], shdrs[st_link][5]
    strtab = data[str_off : str_off + str_sz]

    def read_str(idx: int) -> str:
        if idx >= len(strtab):
            return ""
        end = strtab.find(b"\x00", idx)
        return strtab[idx:end].decode("latin-1", errors="replace")

    raw_funcs: list[tuple[str, int, int]] = []
    for j in range(st_sz // st_ent):
        sn, sv, ssz, sinfo = struct.unpack_from("<IIIB", data, st_off + j * st_ent)
        if (sinfo & 0x0F) == 2 and sv != 0:
            sym = read_str(sn)
            if sym:
                raw_funcs.append((sym, sv, ssz))

    # Deduplicate by (name, addr) and sort by addr
    raw_funcs = sorted(set(raw_funcs), key=lambda x: (x[1], x[0]))

    sdk_entries: list[dict] = []
    crt_entries: list[dict] = []
    mw_entries: list[dict] = []
    syscalls: dict[str, list[str]] = defaultdict(list)
    game_prefixes: Counter[str] = Counter()
    total_game_funcs = 0

    for idx_f, (sym, vaddr, size) in enumerate(raw_funcs):
        # Infer syscall number ONLY from canonical 4-word stub (no raw words saved)
        syscall_num: int | None = None
        off = vaddr - text_addr
        if 0 <= off and off + 16 <= len(text_bytes):
            w0, w1, w2, w3 = struct.unpack_from("<4I", text_bytes, off)
            if (w0 & 0xFFFF0000) == 0x24030000 and w1 == 0x0000000C and w2 == 0x03E00008 and w3 == 0x00000000:
                imm = w0 & 0xFFFF
                if imm >= 0x8000:
                    imm -= 0x10000
                syscall_num = imm
                if sym not in syscalls[str(imm)]:
                    syscalls[str(imm)].append(sym)

        bucket, lib = classify_symbol(sym, syscall_num)
        if bucket == "game":
            total_game_funcs += 1
            dem = demangle_name(sym)
            if "::" in dem:
                ns = dem.split("::", 1)[0].split()[-1]
            elif "_" in sym:
                ns = sym.split("_", 1)[0]
            else:
                ns = sym[:12]
            game_prefixes[ns] += 1
            continue

        entry: dict = {"name": sym, "library": lib, "size": size}
        dem = demangle_name(sym)
        if dem != sym:
            entry["demangled"] = dem
        if syscall_num is not None:
            entry["syscall"] = syscall_num

        if bucket == "sony_sdk":
            sdk_entries.append(entry)
        elif bucket == "crt_runtime":
            crt_entries.append(entry)
        else:
            mw_entries.append(entry)

    # Extract only Sony SDK / library diagnostic ASCII strings from .rodata
    sdk_strings = sorted({
        m.decode("latin-1", errors="replace")
        for m in re.findall(rb"[\x20-\x7e]{6,96}", rodata_bytes)
        if any(k in m for k in (b"sce", b"SCE", b"lib", b"IOPRP", b"zlib", b"FMOD", b"inflate", b"deflate"))
    })[:120]

    sdk_by_lib = Counter(e["library"] for e in sdk_entries)
    crt_by_lib = Counter(e["library"] for e in crt_entries)
    mw_by_lib = Counter(e["library"] for e in mw_entries)

    catalog = {
        "schema_version": 1,
        "generated_at": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "clean_room": True,
        "source_title": target["title"],
        "source_elf": target["elf_name"],
        "sdk_version": target["sdk_version"],
        "total_symtab_funcs": len(raw_funcs),
        "counts": {
            "sony_sdk": len(sdk_entries),
            "crt_runtime": len(crt_entries),
            "middleware": len(mw_entries),
            "game_funcs_summarized_only": total_game_funcs,
            "syscalls": len(syscalls),
        },
        "by_library": {
            "sony_sdk": dict(sorted(sdk_by_lib.items())),
            "crt_runtime": dict(sorted(crt_by_lib.items())),
            "middleware": dict(sorted(mw_by_lib.items())),
        },
        "syscalls_by_number": {str(k): syscalls[str(k)] for k in sorted(syscalls.keys(), key=lambda x: int(x))},
        "sony_sdk_symbols": sdk_entries,
        "crt_runtime_symbols": crt_entries,
        "middleware_symbols": mw_entries,
        "diagnostic_rodata_strings": sdk_strings,
        "game_namespace_summary_top30": dict(game_prefixes.most_common(30)),
    }

    target["out_json"].write_text(json.dumps(catalog, indent=2) + "\n", encoding="utf-8")
    return catalog


def cross_ref_klib_and_er(cat16: dict, cat24: dict) -> dict:
    klib_doc = json.loads(KLIB_JSON.read_text(encoding="utf-8"))
    existing_klib = klib_doc.get("by_number", {})

    new_syscalls: list[tuple[str, str, list[str]]] = []
    for label, cat in (("SDK 1.6 (TimeSplitters)", cat16), ("SDK 2.4 (SWAT)", cat24)):
        for num, names in cat["syscalls_by_number"].items():
            known = set(existing_klib.get(num, []))
            diff = [n for n in names if n not in known]
            if diff or num not in existing_klib:
                new_syscalls.append((label, num, diff if diff else names))

    # Read-only check against Eternal Ring symbol_addrs.txt & summary.json
    er_syms: set[str] = set()
    sym_txt = ER_DIR / "config" / "symbol_addrs.txt"
    if sym_txt.is_file():
        for ln in sym_txt.read_text(encoding="utf-8", errors="replace").splitlines():
            m = re.match(r"^\s*([A-Za-z_.$][A-Za-z0-9_.$]*)\s*=", ln)
            if m:
                er_syms.add(m.group(1))

    er_unmatched_sce: list[tuple[str, str, int, float]] = []
    sum_json = ER_DIR / "docs" / "progress" / "summary.json"
    if sum_json.is_file():
        sdoc = json.loads(sum_json.read_text(encoding="utf-8"))
        for u in sdoc.get("units", []):
            if u.get("category") == "sce":
                for fn in u.get("functions", []):
                    er_syms.add(fn.get("name", ""))
                    if fn.get("fuzzy_match_percent", 0.0) < 100.0:
                        er_unmatched_sce.append((u["name"], fn["name"], fn.get("size", 0), fn.get("fuzzy_match_percent", 0.0)))

    sdk16_names = {e["name"]: e for e in cat16["sony_sdk_symbols"] + cat16["crt_runtime_symbols"]}
    new_for_er = sorted(name for name in sdk16_names if name not in er_syms)

    # Size + name check for unmatched er-decomp sce functions present in TimeSplitters SDK 1.6
    er_overlap_sizes: list[tuple[str, str, int, int, float]] = []
    for unit, fn_name, er_sz, pct in er_unmatched_sce:
        if fn_name in sdk16_names:
            er_overlap_sizes.append((unit, fn_name, er_sz, sdk16_names[fn_name]["size"], pct))

    return {
        "new_syscalls": new_syscalls,
        "sdk16_not_in_er": new_for_er,
        "er_unmatched_in_sdk16": er_overlap_sizes,
    }


def update_index_json(cat16: dict, cat24: dict) -> None:
    idx = json.loads(INDEX_JSON.read_text(encoding="utf-8"))
    layers = idx.setdefault("layers", {})
    layers["sony_sdk_1.6_catalog"] = {
        "path": "sony_sdk/sdk_1.6_symbol_catalog.json",
        "source": cat16["source_title"],
        "sony_sdk_symbols": cat16["counts"]["sony_sdk"],
        "crt_runtime_symbols": cat16["counts"]["crt_runtime"],
        "syscalls": cat16["counts"]["syscalls"],
        "by_library": cat16["by_library"]["sony_sdk"],
    }
    layers["sony_sdk_2.4_catalog"] = {
        "path": "sony_sdk/sdk_2.4_symbol_catalog.json",
        "source": cat24["source_title"],
        "sony_sdk_symbols": cat24["counts"]["sony_sdk"],
        "crt_runtime_symbols": cat24["counts"]["crt_runtime"],
        "middleware_symbols": cat24["counts"]["middleware"],
        "syscalls": cat24["counts"]["syscalls"],
        "by_library": cat24["by_library"]["sony_sdk"],
    }
    idx["updated_at"] = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    INDEX_JSON.write_text(json.dumps(idx, indent=2) + "\n", encoding="utf-8")


def write_report(cat16: dict, cat24: dict, xref: dict) -> None:
    lines = [
        "# Unstripped PS2 Symbol Harvest Report (Part 1)",
        "",
        f"**Generated:** {datetime.now(timezone.utc).strftime('%Y-%m-%d %H:%M UTC')}  ",
        "**Clean-Room Status:** Strictly clean-room (`0` retail ELF/code bytes persisted; only symbol names, library taxonomy, sizes, and canonical syscall numbers).",
        "",
        "---",
        "",
        "## 1. Harvest Summary",
        "",
        "| Catalog | Source Title | Boot ELF | Sony SDK Syms | CRT/Runtime | Middleware | Syscalls | Game Funcs (Summary Only) |",
        "| :--- | :--- | :--- | ---: | ---: | ---: | ---: | ---: |",
        f"| [`sdk_1.6_symbol_catalog.json`](../shared_library/sony_sdk/sdk_1.6_symbol_catalog.json) | {cat16['source_title']} | `{cat16['source_elf']}` | {cat16['counts']['sony_sdk']} | {cat16['counts']['crt_runtime']} | {cat16['counts']['middleware']} | {cat16['counts']['syscalls']} | {cat16['counts']['game_funcs_summarized_only']} |",
        f"| [`sdk_2.4_symbol_catalog.json`](../shared_library/sony_sdk/sdk_2.4_symbol_catalog.json) | {cat24['source_title']} | `{cat24['source_elf']}` | {cat24['counts']['sony_sdk']} | {cat24['counts']['crt_runtime']} | {cat24['counts']['middleware']} | {cat24['counts']['syscalls']} | {cat24['counts']['game_funcs_summarized_only']} |",
        "",
        "### SDK 1.6.x Breakdown (`TimeSplitters`)",
        f"- **Sony SDK:** {cat16['by_library']['sony_sdk']}",
        f"- **CRT / Compiler:** {cat16['by_library']['crt_runtime']}",
        "",
        "### SDK 2.4.3 Breakdown (`SWAT: Global Strike Team`)",
        f"- **Sony SDK:** {cat24['by_library']['sony_sdk']}",
        f"- **CRT / Compiler:** {cat24['by_library']['crt_runtime']}",
        f"- **Middleware (`zlib` / etc.):** {cat24['by_library']['middleware']}",
        "",
        "---",
        "",
        "## 2. Cross-Reference vs `klib_syscalls.json` & `er-decomp` (Read-Only)",
        "",
        f"### New Syscall Numbers / Aliases Not in `klib_syscalls.json`: {len(xref['new_syscalls'])}",
    ]
    for src, num, names in xref["new_syscalls"][:40]:
        lines.append(f"- `{src}` syscall `{num}`: `{', '.join(names)}`")

    lines.extend([
        "",
        f"### SDK 1.6.x / CRT Symbols in `TimeSplitters` Not Named in `er-decomp`: {len(xref['sdk16_not_in_er'])}",
        "Sample (up to 60):",
        "- " + (", ".join(f"`{s}`" for s in xref["sdk16_not_in_er"][:60]) if xref["sdk16_not_in_er"] else "none"),
        "",
        f"### `er-decomp` Unmatched `src/sce/` Functions Present in SDK 1.6.x Catalog: {len(xref['er_unmatched_in_sdk16'])}",
    ])
    for unit, fn_name, er_sz, ts_sz, pct in xref["er_unmatched_in_sdk16"][:30]:
        lines.append(f"- `{unit}` :: `{fn_name}` — `er-decomp` `{pct:.1f}%` (`{er_sz} B`) vs `TimeSplitters` `{ts_sz} B`")

    lines.append("")
    OUT_MD.parent.mkdir(parents=True, exist_ok=True)
    OUT_MD.write_text("\n".join(lines), encoding="utf-8")


def main() -> int:
    parser = argparse.ArgumentParser(description="Harvest clean-room SDK/CRT symbol catalogs from unstripped PS2 CHDs.")
    parser.parse_args()

    cat16 = harvest_elf(DEFAULT_TARGETS[0])
    print(f"[harvest] SDK 1.6: sdk={cat16['counts']['sony_sdk']} crt={cat16['counts']['crt_runtime']} syscalls={cat16['counts']['syscalls']}")
    cat24 = harvest_elf(DEFAULT_TARGETS[1])
    print(f"[harvest] SDK 2.4: sdk={cat24['counts']['sony_sdk']} crt={cat24['counts']['crt_runtime']} mw={cat24['counts']['middleware']} syscalls={cat24['counts']['syscalls']}")

    xref = cross_ref_klib_and_er(cat16, cat24)
    update_index_json(cat16, cat24)
    write_report(cat16, cat24, xref)
    print(f"[harvest] Updated {INDEX_JSON} and wrote {OUT_MD}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
