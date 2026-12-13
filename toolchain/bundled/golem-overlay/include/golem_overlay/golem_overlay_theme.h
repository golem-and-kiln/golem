#pragma once

#include "golem_overlay/golem_overlay_model.h"
#include "imgui.h"

struct GolemFonts {
    ImFont* regular = nullptr;
    ImFont* bold = nullptr;
    ImFont* title = nullptr;
    ImFont* mono = nullptr;
};

struct GolemPalette {
    ImVec4 canvas_bg;
    ImVec4 sidebar_bg;
    ImVec4 header_bg;
    ImVec4 card_bg;
    ImVec4 card_border;
    ImVec4 control_bg;
    ImVec4 control_hover;
    ImVec4 control_active;
    ImVec4 text_primary;
    ImVec4 text_muted;
    ImVec4 accent;
    ImVec4 accent_soft;
    ImVec4 accent_hover;
    ImVec4 success;
    ImVec4 warning;
    ImVec4 danger;
};

enum class GolemIcon {
    Display = 0,
    Audio,
    Controls,
    Hotkeys,
    Saves,
    Mods,
    System,
    Debug,
    Bug,
    Search,
    Reset,
    FastForward,
    Play,
    Pause,
    Folder,
    Check,
    Warning,
    Palette,
};

const char* GolemOverlay_ThemePresetName(GolemThemePreset preset);
GolemPalette GolemOverlay_GetPalette(const GolemThemeConfig& cfg);
void GolemOverlay_LoadFonts(GolemFonts& out_fonts);
void GolemOverlay_ApplyTheme(const GolemThemeConfig& cfg);
float GolemOverlay_QueryDpiScale(void* sdl_window);

namespace GolemUI {

void SetContextFonts(const GolemFonts* fonts);
const GolemFonts* GetContextFonts();
ImFont* GetRegularFont();
ImFont* GetBoldFont();
ImFont* GetTitleFont();
ImFont* GetMonoFont();

void BeginHelpTracking(std::string* out_help);
void EndHelpTracking();
void RegisterHelp(const char* help_text);

void DrawIcon(ImDrawList* dl, GolemIcon icon, ImVec2 center, float size, ImU32 color);
void Badge(const char* text, ImVec4 bg, ImVec4 fg);
void KeyPill(const char* key_label, const char* action_label);
void DrawFocusHighlightRect(ImDrawList* dl, ImVec2 p0, ImVec2 p1, float rounding, float scale);

bool BeginCard(const char* id, const char* title, const char* subtitle = nullptr, GolemIcon icon = GolemIcon::Display);
void EndCard();

void SettingRowLabel(const char* label, bool modified = false);
bool ToggleSwitch(const char* id, const char* label, bool* value, bool modified = false, const char* help = nullptr);
bool SegmentedControl(const char* id,
                      const char* label,
                      int* current_idx,
                      const char* const* items,
                      int item_count,
                      bool modified = false,
                      const char* help = nullptr);

void DrawControllerVisualizer(const GolemPadLiveState& pad, float deadzone, GolemPlatform platform, const GolemPalette& pal);

} // namespace GolemUI
