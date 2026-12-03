#!/usr/bin/env python3
"""Honest 15-Rule Anti-Machine-Output Readability Linter for PC C/C++ Decompilations.

Faithfully adapts `kfiv-decomp/tools/lint_readability.py` & `readability_scan.py`
to PC x86/x64 C and C++ codebases without loopholes for cosmetic variable disguises.

Usage:
    python pipeline/scripts/pc_lint_readability.py <file_or_dir>...
    python pipeline/scripts/pc_lint_readability.py <dir> --strict --json report.json
"""

from __future__ import annotations

import argparse
import collections
import json
import re
import sys
from pathlib import Path
from typing import Any

# Comments & string literals blanker (preserves newlines so line numbers hold)
COMMENTS_AND_STRINGS_RE = re.compile(
    r'//[^\n]*|/\*.*?\*/|"(?:\\.|[^"\\\n])*"|\'(?:\\.|[^\'\\\n])*\'',
    re.S,
)
MATCH_NOTE_RE = re.compile(r"(?://|/\*)\s*match:")

# Shared unknown vs. padding field patterns (used by all scanners)
UNKNOWN_FIELD_RE = re.compile(
    r"^(?:"
    r"m_(?:dwField|dwState|bFlag|fVal|pBuffer|pVB|pIB|pEffect|pTexture|pVertexDecl|nCount|vVec|wVal|qVal|szStr|u8Val)_[0-9A-Fa-f]+(?:_[xyz])?"
    r"|unk_?0x[0-9A-Fa-f]+(?:_\w*)?"
    r"|unk_?[0-9A-Fa-f]{2,}(?:_\w*)?"
    r"|field_0x[0-9A-Fa-f]+(?:_\w*)?"
    r"|(?:f|u|s|dword|byte|word)_[0-9A-Fa-f]{2,}"
    r")$"
)
PADDING_FIELD_RE = re.compile(
    r"^(?:pad|padding|_pad|reserved|gap)(?:_?(?:0x)?[0-9A-Fa-f]+)?(?:_\w*)?$",
    re.I,
)

SHORT_NAMES_OK = {"i", "j", "k", "n", "x", "y", "z", "w", "u", "v"}
GENERIC_NAMES = {"tmp", "val", "ret", "res", "ptr", "cnt"}

TRUNCATION_MASKS = {0x7F, 0xFF, 0x7FFF, 0xFFFF, 0xFFFFFFFF}

