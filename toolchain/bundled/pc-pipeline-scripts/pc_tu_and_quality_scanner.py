#!/usr/bin/env python3
"""
pc_tu_and_quality_scanner.py — Profile-Driven Pass-2 Typed Draft Translator,
PE Translation-Unit Live-Range Solver & Honest 15-Rule Readability Gate
=============================================================================
Reconstructs grouped draft `.cpp` translation units (`macro/tu_sources/*.cpp`)
without cosmetic variable masking or hardcoded game-specific VAs, and scores
every output honestly using `pc_lint_readability.py` and `pc_compile_check.py`.

Usage:
  python "PC Games/pipeline/scripts/pc_tu_and_quality_scanner.py" "<dump_dir>"
  python "PC Games/pipeline/scripts/pc_tu_and_quality_scanner.py" --game "Kabus 22"
"""

from __future__ import annotations

import argparse
import collections
import json
import math
import re
import struct
import sys
import time
from pathlib import Path
from typing import Any

SCRIPT_DIR = Path(__file__).resolve().parent
GOLEM_ROOT = SCRIPT_DIR.parents[2]
GAMES_DIR = GOLEM_ROOT / "semantic"
VAULT_GAMES_DIR = GOLEM_ROOT / "vault" / "pc" / "games"
PROFILES_DIR = GOLEM_ROOT / "vault" / "pc" / "codex" / "profiles"

sys.path.insert(0, str(SCRIPT_DIR))
from pc_lint_readability import (  # noqa: E402
    UNKNOWN_FIELD_RE,
    lint_paths,
    scan_struct_and_field_metrics,
)
from pc_compile_check import check_compilation_and_abi  # noqa: E402

# ---------------------------------------------------------------------------
# DirectX 9 Render States & COM Vtable Maps (Generic Win32/DX9 Constants)
# ---------------------------------------------------------------------------
D3DRS_NAMES: dict[int, str] = {
    7: "D3DRS_ZENABLE",
    8: "D3DRS_FILLMODE",
    9: "D3DRS_SHADEMODE",
    14: "D3DRS_ZWRITEENABLE",
    15: "D3DRS_ALPHATESTENABLE",
    19: "D3DRS_SRCBLEND",
    20: "D3DRS_DESTBLEND",
    22: "D3DRS_CULLMODE",
    23: "D3DRS_ZFUNC",
    24: "D3DRS_ALPHAREF",
    25: "D3DRS_ALPHAFUNC",
    27: "D3DRS_ALPHABLENDENABLE",
    28: "D3DRS_FOGENABLE",
    34: "D3DRS_FOGCOLOR",
    35: "D3DRS_FOGTABLEMODE",
    36: "D3DRS_FOGSTART",
    37: "D3DRS_FOGEND",
    38: "D3DRS_FOGDENSITY",
    52: "D3DRS_STENCILENABLE",
    137: "D3DRS_LIGHTING",
    139: "D3DRS_AMBIENT",
    154: "D3DRS_COLORVERTEX",
    168: "D3DRS_COLORWRITEENABLE",
    171: "D3DRS_BLENDOP",
    174: "D3DRS_SCISSORTESTENABLE",
    175: "D3DRS_SLOPESCALEDEPTHBIAS",
    195: "D3DRS_DEPTHBIAS",
}

D3D9_DEVICE_VTABLE: dict[int, str] = {
    0x00: "QueryInterface",
    0x04: "AddRef",
    0x08: "Release",
    0x0C: "TestCooperativeLevel",
    0x1C: "GetDeviceCaps",
    0x38: "GetDisplayMode",
    0x40: "Reset",
    0x44: "Present",
    0x48: "GetBackBuffer",
    0x5C: "CreateTexture",
    0x60: "CreateVolumeTexture",
    0x64: "CreateCubeTexture",
    0x68: "CreateVertexBuffer",
    0x6C: "CreateIndexBuffer",
    0x70: "CreateRenderTarget",
    0x74: "CreateDepthStencilSurface",
    0x78: "UpdateSurface",
    0x7C: "UpdateTexture",
    0x80: "GetRenderTargetData",
    0x88: "StretchRect",
    0x94: "SetRenderTarget",
    0x98: "GetRenderTarget",
    0x9C: "SetDepthStencilSurface",
    0xA0: "GetDepthStencilSurface",
    0xA4: "BeginScene",
    0xA8: "EndScene",
    0xAC: "Clear",
    0xB0: "SetTransform",
    0xB4: "GetTransform",
    0xBC: "SetViewport",
    0xC0: "GetViewport",
    0xC4: "SetMaterial",
    0xCC: "SetLight",
    0xD4: "LightEnable",
    0xDC: "SetClipPlane",
    0xE4: "SetRenderState",
    0xE8: "GetRenderState",
    0x104: "SetTexture",
    0x10C: "SetTextureStageState",
    0x114: "SetSamplerState",
    0x12C: "SetScissorRect",
    0x13C: "SetFVF",
    0x144: "CreateVertexShader",
    0x148: "SetVertexShader",
    0x14C: "SetVertexShaderConstantF",
    0x15C: "SetVertexDeclaration",
    0x164: "SetFVF_Or_StreamFreq",
    0x190: "SetStreamSource",
    0x1A0: "SetIndices",
    0x1A8: "DrawPrimitive",
    0x1AC: "DrawIndexedPrimitive",
    0x1B0: "DrawPrimitiveUP",
    0x1B4: "DrawIndexedPrimitiveUP",
}

D3DX_EFFECT_VTABLE: dict[int, str] = {
    0x08: "Release",
    0x24: "GetParameterByName",
    0x38: "GetTechniqueByName",
    0x50: "SetValue",
    0x58: "SetBool",
    0x60: "SetBoolArray",
    0x68: "SetInt",
    0x78: "SetFloat",
    0x80: "SetFloatArray",
    0x88: "SetVector",
    0x90: "SetVectorArray",
    0x98: "SetMatrix",
    0xA0: "SetMatrixArray",
    0xB8: "SetTexture",
    0xDC: "SetTechnique",
    0xFC: "Begin",
    0x100: "BeginPass",
    0x104: "CommitChanges",
    0x108: "EndPass",
    0x10C: "End",
    0x114: "OnLostDevice",
    0x118: "OnResetDevice",
}

UNIVERSAL_TOPIC_RULES: list[tuple[str, tuple[str, ...]]] = [
    ("LifecycleAndInit", ("ctor", "dtor", "destructor", "init", "create", "destroy", "release", "reset", "clear", "open", "close", "alloc", "free")),
    ("FileIOAndStreaming", ("load", "save", "read", "write", "parse", "file", "stream", "cache", "path")),
    ("AnimationAndSkeleton", ("anim", "bone", "socket", "skin", "skel", "ragdoll", "pose", "blend")),
    ("PhysicsAndCollision", ("phys", "collid", "ray", "hit", "force", "vel", "aabb", "bound", "rigid")),
    ("CombatAndWeapons", ("weapon", "fire", "shoot", "aim", "recoil", "ammo", "damage", "explosion", "grenade")),
    ("AIAndNavigation", ("bot", "npc", "ai", "path", "sight", "target", "cover", "patrol")),
    ("UIAndMenus", ("menu", "hud", "font", "text", "cursor", "slider", "button", "rect", "dialog", "screen")),
    ("AudioAndInput", ("sound", "music", "audio", "voice", "key", "mouse", "input", "bind")),
    ("RenderingAndShaders", ("render", "draw", "shader", "effect", "texture", "mesh", "light", "shadow", "camera", "frustum", "viewport")),
    ("CoreAndUpdate", ("",)),
]

