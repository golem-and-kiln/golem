/* The SPU2's output (port/include/port/audio.h), on one of two clocks.

   The game's clock (headless, --audio-dump, --input, --fast, --no-audio, or no sound device): the SPU2
   is rendered up to the current EE time at each vblank, at each of the driver's timer ticks (a kernel
   event) and before each call to the driver, so what the driver reads back (a stream's state, a voice's
   envelope) is as up to date as on the PS2, and the same input gives the same sound to the byte. The
   frames go to the WAV file and, with a window, are queued for the sound device.

   The sound device's clock (a window and a device, none of the above): the IOP side runs on the clock
   it has on the PS2, its own. SDL's audio thread renders the SPU2 when the device asks for sound and
   runs the driver's 240 Hz tick between the frames it renders, so the music and the streams play on
   while the game's thread is held up (a load, a shader built, a host slower than the PS2) instead of
   stopping and starting. The game's calls to the driver take the same lock and happen at the device's
   current frame. What the game reads back then depends on how far the device has played, so a run is
   not repeatable to the frame: the tests use the game's clock. If the device stops asking for sound
   for half a second, the game's clock takes over for the rest of the run. */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "port/audio.h"
#include "port/debug.h"
#include "port/host.h"
#include "port/overlay.h"
#include "port/platform.h"
#include "port/savestate.h"
#include "sd.h"
#include "spu2.h"

#ifdef KF4_HAVE_SDL
#include <SDL.h>
#endif

#ifdef _WIN32
#include <windows.h>
#else
#include <pthread.h>
#endif

void fsiopsnd_reset(void);
uint64_t fsiopsnd_next_tick(void);
void fsiopsnd_tick(uint64_t now);
void fsiopsnd_tick_device(void);
void fsiopsnd_resume_ticks(uint64_t now);

#define CHUNK_FRAMES 512
/* The driver's tick in SPU2 frames: 614448 EE cycles / 3072 = 200 + 1/64 */
#define TICK_FRAMES_X64 12801u

static int initialised;
static int device_clock;      /* the IOP side runs on the sound device's clock */
static int64_t frame_offset;  /* the SPU2 frame at EE time 0, after a change of clock */
static FILE *wav;
static uint32_t wav_frames;
/* the player's volume (port_audio_set_volume), for the sound device only: 0x10000 is the sound as made */
static volatile int32_t device_gain = 0x10000;

/* ---- The lock over the SPU2, libsd and the driver (the game's thread against SDL's audio thread) - */
#ifdef _WIN32
static SRWLOCK audio_lock = SRWLOCK_INIT;
void port_audio_lock(void) {
    AcquireSRWLockExclusive(&audio_lock);
}
void port_audio_unlock(void) {
    ReleaseSRWLockExclusive(&audio_lock);
}
#else
static pthread_mutex_t audio_lock = PTHREAD_MUTEX_INITIALIZER;
void port_audio_lock(void) {
    pthread_mutex_lock(&audio_lock);
}
void port_audio_unlock(void) {
    pthread_mutex_unlock(&audio_lock);
}
#endif

#ifdef KF4_HAVE_SDL
#define DEVICE_START_BYTES (SPU2_RATE * 4u / 10u)
#define DEVICE_MAX_BYTES (SPU2_RATE * 4u / 2u)
#define DEVICE_STALL_MS 500u
#define MOVIE_FIFO_FRAMES 48000u
#define MOVIE_PRIME_FRAMES 3840u /* 80 ms prebuffer keeps the device fed between vblanks */
#define MOVIE_CAP_FRAMES 19200u  /* 400 ms upper bound on EE->device audio lead */

static SDL_AudioDeviceID device;
static int device_playing;          /* the game's clock: the queue has started */
static uint64_t tick_due_x64;       /* the device's clock: the next tick, in 1/64 SPU2 frames */
static volatile uint32_t last_callback;
static int movie_mode;              /* movie audio rendered on EE clock into movie_fifo for device_callback */
static int64_t movie_offset;
static int16_t movie_fifo[MOVIE_FIFO_FRAMES * 2u];
static uint32_t movie_rd;
static uint32_t movie_wr;
static uint32_t movie_avail;
static int movie_primed;
static int stats_on;
static uint32_t stats_time;
static uint32_t stats_min = 0xFFFFFFFFu;
static unsigned stats_dry;
static unsigned stats_drops;
static uint64_t stats_frames;
static double ff_audio_frac;

