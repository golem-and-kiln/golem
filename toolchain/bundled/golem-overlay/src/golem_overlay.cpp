#include "golem_overlay_internal.h"

#include <SDL.h>
#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>

namespace {

struct TabMeta {
    GolemOverlayTab tab;
    const char* label;
    GolemIcon icon;
};

constexpr TabMeta kTabs[] = {
    {GolemOverlayTab::QuickMenu, "Quick Menu", GolemIcon::Play},
    {GolemOverlayTab::Display,   "Display",    GolemIcon::Display},
    {GolemOverlayTab::Audio,     "Audio",      GolemIcon::Audio},
    {GolemOverlayTab::Controls,  "Controls",   GolemIcon::Controls},
    {GolemOverlayTab::Hotkeys,   "Hotkeys",    GolemIcon::Hotkeys},
    {GolemOverlayTab::Saves,     "Saves",      GolemIcon::Saves},
    {GolemOverlayTab::Mods,      "Mods",       GolemIcon::Mods},
    {GolemOverlayTab::System,    "System",     GolemIcon::System},
    {GolemOverlayTab::Debug,     "Debug",      GolemIcon::Debug},
};

const char* platform_label(GolemPlatform p) {
    switch (p) {
        case GolemPlatform::N64: return "N64";
        case GolemPlatform::PS1: return "PS1";
        case GolemPlatform::PS2: return "PS2";
        default:                 return "PORT";
    }
}

void format_size_bytes(uint64_t bytes, char* out, size_t cap) {
    if (bytes >= 1048576ULL) {
        std::snprintf(out, cap, "%.2f MB", (double)bytes / 1048576.0);
    } else {
        uint64_t kb = (bytes + 512ULL) / 1024ULL;
        if (kb == 0 && bytes > 0) kb = 1;
        std::snprintf(out, cap, "%llu KB", (unsigned long long)kb);
    }
}

bool any_input_capture_active(const GolemOverlayState& st) {
    for (const auto& b : st.controls.custom_bindings) {
        if (b.is_capturing) return true;
    }
    for (const auto& h : st.hotkeys.entries) {
        if (h.capturing) return true;
    }
    return false;
}

#ifdef ImGuiInputTextFlags_WordWrap
int bug_note_wrap_noop(ImGuiInputTextCallbackData*) { return 0; }
#endif

} // namespace

void GolemOverlay_InitContext(GolemFonts* out_fonts, const GolemThemeConfig& theme, void* sdl_window) {
    GolemThemeConfig cfg = theme;
    if (sdl_window) {
        cfg.dpi_scale = GolemOverlay_QueryDpiScale(sdl_window);
    }
    if (out_fonts) {
        GolemOverlay_LoadFonts(*out_fonts);
        GolemUI::SetContextFonts(out_fonts);
    }
    GolemOverlay_ApplyTheme(cfg);
}

void GolemOverlay_PushToast(GolemOverlayState& st, const char* text, uint32_t now_ms, int kind, uint32_t duration_ms) {
    if (!text || !text[0]) return;
    if (st.hud.toasts.size() >= 4) {
        st.hud.toasts.erase(st.hud.toasts.begin());
    }
    GolemToast t{};
    t.text = text;
    t.created_ms = now_ms;
    t.duration_ms = duration_ms;
    t.kind = kind;
    st.hud.toasts.push_back(std::move(t));
}

