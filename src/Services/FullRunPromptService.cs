using System.Text;
using DecompObserver.Models;

namespace DecompObserver.Services;

public static class FullRunPromptService
{
    public static string BuildDecompPrompt(
        GameCanvasSnapshot snapshot,
        string hubRoot,
        ToolchainManagerService toolchain,
        string? userLlmNotes = null)
    {
        string platformId = (snapshot.PlatformId ?? "").Trim().ToLowerInvariant();
        string platformLabel = FormatPlatformLabel(platformId);
        string title = string.IsNullOrWhiteSpace(snapshot.Title) ? "Selected Game" : snapshot.Title.Trim();

        string semanticDir = !string.IsNullOrWhiteSpace(snapshot.SemanticDir)
            ? snapshot.SemanticDir
            : Path.Combine(hubRoot, "semantic", title);
        string mediaPath = !string.IsNullOrWhiteSpace(snapshot.RomFilePath)
            ? snapshot.RomFilePath
            : (!string.IsNullOrWhiteSpace(snapshot.PcInstallDir)
                ? snapshot.PcInstallDir
                : "(not linked yet — inspect Workspace / roms/ or ask user only if missing)");
        string decompDir = !string.IsNullOrWhiteSpace(snapshot.DecompDir)
            ? snapshot.DecompDir
            : Path.Combine(semanticDir, "decomp");

        var sb = new StringBuilder();
        sb.AppendLine($"# Autonomous No-Cheat Semantic Decompilation Mission — {title} ({platformLabel})");
        sb.AppendLine();
        sb.AppendLine("Carry this project autonomously from its current state through a complete, verified, zero-cheat **Stages 0–5 clean C99 semantic decompilation** strictly inside `semantic/<Game>/` (including Stage 5 clean-room sanitized export). Do **not** start PC port wiring in this pass unless explicitly requested later.");
        sb.AppendLine();

        sb.AppendLine("## Workspace & Current Snapshot");
        sb.AppendLine($"- **Game:** `{title}`");
        sb.AppendLine($"- **Platform:** `{platformLabel}` (`{platformId}`)");
        sb.AppendLine($"- **Golem Root:** `{hubRoot}`");
        sb.AppendLine($"- **Agent Entrypoint:** `{Path.Combine(hubRoot, "FOR_AGENTS.md")}`");
        sb.AppendLine($"- **Workflow Rules:** `{Path.Combine(hubRoot, "agent_docs", "SEMANTIC_WORKFLOW.md")}`");
        sb.AppendLine($"- **Live State JSON:** `{Path.Combine(hubRoot, "golem_context.json")}`");
        sb.AppendLine($"- **Retail Media / Source (READ-ONLY):** `{mediaPath}`");
        sb.AppendLine($"- **Semantic Dir:** `{semanticDir}` (Decomp repo: `{decompDir}` | Truth Oracle: `{Path.Combine(semanticDir, "recomp")}` — strictly read-only)");
        sb.AppendLine($"- **Reference Library (READ-ONLY VANILLA):** `{Path.Combine(hubRoot, "reference_library")}` (check `reference_library[]` in `golem_context.json` for vanilla upstream decomps to accelerate SDK/struct/symbol recovery — never modify them)");
        sb.AppendLine($"- **Current Decomp Progress:** {DescribeCurrentDecompState(snapshot)}");
        sb.AppendLine();

        sb.AppendLine("## Live Golem Toolkit Appraisal Snapshot");
        sb.AppendLine("This is what Golem currently sees in `toolchain/`. You MUST verify these tools against the actual target binary in **Phase 0** before declaring safe unattended execution:");
        AppendToolkitTable(sb, toolchain, hubRoot, platformId);
        sb.AppendLine();
        sb.AppendLine($"- **Platform Pipeline Note ({platformLabel}):** {GetPlatformPipelineHint(platformId)}");
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(userLlmNotes))
        {
            sb.AppendLine("## User Notes & Preferences");
            sb.AppendLine(userLlmNotes.Trim());
            sb.AppendLine();
        }

        sb.AppendLine("## Phase 0 — Mandatory Toolkit & Feasibility Appraisal (The ONLY Pause Gate)");
        sb.AppendLine("Before writing decompilation code:");
        sb.AppendLine("1. Read `FOR_AGENTS.md`, `AGENTS.md`, `golem_context.json`, and `agent_docs/SEMANTIC_WORKFLOW.md`.");
        sb.AppendLine("2. Inspect the retail media / executable (`intake` or read-only `roms/`), check the platform toolchain scope above, and confirm you have every disassembler, static recompiler/lifter, Clang/LLVM toolchain, Python script (`semantic_verify.py`), and extractor needed to go from current state -> Stage 5.");
        sb.AppendLine("3. **Decision Gate:**");
        sb.AppendLine("   - **IF Golem's toolkit has everything needed** to finish Stages 0–5 autonomously:");
        sb.AppendLine($"     - Immediately report to the user: **\"Safe to walk away — I've verified Golem's toolkit has everything needed for {title} ({platformLabel}). I will keep working autonomously until all 6 decomp stages (Stages 0–5: 100% Decomp Ready) pass strict no-cheat verification and sanitized export.\"**");
        sb.AppendLine("     - Proceed immediately into Phase 1 and Phase 2 without waiting for confirmation.");
        sb.AppendLine("   - **IF any critical tool or retail media is genuinely missing or broken**:");
        sb.AppendLine("     - **PAUSE immediately** (the ONLY pause gate). State clearly which tool/file is missing and what to install/link in Golem's **Toolchain** or **Workspace** tab.");
        sb.AppendLine();