static void movie_fifo_push(const int16_t *src, int count) {
    uint32_t n = (uint32_t)count;
    uint32_t cap = port_fast_forward() ? (MOVIE_FIFO_FRAMES - 1024u) : MOVIE_CAP_FRAMES;

    if (n >= MOVIE_FIFO_FRAMES) {
        src += (n - MOVIE_FIFO_FRAMES) * 2u;
        n = MOVIE_FIFO_FRAMES;
        movie_rd = 0;
        movie_wr = 0;
        movie_avail = 0;
    }
    if (movie_avail + n > cap) {
        uint32_t drop = movie_avail + n - cap;

        if (drop > movie_avail) {
            drop = movie_avail;
        }
        movie_rd = (movie_rd + drop) % MOVIE_FIFO_FRAMES;
        movie_avail -= drop;
    }
    while (n > 0u) {
        uint32_t chunk = MOVIE_FIFO_FRAMES - movie_wr;

        if (chunk > n) {
            chunk = n;
        }
        memcpy(movie_fifo + movie_wr * 2u, src, (size_t)chunk * 4u);
        src += chunk * 2u;
        movie_wr = (movie_wr + chunk) % MOVIE_FIFO_FRAMES;
        movie_avail += chunk;
        n -= chunk;
    }
    if (movie_avail >= MOVIE_PRIME_FRAMES) {
        movie_primed = 1;
    }
}
#endif

static void wav_put32(uint8_t *p, uint32_t v) {
    p[0] = (uint8_t)v;
    p[1] = (uint8_t)(v >> 8);
    p[2] = (uint8_t)(v >> 16);
    p[3] = (uint8_t)(v >> 24);
}

/* The 44-byte header of 48 kHz 16-bit stereo PCM with `frames` frames. */
static void wav_header(uint8_t header[44], uint32_t frames) {
    uint32_t bytes = frames * 4u;

    memcpy(header, "RIFF\0\0\0\0WAVEfmt \x10\0\0\0\x01\0\x02\0\0\0\0\0\0\0\0\0\x04\0\x10\0data\0\0\0\0", 44);
    wav_put32(header + 4, 36u + bytes);
    wav_put32(header + 24, SPU2_RATE);
    wav_put32(header + 28, SPU2_RATE * 4u);
    wav_put32(header + 40, bytes);
}

/* ---- The player's volume -------------------------------------------------------------------------- */
void port_audio_set_volume(float gain) {
    device_gain = gain <= 0.0f ? 0 : gain >= 1.0f ? 0x10000 : (int32_t)(gain * 65536.0f + 0.5f);
}

#ifdef KF4_HAVE_SDL
/* Scales frames for the device (the WAV dump keeps the sound as made) */
static void apply_volume(int16_t *frames, int count) {
    int32_t gain = device_gain;
    int i;

    if (gain == 0x10000) {
        return;
    }
    for (i = 0; i < count * 2; i++) {
        frames[i] = (int16_t)(((int32_t)frames[i] * gain) >> 16);
    }
}
#endif

/* ---- The device's clock --------------------------------------------------------------------------- */
#ifdef KF4_HAVE_SDL
/* Renders `frames` SPU2 frames into `dst`, servicing 240 Hz driver ticks in lockstep. */
static void render_device_spu2(int16_t *dst, int frames) {
    while (frames > 0) {
        uint64_t now_x64 = spu2_time() * 64u;
        int count = frames;

        if (tick_due_x64 <= now_x64) {
            sd_set_time_render();
            fsiopsnd_tick_device();
            tick_due_x64 += TICK_FRAMES_X64;
            continue;
        }
        if ((tick_due_x64 - now_x64 + 63u) / 64u < (uint64_t)count) {
            count = (int)((tick_due_x64 - now_x64 + 63u) / 64u);
        }
        spu2_render(dst, count);
        port_debug_audio_frames(dst, count); /* F12's last 20 seconds (port/debug/debug.c) */
        dst += count * 2;
        frames -= count;
    }
}

