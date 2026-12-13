/* Compact bug-report media writers (port/debug/bug_media.c).
   Self-contained pure C11 encoders with zero third-party dependencies:
   - Baseline JPEG screenshot writer with aspect-preserving downscale and size budget
   - 24 kHz stereo Microsoft IMA ADPCM WAV writer with leading-silence trimming */
#ifndef PORT_BUG_MEDIA_H
#define PORT_BUG_MEDIA_H

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* Write an RGBA8888 (R=byte0, G=byte1, B=byte2) frame as a baseline JPEG to `path`.
   Downscales preserving aspect ratio if larger than max_w x max_h (0 = no cap).
   If max_bytes > 0 and output exceeds max_bytes, retries at lower quality / half size. */
int port_bug_write_jpeg(const char *path, const uint32_t *rgba, uint32_t width, uint32_t height,
                        uint32_t max_w, uint32_t max_h, int quality, size_t max_bytes);

/* Write a compact 24 kHz stereo IMA ADPCM WAV (format 0x0011) from 48 kHz interleaved
   stereo int16 PCM, keeping at most `max_seconds` from the tail and trimming excess
   leading silence (> 0.5 s). */
int port_bug_write_ima_adpcm_wav(const char *path, const int16_t *stereo_48k, uint32_t frames_48k,
                                 uint32_t max_seconds);

#ifdef __cplusplus
}
#endif

#endif
