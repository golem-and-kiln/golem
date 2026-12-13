/* Self-contained bug-report media encoders (port/include/port/bug_media.h):
   1. Baseline Sequential YCbCr 4:2:0 JPEG encoder with aspect-preserving box downscaler
   2. 24 kHz Stereo Microsoft IMA ADPCM WAV (0x0011) encoder with 4-tap decimation */
#include "port/bug_media.h"

#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#endif

/* ---- UTF-8 file write helper ------------------------------------------------------------------ */
static FILE *bug_fopen_wb(const char *path) {
    if (!path || !path[0]) {
        return NULL;
    }
#ifdef _WIN32
    wchar_t wp[1280];
    int n = MultiByteToWideChar(CP_UTF8, 0, path, -1, wp, (int)(sizeof(wp) / sizeof(wp[0])));
    if (n == 0) {
        n = MultiByteToWideChar(CP_ACP, 0, path, -1, wp, (int)(sizeof(wp) / sizeof(wp[0])));
    }
    if (n > 0) {
        FILE *f = _wfopen(wp, L"wb");
        if (f) {
            return f;
        }
    }
#endif
    return fopen(path, "wb");
}

/* ---- Growable byte buffer & JPEG bit writer --------------------------------------------------- */
typedef struct {
    uint8_t *data;
    size_t size;
    size_t cap;
    int error;
    uint32_t bit_buf;
    int bit_count;
} JpegBuf;

static void jbuf_reserve(JpegBuf *jb, size_t extra) {
    if (jb->error) {
        return;
    }
    if (jb->size + extra <= jb->cap) {
        return;
    }
    size_t new_cap = jb->cap ? jb->cap * 2u : 65536u;
    while (new_cap < jb->size + extra) {
        new_cap *= 2u;
    }
    uint8_t *p = (uint8_t *)realloc(jb->data, new_cap);
    if (!p) {
        jb->error = 1;
        return;
    }
    jb->data = p;
    jb->cap = new_cap;
}

static void jbuf_put_u8(JpegBuf *jb, uint8_t v) {
    jbuf_reserve(jb, 1);
    if (!jb->error) {
        jb->data[jb->size++] = v;
    }
}

static void jbuf_put_u16(JpegBuf *jb, uint16_t v) {
    jbuf_put_u8(jb, (uint8_t)(v >> 8));
    jbuf_put_u8(jb, (uint8_t)(v & 0xFFu));
}

static void jbuf_put_bytes(JpegBuf *jb, const void *src, size_t len) {
    jbuf_reserve(jb, len);
    if (!jb->error && len > 0) {
        memcpy(jb->data + jb->size, src, len);
        jb->size += len;
    }
}

static void jbuf_put_bits(JpegBuf *jb, uint32_t bits, int nbits) {
    if (jb->error || nbits <= 0) {
        return;
    }
    uint32_t mask = (nbits == 32) ? 0xFFFFFFFFu : ((1u << nbits) - 1u);
    jb->bit_buf = (jb->bit_buf << nbits) | (bits & mask);
    jb->bit_count += nbits;
    while (jb->bit_count >= 8) {
        jb->bit_count -= 8;
        uint8_t byte = (uint8_t)((jb->bit_buf >> jb->bit_count) & 0xFFu);
        jbuf_put_u8(jb, byte);
        if (byte == 0xFFu) {
            jbuf_put_u8(jb, 0x00u);
        }
    }
    if (jb->bit_count > 0) {
        jb->bit_buf &= (1u << jb->bit_count) - 1u;
    } else {
        jb->bit_buf = 0;
    }
}

static void jbuf_flush_bits(JpegBuf *jb) {
    if (jb->bit_count > 0) {
        int pad = 8 - jb->bit_count;
        jbuf_put_bits(jb, (1u << pad) - 1u, pad);
    }
}

/* ---- Standard ITU-T T.81 Annex K Tables ------------------------------------------------------- */
static const uint8_t ZIGZAG[64] = {
    0,  1,  8,  16, 9,  2,  3,  10,
    17, 24, 32, 25, 18, 11, 4,  5,
    12, 19, 26, 33, 40, 48, 41, 34,
    27, 20, 13, 6,  7,  14, 21, 28,
    35, 42, 49, 56, 57, 50, 43, 36,
    29, 22, 15, 23, 30, 37, 44, 51,
    58, 59, 52, 45, 38, 31, 39, 46,
    53, 60, 61, 54, 47, 55, 62, 63
};

