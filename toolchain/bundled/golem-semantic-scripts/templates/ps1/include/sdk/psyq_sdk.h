/* Clean-room PS1 Psy-Q SDK type declarations & public prototypes (`include/sdk/psyq_sdk.h`).
 * Kept under `include/sdk/` so clean-room exports build standalone after `--export-decomp` strips `src/psyq/`. */
#ifndef SDK_PSYQ_SDK_H
#define SDK_PSYQ_SDK_H

#include "common.h"

typedef struct SVECTOR {
    s16 vx;
    s16 vy;
    s16 vz;
    s16 pad;
} SVECTOR;

typedef struct VECTOR {
    s32 vx;
    s32 vy;
    s32 vz;
    s32 pad;
} VECTOR;

typedef struct MATRIX {
    s16 m[3][3];
    s32 t[3];
} MATRIX;

typedef struct RECT {
    s16 x;
    s16 y;
    s16 w;
    s16 h;
} RECT;

typedef struct DISPENV {
    RECT disp;
    RECT screen;
    u8 isinter;
    u8 isrgb24;
    u8 pad0;
    u8 pad1;
} DISPENV;

typedef struct DRAWENV {
    RECT clip;
    s16 ofs[2];
    RECT tw;
    u16 tpage;
    u8 dtd;
    u8 dfe;
    u8 isbg;
    u8 r0;
    u8 g0;
    u8 b0;
    u8 dr_env[64];
} DRAWENV;

typedef struct POLY_F4 {
    u32 tag;
    u8 r0, g0, b0, code;
    s16 x0, y0;
    s16 x1, y1;
    s16 x2, y2;
    s16 x3, y3;
} POLY_F4;

typedef struct POLY_FT4 {
    u32 tag;
    u8 r0, g0, b0, code;
    s16 x0, y0;
    u8 u0, v0;
    u16 clut;
    s16 x1, y1;
    u8 u1, v1;
    u16 tpage;
    s16 x2, y2;
    u8 u2, v2;
    u16 pad1;
    s16 x3, y3;
    u8 u3, v3;
    u16 pad2;
} POLY_FT4;

typedef struct SPRT {
    u32 tag;
    u8 r0, g0, b0, code;
    s16 x0, y0;
    u8 u0, v0;
    u16 clut;
    s16 w, h;
} SPRT;

typedef struct CdlLOC {
    u8 minute;
    u8 second;
    u8 sector;
    u8 track;
} CdlLOC;

typedef struct CdlFILE {
    CdlLOC pos;
    u32 size;
    char name[16];
} CdlFILE;

s32 ResetGraph(s32 mode);
void SetGraphDebug(s32 level);
s32 DrawSync(s32 mode);
s32 VSync(s32 mode);
void SetDispMask(s32 mask);
DISPENV *PutDispEnv(DISPENV *env);
DRAWENV *PutDrawEnv(DRAWENV *env);
u32 *ClearOTagR(u32 *ot, s32 n);
void DrawOTag(u32 *p);
s32 ClearImage(RECT *rect, u8 r, u8 g, u8 b);
s32 LoadImage(RECT *rect, u32 *p);
void InitGeom(void);
void SetGeomOffset(s32 ofx, s32 ofy);
void SetGeomScreen(s32 h);
void SetRotMatrix(MATRIX *m);
void SetTransMatrix(MATRIX *m);

s32 CdInit(void);
CdlFILE *CdSearchFile(CdlFILE *fp, char *name);
s32 CdControl(u8 com, u8 *param, u8 *result);
s32 CdRead(s32 sectors, u32 *buf, s32 mode);
s32 CdReadSync(s32 mode, u8 *result);

void SpuInit(void);
void SpuSetCommonAttr(void *attr);
u32 SpuSetKey(s32 on_off, u32 voice_bit);
void PadInit(s32 mode);
u32 PadRead(s32 id);

#endif /* SDK_PSYQ_SDK_H */
