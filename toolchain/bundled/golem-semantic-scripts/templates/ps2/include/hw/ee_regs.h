/* Clean-room PS2 Emotion Engine hardware MMIO register definitions (`include/hw/ee_regs.h`). */
#ifndef HW_EE_REGS_H
#define HW_EE_REGS_H

#include "common.h"

/* Scratchpad RAM (16 KiB) */
#define EE_SPR_BASE         0x70000000u
#define EE_SPR_SIZE         0x00004000u

/* Timer registers */
#define EE_T0_COUNT         (*(volatile u32 *)0x10000000u)
#define EE_T0_MODE          (*(volatile u32 *)0x10000010u)
#define EE_T0_COMP          (*(volatile u32 *)0x10000020u)
#define EE_T0_HOLD          (*(volatile u32 *)0x10000030u)
#define EE_T1_COUNT         (*(volatile u32 *)0x10000800u)
#define EE_T1_MODE          (*(volatile u32 *)0x10000810u)
#define EE_T2_COUNT         (*(volatile u32 *)0x10001000u)
#define EE_T2_MODE          (*(volatile u32 *)0x10001010u)
#define EE_T3_COUNT         (*(volatile u32 *)0x10001800u)
#define EE_T3_MODE          (*(volatile u32 *)0x10001810u)

/* IPU / GIF / VIF hardware control registers */
#define EE_IPU_CMD          (*(volatile u32 *)0x10002000u)
#define EE_IPU_CTRL         (*(volatile u32 *)0x10002010u)
#define EE_IPU_BP           (*(volatile u32 *)0x10002020u)
#define EE_IPU_TOP          (*(volatile u32 *)0x10002030u)

#define EE_GIF_CTRL         (*(volatile u32 *)0x10003000u)
#define EE_GIF_MODE         (*(volatile u32 *)0x10003010u)
#define EE_GIF_STAT         (*(volatile u32 *)0x10003020u)
#define EE_GIF_FIFO         (*(volatile u64 *)0x10006000u)

#define EE_VIF0_STAT        (*(volatile u32 *)0x10003800u)
#define EE_VIF0_FIFO        (*(volatile u64 *)0x10004000u)
#define EE_VIF1_STAT        (*(volatile u32 *)0x10003C00u)
#define EE_VIF1_FIFO        (*(volatile u64 *)0x10005000u)

/* EE DMAC channels (VIF0, VIF1, GIF, toIPU, fromIPU, SIF0, SIF1, SIF2, fromSPR, toSPR) */
#define EE_D0_CHCR          (*(volatile u32 *)0x10008000u)
#define EE_D0_MADR          (*(volatile u32 *)0x10008010u)
#define EE_D0_QWC           (*(volatile u32 *)0x10008020u)
#define EE_D0_TADR          (*(volatile u32 *)0x10008030u)

#define EE_D1_CHCR          (*(volatile u32 *)0x10009000u)
#define EE_D1_MADR          (*(volatile u32 *)0x10009010u)
#define EE_D1_QWC           (*(volatile u32 *)0x10009020u)
#define EE_D1_TADR          (*(volatile u32 *)0x10009030u)

#define EE_D2_CHCR          (*(volatile u32 *)0x1000A000u)
#define EE_D2_MADR          (*(volatile u32 *)0x1000A010u)
#define EE_D2_QWC           (*(volatile u32 *)0x1000A020u)
#define EE_D2_TADR          (*(volatile u32 *)0x1000A030u)

#define EE_D5_CHCR          (*(volatile u32 *)0x1000C000u)
#define EE_D5_MADR          (*(volatile u32 *)0x1000C010u)
#define EE_D5_QWC           (*(volatile u32 *)0x1000C020u)

#define EE_D6_CHCR          (*(volatile u32 *)0x1000C400u)
#define EE_D6_MADR          (*(volatile u32 *)0x1000C410u)
#define EE_D6_QWC           (*(volatile u32 *)0x1000C420u)

#define EE_D8_CHCR          (*(volatile u32 *)0x1000D000u)
#define EE_D8_MADR          (*(volatile u32 *)0x1000D010u)
#define EE_D8_QWC           (*(volatile u32 *)0x1000D020u)
#define EE_D8_SADR          (*(volatile u32 *)0x1000D080u)

#define EE_D9_CHCR          (*(volatile u32 *)0x1000D400u)
#define EE_D9_MADR          (*(volatile u32 *)0x1000D410u)
#define EE_D9_QWC           (*(volatile u32 *)0x1000D420u)
#define EE_D9_SADR          (*(volatile u32 *)0x1000D480u)

#define EE_D_CTRL           (*(volatile u32 *)0x1000E000u)
#define EE_D_STAT           (*(volatile u32 *)0x1000E010u)
#define EE_D_PCR            (*(volatile u32 *)0x1000E020u)
#define EE_D_SQWC           (*(volatile u32 *)0x1000E030u)

/* Interrupt controller */
#define EE_INTC_STAT        (*(volatile u32 *)0x1000F000u)
#define EE_INTC_MASK        (*(volatile u32 *)0x1000F010u)

/* GS privileged registers */
#define EE_GS_PMODE         (*(volatile u64 *)0x12000000u)
#define EE_GS_SMODE1        (*(volatile u64 *)0x12000010u)
#define EE_GS_SMODE2        (*(volatile u64 *)0x12000020u)
#define EE_GS_DISPFB1       (*(volatile u64 *)0x12000070u)
#define EE_GS_DISPLAY1      (*(volatile u64 *)0x12000080u)
#define EE_GS_DISPFB2       (*(volatile u64 *)0x12000090u)
#define EE_GS_DISPLAY2      (*(volatile u64 *)0x120000A0u)
#define EE_GS_BGCOLOR       (*(volatile u64 *)0x120000E0u)
#define EE_GS_CSR           (*(volatile u64 *)0x12001000u)
#define EE_GS_IMR           (*(volatile u64 *)0x12001010u)

#endif /* HW_EE_REGS_H */
