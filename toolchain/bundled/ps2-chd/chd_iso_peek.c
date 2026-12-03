#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "libchdr/chd.h"

typedef struct {
    chd_file *chd;
    uint32_t hunkbytes;
    uint32_t unitbytes;
    uint32_t frames_per_hunk;
    uint32_t user_offset;
    uint64_t total_frames;
    char track_type[64];
    uint8_t *hunk_buf;
    uint32_t cached_hunk;
    int has_cached;
} ChdIsoCtx;

static uint32_t read_u32_le(const uint8_t *p) {
    return (uint32_t)p[0] |
           ((uint32_t)p[1] << 8) |
           ((uint32_t)p[2] << 16) |
           ((uint32_t)p[3] << 24);
}

static int parse_int_field(const char *meta, const char *key, uint64_t *out) {
    const char *p = strstr(meta, key);
    if (!p) return 0;
    p += strlen(key);
    char *end = NULL;
    unsigned long long val = strtoull(p, &end, 10);
    if (end == p) return 0;
    *out = (uint64_t)val;
    return 1;
}

static int parse_str_field(const char *meta, const char *key, char *out, size_t out_sz) {
    const char *p = strstr(meta, key);
    if (!p) return 0;
    p += strlen(key);
    size_t i = 0;
    while (p[i] && p[i] != ' ' && p[i] != '\t' && p[i] != '\r' && p[i] != '\n' && i + 1 < out_sz) {
        out[i] = p[i];
        i++;
    }
    out[i] = '\0';
    return i > 0;
}

static int check_pvd_magic(const uint8_t *sector, uint32_t unitbytes, uint32_t offset) {
    if (offset + 2048u > unitbytes) return 0;
    return sector[offset + 0] == 0x01 &&
           memcmp(sector + offset + 1, "CD001", 5) == 0 &&
           sector[offset + 6] == 0x01;
}

static int read_sector(ChdIsoCtx *ctx, uint64_t lba, uint8_t *out_2048) {
    if (lba >= ctx->total_frames) return 0;
    uint32_t hunk_idx = (uint32_t)(lba / ctx->frames_per_hunk);
    uint32_t frame_in_hunk = (uint32_t)(lba % ctx->frames_per_hunk);
    if (!ctx->has_cached || ctx->cached_hunk != hunk_idx) {
        chd_error err = chd_read(ctx->chd, hunk_idx, ctx->hunk_buf);
        if (err != CHDERR_NONE) return 0;
        ctx->cached_hunk = hunk_idx;
        ctx->has_cached = 1;
    }
    const uint8_t *src = ctx->hunk_buf + (size_t)frame_in_hunk * ctx->unitbytes + ctx->user_offset;
    memcpy(out_2048, src, 2048u);
    return 1;
}

