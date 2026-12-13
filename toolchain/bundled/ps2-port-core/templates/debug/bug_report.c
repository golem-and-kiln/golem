/* Universal in-game F12 Bug Report packager & session exporter (port/debug/bug_report.c).
   Collects screenshot, compact last-20s WAV, state/event JSON, settings.json, optional
   savestate (.sav), system info and the player's note into a single clean .zip
   inside <data_dir>/reports/ (zero copyrighted disc assets). */
#include <stddef.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

#ifdef _WIN32
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <objbase.h>
#include <shlobj.h>
#include <shobjidl.h>
#else
#include <dirent.h>
#include <errno.h>
#include <sys/stat.h>
#include <unistd.h>
#endif

#include "port/debug.h"
#include "port/platform.h"
#include "port/savestate.h"
#include "port/settings.h"

#ifndef PORT_GAME_SLUG
#define PORT_GAME_SLUG "ps2_port"
#endif
#define MAX_SESSION_REPORTS 64
#define ZIP_IO_CHUNK 65536u

typedef struct {
    char name[128];
    uint32_t crc32;
    uint32_t size;
    uint32_t local_offset;
    uint16_t dos_time;
    uint16_t dos_date;
} ZipEntry;

static struct {
    int active;
    char dir[1200];
    char stem[128];
    char shot_path[1280];
    char audio_path[1280];
    char state_path[1280];
    char sav_path[1280];
    int has_audio;
    int has_state;
    uint64_t vblank;
    time_t timestamp;
} staging;

static char session_zips[MAX_SESSION_REPORTS][1280];
static int session_count;

/* ---- Portable UTF-8 filesystem helpers -------------------------------------------------------- */
#ifdef _WIN32
static int utf8_to_wide(const char *s, wchar_t *out, int cap) {
    if (!s || cap <= 0) {
        return 0;
    }
    int n = MultiByteToWideChar(CP_UTF8, 0, s, -1, out, cap);
    if (n == 0) {
        n = MultiByteToWideChar(CP_ACP, 0, s, -1, out, cap);
    }
    return n > 0;
}

static FILE *fopen_utf8(const char *path, const char *mode) {
    wchar_t wp[1280], wm[16];
    if (!utf8_to_wide(path, wp, (int)(sizeof(wp) / sizeof(wp[0]))) ||
        !utf8_to_wide(mode, wm, (int)(sizeof(wm) / sizeof(wm[0])))) {
        return fopen(path, mode);
    }
    return _wfopen(wp, wm);
}

static void make_dir_one(const char *path) {
    wchar_t wp[1280];
    if (utf8_to_wide(path, wp, (int)(sizeof(wp) / sizeof(wp[0])))) {
        CreateDirectoryW(wp, NULL);
    }
}

static void remove_file_utf8(const char *path) {
    wchar_t wp[1280];
    if (utf8_to_wide(path, wp, (int)(sizeof(wp) / sizeof(wp[0])))) {
        DeleteFileW(wp);
    }
}

static uint64_t file_size_utf8(const char *path) {
    wchar_t wp[1280];
    WIN32_FILE_ATTRIBUTE_DATA fad;
    if (!path || !path[0] || !utf8_to_wide(path, wp, (int)(sizeof(wp) / sizeof(wp[0])))) {
        return 0;
    }
    if (!GetFileAttributesExW(wp, GetFileExInfoStandard, &fad)) {
        return 0;
    }
    if (fad.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) {
        return 0;
    }
    return ((uint64_t)fad.nFileSizeHigh << 32) | (uint64_t)fad.nFileSizeLow;
}

static int file_nonempty(const char *path) {
    return file_size_utf8(path) > 0;
}

static void remove_dir_recursive(const char *dir) {
    wchar_t wpat[1280], wdir[1280], wchild[1280];
    WIN32_FIND_DATAW fd;
    HANDLE h;
    char pat[1280];

    if (!dir || !dir[0]) {
        return;
    }
    snprintf(pat, sizeof(pat), "%s\\*", dir);
    if (!utf8_to_wide(pat, wpat, (int)(sizeof(wpat) / sizeof(wpat[0]))) ||
        !utf8_to_wide(dir, wdir, (int)(sizeof(wdir) / sizeof(wdir[0])))) {
        return;
    }
    h = FindFirstFileW(wpat, &fd);
    if (h != INVALID_HANDLE_VALUE) {
        do {
            if (wcscmp(fd.cFileName, L".") == 0 || wcscmp(fd.cFileName, L"..") == 0) {
                continue;
            }
            _snwprintf(wchild, sizeof(wchild) / sizeof(wchild[0]), L"%ls\\%ls", wdir, fd.cFileName);
            wchild[sizeof(wchild) / sizeof(wchild[0]) - 1] = L'\0';
            if (!(fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)) {
                DeleteFileW(wchild);
            }
        } while (FindNextFileW(h, &fd));
        FindClose(h);
    }
    RemoveDirectoryW(wdir);
}
#else
static FILE *fopen_utf8(const char *path, const char *mode) {
    return fopen(path, mode);
}