/* SDL's audio thread: the frames the device asks for, with the driver's ticks between them */
static void device_callback(void *user, Uint8 *stream, int length) {
    int16_t *out = (int16_t *)stream;
    int frames = length / 4;
    double speed;
    int ff_audio;

    (void)user;
    port_audio_lock();
    __atomic_store_n(&last_callback, SDL_GetTicks(), __ATOMIC_RELEASE);
    if (!device_clock || port_overlay_paused() || port_cutscene_skip()) {
        port_audio_unlock();
        memset(stream, 0, (size_t)length);
        return;
    }
    speed = port_fast_forward_speed();
    ff_audio = port_fast_forward_audio();
    if (movie_mode) {
        if (speed <= 1.01) {
            int pull_frames = (movie_primed && movie_avail > 0u)
                                  ? (movie_avail < (uint32_t)frames ? (int)movie_avail : frames)
                                  : 0;
            int copied = 0;

            ff_audio_frac = 0.0;
            while (copied < pull_frames) {
                uint32_t chunk = MOVIE_FIFO_FRAMES - movie_rd;

                if (chunk > (uint32_t)(pull_frames - copied)) {
                    chunk = (uint32_t)(pull_frames - copied);
                }
                memcpy(out + copied * 2, movie_fifo + movie_rd * 2u, (size_t)chunk * 4u);
                movie_rd = (movie_rd + chunk) % MOVIE_FIFO_FRAMES;
                movie_avail -= chunk;
                copied += (int)chunk;
            }
            if (pull_frames > 0) {
                apply_volume(out, pull_frames);
                if (pull_frames < frames) {
                    int fade = pull_frames < 32 ? pull_frames : 32;
                    int k;

                    for (k = 0; k < fade; k++) {
                        int32_t scale = ((fade - k) * 256) / (fade + 1);
                        int idx = (pull_frames - fade + k) * 2;
                        out[idx] = (int16_t)((out[idx] * scale) >> 8);
                        out[idx + 1] = (int16_t)((out[idx + 1] * scale) >> 8);
                    }
                }
            }
            if (pull_frames < frames) {
                memset(out + pull_frames * 2, 0, (size_t)(frames - pull_frames) * 4u);
                if (movie_primed) {
                    movie_primed = 0;
                }
            }
        } else {
            double exact = ff_audio_frac + (double)frames * speed;
            int total_src = (int)exact;
            int pull_total;
            int consumed = 0;
            int i;

            if (total_src < frames) {
                total_src = frames;
            }
            if (!movie_primed || movie_avail == 0u) {
                ff_audio_frac = 0.0;
                memset(out, 0, (size_t)frames * 4u);
                port_audio_unlock();
                return;
            }
            if (movie_avail < (uint32_t)total_src) {
                if (movie_avail >= (uint32_t)frames) {
                    total_src = (int)movie_avail;
                    ff_audio_frac = 0.0;
                    pull_total = total_src;
                } else {
                    int pull_frames = (int)movie_avail;
                    int copied = 0;

                    ff_audio_frac = 0.0;
                    while (copied < pull_frames) {
                        uint32_t chunk = MOVIE_FIFO_FRAMES - movie_rd;

                        if (chunk > (uint32_t)(pull_frames - copied)) {
                            chunk = (uint32_t)(pull_frames - copied);
                        }
                        if (ff_audio) {
                            memcpy(out + copied * 2, movie_fifo + movie_rd * 2u, (size_t)chunk * 4u);
                        }
                        movie_rd = (movie_rd + chunk) % MOVIE_FIFO_FRAMES;
                        movie_avail -= chunk;
                        copied += (int)chunk;
                    }
                    if (ff_audio && pull_frames > 0) {
                        int fade = pull_frames < 32 ? pull_frames : 32;
                        int k;

                        apply_volume(out, pull_frames);
                        for (k = 0; k < fade; k++) {
                            int32_t scale = ((fade - k) * 256) / (fade + 1);
                            int idx = (pull_frames - fade + k) * 2;
                            out[idx] = (int16_t)((out[idx] * scale) >> 8);
                            out[idx + 1] = (int16_t)((out[idx + 1] * scale) >> 8);
                        }
                    } else if (pull_frames > 0) {
                        memset(out, 0, (size_t)pull_frames * 4u);
                    }
                    memset(out + pull_frames * 2, 0, (size_t)(frames - pull_frames) * 4u);
                    movie_primed = 0;
                    port_audio_unlock();
                    return;
                }
            } else {
                ff_audio_frac = exact - (double)total_src;
                pull_total = total_src;
            }
            for (i = 0; i < frames; i++) {
                int s0 = (int)((int64_t)i * total_src / frames);
                int s1 = (int)((int64_t)(i + 1) * total_src / frames);
                int span = s0 < pull_total ? (s1 <= pull_total ? s1 : pull_total) - s0 : 0;
                int32_t sum_l = 0, sum_r = 0;
                int k;

                for (k = 0; k < span; k++) {
                    sum_l += movie_fifo[movie_rd * 2u];
                    sum_r += movie_fifo[movie_rd * 2u + 1u];
                    movie_rd = (movie_rd + 1u) % MOVIE_FIFO_FRAMES;
                    consumed++;
                }
                if (ff_audio && span > 0) {
                    out[i * 2] = (int16_t)(sum_l / span);
                    out[i * 2 + 1] = (int16_t)(sum_r / span);
                } else {
                    out[i * 2] = 0;
                    out[i * 2 + 1] = 0;
                }
            }
            movie_avail -= (uint32_t)consumed;
            if (ff_audio && pull_total > 0) {
                apply_volume(out, frames);
            }
        }
        port_audio_unlock();
        return;
    }
    if (speed <= 1.01) {
        ff_audio_frac = 0.0;
        render_device_spu2(out, frames);
        apply_volume(out, frames);
    } else {
        double exact = ff_audio_frac + (double)frames * speed;
        int total_src = (int)exact;
        int16_t scratch[32 * 2];
        int i;

        if (total_src < frames) {
            total_src = frames;
        }
        ff_audio_frac = exact - (double)total_src;
        for (i = 0; i < frames; i++) {
            int s0 = (int)((int64_t)i * total_src / frames);
            int s1 = (int)((int64_t)(i + 1) * total_src / frames);
            int span = s1 - s0;
            int left = span > 0 ? span : 1;
            int32_t sum_l = 0, sum_r = 0;

            while (left > 0) {
                int chunk = left < 32 ? left : 32;
                int k;

                render_device_spu2(scratch, chunk);
                for (k = 0; k < chunk; k++) {
                    sum_l += scratch[k * 2];
                    sum_r += scratch[k * 2 + 1];
                }
                left -= chunk;
            }
            if (ff_audio) {
                int denom = span > 0 ? span : 1;
                out[i * 2] = (int16_t)(sum_l / denom);
                out[i * 2 + 1] = (int16_t)(sum_r / denom);
            } else {
                out[i * 2] = 0;
                out[i * 2 + 1] = 0;
            }
        }
        if (ff_audio) {
            apply_volume(out, frames);
        }
    }
    port_audio_unlock();
}