static const uint8_t STD_LUMA_QUANT[64] = {
    16, 11, 10, 16, 24, 40, 51, 61,
    12, 12, 14, 19, 26, 58, 60, 55,
    14, 13, 16, 24, 40, 57, 69, 56,
    14, 17, 22, 29, 51, 87, 80, 62,
    18, 22, 37, 56, 68, 109, 103, 77,
    24, 35, 55, 64, 81, 104, 113, 92,
    49, 64, 78, 87, 103, 121, 120, 101,
    72, 92, 95, 98, 112, 100, 103, 99
};

static const uint8_t STD_CHROMA_QUANT[64] = {
    17, 18, 24, 47, 99, 99, 99, 99,
    18, 21, 26, 66, 99, 99, 99, 99,
    24, 26, 56, 99, 99, 99, 99, 99,
    47, 66, 99, 99, 99, 99, 99, 99,
    99, 99, 99, 99, 99, 99, 99, 99,
    99, 99, 99, 99, 99, 99, 99, 99,
    99, 99, 99, 99, 99, 99, 99, 99,
    99, 99, 99, 99, 99, 99, 99, 99
};

static const uint8_t DC_LUMA_BITS[16] = {0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0};
static const uint8_t DC_LUMA_VALS[12] = {0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11};

static const uint8_t DC_CHROMA_BITS[16] = {0, 3, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0};
static const uint8_t DC_CHROMA_VALS[12] = {0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11};

static const uint8_t AC_LUMA_BITS[16] = {0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 125};
static const uint8_t AC_LUMA_VALS[162] = {
    0x01, 0x02, 0x03, 0x00, 0x04, 0x11, 0x05, 0x12,
    0x21, 0x31, 0x41, 0x06, 0x13, 0x51, 0x61, 0x07,
    0x22, 0x71, 0x14, 0x32, 0x81, 0x91, 0xA1, 0x08,
    0x23, 0x42, 0xB1, 0xC1, 0x15, 0x52, 0xD1, 0xF0,
    0x24, 0x33, 0x62, 0x72, 0x82, 0x09, 0x0A, 0x16,
    0x17, 0x18, 0x19, 0x1A, 0x25, 0x26, 0x27, 0x28,
    0x29, 0x2A, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39,
    0x3A, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49,
    0x4A, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59,
    0x5A, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69,
    0x6A, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79,
    0x7A, 0x83, 0x84, 0x85, 0x86, 0x87, 0x88, 0x89,
    0x8A, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98,
    0x99, 0x9A, 0xA2, 0xA3, 0xA4, 0xA5, 0xA6, 0xA7,
    0xA8, 0xA9, 0xAA, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6,
    0xB7, 0xB8, 0xB9, 0xBA, 0xC2, 0xC3, 0xC4, 0xC5,
    0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xD2, 0xD3, 0xD4,
    0xD5, 0xD6, 0xD7, 0xD8, 0xD9, 0xDA, 0xE1, 0xE2,
    0xE3, 0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xE9, 0xEA,
    0xF1, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7, 0xF8,
    0xF9, 0xFA
};

static const uint8_t AC_CHROMA_BITS[16] = {0, 2, 1, 2, 4, 4, 3, 4, 7, 5, 4, 4, 0, 1, 2, 119};
static const uint8_t AC_CHROMA_VALS[162] = {
    0x00, 0x01, 0x02, 0x03, 0x11, 0x04, 0x05, 0x21,
    0x31, 0x06, 0x12, 0x41, 0x51, 0x07, 0x61, 0x71,
    0x13, 0x22, 0x32, 0x81, 0x08, 0x14, 0x42, 0x91,
    0xA1, 0xB1, 0xC1, 0x09, 0x23, 0x33, 0x52, 0xF0,
    0x15, 0x62, 0x72, 0xD1, 0x0A, 0x16, 0x24, 0x34,
    0xE1, 0x25, 0xF1, 0x17, 0x18, 0x19, 0x1A, 0x26,
    0x27, 0x28, 0x29, 0x2A, 0x35, 0x36, 0x37, 0x38,
    0x39, 0x3A, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48,
    0x49, 0x4A, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58,
    0x59, 0x5A, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68,
    0x69, 0x6A, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78,
    0x79, 0x7A, 0x82, 0x83, 0x84, 0x85, 0x86, 0x87,
    0x88, 0x89, 0x8A, 0x92, 0x93, 0x94, 0x95, 0x96,
    0x97, 0x98, 0x99, 0x9A, 0xA2, 0xA3, 0xA4, 0xA5,
    0xA6, 0xA7, 0xA8, 0xA9, 0xAA, 0xB2, 0xB3, 0xB4,
    0xB5, 0xB6, 0xB7, 0xB8, 0xB9, 0xBA, 0xC2, 0xC3,
    0xC4, 0xC5, 0xC6, 0xC7, 0xC8, 0xC9, 0xCA, 0xD2,
    0xD3, 0xD4, 0xD5, 0xD6, 0xD7, 0xD8, 0xD9, 0xDA,
    0xE2, 0xE3, 0xE4, 0xE5, 0xE6, 0xE7, 0xE8, 0xE9,
    0xEA, 0xF2, 0xF3, 0xF4, 0xF5, 0xF6, 0xF7, 0xF8,
    0xF9, 0xFA
};