static int open_chd_iso(const char *path, ChdIsoCtx *ctx, uint8_t *pvd_out) {
    memset(ctx, 0, sizeof(*ctx));
    chd_error err = chd_open(path, CHD_OPEN_READ, NULL, &ctx->chd);
    if (err != CHDERR_NONE || !ctx->chd) {
        fprintf(stderr, "[chd_iso_peek] ERROR opening '%s': %s\n", path, chd_error_string(err));
        return 0;
    }
    chd_set_cache_budget(ctx->chd, 8u * 1024u * 1024u);
    const chd_header *hdr = chd_get_header(ctx->chd);
    if (!hdr || hdr->hunkbytes == 0 || hdr->unitbytes == 0 || (hdr->hunkbytes % hdr->unitbytes) != 0) {
        fprintf(stderr, "[chd_iso_peek] ERROR invalid CHD geometry\n");
        chd_close(ctx->chd);
        return 0;
    }
    ctx->hunkbytes = hdr->hunkbytes;
    ctx->unitbytes = hdr->unitbytes;
    ctx->frames_per_hunk = hdr->hunkbytes / hdr->unitbytes;

    char meta[512];
    uint32_t meta_len = 0, meta_tag = 0;
    uint8_t meta_flags = 0;
    if (chd_get_metadata(ctx->chd, CDROM_TRACK_METADATA2_TAG, 0, meta, sizeof(meta) - 1, &meta_len, &meta_tag, &meta_flags) == CHDERR_NONE ||
        chd_get_metadata(ctx->chd, CDROM_TRACK_METADATA_TAG, 0, meta, sizeof(meta) - 1, &meta_len, &meta_tag, &meta_flags) == CHDERR_NONE) {
        if (meta_len >= sizeof(meta)) meta_len = sizeof(meta) - 1;
        meta[meta_len] = '\0';
        if (!parse_str_field(meta, "TYPE:", ctx->track_type, sizeof(ctx->track_type))) {
            snprintf(ctx->track_type, sizeof(ctx->track_type), "UNKNOWN");
        }
        if (!parse_int_field(meta, "FRAMES:", &ctx->total_frames) || ctx->total_frames == 0) {
            fprintf(stderr, "[chd_iso_peek] ERROR missing FRAMES in metadata\n");
            chd_close(ctx->chd);
            return 0;
        }
        if (strcmp(ctx->track_type, "MODE1_RAW") == 0) ctx->user_offset = 16;
        else if (strcmp(ctx->track_type, "MODE2_RAW") == 0) ctx->user_offset = 24;
        else ctx->user_offset = 0;
    } else if (ctx->unitbytes == 2048) {
        snprintf(ctx->track_type, sizeof(ctx->track_type), "DVD");
        ctx->total_frames = hdr->logicalbytes / 2048u;
        ctx->user_offset = 0;
    } else {
        fprintf(stderr, "[chd_iso_peek] ERROR unsupported CHD layout (unitbytes=%u)\n", ctx->unitbytes);
        chd_close(ctx->chd);
        return 0;
    }

    ctx->hunk_buf = (uint8_t *)malloc(ctx->hunkbytes);
    if (!ctx->hunk_buf) {
        chd_close(ctx->chd);
        return 0;
    }

    uint32_t hunk16 = (uint32_t)(16u / ctx->frames_per_hunk);
    uint32_t frame16 = (uint32_t)(16u % ctx->frames_per_hunk);
    if (chd_read(ctx->chd, hunk16, ctx->hunk_buf) != CHDERR_NONE) {
        free(ctx->hunk_buf);
        chd_close(ctx->chd);
        return 0;
    }
    ctx->cached_hunk = hunk16;
    ctx->has_cached = 1;

    const uint8_t *sec16 = ctx->hunk_buf + (size_t)frame16 * ctx->unitbytes;
    if (!check_pvd_magic(sec16, ctx->unitbytes, ctx->user_offset)) {
        uint32_t candidates[3] = {0u, 16u, 24u};
        int ok = 0;
        for (int i = 0; i < 3; i++) {
            if (check_pvd_magic(sec16, ctx->unitbytes, candidates[i])) {
                ctx->user_offset = candidates[i];
                ok = 1;
                break;
            }
        }
        if (!ok) {
            fprintf(stderr, "[chd_iso_peek] ERROR Sector 16 'CD001' PVD not found\n");
            free(ctx->hunk_buf);
            chd_close(ctx->chd);
            return 0;
        }
    }
    memcpy(pvd_out, sec16 + ctx->user_offset, 2048u);
    return 1;
}

static void close_chd_iso(ChdIsoCtx *ctx) {
    free(ctx->hunk_buf);
    if (ctx->chd) chd_close(ctx->chd);
}

