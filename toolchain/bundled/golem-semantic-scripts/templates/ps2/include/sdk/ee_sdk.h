/* Clean-room PS2 EE SDK type declarations and public prototypes (`include/sdk/ee_sdk.h`).
 * Kept under `include/sdk/` so clean-room exports build standalone after `--export-decomp` strips `src/sce/`. */
#ifndef SDK_EE_SDK_H
#define SDK_EE_SDK_H

#include "common.h"

/* VU0 vector / matrix primitives */
typedef f32 sceVu0FVECTOR[4];
typedef s32 sceVu0IVECTOR[4];
typedef f32 sceVu0FMATRIX[4][4];

/* DMAC structs */
typedef struct SceDmaTag {
    u16 qwc;
    u8 mark;
    u8 id;
    struct SceDmaTag *next;
    u32 p[2];
} sceDmaTag;

typedef struct SceDmaChan {
    u32 chcr;
    u32 padr[3];
    void *madr;
    u32 padr2[3];
    u32 qwc;
    u32 padr3[3];
    sceDmaTag *tadr;
    u32 padr4[3];
    sceDmaTag *as0;
    u32 padr5[3];
    sceDmaTag *as1;
    u32 padr6[11];
    u32 sadr;
} sceDmaChan;

/* Graphics / GIF / GS basic handles */
typedef struct SceGifTag {
    u64 nloop_eop;
    u64 regs;
} sceGifTag;

typedef struct SceGsDBuff {
    u64 draw0[8];
    u64 draw1[8];
    u64 clear0[8];
    u64 clear1[8];
} sceGsDBuff;

/* SIF / CDVD / MC / Pad basic descriptors */
typedef struct SceSifClientData {
    u32 serve[8];
} sceSifClientData;

typedef struct SceCdRMode {
    u8 trycount;
    u8 spindlctrl;
    u8 datapattern;
    u8 pad;
} sceCdRMode;

typedef struct SceCdlFILE {
    u32 lsn;
    u32 size;
    char name[16];
    u8 date[8];
} sceCdlFILE;

/* EE Kernel */
s32 CreateThread(void *param);
s32 StartThread(s32 thid, void *arg);
s32 ExitThread(void);
s32 ExitDeleteThread(void);
s32 SleepThread(void);
s32 WakeupThread(s32 thid);
s32 RotateThreadReadyQueue(s32 priority);
s32 GetThreadId(void);
s32 CreateSema(void *param);
s32 DeleteSema(s32 sid);
s32 SignalSema(s32 sid);
s32 WaitSema(s32 sid);
s32 PollSema(s32 sid);
void FlushCache(s32 mode);
void SyncDCache(void *start, void *end);

/* VU0 */
void sceVu0UnitMatrix(sceVu0FMATRIX m);
void sceVu0CopyMatrix(sceVu0FMATRIX m0, const sceVu0FMATRIX m1);
void sceVu0MulMatrix(sceVu0FMATRIX m0, const sceVu0FMATRIX m1, const sceVu0FMATRIX m2);
void sceVu0TransposeMatrix(sceVu0FMATRIX m0, const sceVu0FMATRIX m1);
void sceVu0InversMatrix(sceVu0FMATRIX m0, const sceVu0FMATRIX m1);
void sceVu0ApplyMatrix(sceVu0FVECTOR v0, const sceVu0FMATRIX m, const sceVu0FVECTOR v1);
void sceVu0AddVector(sceVu0FVECTOR v0, const sceVu0FVECTOR v1, const sceVu0FVECTOR v2);
void sceVu0SubVector(sceVu0FVECTOR v0, const sceVu0FVECTOR v1, const sceVu0FVECTOR v2);
void sceVu0ScaleVector(sceVu0FVECTOR v0, const sceVu0FVECTOR v1, f32 s);
void sceVu0Normalize(sceVu0FVECTOR v0, const sceVu0FVECTOR v1);
f32 sceVu0InnerProduct(const sceVu0FVECTOR v0, const sceVu0FVECTOR v1);
void sceVu0OuterProduct(sceVu0FVECTOR v0, const sceVu0FVECTOR v1, const sceVu0FVECTOR v2);

/* DMA / GS */
s32 sceDmaReset(s32 mode);
sceDmaChan *sceDmaGetChan(s32 id);
void sceDmaSend(sceDmaChan *chan, void *tag);
void sceDmaSendN(sceDmaChan *chan, void *addr, s32 size);
s32 sceDmaSync(sceDmaChan *chan, s32 mode, s32 timeout);
void sceGsResetPath(void);
void sceGsResetGraph(s16 mode, s16 inter, s16 omode, s16 ffmode);
s32 sceGsSyncV(s32 mode);
s32 sceGsSyncPath(s32 mode, u16 timeout);
void sceGsSwapDBuff(sceGsDBuff *db, s32 id);

/* SIF / CDVD / MC / Pad / SPU */
void sceSifInitRpc(s32 mode);
s32 sceSifBindRpc(sceSifClientData *cd, u32 sid, u32 mode);
s32 sceSifCallRpc(sceSifClientData *cd, u32 fno, u32 mode, void *send, s32 ssize, void *recv, s32 rsize, void *func, void *para);
s32 sceCdInit(s32 mode);
s32 sceCdSearchFile(sceCdlFILE *fp, const char *name);
s32 sceCdRead(u32 lsn, u32 sectors, void *buf, sceCdRMode *mode);
s32 sceCdSync(s32 mode);
s32 sceMcInit(void);
s32 sceMcGetInfo(s32 port, s32 slot, s32 *type, s32 *free, s32 *format);
s32 sceMcSync(s32 mode, s32 *cmd, s32 *result);
s32 scePadInit(s32 mode);
s32 scePadPortOpen(s32 port, s32 slot, void *addr);
s32 scePadRead(s32 port, s32 slot, u8 *rdata);
s32 sceSdRemoteInit(void);

#endif /* SDK_EE_SDK_H */
