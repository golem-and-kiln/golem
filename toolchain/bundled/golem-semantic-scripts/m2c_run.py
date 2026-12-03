#!/usr/bin/env python3
"""Universal m2c assembly-to-C launcher across consoles (MIPS/EE/PS1/N64/PPC/ARM/GBA/SH2)."""
from __future__ import annotations

import argparse
import os
from pathlib import Path
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
from common import (  # noqa: E402
    bootstrap_pydeps,
    build_pythonpath,
    clean_splat_asm,
    find_func_asm_in_repo,
)


def main() -> int:
    root = bootstrap_pydeps()

    parser = argparse.ArgumentParser(
        description="Run m2c on splat/raw assembly files or extracted functions."
    )
    parser.add_argument("asm_files", nargs="*", help="Input .s assembly file(s)")
    parser.add_argument("-t", "--target", default="mipsee-gcc-c", help="m2c target triple (default: mipsee-gcc-c)")
    parser.add_argument("--repo", help="Project root containing asm/ (used with --func)")
    parser.add_argument("-f", "--func", action="append", default=[], help="Function name(s) to extract and decompile")
    parser.add_argument("--rodata", action="append", default=[], help="Optional rodata/data .s file(s) to pass to m2c")
    parser.add_argument("--context", help="Preprocessed C context file (--context)")
    parser.add_argument("--no-unk-inference", action="store_true", help="Pass --no-unk-inference to m2c")
    parser.add_argument("--valid-syntax", action="store_true", help="Pass --valid-syntax to m2c")
    parser.add_argument("--no-fallback", action="store_true", help="Disable mipsee-gcc-c -> mipsel-gcc-c fallback")
    parser.add_argument("-o", "--out", help="Write generated C output to this file instead of stdout")

    args, extra = parser.parse_known_args()

    temp_files: list[Path] = []
    input_files: list[str] = []

    try:
        if args.func and not args.asm_files:
            repo_root = Path(args.repo).resolve() if args.repo else Path.cwd().resolve()
            extracted_blocks: list[str] = []
            for fn in args.func:
                found = find_func_asm_in_repo(repo_root, fn)
                if found is None:
                    print(f"[m2c_run] Function '{fn}' not found under {repo_root / 'asm'}", file=sys.stderr)
                    return 2
                _, block = found
                extracted_blocks.append(clean_splat_asm(block, {fn}, keep_directives=False))
            tf = tempfile.NamedTemporaryFile("w", suffix=".s", delete=False, encoding="utf-8")
            tf.write("\n".join(extracted_blocks))
            tf.close()
            temp_files.append(Path(tf.name))
            input_files.append(tf.name)
        elif args.asm_files:
            only = set(args.func) if args.func else None
            for raw_asm in args.asm_files:
                p = Path(raw_asm)
                if not p.is_file():
                    print(f"[m2c_run] Missing assembly file: {p}", file=sys.stderr)
                    return 2
                text = p.read_text(encoding="utf-8", errors="replace")
                cleaned = clean_splat_asm(text, only_funcs=only)
                tf = tempfile.NamedTemporaryFile("w", suffix=".s", delete=False, encoding="utf-8")
                tf.write(cleaned)
                tf.close()
                temp_files.append(Path(tf.name))
                input_files.append(tf.name)
        else:
            parser.error("Provide asm_files or --func <name>")

        for rpath in args.rodata:
            rp = Path(rpath)
            if not rp.is_file():
                print(f"[m2c_run] Missing rodata file: {rp}", file=sys.stderr)
                return 2
            cleaned_r = clean_splat_asm(rp.read_text(encoding="utf-8", errors="replace"))
            tf = tempfile.NamedTemporaryFile("w", suffix=".s", delete=False, encoding="utf-8")
            tf.write(cleaned_r)
            tf.close()
            temp_files.append(Path(tf.name))
            input_files.append(tf.name)

        m2c_dir = root / "m2c"
        m2c_py = m2c_dir / "m2c.py"
        env = os.environ.copy()
        env["PYTHONPATH"] = build_pythonpath([m2c_dir], root)

        def invoke(target: str) -> subprocess.CompletedProcess[str]:
            cmd = [sys.executable, str(m2c_py), "-t", target]
            if args.context:
                cmd.extend(["--context", str(Path(args.context).resolve())])
            if args.no_unk_inference:
                cmd.append("--no-unk-inference")
            if args.valid_syntax:
                cmd.append("--valid-syntax")
            cmd.extend(extra)
            cmd.extend(input_files)
            return subprocess.run(cmd, env=env, capture_output=True, text=True, encoding="utf-8", errors="replace")

        res = invoke(args.target)
        if res.returncode != 0 and args.target == "mipsee-gcc-c" and not args.no_fallback:
            if res.stderr:
                print(res.stderr, file=sys.stderr, end="")
            print("[m2c_run] Retrying with -t mipsel-gcc-c...", file=sys.stderr)
            res = invoke("mipsel-gcc-c")

        if res.stderr:
            sys.stderr.write(res.stderr)

        if args.out:
            out_path = Path(args.out)
            out_path.parent.mkdir(parents=True, exist_ok=True)
            out_path.write_text(res.stdout, encoding="utf-8")
        else:
            sys.stdout.write(res.stdout)

        return res.returncode
    finally:
        for tf in temp_files:
            tf.unlink(missing_ok=True)


if __name__ == "__main__":
    raise SystemExit(main())