static void make_dir_one(const char *path) {
    mkdir(path, 0755);
}

static void remove_file_utf8(const char *path) {
    if (path && path[0]) {
        unlink(path);
    }
}

static uint64_t file_size_utf8(const char *path) {
    struct stat st;
    if (!path || !path[0]) {
        return 0;
    }
    if (stat(path, &st) != 0 || !S_ISREG(st.st_mode) || st.st_size <= 0) {
        return 0;
    }
    return (uint64_t)st.st_size;
}

static int file_nonempty(const char *path) {
    return file_size_utf8(path) > 0;
}

static void remove_dir_recursive(const char *dir) {
    DIR *d;
    struct dirent *ent;
    char child[1280];

    if (!dir || !dir[0]) {
        return;
    }
    d = opendir(dir);
    if (d != NULL) {
        while ((ent = readdir(d)) != NULL) {
            if (strcmp(ent->d_name, ".") == 0 || strcmp(ent->d_name, "..") == 0) {
                continue;
            }
            snprintf(child, sizeof(child), "%s/%s", dir, ent->d_name);
            unlink(child);
        }
        closedir(d);
    }
    rmdir(dir);
}
#endif

static const char *path_basename(const char *path) {
    const char *s1 = strrchr(path, '/');
    const char *s2 = strrchr(path, '\\');
    const char *s = s1 > s2 ? s1 : s2;
    return s ? s + 1 : path;
}

/* ---- Standard IEEE 802.3 CRC32 & Minimal PKZIP STORE Writer ----------------------------------- */
static uint32_t crc32_update(uint32_t crc, const void *data, size_t len) {
    static uint32_t table[256];
    static int init = 0;
    const uint8_t *p = (const uint8_t *)data;

    if (!init) {
        for (uint32_t i = 0; i < 256; i++) {
            uint32_t c = i;
            for (int k = 0; k < 8; k++) {
                c = (c & 1u) ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            }
            table[i] = c;
        }
        init = 1;
    }
    crc = ~crc;
    for (size_t i = 0; i < len; i++) {
        crc = table[(crc ^ p[i]) & 0xFFu] ^ (crc >> 8);
    }
    return ~crc;
}

static void put_u16(uint8_t *dst, uint16_t v) {
    dst[0] = (uint8_t)(v & 0xFFu);
    dst[1] = (uint8_t)((v >> 8) & 0xFFu);
}

static void put_u32(uint8_t *dst, uint32_t v) {
    dst[0] = (uint8_t)(v & 0xFFu);
    dst[1] = (uint8_t)((v >> 8) & 0xFFu);
    dst[2] = (uint8_t)((v >> 16) & 0xFFu);
    dst[3] = (uint8_t)((v >> 24) & 0xFFu);
}

static void dos_datetime(time_t t, uint16_t *out_time, uint16_t *out_date) {
    struct tm *lt = localtime(&t);
    int yr;
    if (!lt) {
        *out_time = 0;
        *out_date = (uint16_t)((1980 - 1980) << 9 | (1 << 5) | 1);
        return;
    }
    yr = lt->tm_year + 1900;
    if (yr < 1980) {
        yr = 1980;
    }
    *out_time = (uint16_t)(((lt->tm_hour & 0x1F) << 11) | ((lt->tm_min & 0x3F) << 5) | ((lt->tm_sec / 2) & 0x1F));
    *out_date = (uint16_t)((((yr - 1980) & 0x7F) << 9) | (((lt->tm_mon + 1) & 0x0F) << 5) | (lt->tm_mday & 0x1F));
}

