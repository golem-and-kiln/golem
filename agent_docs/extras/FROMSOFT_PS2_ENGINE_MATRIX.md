# FromSoftware PS2 Clean-Room Engine Matrix

**Generated:** 2026-11-25 16:59 UTC  
**Clean-Room Guarantee:** Generated strictly from `shared_library` clean-room signatures, `.rodata` string anchors, and disc `.IRX` filenames. Zero retail code bytes stored.

---

## 1. Four-Title Comparison

| Title | Year | Boot ELF | SDK | `.text` | `klib` | SDK 2.2 / ICO | SDK `.rodata` | FromSoft Code | FromSoft `.rodata` | Unique VA Hits |
| :--- | ---: | :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Eternal Ring | 2000 | `SLUS_200.15` | 1.6.x (IOPRP165) | 961 KB | 137 | 272 / 308 | 111 | 72 | 31 | **532** |
| Armored Core 2 | 2000 | `SLUS_200.14` | 1.6.5 (IOPRP165) | 1690 KB | 137 | 279 / 327 | 111 | 69 | 29 | **547** |
| King's Field IV | 2001 | `SLUS_203.18` | 2.2.4 (IOPRP224) | 1318 KB | 137 | 505 / 536 | 115 | 177 | 126 | **876** |
| Shadow Tower Abyss | 2003 | `SLPS_252.17` | 2.5.0 (IOPRP250) | 1032 KB | 138 | 301 / 306 | 107 | 2 | 18 | **452** |

## 2. Shared FromSoftware Engine Functions (Relocation-Masked Matches)

- **Matched in all 4 titles (0):** none
- **Matched in 3 of 4 titles (67):** `Debug_PrintVector4`, `Display_SwapMainBuffer`, `DrawEnv_PutScreen`, `File_Open`, `File_OpenUnflagged`, `GsPacket_AddBitbltbuf`, `GsPacket_AddClamp`, `GsPacket_AddColorSprite`, `GsPacket_AddDmaTag`, `GsPacket_AddFrame`, `GsPacket_AddGifTag`, `GsPacket_AddPrim`, `GsPacket_AddPrmode`, `GsPacket_AddPrmodecont`, `GsPacket_AddReg`, `GsPacket_AddRgbaq`, `GsPacket_AddScissor`, `GsPacket_AddTest`, `GsPacket_AddTex0`, `GsPacket_AddTex1`, `GsPacket_AddTexflush`, `GsPacket_AddTexturedSprite`, `GsPacket_AddTrxdir`, `GsPacket_AddTrxpos`, `GsPacket_AddTrxreg`, `GsPacket_AddUv`, `GsPacket_AddXyOffset`, `GsPacket_AddXyz2`, `Memory_ClearWords`, `Memory_CopyWords`, `MovieAudio_BeginPut`, `MovieAudio_EndPut`, `MovieDisplay_Clear`, `MovieOut_DropOldest`, `MovieOut_GetWriteSlot`, `MovieReadBuf_BeginPut`, `MovieReadBuf_EndGet`, `MovieReadBuf_EndPut`, `MovieStream_BeginPut`, `MovieStream_EndPut`, `MovieStream_Flush`, `MovieStream_GetBlockIndex`, `MovieStream_GetCount`, `MovieStream_IsActive`, `MovieStream_PutStamp`, `MovieStream_StopDma`, `MovieStream_TrimStamps`, `MovieVideo_DecodeAll`, `MovieVideo_Delete`, `MovieVideo_Flush`, `MovieVideo_GetInputCount`, `MovieVideo_GetInputSpace`, `MovieVideo_Init`, `MovieVideo_IsFlushed`, `MovieVideo_Main`, `MovieVideo_PutStamp`, `Movie_AudioCallback`, `Movie_HeapInit`, `Movie_OnMpegNoData`, `Movie_OnMpegTimeStamp`, `Movie_SendToIop`, `Movie_SetDmaTag`, `Texture_UploadChunk`, `Texture_UploadTable`, `Timer_CountOverflow`, `Timer_GetTicks`, `Timer_Setup`
- **Matched in 2 of 4 titles (3):** `Texture_SendTexFlush`, `Vram_RestoreTexturePages`, `Vram_SaveTexturePages`

## 3. Shared IOP `.IRX` Modules

- `FSIOPSND.IRX` (3/4): Eternal Ring, Armored Core 2, King's Field IV
- `LIBSD.IRX` (3/4): Eternal Ring, Armored Core 2, King's Field IV
- `MCMAN.IRX` (3/4): Eternal Ring, Armored Core 2, King's Field IV
- `MCSERV.IRX` (3/4): Eternal Ring, Armored Core 2, King's Field IV
- `MODHSYN.IRX` (3/4): Eternal Ring, Armored Core 2, King's Field IV
- `MODMIDI.IRX` (3/4): Eternal Ring, Armored Core 2, King's Field IV
- `PADMAN.IRX` (3/4): Eternal Ring, Armored Core 2, King's Field IV
- `SDRDRV.IRX` (3/4): Eternal Ring, Armored Core 2, King's Field IV
- `SIO2MAN.IRX` (3/4): Eternal Ring, Armored Core 2, King's Field IV
- `FSIOPUMS.IRX` (1/4): Armored Core 2
- `FSIOPUSB.IRX` (1/4): Armored Core 2
- `ILINK.IRX` (1/4): Armored Core 2
- `ILINK2.IRX` (1/4): Armored Core 2
- `ILSAMPLE.IRX` (1/4): Armored Core 2
- `ILSOCK.IRX` (1/4): Armored Core 2
- `MEM2MB.IRX` (1/4): Armored Core 2
- `MODDELAY.IRX` (1/4): Armored Core 2
- `MODMONO.IRX` (1/4): Armored Core 2
- `MODMSIN.IRX` (1/4): Armored Core 2
- `MODSSYN.IRX` (1/4): Armored Core 2
- `MTAPMAN.IRX` (1/4): Armored Core 2
- `RSPU2DRV.IRX` (1/4): Armored Core 2
- `USBD.IRX` (1/4): Armored Core 2

## 4. Year-2000 Launch Twins (`Eternal Ring` ↔ `Armored Core 2`, SDK `1.6.5`)

- **Shared FromSoft engine functions matched in both:** `69`
- **Shared Sony SDK `.rodata` anchors:** `111` (`Eternal Ring`) vs `111` (`Armored Core 2`)
- **Shared FromSoft sound driver:** Both ship `FSIOPSND.IRX` alongside `IOPRP165.IMG` (`LIBSD`, `MODHSYN`, `MODMIDI`, `SDRDRV`).
