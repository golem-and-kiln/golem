#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "libchdr/chd.h"

static int parse_int_field(const char *meta, const char *key, uint64_t *out) {
    const char *p = strstr(meta, key);
    if (!p) {
        return 0;
    }
    p += strlen(key);
    char *end = NULL;
    unsigned long long val = strtoull(p, &end, 10);
    if (end == p) {
        return 0;
    }
    *out = (uint64_t)val;
    return 1;
}

static int parse_str_field(const char *meta, const char *key, char *out, size_t out_sz) {
    const char *p = strstr(meta, key);
    if (!p) {
        return 0;
    }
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
    if (offset + 2048u > unitbytes) {
        return 0;
    }
    /* ISO 9660 Primary Volume Descriptor at Sector 16: type=0x01, id="CD001", version=0x01 */
    return sector[offset + 0] == 0x01 &&
           memcmp(sector + offset + 1, "CD001", 5) == 0 &&
           sector[offset + 6] == 0x01;
}

int main(int argc, char **argv) {
    if (argc != 3) {
        fprintf(stderr, "Usage: %s <input.chd> <output.iso>\n", argc > 0 ? argv[0] : "chd2iso");
        return 1;
    }

    const char *in_path = argv[1];
    const char *out_path = argv[2];

    chd_file *chd = NULL;
    chd_error err = chd_open(in_path, CHD_OPEN_READ, NULL, &chd);
    if (err != CHDERR_NONE || !chd) {
        fprintf(stderr, "[chd2iso] ERROR opening '%s': %s (%d)\n",
                in_path, chd_error_string(err), (int)err);
        return 1;
    }

    chd_set_cache_budget(chd, 8u * 1024u * 1024u);

    const chd_header *hdr = chd_get_header(chd);
    if (!hdr || hdr->hunkbytes == 0 || hdr->unitbytes == 0) {
        fprintf(stderr, "[chd2iso] ERROR invalid CHD header\n");
        chd_close(chd);
        return 1;
    }

    uint32_t hunkbytes = hdr->hunkbytes;
    uint32_t unitbytes = hdr->unitbytes;
    uint32_t hunkcount = hdr->hunkcount ? hdr->hunkcount : hdr->totalhunks;
    if (hunkbytes % unitbytes != 0) {
        fprintf(stderr, "[chd2iso] ERROR hunkbytes (%u) not divisible by unitbytes (%u)\n",
                hunkbytes, unitbytes);
        chd_close(chd);
        return 1;
    }
    uint32_t frames_per_hunk = hunkbytes / unitbytes;

    char meta[512];
    uint32_t meta_len = 0;
    uint32_t meta_tag = 0;
    uint8_t meta_flags = 0;

    uint64_t total_frames = 0;
    uint32_t user_offset = 0;
    char track_type[64] = "DVD";

    if (chd_get_metadata(chd, CDROM_TRACK_METADATA2_TAG, 0, meta, sizeof(meta) - 1, &meta_len, &meta_tag, &meta_flags) == CHDERR_NONE ||
        chd_get_metadata(chd, CDROM_TRACK_METADATA_TAG, 0, meta, sizeof(meta) - 1, &meta_len, &meta_tag, &meta_flags) == CHDERR_NONE) {
        if (meta_len >= sizeof(meta)) {
            meta_len = sizeof(meta) - 1;
        }
        meta[meta_len] = '\0';

        if (!parse_str_field(meta, "TYPE:", track_type, sizeof(track_type))) {
            snprintf(track_type, sizeof(track_type), "UNKNOWN");
        }
        if (!parse_int_field(meta, "FRAMES:", &total_frames) || total_frames == 0) {
            fprintf(stderr, "[chd2iso] ERROR could not parse FRAMES from CD metadata: '%s'\n", meta);
            chd_close(chd);
            return 1;
        }
        if (strcmp(track_type, "AUDIO") == 0) {
            fprintf(stderr, "[chd2iso] ERROR track 1 is AUDIO, not ISO data\n");
            chd_close(chd);
            return 1;
        } else if (strcmp(track_type, "MODE1") == 0 || strcmp(track_type, "MODE2_FORM1") == 0) {
            user_offset = 0;
        } else if (strcmp(track_type, "MODE1_RAW") == 0) {
            user_offset = 16;
        } else if (strcmp(track_type, "MODE2_RAW") == 0) {
            user_offset = 24;
        } else {
            user_offset = 0;
        }

        /* Ensure we don't try to read a second track if track 0 wasn't the data track */
        char meta2[512];
        uint32_t meta2_len = 0;
        if (chd_get_metadata(chd, CDROM_TRACK_METADATA2_TAG, 1, meta2, sizeof(meta2) - 1, &meta2_len, &meta_tag, &meta_flags) == CHDERR_NONE) {
            fprintf(stderr, "[chd2iso] WARNING multi-track CHD detected; extracting Track 1 (%s, %llu frames)\n",
                    track_type, (unsigned long long)total_frames);
        }
    } else if (unitbytes == 2048) {
        total_frames = hdr->logicalbytes / 2048u;
        user_offset = 0;
    } else {
        fprintf(stderr, "[chd2iso] ERROR unsupported CHD layout (unitbytes=%u, no CD metadata)\n", unitbytes);
        chd_close(chd);
        return 1;
    }

    uint64_t max_frames = (uint64_t)hunkcount * (uint64_t)frames_per_hunk;
    if (total_frames > max_frames || total_frames <= 16) {
        fprintf(stderr, "[chd2iso] ERROR invalid frame count %llu (max %llu)\n",
                (unsigned long long)total_frames, (unsigned long long)max_frames);
        chd_close(chd);
        return 1;
    }

    uint8_t *hunk_buf = (uint8_t *)malloc(hunkbytes);
    if (!hunk_buf) {
        fprintf(stderr, "[chd2iso] ERROR out of memory allocating %u-byte hunk buffer\n", hunkbytes);
        chd_close(chd);
        return 1;
    }

    /* Self-check Sector 16 ISO 9660 Primary Volume Descriptor before streaming */
    uint32_t hunk16 = (uint32_t)(16u / frames_per_hunk);
    uint32_t frame_in_hunk16 = (uint32_t)(16u % frames_per_hunk);
    err = chd_read(chd, hunk16, hunk_buf);
    if (err != CHDERR_NONE) {
        fprintf(stderr, "[chd2iso] ERROR reading verification hunk %u: %s (%d)\n",
                hunk16, chd_error_string(err), (int)err);
        free(hunk_buf);
        chd_close(chd);
        return 1;
    }

    const uint8_t *sec16 = hunk_buf + (size_t)frame_in_hunk16 * unitbytes;
    if (!check_pvd_magic(sec16, unitbytes, user_offset)) {
        uint32_t candidates[3] = {0u, 16u, 24u};
        int found = 0;
        for (int i = 0; i < 3; i++) {
            if (check_pvd_magic(sec16, unitbytes, candidates[i])) {
                user_offset = candidates[i];
                found = 1;
                break;
            }
        }
        if (!found) {
            fprintf(stderr, "[chd2iso] ERROR Sector 16 does not contain ISO 9660 'CD001' PVD at offsets 0, 16, or 24 (unitbytes=%u, type=%s)\n",
                    unitbytes, track_type);
            free(hunk_buf);
            chd_close(chd);
            return 1;
        }
    }

    printf("[chd2iso] Verified Sector 16 'CD001' PVD (type=%s, unitbytes=%u, user_offset=%u, frames=%llu, output=%.2f MiB)\n",
           track_type, unitbytes, user_offset,
           (unsigned long long)total_frames,
           (double)(total_frames * 2048ull) / (1024.0 * 1024.0));
    fflush(stdout);

    FILE *out = fopen(out_path, "wb");
    if (!out) {
        fprintf(stderr, "[chd2iso] ERROR creating output file '%s'\n", out_path);
        free(hunk_buf);
        chd_close(chd);
        return 1;
    }

    size_t io_buf_sz = 8u * 1024u * 1024u;
    char *io_buf = (char *)malloc(io_buf_sz);
    if (io_buf) {
        setvbuf(out, io_buf, _IOFBF, io_buf_sz);
    }

    uint64_t written_frames = 0;
    int last_pct = -1;
    uint32_t needed_hunks = (uint32_t)((total_frames + frames_per_hunk - 1) / frames_per_hunk);

    for (uint32_t h = 0; h < needed_hunks; h++) {
        err = chd_read(chd, h, hunk_buf);
        if (err != CHDERR_NONE) {
            fprintf(stderr, "\n[chd2iso] ERROR decompressing hunk %u/%u: %s (%d)\n",
                    h, needed_hunks, chd_error_string(err), (int)err);
            fclose(out);
            free(io_buf);
            free(hunk_buf);
            chd_close(chd);
            return 1;
        }

        uint64_t remaining = total_frames - written_frames;
        uint32_t count = remaining < frames_per_hunk ? (uint32_t)remaining : frames_per_hunk;
        for (uint32_t f = 0; f < count; f++) {
            const uint8_t *src = hunk_buf + (size_t)f * unitbytes + user_offset;
            if (fwrite(src, 1, 2048, out) != 2048) {
                fprintf(stderr, "\n[chd2iso] ERROR writing frame %llu\n",
                        (unsigned long long)(written_frames + f));
                fclose(out);
                free(io_buf);
                free(hunk_buf);
                chd_close(chd);
                return 1;
            }
        }
        written_frames += count;

        int pct = (int)((written_frames * 100ull) / total_frames);
        if (pct / 10 != last_pct / 10) {
            last_pct = pct;
            printf("[chd2iso] Progress: %d%% (%llu / %llu sectors)\n",
                   pct, (unsigned long long)written_frames, (unsigned long long)total_frames);
            fflush(stdout);
        }
    }

    if (fflush(out) != 0 || ferror(out)) {
        fprintf(stderr, "[chd2iso] ERROR flushing output file '%s'\n", out_path);
        fclose(out);
        free(io_buf);
        free(hunk_buf);
        chd_close(chd);
        return 1;
    }

    fclose(out);
    free(io_buf);
    free(hunk_buf);
    chd_close(chd);

    printf("[chd2iso] Done: wrote %llu bytes (%llu sectors) to '%s'\n",
           (unsigned long long)(written_frames * 2048ull),
           (unsigned long long)written_frames,
           out_path);
    return 0;
}