# Code-level rules evaluated against comment/string-stripped text
CODE_RULES: dict[str, re.Pattern[str]] = {
    "ghidra-var": re.compile(
        r"\b(?:"
        r"param_\d+|[uifdbcs]Var\d+|p[cufibds]?Var\d+|local_[0-9a-fA-F]+"
        r"|in_ECX|in_[A-Z]{2,}|unaff_[A-Z0-9]+|extraout_[A-Z0-9]+"
        r"|[a-zA-Z]+Stack_[0-9a-fA-F]+"
        r"|CONCAT\d+|SUB\d+|ZEXT\d+|SEXT\d+|CARRY\d+|SCARRY\d+"
        r")\b"
    ),
    "cosmetic-var": re.compile(
        r"\b(?:"
        r"arg_\d+|u_val_\d+|n_val_\d+|f_val_\d+|d_val_\d+|b_flag_\d+"
        r"|ch_val_\d+|s_val_\d+|p_ptr_\d+|psz_str_\d+"
        r"|p(?:u|n|f|by|s|d)_data_\d+"
        r"|stack_[0-9a-fA-F]+|saved_[a-z]{2,4}|reg_[a-z]{2,4}"
        r")\b"
    ),
    "ghidra-type": re.compile(
        r"\b(?:undefined[1248]?|float10|byte|ushort|uint|ulonglong|longlong)\b"
        r"|\bcode\s*\*"
    ),
    "hex-field": re.compile(
        r"(?:->|\.)\s*(?:"
        r"m_(?:dwField|dwState|bFlag|fVal|pBuffer|pVB|pIB|pEffect|pTexture|pVertexDecl|nCount|vVec|wVal|qVal|szStr|u8Val)_[0-9A-Fa-f]+(?:_[xyz])?"
        r"|unk_?0x[0-9A-Fa-f]+\w*"
        r"|unk[0-9A-Fa-f]{2,}\w*"
        r"|field_0x[0-9A-Fa-f]+\w*"
        r")\b"
        r"|\b(?:"
        r"m_(?:dwField|dwState|bFlag|fVal|pBuffer|pVB|pIB|pEffect|pTexture|pVertexDecl|nCount|vVec|wVal|qVal|szStr|u8Val)_[0-9A-Fa-f]+(?:_[xyz])?"
        r"|unk_?0x[0-9A-Fa-f]+"
        r"|unk[0-9A-Fa-f]{2,}"
        r"|field_0x[0-9A-Fa-f]+"
        r")\b"
    ),
    "offset-cast": re.compile(
        r"\*\s*\(\s*(?:const\s+|volatile\s+)?[A-Za-z_][\w\s\*]*?\*+\s*\)\s*"
        r"\(\s*(?:\(\s*[A-Za-z_][\w\s\*]*\s*\)\s*)?[A-Za-z_]\w*(?:(?:->|\.)\w+)*\s*\+\s*(?:0x[0-9A-Fa-f]+|\d+)\s*\)"
    ),
    "raw-global": re.compile(
        r"\b(?:_?DAT_[0-9a-fA-F]{6,8}|D_[0-9A-Fa-f]{6,8}|g_CClass_[0-9A-Fa-f]+)\b"
    ),
    "unresolved-sym": re.compile(
        r"\b(?:FUN|fn|func|LAB)_[0-9a-fA-F]{6,8}\b|->vtbl_0x[0-9A-Fa-f]+\b"
    ),
    "seh-or-x87-noise": re.compile(
        r"\b(?:ExceptionList|__?EH_prolog\d*|__?SEH_prolog\d*|__security_check_cookie)\b"
        r"|4\.2949673e\+09|1\.8446744e\+19"
    ),
    "goto-stmt": re.compile(r"\bgoto\s+\w+"),
    "compound-assign": re.compile(
        r"(?<![\w.\]>])(?P<lhs>[A-Za-z_]\w*(?:(?:->|\.)\w+|\[[^\]\n;]*\])*)"
        r"\s*=\s*(?P=lhs)\s*(?:<<|>>|[-+*/%&|^])\s*[^;\n=]+;"
    ),
    "invalid-array-syntax": re.compile(
        r"\b[A-Za-z_][A-Za-z0-9_]*\[\d+\]\s+[A-Za-z_]\w*"
    ),
}

MAGIC_BITMASK_RE = re.compile(r"(?:[&|^]=?)\s*(0x[0-9A-Fa-f]{2,})[uUlL]*\b")
COMMENTED_CALL_ARGS_RE = re.compile(r"\(\s*/\*[^*]+\*/\s*\)")
GHIDRA_WARNING_RE = re.compile(r"/\*\s*WARNING:")

# Local declarations and function parameter declarations for short/generic variable check
LOCAL_DECL_RE = re.compile(
    r"^[ \t]+(?:(?:const|volatile|register|static)\s+)*"
    r"(?:(?:struct|union|enum)\s+)?"
    r"(?P<base>[A-Za-z_][A-Za-z0-9_:]*)"
    r"(?:\s*\*+\s*|\s+\**\s*)"
    r"(?P<first>[A-Za-z_][A-Za-z0-9_]*)"
    r"(?:\s*\[[^\]]*\])?(?:\s*=[^;,]*)?"
    r"(?P<rest>(?:\s*,\s*\**\s*[A-Za-z_][A-Za-z0-9_]*(?:\s*\[[^\]]*\])?(?:\s*=[^;,]*)?)*)\s*;",
    re.M,
)
EXTRA_DECL_RE = re.compile(r",\s*\**\s*([A-Za-z_][A-Za-z0-9_]*)")
FUNC_DEF_RE = re.compile(
    r"^(?:static\s+|inline\s+|extern\s+)*[A-Za-z_][\w\s\*]*?\b[A-Za-z_][A-Za-z0-9_:]*\s*\(([^;{}]*)\)\s*\{",
    re.M,
)
PARAM_NAME_RE = re.compile(r"\b([A-Za-z_][A-Za-z0-9_]*)\s*(?:\[[^\]]*\])?\s*$")
NON_DECL_KEYWORDS = {
    "return", "goto", "case", "else", "typedef", "sizeof", "delete", "break",
    "continue", "switch", "while", "for", "if", "do", "struct", "union", "enum",
}