# Regex patterns for safe AST/text transformations
RE_DEREF_OFFSET = re.compile(
    r"\*\s*\(\s*([a-zA-Z0-9_]+(?:\s*\*+)?)\s*\)\s*\(\s*(?:\([a-zA-Z0-9_\s\*]+\)\s*)?([a-zA-Z_][a-zA-Z0-9_]*(?:->[a-zA-Z_][a-zA-Z0-9_]*)?)\s*\+\s*(-?0x[0-9a-fA-F]+|-?\d+)\s*\)"
)
RE_ADDR_OFFSET = re.compile(
    r"(?<!\*)\(\s*([a-zA-Z0-9_]+\s*\*+)\s*\)\s*\(\s*(?:\([a-zA-Z0-9_\s\*]+\)\s*)?([a-zA-Z_][a-zA-Z0-9_]*(?:->[a-zA-Z_][a-zA-Z0-9_]*)?)\s*\+\s*(0x[0-9a-fA-F]+|\d+)\s*\)"
)
RE_BARE_VAR_PLUS_OFF = re.compile(
    r"\b([a-zA-Z_][a-zA-Z0-9_]*)\s*\+\s*(0x[0-9a-fA-F]+|\d+)\b(?!\s*\])"
)
RE_COM_CALL_FULL = re.compile(
    r"\(\s*\*\*\s*\(\s*code\s*\*\*\s*\)\s*\(\s*\*\s*(?:\(\s*[a-zA-Z0-9_\s\*]+\s*\)\s*)?([a-zA-Z0-9_\->\.]+)\s*\+\s*(0x[0-9a-fA-F]+|\d+)\s*\)\s*\)\s*\(([^;\n]*)\)"
)
RE_MSVC_STRCPY_1 = re.compile(
    r"([a-zA-Z0-9_]+)\s*=\s*-\s*\(int\)\s*([a-zA-Z0-9_]+)\s*;\s*"
    r"do\s*\{\s*"
    r"([a-zA-Z0-9_]+)\s*=\s*\*\s*\2\s*;\s*"
    r"\2\s*\[\s*\(int\)\s*\(\s*([a-zA-Z0-9_\->\.]+)\s*\+\s*\1\s*\)\s*\]\s*=\s*\3\s*;\s*"
    r"\2\s*=\s*\2\s*\+\s*1\s*;\s*"
    r"\}\s*while\s*\(\s*\3\s*!=\s*'\\0'\s*\)\s*;",
    re.DOTALL,
)
RE_MSVC_STRCPY_2 = re.compile(
    r"([a-zA-Z0-9_]+)\s*=\s*([a-zA-Z0-9_\->\.]+)\s*;\s*"
    r"([a-zA-Z0-9_]+)\s*=\s*\(\s*([^;\n]+?)\s*\)\s*-\s*\(int\)\s*\1\s*;\s*"
    r"do\s*\{\s*"
    r"([a-zA-Z0-9_]+)\s*=\s*\*\s*\1\s*;\s*"
    r"\1\s*\[\s*\3\s*\]\s*=\s*\5\s*;\s*"
    r"\1\s*=\s*\1\s*\+\s*1\s*;\s*"
    r"\}\s*while\s*\(\s*\5\s*!=\s*'\\0'\s*\)\s*;",
    re.DOTALL,
)
RE_MSVC_REP_MOVSD = re.compile(
    r"([a-zA-Z0-9_]+)\s*=\s*([^;\n]+?)\s*;\s*"
    r"([a-zA-Z0-9_]+)\s*=\s*([^;\n]+?)\s*;\s*"
    r"for\s*\(\s*([a-zA-Z0-9_]+)\s*=\s*(0x[0-9a-fA-F]+|\d+)\s*;\s*\5\s*!=\s*0\s*;\s*\5\s*=\s*\5\s*\+\s*-1\s*\)\s*\{\s*"
    r"\*\s*\3\s*=\s*\*\s*\1\s*;\s*"
    r"\1\s*=\s*\1\s*\+\s*1\s*;\s*"
    r"\3\s*=\s*\3\s*\+\s*1\s*;\s*"
    r"\}",
    re.DOTALL,
)
RE_GS_COOKIE_INIT = re.compile(
    r"^\s*([a-zA-Z0-9_]+)\s*=\s*(?:DAT_[0-9a-fA-F]+|g_[a-zA-Z0-9_]+)\s*\^\s*[^;\n]+;\s*\n",
    re.MULTILINE,
)
RE_GS_COOKIE_CHECK = re.compile(
    r"^\s*(?:CRT__)?__security_check_cookie(?:_[0-9a-fA-F]+)?\s*\([^;\n]*\)\s*;\s*\n",
    re.MULTILINE,
)
RE_SEH_PROLOG = re.compile(
    r"^\s*(?:ExceptionList\s*=\s*&\w+;|(?:\w+\s*=\s*)?ExceptionList;|puStack_[0-9a-fA-F]+\s*=\s*&LAB_[0-9a-fA-F]+;)\s*\n",
    re.MULTILINE,
)
RE_X87_U32_TO_FLOAT = re.compile(
    r"(?P<ind>[ \t]*)(?P<dst>[a-zA-Z_][a-zA-Z0-9_]*)\s*=\s*\(float\)\s*(?P<src>[^;\n]+);\s*\n"
    r"[ \t]*if\s*\(\s*(?:\(int\)\s*)?(?P=src)\s*<\s*0\s*\)\s*\{\s*\n"
    r"[ \t]*(?P=dst)\s*=\s*(?P=dst)\s*\+\s*4\.2949673e\+09;\s*\n"
    r"[ \t]*\}",
    re.MULTILINE,
)
RE_FUNC_SIG_LINE = re.compile(
    r"^([a-zA-Z_][a-zA-Z0-9_\s\*]*?)\s+(?:__[a-z]+\s+)?([a-zA-Z_][a-zA-Z0-9_:]*)\s*\(([^)]*)\)\s*$",
    re.MULTILINE,
)
RE_COMPOUND_ASSIGN = re.compile(
    r"^(\s*)([a-zA-Z_][a-zA-Z0-9_\->\.\[\]]*)\s*=\s*\2\s*(\+|\-|\||\&|\^)\s*([^;\n]+);\s*$",
    re.MULTILINE,
)

GHIDRA_TYPE_MAP: dict[str, str] = {
    "undefined4": "uint32_t",
    "undefined2": "uint16_t",
    "undefined1": "uint8_t",
    "undefined8": "uint64_t",
    "undefined": "uint8_t",
    "byte": "uint8_t",
    "ushort": "uint16_t",
    "uint": "uint32_t",
    "ulong": "uint32_t",
    "ulonglong": "uint64_t",
    "longlong": "int64_t",
}

