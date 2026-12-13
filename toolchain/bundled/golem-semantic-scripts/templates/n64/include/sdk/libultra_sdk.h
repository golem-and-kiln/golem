/* Clean-room N64 libultra type declarations & public prototypes (`include/sdk/libultra_sdk.h`).
 * Kept under `include/sdk/` so clean-room exports build standalone after `--export-decomp` strips `src/libultra/`. */
#ifndef SDK_LIBULTRA_SDK_H
#define SDK_LIBULTRA_SDK_H

#include "common.h"

typedef void *OSMesg;
typedef s32 OSPri;
typedef s32 OSId;
typedef u64 OSTime;

typedef struct OSMesgQueue {
    void *mtqueue;
    void *fullqueue;
    s32 validCount;
    s32 first;
    s32 msgCount;
    OSMesg *msg;
} OSMesgQueue;

typedef struct OSThread {
    struct OSThread *next;
    OSPri priority;
    struct OSThread **queue;
    struct OSThread *tlnext;
    u16 state;
    u16 flags;
    OSId id;
    s32 fp;
} OSThread;

typedef struct OSTimer {
    struct OSTimer *next;
    struct OSTimer *prev;
    OSTime interval;
    OSTime value;
    OSMesgQueue *mq;
    OSMesg msg;
} OSTimer;

typedef struct OSContStatus {
    u16 type;
    u8 status;
    u8 errno_;
} OSContStatus;

typedef struct OSContPad {
    u16 button;
    s8 stick_x;
    s8 stick_y;
    u8 errno_;
} OSContPad;

typedef struct OSPfs {
    s32 status;
    OSMesgQueue *queue;
    s32 channel;
    u8 id[32];
    u8 label[32];
    s32 version;
    s32 dir_size;
    s32 inode_table;
    s32 minode_table;
    s32 dir_table;
    s32 inode_start_page;
    u8 banks;
    u8 activebank;
} OSPfs;

typedef union Gfx {
    struct {
        u32 w0;
        u32 w1;
    } words;
    u64 force_structure_alignment;
} Gfx;

typedef struct Mtx {
    s32 m[4][4];
} Mtx;

typedef struct Vtx {
    s16 ob[3];
    u16 flag;
    s16 tc[2];
    u8 cn[4];
} Vtx;

void osCreateThread(OSThread *t, OSId id, void (*entry)(void *), void *arg, void *sp, OSPri pri);
void osStartThread(OSThread *t);
void osStopThread(OSThread *t);
void osSetThreadPri(OSThread *t, OSPri pri);
OSPri osGetThreadPri(OSThread *t);
void osCreateMesgQueue(OSMesgQueue *mq, OSMesg *msg, s32 msgCount);
s32 osSendMesg(OSMesgQueue *mq, OSMesg msg, s32 flags);
s32 osRecvMesg(OSMesgQueue *mq, OSMesg *msg, s32 flags);
void osSetEventMesg(u32 e, OSMesgQueue *mq, OSMesg m);
OSTime osGetTime(void);
u32 osGetCount(void);
void osWritebackDCache(void *vaddr, s32 nbytes);
void osWritebackDCacheAll(void);
void osInvalDCache(void *vaddr, s32 nbytes);
void osInvalICache(void *vaddr, s32 nbytes);
s32 osPiStartDma(void *mb, s32 priority, s32 direction, u32 devAddr, void *dramAddr, u32 size, OSMesgQueue *mq);
s32 osContInit(OSMesgQueue *mq, u8 *bitpattern, OSContStatus *status);
s32 osContStartReadData(OSMesgQueue *mq);
void osContGetReadData(OSContPad *pad);
s32 osPfsInitPak(OSMesgQueue *mq, OSPfs *pfs, s32 channel);
s32 osMotorInit(OSMesgQueue *mq, OSPfs *pfs, s32 channel);
s32 osMotorStart(OSPfs *pfs);
s32 osMotorStop(OSPfs *pfs);
void osViSetMode(void *mode);
void osViSwapBuffer(void *frameBufPtr);
void osViBlack(u8 active);
s32 osAiSetFrequency(u32 frequency);
s32 osAiSetNextBuffer(void *bufPtr, u32 size);

void guOrthoF(f32 mf[4][4], f32 l, f32 r, f32 b, f32 t, f32 n, f32 f, f32 scale);
void guPerspectiveF(f32 mf[4][4], u16 *perspNorm, f32 fovy, f32 aspect, f32 near_z, f32 far_z, f32 scale);
void guLookAtF(f32 mf[4][4], f32 xEye, f32 yEye, f32 zEye, f32 xAt, f32 yAt, f32 zAt, f32 xUp, f32 yUp, f32 zUp);
void guMtxIdentF(f32 mf[4][4]);
void guMtxF2L(f32 mf[4][4], Mtx *m);

#endif /* SDK_LIBULTRA_SDK_H */