STRUCT_HEADER_RE = re.compile(r"\b(?:struct|union)\s+(?:\w+\s*)?\{")


def _iter_struct_top_level_bodies(code: str) -> list[str]:
    """Extract depth-1 struct/union bodies in O(N) time without regex backtracking."""
    bodies: list[str] = []
    idx = 0
    length = len(code)
    while idx < length:
        m = STRUCT_HEADER_RE.search(code, idx)
        if not m:
            break
        pos = m.end()
        depth = 1
        chunks: list[str] = []
        while pos < length and depth > 0:
            ch = code[pos]
            if ch == "{":
                depth += 1
            elif ch == "}":
                depth -= 1
                if depth == 0:
                    pos += 1
                    break
            elif depth == 1:
                chunks.append(ch)
            pos += 1
        body = "".join(chunks)
        if body:
            bodies.append(body)
        idx = pos
    return bodies
FIELD_DECL_RE = re.compile(
    r"^\s*(?:struct\s+|union\s+|enum\s+|const\s+|volatile\s+)*"
    r"[A-Za-z_][A-Za-z0-9_*\s:<>\[\]]*?\s+([A-Za-z_][A-Za-z0-9_]*)"
    r"(?:\s*\[[^\]]*\])*\s*(?::\s*\d+)?\s*;",
    re.M,
)
FIELD_ACCESS_RE = re.compile(r"(?:->|\.)\s*([A-Za-z_][A-Za-z0-9_]*)\b(?!\s*\()")


def _blank_out(m: re.Match[str]) -> str:
    return re.sub(r"[^\n]", " ", m.group(0))


def read_stripped_code(path: Path) -> tuple[str, str]:
    text = path.read_text(encoding="utf-8", errors="replace")
    stripped = COMMENTS_AND_STRINGS_RE.sub(_blank_out, text)
    return text, stripped


def is_short_or_generic_name(name: str) -> bool:
    if name in GENERIC_NAMES:
        return True
    if len(name) <= 2 and name not in SHORT_NAMES_OK:
        return True
    return False


def _suppressed_lines(text: str) -> set[int]:
    noted: set[int] = set()
    for lineno, line in enumerate(text.splitlines(), 1):
        m = MATCH_NOTE_RE.search(line)
        if m:
            if not line[: m.start()].strip():
                noted.add(lineno + 1)
            else:
                noted.add(lineno)
    return noted


def _line_of(text: str, offset: int) -> int:
    return text.count("\n", 0, offset) + 1