typedef struct {
    uint16_t code[256];
    uint8_t len[256];
} HuffTable;

static void huff_build(HuffTable *ht, const uint8_t bits[16], const uint8_t *vals) {
    memset(ht, 0, sizeof(*ht));
    uint32_t code = 0;
    size_t idx = 0;
    for (int bitlen = 1; bitlen <= 16; bitlen++) {
        int count = bits[bitlen - 1];
        for (int i = 0; i < count; i++) {
            uint8_t sym = vals[idx++];
            ht->code[sym] = (uint16_t)code;
            ht->len[sym] = (uint8_t)bitlen;
            code++;
        }
        code <<= 1;
    }
}

static void huff_write_dht(JpegBuf *jb, uint8_t tc_th, const uint8_t bits[16], const uint8_t *vals, size_t nvals) {
    jbuf_put_u16(jb, 0xFFC4u);
    jbuf_put_u16(jb, (uint16_t)(2u + 1u + 16u + nvals));
    jbuf_put_u8(jb, tc_th);
    jbuf_put_bytes(jb, bits, 16);
    jbuf_put_bytes(jb, vals, nvals);
}

/* ---- DCT-II & Block Encoder ------------------------------------------------------------------- */
static float dct_mat[8][8];
static int dct_init_done;

static void ensure_dct_matrix(void) {
    if (dct_init_done) {
        return;
    }
    const double pi = 3.14159265358979323846;
    for (int u = 0; u < 8; u++) {
        double alpha = (u == 0) ? (1.0 / sqrt(8.0)) : 0.5;
        for (int x = 0; x < 8; x++) {
            dct_mat[u][x] = (float)(alpha * cos(((2.0 * x + 1.0) * u * pi) / 16.0));
        }
    }
    dct_init_done = 1;
}

static int jpeg_bit_category(int val, uint32_t *out_bits) {
    if (val == 0) {
        *out_bits = 0;
        return 0;
    }
    int abs_v = val < 0 ? -val : val;
    int bits = 0;
    int tmp = abs_v;
    while (tmp > 0) {
        bits++;
        tmp >>= 1;
    }
    *out_bits = (val < 0) ? (uint32_t)(val + ((1 << bits) - 1)) : (uint32_t)val;
    return bits;
}

static void encode_block(JpegBuf *jb, const float samples[64], const uint8_t quant_zz[64],
                         int *dc_prev, const HuffTable *dc_ht, const HuffTable *ac_ht) {
    float tmp[64];
    float dct[64];
    int qcoef[64];

    for (int y = 0; y < 8; y++) {
        for (int u = 0; u < 8; u++) {
            float s = 0.0f;
            for (int x = 0; x < 8; x++) {
                s += samples[y * 8 + x] * dct_mat[u][x];
            }
            tmp[y * 8 + u] = s;
        }
    }
    for (int v = 0; v < 8; v++) {
        for (int u = 0; u < 8; u++) {
            float s = 0.0f;
            for (int y = 0; y < 8; y++) {
                s += dct_mat[v][y] * tmp[y * 8 + u];
            }
            dct[v * 8 + u] = s;
        }
    }

    for (int k = 0; k < 64; k++) {
        float val = dct[ZIGZAG[k]] / (float)quant_zz[k];
        qcoef[k] = (int)(val >= 0.0f ? (val + 0.5f) : (val - 0.5f));
    }

    /* DC differential */
    int dc = qcoef[0];
    int diff = dc - *dc_prev;
    *dc_prev = dc;
    uint32_t vbits = 0;
    int cat = jpeg_bit_category(diff, &vbits);
    jbuf_put_bits(jb, dc_ht->code[cat], dc_ht->len[cat]);
    if (cat > 0) {
        jbuf_put_bits(jb, vbits, cat);
    }

    /* AC run-length encoding */
    int last_nonzero = 63;
    while (last_nonzero > 0 && qcoef[last_nonzero] == 0) {
        last_nonzero--;
    }
    if (last_nonzero == 0) {
        jbuf_put_bits(jb, ac_ht->code[0x00], ac_ht->len[0x00]);
        return;
    }

    int zero_run = 0;
    for (int k = 1; k <= last_nonzero; k++) {
        int ac = qcoef[k];
        if (ac == 0) {
            zero_run++;
            continue;
        }
        while (zero_run >= 16) {
            jbuf_put_bits(jb, ac_ht->code[0xF0], ac_ht->len[0xF0]);
            zero_run -= 16;
        }
        int ac_cat = jpeg_bit_category(ac, &vbits);
        uint8_t sym = (uint8_t)((zero_run << 4) | ac_cat);
        jbuf_put_bits(jb, ac_ht->code[sym], ac_ht->len[sym]);
        jbuf_put_bits(jb, vbits, ac_cat);
        zero_run = 0;
    }
    if (last_nonzero < 63) {
        jbuf_put_bits(jb, ac_ht->code[0x00], ac_ht->len[0x00]);
    }
}