MAX_TU_FUNCTIONS = 22
MAX_TU_LINES = 950


def parse_int_auto(s: str) -> int:
    s = s.strip()
    return int(s, 16) if s.lower().startswith(("0x", "-0x")) else int(s, 10)


def load_engine_profile_rules(decompiler: Any) -> dict[str, Any]:
    """Load `translator_rules` from `pipeline/engine_profiles/<profile>.json`."""
    meta = getattr(decompiler, "symbol_meta", {}) or {}
    profile_id = meta.get("engine_profile")
    if not profile_id and getattr(decompiler, "is_argon5", False):
        profile_id = "argon5_silden"
    if not profile_id:
        return {}
    prof_path = PROFILES_DIR / f"{profile_id}.json"
    if not prof_path.exists():
        return {}
    try:
        data = json.loads(prof_path.read_text(encoding="utf-8"))
        rules = data.get("translator_rules", {})
        return rules if isinstance(rules, dict) else {}
    except Exception:
        return {}


def normalize_clean_class_name(cls_name: str | None, rules: dict[str, Any] | None = None) -> str:
    if not cls_name:
        return ""
    overrides = (rules or {}).get("clean_class_name_overrides", {})
    if cls_name in overrides:
        return str(overrides[cls_name])
    cleaned = re.sub(r"_0[0-9a-fA-F]{7}$", "", cls_name)
    return str(overrides.get(cleaned, cleaned))


def try_fold_ieee754_float32(val: int) -> str | None:
    if 0x00400000 <= val <= 0x09FFFFFF:
        return None
    exp = (val >> 23) & 0xFF
    if exp < 115 or exp > 148:
        return None
    try:
        f_val = struct.unpack("<f", struct.pack("<I", val))[0]
    except Exception:
        return None
    if not math.isfinite(f_val) or abs(f_val) < 1e-4 or abs(f_val) > 1e6:
        return None
    for dec in (1, 2, 3, 4):
        r_val = round(f_val, dec)
        if r_val == 0.0:
            continue
        repacked = struct.unpack("<I", struct.pack("<f", r_val))[0]
        if abs(repacked - val) <= 1:
            s = f"{r_val:.{dec}f}"
            if "." in s:
                s = s.rstrip("0")
                if s.endswith("."):
                    s += "0"
            return f"{s}f"
    return None


def try_fold_ieee754_float64(val: int) -> str | None:
    exp = (val >> 52) & 0x7FF
    if exp < 1011 or exp > 1044:
        return None
    try:
        d_val = struct.unpack("<d", struct.pack("<Q", val))[0]
    except Exception:
        return None
    if not math.isfinite(d_val) or abs(d_val) < 1e-4 or abs(d_val) > 1e6:
        return None
    for dec in (1, 2, 3, 4):
        r_val = round(d_val, dec)
        if r_val == 0.0:
            continue
        if abs(r_val - d_val) <= abs(d_val) * 1e-6:
            s = f"{r_val:.{dec}f}"
            if "." in s:
                s = s.rstrip("0")
                if s.endswith("."):
                    s += "0"
            return s
    return None


def clean_ghidra_types(text: str, is_return_type: bool = False) -> str:
    if is_return_type and text.strip() == "undefined":
        return "void"
    for g_t, c_t in GHIDRA_TYPE_MAP.items():
        text = re.sub(rf"\b{g_t}\b", c_t, text)
    return text


def _collect_scalar_float_vars(raw_c: str) -> set[str]:
    """Identify locals/params clearly declared as float/double/bool so they are never mis-typed as struct*."""
    non_ptrs: set[str] = set()
    for m in re.finditer(r"\b(fVar\d+|dVar\d+|bVar\d+)\b", raw_c):
        non_ptrs.add(m.group(1))
    for m in re.finditer(r"^\s*(?:float|double|bool|float10)\s+([A-Za-z_][A-Za-z0-9_]*)\s*;", raw_c, re.M):
        non_ptrs.add(m.group(1))
    return non_ptrs


def infer_variable_struct_types(
    raw_c: str,
    rec_class_name: str | None,
    rec_resolved_name: str,
    struct_fields: dict[str, dict[int, tuple[str, str, str]]],
    rules: dict[str, Any],
) -> dict[str, str]:
    """Infer struct pointer bindings safely without mis-typing scalars or low-confidence locals."""
    var_to_struct: dict[str, str] = {}
    if rec_class_name:
        var_to_struct["in_ECX"] = rec_class_name

    non_ptr_vars = _collect_scalar_float_vars(raw_c)

    var_offsets: dict[str, set[int]] = collections.defaultdict(set)
    for regex in (RE_DEREF_OFFSET, RE_ADDR_OFFSET):
        for m in regex.finditer(raw_c):
            v = m.group(2)
            if v in non_ptr_vars or v.startswith(("local_", "stack_")):
                continue
            try:
                off = parse_int_auto(m.group(3))
                if 0 <= off <= 0x20000:
                    var_offsets[v].add(off)
            except Exception:
                pass

    offset_struct_owners: dict[int, list[str]] = collections.defaultdict(list)
    for s_name, f_map in struct_fields.items():
        for off in f_map.keys():
            offset_struct_owners[off].append(s_name)

    dynamic_structs = set(rules.get("dynamic_structs", ()))
    factory_callees: dict[str, list[str]] = rules.get("factory_callees", {})

    # 1. Explicit factory call provenance from engine profile
    for m_assign in re.finditer(r"\b([a-zA-Z_][a-zA-Z0-9_]*)\s*=\s*([a-zA-Z0-9_]+)\s*\(", raw_c):
        lhs_var, callee_tok = m_assign.group(1), m_assign.group(2)
        if lhs_var in non_ptr_vars:
            continue
        for target_cls, keywords in factory_callees.items():
            if any(k in callee_tok for k in keywords):
                var_to_struct[lhs_var] = target_cls
                break

    # 2. High-confidence offset-fingerprint scoring (require >= 2 matched offsets OR unique >= 0x40 offset)
    for v, offs in var_offsets.items():
        if v in var_to_struct or not offs or v in non_ptr_vars:
            continue

        best_struct: str | None = None
        best_score = 0.0

        for s_name, f_map in struct_fields.items():
            if not f_map:
                continue
            matched = offs & set(f_map.keys())
            if not matched:
                continue
            has_unique_high = any(
                m_off >= 0x40 and len(offset_struct_owners.get(m_off, ())) == 1
                for m_off in matched
            )
            if len(matched) < 2 and not has_unique_high:
                continue
            score = 0.0
            for m_off in matched:
                owners = len(offset_struct_owners.get(m_off, ()))
                rarity_bonus = 2.5 if owners == 1 else (1.5 if owners <= 3 else 0.5)
                high_off_bonus = 2.0 if m_off >= 0x80 else (1.0 if m_off >= 0x20 else 0.3)
                score += rarity_bonus + high_off_bonus
            if s_name in dynamic_structs:
                score += 0.75
            coverage = len(matched) / len(offs)
            score *= (0.5 + 0.5 * coverage)

            if score > best_score:
                best_score = score
                best_struct = s_name

        if best_struct and best_score >= 4.0:
            var_to_struct[v] = best_struct

    # 3. 1-hop verified field-type propagation: `v2 = *(type *)(v1 + off)` where `v1` is bound to `S`
    for _ in range(2):
        for m_hop in re.finditer(
            r"\b([a-zA-Z_][a-zA-Z0-9_]*)\s*=\s*\*\s*\(\s*[a-zA-Z0-9_\s\*]+\s*\)\s*\(\s*([a-zA-Z_][a-zA-Z0-9_]*)\s*\+\s*(0x[0-9a-fA-F]+|\d+)\s*\)",
            raw_c,
        ):
            lhs_v, base_v, off_s = m_hop.group(1), m_hop.group(2), m_hop.group(3)
            if lhs_v in var_to_struct or lhs_v in non_ptr_vars or base_v not in var_to_struct:
                continue
            base_s = var_to_struct[base_v]
            off = parse_int_auto(off_s)
            f_tuple = struct_fields.get(base_s, {}).get(off)
            if f_tuple:
                f_type, _, _ = f_tuple
                clean_t = f_type.replace("*", "").replace("struct ", "").strip()
                if "*" in f_type and clean_t in struct_fields:
                    var_to_struct[lhs_v] = clean_t

    return var_to_struct