unsigned GolemOverlay_RenderMain(GolemOverlayState& st, bool docked_fill_viewport, uint32_t now_ms) {
    unsigned flags = GOLEM_ACT_NONE;
    const GolemPalette pal = GolemOverlay_GetPalette(st.theme);
    ImFont* bold_font = GolemUI::GetBoldFont();
    ImFont* title_font = GolemUI::GetTitleFont();
    const ImGuiViewport* vp = ImGui::GetMainViewport();
    const float s = ImGui::GetFontSize() / 16.0f;

    if (!docked_fill_viewport && st.theme.backdrop_dim > 0.01f) {
        ImDrawList* bg_dl = ImGui::GetBackgroundDrawList();
        bg_dl->AddRectFilled(vp->Pos, ImVec2(vp->Pos.x + vp->Size.x, vp->Pos.y + vp->Size.y),
                             IM_COL32(5, 7, 11, (int)(st.theme.backdrop_dim * 255.0f)));
    }

    ImGuiWindowFlags wflags = ImGuiWindowFlags_NoCollapse | ImGuiWindowFlags_NoTitleBar;
    if (docked_fill_viewport) {
        ImGui::SetNextWindowPos(vp->WorkPos, ImGuiCond_Always);
        ImGui::SetNextWindowSize(vp->WorkSize, ImGuiCond_Always);
        ImGui::PushStyleVar(ImGuiStyleVar_WindowRounding, 0.0f);
        ImGui::PushStyleVar(ImGuiStyleVar_WindowBorderSize, 0.0f);
        wflags |= ImGuiWindowFlags_NoMove | ImGuiWindowFlags_NoResize | ImGuiWindowFlags_NoBringToFrontOnFocus;
    } else {
        float target_w = std::min(980.0f * s, std::max(360.0f, vp->WorkSize.x - 36.0f * s));
        float target_h = std::min(660.0f * s, std::max(320.0f, vp->WorkSize.y - 36.0f * s));
        ImGui::SetNextWindowPos(ImVec2(vp->WorkPos.x + vp->WorkSize.x * 0.5f,
                                       vp->WorkPos.y + vp->WorkSize.y * 0.5f),
                                ImGuiCond_Always, ImVec2(0.5f, 0.5f));
        ImGui::SetNextWindowSize(ImVec2(target_w, target_h), ImGuiCond_Always);
        wflags |= ImGuiWindowFlags_NoMove | ImGuiWindowFlags_NoResize;
    }

    ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(0.0f, 0.0f));
    bool open = ImGui::Begin("##GolemF1Overlay", nullptr, wflags);
    ImGui::PopStyleVar();
    if (docked_fill_viewport) ImGui::PopStyleVar(2);

    if (!open) {
        ImGui::End();
        return flags;
    }

    const bool capturing = any_input_capture_active(st);
    const bool typing = ImGui::GetIO().WantTextInput;
    if (!capturing && !typing) {
        int tab_idx = (int)st.active_tab;
        if (ImGui::IsKeyPressed(ImGuiKey_GamepadL1) ||
            (ImGui::GetIO().KeyCtrl && ImGui::GetIO().KeyShift && ImGui::IsKeyPressed(ImGuiKey_Tab))) {
            tab_idx = (tab_idx + (int)GolemOverlayTab::Count - 1) % (int)GolemOverlayTab::Count;
            st.active_tab = (GolemOverlayTab)tab_idx;
        } else if (ImGui::IsKeyPressed(ImGuiKey_GamepadR1) ||
                   (ImGui::GetIO().KeyCtrl && ImGui::IsKeyPressed(ImGuiKey_Tab))) {
            tab_idx = (tab_idx + 1) % (int)GolemOverlayTab::Count;
            st.active_tab = (GolemOverlayTab)tab_idx;
        }
        if (ImGui::IsKeyPressed(ImGuiKey_Escape) || ImGui::IsKeyPressed(ImGuiKey_GamepadFaceRight)) {
            flags |= GOLEM_ACT_CLOSE_OVERLAY;
        }
    }

    /* ---- Top Header Bar ---------------------------------------------------------------------- */
    const float header_h = 52.0f * s;
    ImGui::PushStyleColor(ImGuiCol_ChildBg, pal.header_bg);
    ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(16.0f * s, 10.0f * s));
    ImGui::BeginChild("##GolemHeader", ImVec2(-1.0f, header_h),
                      ImGuiChildFlags_AlwaysUseWindowPadding, ImGuiWindowFlags_NoScrollbar);
    {
        if (title_font) ImGui::PushFont(title_font, 20.0f);
        ImGui::AlignTextToFramePadding();
        ImGui::TextUnformatted(st.host.game_title.c_str());
        if (title_font) ImGui::PopFont();

        ImGui::SameLine();
        GolemUI::Badge(platform_label(st.host.platform), pal.accent_soft, pal.accent_hover);
        if (!st.host.renderer_name.empty()) {
            ImGui::SameLine();
            GolemUI::Badge(st.host.renderer_name.c_str(), pal.control_bg, pal.text_muted);
        }
        if (st.host.game_is_paused) {
            ImGui::SameLine();
            GolemUI::Badge("PAUSED", ImVec4(0.32f, 0.24f, 0.08f, 0.95f), pal.warning);
        }

        float right_btns_w = 290.0f * s;
        float right_x = std::max(ImGui::GetCursorPosX() + 12.0f * s, ImGui::GetWindowWidth() - right_btns_w);
        ImGui::SameLine(right_x);

        if (st.audio.fast_forward_active) {
            ImGui::PushStyleColor(ImGuiCol_Button, ImVec4(0.34f, 0.24f, 0.07f, 0.95f));
        }
        if (ImGui::Button(st.audio.fast_forward_active ? "FF ON (F8)" : "FF (F8)", ImVec2(86.0f * s, 0.0f))) {
            st.audio.fast_forward_active = !st.audio.fast_forward_active;
            st.hud.fast_forward_active = st.audio.fast_forward_active;
            if (st.audio.on_toggle_fast_forward) st.audio.on_toggle_fast_forward(st.audio.fast_forward_active);
        }
        if (st.audio.fast_forward_active) ImGui::PopStyleColor();

        ImGui::SameLine();
        if (ImGui::Button("Report (F12)", ImVec2(98.0f * s, 0.0f))) {
            if (st.debug.on_open_bug_report) st.debug.on_open_bug_report();
            flags |= GOLEM_ACT_BUG_REPORT;
        }

        ImGui::SameLine();
        ImGui::PushStyleColor(ImGuiCol_Button, ImVec4(pal.accent.x, pal.accent.y, pal.accent.z, 0.25f));
        ImGui::PushStyleColor(ImGuiCol_ButtonHovered, ImVec4(pal.accent.x, pal.accent.y, pal.accent.z, 0.40f));
        if (ImGui::Button("Resume", ImVec2(82.0f * s, 0.0f))) {
            flags |= GOLEM_ACT_CLOSE_OVERLAY;
        }
        ImGui::PopStyleColor(2);
    }
    ImGui::EndChild();
    ImGui::PopStyleVar();
    ImGui::PopStyleColor();

    ImGui::Separator();

    /* ---- Body: Sidebar + Content ------------------------------------------------------------- */
    const float footer_h = 38.0f * s;
    const float body_h = std::max(140.0f * s, ImGui::GetContentRegionAvail().y - footer_h - 6.0f * s);
    const float sidebar_w = 204.0f * s;

    /* Left Sidebar */
    ImGui::PushStyleColor(ImGuiCol_ChildBg, pal.sidebar_bg);
    ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(10.0f * s, 10.0f * s));
    ImGui::BeginChild("##GolemSidebar", ImVec2(sidebar_w, body_h),
                      ImGuiChildFlags_AlwaysUseWindowPadding, ImGuiWindowFlags_NoScrollbar);
    {
        ImGui::SetNextItemWidth(-1.0f);
        ImGui::InputTextWithHint("##SearchSettings", "Search settings...", st.search_query, sizeof(st.search_query));
        if (st.search_query[0]) {
            ImGui::SameLine();
            if (ImGui::SmallButton("x##clr")) st.search_query[0] = '\0';
        }
        ImGui::Spacing();

        int active_mods = 0;
        for (const auto& m : st.mods.items) {
            if (m.enabled) active_mods++;
        }

        for (const auto& tm : kTabs) {
            const bool selected = (st.search_query[0] == '\0') && (st.active_tab == tm.tab);
            const float btn_h = 34.0f * s;
            ImVec2 p = ImGui::GetCursorScreenPos();
            float bw = ImGui::GetContentRegionAvail().x;

            ImGui::PushID((int)tm.tab);
            if (ImGui::InvisibleButton("##NavItem", ImVec2(bw, btn_h))) {
                st.active_tab = tm.tab;
                st.search_query[0] = '\0';
            }
            bool hovered = ImGui::IsItemHovered();
            ImDrawList* dl = ImGui::GetWindowDrawList();

            if (selected) {
                dl->AddRectFilled(p, ImVec2(p.x + bw, p.y + btn_h),
                                  ImGui::ColorConvertFloat4ToU32(pal.accent_soft), 6.0f * s);
                dl->AddRectFilled(ImVec2(p.x, p.y + 5.0f * s), ImVec2(p.x + 3.5f * s, p.y + btn_h - 5.0f * s),
                                  ImGui::ColorConvertFloat4ToU32(pal.accent), 2.0f * s);
            } else if (hovered || ImGui::IsItemFocused()) {
                dl->AddRectFilled(p, ImVec2(p.x + bw, p.y + btn_h),
                                  ImGui::ColorConvertFloat4ToU32(ImVec4(1, 1, 1, 0.05f)), 6.0f * s);
            }

            ImU32 icon_col = ImGui::ColorConvertFloat4ToU32(selected ? pal.accent_hover : pal.text_muted);
            ImU32 text_col = ImGui::ColorConvertFloat4ToU32(selected ? pal.text_primary : (hovered ? pal.text_primary : pal.text_muted));
            GolemUI::DrawIcon(dl, tm.icon, ImVec2(p.x + 18.0f * s, p.y + btn_h * 0.5f), 16.0f * s, icon_col);

            if (selected && bold_font) ImGui::PushFont(bold_font, 0.0f);
            dl->AddText(ImVec2(p.x + 34.0f * s, p.y + (btn_h - ImGui::GetTextLineHeight()) * 0.5f), text_col, tm.label);
            if (selected && bold_font) ImGui::PopFont();

            if (tm.tab == GolemOverlayTab::Mods && (!st.mods.items.empty() || st.mods.pending_reload)) {
                char mbuf[16];
                std::snprintf(mbuf, sizeof(mbuf), "%d", active_mods);
                ImVec2 ts = ImGui::CalcTextSize(mbuf);
                float bx = p.x + bw - ts.x - 14.0f * s;
                float by = p.y + (btn_h - ts.y - 4.0f * s) * 0.5f;
                ImVec4 bcol = st.mods.pending_reload ? ImVec4(0.85f, 0.55f, 0.12f, 0.35f) : pal.control_bg;
                ImVec4 tcol = st.mods.pending_reload ? pal.warning : pal.text_muted;
                dl->AddRectFilled(ImVec2(bx, by), ImVec2(bx + ts.x + 10.0f * s, by + ts.y + 4.0f * s),
                                  ImGui::ColorConvertFloat4ToU32(bcol), 6.0f * s);
                dl->AddText(ImVec2(bx + 5.0f * s, by + 2.0f * s), ImGui::ColorConvertFloat4ToU32(tcol), mbuf);
            }
            ImGui::PopID();
        }

        /* Bottom Theme Quick Controls */
        float rem_y = ImGui::GetContentRegionAvail().y;
        float bottom_block_h = 74.0f * s;
        if (rem_y > bottom_block_h + 6.0f * s) {
            ImGui::SetCursorPosY(ImGui::GetCursorPosY() + rem_y - bottom_block_h);
        }
        ImGui::Separator();
        ImGui::Spacing();
        ImGui::SetNextItemWidth(-1.0f);
        if (ImGui::BeginCombo("##ThemePresetQuick", GolemOverlay_ThemePresetName(st.theme.preset))) {
            for (int p = 0; p < (int)GolemThemePreset::Count; p++) {
                auto tp = (GolemThemePreset)p;
                if (ImGui::Selectable(GolemOverlay_ThemePresetName(tp), st.theme.preset == tp)) {
                    st.theme.preset = tp;
                    st.theme.use_custom_accent = false;
                    flags |= GOLEM_ACT_THEME_CHANGED;
                }
            }
            ImGui::EndCombo();
        }
        GolemUI::RegisterHelp("Quick-switch the F1 overlay accent color theme.");

        if (ImGui::Button("Theme Studio", ImVec2(-1.0f, 0.0f))) {
            st.theme_inspector_open = !st.theme_inspector_open;
        }
    }
    ImGui::EndChild();
    ImGui::PopStyleVar();
    ImGui::PopStyleColor();

    ImGui::SameLine(0.0f, 0.0f);

    /* Right Content Pane */
    ImGui::PushStyleColor(ImGuiCol_ChildBg, pal.canvas_bg);
    ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(16.0f * s, 14.0f * s));
    ImGui::BeginChild("##GolemContent", ImVec2(-1.0f, body_h), ImGuiChildFlags_AlwaysUseWindowPadding);
    {
        GolemUI::BeginHelpTracking(&st.hovered_help);
        if (st.search_query[0] != '\0') {
            flags |= GolemOverlay_DrawSearchResults(st, pal);
        } else {
            switch (st.active_tab) {
                case GolemOverlayTab::QuickMenu: flags |= GolemOverlay_DrawQuickMenuPage(st, pal); break;
                case GolemOverlayTab::Display:   flags |= GolemOverlay_DrawDisplayPage(st, pal); break;
                case GolemOverlayTab::Audio:    flags |= GolemOverlay_DrawAudioPage(st, pal); break;
                case GolemOverlayTab::Controls: flags |= GolemOverlay_DrawControlsPage(st, pal); break;
                case GolemOverlayTab::Hotkeys:  flags |= GolemOverlay_DrawHotkeysPage(st, pal); break;
                case GolemOverlayTab::Saves:    flags |= GolemOverlay_DrawSavesPage(st, pal, now_ms); break;
                case GolemOverlayTab::Mods:     flags |= GolemOverlay_DrawModsPage(st, pal); break;
                case GolemOverlayTab::System:   flags |= GolemOverlay_DrawSystemPage(st, pal); break;
                case GolemOverlayTab::Debug:    flags |= GolemOverlay_DrawDebugPage(st, pal); break;
                default: break;
            }
        }
        GolemUI::EndHelpTracking();
    }
    ImGui::EndChild();
    ImGui::PopStyleVar();
    ImGui::PopStyleColor();

    ImGui::Separator();

    /* ---- Bottom Context Footer Bar ----------------------------------------------------------- */
    ImGui::PushStyleColor(ImGuiCol_ChildBg, pal.header_bg);
    ImGui::PushStyleVar(ImGuiStyleVar_WindowPadding, ImVec2(14.0f * s, 5.0f * s));
    ImGui::BeginChild("##GolemFooter", ImVec2(-1.0f, footer_h),
                      ImGuiChildFlags_AlwaysUseWindowPadding, ImGuiWindowFlags_NoScrollbar);
    {
        const char* footer_text = !st.hovered_help.empty() ? st.hovered_help.c_str()
                                : (st.status_msg[0] ? st.status_msg : "Hover or focus any setting to see what it does.");
        ImGui::AlignTextToFramePadding();
        ImGui::TextColored(pal.text_muted, "%s", footer_text);

        float hints_w = 285.0f * s;
        float avail = ImGui::GetWindowWidth() - hints_w;
        if (avail > ImGui::GetCursorPosX() + 10.0f * s) {
            ImGui::SameLine(avail);
            GolemUI::KeyPill("LB/RB", "Tab");
            ImGui::SameLine();
            GolemUI::KeyPill("A", "Select");
            ImGui::SameLine();
            GolemUI::KeyPill("B/F1", "Close");
        }
    }
    ImGui::EndChild();
    ImGui::PopStyleVar();
    ImGui::PopStyleColor();

    ImGui::End();
    return flags;
}