        sb.AppendLine("## Non-Negotiable No-Cheating Semantic Decompilation Law");
        sb.AppendLine("No byte-for-byte instruction matching is required — optimize for genuinely human-readable, idiomatic, typed C99 grounded 1-to-1 in the binary's real symbols and structs. Cheating lint gates or faking 100% scores is strictly forbidden:");
        sb.AppendLine("1. **Two-Phase Bulk Pipeline (Never Blind Single-Sweep):**");
        sb.AppendLine("   - **Phase 1 — Struct & Symbol Skeleton:** Scan clusters by overlay, shared globals, or call graph *first* to build shared typed structs in `decomp/include/types/` (zero duplicated ad-hoc structs) and name globals/tables in `decomp/config/symbol_addrs.txt`.");
        sb.AppendLine("   - **Phase 2 — Bottom-Up Function Decoding:** Lift callers bottom-up (small leaf functions first) in **5–10 function batches with fresh context per batch** into pre-sorted subsystem modules (`decomp/src/game/<subsystem>/<topic>.c`, plain-English 1–2 line header comments, no `*_band_XX_wY` / `*_w10_*` leaks, no foreign `kf4` templates).");
        sb.AppendLine("2. **Banned Patterns (Hard Fail):**");
        sb.AppendLine("   - **Zero pointer-offset box wrappers:** never write `*_Ref*()->val`, `*_Ptr*()`, `READ_U32(ptr + 0x14)`, `OffsetAddr`, or `(uintptr_t)ptr + offset` arithmetic. Use real typed `struct->field` access.");
        sb.AppendLine("   - **Zero disguised register/placeholder names:** never use `p_arg_\\d+`, `arg\\d+`, `param_\\d+`, `uVar\\d+`, `tmp_*`, `temp_*`, `loc_*`, `stk_*`, `var_*`, `phi_*`, or unresolved `unk_*` identifiers in `.c`.");
        sb.AppendLine("   - **Zero goto-emulation wrappers:** never use `flow_block`, `flow_jump`, or `while (1) { switch (state) ... }` around raw assembly jumps. Write native C `if/else`, `for`, and `while`.");
        sb.AppendLine("   - **Zero raw memory/MMIO hex literals in `.c`:** name RDRAM/EE symbols in `config/symbol_addrs.txt` and put hardware MMIO registers in headers as typed `#define` macros.");
        sb.AppendLine("   - **Zero hex symbol names in code or comments:** never leave `D_XXXXXXXX`, `func_XXXXXXXX`, or `jtbl_XXXXXXXX` in `.c`/`.h` source or comments.");
        sb.AppendLine("3. **Oracle-Grounded Symbol Resolution (Zero Phantom `extern`s):**");
        sb.AppendLine("   - **Never invent local `extern` aliases** just to silence Clang. Trace every unknown callee/global against `asm/`, read-only `recomp/src/*.cpp`, and `config/symbol_addrs.txt` (including MIPS `$gp` offsets and `lui`/`addiu` effective addresses).");
        sb.AppendLine("   - Declare shared globals once at the root of each `#include` chain, and unify cross-subsystem prototypes using `void *` in shared headers instead of pointer casts in `.c` (`ptr_cast = 0`).");
        sb.AppendLine("4. **Honesty Over Fake 100% Scores & Evidence-Backed Constant Naming:**");
        sb.AppendLine("   - If a struct field's purpose is still uncertain, declare an honest typed slot with a `TODO` comment in the header and report `\"Partial\"` in `summary.json` rather than hiding unknowns.");
        sb.AppendLine("   - Trace writers and callers before naming magic constants (`0xDU`, `0xFFU`, bitmasks). Name universal sentinels (`*_NONE`/`*_INVALID`) and proven roles using `#define`/`enum`; never guess unproven names (leave an honest neutral constant or factual comment).");
        sb.AppendLine();

        sb.AppendLine("## Stages 0–5 Execution & Mandatory Verification Gates");
        sb.AppendLine("1. **Stage 0 — Intake & Truth Oracle:** Extract/identify sections cleanly (retail media strictly read-only) and build/verify the untouched Truth Oracle baseline (`recomp/src/`).");
        sb.AppendLine("2. **Stage 1 — Symbols & SDK Quarantine:** Recover `config/symbol_addrs.txt` and quarantine standard vendor SDK/CRT routines.");
        sb.AppendLine("3. **Stage 2 — Types, Structs & Globals:** Complete the Phase 1 shared typed skeleton in `decomp/include/types/` and `config/symbol_addrs.txt`.");
        sb.AppendLine("4. **Stage 3 — Clean Studio C99:** Lift gameplay modules bottom-up in 5–10 function batches. Run `python \"toolchain/bundled/golem-semantic-scripts/semantic_verify.py\" --repo \"" + decompDir + "\" --strict` after **every** 5–10 file batch.");
        sb.AppendLine("5. **Stage 4 — Oracle Verify:** Keep `recomp/` strictly read-only, register overrides (`semantic_overrides.json` / pure overrides), wire `semantic_bridge.c`, and pass differential/oracle verification (`0` mismatches).");
        sb.AppendLine("6. **Stage 5 — Decomp Ready & Sanitized Export:**");
        sb.AppendLine("   - Run `python \"toolchain/bundled/golem-semantic-scripts/semantic_verify.py\" --repo \"" + decompDir + "\" --strict --require-polish` and require **100% (`5/5` polish gates, `0` lint, `0` unresolved externs, `100%` Clang)**.");
        sb.AppendLine("   - Export clean-room tree via `\"" + Path.Combine(hubRoot, "Golem.exe") + $"\" --export-decomp \"{title}\"`.");
        sb.AppendLine("   - Re-run `semantic_verify.py --repo \"" + Path.Combine(hubRoot, "exports", PublishSanitizerService.GetGameSlug(title) + "-decomp") + "\" --strict --require-polish` post-export and confirm `5/5` pass.");
        sb.AppendLine();