def lookup_field_entry(
    s_name: str,
    off: int,
    struct_fields: dict[str, dict[int, tuple[str, str, str]]],
) -> tuple[str, str]:
    s_map = struct_fields.get(s_name, {})
    if off in s_map:
        return s_map[off][0], s_map[off][1]
    return "uint32_t", f"unk_0x{off:X}"


def humanize_function_c_body(
    rec: Any,
    decompiler: Any,
    rules: dict[str, Any] | None = None,
) -> str:
    """Transform raw Ghidra C into a safer, profile-driven Pass-2 draft without cosmetic disguising."""
    c_text = rec.raw_c_body
    if not c_text:
        return c_text

    if rules is None:
        rules = load_engine_profile_rules(decompiler)

    struct_fields = decompiler.struct_fields
    d3d_device_vas = [v.lower() for v in rules.get("d3d_device_vas", ())]
    common_globals = rules.get("common_unnamed_globals", {})
    struct_var_prefix = rules.get("struct_var_prefix", {})

    # 1. Strip Visual Studio `/GS` stack cookie & SEH setup noise
    c_text = RE_GS_COOKIE_INIT.sub("", c_text)
    c_text = RE_GS_COOKIE_CHECK.sub("", c_text)
    c_text = RE_SEH_PROLOG.sub("", c_text)

    # 2. Fold x87 uint32->float compensation & MSVC inlined strcpy/memcpy loops
    c_text = RE_X87_U32_TO_FLOAT.sub(r"\g<ind>\g<dst> = (float)(uint32_t)(\g<src>);", c_text)
    c_text = RE_MSVC_STRCPY_1.sub(r"strcpy(\4, \2);", c_text)
    c_text = RE_MSVC_STRCPY_2.sub(r"strcpy((char*)(\4), \2);", c_text)

    def _fold_rep_movsd(m: re.Match[str]) -> str:
        src_expr = m.group(2).strip()
        dst_expr = m.group(4).strip()
        dwords = parse_int_auto(m.group(6))
        return f"memcpy({dst_expr}, {src_expr}, 0x{dwords * 4:X});"

    c_text = RE_MSVC_REP_MOVSD.sub(_fold_rep_movsd, c_text)

    # 3. Infer verified struct pointer types safely
    var_to_struct = infer_variable_struct_types(
        raw_c=c_text,
        rec_class_name=rec.class_name,
        rec_resolved_name=rec.resolved_name,
        struct_fields=struct_fields,
        rules=rules,
    )

    # 4. Rewrite `*(type *)(var + off)` ONLY for bound struct variables (never arbitrary unverified pointers)
    def _replace_deref_offset(m: re.Match[str]) -> str:
        var_name = m.group(2)
        off_str = m.group(3)
        try:
            off = parse_int_auto(off_str)
        except Exception:
            return m.group(0)
        if off < 0 or off > 0x20000:
            return m.group(0)
        if var_name in var_to_struct:
            s_name = var_to_struct[var_name]
            _, fname = lookup_field_entry(s_name, off, struct_fields)
            target_var = "this" if var_name == "in_ECX" else var_name
            return f"{target_var}->{fname}"
        return m.group(0)

    def _replace_addr_offset(m: re.Match[str]) -> str:
        var_name = m.group(2)
        off_str = m.group(3)
        try:
            off = parse_int_auto(off_str)
        except Exception:
            return m.group(0)
        if off <= 0 or off > 0x20000:
            return m.group(0)
        if var_name in var_to_struct:
            s_name = var_to_struct[var_name]
            _, fname = lookup_field_entry(s_name, off, struct_fields)
            target_var = "this" if var_name == "in_ECX" else var_name
            return f"&{target_var}->{fname}"
        return m.group(0)

    for _ in range(2):
        c_text = RE_DEREF_OFFSET.sub(_replace_deref_offset, c_text)
        c_text = RE_ADDR_OFFSET.sub(_replace_addr_offset, c_text)

    def _replace_bare_var_plus_off(m: re.Match[str]) -> str:
        var_name = m.group(1)
        off_str = m.group(2)
        if var_name not in var_to_struct:
            return m.group(0)
        try:
            off = parse_int_auto(off_str)
        except Exception:
            return m.group(0)
        if off <= 0 or off > 0x20000:
            return m.group(0)
        s_name = var_to_struct[var_name]
        ftype, fname = lookup_field_entry(s_name, off, struct_fields)
        # Only turn `var + 0xOFF` into `&var->field` when field is an array/char/byte buffer
        if "[" not in ftype and "char" not in ftype and "uint8_t" not in ftype:
            return m.group(0)
        target_var = "this" if var_name == "in_ECX" else var_name
        return f"&{target_var}->{fname}"

    c_text = RE_BARE_VAR_PLUS_OFF.sub(_replace_bare_var_plus_off, c_text)

    if "in_ECX" in c_text and "in_ECX" in var_to_struct:
        _, fname0 = lookup_field_entry(var_to_struct["in_ECX"], 0, struct_fields)
        c_text = re.sub(r"\*\s*\(\s*[a-zA-Z0-9_\s\*]+\s*\)\s*in_ECX\b", f"this->{fname0}", c_text)
        c_text = re.sub(r"\*in_ECX\b", f"this->{fname0}", c_text)
        c_text = re.sub(r"\bin_ECX\b", "this", c_text)

    # 5. Humanize DirectX 9 & COM Vtable Calls using profile D3DDevice VAs
    def _is_d3d_dev_expr(expr: str) -> bool:
        low = expr.lower()
        return any(va in low for va in d3d_device_vas) or "d3ddevice" in low

    def _humanize_com_call(m: re.Match[str]) -> str:
        obj_expr = m.group(1).strip()
        off = parse_int_auto(m.group(2))
        args_str = m.group(3).strip()

        dev_method = D3D9_DEVICE_VTABLE.get(off)
        fx_method = D3DX_EFFECT_VTABLE.get(off)
        if not dev_method and not fx_method:
            return f"{obj_expr}->vtbl_0x{off:X}({args_str})"

        is_dev = _is_d3d_dev_expr(obj_expr) or (dev_method is not None and fx_method is None)
        method_name = (dev_method or fx_method) if is_dev else (fx_method or dev_method)
        arg_parts = [a.strip() for a in args_str.split(",")] if args_str else []
        if arg_parts:
            arg_parts = arg_parts[1:]

        if is_dev and off == 0xE4 and len(arg_parts) >= 1:
            try:
                rs_id = parse_int_auto(arg_parts[0])
                if rs_id in D3DRS_NAMES:
                    arg_parts[0] = D3DRS_NAMES[rs_id]
            except Exception:
                pass

        clean_obj = "g_pD3DDevice" if _is_d3d_dev_expr(obj_expr) else obj_expr
        return f"{clean_obj}->{method_name}({', '.join(arg_parts)})"

    c_text = RE_COM_CALL_FULL.sub(_humanize_com_call, c_text)

    # 6. Annotate `.rdata` string VAs and IEEE-754 float/double constants
    def _replace_hex64_const(m: re.Match[str]) -> str:
        val = int(m.group(1), 16)
        folded_d = try_fold_ieee754_float64(val)
        return folded_d if folded_d is not None else m.group(0)

    c_text = re.sub(r"\b0x([0-9a-fA-F]{16})\b", _replace_hex64_const, c_text)

    def _replace_hex_const(m: re.Match[str]) -> str:
        full_hex = m.group(0)
        hex_digits = m.group(1)
        val = int(hex_digits, 16)
        if val in decompiler.strings_by_va:
            s_val = (
                decompiler.strings_by_va[val]
                .replace("\\", "\\\\")
                .replace('"', '\\"')
                .replace("\n", "\\n")
                .replace("\r", "\\r")
            )
            if len(s_val) <= 64:
                return f'"{s_val}"'
        if len(hex_digits) == 8:
            folded_f = try_fold_ieee754_float32(val)
            if folded_f is not None:
                return folded_f
        return full_hex

    c_text = re.sub(r"\b0x([0-9a-fA-F]{6,8})\b", _replace_hex_const, c_text)

    c_text = re.sub(
        r'builtin_strncpy\s*\(\s*([^,]+?)\s*,\s*"([^"]*)"\s*,\s*4\s*\)\s*;\s*\n'
        r'\s*builtin_strncpy\s*\(\s*[^,]+?\s*,\s*"([^"]*)"\s*,\s*4\s*\)\s*;',
        r'strcpy(\1, "\2\3");',
        c_text,
    )

    # 7. Resolve `FUN_xxxxxxxx` and `DAT_xxxxxxxx` cleanly
    call_site_pushes_by_target: dict[int, list[str]] = {}
    for _, target_va, _, _, pushes in getattr(rec, "call_sites", ()):
        if target_va is not None and pushes and target_va not in call_site_pushes_by_target:
            call_site_pushes_by_target[target_va] = pushes

    rec_clean_cls = normalize_clean_class_name(rec.class_name, rules)

    def _replace_fun_call_or_ref(m: re.Match[str]) -> str:
        hex_s = m.group(1).lower()
        target_va = int(hex_s, 16)
        has_empty_parens = m.group(2) is not None
        t_rec = decompiler.functions.get(target_va)
        r_name = (t_rec.resolved_name if t_rec else decompiler.known_func_names.get(target_va)) or f"func_{hex_s}"

        if "::" in r_name:
            t_cls, t_meth = r_name.split("::", 1)
            t_cls = normalize_clean_class_name(t_cls, rules)
            if target_va == rec.va or t_cls != rec_clean_cls or not rec_clean_cls:
                call_ident = t_meth if t_cls == "CRT" else f"{t_cls}::{t_meth}"
            else:
                call_ident = f"this->{t_meth}"
        else:
            call_ident = r_name

        if has_empty_parens:
            pushes = call_site_pushes_by_target.get(target_va)
            if pushes:
                return f"{call_ident}(/* {', '.join(pushes)} */)"
            return f"{call_ident}()"
        return call_ident

    c_text = re.sub(r"\bFUN_([0-9a-fA-F]{8})(\(\s*\))?", _replace_fun_call_or_ref, c_text)

    def _replace_dat_ref(m: re.Match[str]) -> str:
        hex_s = m.group(1).lower()
        if hex_s in common_globals:
            return str(common_globals[hex_s])
        d_va = int(hex_s, 16)
        g_name = decompiler.known_globals.get(d_va)
        if not g_name:
            return f"D_{hex_s.upper()}"
        g_clean = re.sub(r"_[0-9a-fA-F]{8}$", "", g_name)
        m_sg = re.match(r"^(g_[A-Z][A-Za-z0-9]+)_(m_[A-Za-z0-9_]+|unk_0x[0-9A-Fa-f]+|field_0x[0-9A-Fa-f]+)$", g_clean)
        if m_sg:
            return f"{m_sg.group(1)}.{m_sg.group(2)}"
        return g_clean

    c_text = re.sub(r"\b_?DAT_([0-9a-fA-F]{8})\b", _replace_dat_ref, c_text)

    # 8. Replace Ghidra raw types & apply ONLY verified semantic variable renames (NO cosmetic disguising!)
    lines = c_text.splitlines()
    if lines:
        m_sig = RE_FUNC_SIG_LINE.match(lines[0].strip())
        if m_sig:
            ret_t = clean_ghidra_types(m_sig.group(1).strip(), is_return_type=True)
            params_raw = m_sig.group(3).strip()
            param_parts = [p.strip() for p in params_raw.split(",")] if params_raw and params_raw != "void" else []
            new_params: list[str] = []
            for p_decl in param_parts:
                p_clean = clean_ghidra_types(p_decl, is_return_type=False)
                m_pvar = re.search(r"\b(param_\d+)\b", p_clean)
                if m_pvar and m_pvar.group(1) in var_to_struct:
                    p_var = m_pvar.group(1)
                    p_clean = f"{var_to_struct[p_var]}* {p_var}"
                new_params.append(p_clean)
            disp_name = rec.resolved_name if (rec.resolved_name and not rec.resolved_name.startswith("FUN_")) else f"func_{rec.hex_id}"
            if "::" in disp_name:
                d_cls, d_meth = disp_name.split("::", 1)
                disp_name = f"{normalize_clean_class_name(d_cls, rules)}::{d_meth}"
            lines[0] = f"{ret_t} {disp_name}({', '.join(new_params)})"
        else:
            lines[0] = clean_ghidra_types(lines[0], is_return_type=False)
        for i in range(1, len(lines)):
            lines[i] = clean_ghidra_types(lines[i], is_return_type=False)
            m_decl = re.match(r"^(\s*)([a-zA-Z0-9_]+\s*\*?\s+)([a-zA-Z_][a-zA-Z0-9_]*)\s*;\s*$", lines[i])
            if m_decl and m_decl.group(3) in var_to_struct:
                v_name = m_decl.group(3)
                lines[i] = f"{m_decl.group(1)}{var_to_struct[v_name]}* {v_name};"
            if re.match(r"^\s*[a-zA-Z0-9_]+\s+\*?(?:in_ECX|this)(?:->[a-zA-Z0-9_]+)?\s*;\s*$", lines[i]):
                lines[i] = ""

    c_text = "\n".join(ln for ln in lines if ln != "")

    # Rename ONLY variables backed by verified struct pointers, named fields, named globals, or semantic calls
    reserved_names = set(struct_fields.keys()) | set(decompiler.class_fields.keys()) | {"this"}
    used_names: set[str] = set(reserved_names)
    var_renames: dict[str, str] = {}

    def _alloc_unique_var(base_cand: str) -> str:
        cand = base_cand
        suffix_idx = 2
        while cand in used_names:
            cand = f"{base_cand}{suffix_idx}"
            suffix_idx += 1
        used_names.add(cand)
        return cand

    for v_orig, s_name in sorted(var_to_struct.items()):
        if v_orig == "in_ECX":
            continue
        base_pref = struct_var_prefix.get(s_name, f"p{s_name.lstrip('CE')}")
        var_renames[v_orig] = _alloc_unique_var(base_pref)

    # Verified semantic field assignments: `v = obj->m_SemanticField` (ignore placeholder fields)
    for m_fld in re.finditer(
        r"\b([uifdbcs]Var\d+|p[cufibds]?Var\d+|param_\d+|local_[0-9a-fA-F]+)\s*=\s*(?:\([a-zA-Z0-9_\s\*]+\))?\s*(?:[a-zA-Z0-9_\.\->]+->|\bg_[A-Za-z0-9_]+\.)([A-Za-z_][A-Za-z0-9_]*)\b",
        c_text,
    ):
        v_tok, fld_name = m_fld.group(1), m_fld.group(2)
        if v_tok in var_renames or UNKNOWN_FIELD_RE.match(fld_name):
            continue
        clean_tail = fld_name[2:] if fld_name.startswith("m_") else fld_name
        if len(clean_tail) >= 3:
            var_renames[v_tok] = _alloc_unique_var(clean_tail)

    # Named global assignments: `v = g_fDeltaTime`
    for m_glb in re.finditer(
        r"\b([uifdbcs]Var\d+|p[cufibds]?Var\d+|local_[0-9a-fA-F]+)\s*=\s*(?:\(\s*([a-zA-Z0-9_]+)\s*\))?\s*\bg_([A-Za-z0-9_]+)\b",
        c_text,
    ):
        v_tok, cast_t, glb_tail = m_glb.group(1), m_glb.group(2), m_glb.group(3)
        if v_tok in var_renames or glb_tail.startswith("CClass_") or "_unk_" in glb_tail:
            continue
        if len(glb_tail) >= 3:
            if cast_t == "float" and glb_tail.startswith("n") and len(glb_tail) > 1 and glb_tail[1].isupper():
                glb_tail = "f" + glb_tail[1:]
            var_renames[v_tok] = _alloc_unique_var(glb_tail)

    if var_renames:
        rep_pat = re.compile(r"\b(?:" + "|".join(re.escape(k) for k in sorted(var_renames.keys(), key=len, reverse=True)) + r")\b")
        c_text = rep_pat.sub(lambda m: var_renames[m.group(0)], c_text)

    # 9. Compound assignments (`x = x + y;` -> `x += y;`)
    def _fold_compound_assign(m: re.Match[str]) -> str:
        indent, lhs, op, rhs = m.group(1), m.group(2), m.group(3), m.group(4).strip()
        if op == "+" and rhs.startswith("-"):
            return f"{indent}{lhs} -= {rhs[1:].strip()};"
        return f"{indent}{lhs} {op}= {rhs};"

    c_text = RE_COMPOUND_ASSIGN.sub(_fold_compound_assign, c_text)
    return c_text


