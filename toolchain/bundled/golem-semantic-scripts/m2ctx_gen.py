#!/usr/bin/env python3
"""Console-agnostic preprocessed C context generator for m2c and decomp.me."""
from __future__ import annotations

import argparse
from pathlib import Path
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
from common import find_cpp_executable  # noqa: E402


DEFAULT_CPP_DEFINES = [
    "-D_LANGUAGE_C",
    "-D_MIPS_SZLONG=32",
    "-D__attribute__(...)=",
    "-D__asm__(...)=",
    "-D__extension__=",
    "-DM2CTX",
    "-ffreestanding",
]


def generate_context(
    repo_root: Path,
    in_file: Path,
    includes: list[str],
    defines: list[str],
    cpp_exe: str,
) -> str:
    """Preprocess `in_file` and strip compiler built-in macros and inline asm."""
    rel_file = os_relpath(in_file, repo_root)
    flags = [f"-I{inc}" for inc in includes] + DEFAULT_CPP_DEFINES + [f"-D{d}" for d in defines]
    cpp_cmd = [cpp_exe, "-E", "-P", "-dD", *flags, rel_file]

    with tempfile.NamedTemporaryFile(suffix=".c", delete=False) as tmp:
        tmp_path = Path(tmp.name)
    try:
        stock_macros = subprocess.check_output(
            [cpp_exe, "-E", "-P", "-dM", str(tmp_path)],
            cwd=repo_root,
            encoding="utf-8",
            errors="replace",
        )
    finally:
        tmp_path.unlink(missing_ok=True)

    proc = subprocess.run(
        cpp_cmd,
        cwd=repo_root,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
    )
    if proc.returncode != 0:
        raise RuntimeError(f"Preprocessor failed ({proc.returncode}): {' '.join(cpp_cmd)}\n{proc.stderr}")

    if not proc.stdout.strip():
        raise RuntimeError("Preprocessor produced empty output")

    macro_map: dict[str, str] = {}
    body_lines: list[str] = []
    for line in proc.stdout.splitlines(keepends=True):
        if line.startswith("#define "):
            sym = line.split()[1].split("(")[0]
            macro_map[sym] = line
        elif line.startswith("#undef "):
            sym = line.split()[1]
            macro_map.pop(sym, None)
        else:
            if line.strip().startswith("__asm__ volatile"):
                continue
            body_lines.append(line)

    for line in stock_macros.splitlines():
        parts = line.split()
        if len(parts) >= 2:
            sym = parts[1].split("(")[0]
            macro_map.pop(sym, None)

    return "".join(macro_map.values()) + "".join(body_lines)


def os_relpath(target: Path, base: Path) -> str:
    try:
        return str(target.resolve().relative_to(base.resolve()))
    except ValueError:
        return str(target.resolve())


def main() -> int:
    parser = argparse.ArgumentParser(description="Generate a preprocessed C context file for m2c / decomp.me.")
    parser.add_argument("--repo", default=".", help="Repository root directory")
    parser.add_argument("--file", required=True, help="Input C or header file")
    parser.add_argument("-I", "--include", dest="includes", action="append", default=[], help="Include directory")
    parser.add_argument("-D", "--define", dest="defines", action="append", default=[], help="Extra macro definition")
    parser.add_argument("--cpp", help="Explicit C preprocessor executable (gcc/clang)")
    parser.add_argument("-o", "--out", default="ctx.c", help="Output context file path (use '-' for stdout)")

    args = parser.parse_args()
    repo_root = Path(args.repo).resolve()
    in_file = Path(args.file)
    if not in_file.is_absolute():
        in_file = (repo_root / in_file).resolve()
    if not in_file.is_file():
        print(f"[m2ctx_gen] Missing input file: {in_file}", file=sys.stderr)
        return 2

    cpp_exe = args.cpp or find_cpp_executable()
    if not cpp_exe:
        print("[m2ctx_gen] No gcc or clang preprocessor found on PATH or utilities/bin", file=sys.stderr)
        return 2

    try:
        output = generate_context(repo_root, in_file, args.includes, args.defines, cpp_exe)
    except RuntimeError as exc:
        print(f"[m2ctx_gen] {exc}", file=sys.stderr)
        return 1

    if args.out == "-":
        sys.stdout.write(output)
    else:
        out_path = Path(args.out)
        if not out_path.is_absolute():
            out_path = repo_root / out_path
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(output, encoding="utf-8")
        print(f"[m2ctx_gen] Wrote {out_path} ({len(output)} bytes)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