        sb.AppendLine("## Autonomy & Telemetry Rules");
        sb.AppendLine("- **Never** pause between batches or stages once Phase 0 passes.");
        sb.AppendLine("- **Keep Golem live:** Update `decomp/docs/progress/summary.json` honestly and run `\"" + Path.Combine(hubRoot, "Golem.exe") + "\" --status-json` after major milestones.");
        sb.AppendLine("- **Final Report:** Only conclude after Stage 5 passes `--strict --require-polish` both before and after `--export-decomp`. Summarize Stage 0–5 metrics, `semantic_verify.py` gate results, and the export path.");

        return sb.ToString();
    }

    public static string BuildPcPortPrompt(
        GameCanvasSnapshot snapshot,
        string hubRoot,
        ToolchainManagerService toolchain,
        string? userLlmNotes = null)
    {
        string platformId = (snapshot.PlatformId ?? "").Trim().ToLowerInvariant();
        string platformLabel = FormatPlatformLabel(platformId);
        string title = string.IsNullOrWhiteSpace(snapshot.Title) ? "Selected Game" : snapshot.Title.Trim();

        string semanticDir = !string.IsNullOrWhiteSpace(snapshot.SemanticDir)
            ? snapshot.SemanticDir
            : Path.Combine(hubRoot, "semantic", title);
        string pcPortDir = !string.IsNullOrWhiteSpace(snapshot.PcPortDir)
            ? snapshot.PcPortDir
            : Path.Combine(hubRoot, "pc port", title);
        string mediaPath = !string.IsNullOrWhiteSpace(snapshot.RomFilePath)
            ? snapshot.RomFilePath
            : (!string.IsNullOrWhiteSpace(snapshot.PcInstallDir)
                ? snapshot.PcInstallDir
                : "(not linked yet — inspect Workspace / roms/ or ask user only if missing)");

        var sb = new StringBuilder();
        sb.AppendLine($"# Autonomous Native Windows PC Port & 30-Second Live Smoke-Test Mission — {title} ({platformLabel})");
        sb.AppendLine();
        sb.AppendLine("Build, wire, and thoroughly runtime-verify a standalone **native Windows PC port** inside `pc port/<Game>/`. You must **never** hand off a \"complete\" notice after a mere compile or static capability check — you are required to launch the built `.exe` live for its **first 30 seconds**, inspect visual/audio/pacing/input behavior for anything \"off\", and automatically fix every defect before declaring completion.");
        sb.AppendLine();

        sb.AppendLine("## Workspace & Current Snapshot");
        sb.AppendLine($"- **Game:** `{title}`");
        sb.AppendLine($"- **Platform:** `{platformLabel}` (`{platformId}`)");
        sb.AppendLine($"- **Golem Root:** `{hubRoot}`");
        sb.AppendLine($"- **Agent Entrypoint:** `{Path.Combine(hubRoot, "FOR_AGENTS.md")}`");
        sb.AppendLine($"- **Workflow Rules:** `{Path.Combine(hubRoot, "agent_docs", "PC_PORT_WORKFLOW.md")}`");
        sb.AppendLine($"- **Live State JSON:** `{Path.Combine(hubRoot, "golem_context.json")}`");
        sb.AppendLine($"- **Retail Media / Source (READ-ONLY):** `{mediaPath}`");
        sb.AppendLine($"- **Semantic Decomp Dir:** `{semanticDir}` (Truth Oracle `{Path.Combine(semanticDir, "recomp")}` is strictly read-only)");
        sb.AppendLine($"- **PC Port Dir:** `{pcPortDir}`");
        sb.AppendLine($"- **Reference Library (READ-ONLY VANILLA):** `{Path.Combine(hubRoot, "reference_library")}` (check `reference_library[]` in `golem_context.json` for vanilla upstream PC ports/renderers — never modify them)");
        sb.AppendLine($"- **Current Progress:** Decomp {DescribeCurrentDecompState(snapshot)} | PC Port {DescribeCurrentPortState(snapshot)}");
        sb.AppendLine();

        sb.AppendLine("## Live Golem Toolkit Appraisal Snapshot");
        sb.AppendLine("This is what Golem currently sees in `toolchain/`. Verify these compilers, runtime libraries, and graphics backends in **Phase 0**:");
        AppendToolkitTable(sb, toolchain, hubRoot, platformId);
        sb.AppendLine();
        sb.AppendLine($"- **Platform Pipeline Note ({platformLabel}):** {GetPlatformPipelineHint(platformId)}");
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(userLlmNotes))
        {
            sb.AppendLine("## User Notes & Preferences");
            sb.AppendLine(userLlmNotes.Trim());
            sb.AppendLine();
        }

        sb.AppendLine("## Phase 0 — Mandatory Toolkit & Feasibility Appraisal (The ONLY Pause Gate)");
        sb.AppendLine("Before writing port code:");
        sb.AppendLine("1. Read `FOR_AGENTS.md`, `AGENTS.md`, `golem_context.json`, and `agent_docs/PC_PORT_WORKFLOW.md`.");
        sb.AppendLine("2. Inspect `semantic/<Game>/` (prefer clean C99 decomp + oracle bridge when ready), existing `pc port/` reference implementations, and the retail media/install path.");
        sb.AppendLine("3. **Decision Gate:**");
        sb.AppendLine("   - **IF Golem's toolkit has everything needed** to build and live-test the native Windows PC port autonomously:");
        sb.AppendLine($"     - Immediately report to the user: **\"Safe to walk away — I've verified Golem's toolkit has everything needed for {title} ({platformLabel})'s PC port. I will build every capability and run automated 30-second live smoke-test & auto-fix loops until the running executable is verified clean.\"**");
        sb.AppendLine("     - Proceed immediately into Phase 1 and Phase 2.");
        sb.AppendLine("   - **IF any critical compiler, runtime backend, or retail media is genuinely missing**:");
        sb.AppendLine("     - **PAUSE immediately** (the ONLY pause gate) and explain exactly what is missing in **Toolchain** or **Workspace**.");
        sb.AppendLine();

        sb.AppendLine("## Phase 1 — Native Windows PC Port Build & Universal Standards (`agent_docs/PC_PORT_WORKFLOW.md`)");
        sb.AppendLine("Build cleanly inside `pc port/<Game>/` with zero retail media left inside `pc port/` or `releases/`:");
        sb.AppendLine("1. **Architecture & Template Reuse:** Reuse proven Golem `pc port/` HAL/renderer/audio/overlay implementations for this console without copying donor-game gameplay mods or unused ray-tracing passes.");
        sb.AppendLine("2. **100% Universal Golem Capabilities:** Wire all platform capabilities (`12/12` PS2/N64, `8/8` PS1, or PC deploy/hook standard):");
        sb.AppendLine("   - **Default Borderless + Desktop Native:** Launch by default in **Borderless Windowed at Desktop Native Resolution** (`display_mode: \"borderless\"`, `render_width: 0`, `render_height: 0`, `vsync: true`, `frame_rate: \"native\"`), with live mid-game resolution & display-mode switching and VRR-safe swapchains (`VK_FULL_SCREEN_EXCLUSIVE_DISALLOWED_EXT`).");
        sb.AppendLine("   - **Controls & `Custom` Profile:** Provide a **`Custom`** interactive controller/keyboard rebinding profile in `F1 -> Controls` (persisted in `userdata/settings.json`), alongside console-faithful defaults, 1-second idle cursor auto-hide (`ImGuiConfigFlags_NoMouseCursorChange`), and IME-safe `F1` overlay (`SDL_StartTextInput`/`SDL_StopTextInput`, viewport clamping, external windowed overlay when bordered windowed, `ALWAYS_ON_TOP`).");
        sb.AppendLine("   - **Saves, Fast-Forward & Bug Reports:** True `8 MB` folder memory card (`userdata/memcard/`), true `F5`/`F9` single-slot Quick Save/Load, true HAL-level `F8` Fast-Forward (`3.0x` default with audio), and `F12` Bug Report packager (`userdata/reports/golem_br-<game>-xxxxx.zip`, <= 2 MB JPEG + 24 kHz IMA ADPCM WAV + word-wrapped notes).");
        sb.AppendLine("   - **Platform Safeguards:** Apply all platform rules in `agent_docs/PC_PORT_WORKFLOW.md` (PS2: `PATH 3` 3D widescreen guard, edge wrap-bleed clamp, progressive interlace half-offset & leaked `TEX1` UI guard, surface upload coalescing, movie audio FIFO & IOP heap disjointness; N64: `N64ModernRuntime` + `RT64` Vulkan/SPIR-V, `RefreshRate::Original` unless `G_EX` IDs are implemented, `OS_EVENT_AI` pacing + `musyx_dc_inval`, widescreen CPU portal culling/scissor hooks, `ControllerAndRumblePak`, retro pixel cursor).");
        sb.AppendLine();

        sb.AppendLine("## Phase 2 — Mandatory Automated \"First 30 Seconds\" Smoke-Test & Auto-Fix Loop");
        sb.AppendLine("**Do NOT mark the port complete just because CMake compiles or static wiring hits 100%.** You must run an automated live-runtime verification loop on the built executable in `pc port/<Game>/out/` (or deployed install for PC games) until a full 30-second run is spotless:");
        sb.AppendLine("1. **Automated 30-Second Launch & Capture Harness:**");
        sb.AppendLine("   - Launch the compiled `.exe` for **at least 30 real seconds** (boot -> studio/publisher logos -> intro/FMV/attract -> title screen -> send Start / A / Cross / Enter input into main menu or first playable scene + toggle `F1` overlay if supported).");
        sb.AppendLine("   - Capture timestamped screenshots across the 30-second window (e.g. `t = 2s, 5s, 10s, 15s, 22s, 30s` using an offscreen/window-capture or built-in frame dump hook), record audio device/PCM activity, and capture stdout/stderr/FPS/Vulkan logs.");
        sb.AppendLine("2. **Diagnose Everything \"Off\" (Zero Tolerance Audit):**");
        sb.AppendLine("   - **Stability & Boot:** Zero crashes, deadlocks, unhandled exceptions, Vulkan device-lost/validation errors, or stuck black screens (`> 5s`).");
        sb.AppendLine("   - **Visual Quality (inspect every captured screenshot):** Check for missing/corrupted geometry or textures, broken 2D HUD/fonts, 16:9 widescreen portal-culling holes or double-squeezed shadows/terrain, UV wrap-bleed seams, half-line interlace wiggle / `TEX1` filtering flicker, wrong aspect ratio, or clipped/misaligned overlays.");
        sb.AppendLine("   - **Frame Pacing & Timing:** Confirm steady target FPS/VI pacing with no unthrottled turbo menus, no GPU->RDRAM readback stalls, and no interpolation jitter.");
        sb.AppendLine("   - **Audio Health:** Confirm audio opens cleanly with real non-zero PCM output (no silence, `DEVICE_STALL_MS` spam, movie FIFO underruns/chops, or wrong-speed pitch drift).");
        sb.AppendLine("   - **Controls, Cursor & Settings Sync:** Confirm `userdata/settings.json` loads cleanly, cursor stays hidden at boot and after 1s idle, and `F1`/`F5`/`F8`/`F9`/`F12` hooks behave cleanly.");
        sb.AppendLine("3. **Automate Fixes & Re-Verify:**");
        sb.AppendLine("   - For **anything** that looks, sounds, or paces \"off\", trace the root cause in `port/` or `semantic/<Game>/decomp/` (cross-checking against read-only `recomp/`), fix it cleanly, rebuild, and re-run a **fresh full 30-second capture & inspection pass**.");
        sb.AppendLine("   - Repeat the 30-second test -> fix -> rebuild loop until an entire 30-second run passes with zero visual, audio, timing, or stability anomalies.");
        sb.AppendLine();

        sb.AppendLine("## Living Decomp Backport & Final Report");
        sb.AppendLine("- **Living Decomp Backport:** Whenever porting or 30-second debugging confirms what an unknown constant (`0xDU`), struct field (`flags_150`), or unnamed global (`gMod###_*`) controls in-game, immediately backport the confirmed name into `semantic/<Game>/decomp/` (`include/`, `src/game/`, `config/symbol_addrs.txt`).");
        sb.AppendLine("- **Refresh Golem State:** Run `\"" + Path.Combine(hubRoot, "Golem.exe") + "\" --status-json` after completing the port and clean 30-second smoke test.");
        sb.AppendLine("- **Final Report:** Only hand off a completion notice once capabilities are `100%` wired AND a full 30-second live smoke-test run is verified clean. Report capability score, final `.exe` path, what the 30-second smoke test observed, every defect automatically diagnosed and fixed, and any backported decomp symbols.");

        return sb.ToString();
    }

    public static string BuildFullRunPrompt(
        GameCanvasSnapshot snapshot,
        string hubRoot,
        ToolchainManagerService toolchain,
        string? userLlmNotes = null)
    {
        string platformId = (snapshot.PlatformId ?? "").Trim().ToLowerInvariant();
        string platformLabel = FormatPlatformLabel(platformId);
        string title = string.IsNullOrWhiteSpace(snapshot.Title) ? "Selected Game" : snapshot.Title.Trim();

        string semanticDir = !string.IsNullOrWhiteSpace(snapshot.SemanticDir)
            ? snapshot.SemanticDir
            : Path.Combine(hubRoot, "semantic", title);
        string pcPortDir = !string.IsNullOrWhiteSpace(snapshot.PcPortDir)
            ? snapshot.PcPortDir
            : Path.Combine(hubRoot, "pc port", title);
        string mediaPath = !string.IsNullOrWhiteSpace(snapshot.RomFilePath)
            ? snapshot.RomFilePath
            : (!string.IsNullOrWhiteSpace(snapshot.PcInstallDir)
                ? snapshot.PcInstallDir
                : "(not linked yet — inspect Workspace / roms/ or ask user only if missing)");

        var sb = new StringBuilder();
        sb.AppendLine($"# Autonomous End-to-End Decompilation & PC Port Mission — {title} ({platformLabel})");
        sb.AppendLine();
        sb.AppendLine("Carry this project all the way from its current state through a complete, verified **Stage 0–5 clean C99 decompilation** AND a standalone **native Windows PC port**, working autonomously end-to-end without stopping for routine check-ins.");
        sb.AppendLine();

        sb.AppendLine("## Workspace & Current Snapshot");
        sb.AppendLine($"- **Game:** `{title}`");
        sb.AppendLine($"- **Platform:** `{platformLabel}` (`{platformId}`)");
        sb.AppendLine($"- **Golem Root:** `{hubRoot}`");
        sb.AppendLine($"- **Agent Entrypoint:** `{Path.Combine(hubRoot, "FOR_AGENTS.md")}`");
        sb.AppendLine($"- **Live State JSON:** `{Path.Combine(hubRoot, "golem_context.json")}`");
        sb.AppendLine($"- **Retail Media / Source (READ-ONLY):** `{mediaPath}`");
        sb.AppendLine($"- **Semantic Decomp Dir:** `{semanticDir}`");
        sb.AppendLine($"- **PC Port Dir:** `{pcPortDir}`");
        sb.AppendLine($"- **Reference Library (READ-ONLY VANILLA):** `{Path.Combine(hubRoot, "reference_library")}` (check `reference_library[]` in `golem_context.json` for vanilla upstream decomps & PC ports to accelerate SDK/struct/renderer decisions — never modify them)");
        sb.AppendLine($"- **Current Progress:** Decomp {DescribeCurrentDecompState(snapshot)} | PC Port {DescribeCurrentPortState(snapshot)}");
        sb.AppendLine();

        sb.AppendLine("## Live Golem Toolkit Appraisal Snapshot");
        sb.AppendLine("This is what Golem currently sees in `toolchain/`. You MUST verify these tools against the actual target binary in **Phase 0** before declaring safe unattended execution:");
        AppendToolkitTable(sb, toolchain, hubRoot, platformId);
        sb.AppendLine();
        sb.AppendLine($"- **Platform Pipeline Note ({platformLabel}):** {GetPlatformPipelineHint(platformId)}");
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(userLlmNotes))
        {
            sb.AppendLine("## User Notes & Preferences");
            sb.AppendLine(userLlmNotes.Trim());
            sb.AppendLine();
        }

        sb.AppendLine("## Phase 0 — Mandatory Toolkit & Feasibility Appraisal (The ONLY Pause Gate)");
        sb.AppendLine("Before writing decompilation or port code:");
        sb.AppendLine("1. Read `FOR_AGENTS.md`, `golem_context.json`, and `agent_docs/TOOLCHAIN_REFERENCE.md`.");
        sb.AppendLine("2. Inspect the retail media / executable (`intake` or read-only `roms/`), check the platform toolchain scope above, and confirm you actually have every compiler, static recompiler/lifter, extractor, renderer, audio library, and script needed to go from current state -> Stage 5 -> working Windows `.exe`.");
        sb.AppendLine("3. **Decision Gate:**");
        sb.AppendLine("   - **IF Golem's toolkit has everything needed** to finish autonomously (for example N64 or PS2 with their full recomp/runtime/renderer pipelines present):");
        sb.AppendLine($"     - Immediately report to the user: **\"Safe to walk away — I've verified Golem's toolkit has everything needed for {title} ({platformLabel}). I will keep working autonomously until all 6 decomp stages (Stages 0–5: 100% Decomp Ready) and the native Windows PC port (100% PC Port Ready) are complete and verified.\"**");
        sb.AppendLine("     - Then proceed immediately into Phase 1 and Phase 2 without waiting for confirmation.");
        sb.AppendLine("   - **IF any critical tool is genuinely missing, broken, or unsupported** (for example PS1 lacking a required static recompiler unless one is linked, or a missing required toolchain dependency, or missing retail media):");
        sb.AppendLine("     - **PAUSE immediately** (this is the ONLY time you should ever pause). Tell the user clearly which exact tool(s)/capability is missing, why unattended completion isn't possible without it, and what to download/link in Golem's **Toolchain** tab.");
        sb.AppendLine();

        sb.AppendLine("## Phase 1 — Complete Clean-Room Decompilation (All 6 Stages: Stages 0–5)");
        sb.AppendLine("Read `agent_docs/SEMANTIC_WORKFLOW.md` first. Work strictly inside `semantic/<Game>/`. Complete every stage to 100%:");
        sb.AppendLine("1. **Stage 0 — Intake & Truth Oracle:** Extract/identify sections cleanly (never modifying retail media) and generate/verify the executable Truth Oracle baseline (`recomp/src/`).");
        sb.AppendLine("2. **Stage 1 — Symbols & SDK Quarantine:** Recover symbol map (`config/symbol_addrs.txt`) and quarantine standard vendor SDK/CRT libraries cleanly.");
        sb.AppendLine("3. **Stage 2 — Types, Structs & Globals (Phase 1 Skeleton):** Recover shared typed structs, enums, bitflags, and named globals in modular headers (`include/types/`) and `config/symbol_addrs.txt` *before* final C lifting. Keep zero duplicated ad-hoc structs, declare shared globals once at include-chain roots, and leave honest typed `TODO` slots (`Partial`) rather than hiding offsets in helper macros.");
        sb.AppendLine("4. **Stage 3 — Clean Studio C99 (Phase 2 Bottom-Up 5–10 Fn Batches):** Lift gameplay & engine code bottom-up (leaf functions first) into focused subsystem modules (`decomp/src/game/<subsystem>/`, plain-English 1–2 line header comments, no `*_band_XX_wY` or `*_w10_*` leaks, no foreign `kf4` templates). **Zero Cheating:** zero pointer-box wrappers (`*_Ref*()`, `(uintptr_t)ptr + off`), zero disguised register names (`p_arg_*`, `arg0`, `tmp_*`, `loc_*`, `stk_*`, `uVar*`), zero goto-emulation `flow_block` loops, zero raw memory/MMIO hex literals in `.c` (put hardware MMIO macros in headers), zero `D_`/`func_`/`jtbl_` hex names in comments, and **zero phantom local `extern` aliases** (trace every callee/global in `asm/` + `recomp/src/` + `config/symbol_addrs.txt`; unify cross-subsystem prototypes via `void *` instead of `.c` pointer casts). **Evidence-Backed Constant Naming:** trace callers/writers to name universal sentinels (`0xFFU`/`-1`) and proven constants in `#define`/`enum`, and never hallucinate unproven state names (leave honest neutral constants or factual inline comments instead). Verify every 5–10 file batch with `semantic_verify.py --strict`.");
        sb.AppendLine("5. **Stage 4 — Oracle Verify:** Keep `recomp/` strictly read-only, register overrides (`semantic_overrides.json` / pure overrides), wire the ABI semantic bridge, and pass differential/oracle verification (`0` errors).");
        sb.AppendLine("6. **Stage 5 — Decomp Ready & Sanitized Export:** Pass `semantic_verify.py --strict --require-polish` at **100% (`5/5` gates, `0` lint, `0` unresolved externs, `100%` Clang)**: zero hex globals (`D_XXXXXXXX`), zero `func_XXXXXXXX` references/comments, zero raw pointer-cast helpers, modular file sizes; then generate the ROM-free export via `\"" + Path.Combine(hubRoot, "Golem.exe") + $"\" --export-decomp \"{title}\"` and re-run `semantic_verify.py --strict --require-polish` post-export.");
        sb.AppendLine();

        sb.AppendLine("## Phase 2 — Standalone Native Windows PC Port");
        sb.AppendLine("Read `agent_docs/PC_PORT_WORKFLOW.md` first. Build the complete port inside `pc port/<Game>/`:");
        sb.AppendLine("1. Reuse proven Golem port patterns (for example existing PS2 `pc port/` ports with paraLLEl-GS Vulkan + ico-audio, or N64 RT64 + N64ModernRuntime, or PC MinHook/SDL2/DXVK) without breaking clean-room staging.");
        sb.AppendLine("2. Implement all 11 standard Golem PC Port capabilities across Display (windowed/borderless/fullscreen, native resolution default until raised by user, frame rate, VSync), Graphics (hardware PC renderer, MSAA, widescreen fix where applicable), Controls (XInput/DirectInput + keyboard, F1 overlay with proper windowed menu behavior), Saves (folder memory card + F5/F9 quick save), and System (audio volume/mute, portable `userdata/settings.json`, F12 bug-report packager to `userdata/reports/`, standalone `.exe`).");
        sb.AppendLine("3. Compile cleanly with zero errors, verify semantic C99 bridge linkage, and run real startup/smoke tests against the built executable.");
        sb.AppendLine("4. **Living Decomp Backport:** Cross-check any modified/overridden semantic function against read-only `recomp/` before editing, and whenever porting or debugging proves what an unknown constant (`0xDU`), struct field (`flags_150`), or unnamed global actually controls in-game, backport the confirmed name into `semantic/<Game>/decomp/` (`include/`, `src/game/`, and `config/symbol_addrs.txt`).");
        sb.AppendLine();

        sb.AppendLine("## Overnight Autonomy Rules");
        sb.AppendLine("- **Never** stop between stages to ask \"should I continue?\" — push forward from Stage 0 -> Stage 5 -> built PC port until every milestone is verified green.");
        sb.AppendLine("- **Retail media is strictly read-only** (`roms/` and external source folders). Never ship `.iso`, `.chd`, `.bin`, `.cue`, `.z64`, `.v64`, `.n64`, or `.img` in `exports/` or `releases/`.");
        sb.AppendLine("- **Keep Golem Observer live:** Refresh `docs/progress/summary.json` and run `\"" + Path.Combine(hubRoot, "Golem.exe") + "\" --status-json` after major milestones.");
        sb.AppendLine("- **Debug iteratively:** When a compiler, linker, oracle, or runtime issue hits, inspect logs/assemblies/traces and fix the root cause instead of stopping.");
        sb.AppendLine("- **Final Report:** Only conclude once Stage 5 is `100% (5/5)` AND the PC port `.exe` builds and passes smoke testing. Summarize final Stage 0–5 percentages, PC Port capability score, verification commands run, and the final `.exe` path.");

        return sb.ToString();
    }

    public static void RunSelfTest(string hubRoot, ToolchainManagerService toolchain)
    {
        var n64Mock = new GameCanvasSnapshot
        {
            PlatformId = PlatformIds.N64,
            Title = "SelfTest N64 Game",
            RomFilePath = Path.Combine(hubRoot, "roms", "n64", "SelfTest.z64"),
            SemanticDir = Path.Combine(hubRoot, "semantic", "SelfTest N64 Game"),
            PcPortDir = Path.Combine(hubRoot, "pc port", "SelfTest N64 Game"),
            PrimaryPctLabel = "0%",
            SecondaryPctLabel = "0%"
        };
        string n64Prompt = BuildFullRunPrompt(n64Mock, hubRoot, toolchain, "Prefer native resolution default.");
        if (!n64Prompt.Contains("SelfTest N64 Game", StringComparison.Ordinal)
            || !n64Prompt.Contains("Safe to walk away", StringComparison.Ordinal)
            || !n64Prompt.Contains("Phase 0", StringComparison.Ordinal)
            || !n64Prompt.Contains("Stages 0–5", StringComparison.Ordinal)
            || !n64Prompt.Contains("Native Windows PC Port", StringComparison.Ordinal)
            || !n64Prompt.Contains("--strict --require-polish", StringComparison.Ordinal)
            || !n64Prompt.Contains("unresolved", StringComparison.OrdinalIgnoreCase)
            || !n64Prompt.Contains("Evidence-Backed", StringComparison.Ordinal)
            || !n64Prompt.Contains("Living Decomp Backport", StringComparison.Ordinal)
            || !n64Prompt.Contains("Prefer native resolution default.", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("FullRunPromptService N64 prompt generation check failed.");
        }

        var ps1Mock = new GameCanvasSnapshot
        {
            PlatformId = PlatformIds.Ps1,
            Title = "SelfTest PS1 Game",
            PrimaryPctLabel = "0%",
            SecondaryPctLabel = "0%"
        };
        string ps1Prompt = BuildFullRunPrompt(ps1Mock, hubRoot, toolchain, null);
        if (!ps1Prompt.Contains("SelfTest PS1 Game", StringComparison.Ordinal)
            || !ps1Prompt.Contains("PAUSE immediately", StringComparison.Ordinal)
            || !ps1Prompt.Contains("psxiso", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("FullRunPromptService PS1 prompt generation check failed.");
        }

        string decompPrompt = BuildDecompPrompt(n64Mock, hubRoot, toolchain, "Focus on camera module first.");
        if (!decompPrompt.Contains("No-Cheat Semantic Decompilation", StringComparison.Ordinal)
            || !decompPrompt.Contains("SelfTest N64 Game", StringComparison.Ordinal)
            || !decompPrompt.Contains("--strict --require-polish", StringComparison.Ordinal)
            || !decompPrompt.Contains("Zero pointer-offset box wrappers", StringComparison.Ordinal)
            || !decompPrompt.Contains("Focus on camera module first.", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("FullRunPromptService Decomp prompt generation check failed.");
        }

        var ps2Mock = new GameCanvasSnapshot
        {
            PlatformId = PlatformIds.Ps2,
            Title = "SelfTest PS2 Game",
            RomFilePath = Path.Combine(hubRoot, "roms", "ps2", "SelfTest.iso"),
            SemanticDir = Path.Combine(hubRoot, "semantic", "SelfTest PS2 Game"),
            PcPortDir = Path.Combine(hubRoot, "pc port", "SelfTest PS2 Game"),
            PrimaryPctLabel = "100%",
            SecondaryPctLabel = "0%"
        };
        string portPrompt = BuildPcPortPrompt(ps2Mock, hubRoot, toolchain, "Test 16:9 widescreen.");
        if (!portPrompt.Contains("First 30 Seconds", StringComparison.Ordinal)
            || !portPrompt.Contains("SelfTest PS2 Game", StringComparison.Ordinal)
            || !portPrompt.Contains("Living Decomp Backport", StringComparison.Ordinal)
            || !portPrompt.Contains("Test 16:9 widescreen.", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("FullRunPromptService PC Port prompt generation check failed.");
        }
    }

    private static string DescribeCurrentDecompState(GameCanvasSnapshot snapshot)
    {
        if (snapshot.PipelineSteps.Count == 0)
        {
            return string.IsNullOrWhiteSpace(snapshot.PrimaryPctLabel) ? "0.0% (Not started)" : snapshot.PrimaryPctLabel;
        }
        string stages = string.Join(" / ", snapshot.PipelineSteps.Select(s => $"S{s.StepNumber}:{s.Percent:0}%"));
        return $"{snapshot.PrimaryPctLabel} ({stages})";
    }

    private static string DescribeCurrentPortState(GameCanvasSnapshot snapshot)
    {
        if (snapshot.PortReport is null)
        {
            return string.IsNullOrWhiteSpace(snapshot.SecondaryPctLabel) ? "0.0% (Not started)" : snapshot.SecondaryPctLabel;
        }
        return $"{snapshot.PortReport.PortPercent:0.0}% ({snapshot.PortReport.WiredCount}/{snapshot.PortReport.TotalCount} capabilities)";
    }

    private static void AppendToolkitTable(
        StringBuilder sb,
        ToolchainManagerService toolchain,
        string hubRoot,
        string platformId)
    {
        var scopes = new List<string> { "shared" };
        if (!string.IsNullOrWhiteSpace(platformId) && !string.Equals(platformId, "shared", StringComparison.OrdinalIgnoreCase))
        {
            scopes.Add(platformId);
        }

        var missingRequired = new List<string>();
        foreach (string scope in scopes)
        {
            foreach (ToolchainToolDef tool in toolchain.GetToolsForScope(scope))
            {
                ToolchainScanResult scan = toolchain.InspectTool(tool, hubRoot);
                string reqLabel = tool.IsOptional ? "Optional" : "Required";
                string statusText = scan.Status switch
                {
                    ToolchainStatus.Installed => "Installed",
                    ToolchainStatus.BundledReady => "BundledReady",
                    ToolchainStatus.DetectedExternal => "External",
                    _ => "MISSING"
                };
                if (scan.Status == ToolchainStatus.NotInstalled && !tool.IsOptional)
                {
                    missingRequired.Add($"{tool.Id} ({scope})");
                }
                string detail = !string.IsNullOrWhiteSpace(scan.ResolvedPath)
                    ? scan.ResolvedPath
                    : (scan.Note ?? "");
                sb.AppendLine($"- `{tool.Id}` [{scope} · {reqLabel}]: **{statusText}**" + (string.IsNullOrWhiteSpace(detail) ? "" : $" — `{detail}`"));
            }
        }

        if (missingRequired.Count > 0)
        {
            sb.AppendLine($"- **Detected Missing Required Tools:** {string.Join(", ", missingRequired)}");
        }
        else
        {
            sb.AppendLine("- **Detected Missing Required Tools:** None in Golem's managed registry (still verify target-specific tools in Phase 0).");
        }
    }

    private static string FormatPlatformLabel(string platformId) => platformId switch
    {
        PlatformIds.N64 => "N64",
        PlatformIds.Ps2 => "PS2",
        PlatformIds.Ps1 => "PS1",
        PlatformIds.Pc => "PC",
        _ => string.IsNullOrWhiteSpace(platformId) ? "UNKNOWN" : platformId.ToUpperInvariant()
    };

    private static string GetPlatformPipelineHint(string platformId) => platformId switch
    {
        PlatformIds.N64 => "N64 pipeline typically uses n64recomp + n64modernruntime + RT64 + n64-intake + shared LLVM-MinGW/CMake/Ninja/Ghidra/Python.",
        PlatformIds.Ps2 => "PS2 pipeline typically uses ps2recomp + ps2-chd + ps2-intake-macro + shared LLVM-MinGW/CMake/Ninja/Ghidra + paraLLEl-GS/ico-audio port templates under pc port/.",
        PlatformIds.Ps1 => "PS1 currently has extraction/PsyCross/codex helpers (psxiso, psycross, ps1-intake-codex) but may lack an automated static recompiler unless one is linked externally — appraise carefully in Phase 0 and pause if blocked.",
        PlatformIds.Pc => "PC pipeline typically uses Ghidra headless lift + MinHook/DXVK/SDL2/QuickBMS/pc-pipeline-scripts + shared LLVM-MinGW/CMake/Ninja.",
        _ => "Inspect agent_docs/TOOLCHAIN_REFERENCE.md and confirm whether all required platform lifters and runtime backends are available."
    };
}