static int zip_add_memory(FILE *zf, ZipEntry *entries, int *count, int max_entries, const char *name,
                          const void *data, size_t size, uint16_t dos_time, uint16_t dos_date) {
    uint8_t hdr[30];
    uint16_t name_len = (uint16_t)strlen(name);
    long offset = ftell(zf);
    uint32_t crc;

    if (*count >= max_entries || offset < 0 || size > 0xFFFFFFFFu) {
        return 0;
    }
    crc = crc32_update(0, data, size);
    memset(hdr, 0, sizeof(hdr));
    put_u32(hdr + 0, 0x04034B50u);
    put_u16(hdr + 4, 20);
    put_u16(hdr + 6, 0x0800u); /* UTF-8 filename flag */
    put_u16(hdr + 8, 0);       /* STORE */
    put_u16(hdr + 10, dos_time);
    put_u16(hdr + 12, dos_date);
    put_u32(hdr + 14, crc);
    put_u32(hdr + 18, (uint32_t)size);
    put_u32(hdr + 22, (uint32_t)size);
    put_u16(hdr + 26, name_len);
    put_u16(hdr + 28, 0);

    if (fwrite(hdr, sizeof(hdr), 1, zf) != 1 || fwrite(name, name_len, 1, zf) != 1) {
        return 0;
    }
    if (size > 0 && fwrite(data, size, 1, zf) != 1) {
        return 0;
    }

    ZipEntry *e = &entries[*count];
    snprintf(e->name, sizeof(e->name), "%s", name);
    e->crc32 = crc;
    e->size = (uint32_t)size;
    e->local_offset = (uint32_t)offset;
    e->dos_time = dos_time;
    e->dos_date = dos_date;
    (*count)++;
    return 1;
}

static int zip_add_file(FILE *zf, ZipEntry *entries, int *count, int max_entries, const char *arc_name,
                        const char *src_path, uint16_t dos_time, uint16_t dos_date) {
    FILE *sf;
    uint8_t *buf;
    uint8_t hdr[30];
    uint16_t name_len = (uint16_t)strlen(arc_name);
    long offset = ftell(zf);
    uint64_t total = 0;
    uint32_t crc = 0;
    int ok = 1;

    if (*count >= max_entries || offset < 0) {
        return 0;
    }
    sf = fopen_utf8(src_path, "rb");
    if (!sf) {
        return 0;
    }
    buf = (uint8_t *)malloc(ZIP_IO_CHUNK);
    if (!buf) {
        fclose(sf);
        return 0;
    }

    memset(hdr, 0, sizeof(hdr));
    put_u32(hdr + 0, 0x04034B50u);
    put_u16(hdr + 4, 20);
    put_u16(hdr + 6, 0x0800u); /* UTF-8 */
    put_u16(hdr + 8, 0);       /* STORE */
    put_u16(hdr + 10, dos_time);
    put_u16(hdr + 12, dos_date);
    put_u16(hdr + 26, name_len);

    if (fwrite(hdr, sizeof(hdr), 1, zf) != 1 || fwrite(arc_name, name_len, 1, zf) != 1) {
        ok = 0;
    }
    while (ok) {
        size_t n = fread(buf, 1, ZIP_IO_CHUNK, sf);
        if (n == 0) {
            if (ferror(sf)) {
                ok = 0;
            }
            break;
        }
        crc = crc32_update(crc, buf, n);
        total += n;
        if (total > 0xFFFFFFFFull || fwrite(buf, 1, n, zf) != n) {
            ok = 0;
            break;
        }
    }
    free(buf);
    fclose(sf);
    if (!ok) {
        return 0;
    }

    long end_pos = ftell(zf);
    if (end_pos < 0) {
        return 0;
    }
    put_u32(hdr + 14, crc);
    put_u32(hdr + 18, (uint32_t)total);
    put_u32(hdr + 22, (uint32_t)total);
    if (fseek(zf, offset + 14, SEEK_SET) != 0 || fwrite(hdr + 14, 12, 1, zf) != 1 ||
        fseek(zf, end_pos, SEEK_SET) != 0) {
        return 0;
    }

    ZipEntry *e = &entries[*count];
    snprintf(e->name, sizeof(e->name), "%s", arc_name);
    e->crc32 = crc;
    e->size = (uint32_t)total;
    e->local_offset = (uint32_t)offset;
    e->dos_time = dos_time;
    e->dos_date = dos_date;
    (*count)++;
    return 1;
}