def lint_file(path: Path) -> list[tuple[int, str, str]]:
    """Return sorted list of (line_no, rule_id, snippet) findings for one file."""
    text, code = read_stripped_code(path)
    noted = _suppressed_lines(text)
    raw_findings: list[tuple[int, str, str]] = []

    # Raw-text rules (comments themselves)
    for m in COMMENTED_CALL_ARGS_RE.finditer(text):
        raw_findings.append((_line_of(text, m.start()), "commented-call-args", m.group(0).strip()))
    for m in GHIDRA_WARNING_RE.finditer(text):
        raw_findings.append((_line_of(text, m.start()), "ghidra-warning", m.group(0).strip()))

    # Comment/string-stripped code rules
    for rule_id, pattern in CODE_RULES.items():
        for m in pattern.finditer(code):
            raw_findings.append((_line_of(code, m.start()), rule_id, m.group(0).strip()))

    # Magic bitmasks (excluding truncation masks)
    for m in MAGIC_BITMASK_RE.finditer(code):
        val = int(m.group(1), 16)
        if val in TRUNCATION_MASKS:
            continue
        raw_findings.append((_line_of(code, m.start()), "magic-bitmask", m.group(0).strip()))

    # Short / generic local variable & parameter names (skip headers where prototypes may omit names)
    if path.suffix.lower() in (".c", ".cpp", ".cc", ".cxx"):
        for m in LOCAL_DECL_RE.finditer(code):
            base = m.group("base")
            if base in NON_DECL_KEYWORDS:
                continue
            names = [m.group("first")] + EXTRA_DECL_RE.findall(m.group("rest") or "")
            ln = _line_of(code, m.start())
            for nm in names:
                if is_short_or_generic_name(nm):
                    raw_findings.append((ln, "short-or-generic-var", nm))

        for m in FUNC_DEF_RE.finditer(code):
            params_raw = m.group(1).strip()
            if not params_raw or params_raw == "void":
                continue
            ln = _line_of(code, m.start())
            for p in params_raw.split(","):
                p = p.strip()
                if not p or p == "..." or "(" in p:
                    continue
                pm = PARAM_NAME_RE.search(p)
                if pm:
                    nm = pm.group(1)
                    if nm not in ("void", "int", "float", "double", "char", "bool", "long", "short", "unsigned", "signed") and is_short_or_generic_name(nm):
                        raw_findings.append((ln, "short-or-generic-var", nm))

    return sorted(f for f in raw_findings if f[0] not in noted)


def collect_source_files(inputs: list[Path], exts: tuple[str, ...] = (".c", ".cpp", ".h", ".hpp")) -> list[Path]:
    files: list[Path] = []
    seen: set[Path] = set()
    for p in inputs:
        if p.is_file():
            rp = p.resolve()
            if rp not in seen:
                seen.add(rp)
                files.append(p)
        elif p.is_dir():
            for child in sorted(p.rglob("*")):
                if child.is_file() and child.suffix.lower() in exts:
                    rp = child.resolve()
                    if rp not in seen:
                        seen.add(rp)
                        files.append(child)
    return files


def scan_struct_and_field_metrics(files: list[Path]) -> dict[str, Any]:
    """Count struct recovery, named vs. placeholder struct fields, padding, and field accesses."""
    structs_total = 0
    structs_zero_unk = 0
    named_fields = 0
    placeholder_fields = 0
    padding_fields = 0
    named_field_uses = 0
    placeholder_field_uses = 0

    for f in files:
        _, stripped = read_stripped_code(f)
        if f.suffix.lower() in (".h", ".hpp"):
            for body in _iter_struct_top_level_bodies(stripped):
                f_names = FIELD_DECL_RE.findall(body)
                if not f_names:
                    continue
                structs_total += 1
                has_placeholder = False
                for fn in f_names:
                    if PADDING_FIELD_RE.match(fn):
                        padding_fields += 1
                    elif UNKNOWN_FIELD_RE.match(fn):
                        placeholder_fields += 1
                        has_placeholder = True
                    else:
                        named_fields += 1
                if not has_placeholder:
                    structs_zero_unk += 1

        for m in FIELD_ACCESS_RE.finditer(stripped):
            fld = m.group(1)
            if UNKNOWN_FIELD_RE.match(fld):
                placeholder_field_uses += 1
            else:
                named_field_uses += 1

    total_real_fields = named_fields + placeholder_fields
    total_uses = named_field_uses + placeholder_field_uses
    return {
        "structs_total": structs_total,
        "structs_zero_unk": structs_zero_unk,
        "structs_recovered_pct": round(100.0 * structs_zero_unk / structs_total, 2) if structs_total else 100.0,
        "struct_fields_named": named_fields,
        "struct_fields_placeholder": placeholder_fields,
        "struct_fields_total": total_real_fields,
        "struct_fields_named_pct": round(100.0 * named_fields / total_real_fields, 2) if total_real_fields else 100.0,
        "padding_fields_excluded": padding_fields,
        "field_uses_named": named_field_uses,
        "field_uses_placeholder": placeholder_field_uses,
        "field_uses_named_pct": round(100.0 * named_field_uses / total_uses, 2) if total_uses else 100.0,
    }