static void build_scaled_quant_zz(uint8_t out_zz[64], const uint8_t base[64], int quality) {
    int q = quality < 1 ? 1 : (quality > 100 ? 100 : quality);
    int scale = (q < 50) ? (5000 / q) : (200 - 2 * q);
    for (int k = 0; k < 64; k++) {
        int v = (base[ZIGZAG[k]] * scale + 50) / 100;
        if (v < 1) v = 1;
        if (v > 255) v = 255;
        out_zz[k] = (uint8_t)v;
    }
}

static void downscale_rgba_box(const uint32_t *src, uint32_t sw, uint32_t sh,
                               uint32_t *dst, uint32_t dw, uint32_t dh) {
    for (uint32_t oy = 0; oy < dh; oy++) {
        uint32_t y0 = (uint32_t)(((uint64_t)oy * sh) / dh);
        uint32_t y1 = (uint32_t)(((uint64_t)(oy + 1) * sh + dh - 1) / dh);
        if (y1 <= y0) y1 = y0 + 1;
        if (y1 > sh) y1 = sh;
        for (uint32_t ox = 0; ox < dw; ox++) {
            uint32_t x0 = (uint32_t)(((uint64_t)ox * sw) / dw);
            uint32_t x1 = (uint32_t)(((uint64_t)(ox + 1) * sw + dw - 1) / dw);
            if (x1 <= x0) x1 = x0 + 1;
            if (x1 > sw) x1 = sw;

            uint64_t sr = 0, sg = 0, sb = 0, cnt = 0;
            for (uint32_t sy = y0; sy < y1; sy++) {
                const uint32_t *row = src + (size_t)sy * sw;
                for (uint32_t sx = x0; sx < x1; sx++) {
                    uint32_t p = row[sx];
                    sr += (p & 0xFFu);
                    sg += ((p >> 8) & 0xFFu);
                    sb += ((p >> 16) & 0xFFu);
                    cnt++;
                }
            }
            uint32_t r = (uint32_t)((sr + cnt / 2u) / cnt);
            uint32_t g = (uint32_t)((sg + cnt / 2u) / cnt);
            uint32_t b = (uint32_t)((sb + cnt / 2u) / cnt);
            dst[(size_t)oy * dw + ox] = r | (g << 8) | (b << 16) | 0xFF000000u;
        }
    }
}

