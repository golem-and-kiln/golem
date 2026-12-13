/*
 * Golem Stage 4 Differential Shadow-Run Verification Harness Template
 * ==================================================================
 * Compile alongside generated `bridge/semantic_bridge.c`, untouched oracle
 * units (`recomp/src/` or test stubs), and lifted clean C99 functions with:
 *   clang -std=gnu99 -DVERIFY_SEMANTIC=1 -O1 -Iinclude -Ibridge \
 *         bridge/semantic_bridge.c bridge/semantic_shadow_harness.c ... \
 *         -o build/stage4_shadow_verify.exe
 *
 * Or auto-generate a manifest-specific runner via:
 *   python toolchain/bundled/golem-semantic-scripts/semantic_bridge_gen.py \
 *       --platform <ps2|n64|ps1> --manifest config/semantic_overrides.json \
 *       --out-dir bridge --emit-harness bridge/semantic_shadow_harness.c
 */
#include "semantic_bridge.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#if defined(SEMANTIC_BRIDGE_PLATFORM_PS2)
#define HARNESS_RDRAM_BYTES (32u * 1024u * 1024u)
#define HARNESS_SCRATCH_BASE 0x00200000u
#define HARNESS_SP_DEFAULT   0x01FFF000u
#elif defined(SEMANTIC_BRIDGE_PLATFORM_N64)
#define HARNESS_RDRAM_BYTES (8u * 1024u * 1024u)
#define HARNESS_SCRATCH_BASE 0x00100000u
#define HARNESS_SP_DEFAULT   0x807FF000u
#else
#define HARNESS_RDRAM_BYTES (2u * 1024u * 1024u)
#define HARNESS_SCRATCH_BASE 0x00100000u
#define HARNESS_SP_DEFAULT   0x801FFF00u
#endif

#define HARNESS_SCRATCH_STRIDE 0x1000u

static uint32_t harness_prng_next(uint32_t *state) {
    uint32_t x = *state;
    x ^= x << 13;
    x ^= x >> 17;
    x ^= x << 5;
    *state = x;
    return x;
}

static void harness_fill_rdram_noise(uint8_t *rdram, uint32_t seed) {
    uint32_t s = seed ? seed : 0x13572468u;
    size_t i;
    for (i = 0; i < 64u * 1024u; i += 4u) {
        uint32_t v = harness_prng_next(&s);
        memcpy(rdram + ((HARNESS_SCRATCH_BASE + (uint32_t)i) & SEMANTIC_RDRAM_MASK), &v, sizeof(v));
    }
}

/* Example runner entry point: replace the sample call list below with your
 * project's `bridge_<Func>(rdram, &ctx)` invocations (or use `--emit-harness`). */
int main(int argc, char **argv) {
    const char *report_path = (argc > 1 && argv[1] && argv[1][0]) ? argv[1] : "build/semantic_verify_report.json";
    uint8_t *rdram = (uint8_t *)calloc(1u, HARNESS_RDRAM_BYTES);
    if (rdram == NULL) {
        fprintf(stderr, "[stage4_shadow] failed to allocate %u bytes of guest RDRAM\n", (unsigned)HARNESS_RDRAM_BYTES);
        return 2;
    }

    g_semantic_verify_enabled = 1;
    g_semantic_verify_calls = 0u;
    g_semantic_verify_mismatches = 0u;
    harness_fill_rdram_noise(rdram, 0xCAFEBABEu);

    {
        RecompCtx ctx;
        memset(&ctx, 0, sizeof(ctx));
        (void)HARNESS_SP_DEFAULT;
        (void)HARNESS_SCRATCH_STRIDE;
        /* Invoke generated bridge_<Function>(rdram, &ctx) cases here. */
    }

    if (SemanticVerify_WriteReport(report_path) != 0) {
        fprintf(stderr, "[stage4_shadow] warning: failed to write %s\n", report_path);
    }

    printf("[stage4_shadow] calls=%llu mismatches=%llu report=%s\n",
           (unsigned long long)g_semantic_verify_calls,
           (unsigned long long)g_semantic_verify_mismatches,
           report_path);

    free(rdram);
    return (g_semantic_verify_calls > 0u && g_semantic_verify_mismatches == 0u) ? 0 : 1;
}
