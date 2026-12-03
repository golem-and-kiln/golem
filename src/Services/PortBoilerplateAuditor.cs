using System.Text.RegularExpressions;
using DecompObserver.Models;

namespace DecompObserver.Services;

public static class PortBoilerplateAuditor
{
    private static readonly Regex BlockCommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex LineCommentRegex = new(@"//.*", RegexOptions.Compiled);
    private static readonly string[] ExcludeExeSubstrs = ["test", "compiler", "tool", "glslang", "bench", "sampler", "replay", "a.exe"];

    public const int Ps2StandardCapabilityCount = 12;
    public const int N64StandardCapabilityCount = 12;

    public static PortBoilerplateReport AuditPs2Port(string gameTitle, string? portDir)
    {
        if (string.IsNullOrWhiteSpace(portDir) || !Directory.Exists(portDir))
        {
            return new PortBoilerplateReport
            {
                GameTitle = gameTitle,
                PlatformLabel = "PS2 Native PC Port (Golem Standard)",
                PortName = "None",
                WiredCount = 0,
                TotalCount = Ps2StandardCapabilityCount
            };
        }

        string gameCode = ReadCodeTree(Path.Combine(portDir, "game"), Path.Combine(portDir, "patches"));
        string overlayTxt = SafeReadText(Path.Combine(portDir, "port", "overlay", "overlay.cpp"));
        string videoTxt = SafeReadText(Path.Combine(portDir, "port", "platform", "video.c"));
        string kernelTxt = SafeReadText(Path.Combine(portDir, "port", "platform", "kernel.c"));
        string settingsH = SafeReadText(Path.Combine(portDir, "port", "include", "port", "settings.h"));
        bool overlayHasTextInput = overlayTxt.Contains("InputText", StringComparison.Ordinal);
        bool overlayHasMultiline = overlayTxt.Contains("InputTextMultiline", StringComparison.Ordinal);
        bool sdlStopsTextInput = videoTxt.Contains("SDL_StopTextInput", StringComparison.Ordinal);
        bool overlayStartsTextInput = overlayTxt.Contains("SDL_StartTextInput", StringComparison.Ordinal);
        bool overlayTextInputSafe = !(overlayHasTextInput && sdlStopsTextInput) || overlayStartsTextInput;
        bool overlayMultilineWrapSafe = !overlayHasMultiline || overlayTxt.Contains("CallbackEdit", StringComparison.Ordinal);
        bool hasDecompDir = Directory.Exists(Path.Combine(portDir, "decomp"));
        string? mainExe = FindMainExe(portDir);

        var caps = new List<PortCapabilityItem>
        {
            Check("Display", "Display mode & Render resolution",
                File.Exists(Path.Combine(portDir, "port", "platform", "present_vk.cpp"))
                && (overlayTxt.Contains("Display mode", StringComparison.OrdinalIgnoreCase)
                    || overlayTxt.Contains("Resolution", StringComparison.OrdinalIgnoreCase)
                    || overlayTxt.Contains("Sharpen", StringComparison.Ordinal)),
                "present_vk.cpp + display mode & render resolution",
                "Add display mode, render resolution & Vulkan presenter"),

            Check("Display", "Frame rate & VSync",
                File.Exists(Path.Combine(portDir, "port", "platform", "video.c"))
                && (overlayTxt.Contains("Frame rate", StringComparison.OrdinalIgnoreCase)
                    || overlayTxt.Contains("Pictures a second", StringComparison.Ordinal)),
                "video.c + Native/30/60/120/240 FPS & VSync",
                "Wire video.c frame pacing & VSync"),

            Check("Graphics", "Hardware PC renderer (Res / MSAA)",
                File.Exists(Path.Combine(portDir, "port", "gs", "pc", "pcr.cpp"))
                && overlayTxt.Contains("Resolution", StringComparison.OrdinalIgnoreCase)
                && overlayTxt.Contains("MSAA", StringComparison.OrdinalIgnoreCase),
                "pcr.cpp + render resolution & MSAA",
                "Enable port/gs/pc/pcr.cpp + resolution & MSAA options"),

            Check("Graphics", "Widescreen (16:9)",
                (overlayTxt.Contains("Widescreen", StringComparison.OrdinalIgnoreCase)
                    || settingsH.Contains("widescreen", StringComparison.OrdinalIgnoreCase))
                && (gameCode.Contains("port_widescreen(", StringComparison.Ordinal)
                    || gameCode.Contains("applyViewScreenMatrix(", StringComparison.Ordinal)),
                "port_widescreen / aspect projection wired",
                "Hook port_widescreen() into game projection matrix"),

            Check("Controls", "Gamepad mapping (XInput / DirectInput)",
                File.Exists(Path.Combine(portDir, "port", "sdk", "controls.c"))
                && (gameCode.Contains("scePadRead", StringComparison.Ordinal)
                    || (hasDecompDir && File.Exists(Path.Combine(portDir, "patches", "game", "input.patch")))),
                "controls.c + standard PS2↔Gamepad scePadRead",
                "Route scePadRead through port/sdk/controls.c (XInput / DirectInput)"),

            Check("Controls", "In-game Settings Overlay (F1)",
                File.Exists(Path.Combine(portDir, "port", "overlay", "overlay.cpp"))
                && !string.IsNullOrWhiteSpace(overlayTxt)
                && overlayTextInputSafe
                && overlayMultilineWrapSafe,
                "port/overlay/overlay.cpp (F1 settings menu)",
                !overlayTextInputSafe
                    ? "Toggle SDL_StartTextInput() / SDL_StopTextInput() with ImGui::GetIO().WantTextInput in overlay.cpp (video.c disables SDL text input)"
                    : !overlayMultilineWrapSafe
                        ? "Add word-wrap ImGuiInputTextFlags_CallbackEdit callback to InputTextMultiline (e.g. F12 Bug Report note) in overlay.cpp"
                        : "Wire F1 settings overlay in port/overlay/overlay.cpp"),

            Check("Saves & MC", "8 MB Folder Memory Card (libmc)",
                File.Exists(Path.Combine(portDir, "port", "sdk", "libmc.c"))
                && (gameCode.Contains("sceMcGetInfo", StringComparison.Ordinal)
                    || File.Exists(Path.Combine(portDir, "patches", "game", "core.patch"))),
                "8,000-cluster folder libmc + sceMcGetInfo wired",
                "Wire sceMc* calls to port/sdk/libmc.c"),

            Check("Saves & MC", "Quick Save / Quick Load (F5 / F9)",
                File.Exists(Path.Combine(portDir, "port", "platform", "savestate.c"))
                || File.Exists(Path.Combine(portDir, "game", "quicksave.c"))
                || gameCode.Contains("port_quick_write(", StringComparison.Ordinal),
                "Single-slot F5 Quick Save / F9 Quick Load wired",
                "Wire single-slot Quick Save (F5) / Quick Load (F9)"),

            Check("System", "Audio driver + Volume / Mute",
                File.Exists(Path.Combine(portDir, "port", "audio", "output.c"))
                && overlayTxt.Contains("Audio", StringComparison.Ordinal)
                && (gameCode.Contains("port_sdrdrv", StringComparison.Ordinal)
                    || File.Exists(Path.Combine(portDir, "patches", "game", "core.patch"))),
                "SPU2/SDR audio output + Master Volume / Mute",
                "Wire game IOP/SDR audio calls to port/audio/"),

            Check("System", "Portable settings.json & Auto-ISO",
                settingsH.Contains("port_default_disc_path", StringComparison.Ordinal)
                && File.Exists(Path.Combine(portDir, "port", "overlay", "settings.c")),
                "settings.c + port_default_disc_path()",
                "Wire port/overlay/settings.c & port_default_disc_path()"),

            Check("System", "Fast-Forward (F8)",
                kernelTxt.Contains("port_fast_forward", StringComparison.Ordinal)
                && overlayTxt.Contains("port_fast_forward", StringComparison.Ordinal),
                "F8 3x EE clock fast-forward + F1 speed/audio controls",
                "Wire F8 emulator-style fast-forward (kernel EE clock, video present throttle, audio lockstep, F1 speed/audio)"),

            Check("System", "Built PC executable",
                mainExe is not null,
                mainExe is not null ? Path.GetFileName(mainExe) : "None",
                "Build PC port executable under out/")
        };

        string settingsJson = Path.Combine(portDir, "userdata", "settings.json");
        string memcardDir = Path.Combine(portDir, "userdata", "memcard");

        return new PortBoilerplateReport
        {
            GameTitle = gameTitle,
            PlatformLabel = "PS2 Native PC Port (Golem Standard)",
            PortName = Path.GetFileName(portDir),
            PortDir = portDir,
            SettingsJsonPath = settingsJson,
            MemcardDir = memcardDir,
            ExePath = mainExe,
            WiredCount = caps.Count(c => c.IsWired),
            TotalCount = caps.Count,
            Capabilities = caps
        };
    }