unsigned GolemOverlay_RenderBugReportModal(GolemOverlayState& st, bool docked_fill_viewport) {
    unsigned flags = GOLEM_ACT_NONE;
    auto& br = st.bug_report;
    const GolemPalette pal = GolemOverlay_GetPalette(st.theme);
    const ImGuiViewport* vp = ImGui::GetMainViewport();
    const float s = ImGui::GetFontSize() / 16.0f;

    if (!docked_fill_viewport && st.theme.backdrop_dim > 0.01f) {
        ImDrawList* bg_dl = ImGui::GetBackgroundDrawList();
        bg_dl->AddRectFilled(vp->Pos, ImVec2(vp->Pos.x + vp->Size.x, vp->Pos.y + vp->Size.y),
                             IM_COL32(5, 7, 11, (int)(st.theme.backdrop_dim * 255.0f)));
    }

    ImGuiWindowFlags wflags = ImGuiWindowFlags_NoCollapse | ImGuiWindowFlags_NoTitleBar;
    if (docked_fill_viewport) {
        ImGui::SetNextWindowPos(vp->WorkPos, ImGuiCond_Always);
        ImGui::SetNextWindowSize(vp->WorkSize, ImGuiCond_Always);
        ImGui::PushStyleVar(ImGuiStyleVar_WindowRounding, 0.0f);
        ImGui::PushStyleVar(ImGuiStyleVar_WindowBorderSize, 0.0f);
        wflags |= ImGuiWindowFlags_NoMove | ImGuiWindowFlags_NoResize | ImGuiWindowFlags_NoBringToFrontOnFocus;
    } else {
        float w = std::min(680.0f * s, std::max(340.0f, vp->WorkSize.x - 40.0f * s));
        float h = std::min(560.0f * s, std::max(300.0f, vp->WorkSize.y - 40.0f * s));
        ImGui::SetNextWindowPos(ImVec2(vp->WorkPos.x + vp->WorkSize.x * 0.5f,
                                       vp->WorkPos.y + vp->WorkSize.y * 0.5f),
                                ImGuiCond_Always, ImVec2(0.5f, 0.5f));
        ImGui::SetNextWindowSize(ImVec2(w, h), ImGuiCond_Always);
        wflags |= ImGuiWindowFlags_NoMove | ImGuiWindowFlags_NoResize;
    }

    if (ImGui::Begin("##GolemBugReportModal", nullptr, wflags)) {
        if (docked_fill_viewport) ImGui::PopStyleVar(2);

        ImVec2 ic = ImGui::GetCursorScreenPos();
        GolemUI::DrawIcon(ImGui::GetWindowDrawList(), GolemIcon::Bug,
                          ImVec2(ic.x + 10.0f * s, ic.y + 11.0f * s), 18.0f * s, ImGui::ColorConvertFloat4ToU32(pal.accent));
        ImGui::SetCursorPosX(ImGui::GetCursorPosX() + 28.0f * s);
        ImGui::TextColored(pal.accent_hover, "Report Bug (F12)");
        if (!br.report_id.empty()) {
            ImGui::SameLine();
            GolemUI::Badge(br.report_id.c_str(), pal.control_bg, pal.text_muted);
        }
        ImGui::Separator();
        ImGui::Spacing();

        if (br.has_shot && br.shot_thumb_tex_id != 0) {
            float avail_w = ImGui::GetContentRegionAvail().x;
            float thumb_w = 210.0f * s;
            float thumb_h = thumb_w * (9.0f / 16.0f);
            float note_w = std::max(180.0f * s, avail_w - thumb_w - 12.0f * s);

            ImGui::BeginGroup();
            ImGui::TextWrapped("Describe what went wrong (visual artifact, softlock, audio crackle, input issue):");
            if (br.focus_note) {
                ImGui::SetKeyboardFocusHere();
                br.focus_note = false;
            }
#ifdef ImGuiInputTextFlags_WordWrap
            ImGui::InputTextMultiline("##BugNote", br.note, sizeof(br.note), ImVec2(note_w, thumb_h),
                                      ImGuiInputTextFlags_WordWrap | ImGuiInputTextFlags_CallbackEdit, bug_note_wrap_noop);
#else
            ImGui::InputTextMultiline("##BugNote", br.note, sizeof(br.note), ImVec2(note_w, thumb_h));
#endif
            ImGui::EndGroup();

            ImGui::SameLine(0.0f, 12.0f * s);
            ImGui::BeginGroup();
            ImGui::TextDisabled("Captured Frame:");
            ImGui::Image(ImTextureRef((ImTextureID)(uintptr_t)br.shot_thumb_tex_id), ImVec2(thumb_w, thumb_h));
            ImGui::EndGroup();
        } else {
            ImGui::TextWrapped("Describe what went wrong (visual artifact, softlock, audio crackle, input issue):");
            if (br.focus_note) {
                ImGui::SetKeyboardFocusHere();
                br.focus_note = false;
            }
#ifdef ImGuiInputTextFlags_WordWrap
            ImGui::InputTextMultiline("##BugNote", br.note, sizeof(br.note), ImVec2(-1.0f, 130.0f * s),
                                      ImGuiInputTextFlags_WordWrap | ImGuiInputTextFlags_CallbackEdit, bug_note_wrap_noop);
#else
            ImGui::InputTextMultiline("##BugNote", br.note, sizeof(br.note), ImVec2(-1.0f, 130.0f * s));
#endif
        }

        ImGui::Spacing();
        char s_shot[32], s_aud[32], s_sav[32], s_base[32], s_est[32];
        format_size_bytes(br.shot_bytes, s_shot, sizeof(s_shot));
        format_size_bytes(br.audio_bytes, s_aud, sizeof(s_aud));
        format_size_bytes(br.savestate_bytes, s_sav, sizeof(s_sav));
        format_size_bytes(br.base_bytes, s_base, sizeof(s_base));

        char lbl_shot[96], lbl_aud[96], lbl_sav[96];
        std::snprintf(lbl_shot, sizeof(lbl_shot), "Screenshot (screenshot.jpg - %s)", br.has_shot ? s_shot : "unavailable");
        std::snprintf(lbl_aud, sizeof(lbl_aud), "Last 20s Audio (audio_last20s.wav - %s)", br.has_audio ? s_aud : "unavailable");
        std::snprintf(lbl_sav, sizeof(lbl_sav), "Full RAM Savestate (state.sav - %s)", br.has_savestate ? s_sav : "unavailable");

        if (!br.has_shot) ImGui::BeginDisabled();
        ImGui::Checkbox(lbl_shot, &br.include_shot);
        if (!br.has_shot) ImGui::EndDisabled();

        if (!br.has_audio) ImGui::BeginDisabled();
        ImGui::Checkbox(lbl_aud, &br.include_audio);
        if (!br.has_audio) ImGui::EndDisabled();

        if (br.has_savestate) {
            ImGui::Checkbox(lbl_sav, &br.include_savestate);
        }

        uint64_t est = br.base_bytes + std::strlen(br.note)
                     + ((br.include_shot && br.has_shot) ? br.shot_bytes : 0)
                     + ((br.include_audio && br.has_audio) ? br.audio_bytes : 0)
                     + ((br.include_savestate && br.has_savestate) ? br.savestate_bytes : 0);
        format_size_bytes(est, s_est, sizeof(s_est));

        float budget_frac = std::clamp((float)est / (float)(2u * 1024u * 1024u), 0.0f, 1.0f);
        ImVec4 est_col = (est > 10u * 1024u * 1024u) ? pal.danger
                       : (est > 2u * 1024u * 1024u)  ? pal.warning
                                                     : pal.success;
        ImGui::Spacing();
        ImGui::TextColored(est_col, "Estimated .zip size: %s  (target <= 2 MB)", s_est);
        ImGui::PushStyleColor(ImGuiCol_PlotHistogram, est_col);
        ImGui::ProgressBar(budget_frac, ImVec2(-1.0f, 7.0f * s), "");
        ImGui::PopStyleColor();
        ImGui::TextDisabled("Always included: note.txt, system.txt, state.json, settings.json (%s)", s_base);
        if (!br.reports_dir.empty()) {
            ImGui::TextWrapped("Output Folder: %s", br.reports_dir.c_str());
        }

        ImGui::Spacing();
        ImGui::Separator();
        ImGui::Spacing();

        bool submit = ImGui::Button("Save Bug Report (Ctrl+Enter)", ImVec2(220.0f * s, 32.0f * s));
        if (ImGui::IsWindowFocused(ImGuiFocusedFlags_RootAndChildWindows) &&
            ImGui::GetIO().KeyCtrl && ImGui::IsKeyPressed(ImGuiKey_Enter, false)) {
            submit = true;
        }
        ImGui::SameLine();
        bool cancel = ImGui::Button("Cancel (Esc)", ImVec2(140.0f * s, 32.0f * s)) ||
                      ImGui::IsKeyPressed(ImGuiKey_Escape) || ImGui::IsKeyPressed(ImGuiKey_GamepadFaceRight);

        if (submit) {
            if (br.on_save) {
                br.on_save(br.note, br.include_shot && br.has_shot, br.include_audio && br.has_audio,
                           br.include_savestate && br.has_savestate);
            }
            flags |= GOLEM_ACT_BUG_REPORT | GOLEM_ACT_CLOSE_OVERLAY;
        } else if (cancel) {
            if (br.on_cancel) br.on_cancel();
            flags |= GOLEM_ACT_CLOSE_OVERLAY;
        }
    } else if (docked_fill_viewport) {
        ImGui::PopStyleVar(2);
    }
    ImGui::End();
    return flags;
}