static void walk_dir(ChdIsoCtx *ctx, uint32_t dir_lba, uint32_t dir_size, const char *prefix, int depth) {
    if (depth > 4 || dir_size == 0) return;
    if (dir_size > 2u * 1024u * 1024u) dir_size = 2u * 1024u * 1024u;
    uint32_t nsec = (dir_size + 2047u) / 2048u;
    uint8_t *buf = (uint8_t *)malloc((size_t)nsec * 2048u);
    if (!buf) return;

    for (uint32_t s = 0; s < nsec; s++) {
        if (!read_sector(ctx, (uint64_t)dir_lba + s, buf + (size_t)s * 2048u)) {
            free(buf);
            return;
        }
    }

    uint32_t pos = 0;
    while (pos < dir_size) {
        uint8_t rec_len = buf[pos];
        if (rec_len == 0) {
            uint32_t next_sec = ((pos / 2048u) + 1u) * 2048u;
            if (next_sec >= dir_size) break;
            pos = next_sec;
            continue;
        }
        if (pos + rec_len > dir_size || rec_len < 34) break;

        uint32_t ext_lba = read_u32_le(buf + pos + 2);
        uint32_t data_len = read_u32_le(buf + pos + 10);
        uint8_t flags = buf[pos + 25];
        uint8_t name_len = buf[pos + 32];
        if (pos + 33u + name_len <= dir_size && name_len > 0) {
            const uint8_t *raw_name = buf + pos + 33;
            if (!(name_len == 1 && (raw_name[0] == 0x00 || raw_name[0] == 0x01))) {
                char name[256];
                size_t copy_len = name_len < sizeof(name) - 1 ? name_len : sizeof(name) - 1;
                memcpy(name, raw_name, copy_len);
                name[copy_len] = '\0';
                char *semi = strchr(name, ';');
                if (semi) *semi = '\0';

                char full_path[1024];
                if (prefix[0]) snprintf(full_path, sizeof(full_path), "%s/%s", prefix, name);
                else snprintf(full_path, sizeof(full_path), "%s", name);

                if (flags & 0x02) {
                    walk_dir(ctx, ext_lba, data_len, full_path, depth + 1);
                } else {
                    printf("%s\t%u\t%u\n", full_path, ext_lba, data_len);
                }
            }
        }
        pos += rec_len;
    }
    free(buf);
}

int main(int argc, char **argv) {
    if (argc < 3) {
        fprintf(stderr, "Usage:\n  %s <in.chd> list\n  %s <in.chd> extract <lba> <size> <out_file>\n", argv[0], argv[0]);
        return 1;
    }
    ChdIsoCtx ctx;
    uint8_t pvd[2048];
    if (!open_chd_iso(argv[1], &ctx, pvd)) return 1;

    if (strcmp(argv[2], "list") == 0) {
        char vol_id[33];
        memcpy(vol_id, pvd + 40, 32);
        vol_id[32] = '\0';
        for (int i = 31; i >= 0 && (vol_id[i] == ' ' || vol_id[i] == '\0'); i--) vol_id[i] = '\0';
        printf("# MEDIA %s %llu %s\n", ctx.track_type, (unsigned long long)ctx.total_frames, vol_id);
        uint32_t root_lba = read_u32_le(pvd + 158);
        uint32_t root_size = read_u32_le(pvd + 166);
        walk_dir(&ctx, root_lba, root_size, "", 0);
        close_chd_iso(&ctx);
        return 0;
    }

    if (strcmp(argv[2], "extract") == 0 && argc == 6) {
        uint64_t lba = strtoull(argv[3], NULL, 0);
        uint64_t size = strtoull(argv[4], NULL, 0);
        const char *out_path = argv[5];
        FILE *out = fopen(out_path, "wb");
        if (!out) {
            fprintf(stderr, "[chd_iso_peek] ERROR creating '%s'\n", out_path);
            close_chd_iso(&ctx);
            return 1;
        }
        uint8_t sec[2048];
        uint64_t rem = size;
        uint64_t cur_lba = lba;
        while (rem > 0) {
            if (!read_sector(&ctx, cur_lba, sec)) {
                fprintf(stderr, "[chd_iso_peek] ERROR reading LBA %llu\n", (unsigned long long)cur_lba);
                fclose(out);
                close_chd_iso(&ctx);
                return 1;
            }
            size_t chunk = rem > 2048u ? 2048u : (size_t)rem;
            if (fwrite(sec, 1, chunk, out) != chunk) {
                fclose(out);
                close_chd_iso(&ctx);
                return 1;
            }
            rem -= chunk;
            cur_lba++;
        }
        fclose(out);
        close_chd_iso(&ctx);
        return 0;
    }

    close_chd_iso(&ctx);
    return 1;
}