def function_logical_sort_key(rec: Any) -> tuple[int, str, int]:
    r_name = rec.resolved_name or f"func_{rec.hex_id}"
    meth = r_name.split("::", 1)[1] if "::" in r_name else r_name
    m_low = meth.lower()
    cls_low = (rec.class_name or "").lower()

    if m_low == cls_low or any(m_low.startswith(p) for p in ("ctor", "dtor", "destructor", "scalardeleting", "init", "create", "destroy", "release", "reset", "clear", "open", "close")):
        phase = 0
    elif any(m_low.startswith(p) for p in ("update", "tick", "handle", "dispatch", "process", "execute", "start", "switch", "set", "get", "is", "has", "check", "find")):
        phase = 1
    elif any(m_low.startswith(p) for p in ("build", "spawn", "add", "register", "load", "save", "parse", "rebuild")):
        phase = 2
    elif any(m_low.startswith(p) for p in ("render", "draw")):
        phase = 3
    else:
        phase = 2
    return (phase, meth, rec.va)


def classify_and_split_large_tu(
    tu_name: str,
    funcs: list[Any],
    class_topic_rules: dict[str, Any] | None = None,
) -> list[tuple[str, list[Any]]]:
    total_lines = sum((getattr(r, "humanized_c_body", "") or r.raw_c_body or "").count("\n") + 6 for r in funcs)
    is_catchall_bucket = tu_name in (
        "Core_Engine", "Scene_Renderer", "UI_HUD_Menus", "AI_NPCs",
        "Audio_Input_IO", "Physics_Collision", "Player_Camera", "Weapons_Items", "General_Utility",
    )

    if len(funcs) <= MAX_TU_FUNCTIONS and total_lines <= MAX_TU_LINES and not is_catchall_bucket:
        return [(tu_name, sorted(funcs, key=function_logical_sort_key))]

    custom = (class_topic_rules or {}).get(tu_name)
    rules: list[tuple[str, tuple[str, ...]]] = (
        [(str(item[0]), tuple(item[1])) for item in custom]
        if custom
        else UNIVERSAL_TOPIC_RULES
    )
    buckets: dict[str, list[Any]] = collections.defaultdict(list)

    for rec in funcs:
        r_name = (rec.resolved_name or "").lower()
        meth = r_name.split("::", 1)[1] if "::" in r_name else r_name
        strs_joined = " ".join(getattr(rec, "strings", ())[:6]).lower()
        probe = f"{meth} {strs_joined}"

        chosen_topic = rules[-1][0]
        for topic_name, kw_tuple in rules:
            if not kw_tuple or kw_tuple == ("",):
                chosen_topic = topic_name
                break
            if any(kw in probe for kw in kw_tuple if kw):
                chosen_topic = topic_name
                break
        buckets[chosen_topic].append(rec)

    default_topic = rules[-1][0]
    if len(buckets) > 2:
        for t_key in list(buckets.keys()):
            if t_key != default_topic and len(buckets[t_key]) <= 2:
                buckets[default_topic].extend(buckets.pop(t_key))

    result: list[tuple[str, list[Any]]] = []
    for topic_name, b_funcs in sorted(buckets.items(), key=lambda kv: kv[0]):
        b_sorted = sorted(b_funcs, key=function_logical_sort_key)
        sub_tu_base = f"{tu_name}_{topic_name}" if len(buckets) > 1 else tu_name
        if len(b_sorted) > 28:
            chunk_size = 22
            num_parts = (len(b_sorted) + chunk_size - 1) // chunk_size
            for p_idx in range(num_parts):
                chunk = b_sorted[p_idx * chunk_size : (p_idx + 1) * chunk_size]
                result.append((f"{sub_tu_base}_Part{p_idx + 1}", chunk))
        else:
            result.append((sub_tu_base, b_sorted))

    return result