void GolemOverlay_RenderHudOverlays(const GolemOverlayState& st, uint32_t now_ms, bool overlay_open) {
    const GolemPalette pal = GolemOverlay_GetPalette(st.theme);
    const ImGuiViewport* vp = ImGui::GetMainViewport();
    ImDrawList* dl = ImGui::GetForegroundDrawList();
    ImFont* font = ImGui::GetFont();
    const float s = ImGui::GetFontSize() / 16.0f;

    /* 1. Fast-forward pill (top-left, when gameplay is visible) */
    if (!overlay_open && st.hud.fast_forward_active) {
        char buf[32];
        std::snprintf(buf, sizeof(buf), ">> %.1fx", st.hud.fast_forward_speed);
        float fsz = 16.0f * s;
        ImVec2 ts = font->CalcTextSizeA(fsz, FLT_MAX, 0.0f, buf);
        ImVec2 p0(vp->WorkPos.x + 14.0f * s, vp->WorkPos.y + 14.0f * s);
        ImVec2 p1(p0.x + ts.x + 18.0f * s, p0.y + ts.y + 10.0f * s);
        dl->AddRectFilled(p0, p1, IM_COL32(16, 19, 25, 215), 8.0f * s);
        dl->AddRect(p0, p1, ImGui::ColorConvertFloat4ToU32(pal.warning), 8.0f * s, 0, 1.2f);
        dl->AddText(font, fsz, ImVec2(p0.x + 9.0f * s, p0.y + 5.0f * s),
                    ImGui::ColorConvertFloat4ToU32(pal.warning), buf);
    }

    /* 2. Performance HUD (top-right, when gameplay is visible) */
    if (!overlay_open && st.hud.hud_mode != GolemHudMode::Off) {
        char fbuf[64];
        std::snprintf(fbuf, sizeof(fbuf), "%.1f FPS  |  %.2f ms", st.hud.fps, st.hud.frame_time_ms);
        float fsz = 14.0f * s;
        ImVec2 ts = font->CalcTextSizeA(fsz, FLT_MAX, 0.0f, fbuf);
        float box_w = (st.hud.hud_mode == GolemHudMode::CompactGraph) ? std::max(176.0f * s, ts.x + 20.0f * s) : (ts.x + 20.0f * s);
        float box_h = (st.hud.hud_mode == GolemHudMode::CompactGraph) ? (ts.y + 42.0f * s) : (ts.y + 10.0f * s);
        ImVec2 p0(vp->WorkPos.x + vp->WorkSize.x - box_w - 14.0f * s, vp->WorkPos.y + 14.0f * s);
        ImVec2 p1(p0.x + box_w, p0.y + box_h);
        dl->AddRectFilled(p0, p1, IM_COL32(14, 17, 23, 210), 8.0f * s);
        dl->AddRect(p0, p1, ImGui::ColorConvertFloat4ToU32(pal.card_border), 8.0f * s);
        dl->AddText(font, fsz, ImVec2(p0.x + 10.0f * s, p0.y + 5.0f * s),
                    ImGui::ColorConvertFloat4ToU32(pal.accent_hover), fbuf);

        if (st.hud.hud_mode == GolemHudMode::CompactGraph) {
            float gx0 = p0.x + 10.0f * s;
            float gy0 = p0.y + ts.y + 10.0f * s;
            float gw = box_w - 20.0f * s;
            float gh = 24.0f * s;
            dl->AddRectFilled(ImVec2(gx0, gy0), ImVec2(gx0 + gw, gy0 + gh), IM_COL32(10, 12, 16, 180), 4.0f * s);
            float bar_w = gw / 60.0f;
            for (int i = 0; i < 60; i++) {
                int idx = (st.hud.frame_time_offset + 60 + i) % 120;
                float ms = st.hud.frame_times[idx];
                float frac = std::clamp(ms / 33.33f, 0.05f, 1.0f);
                float bx = gx0 + i * bar_w;
                float bh = gh * frac;
                ImU32 bcol = (ms > 22.0f) ? ImGui::ColorConvertFloat4ToU32(pal.warning)
                                          : ImGui::ColorConvertFloat4ToU32(pal.accent);
                dl->AddRectFilled(ImVec2(bx, gy0 + gh - bh), ImVec2(bx + std::max(1.0f, bar_w - 0.5f), gy0 + gh), bcol);
            }
        }
    }

    /* 3. Shader compilation banner (center-bottom, when gameplay is visible) */
    if (!overlay_open && st.hud.shader_compiling && st.hud.shader_total > 0) {
        int pct = std::clamp((st.hud.shader_done * 100) / st.hud.shader_total, 0, 100);
        char sbuf[64];
        std::snprintf(sbuf, sizeof(sbuf), "Preparing Vulkan pipelines... %d%% (%d/%d)",
                      pct, st.hud.shader_done, st.hud.shader_total);
        float fsz = 15.0f * s;
        ImVec2 ts = font->CalcTextSizeA(fsz, FLT_MAX, 0.0f, sbuf);
        float w = std::max(280.0f * s, ts.x + 30.0f * s);
        float h = ts.y + 22.0f * s;
        ImVec2 p0(vp->WorkPos.x + (vp->WorkSize.x - w) * 0.5f, vp->WorkPos.y + vp->WorkSize.y - h - 22.0f * s);
        ImVec2 p1(p0.x + w, p0.y + h);
        dl->AddRectFilled(p0, p1, IM_COL32(15, 18, 24, 225), 8.0f * s);
        dl->AddRect(p0, p1, ImGui::ColorConvertFloat4ToU32(pal.accent), 8.0f * s);
        dl->AddText(font, fsz, ImVec2(p0.x + 14.0f * s, p0.y + 6.0f * s), IM_COL32(238, 242, 248, 255), sbuf);
        dl->AddRectFilled(ImVec2(p0.x + 14.0f * s, p1.y - 8.0f * s),
                          ImVec2(p0.x + 14.0f * s + (w - 28.0f * s) * (pct / 100.0f), p1.y - 4.0f * s),
                          ImGui::ColorConvertFloat4ToU32(pal.accent), 2.0f * s);
    }

    /* 4. Toast stack (top-center) */
    float toast_y = vp->WorkPos.y + 18.0f * s;
    for (int i = (int)st.hud.toasts.size() - 1; i >= 0; i--) {
        const auto& t = st.hud.toasts[i];
        uint32_t age = now_ms - t.created_ms;
        if (age >= t.duration_ms) continue;
        float alpha = (t.duration_ms - age < 400) ? ((float)(t.duration_ms - age) / 400.0f) : 1.0f;
        float fsz = 15.0f * s;
        ImVec2 ts = font->CalcTextSizeA(fsz, FLT_MAX, 0.0f, t.text.c_str());
        float w = ts.x + 28.0f * s;
        float h = ts.y + 12.0f * s;
        ImVec2 p0(vp->WorkPos.x + (vp->WorkSize.x - w) * 0.5f, toast_y);
        ImVec2 p1(p0.x + w, p0.y + h);
        ImVec4 accent_col = (t.kind == 1) ? pal.success : (t.kind == 2 ? pal.warning : pal.accent);
        accent_col.w *= alpha;
        dl->AddRectFilled(p0, p1, IM_COL32(16, 19, 25, (int)(225 * alpha)), 8.0f * s);
        dl->AddRect(p0, p1, ImGui::ColorConvertFloat4ToU32(accent_col), 8.0f * s);
        dl->AddRectFilled(ImVec2(p0.x, p0.y + 4.0f * s), ImVec2(p0.x + 4.0f * s, p1.y - 4.0f * s),
                          ImGui::ColorConvertFloat4ToU32(accent_col), 2.0f * s);
        dl->AddText(font, fsz, ImVec2(p0.x + 14.0f * s, p0.y + 6.0f * s),
                    IM_COL32(242, 246, 252, (int)(255 * alpha)), t.text.c_str());
        toast_y += h + 8.0f * s;
    }
}

