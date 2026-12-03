#!/usr/bin/env python3
"""Universal decomp-permuter setup and runner across consoles."""
from __future__ import annotations

import argparse
import os
from pathlib import Path
import shlex
import shutil
import subprocess
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from common import bootstrap_pydeps, build_pythonpath  # noqa: E402


def cmd_setup(args: argparse.Namespace) -> int:
    work_dir = Path(args.work_dir).resolve()
    work_dir.mkdir(parents=True, exist_ok=True)

    src_c = Path(args.src).resolve()
    if not src_c.is_file():
        print(f"[permute_run] Missing source C file: {src_c}", file=sys.stderr)
        return 2
    shutil.copy2(src_c, work_dir / "base.c")

    target_o = work_dir / "target.o"
    if args.target_obj:
        tobj = Path(args.target_obj).resolve()
        if not tobj.is_file():
            print(f"[permute_run] Missing target object: {tobj}", file=sys.stderr)
            return 2
        shutil.copy2(tobj, target_o)
    elif args.target_asm:
        tasm = Path(args.target_asm).resolve()
        if not tasm.is_file():
            print(f"[permute_run] Missing target assembly: {tasm}", file=sys.stderr)
            return 2
        if not args.as_cmd:
            print("[permute_run] --as-cmd is required with --target-asm", file=sys.stderr)
            return 2
        cmd_parts = shlex.split(args.as_cmd) + ["-o", str(target_o), str(tasm)]
        rc = subprocess.call(cmd_parts, cwd=args.cwd or str(work_dir))
        if rc != 0:
            return rc
    else:
        print("[permute_run] Provide --target-obj or --target-asm", file=sys.stderr)
        return 2

    compile_sh = work_dir / "compile.sh"
    if args.compile_script:
        shutil.copy2(Path(args.compile_script).resolve(), compile_sh)
    elif args.compile_cmd:
        compile_sh.write_text(
            "#!/usr/bin/env bash\nset -euo pipefail\n" + args.compile_cmd.strip() + "\n",
            encoding="utf-8",
            newline="\n",
        )
    else:
        print("[permute_run] Provide --compile-cmd or --compile-script", file=sys.stderr)
        return 2
    os.chmod(compile_sh, 0o755)

    settings_lines = [
        f'func_name = "{args.func}"',
        f'compiler_type = "{args.compiler_type}"',
    ]
    if args.objdump:
        settings_lines.append(f'objdump_command = "{args.objdump}"')
    (work_dir / "settings.toml").write_text("\n".join(settings_lines) + "\n", encoding="utf-8", newline="\n")

    print(f"[permute_run] Prepared {work_dir} (func={args.func}, compiler_type={args.compiler_type})")
    return 0


def cmd_run(root: Path, args: argparse.Namespace, extra: list[str]) -> int:
    work_dir = Path(args.work_dir).resolve()
    if not (work_dir / "base.c").is_file() or not (work_dir / "target.o").is_file():
        print(f"[permute_run] Incomplete permuter directory: {work_dir}", file=sys.stderr)
        return 2

    permuter_dir = root / "decomp-permuter"
    env = os.environ.copy()
    env["PYTHONPATH"] = build_pythonpath([permuter_dir], root)

    cmd = [sys.executable, str(permuter_dir / "permuter.py")]
    if args.threads and not args.dry_run:
        cmd.extend(["-j", str(args.threads)])
    if args.stop_on_zero:
        cmd.append("--stop-on-zero")
    if args.better_only:
        cmd.append("--better-only")
    if args.show_errors:
        cmd.append("--show-errors")
    if args.dry_run:
        cmd.append("--debug")
    if "--algorithm" not in extra:
        cmd.extend(["--algorithm", "difflib"])
    cmd.extend(extra)
    cmd.append(str(work_dir))

    return subprocess.call(cmd, env=env)


def main() -> int:
    root = bootstrap_pydeps()
    parser = argparse.ArgumentParser(description="Universal decomp-permuter setup and runner.")
    sub = parser.add_subparsers(dest="subcmd", required=True)

    sp_setup = sub.add_parser("setup", help="Prepare base.c, target.o, compile.sh, settings.toml")
    sp_setup.add_argument("--work-dir", required=True)
    sp_setup.add_argument("--func", required=True)
    sp_setup.add_argument("--src", required=True, help="C file (preprocessed recommended) -> base.c")
    sp_setup.add_argument("--target-obj", help="Prebuilt target .o file -> target.o")
    sp_setup.add_argument("--target-asm", help="Assembly file to assemble into target.o")
    sp_setup.add_argument("--as-cmd", help="Assembler command prefix for --target-asm")
    sp_setup.add_argument("--cwd", help="Working directory for --as-cmd")
    sp_setup.add_argument("--compile-cmd", help="Bash body for compile.sh")
    sp_setup.add_argument("--compile-script", help="Existing script to copy as compile.sh")
    sp_setup.add_argument("--compiler-type", default="gcc", choices=["base", "ido", "mwcc", "gcc"])
    sp_setup.add_argument("--objdump", default="", help="Override objdump executable in settings.toml")

    sp_run = sub.add_parser("run", help="Run decomp-permuter on a prepared work directory")
    sp_run.add_argument("--work-dir", required=True)
    sp_run.add_argument("-j", "--threads", type=int, default=4)
    sp_run.add_argument("--stop-on-zero", action="store_true")
    sp_run.add_argument("--better-only", action="store_true")
    sp_run.add_argument("--show-errors", action="store_true")
    sp_run.add_argument("--dry-run", action="store_true", help="Compute base score via --debug and exit")

    args, extra = parser.parse_known_args()
    if args.subcmd == "setup":
        return cmd_setup(args)
    return cmd_run(root, args, extra)


if __name__ == "__main__":
    raise SystemExit(main())