/* The device stopped asking for sound: the game's clock from here, from the frame the SPU2 is at */
static void fall_back_to_game_clock(void) {
    port_audio_lock();
    device_clock = 0;
    __atomic_store_n(&movie_mode, 0, __ATOMIC_RELEASE);
    movie_rd = movie_wr = movie_avail = 0;
    movie_primed = 0;
    sd_set_clock(0, frame_offset = (int64_t)spu2_time() - (int64_t)(port_ee_cycles() / AUDIO_EE_CYCLES_PER_FRAME));
    fsiopsnd_resume_ticks(port_ee_cycles());
    port_audio_unlock();
    SDL_CloseAudioDevice(device);
    device = 0;
    fprintf(stderr, "[audio] the sound device stopped asking for sound; the sound now follows the game's clock, "
                    "without a device\n");
}
#endif

static void open_outputs(void) {
    if (port_options.audio_dump != NULL) {
        uint8_t header[44];

        wav = fopen(port_options.audio_dump, "wb");
        if (wav == NULL) {
            fprintf(stderr, "[audio] cannot write %s\n", port_options.audio_dump);
            exit(2);
        }
        wav_header(header, 0);
        fwrite(header, 1, sizeof(header), wav);
    }
#ifdef KF4_HAVE_SDL
    stats_on = getenv("KF4_AUDIO_STATS") != NULL;
    if (!port_options.headless && !port_options.no_audio) {
        SDL_AudioSpec want;
        SDL_AudioSpec have;
        int pull = (port_options.audio_dump == NULL && port_options.input == NULL && !port_options.fast &&
                    port_options.record_input == NULL) ||
                   getenv("KF4_AUDIO_DEVICE_CLOCK") != NULL;

        if (SDL_InitSubSystem(SDL_INIT_AUDIO) != 0) {
            fprintf(stderr, "[audio] no sound: %s\n", SDL_GetError());
            return;
        }
        memset(&want, 0, sizeof(want));
        want.freq = SPU2_RATE;
        want.format = AUDIO_S16LSB;
        want.channels = 2;
        want.samples = 1024;
        want.callback = pull ? device_callback : NULL;
        device = SDL_OpenAudioDevice(NULL, 0, &want, &have, 0);
        if (device == 0) {
            fprintf(stderr, "[audio] no sound device: %s\n", SDL_GetError());
            return;
        }
        if (pull) {
            device_clock = 1;
            sd_set_clock(1, 0);
            tick_due_x64 = TICK_FRAMES_X64;
            __atomic_store_n(&last_callback, SDL_GetTicks(), __ATOMIC_RELEASE);
            SDL_PauseAudioDevice(device, 0);
        }
    }
#endif
}

