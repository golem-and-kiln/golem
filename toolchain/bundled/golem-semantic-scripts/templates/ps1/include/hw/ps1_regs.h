/* Clean-room PS1 PlayStation hardware MMIO register definitions (`include/hw/ps1_regs.h`). */
#ifndef HW_PS1_REGS_H
#define HW_PS1_REGS_H

#include "common.h"

/* Scratchpad (1 KiB D-Cache) */
#define PS1_SCRATCH_BASE    0x1F800000u

/* Interrupt Controller */
#define PS1_I_STAT          (*(volatile u32 *)0x1F801070u)
#define PS1_I_MASK          (*(volatile u32 *)0x1F801074u)

/* DMA Controller */
#define PS1_D2_MADR         (*(volatile u32 *)0x1F8010A0u)
#define PS1_D2_BCR          (*(volatile u32 *)0x1F8010A4u)
#define PS1_D2_CHCR         (*(volatile u32 *)0x1F8010A8u)
#define PS1_D6_MADR         (*(volatile u32 *)0x1F8010E0u)
#define PS1_D6_BCR          (*(volatile u32 *)0x1F8010E4u)
#define PS1_D6_CHCR         (*(volatile u32 *)0x1F8010E8u)
#define PS1_DPCR            (*(volatile u32 *)0x1F8010F0u)
#define PS1_DICR            (*(volatile u32 *)0x1F8010F4u)

/* GPU */
#define PS1_GPU_GP0         (*(volatile u32 *)0x1F801810u)
#define PS1_GPU_GP1         (*(volatile u32 *)0x1F801814u)

/* CD-ROM */
#define PS1_CDROM_REG0      (*(volatile u8 *)0x1F801800u)
#define PS1_CDROM_REG1      (*(volatile u8 *)0x1F801801u)
#define PS1_CDROM_REG2      (*(volatile u8 *)0x1F801802u)
#define PS1_CDROM_REG3      (*(volatile u8 *)0x1F801803u)

/* SPU */
#define PS1_SPU_MAIN_VOL_L  (*(volatile s16 *)0x1F801D80u)
#define PS1_SPU_MAIN_VOL_R  (*(volatile s16 *)0x1F801D82u)
#define PS1_SPU_CNT         (*(volatile u16 *)0x1F801DAAu)
#define PS1_SPU_STAT        (*(volatile u16 *)0x1F801DAEu)

#endif /* HW_PS1_REGS_H */
