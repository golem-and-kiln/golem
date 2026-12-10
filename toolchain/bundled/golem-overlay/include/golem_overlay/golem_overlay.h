#pragma once

#include "golem_overlay/golem_overlay_model.h"
#include "golem_overlay/golem_overlay_theme.h"

/* Initialize fonts/theme on the currently bound ImGuiContext. */
void GolemOverlay_InitContext(GolemFonts* out_fonts, const GolemThemeConfig& theme, void* sdl_window = nullptr);

/* Render the full F1 Settings window (either centered over a dimmed game viewport or docked to fill a pop-out OS window). */
unsigned GolemOverlay_RenderMain(GolemOverlayState& st, bool docked_fill_viewport, uint32_t now_ms);

/* Render the F12 Bug Report modal. Returns GOLEM_ACT_* flags (GOLEM_ACT_CLOSE_OVERLAY when saved/cancelled). */
unsigned GolemOverlay_RenderBugReportModal(GolemOverlayState& st, bool docked_fill_viewport);

/* Render in-game HUD overlays (toasts always; corner FPS/graph, >> FF badge, and shader bar when !overlay_open). */
void GolemOverlay_RenderHudOverlays(const GolemOverlayState& st, uint32_t now_ms, bool overlay_open = false);

/* Render the standalone Theme Studio inspector window for live visual tuning. Returns true if theme changed. */
bool GolemOverlay_RenderThemeInspector(GolemOverlayState& st, bool* open);

/* Push an auto-expiring toast notification onto st.hud.toasts. */
void GolemOverlay_PushToast(GolemOverlayState& st, const char* text, uint32_t now_ms, int kind = 0, uint32_t duration_ms = 2400);