    public static PortBoilerplateReport AuditPs1Port(string gameTitle, string? portDir)
    {
        if (string.IsNullOrWhiteSpace(portDir) || !Directory.Exists(portDir))
        {
            return new PortBoilerplateReport
            {
                GameTitle = gameTitle,
                PlatformLabel = "PS1 Native PC Port",
                PortName = "None",
                WiredCount = 0,
                TotalCount = 8
            };
        }

        string srcCode = ReadCodeTree(Path.Combine(portDir, "src"), Path.Combine(portDir, "include"));
        string pcConfig = SafeReadText(Path.Combine(portDir, "src", "pc_config.c"));
        string psyxRender = SafeReadText(Path.Combine(portDir, "PsyCross", "src", "render", "PsyX_render.cpp"));
        string psyxPad = SafeReadText(Path.Combine(portDir, "PsyCross", "src", "pad", "PsyX_pad.cpp"));
        bool hasExe = Directory.EnumerateFiles(portDir, "*.exe", SearchOption.AllDirectories)
            .Any(e => !Path.GetFileName(e).Equals("7za.exe", StringComparison.OrdinalIgnoreCase));

        var caps = new List<PortCapabilityItem>
        {
            Check("Display", "Borderless / Fullscreen window", pcConfig.Contains("fullscreen", StringComparison.Ordinal), "pc_config.c fullscreen/window", "Add window & fullscreen config"),
            Check("Display", "VSync & Frame Rate cap", pcConfig.Contains("fpsCap", StringComparison.Ordinal) && pcConfig.Contains("vsync", StringComparison.Ordinal), "pc_config.c vsync + fpsCap", "Add vsync & FPS cap options"),
            Check("Graphics", "Hardware PC renderer (PsyCross)", !string.IsNullOrEmpty(psyxRender) && Directory.Exists(Path.Combine(portDir, "PsyCross")), "PsyCross OpenGL backend", "Connect PsyCross renderer"),
            Check("Graphics", "Widescreen (16:9)", pcConfig.Contains("widescreenMode", StringComparison.Ordinal) || srcCode.Contains("pc_wide", StringComparison.Ordinal), "Hor+ widescreen projection", "Add Hor+ widescreen hooks"),
            Check("Controls", "Gamepad / SDL controller", !string.IsNullOrEmpty(psyxPad) && pcConfig.Contains("controllerMovement", StringComparison.Ordinal), "PsyX_pad + analog/dpad controller", "Route controller input via PsyX_pad"),
            Check("Saves & MC", "Quick Save / Quick Load", File.Exists(Path.Combine(portDir, "src", "pc_quicksave.c")), "src/pc_quicksave.c", "Wire pc_quicksave.c"),
            Check("System", "Audio / XA / FMV volume config", File.Exists(Path.Combine(portDir, "src", "pc_audio_config.c")) && pcConfig.Contains("xaVolume", StringComparison.Ordinal), "pc_audio_config.c + XA/FMV volume", "Wire pc_audio_config"),
            Check("System", "Settings / Launcher & Build", Directory.Exists(Path.Combine(portDir, "launcher")) && (hasExe || Directory.Exists(Path.Combine(portDir, "cmake"))), "launcher + CMakeLists", "Configure CMake/launcher build")
        };

        return new PortBoilerplateReport
        {
            GameTitle = gameTitle,
            PlatformLabel = "PS1 Native PC Port (PsyCross Standard)",
            PortName = Path.GetFileName(portDir),
            PortDir = portDir,
            WiredCount = caps.Count(c => c.IsWired),
            TotalCount = caps.Count,
            Capabilities = caps
        };
    }