static int zip_finalize(FILE *zf, const ZipEntry *entries, int count) {
    long cd_start = ftell(zf);
    long cd_end;
    uint8_t cd[46];
    uint8_t eocd[22];

    if (cd_start < 0) {
        return 0;
    }
    for (int i = 0; i < count; i++) {
        const ZipEntry *e = &entries[i];
        uint16_t name_len = (uint16_t)strlen(e->name);
        memset(cd, 0, sizeof(cd));
        put_u32(cd + 0, 0x02014B50u);
        put_u16(cd + 4, 20);
        put_u16(cd + 6, 20);
        put_u16(cd + 8, 0x0800u);
        put_u16(cd + 10, 0);
        put_u16(cd + 12, e->dos_time);
        put_u16(cd + 14, e->dos_date);
        put_u32(cd + 16, e->crc32);
        put_u32(cd + 20, e->size);
        put_u32(cd + 24, e->size);
        put_u16(cd + 28, name_len);
        put_u32(cd + 42, e->local_offset);
        if (fwrite(cd, sizeof(cd), 1, zf) != 1 || fwrite(e->name, name_len, 1, zf) != 1) {
            return 0;
        }
    }
    cd_end = ftell(zf);
    if (cd_end < 0 || cd_end < cd_start) {
        return 0;
    }

    memset(eocd, 0, sizeof(eocd));
    put_u32(eocd + 0, 0x06054B50u);
    put_u16(eocd + 8, (uint16_t)count);
    put_u16(eocd + 10, (uint16_t)count);
    put_u32(eocd + 12, (uint32_t)(cd_end - cd_start));
    put_u32(eocd + 16, (uint32_t)cd_start);
    return fwrite(eocd, sizeof(eocd), 1, zf) == 1;
}

/* ---- Public Bug Report API -------------------------------------------------------------------- */
const char *port_bug_report_folder(void) {
    static char folder[1100];

    if (folder[0] == 0) {
        snprintf(folder, sizeof(folder), "%s/reports", port_data_dir());
    }
    make_dir_one(port_data_dir());
    make_dir_one(folder);
    return folder;
}

static void make_5digit_code(char out[6], uint64_t seed) {
    uint64_t x = seed ? seed : 0x9E3779B97F4A7C15ULL;

    x += 0x9E3779B97F4A7C15ULL;
    x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9ULL;
    x = (x ^ (x >> 27)) * 0x94D049BB133111EBULL;
    x ^= x >> 31;
    snprintf(out, 6, "%05u", (unsigned)(x % 100000u));
}

void port_bug_report_begin(char *out_shot_path, size_t shot_path_size) {
    time_t now = time(NULL);
    uint64_t vblank = port_vblank_count();
    char code[6];
    char probe_zip[1280];
    uint64_t seed;
    int attempt;

    if (staging.active) {
        port_bug_report_cancel();
    }
    memset(&staging, 0, sizeof(staging));
    staging.active = 1;
    staging.vblank = vblank;
    staging.timestamp = now;

    const char *reports = port_bug_report_folder();
    seed = ((uint64_t)now * 0x9E3779B97F4A7C15ULL) ^ (vblank * 0xBF58476D1CE4E5B9ULL) ^
           ((uint64_t)clock() << 32) ^ (uint64_t)(uintptr_t)&staging;
    for (attempt = 0; attempt < 32; attempt++) {
        make_5digit_code(code, seed + (uint64_t)attempt * 0x517CC1B727220A95ULL);
        snprintf(probe_zip, sizeof(probe_zip), "%s/golem_br-" PORT_GAME_SLUG "-%s.zip", reports, code);
        if (!file_nonempty(probe_zip)) {
            break;
        }
    }
    snprintf(staging.stem, sizeof(staging.stem), "golem_br-" PORT_GAME_SLUG "-%s", code);
    snprintf(staging.dir, sizeof(staging.dir), "%s/.staging_%s", reports, code);
    make_dir_one(staging.dir);

    snprintf(staging.shot_path, sizeof(staging.shot_path), "%s/screenshot.jpg", staging.dir);
    snprintf(staging.audio_path, sizeof(staging.audio_path), "%s/audio_last20s.wav", staging.dir);
    snprintf(staging.state_path, sizeof(staging.state_path), "%s/state.json", staging.dir);
    snprintf(staging.sav_path, sizeof(staging.sav_path), "%s/state.sav", staging.dir);

    staging.has_audio = port_debug_write_audio_tail_compact_to(staging.audio_path, 20);
    staging.has_state = port_debug_write_state_dump_to(staging.state_path);

    if (port_mpeg_state_busy() == NULL) {
        port_state_request_save_file(staging.sav_path);
    }

    if (out_shot_path && shot_path_size > 0) {
        snprintf(out_shot_path, shot_path_size, "%s", staging.shot_path);
    }
}