static int encode_jpeg_to_mem(const uint32_t *rgba, uint32_t w, uint32_t h, int quality, JpegBuf *jb) {
    uint8_t q_y[64], q_c[64];
    HuffTable dc_y, dc_c, ac_y, ac_c;
    static const uint8_t jfif_app0[14] = {'J', 'F', 'I', 'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0};

    ensure_dct_matrix();
    build_scaled_quant_zz(q_y, STD_LUMA_QUANT, quality);
    build_scaled_quant_zz(q_c, STD_CHROMA_QUANT, quality);
    huff_build(&dc_y, DC_LUMA_BITS, DC_LUMA_VALS);
    huff_build(&dc_c, DC_CHROMA_BITS, DC_CHROMA_VALS);
    huff_build(&ac_y, AC_LUMA_BITS, AC_LUMA_VALS);
    huff_build(&ac_c, AC_CHROMA_BITS, AC_CHROMA_VALS);

    memset(jb, 0, sizeof(*jb));
    jbuf_reserve(jb, 131072u);

    /* SOI + APP0 */
    jbuf_put_u16(jb, 0xFFD8u);
    jbuf_put_u16(jb, 0xFFE0u);
    jbuf_put_u16(jb, 16u);
    jbuf_put_bytes(jb, jfif_app0, sizeof(jfif_app0));

    /* DQT (0: Luma, 1: Chroma) */
    jbuf_put_u16(jb, 0xFFDBu);
    jbuf_put_u16(jb, 2u + 65u);
    jbuf_put_u8(jb, 0x00u);
    jbuf_put_bytes(jb, q_y, 64);

    jbuf_put_u16(jb, 0xFFDBu);
    jbuf_put_u16(jb, 2u + 65u);
    jbuf_put_u8(jb, 0x01u);
    jbuf_put_bytes(jb, q_c, 64);

    /* SOF0 (Baseline DCT, YCbCr 4:2:0) */
    jbuf_put_u16(jb, 0xFFC0u);
    jbuf_put_u16(jb, 2u + 1u + 2u + 2u + 1u + 3u * 3u);
    jbuf_put_u8(jb, 8u);
    jbuf_put_u16(jb, (uint16_t)h);
    jbuf_put_u16(jb, (uint16_t)w);
    jbuf_put_u8(jb, 3u);
    jbuf_put_u8(jb, 1u); jbuf_put_u8(jb, 0x22u); jbuf_put_u8(jb, 0u);
    jbuf_put_u8(jb, 2u); jbuf_put_u8(jb, 0x11u); jbuf_put_u8(jb, 1u);
    jbuf_put_u8(jb, 3u); jbuf_put_u8(jb, 0x11u); jbuf_put_u8(jb, 1u);

    /* DHT */
    huff_write_dht(jb, 0x00u, DC_LUMA_BITS, DC_LUMA_VALS, sizeof(DC_LUMA_VALS));
    huff_write_dht(jb, 0x10u, AC_LUMA_BITS, AC_LUMA_VALS, sizeof(AC_LUMA_VALS));
    huff_write_dht(jb, 0x01u, DC_CHROMA_BITS, DC_CHROMA_VALS, sizeof(DC_CHROMA_VALS));
    huff_write_dht(jb, 0x11u, AC_CHROMA_BITS, AC_CHROMA_VALS, sizeof(AC_CHROMA_VALS));

    /* SOS */
    jbuf_put_u16(jb, 0xFFDAu);
    jbuf_put_u16(jb, 2u + 1u + 3u * 2u + 3u);
    jbuf_put_u8(jb, 3u);
    jbuf_put_u8(jb, 1u); jbuf_put_u8(jb, 0x00u);
    jbuf_put_u8(jb, 2u); jbuf_put_u8(jb, 0x11u);
    jbuf_put_u8(jb, 3u); jbuf_put_u8(jb, 0x11u);
    jbuf_put_u8(jb, 0u);
    jbuf_put_u8(jb, 63u);
    jbuf_put_u8(jb, 0u);

    int dc_prev[3] = {0, 0, 0};
    uint32_t mcu_x_count = (w + 15u) / 16u;
    uint32_t mcu_y_count = (h + 15u) / 16u;

    for (uint32_t my = 0; my < mcu_y_count && !jb->error; my++) {
        for (uint32_t mx = 0; mx < mcu_x_count && !jb->error; mx++) {
            float y_blk[4][64];
            float cb_blk[64];
            float cr_blk[64];
            uint32_t x_base = mx * 16u;
            uint32_t y_base = my * 16u;

            for (int by = 0; by < 2; by++) {
                for (int bx = 0; bx < 2; bx++) {
                    int b_idx = by * 2 + bx;
                    for (int py = 0; py < 8; py++) {
                        uint32_t sy = y_base + (uint32_t)(by * 8 + py);
                        if (sy >= h) sy = h - 1u;
                        const uint32_t *row = rgba + (size_t)sy * w;
                        for (int px = 0; px < 8; px++) {
                            uint32_t sx = x_base + (uint32_t)(bx * 8 + px);
                            if (sx >= w) sx = w - 1u;
                            uint32_t p = row[sx];
                            float r = (float)(p & 0xFFu);
                            float g = (float)((p >> 8) & 0xFFu);
                            float b = (float)((p >> 16) & 0xFFu);
                            float yv = 0.299f * r + 0.587f * g + 0.114f * b;
                            y_blk[b_idx][py * 8 + px] = yv - 128.0f;
                        }
                    }
                }
            }

            for (int cy = 0; cy < 8; cy++) {
                for (int cx = 0; cx < 8; cx++) {
                    float sr = 0.0f, sg = 0.0f, sb = 0.0f;
                    for (int dy = 0; dy < 2; dy++) {
                        uint32_t sy = y_base + (uint32_t)(cy * 2 + dy);
                        if (sy >= h) sy = h - 1u;
                        const uint32_t *row = rgba + (size_t)sy * w;
                        for (int dx = 0; dx < 2; dx++) {
                            uint32_t sx = x_base + (uint32_t)(cx * 2 + dx);
                            if (sx >= w) sx = w - 1u;
                            uint32_t p = row[sx];
                            sr += (float)(p & 0xFFu);
                            sg += (float)((p >> 8) & 0xFFu);
                            sb += (float)((p >> 16) & 0xFFu);
                        }
                    }
                    sr *= 0.25f;
                    sg *= 0.25f;
                    sb *= 0.25f;
                    cb_blk[cy * 8 + cx] = -0.168736f * sr - 0.331264f * sg + 0.5f * sb;
                    cr_blk[cy * 8 + cx] =  0.5f * sr - 0.418688f * sg - 0.081312f * sb;
                }
            }

            for (int b_idx = 0; b_idx < 4; b_idx++) {
                encode_block(jb, y_blk[b_idx], q_y, &dc_prev[0], &dc_y, &ac_y);
            }
            encode_block(jb, cb_blk, q_c, &dc_prev[1], &dc_c, &ac_c);
            encode_block(jb, cr_blk, q_c, &dc_prev[2], &dc_c, &ac_c);
        }
    }

    jbuf_flush_bits(jb);
    jbuf_put_u16(jb, 0xFFD9u); /* EOI */
    return !jb->error;
}

int port_bug_write_jpeg(const char *path, const uint32_t *rgba, uint32_t width, uint32_t height,
                        uint32_t max_w, uint32_t max_h, int quality, size_t max_bytes) {
    if (!path || !path[0] || !rgba || width == 0 || height == 0) {
        return 0;
    }

    uint32_t dst_w = width;
    uint32_t dst_h = height;
    if (max_w > 0 && max_h > 0 && (width > max_w || height > max_h)) {
        double sx = (double)max_w / (double)width;
        double sy = (double)max_h / (double)height;
        double s = sx < sy ? sx : sy;
        dst_w = (uint32_t)llround((double)width * s);
        dst_h = (uint32_t)llround((double)height * s);
        if (dst_w < 1u) dst_w = 1u;
        if (dst_h < 1u) dst_h = 1u;
        if (dst_w > max_w) dst_w = max_w;
        if (dst_h > max_h) dst_h = max_h;
    }

    uint32_t *scaled = NULL;
    const uint32_t *work = rgba;
    if (dst_w != width || dst_h != height) {
        scaled = (uint32_t *)malloc((size_t)dst_w * dst_h * sizeof(uint32_t));
        if (!scaled) {
            return 0;
        }
        downscale_rgba_box(rgba, width, height, scaled, dst_w, dst_h);
        work = scaled;
    }

    JpegBuf jb;
    memset(&jb, 0, sizeof(jb));
    int ok = encode_jpeg_to_mem(work, dst_w, dst_h, quality, &jb);

    if (ok && max_bytes > 0 && jb.size > max_bytes) {
        const int fallback_qs[2] = {68, 55};
        for (int i = 0; i < 2 && jb.size > max_bytes; i++) {
            if (quality <= fallback_qs[i]) {
                continue;
            }
            JpegBuf retry;
            if (encode_jpeg_to_mem(work, dst_w, dst_h, fallback_qs[i], &retry)) {
                free(jb.data);
                jb = retry;
            } else {
                free(retry.data);
            }
        }
        if (jb.size > max_bytes && (dst_w > 1u || dst_h > 1u)) {
            uint32_t hw = dst_w > 1u ? dst_w / 2u : 1u;
            uint32_t hh = dst_h > 1u ? dst_h / 2u : 1u;
            uint32_t *half = (uint32_t *)malloc((size_t)hw * hh * sizeof(uint32_t));
            if (half) {
                downscale_rgba_box(work, dst_w, dst_h, half, hw, hh);
                JpegBuf retry;
                if (encode_jpeg_to_mem(half, hw, hh, 65, &retry)) {
                    free(jb.data);
                    jb = retry;
                } else {
                    free(retry.data);
                }
                free(half);
            }
        }
    }

    free(scaled);
    if (!ok || jb.error || jb.size == 0) {
        free(jb.data);
        return 0;
    }

    FILE *f = bug_fopen_wb(path);
    if (!f) {
        free(jb.data);
        return 0;
    }
    int wrote = fwrite(jb.data, 1, jb.size, f) == jb.size;
    if (fclose(f) != 0) {
        wrote = 0;
    }
    free(jb.data);
    return wrote;
}

/* ---- 24 kHz Stereo Microsoft IMA ADPCM WAV (0x0011) -------------------------------------------- */
static const int16_t IMA_STEP_TABLE[89] = {
    7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31,
    34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143,
    157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658,
    724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024,
    3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899,
    15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767
};

static const int8_t IMA_INDEX_TABLE[16] = {
    -1, -1, -1, -1, 2, 4, 6, 8,
    -1, -1, -1, -1, 2, 4, 6, 8
};

static uint8_t ima_encode_sample(int16_t sample, int32_t *predictor, int *step_index) {
    int step = IMA_STEP_TABLE[*step_index];
    int32_t diff = (int32_t)sample - *predictor;
    uint8_t nibble = 0;

    if (diff < 0) {
        nibble = 8u;
        diff = -diff;
    }

    int32_t delta = step >> 3;
    if (diff >= step) {
        nibble |= 4u;
        diff -= step;
        delta += step;
    }
    step >>= 1;
    if (diff >= step) {
        nibble |= 2u;
        diff -= step;
        delta += step;
    }
    step >>= 1;
    if (diff >= step) {
        nibble |= 1u;
        delta += step;
    }

    if (nibble & 8u) {
        *predictor -= delta;
    } else {
        *predictor += delta;
    }
    if (*predictor > 32767) *predictor = 32767;
    if (*predictor < -32768) *predictor = -32768;

    *step_index += IMA_INDEX_TABLE[nibble];
    if (*step_index < 0) *step_index = 0;
    if (*step_index > 88) *step_index = 88;
    return nibble;
}

static void put_le16(uint8_t *p, uint16_t v) {
    p[0] = (uint8_t)(v & 0xFFu);
    p[1] = (uint8_t)((v >> 8) & 0xFFu);
}

static void put_le32(uint8_t *p, uint32_t v) {
    p[0] = (uint8_t)(v & 0xFFu);
    p[1] = (uint8_t)((v >> 8) & 0xFFu);
    p[2] = (uint8_t)((v >> 16) & 0xFFu);
    p[3] = (uint8_t)((v >> 24) & 0xFFu);
}

int port_bug_write_ima_adpcm_wav(const char *path, const int16_t *stereo_48k, uint32_t frames_48k,
                                 uint32_t max_seconds) {
    if (!path || !path[0] || !stereo_48k || frames_48k == 0) {
        return 0;
    }

    uint32_t start = 0;
    uint32_t count = frames_48k;
    if (max_seconds > 0 && count > max_seconds * 48000u) {
        uint32_t cap = max_seconds * 48000u;
        start = count - cap;
        count = cap;
    }
    const int16_t *src = stereo_48k + (size_t)start * 2u;

    /* Trim excessive leading silence (> 0.5 s), keeping 0.5 s lead-in or 1.0 s if all silent. */
    uint32_t first_audible = count;
    for (uint32_t i = 0; i < count; i++) {
        int l = src[(size_t)i * 2u];
        int r = src[(size_t)i * 2u + 1u];
        if (l > 4 || l < -4 || r > 4 || r < -4) {
            first_audible = i;
            break;
        }
    }
    if (first_audible == count) {
        uint32_t keep = count > 48000u ? 48000u : count;
        src += (size_t)(count - keep) * 2u;
        count = keep;
    } else if (first_audible > 24000u) {
        uint32_t trim = first_audible - 24000u;
        src += (size_t)trim * 2u;
        count -= trim;
    }

    uint32_t frames_24k = count / 2u;
    if (frames_24k == 0) {
        frames_24k = 1u;
    }

    int16_t *pcm24 = (int16_t *)malloc((size_t)frames_24k * 2u * sizeof(int16_t));
    if (!pcm24) {
        return 0;
    }

    for (uint32_t i = 0; i < frames_24k; i++) {
        int64_t center = (int64_t)i * 2;
        for (int ch = 0; ch < 2; ch++) {
            int64_t i0 = center - 1; if (i0 < 0) i0 = 0;
            int64_t i1 = center;     if (i1 >= (int64_t)count) i1 = (int64_t)count - 1;
            int64_t i2 = center + 1; if (i2 >= (int64_t)count) i2 = (int64_t)count - 1;
            int64_t i3 = center + 2; if (i3 >= (int64_t)count) i3 = (int64_t)count - 1;
            int32_t acc = (int32_t)src[(size_t)i0 * 2u + (size_t)ch] +
                          3 * (int32_t)src[(size_t)i1 * 2u + (size_t)ch] +
                          3 * (int32_t)src[(size_t)i2 * 2u + (size_t)ch] +
                          (int32_t)src[(size_t)i3 * 2u + (size_t)ch] + 4;
            int32_t val = acc >> 3;
            if (val > 32767) val = 32767;
            if (val < -32768) val = -32768;
            pcm24[(size_t)i * 2u + (size_t)ch] = (int16_t)val;
        }
    }

    /* Microsoft Stereo IMA ADPCM: nBlockAlign = 1024, wSamplesPerBlock = 1 + 127 * 8 = 1017 */
    const uint16_t block_align = 1024u;
    const uint16_t samples_per_block = 1017u;
    const uint32_t sample_rate = 24000u;
    const uint32_t avg_bytes_per_sec = (sample_rate * block_align) / samples_per_block; /* 24165 */
    uint32_t num_blocks = (frames_24k + samples_per_block - 1u) / samples_per_block;
    uint32_t data_bytes = num_blocks * block_align;
    uint32_t riff_size = 4u + 28u + 12u + 8u + data_bytes;

    uint8_t hdr[60];
    memcpy(hdr + 0, "RIFF", 4);
    put_le32(hdr + 4, riff_size);
    memcpy(hdr + 8, "WAVE", 4);
    /* fmt  chunk (20 bytes body) */
    memcpy(hdr + 12, "fmt ", 4);
    put_le32(hdr + 16, 20u);
    put_le16(hdr + 20, 0x0011u);         /* WAVE_FORMAT_IMA_ADPCM */
    put_le16(hdr + 22, 2u);              /* stereo */
    put_le32(hdr + 24, sample_rate);
    put_le32(hdr + 28, avg_bytes_per_sec);
    put_le16(hdr + 32, block_align);
    put_le16(hdr + 34, 4u);              /* bits per sample */
    put_le16(hdr + 36, 2u);              /* cbSize */
    put_le16(hdr + 38, samples_per_block);
    /* fact chunk (mandatory for non-PCM WAV) */
    memcpy(hdr + 40, "fact", 4);
    put_le32(hdr + 44, 4u);
    put_le32(hdr + 48, frames_24k);
    /* data chunk header */
    memcpy(hdr + 52, "data", 4);
    put_le32(hdr + 56, data_bytes);

    FILE *f = bug_fopen_wb(path);
    if (!f) {
        free(pcm24);
        return 0;
    }
    int ok = fwrite(hdr, 1, sizeof(hdr), f) == sizeof(hdr);

    int step_idx[2] = {0, 0};
    uint8_t blk[1024];
    for (uint32_t b = 0; b < num_blocks && ok; b++) {
        uint32_t base = b * samples_per_block;
        int32_t pred[2];

        for (int ch = 0; ch < 2; ch++) {
            int16_t s0 = (base < frames_24k) ? pcm24[(size_t)base * 2u + (size_t)ch] : 0;
            pred[ch] = s0;
            put_le16(blk + (size_t)ch * 4u, (uint16_t)s0);
            blk[(size_t)ch * 4u + 2u] = (uint8_t)step_idx[ch];
            blk[(size_t)ch * 4u + 3u] = 0u;
        }

        uint8_t *dst = blk + 8;
        for (int chunk = 0; chunk < 127; chunk++) {
            for (int ch = 0; ch < 2; ch++) {
                for (int byte_i = 0; byte_i < 4; byte_i++) {
                    uint32_t idx0 = base + 1u + (uint32_t)chunk * 8u + (uint32_t)byte_i * 2u;
                    uint32_t idx1 = idx0 + 1u;
                    int16_t s0 = (idx0 < frames_24k) ? pcm24[(size_t)idx0 * 2u + (size_t)ch] : 0;
                    int16_t s1 = (idx1 < frames_24k) ? pcm24[(size_t)idx1 * 2u + (size_t)ch] : 0;
                    uint8_t n0 = ima_encode_sample(s0, &pred[ch], &step_idx[ch]);
                    uint8_t n1 = ima_encode_sample(s1, &pred[ch], &step_idx[ch]);
                    *dst++ = (uint8_t)(n0 | (n1 << 4));
                }
            }
        }

        if (fwrite(blk, 1, sizeof(blk), f) != sizeof(blk)) {
            ok = 0;
        }
    }

    if (fclose(f) != 0) {
        ok = 0;
    }
    free(pcm24);
    return ok;
}