    public static PortBoilerplateReport AuditN64Port(string gameTitle, string? portDir)
    {
        if (string.IsNullOrWhiteSpace(portDir) || !Directory.Exists(portDir))
        {
            return new PortBoilerplateReport
            {
                GameTitle = gameTitle,
                PlatformLabel = "N64 Native PC Port (N64ModernRuntime + RT64)",
                PortName = "None",
                WiredCount = 0,
                TotalCount = N64StandardCapabilityCount
            };
        }

        string cmakeTxt = SafeReadText(Path.Combine(portDir, "CMakeLists.txt"));
        string portCode = ReadCodeTree(Path.Combine(portDir, "port"));
        string recompCode = ReadCodeTree(Path.Combine(portDir, "recomp"));
        string testCode = ReadCodeTree(Path.Combine(portDir, "tests"));

        bool hasCmakeLinks = cmakeTxt.Contains("ultramodern", StringComparison.Ordinal)
            && cmakeTxt.Contains("librecomp", StringComparison.Ordinal)
            && cmakeTxt.Contains("rt64", StringComparison.Ordinal);

        bool hasRuntime = (portCode.Contains("recomp::start", StringComparison.Ordinal)
                && portCode.Contains("recomp::register_game", StringComparison.Ordinal)
                && portCode.Contains("recomp::overlays::register_overlays", StringComparison.Ordinal))
            && (File.Exists(Path.Combine(portDir, "recomp", "generated", "recomp_overlays.inl"))
                || File.Exists(Path.Combine(portDir, "recomp", "recomp_overlays.inl"))
                || !string.IsNullOrEmpty(recompCode));

        bool hasRt64 = (portCode.Contains("ultramodern::renderer::RendererContext", StringComparison.Ordinal)
                || portCode.Contains("RendererContext", StringComparison.Ordinal))
            && (portCode.Contains("RT64::Application", StringComparison.Ordinal)
                || portCode.Contains("send_dl", StringComparison.Ordinal))
            && portCode.Contains("update_screen", StringComparison.Ordinal);

        bool hasRspUcode = (portCode.Contains("recomp::rsp::set_callbacks", StringComparison.Ordinal)
                || portCode.Contains("get_rsp_microcode", StringComparison.Ordinal))
            && (portCode.Contains("RspUcodeFunc", StringComparison.Ordinal)
                || recompCode.Contains("RspExitReason", StringComparison.Ordinal)
                || portCode.Contains("RspExitReason", StringComparison.Ordinal));

        bool hasAudio = portCode.Contains("audio_callbacks_t", StringComparison.Ordinal)
            && portCode.Contains("SDL_OpenAudioDevice", StringComparison.Ordinal);

        bool hasControls = portCode.Contains("ultramodern::input::callbacks_t", StringComparison.Ordinal)
            && portCode.Contains("swap_z_and_l", StringComparison.Ordinal)
            && portCode.Contains("swap_left_stick_and_dpad", StringComparison.Ordinal)
            && (portCode.Contains("\"Retro N64\"", StringComparison.Ordinal)
                || portCode.Contains("\"default\"", StringComparison.Ordinal)
                || portCode.Contains("TwineControls_MapXboxToN64", StringComparison.Ordinal))
            && (portCode.Contains("\"Custom\"", StringComparison.Ordinal)
                || portCode.Contains("TWINE_PROFILE_CUSTOM", StringComparison.Ordinal));

        bool noRetailRomCopied = !Directory.EnumerateFiles(portDir, "*.*", SearchOption.AllDirectories)
            .Any(f =>
            {
                string ext = Path.GetExtension(f).ToLowerInvariant();
                return ext is ".z64" or ".v64" or ".n64";
            });
        bool hasRomLoader = noRetailRomCopied
            && portCode.Contains("set_rom_contents", StringComparison.Ordinal)
            && (portCode.Contains("port_default_rom_path", StringComparison.Ordinal)
                || portCode.Contains("select_rom", StringComparison.Ordinal)
                || portCode.Contains(".v64", StringComparison.Ordinal));

        bool overlayHasTextInput = portCode.Contains("InputText", StringComparison.Ordinal);
        bool overlayStartsTextInput = portCode.Contains("SDL_StartTextInput", StringComparison.Ordinal);
        bool overlayStopsTextInput = portCode.Contains("SDL_StopTextInput", StringComparison.Ordinal);
        bool overlayTextSafe = !overlayHasTextInput || (overlayStartsTextInput && overlayStopsTextInput);
        bool hasOverlay = (portCode.Contains("SDLK_F1", StringComparison.Ordinal)
                || portCode.Contains("SDL_SCANCODE_F1", StringComparison.Ordinal)
                || portCode.Contains("ImGui", StringComparison.Ordinal))
            && overlayTextSafe;

        bool hasHotkeys = (portCode.Contains("SDLK_F5", StringComparison.Ordinal) || portCode.Contains("SDL_SCANCODE_F5", StringComparison.Ordinal))
            && (portCode.Contains("SDLK_F8", StringComparison.Ordinal) || portCode.Contains("SDL_SCANCODE_F8", StringComparison.Ordinal))
            && (portCode.Contains("SDLK_F9", StringComparison.Ordinal) || portCode.Contains("SDL_SCANCODE_F9", StringComparison.Ordinal))
            && (portCode.Contains("SDLK_F11", StringComparison.Ordinal) || portCode.Contains("SDL_SCANCODE_F11", StringComparison.Ordinal))
            && (portCode.Contains("SDLK_F12", StringComparison.Ordinal) || portCode.Contains("SDL_SCANCODE_F12", StringComparison.Ordinal))
            && portCode.Contains("savestate_capture_rdram", StringComparison.Ordinal)
            && portCode.Contains("savestate_restore_rdram", StringComparison.Ordinal)
            && portCode.Contains("set_speed_multiplier", StringComparison.Ordinal);

        bool hasPersistence = File.Exists(Path.Combine(portDir, "userdata", "settings.json"))
            && (portCode.Contains("userdata/memcard", StringComparison.Ordinal)
                || portCode.Contains("SaveType", StringComparison.Ordinal)
                || portCode.Contains("change_save_file", StringComparison.Ordinal));

        bool hasTests = !string.IsNullOrEmpty(testCode)
            && (testCode.Contains("swap_z_and_l", StringComparison.Ordinal)
                || testCode.Contains("ASSERT", StringComparison.Ordinal));

        string? mainExe = FindMainExe(portDir);
        bool hasSdlDll = File.Exists(Path.Combine(portDir, "out", "SDL2.dll"));

        var caps = new List<PortCapabilityItem>
        {
            Check("Runtime", "CMake Toolchain Build (N64ModernRuntime + RT64)",
                hasCmakeLinks,
                "CMakeLists links ultramodern, librecomp & rt64",
                "Link ultramodern, librecomp & rt64 from toolchain in CMakeLists.txt"),

            Check("Runtime", "Static Recomp & Overlay Registration",
                hasRuntime,
                "recomp::start + register_game + register_overlays",
                "Generate N64Recomp C + overlays and wire recomp::start/register_game"),

            Check("Graphics", "RT64 RDP/RSP Hardware Renderer",
                hasRt64,
                "ultramodern::renderer::RendererContext ↔ RT64::Application",
                "Subclass RendererContext with RT64::Application (send_dl/update_screen)"),

            Check("Audio & RSP", "RSPRecomp Audio Microcode Callback",
                hasRspUcode,
                "recomp::rsp::set_callbacks + recompiled RSP audio task",
                "Recompile RSP audio microcode via RSPRecomp.exe and wire get_rsp_microcode"),

            Check("Audio & RSP", "SDL2 Audio Output + Volume / Mute",
                hasAudio,
                "ultramodern::audio_callbacks_t + SDL_OpenAudioDevice",
                "Wire ultramodern::audio_callbacks_t to SDL2 audio queue + volume/mute"),

            Check("Controls", "Xbox 'default' Profile + Swap Z/L & Stick/D-Pad",
                hasControls,
                "ultramodern::input::callbacks_t ↔ N64 'default' mapper + toggles",
                "Wire ultramodern input callbacks to N64 'default' profile & both toggles"),

            Check("System", "Read-Only Retail ROM Loader (Zero Bundled ROMs)",
                hasRomLoader,
                "Read-only retail ROM loader + recomp::set_rom_contents (0 ROMs in port)",
                "Load retail ROM read-only via set_rom_contents and keep pc port/ ROM-free"),

            Check("Display", "In-Game F1 Overlay & IME-Safe Text Input",
                hasOverlay,
                "F1 overlay menu + dynamic SDL_StartTextInput/SDL_StopTextInput",
                !overlayTextSafe
                    ? "Drive SDL_StartTextInput() / SDL_StopTextInput() from ImGui::GetIO().WantTextInput"
                    : "Wire F1 settings overlay with dynamic SDL text-input handling"),

            Check("System", "Hotkeys (F5/F9 Save, F8 Fast-Forward, F11, F12 Bug Report)",
                hasHotkeys,
                "F5/F9 quicksave, F8 fast-forward, F11 fullscreen, F12 bug bundle",
                "Wire F5, F8, F9, F11, and F12 bug report bundle hotkeys"),

            Check("Saves & MC", "Settings (settings.json v8) & EEPROM/Memcard Saves",
                hasPersistence,
                "userdata/settings.json v8 + userdata/memcard/ save persistence",
                "Create userdata/settings.json v8 and wire userdata/memcard/ save path"),

            Check("System", "Automated Controller & Mapping Tests",
                hasTests,
                "Automated test harness verified under tests/ (outside out/)",
                "Add automated unit test suite under tests/ for profile & toggles"),

            Check("System", "Built Deliverable (out/*.exe + SDL2.dll)",
                mainExe is not null && hasSdlDll,
                mainExe is not null ? $"{Path.GetFileName(mainExe)} + SDL2.dll" : "None",
                "Build executable and runtime SDL2.dll under out/")
        };

        string settingsJson = Path.Combine(portDir, "userdata", "settings.json");
        string memcardDir = Path.Combine(portDir, "userdata", "memcard");

        return new PortBoilerplateReport
        {
            GameTitle = gameTitle,
            PlatformLabel = "N64 Native PC Port (N64ModernRuntime + RT64)",
            PortName = Path.GetFileName(portDir),
            PortDir = portDir,
            SettingsJsonPath = settingsJson,
            MemcardDir = memcardDir,
            ExePath = mainExe,
            WiredCount = caps.Count(c => c.IsWired),
            TotalCount = caps.Count,
            Capabilities = caps
        };
    }