/* The game's clock: frames to the WAV file and the device's queue */
static void output(const int16_t *frames, int count) {
    if (wav != NULL) {
        fwrite(frames, 4, (size_t)count, wav);
        wav_frames += (uint32_t)count;
    }
#ifdef KF4_HAVE_SDL
    if (device != 0) {
        Uint32 queued = SDL_GetQueuedAudioSize(device);

        if (stats_on) {
            uint32_t now = SDL_GetTicks();

            if (device_playing && queued < stats_min) {
                stats_min = queued;
            }
            stats_frames += (uint64_t)count;
            if (now - stats_time >= 1000) {
                fprintf(stderr, "[audio] game clock: %.1f%% of real time made, queue min %u ms, ran dry %u, dropped %u\n",
                        100.0 * (double)stats_frames / ((now - stats_time) * 48.0),
                        stats_min == 0xFFFFFFFFu ? 0u : stats_min / 192u, stats_dry, stats_drops);
                stats_time = now;
                stats_min = 0xFFFFFFFFu;
                stats_dry = stats_drops = 0;
                stats_frames = 0;
            }
        }
        if (device_playing && queued == 0) {
            /* ran dry: wait to have 100 ms again */
            stats_dry++;
            SDL_PauseAudioDevice(device, 1);
            device_playing = 0;
        } else if (queued > DEVICE_MAX_BYTES) {
            stats_drops++;
            SDL_ClearQueuedAudio(device);
        }
        if (device_gain != 0x10000) {
            int16_t scaled[CHUNK_FRAMES * 2];

            if (count > CHUNK_FRAMES) {
                count = CHUNK_FRAMES;
            }
            memcpy(scaled, frames, (size_t)count * 4u);
            apply_volume(scaled, count);
            SDL_QueueAudio(device, scaled, (Uint32)count * 4u);
        } else {
            SDL_QueueAudio(device, frames, (Uint32)count * 4u);
        }
        if (!device_playing && SDL_GetQueuedAudioSize(device) >= DEVICE_START_BYTES) {
            SDL_PauseAudioDevice(device, 0);
            device_playing = 1;
        }
    }
#endif
}

void port_audio_finish(void) {
    if (wav != NULL) {
        uint8_t header[44];

        wav_header(header, wav_frames);
        fseek(wav, 0, SEEK_SET);
        fwrite(header, 1, sizeof(header), wav);
        fclose(wav);
        wav = NULL;
    }
#ifdef KF4_HAVE_SDL
    if (device != 0) {
        SDL_CloseAudioDevice(device);
        device = 0;
    }
#endif
}

void port_audio_init(void) {
    spu2_reset();
    port_audio_load_libsd();
    sd_reset();
    fsiopsnd_reset();
    open_outputs();
    initialised = 1;
    atexit(port_audio_finish);
}

int port_audio_device_clock(void) {
    return device_clock;
}