# ---------------------------------------------------------------------------
# PE Translation-Unit Live-Range Solver & Honest 15-Rule Readability Scanner
# ---------------------------------------------------------------------------
def build_pc_tus_and_readability_atlas(decompiler: Any) -> dict[str, Any]:
    """
    1. Groups engine functions into Pass-2 typed draft TUs (`macro/tu_sources/<TU>.cpp`)
       using engine-profile rules when available.
    2. Audits `reconstructed_structs.h` with Clang (`pc_compile_check.py`).
    3. Scores `tu_sources/*.cpp` + `reconstructed_structs.h` honestly with `pc_lint_readability.py`.
    4. Emits `macro/READABILITY_AND_TU_ATLAS.md` and `macro/tu_and_quality_report.json`.
    """
    t0 = time.time()
    rules = load_engine_profile_rules(decompiler)
    class_topic_rules = rules.get("class_topic_rules", {})

    engine_limit = decompiler.get_engine_limit()
    engine_funcs = [
        decompiler.functions[va]
        for va in sorted(decompiler.functions.keys())
        if va < engine_limit
    ]

    tu_dir = decompiler.macro_dir / "tu_sources"
    tu_dir.mkdir(parents=True, exist_ok=True)
    for old_f in tu_dir.glob("*.cpp"):
        old_f.unlink(missing_ok=True)

    for rec in engine_funcs:
        rec.humanized_c_body = humanize_function_c_body(rec, decompiler, rules=rules)

    base_tu_groups: dict[str, list[Any]] = collections.defaultdict(list)
    for rec in engine_funcs:
        if rec.class_name:
            tu_name = normalize_clean_class_name(rec.class_name, rules)
        elif "::" in (rec.resolved_name or ""):
            tu_name = normalize_clean_class_name(rec.resolved_name.split("::", 1)[0], rules)
        else:
            tu_name = rec.subsystem or "Core_Engine"
        base_tu_groups[tu_name].append(rec)

    tu_groups: dict[str, list[Any]] = {}
    for base_name, funcs in sorted(base_tu_groups.items()):
        for sub_tu_name, sub_funcs in classify_and_split_large_tu(base_name, funcs, class_topic_rules):
            tu_groups[sub_tu_name] = sub_funcs

    private_dat_spans: list[tuple[int, int, int]] = []
    for d_va in set(decompiler.dat_writers.keys()) | set(decompiler.dat_readers.keys()):
        users = sorted(
            u for u in (decompiler.dat_writers.get(d_va, set()) | decompiler.dat_readers.get(d_va, set()))
            if u < engine_limit
        )
        if 2 <= len(users) <= 18 and (users[-1] - users[0]) <= 0x18000:
            private_dat_spans.append((users[0], users[-1], d_va))

    tu_summaries: list[dict[str, Any]] = []
    for tu_name, funcs in sorted(tu_groups.items(), key=lambda x: x[0]):
        va_min = min(r.va for r in funcs)
        va_max = max(r.va for r in funcs)
        tu_lines = [
            "/*",
            " * ============================================================================",
            f" * Pass-2 Typed Draft Translation Unit: {tu_name}.cpp (Ghidra Lift — NOT L5 Verified)",
            f" * Binary: {decompiler.binary_name} | Subsystem: {funcs[0].subsystem}",
            f" * Functions: {len(funcs)} | Address Range: 0x{va_min:08x} .. 0x{va_max:08x}",
            " * ============================================================================",
            " */",
            '#include "../reconstructed_structs.h"',
            "",
        ]

        for rec in funcs:
            tu_lines.append(
                f"// ----------------------------------------------------------------------------\n"
                f"// {rec.resolved_name} (VA: 0x{rec.hex_id} | Size: {rec.size} bytes)\n"
                f"// ----------------------------------------------------------------------------\n"
                f"{rec.humanized_c_body}\n"
            )

        safe_tu_file = re.sub(r"[^a-zA-Z0-9_\-]", "_", tu_name) + ".cpp"
        out_cpp = tu_dir / safe_tu_file
        out_cpp.write_text("\n".join(tu_lines), encoding="utf-8")

        tu_sm = scan_struct_and_field_metrics([out_cpp])
        tu_lint = lint_paths([out_cpp])
        tu_summaries.append({
            "tu_name": safe_tu_file,
            "subsystem": funcs[0].subsystem,
            "function_count": len(funcs),
            "va_start": f"0x{va_min:08x}",
            "va_end": f"0x{va_max:08x}",
            "named_field_uses": tu_sm["field_uses_named"],
            "placeholder_field_uses": tu_sm["field_uses_placeholder"],
            "lint_findings": tu_lint["total_findings"],
        })

    # Honest audit across ALL draft tu_sources + reconstructed_structs.h
    structs_h = decompiler.macro_dir / "reconstructed_structs.h"
    compile_targets = [structs_h] if structs_h.exists() else []
    compile_chk = (
        check_compilation_and_abi(compile_targets, arch="x86", cpp_headers=False)
        if compile_targets
        else {"compile_passed": 0, "compile_failed": 0, "abi_mismatch_count": 0}
    )
    reconstructed_structs_compiles = bool(structs_h.exists() and compile_chk["compile_failed"] == 0)

    lint_report = lint_paths([tu_dir])
    hdr_metrics = scan_struct_and_field_metrics([structs_h] if structs_h.exists() else [])
    tu_metrics = lint_report["struct_and_field_metrics"]
    by_rule = lint_report["counts_by_rule"]

    elapsed = time.time() - t0
    scorecard = {
        "draft_status": "Pass-2 Typed Drafts (NOT Layer-5 Verified)",
        "reconstructed_structs_compiles": reconstructed_structs_compiles,
        "structs_total": hdr_metrics["structs_total"],
        "structs_recovered_zero_unk": hdr_metrics["structs_zero_unk"],
        "structs_recovered_pct": hdr_metrics["structs_recovered_pct"],
        "struct_fields_truly_named": hdr_metrics["struct_fields_named"],
        "struct_fields_placeholder": hdr_metrics["struct_fields_placeholder"],
        "struct_fields_named_pct": hdr_metrics["struct_fields_named_pct"],
        "padding_fields_excluded": hdr_metrics["padding_fields_excluded"],
        "tu_files_zero_lint_findings": lint_report["clean_files"],
        "tu_files_total": lint_report["files_scanned"],
        "tu_files_clean_pct": lint_report["clean_files_pct"],
        "total_lint_findings": lint_report["total_findings"],
        "semantic_arrow_uses": tu_metrics["field_uses_named"],
        "placeholder_arrow_uses": tu_metrics["field_uses_placeholder"],
        "semantic_arrow_uses_pct": tu_metrics["field_uses_named_pct"],
        "raw_offset_casts_remaining": by_rule.get("offset-cast", 0),
        "machine_vars_remaining": by_rule.get("ghidra-var", 0) + by_rule.get("cosmetic-var", 0),
        "unnamed_globals_remaining": by_rule.get("raw-global", 0),
        "unresolved_symbols_remaining": by_rule.get("unresolved-sym", 0),
        "raw_bitmasks_remaining": by_rule.get("magic-bitmask", 0),
        "goto_count": by_rule.get("goto-stmt", 0),
        "ghidra_warnings_remaining": by_rule.get("ghidra-warning", 0),
        "counts_by_rule": by_rule,
    }

    report = {
        "binary": decompiler.binary_name,
        "elapsed_sec": round(elapsed, 2),
        "engine_functions": len(engine_funcs),
        "studio_translation_units": len(tu_summaries),
        "private_data_live_range_spans": len(private_dat_spans),
        "readability_scorecard": scorecard,
        "translation_units": tu_summaries,
    }

    (decompiler.macro_dir / "tu_and_quality_report.json").write_text(
        json.dumps(report, indent=2), encoding="utf-8"
    )

    md = [
        f"# Pass-2 Draft Translation Units & Honest Readability Atlas (`{decompiler.binary_name}`)",
        "",
        "> **Status:** `macro/tu_sources/*.cpp` are **Pass-2 Typed Drafts (Ghidra Lift)** — use them as clean starting drafts for Layer-5 compiler-verified C/C++ units (`source/`), not finished L5 source.",
        "",
        f"- **Engine Functions Translated**: `{len(engine_funcs):,}`",
        f"- **Draft `.cpp` Translation Units**: `{len(tu_summaries)}` (in [`macro/tu_sources/`](tu_sources/))",
        f"- **Private `.data`/`.bss` Live-Range Cohesion Spans**: `{len(private_dat_spans)}`",
        f"- **Pass-2 Translation & Lint Time**: `{elapsed:.2f}s`",
        "",
        "## 1. Honest 15-Rule Readability & Compiler Scorecard",
        "",
        "| Metric | Score | Details |",
        "| :--- | :--- | :--- |",
        f"| **`reconstructed_structs.h` Compiles (x86 C11)** | **`{'PASS' if reconstructed_structs_compiles else 'FAIL'}`** | Verified via `pc_compile_check.py` (`clang --target=i686-w64-windows-gnu`) |",
        f"| **Structs Recovered (Zero Placeholder Fields)** | **`{hdr_metrics['structs_zero_unk']} / {hdr_metrics['structs_total']}` (`{hdr_metrics['structs_recovered_pct']:.1f}%`)** | `{hdr_metrics['struct_fields_named']:,} / {hdr_metrics['struct_fields_total']:,}` (`{hdr_metrics['struct_fields_named_pct']:.1f}%`) truly named fields; `{hdr_metrics['padding_fields_excluded']}` `pad_0x` excluded |",
        f"| **Draft TU Files Passing 15-Rule Lint Gate** | **`{lint_report['clean_files']} / {lint_report['files_scanned']}` (`{lint_report['clean_files_pct']:.1f}%`)** | `{lint_report['total_findings']:,}` total debt findings across drafts |",
        f"| **Semantic Struct Member Uses (`->field`)** | **`{tu_metrics['field_uses_named']:,} / {tu_metrics['field_uses_named'] + tu_metrics['field_uses_placeholder']:,}` (`{tu_metrics['field_uses_named_pct']:.1f}%`)** | `{tu_metrics['field_uses_placeholder']:,}` placeholder `unk_0x` uses + `{scorecard['raw_offset_casts_remaining']:,}` raw offset casts |",
        f"| **Remaining Machine Debt** | `vars={scorecard['machine_vars_remaining']:,}` / `globals={scorecard['unnamed_globals_remaining']:,}` / `gotos={scorecard['goto_count']:,}` | `bitmasks={scorecard['raw_bitmasks_remaining']:,}` / `unresolved={scorecard['unresolved_symbols_remaining']:,}` / `warnings={scorecard['ghidra_warnings_remaining']:,}` |",
        "",
        "## 2. Draft Translation Units (`macro/tu_sources/`)",
        "",
        "| Translation Unit | Subsystem | Functions | `.text` VA Span | Semantic `->field` | Placeholder `->unk` | Lint Debt |",
        "| :--- | :--- | :---: | :---: | :---: | :---: | :---: |",
    ]
    for tu in sorted(tu_summaries, key=lambda item: (-item["function_count"], item["tu_name"]))[:45]:
        md.append(
            f"| [`tu_sources/{tu['tu_name']}`](tu_sources/{tu['tu_name']}) | `{tu['subsystem']}` | "
            f"`{tu['function_count']}` | `{tu['va_start']}..{tu['va_end']}` | "
            f"`{tu['named_field_uses']}` | `{tu['placeholder_field_uses']}` | `{tu['lint_findings']}` |"
        )

    (decompiler.macro_dir / "READABILITY_AND_TU_ATLAS.md").write_text(
        "\n".join(md) + "\n", encoding="utf-8"
    )
    print(
        f"[PC-TU-Scanner] Emitted {len(tu_summaries)} draft .cpp TUs -> {tu_dir} | "
        f"Structs compile={reconstructed_structs_compiles} | "
        f"Truly named struct fields: {hdr_metrics['struct_fields_named']}/{hdr_metrics['struct_fields_total']} ({hdr_metrics['struct_fields_named_pct']:.1f}%) | "
        f"Lint clean TUs: {lint_report['clean_files']}/{lint_report['files_scanned']} ({lint_report['total_findings']:,} findings) in {elapsed:.2f}s"
    )
    return report


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Run Profile-Driven Pass-2 Draft Translator & Honest 15-Rule Readability Scanner on a PC Ghidra dump."
    )
    parser.add_argument("dump_dir", nargs="?", type=Path, default=None, help="Path to ghidra_dump directory")
    parser.add_argument("--game", type=str, default=None, help="Game title under PC Games/training_data/games/<Title>")
    parser.add_argument("--rewrite-all-c", action="store_true", help="Also rewrite individual decompiled/*.c files")
    args = parser.parse_args()

    if args.game:
        silo = (GAMES_DIR / args.game) if (GAMES_DIR / args.game).exists() else (VAULT_GAMES_DIR / args.game)
        dump_dir = silo / "decomp" / "ghidra_dump"
        if not dump_dir.exists():
            dump_dir = silo / "decompiled" / "ghidra_dump"
    elif args.dump_dir:
        dump_dir = args.dump_dir.resolve()
    else:
        parser.error("Provide either <dump_dir> or --game <Game Title>")
        return 1

    if not dump_dir.exists():
        print(f"[ERROR] Dump directory not found: {dump_dir}", file=sys.stderr)
        return 1

    import macro_decompiler as md_mod

    sys.argv = [str(SCRIPT_DIR / "macro_decompiler.py"), str(dump_dir)]
    if not args.rewrite_all_c:
        sys.argv.append("--skip-c-rewrite")
    return md_mod.main()


if __name__ == "__main__":
    sys.exit(main())