bool GolemOverlay_RenderThemeInspector(GolemOverlayState& st, bool* open) {
    if (open && !*open) return false;
    bool changed = false;
    const float s = ImGui::GetFontSize() / 16.0f;

    ImGui::SetNextWindowSize(ImVec2(340.0f * s, 390.0f * s), ImGuiCond_FirstUseEver);
    if (ImGui::Begin("Golem Theme Studio", open)) {
        auto& t = st.theme;
        if (ImGui::BeginCombo("Preset", GolemOverlay_ThemePresetName(t.preset))) {
            for (int i = 0; i < (int)GolemThemePreset::Count; i++) {
                auto p = (GolemThemePreset)i;
                if (ImGui::Selectable(GolemOverlay_ThemePresetName(p), t.preset == p)) {
                    t.preset = p;
                    t.use_custom_accent = false;
                    changed = true;
                }
            }
            ImGui::EndCombo();
        }
        if (ImGui::Checkbox("Custom Accent RGB", &t.use_custom_accent)) changed = true;
        if (t.use_custom_accent) {
            if (ImGui::ColorEdit3("Accent", t.custom_accent)) changed = true;
        }
        if (ImGui::SliderFloat("UI Scale", &t.ui_scale, 0.75f, 1.75f, "%.2fx")) changed = true;
        if (ImGui::SliderFloat("Corner Rounding", &t.rounding, 0.0f, 12.0f, "%.1f px")) changed = true;
        if (ImGui::SliderFloat("Density", &t.density, 0.80f, 1.25f, "%.2f")) changed = true;
        if (ImGui::SliderFloat("Panel Alpha", &t.panel_alpha, 0.70f, 1.0f, "%.2f")) changed = true;
        if (ImGui::SliderFloat("Backdrop Dim", &t.backdrop_dim, 0.0f, 0.85f, "%.2f")) changed = true;

        ImGui::Separator();
        if (ImGui::Button("Copy Theme Snippet")) {
            char clip[512];
            std::snprintf(clip, sizeof(clip),
                          "GolemThemeConfig{ preset=%d, custom_accent={%.2ff, %.2ff, %.2ff}, use_custom=%s, "
                          "ui_scale=%.2ff, rounding=%.1ff, density=%.2ff, panel_alpha=%.2ff, backdrop_dim=%.2ff }",
                          (int)t.preset, t.custom_accent[0], t.custom_accent[1], t.custom_accent[2],
                          t.use_custom_accent ? "true" : "false",
                          t.ui_scale, t.rounding, t.density, t.panel_alpha, t.backdrop_dim);
            SDL_SetClipboardText(clip);
            GolemOverlay_PushToast(st, "Copied Theme Config to clipboard", SDL_GetTicks(), 1);
        }
        ImGui::SameLine();
        if (ImGui::Button("Reset")) {
            float dpi = t.dpi_scale;
            t = GolemThemeConfig{};
            t.dpi_scale = dpi;
            changed = true;
        }
    }
    ImGui::End();
    return changed;
}