    private static PortCapabilityItem Check(string cat, string name, bool ok, string okDetail, string needs) => new()
    {
        Category = cat,
        Name = name,
        IsWired = ok,
        Detail = ok ? okDetail : $"Needs: {needs}",
        NeedsWhat = needs
    };

    private static string ReadCodeTree(params string[] dirs)
    {
        var chunks = new List<string>();
        foreach (string dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (string f in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext is ".c" or ".cpp" or ".h" or ".hpp" or ".patch")
                {
                    chunks.Add(SafeReadText(f));
                }
            }
        }
        string raw = string.Join('\n', chunks);
        raw = BlockCommentRegex.Replace(raw, "");
        return LineCommentRegex.Replace(raw, "");
    }

    private static string SafeReadText(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : ""; }
        catch { return ""; }
    }

    private static string? FindMainExe(string portDir)
    {
        string outDir = Path.Combine(portDir, "out");
        if (!Directory.Exists(outDir)) return null;
        return Directory.EnumerateFiles(outDir, "*.exe", SearchOption.AllDirectories)
            .FirstOrDefault(f =>
            {
                string low = Path.GetFileName(f).ToLowerInvariant();
                return !ExcludeExeSubstrs.Any(bad => low.Contains(bad, StringComparison.Ordinal));
            });
    }
}