def lint_paths(inputs: list[Path]) -> dict[str, Any]:
    files = collect_source_files(inputs)
    rule_counts: collections.Counter[str] = collections.Counter()
    findings_list: list[dict[str, Any]] = []
    clean_files = 0

    for f in files:
        file_findings = lint_file(f)
        if not file_findings:
            clean_files += 1
        for ln, rule_id, snippet in file_findings:
            rule_counts[rule_id] += 1
            findings_list.append({
                "file": str(f),
                "line": ln,
                "rule": rule_id,
                "text": snippet[:120],
            })

    struct_metrics = scan_struct_and_field_metrics(files)
    return {
        "files_scanned": len(files),
        "clean_files": clean_files,
        "clean_files_pct": round(100.0 * clean_files / len(files), 2) if files else 100.0,
        "total_findings": len(findings_list),
        "counts_by_rule": dict(sorted(rule_counts.items(), key=lambda kv: (-kv[1], kv[0]))),
        "struct_and_field_metrics": struct_metrics,
        "findings": findings_list,
    }


def main() -> int:
    parser = argparse.ArgumentParser(description="Honest 15-Rule Readability Linter for PC C/C++ Decompilations.")
    parser.add_argument("paths", nargs="+", type=Path, help="Files or directories to lint")
    parser.add_argument("--json", type=Path, default=None, help="Write detailed JSON report")
    parser.add_argument("--strict", action="store_true", help="Exit 1 if any finding is detected")
    parser.add_argument("--max-details", type=int, default=30, help="Max sample findings to print (default: 30)")
    args = parser.parse_args()

    missing = [p for p in args.paths if not p.exists()]
    if missing:
        for mp in missing:
            print(f"[ERROR] Path not found: {mp}", file=sys.stderr)
        return 2

    report = lint_paths(args.paths)

    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps(report, indent=2), encoding="utf-8")

    print("=" * 72)
    print(f"PC Readability Lint Summary | Files: {report['files_scanned']} | Clean (0 findings): {report['clean_files']} ({report['clean_files_pct']:.1f}%) | Total findings: {report['total_findings']}")
    print("-" * 72)
    if report["counts_by_rule"]:
        for rule_id, cnt in report["counts_by_rule"].items():
            print(f"  {rule_id:<24s}: {cnt}")
    else:
        print("  All 15 rules passed with 0 findings!")

    sm = report["struct_and_field_metrics"]
    if sm["structs_total"] or sm["field_uses_named"] or sm["field_uses_placeholder"]:
        print("-" * 72)
        print(
            f"  Structs recovered (0 placeholders): {sm['structs_zero_unk']}/{sm['structs_total']} ({sm['structs_recovered_pct']:.1f}%)"
            f" | Fields named: {sm['struct_fields_named']}/{sm['struct_fields_total']} ({sm['struct_fields_named_pct']:.1f}%)"
            f" | Pad excluded: {sm['padding_fields_excluded']}"
        )
        print(
            f"  Field uses named (->/.): {sm['field_uses_named']}/{sm['field_uses_named'] + sm['field_uses_placeholder']}"
            f" ({sm['field_uses_named_pct']:.1f}%)"
        )

    if report["findings"] and args.max_details > 0:
        print("-" * 72)
        print(f"Sample findings (showing up to {args.max_details}):")
        for item in report["findings"][: args.max_details]:
            print(f"  {Path(item['file']).name}:{item['line']}: {item['rule']}: {item['text']}")
    print("=" * 72)

    if args.strict and report["total_findings"] > 0:
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
