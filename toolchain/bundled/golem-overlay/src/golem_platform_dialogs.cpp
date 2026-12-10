#include "golem_overlay/golem_platform_dialogs.h"

#include <cstdio>
#include <cstring>
#include <cwchar>

#ifdef _WIN32
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <commdlg.h>
#include <shellapi.h>
#else
#include <cstdlib>
#endif

#ifdef _WIN32
static bool utf8_to_wide(const char* src, wchar_t* dst, int dst_cap) {
    if (!src || dst_cap <= 0) return false;
    int n = MultiByteToWideChar(CP_UTF8, 0, src, -1, dst, dst_cap);
    if (n == 0) n = MultiByteToWideChar(CP_ACP, 0, src, -1, dst, dst_cap);
    return n > 0;
}

static bool wide_to_utf8(const wchar_t* src, char* dst, size_t dst_cap) {
    if (!src || dst_cap == 0) return false;
    int n = WideCharToMultiByte(CP_UTF8, 0, src, -1, dst, (int)dst_cap, nullptr, nullptr);
    return n > 0;
}
#endif

bool GolemDialog_OpenFile(const char* title,
                          const char* filter_desc,
                          const char* filter_pattern,
                          char* out_path,
                          size_t out_cap) {
    if (!out_path || out_cap == 0) return false;
#ifdef _WIN32
    wchar_t wtitle[256] = L"Select File";
    if (title && title[0]) utf8_to_wide(title, wtitle, 256);

    wchar_t wdesc[128] = L"All Supported Files";
    wchar_t wpat[128] = L"*.*";
    if (filter_desc && filter_desc[0]) utf8_to_wide(filter_desc, wdesc, 128);
    if (filter_pattern && filter_pattern[0]) utf8_to_wide(filter_pattern, wpat, 128);

    wchar_t filter_buf[512] = {};
    size_t pos = 0;
    auto append_str = [&](const wchar_t* s) {
        size_t len = wcslen(s);
        if (pos + len + 1 < 512) {
            wmemcpy(filter_buf + pos, s, len);
            pos += len;
            filter_buf[pos++] = L'\0';
        }
    };
    append_str(wdesc);
    append_str(wpat);
    append_str(L"All Files (*.*)");
    append_str(L"*.*");
    filter_buf[pos] = L'\0';

    wchar_t wfile[1024] = {};
    if (out_path[0]) {
        utf8_to_wide(out_path, wfile, 1024);
    }

    OPENFILENAMEW ofn{};
    ofn.lStructSize = sizeof(ofn);
    ofn.hwndOwner = GetActiveWindow();
    ofn.lpstrFilter = filter_buf;
    ofn.nFilterIndex = 1;
    ofn.lpstrFile = wfile;
    ofn.nMaxFile = 1024;
    ofn.lpstrTitle = wtitle;
    ofn.Flags = OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR | OFN_EXPLORER;

    if (GetOpenFileNameW(&ofn)) {
        return wide_to_utf8(wfile, out_path, out_cap);
    }
    return false;
#else
    (void)title;
    (void)filter_desc;
    (void)filter_pattern;
    return false;
#endif
}

bool GolemDialog_OpenFolder(const char* folder_path) {
    if (!folder_path || !folder_path[0]) return false;
#ifdef _WIN32
    wchar_t wpath[1024] = {};
    if (!utf8_to_wide(folder_path, wpath, 1024)) return false;
    HINSTANCE res = ShellExecuteW(nullptr, L"open", wpath, nullptr, nullptr, SW_SHOWNORMAL);
    return reinterpret_cast<intptr_t>(res) > 32;
#else
    std::string cmd = "xdg-open \"";
    cmd += folder_path;
    cmd += "\" >/dev/null 2>&1 &";
    return std::system(cmd.c_str()) == 0;
#endif
}