int port_bug_report_has_sav(void) {
    return staging.active && file_nonempty(staging.sav_path);
}

int port_bug_report_has_audio(void) {
    return staging.active && staging.has_audio && file_nonempty(staging.audio_path);
}

int port_bug_report_has_state(void) {
    return staging.active && staging.has_state && file_nonempty(staging.state_path);
}

uint64_t port_bug_report_shot_bytes(void) {
    return staging.active ? file_size_utf8(staging.shot_path) : 0;
}

uint64_t port_bug_report_audio_bytes(void) {
    return (staging.active && staging.has_audio) ? file_size_utf8(staging.audio_path) : 0;
}

uint64_t port_bug_report_state_bytes(void) {
    return (staging.active && staging.has_state) ? file_size_utf8(staging.state_path) : 0;
}

uint64_t port_bug_report_sav_bytes(void) {
    return staging.active ? file_size_utf8(staging.sav_path) : 0;
}

uint64_t port_bug_report_base_bytes(void) {
    return file_size_utf8(port_settings_path()) + 2048ULL;
}

int port_bug_report_save(const char *user_note, const char *system_info, int inc_shot, int inc_audio,
                         int inc_state, int inc_sav, char *out_zip, size_t out_zip_size) {
    char zip_path[1280];
    char header[512];
    char when_iso[64] = "unknown";
    struct tm *lt;
    FILE *zf;
    ZipEntry entries[16];
    int entry_count = 0;
    uint16_t dos_t = 0, dos_d = 0;
    int ok = 1;

    if (!staging.active) {
        return 0;
    }

    lt = localtime(&staging.timestamp);
    if (lt) {
        strftime(when_iso, sizeof(when_iso), "%Y-%m-%d %H:%M:%S", lt);
    }
    dos_datetime(staging.timestamp, &dos_t, &dos_d);

    snprintf(zip_path, sizeof(zip_path), "%s/%s.zip", port_bug_report_folder(), staging.stem);
    zf = fopen_utf8(zip_path, "wb");
    if (!zf) {
        port_debug_set_message("Bug report: failed to create %s", zip_path);
        return 0;
    }

    /* 1. note.txt (user note + context header) */
    {
        const char *note = (user_note && user_note[0]) ? user_note : "(no note entered)";
        size_t hdr_len = (size_t)snprintf(header, sizeof(header),
                                          "Report ID: %s\nTimestamp: %s\nVBlank: %llu\n\n--- Player Note ---\n",
                                          staging.stem, when_iso, (unsigned long long)staging.vblank);
        size_t note_len = strlen(note);
        size_t total = hdr_len + note_len + 1;
        char *combined = (char *)malloc(total + 1);
        if (combined) {
            memcpy(combined, header, hdr_len);
            memcpy(combined + hdr_len, note, note_len);
            combined[hdr_len + note_len] = '\n';
            ok &= zip_add_memory(zf, entries, &entry_count, 16, "note.txt", combined, hdr_len + note_len + 1,
                                 dos_t, dos_d);
            free(combined);
        } else {
            ok = 0;
        }
    }

    /* 2. system.txt */
    if (ok && system_info && system_info[0]) {
        ok &= zip_add_memory(zf, entries, &entry_count, 16, "system.txt", system_info, strlen(system_info), dos_t,
                             dos_d);
    }

    /* 3. settings.json (from user data dir, zero disc content) */
    if (ok && file_nonempty(port_settings_path())) {
        ok &= zip_add_file(zf, entries, &entry_count, 16, "settings.json", port_settings_path(), dos_t, dos_d);
    }

    /* 4. Optional captured diagnostic files */
    if (ok && inc_shot && file_nonempty(staging.shot_path)) {
        ok &= zip_add_file(zf, entries, &entry_count, 16, "screenshot.jpg", staging.shot_path, dos_t, dos_d);
    }
    if (ok && inc_state && file_nonempty(staging.state_path)) {
        ok &= zip_add_file(zf, entries, &entry_count, 16, "state.json", staging.state_path, dos_t, dos_d);
    }
    if (ok && inc_audio && file_nonempty(staging.audio_path)) {
        ok &= zip_add_file(zf, entries, &entry_count, 16, "audio_last20s.wav", staging.audio_path, dos_t, dos_d);
    }
    if (ok && inc_sav && file_nonempty(staging.sav_path)) {
        ok &= zip_add_file(zf, entries, &entry_count, 16, "state.sav", staging.sav_path, dos_t, dos_d);
    }

    if (ok) {
        ok &= zip_finalize(zf, entries, entry_count);
    }
    if (fclose(zf) != 0) {
        ok = 0;
    }

    if (!ok) {
        remove_file_utf8(zip_path);
        port_debug_set_message("Bug report: failed while writing %s", zip_path);
        return 0;
    }

    if (session_count < MAX_SESSION_REPORTS) {
        snprintf(session_zips[session_count], sizeof(session_zips[session_count]), "%s", zip_path);
        session_count++;
    }
    if (out_zip && out_zip_size > 0) {
        snprintf(out_zip, out_zip_size, "%s", zip_path);
    }
    {
        uint64_t zip_bytes = file_size_utf8(zip_path);
        if (zip_bytes >= 1048576ULL) {
            double mb = (double)zip_bytes / 1048576.0;
            port_event("bug report saved: %s (%d files, %.2f MB)", path_basename(zip_path), entry_count, mb);
            port_debug_set_message("Bug report saved: %s (%.2f MB)", zip_path, mb);
        } else {
            uint64_t kb = (zip_bytes + 512ULL) / 1024ULL;
            if (kb == 0 && zip_bytes > 0) kb = 1;
            port_event("bug report saved: %s (%d files, %llu KB)", path_basename(zip_path), entry_count,
                       (unsigned long long)kb);
            port_debug_set_message("Bug report saved: %s (%llu KB)", zip_path, (unsigned long long)kb);
        }
    }

    remove_dir_recursive(staging.dir);
    memset(&staging, 0, sizeof(staging));
    return 1;
}