void port_audio_sync(uint64_t now) {
    int64_t target;
    int16_t chunk[CHUNK_FRAMES * 2];

    if (!initialised) {
        return;
    }
#ifdef KF4_HAVE_SDL
    if (device_clock) {
        int32_t since = (int32_t)(SDL_GetTicks() - __atomic_load_n(&last_callback, __ATOMIC_ACQUIRE));

        if (since > (int32_t)DEVICE_STALL_MS) {
            fall_back_to_game_clock();
        } else {
            int playing = port_movie_playing();

            if (playing || __atomic_load_n(&movie_mode, __ATOMIC_ACQUIRE)) {
                port_audio_lock();
                if (playing && !movie_mode) {
                    __atomic_store_n(&movie_mode, 1, __ATOMIC_RELEASE);
                    movie_rd = movie_wr = movie_avail = 0;
                    movie_primed = 0;
                    movie_offset = (int64_t)spu2_time() - (int64_t)(now / AUDIO_EE_CYCLES_PER_FRAME);
                    sd_set_clock(0, movie_offset);
                    fsiopsnd_resume_ticks(now);
                } else if (!playing && movie_mode) {
                    __atomic_store_n(&movie_mode, 0, __ATOMIC_RELEASE);
                    movie_rd = movie_wr = movie_avail = 0;
                    movie_primed = 0;
                    sd_set_clock(1, 0);
                    tick_due_x64 = spu2_time() * 64u + TICK_FRAMES_X64;
                }
                if (movie_mode) {
                    target = (int64_t)(now / AUDIO_EE_CYCLES_PER_FRAME) + movie_offset;
                    while ((int64_t)spu2_time() < target) {
                        int64_t left = target - (int64_t)spu2_time();
                        int count = left < CHUNK_FRAMES ? (int)left : CHUNK_FRAMES;

                        spu2_render(chunk, count);
                        port_debug_audio_frames(chunk, count);
                        if (wav != NULL) {
                            fwrite(chunk, 4, (size_t)count, wav);
                            wav_frames += (uint32_t)count;
                        }
                        movie_fifo_push(chunk, count);
                    }
                    port_audio_unlock();
                    return;
                }
                port_audio_unlock();
            }
            if (stats_on && SDL_GetTicks() - stats_time >= 1000) {
                fprintf(stderr, "[audio] device clock: SPU2 at %.2f s, game at %.2f s\n", spu2_time() / 48000.0,
                        (double)now / 147456000.0);
                stats_time = SDL_GetTicks();
            }
            return;
        }
    }
#endif
    target = (int64_t)(now / AUDIO_EE_CYCLES_PER_FRAME) + frame_offset;
    while ((int64_t)spu2_time() < target) {
        int64_t left = target - (int64_t)spu2_time();
        int count = left < CHUNK_FRAMES ? (int)left : CHUNK_FRAMES;

        spu2_render(chunk, count);
        port_debug_audio_frames(chunk, count);
        output(chunk, count);
    }
}

uint64_t port_audio_next_event(void) {
    if (!initialised) {
        return UINT64_MAX;
    }
#ifdef KF4_HAVE_SDL
    if (device_clock && !__atomic_load_n(&movie_mode, __ATOMIC_ACQUIRE)) {
        return UINT64_MAX;
    }
#endif
    return fsiopsnd_next_tick();
}

void port_audio_event(uint64_t now) {
    port_audio_sync(now);
#ifdef KF4_HAVE_SDL
    if (device_clock) {
        port_audio_lock();
        fsiopsnd_tick(now);
        port_audio_unlock();
        return;
    }
#endif
    fsiopsnd_tick(now);
}

/* ---- Save states -------------------------------------------------------------------------------
   The SPU2 (ico-audio's, saved whole with the program's image) and the driver come back as they were;
   this is the clock between them and the EE. The clock is this run's own: a state taken on the
   game's clock goes on on the device's, and the other way round, from where the SPU2 and the
   driver's next tick were. */
void port_audio_state(PortStateIo *io) {
    int state_device_clock = device_clock;
    int64_t state_frame_offset = frame_offset;
    uint64_t state_tick_due_x64 = 0;
    uint64_t now = port_ee_cycles();

#ifdef KF4_HAVE_SDL
    state_tick_due_x64 = tick_due_x64;
#endif
    PORT_STATE(io, state_device_clock);
    PORT_STATE(io, state_frame_offset);
    PORT_STATE(io, state_tick_due_x64);
    if (!io->loading) {
        return;
    }
#ifdef KF4_HAVE_SDL
    __atomic_store_n(&movie_mode, 0, __ATOMIC_RELEASE);
    movie_rd = movie_wr = movie_avail = 0;
    movie_primed = 0;
    ff_audio_frac = 0.0;
#endif
    if (!device_clock) {
        frame_offset = state_device_clock ? (int64_t)spu2_time() - (int64_t)(now / AUDIO_EE_CYCLES_PER_FRAME)
                                          : state_frame_offset;
        sd_set_clock(0, frame_offset);
        if (state_device_clock) {
            fsiopsnd_resume_ticks(now);
        }
        return;
    }
#ifdef KF4_HAVE_SDL
    if (state_device_clock) {
        tick_due_x64 = state_tick_due_x64;
    } else {
        uint64_t next = fsiopsnd_next_tick();
        uint64_t ahead = next != UINT64_MAX && next > now ? next - now : 0;

        tick_due_x64 = spu2_time() * 64u + (ahead * 64u + AUDIO_EE_CYCLES_PER_FRAME - 1) / AUDIO_EE_CYCLES_PER_FRAME;
    }
    sd_set_clock(1, 0);
#endif
}
