/* Clean-room N64 RCP hardware MMIO register definitions (`include/hw/n64_regs.h`). */
#ifndef HW_N64_REGS_H
#define HW_N64_REGS_H

#include "common.h"

/* MIPS Interface (MI) */
#define N64_MI_MODE_REG     (*(volatile u32 *)0xA4300000u)
#define N64_MI_VERSION_REG  (*(volatile u32 *)0xA4300004u)
#define N64_MI_INTR_REG     (*(volatile u32 *)0xA4300008u)
#define N64_MI_INTR_MASK    (*(volatile u32 *)0xA430000Cu)

/* Video Interface (VI) */
#define N64_VI_CONTROL_REG  (*(volatile u32 *)0xA4400000u)
#define N64_VI_ORIGIN_REG   (*(volatile u32 *)0xA4400004u)
#define N64_VI_WIDTH_REG    (*(volatile u32 *)0xA4400008u)
#define N64_VI_V_INTR_REG   (*(volatile u32 *)0xA440000Cu)
#define N64_VI_V_CURRENT    (*(volatile u32 *)0xA4400010u)

/* Audio Interface (AI) */
#define N64_AI_DRAM_ADDR    (*(volatile u32 *)0xA4500000u)
#define N64_AI_LEN_REG      (*(volatile u32 *)0xA4500004u)
#define N64_AI_CONTROL_REG  (*(volatile u32 *)0xA4500008u)
#define N64_AI_STATUS_REG   (*(volatile u32 *)0xA450000Cu)
#define N64_AI_DACRATE_REG  (*(volatile u32 *)0xA4500010u)
#define N64_AI_BITRATE_REG  (*(volatile u32 *)0xA4500014u)

/* Peripheral Interface (PI) */
#define N64_PI_DRAM_ADDR    (*(volatile u32 *)0xA4600000u)
#define N64_PI_CART_ADDR    (*(volatile u32 *)0xA4600004u)
#define N64_PI_RD_LEN_REG   (*(volatile u32 *)0xA4600008u)
#define N64_PI_WR_LEN_REG   (*(volatile u32 *)0xA460000Cu)
#define N64_PI_STATUS_REG   (*(volatile u32 *)0xA4600010u)

/* Signal Processor (SP) & Display Processor (DP) */
#define N64_SP_MEM_ADDR     (*(volatile u32 *)0xA4040000u)
#define N64_SP_DRAM_ADDR    (*(volatile u32 *)0xA4040004u)
#define N64_SP_STATUS_REG   (*(volatile u32 *)0xA4040010u)
#define N64_DPC_START_REG   (*(volatile u32 *)0xA4100000u)
#define N64_DPC_END_REG     (*(volatile u32 *)0xA4100004u)
#define N64_DPC_STATUS_REG  (*(volatile u32 *)0xA410000Cu)

#endif /* HW_N64_REGS_H */