void port_bug_report_cancel(void) {
    if (!staging.active) {
        return;
    }
    remove_dir_recursive(staging.dir);
    memset(&staging, 0, sizeof(staging));
}

int port_bug_report_session_count(void) {
    return session_count;
}

int port_bug_report_default_export_folder(char *out_dir, size_t out_dir_size) {
    if (!out_dir || out_dir_size == 0) {
        return 0;
    }
#ifdef _WIN32
    PWSTR wpath = NULL;
    HRESULT hr = SHGetKnownFolderPath(&FOLDERID_Downloads, 0, NULL, &wpath);
    if (SUCCEEDED(hr) && wpath) {
        int n = WideCharToMultiByte(CP_UTF8, 0, wpath, -1, out_dir, (int)out_dir_size, NULL, NULL);
        CoTaskMemFree(wpath);
        if (n > 0) {
            return 1;
        }
    } else if (wpath) {
        CoTaskMemFree(wpath);
    }
    {
        const char *prof = getenv("USERPROFILE");
        if (prof && prof[0]) {
            snprintf(out_dir, out_dir_size, "%s\\Downloads", prof);
            return 1;
        }
    }
#else
    {
        const char *home = getenv("HOME");
        if (home && home[0]) {
            snprintf(out_dir, out_dir_size, "%s/Downloads", home);
            return 1;
        }
    }
#endif
    snprintf(out_dir, out_dir_size, "%s", port_bug_report_folder());
    return 1;
}

int port_bug_report_pick_export_folder(char *out_dir, size_t out_dir_size) {
    char def_dir[1200];

    if (!out_dir || out_dir_size == 0) {
        return 0;
    }
    port_bug_report_default_export_folder(def_dir, sizeof(def_dir));

#ifdef _WIN32
    {
        HRESULT hr_co = CoInitializeEx(NULL, COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE);
        IFileOpenDialog *pfd = NULL;
        int picked = 0;

        HRESULT hr = CoCreateInstance(&CLSID_FileOpenDialog, NULL, CLSCTX_INPROC_SERVER, &IID_IFileOpenDialog,
                                      (void **)&pfd);
        if (SUCCEEDED(hr) && pfd) {
            DWORD opts = 0;
            wchar_t wdef[1200];
            IShellItem *def_item = NULL;

            pfd->lpVtbl->GetOptions(pfd, &opts);
            pfd->lpVtbl->SetOptions(pfd, opts | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST);
            pfd->lpVtbl->SetTitle(pfd, L"Choose Export Folder for Bug Reports");

            if (utf8_to_wide(def_dir, wdef, (int)(sizeof(wdef) / sizeof(wdef[0])))) {
                if (SUCCEEDED(SHCreateItemFromParsingName(wdef, NULL, &IID_IShellItem, (void **)&def_item)) &&
                    def_item) {
                    pfd->lpVtbl->SetFolder(pfd, def_item);
                    def_item->lpVtbl->Release(def_item);
                }
            }

            hr = pfd->lpVtbl->Show(pfd, NULL);
            if (SUCCEEDED(hr)) {
                IShellItem *res = NULL;
                if (SUCCEEDED(pfd->lpVtbl->GetResult(pfd, &res)) && res) {
                    PWSTR wsel = NULL;
                    if (SUCCEEDED(res->lpVtbl->GetDisplayName(res, SIGDN_FILESYSPATH, &wsel)) && wsel) {
                        int n = WideCharToMultiByte(CP_UTF8, 0, wsel, -1, out_dir, (int)out_dir_size, NULL, NULL);
                        if (n > 0) {
                            picked = 1;
                        }
                        CoTaskMemFree(wsel);
                    }
                    res->lpVtbl->Release(res);
                }
            }
            pfd->lpVtbl->Release(pfd);
        } else {
            BROWSEINFOW bi;
            PIDLIST_ABSOLUTE pidl;
            memset(&bi, 0, sizeof(bi));
            bi.lpszTitle = L"Choose Export Folder for Bug Reports";
            bi.ulFlags = BIF_RETURNONLYFSDIRS | BIF_NEWDIALOGSTYLE | BIF_USENEWUI;
            pidl = SHBrowseForFolderW(&bi);
            if (pidl) {
                wchar_t wsel[MAX_PATH];
                if (SHGetPathFromIDListW(pidl, wsel)) {
                    int n = WideCharToMultiByte(CP_UTF8, 0, wsel, -1, out_dir, (int)out_dir_size, NULL, NULL);
                    if (n > 0) {
                        picked = 1;
                    }
                }
                CoTaskMemFree(pidl);
            }
        }
        if (hr_co == S_OK || hr_co == S_FALSE) {
            CoUninitialize();
        }
        return picked;
    }
#else
    snprintf(out_dir, out_dir_size, "%s", def_dir);
    return 1;
#endif
}

static int copy_file_utf8(const char *src, const char *dst) {
    FILE *in = fopen_utf8(src, "rb");
    FILE *out;
    uint8_t *buf;
    int ok = 1;

    if (!in) {
        return 0;
    }
    out = fopen_utf8(dst, "wb");
    if (!out) {
        fclose(in);
        return 0;
    }
    buf = (uint8_t *)malloc(ZIP_IO_CHUNK);
    if (!buf) {
        fclose(out);
        fclose(in);
        return 0;
    }
    for (;;) {
        size_t n = fread(buf, 1, ZIP_IO_CHUNK, in);
        if (n == 0) {
            if (ferror(in)) {
                ok = 0;
            }
            break;
        }
        if (fwrite(buf, 1, n, out) != n) {
            ok = 0;
            break;
        }
    }
    free(buf);
    if (fclose(out) != 0) {
        ok = 0;
    }
    fclose(in);
    return ok;
}

int port_bug_report_export_session(const char *dest_dir, char *out_summary, size_t summary_size) {
    int copied = 0;
    int failed = 0;

    if (!dest_dir || !dest_dir[0] || session_count <= 0) {
        if (out_summary && summary_size > 0) {
            snprintf(out_summary, summary_size, "No bug reports to export.");
        }
        return 0;
    }
    make_dir_one(dest_dir);

    for (int i = 0; i < session_count; i++) {
        char dst[1280];
        const char *base = path_basename(session_zips[i]);
        snprintf(dst, sizeof(dst), "%s/%s", dest_dir, base);
        if (copy_file_utf8(session_zips[i], dst)) {
            copied++;
        } else {
            failed++;
        }
    }

    if (out_summary && summary_size > 0) {
        if (failed == 0) {
            snprintf(out_summary, summary_size, "Exported %d report(s) to %s", copied, dest_dir);
        } else {
            snprintf(out_summary, summary_size, "Exported %d report(s) (%d failed) to %s", copied, failed, dest_dir);
        }
    }
    port_debug_set_message("Bug reports: exported %d of %d to %s", copied, session_count, dest_dir);
    return copied > 0 && failed == 0;
}
