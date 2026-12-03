---
dewey_code: "311"
game_id: "far_cry"
shelf_tier: "300"
doc_kind: "mechanical_atlas"
domain_id: "lua_vm_bridge"
title: "311 — CryEngine 1 C++ to Lua 4.0 Complete API Bible"
summary: "Zero-token exhaustive extraction of all 893 C++ REG_FUNC / RegisterFunction Lua bindings and 480 injected globals across CryEngine 1.34."
tags: ["Crytek", "Ubisoft", "2004", "PC", "Win32-x86", "MSVC-7.1", "Direct3D-9", "OpenGL", "CryEngine", "CryEngine-1", "CryEngine-1.34", "CryPhysics"]
---

# 311 — CryEngine 1 C++ to Lua 4.0 Complete API Bible

> **Auto-Generated Ground-Truth Reference (`codex_builder.py`)**
> Every C++ `REG_FUNC` / `RegisterFunction` binding across `CryGame` (`mod_sdk`) and all 22 `CryEngine 1.34` modules (`reference_src`).
> For instant filtered queries, run:
> `python "R:\AI Coding\Decompilation\PC Games\utilities\scripts\codex\codex_query.py" --lua-api <Name>`

## Namespace Summary

| Lua Namespace / Handle | C++ Wrapper Class | Bound Methods |
| :--- | :--- | ---: |
| `AI` | `CScriptObjectAI` | 30 |
| `Boids` | `CScriptObjectBoids` | 9 |
| `CHTTPDownloader` | `CHTTPDownloader` | 6 |
| `Client` | `CScriptObjectClient` | 18 |
| `Game` | `CScriptObjectGame` | 116 |
| `Input` | `CScriptObjectInput` | 33 |
| `Language` | `CScriptObjectLanguage` | 2 |
| `Movie` | `CScriptObjectMovie` | 6 |
| `NewUbisoftClient` | `CScriptObjectNewUbisoftClient` | 11 |
| `Particle` | `CScriptObjectParticle` | 6 |
| `Renderer` | `CScriptObjectRenderer` | 3 |
| `Script` | `CScriptObjectScript` | 7 |
| `Server` | `CScriptObjectServer` | 25 |
| `Sound` | `CScriptObjectSound` | 40 |
| `System` | `CScriptObjectSystem` | 103 |
| `_class` | `_class` | 1 |
| `advcam.cnt` | `CScriptObjectAdvCamSystem` | 6 |
| `entity` | `CScriptObjectEntity` | 143 |
| `player.cnt` | `CScriptObjectPlayer` | 85 |
| `serverslot` | `CScriptObjectServerSlot` | 18 |
| `spectator.cnt` | `CScriptObjectSpectator` | 2 |
| `stm` | `CScriptObjectStream` | 14 |
| `synched2d.cnt` | `CScriptObjectSynched2DTable` | 6 |
| `vehicle.cnt` | `CScriptObjectVehicle` | 21 |
| `weapon.cnt` | `CScriptObjectWeaponClass` | 23 |

---

## `AI` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `AI:AIBind(nID, nID)` | `nil | void` | `mod_sdk` | `ScriptObjectAI.cpp:1102-1131` |
| `AI:Checkpoint()` | `void` | `mod_sdk` | `ScriptObjectAI.cpp:1315-1320` |
| `AI:Cloak()` | `void` | `mod_sdk` | `ScriptObjectAI.cpp:1164-1167` |
| `AI:CreateBoundObject(nID, type, oVec, oVec)` | `nil | void` | `mod_sdk` | `ScriptObjectAI.cpp:1134-1161` |
| `AI:CreateGoalPipe(name)` | `nil` | `mod_sdk` | `ScriptObjectAI.cpp:190-204` |
| `AI:DeCloak()` | `void` | `mod_sdk` | `ScriptObjectAI.cpp:1170-1173` |
| `AI:EnableNodesInSphere(oVec, fRadius, bEnable)` | `bool(1/nil)` | `mod_sdk` | `ScriptObjectAI.cpp:1413-1431` |
| `AI:EnablePuppetMovement(nID, nEnable, [fDuration])` | `void` | `mod_sdk` | `ScriptObjectAI.cpp:1359-1388` |
| `AI:FindObjectOfType(nID, fRadius, type, nFlags)` | `nil | pObject->GetName(` | `mod_sdk` | `ScriptObjectAI.cpp:658-729` |
| `AI:FireOverride(nID)` | `void` | `mod_sdk` | `ScriptObjectAI.cpp:1332-1356` |
| `AI:FreeSignal(nSignalID, szSignalText, vPos, fRadius, [nID])` | `void` | `mod_sdk` | `ScriptObjectAI.cpp:594-619` |
| `AI:GetAnchor(nID, nAnchor, fRadius)` | `nil | pAnchor->GetName(` | `mod_sdk` | `ScriptObjectAI.cpp:758-784` |
| `AI:GetAttentionTargetOf(nID)` | `AIOBJECT_DUMMY | AIOBJECT_NONE | nil | pTargetEntity->GetScr` | `mod_sdk` | `ScriptObjectAI.cpp:526-560` |
| `AI:GetGroupCount(nEntityID)` | `0 | m_pAISystem->GetGroupCount(a` | `mod_sdk` | `ScriptObjectAI.cpp:497-521` |
| `AI:GetGroupOf(nID)` | `0 | pPuppet->GetPuppetParameters` | `mod_sdk` | `ScriptObjectAI.cpp:732-755` |
| `AI:GetPerception()` | `0 | m_pAISystem->GetPerceptionVa` | `mod_sdk` | `ScriptObjectAI.cpp:787-798` |
| `AI:GetStats(pTable)` | `void` | `mod_sdk` | `ScriptObjectAI.cpp:1434-1472` |
| `AI:IsMoving(nID)` | `bool(1/nil)` | `mod_sdk` | `ScriptObjectAI.cpp:1391-1410` |
| `AI:Log(pLogText)` | `void` | `mod_sdk` | `ScriptObjectAI.cpp:450-463` |
| `AI:MakePuppetIgnorant(nID, bIgnorant)` | `nil` | `mod_sdk` | `ScriptObjectAI.cpp:569-591` |
| `AI:ProjectileShoot(nID, pParamsTable)` | `0.f | vel` | `mod_sdk` | `ScriptObjectAI.cpp:1176-1276` |
| `AI:PushGoal(pipename, temp, blocking, temp, params.nValue, params.bValue, params.fValueAux)` | `nil` | `mod_sdk` | `ScriptObjectAI.cpp:213-397` |
| `AI:RegisterPlayerHit()` | `void` | `mod_sdk` | `ScriptObjectAI.cpp:1323-1329` |
| `AI:RegisterWithAI(nID, type, pTable, [pTableInstance])` | `nil | void` | `mod_sdk` | `ScriptObjectAI.cpp:801-1099` |
| `AI:SetAllowedDeathCount(nDeaths)` | `void` | `mod_sdk` | `ScriptObjectAI.cpp:1302-1312` |
| `AI:SetAssesmentMultiplier(type, fMultiplier)` | `void` | `mod_sdk` | `ScriptObjectAI.cpp:622-640` |
| `AI:SetSpeciesThreatMultiplier(species, fMultiplier)` | `void` | `mod_sdk` | `ScriptObjectAI.cpp:643-655` |
| `AI:SetTheSkip(nID)` | `void` | `mod_sdk` | `ScriptObjectAI.cpp:1279-1299` |
| `AI:Signal(cFilter, nSignalID, szSignalText, EntityID)` | `void` | `mod_sdk` | `ScriptObjectAI.cpp:472-491` |
| `AI:SoundEvent(val, oVec, fRadius, fThreat, fInterest, nID)` | `void` | `mod_sdk` | `ScriptObjectAI.cpp:409-444` |

---

## `Boids` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `Boids:CreateBirdsFlock()` | `void` | `mod_sdk` | `ScriptObjectBoids.cpp:136-139` |
| `Boids:CreateBugsFlock()` | `void` | `mod_sdk` | `ScriptObjectBoids.cpp:148-151` |
| `Boids:CreateFishFlock()` | `void` | `mod_sdk` | `ScriptObjectBoids.cpp:142-145` |
| `Boids:EnableFlock(flock_handle, bEnable)` | `void` | `mod_sdk` | `ScriptObjectBoids.cpp:294-318` |
| `Boids:RemoveFlock(flock_handle)` | `void` | `mod_sdk` | `ScriptObjectBoids.cpp:271-291` |
| `Boids:SetFlockName(flock_handle, name)` | `void` | `mod_sdk` | `ScriptObjectBoids.cpp:186-215` |
| `Boids:SetFlockParams(flock_handle, pParams)` | `void` | `mod_sdk` | `ScriptObjectBoids.cpp:218-268` |
| `Boids:SetFlockPercentEnabled(flock_handle, percent)` | `void` | `mod_sdk` | `ScriptObjectBoids.cpp:320-344` |
| `Boids:SetFlockPos(flock_handle, oVec)` | `void` | `mod_sdk` | `ScriptObjectBoids.cpp:154-183` |

---

## `CHTTPDownloader` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `CHTTPDownloader:Cancel()` | `void` | `reference_src` | `HTTPDownloader.cpp:320-325` |
| `CHTTPDownloader:Download(szURL, szFileName)` | `void` | `reference_src` | `HTTPDownloader.cpp:301-317` |
| `CHTTPDownloader:GetFileName()` | `CHTTPDownloader::GetDstFileN` | `reference_src` | `HTTPDownloader.cpp:348-351` |
| `CHTTPDownloader:GetFileSize()` | `CHTTPDownloader::GetFileSize` | `reference_src` | `HTTPDownloader.cpp:342-345` |
| `CHTTPDownloader:GetURL()` | `CHTTPDownloader::GetURL(` | `reference_src` | `HTTPDownloader.cpp:336-339` |
| `CHTTPDownloader:Release()` | `void` | `reference_src` | `HTTPDownloader.cpp:328-333` |

---

## `Client` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `Client:CallVote(command, arg1)` | `void` | `mod_sdk` | `ScriptObjectClient.cpp:126-152` |
| `Client:GetGameStartTime()` | `(int` | `mod_sdk` | `ScriptObjectClient.cpp:79-84` |
| `Client:GetGameState()` | `m_pClient->m_nGameState` | `mod_sdk` | `ScriptObjectClient.cpp:90-95` |
| `Client:GetGameStateString()` | `"" | "PREWAR" | buf` | `mod_sdk` | `ScriptObjectClient.cpp:101-119` |
| `Client:GetPing()` | `m_pClient->GetPing(` | `mod_sdk` | `ScriptObjectClient.cpp:267-271` |
| `Client:GetServerCPUTargetName()` | `m_pClient->m_GameContext.Get` | `mod_sdk` | `ScriptObjectClient.cpp:527-532` |
| `Client:GetServerOSTargetName()` | `m_pClient->m_GameContext.Get` | `mod_sdk` | `ScriptObjectClient.cpp:535-540` |
| `Client:GetSoundsEventsPos()` | `m_pSoundEventPos` | `mod_sdk` | `ScriptObjectClient.cpp:460-468` |
| `Client:JoinTeamRequest(sTeamName, [sClass])` | `void` | `mod_sdk` | `ScriptObjectClient.cpp:196-228` |
| `Client:Kill()` | `void` | `mod_sdk` | `ScriptObjectClient.cpp:182-188` |
| `Client:Say(...)` | `void` | `mod_sdk` | `ScriptObjectClient.cpp:278-319` |
| `Client:SayOne(iEntityID)` | `void` | `mod_sdk` | `ScriptObjectClient.cpp:392-457` |
| `Client:SayTeam(...)` | `nil | void` | `mod_sdk` | `ScriptObjectClient.cpp:326-384` |
| `Client:SendCommand(sString)` | `void` | `mod_sdk` | `ScriptObjectClient.cpp:254-261` |
| `Client:SetBitsPerSecond(bits)` | `void` | `mod_sdk` | `ScriptObjectClient.cpp:231-238` |
| `Client:SetName(szName)` | `void` | `mod_sdk` | `ScriptObjectClient.cpp:473-511` |
| `Client:SetUpdateRate(countpersec)` | `void` | `mod_sdk` | `ScriptObjectClient.cpp:241-248` |
| `Client:Vote(vote)` | `void` | `mod_sdk` | `ScriptObjectClient.cpp:158-179` |

---

## `Game` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `Game:AddCommand(sName, sCommand, sHelp)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:1652-1675` |
| `Game:AddWeapon(pszDesc)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:507-521` |
| `Game:ApplyStormToEnvironment(pVecWindDirection, fRainAmount, arg3)` | `nil` | `mod_sdk` | `ScriptObjectGame.cpp:3314-3351` |
| `Game:CheckMap(szMapName, szGameType)` | `1 | nil` | `mod_sdk` | `ScriptObjectGame.cpp:3895-4009` |
| `Game:CleanUpLevel()` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:4100-4115` |
| `Game:ClearServerInfo()` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:704-714` |
| `Game:Connect(sServer, bDoLateSwitch, bDoCDAuthorization)` | `nil | void` | `mod_sdk` | `ScriptObjectGame.cpp:1144-1204` |
| `Game:CreateExplosion(pObj)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:3354-3452` |
| `Game:CreateRenderer()` | `p->Create(m_pScriptSystem,m_` | `mod_sdk` | `ScriptObjectGame.cpp:3864-3869` |
| `Game:CreateVariable(sName, [sDefault], [sflags])` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:1600-1649` |
| `Game:Disconnect(sCause)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:1235-1265` |
| `Game:DisplayNetworkStats()` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:1084-1096` |
| `Game:DrawHalfCircleGauge(x, y, w, h, u, v, uw, vh, nTid, fValue, [r], [g], [b], [a])` | `1 | nil` | `mod_sdk` | `ScriptObjectGame.cpp:2344-2459` |
| `Game:DrawHealthBar()` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:3840-3843` |
| `Game:DrawLabel(oVec, size, sStringKey)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:3454-3485` |
| `Game:DrawRadar(x, y, w, h, fRange, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:2310-2341` |
| `Game:DumpEntities()` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:2813-2831` |
| `Game:EnableQuicksave(bEnable)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:4277-4286` |
| `Game:EnableUIOverlay(iEnable, iExclusiveInput)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:2521-2540` |
| `Game:ExecuteRConCommand(szCommand)` | `1 | nil` | `mod_sdk` | `ScriptObjectGame.cpp:738-753` |
| `Game:ForceEntitiesToSleep()` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:422-449` |
| `Game:ForceScoreBoard(reqid, isshown)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:2733-2767` |
| `Game:GetActions()` | `pObj` | `mod_sdk` | `ScriptObjectGame.cpp:1962-2010` |
| `Game:GetCDPath()` | `nil | szCDPath.c_str(` | `mod_sdk` | `ScriptObjectGame.cpp:402-412` |
| `Game:GetCameraFov()` | `nil | pCamera->GetFov(` | `mod_sdk` | `ScriptObjectGame.cpp:3295-3312` |
| `Game:GetCurrentModName()` | `nil | pMods->GetCurrentMod(` | `mod_sdk` | `ScriptObjectGame.cpp:4264-4274` |
| `Game:GetEntitiesScreenSpace(pszBoneName)` | `*pTable` | `mod_sdk` | `ScriptObjectGame.cpp:2056-2175` |
| `Game:GetEntityClassIDByClassName(sClassName)` | `(int | nil` | `mod_sdk` | `ScriptObjectGame.cpp:3244-3260` |
| `Game:GetEntityTeam(id)` | `nil | sTeamName` | `mod_sdk` | `ScriptObjectGame.cpp:2561-2582` |
| `Game:GetHudStringSize(sStringKey, xsize, ysize, fWrapWidth)` | `vec | x,y` | `mod_sdk` | `ScriptObjectGame.cpp:857-903` |
| `Game:GetInstantHit(pObj)` | `*pOut | nil` | `mod_sdk` | `ScriptObjectGame.cpp:3487-3560` |
| `Game:GetLatestSaveFilename()` | `nil | sLatest.c_str(` | `mod_sdk` | `ScriptObjectGame.cpp:3086-3093` |
| `Game:GetLevelList(pszMissionFilter)` | `*pObj | nil` | `mod_sdk` | `ScriptObjectGame.cpp:1281-1351` |
| `Game:GetLevelName()` | `m_pGame->GetLevelName(` | `mod_sdk` | `ScriptObjectGame.cpp:1678-1683` |
| `Game:GetMapDefaultMission(szMapName)` | `nil | pName->getText(` | `mod_sdk` | `ScriptObjectGame.cpp:4011-4098` |
| `Game:GetMaterialBySurfaceID(surfaceID)` | `nil | pSO` | `mod_sdk` | `ScriptObjectGame.cpp:2615-2634` |
| `Game:GetMaterialIDByName(sMaterialName)` | `nMaterialID | nil` | `mod_sdk` | `ScriptObjectGame.cpp:2588-2599` |
| `Game:GetMeleeHit(pObj)` | `*pOut | nil` | `mod_sdk` | `ScriptObjectGame.cpp:3562-3690` |
| `Game:GetModsList()` | `nil | pObj` | `mod_sdk` | `ScriptObjectGame.cpp:4188-4237` |
| `Game:GetPlayerEntitiesInRadius(pVec, fRadius, pTable, [iEntityMask])` | `nil | void` | `mod_sdk` | `ScriptObjectGame.cpp:2177-2306` |
| `Game:GetPlayerLightColor()` | `m_psoVector` | `mod_sdk` | `ScriptObjectGame.cpp:4316-4415` |
| `Game:GetPlayers()` | `*pObj` | `mod_sdk` | `ScriptObjectGame.cpp:800-830` |
| `Game:GetSaveGameList(szProfileName)` | `cList` | `mod_sdk` | `ScriptObjectGame.cpp:2913-3083` |
| `Game:GetServerIP()` | `"Refreshing server list..." | GetISystem( | szIp` | `mod_sdk` | `ScriptObjectGame.cpp:4289-4313` |
| `Game:GetServerInfo(szIP, iPort)` | `1 | nil` | `mod_sdk` | `ScriptObjectGame.cpp:717-734` |
| `Game:GetServerList()` | `*pObj` | `mod_sdk` | `ScriptObjectGame.cpp:1102-1136` |
| `Game:GetServerListInfo(pServerList)` | `1 | nil` | `mod_sdk` | `ScriptObjectGame.cpp:756-795` |
| `Game:GetTagPoint(sTPName)` | `m_pGetTagPoint | nil` | `mod_sdk` | `ScriptObjectGame.cpp:2769-2786` |
| `Game:GetTeamFlags(sTeamName)` | `pSys->GetTeamFlags(nTID | void` | `mod_sdk` | `ScriptObjectGame.cpp:2710-2726` |
| `Game:GetTeamScore(sTeamName)` | `pSys->GetTeamScore(nTID | void` | `mod_sdk` | `ScriptObjectGame.cpp:2684-2704` |
| `Game:GetUserName()` | `m_pSystem->GetUserName(` | `mod_sdk` | `ScriptObjectGame.cpp:414-419` |
| `Game:GetVariable(sName)` | `nil | pVar->GetFVal( | pVar->GetIVal( | pVar->GetString(` | `mod_sdk` | `ScriptObjectGame.cpp:1687-1716` |
| `Game:GetVersion(szFormat)` | `szVersionString` | `mod_sdk` | `ScriptObjectGame.cpp:1416-1442` |
| `Game:GetVersionString(sName, [sDefault], [sflags])` | `m_pGame->GetLevelName( | nil | szVersionString | void` | `mod_sdk` | `ScriptObjectGame.cpp:1444-1703` |
| `Game:GetWaterHeight(vPosition)` | `m_pSystem->GetI3DEngine(` | `mod_sdk` | `ScriptObjectGame.cpp:1945-1958` |
| `Game:GetWeaponClassIDByName(name)` | `nil | val` | `mod_sdk` | `ScriptObjectGame.cpp:628-647` |
| `Game:HideIngameDialog(nId)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:2503-2518` |
| `Game:HideMenu()` | `nil` | `mod_sdk` | `ScriptObjectGame.cpp:3119-3126` |
| `Game:IsClient()` | `m_pGame->IsClient(` | `mod_sdk` | `ScriptObjectGame.cpp:2039-2043` |
| `Game:IsDraculaVOActive(...)` | `1 | nil` | `mod_sdk` | `ScriptObjectGame.cpp:4158-4170` |
| `Game:IsInMenu()` | `1 | nil` | `mod_sdk` | `ScriptObjectGame.cpp:3129-3137` |
| `Game:IsMultiplayer()` | `m_pGame->IsMultiplayer(` | `mod_sdk` | `ScriptObjectGame.cpp:2048-2052` |
| `Game:IsPlayer(nEntityId)` | `m_pGame->GetPlayerSystem( | nil` | `mod_sdk` | `ScriptObjectGame.cpp:2016-2025` |
| `Game:IsPointInWater(vPosition)` | `bool(1/nil)` | `mod_sdk` | `ScriptObjectGame.cpp:1929-1941` |
| `Game:IsServer()` | `m_pGame->IsServer(` | `mod_sdk` | `ScriptObjectGame.cpp:2030-2034` |
| `Game:IsUIOverlay()` | `1 | nil` | `mod_sdk` | `ScriptObjectGame.cpp:2543-2553` |
| `Game:KillTimer(nTimerID)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:685-692` |
| `Game:ListPlayers()` | `nil | void` | `mod_sdk` | `ScriptObjectGame.cpp:470-495` |
| `Game:Load(sFileName)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:1797-1803` |
| `Game:LoadConfiguration()` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:3748-3761` |
| `Game:LoadConfigurationEx(szSystemConfig, szGameConfig)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:3765-3792` |
| `Game:LoadLatestCheckPoint()` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:1810-1814` |
| `Game:LoadLevel(szMapName, szMissionName)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:1357-1375` |
| `Game:LoadLevelListen(szMapName, szMissionName)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:1381-1393` |
| `Game:LoadLevelMPServer(szMapName, szMissionName)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:1401-1412` |
| `Game:LoadMOD(sName, bNeedsRestart)` | `nil | void` | `mod_sdk` | `ScriptObjectGame.cpp:4240-4260` |
| `Game:LoadPlayerPos(sName)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:4132-4141` |
| `Game:LoadScript(sPath, bForceReload)` | `m_pGame->ExecuteScript(sPath | void` | `mod_sdk` | `ScriptObjectGame.cpp:3846-3861` |
| `Game:PlaySubtitle(arg1)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:4144-4155` |
| `Game:Quit()` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:1910-1923` |
| `Game:Reconnect()` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:1210-1229` |
| `Game:RefreshServerList()` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:695-701` |
| `Game:ReloadMaterialPhysics(sMaterialName)` | `nil` | `mod_sdk` | `ScriptObjectGame.cpp:2601-2608` |
| `Game:ReloadMaterials()` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:649-653` |
| `Game:ReloadWeaponScripts()` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:498-504` |
| `Game:RemoveConfiguration(szProfileName)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:3728-3745` |
| `Game:RemoveVariable(sName)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:1899-1906` |
| `Game:Save(sFileName)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:1786-1792` |
| `Game:SaveConfiguration(szProfileName)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:3795-3837` |
| `Game:SavePlayerPos(sName, sDesc)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:4118-4129` |
| `Game:SaveWeaponOffsets(pszFileName, pOffsetsTable)` | `bOverallSuccess | bool(1/nil)` | `mod_sdk` | `ScriptObjectGame.cpp:524-625` |
| `Game:SendMessage(pszMsg)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:3227-3239` |
| `Game:SetBandageState(nMode, nHealAmount)` | `0 | 1 | bCanFastArmorInterrupt ? 1 : | bOk ? 1 : 0 | g_bBand` | `mod_sdk` | `ScriptObjectGame.cpp:5867-6110` |
| `Game:SetCameraFov(fFOV)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:3268-3292` |
| `Game:SetEquipmentJackState(nActive, szStateName)` | `1 | void` | `mod_sdk` | `ScriptObjectGame.cpp:5193-5452` |
| `Game:SetHUDFont(pFontname, pEffectname)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:836-853` |
| `Game:SetTacticalPhoneState(nActive, szViewMode, szAnimName, szObjPayload, nObjScroll)` | `m_psoVector` | `mod_sdk` | `ScriptObjectGame.cpp:4778-5124` |
| `Game:SetThirdPerson(bThirdPerson)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:2788-2800` |
| `Game:SetTimer(pTable, fMilliseconds, pParam)` | `m_pGame->m_pScriptTimerMgr-> | nil` | `mod_sdk` | `ScriptObjectGame.cpp:661-680` |
| `Game:SetVariable(sName, pVal)` | `nil | void` | `mod_sdk` | `ScriptObjectGame.cpp:1718-1780` |
| `Game:SetViewAngles(oAng)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:2802-2811` |
| `Game:ShowIngameDialog(nFillId, pszFontName, pszEffectName, nSize, pszText, fTimeout)` | `nId | nil` | `mod_sdk` | `ScriptObjectGame.cpp:2462-2501` |
| `Game:ShowMenu()` | `nil` | `mod_sdk` | `ScriptObjectGame.cpp:3109-3116` |
| `Game:ShowSaveGameMenu()` | `!m_pGame->m_bEditor && !m_pG` | `mod_sdk` | `ScriptObjectGame.cpp:1805-1808` |
| `Game:SoundEvent(oVec, fRadius, fThreat, nID)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:3873-3893` |
| `Game:StartDemoPlay(sFileName)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:2637-2650` |
| `Game:StartRecord(sFileName)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:2659-2672` |
| `Game:StopDemoPlay()` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:2653-2657` |
| `Game:StopDraculaVO(...)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:4173-4185` |
| `Game:StopRecord()` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:2674-2678` |
| `Game:ToggleMenu()` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:3096-3106` |
| `Game:TouchCheckPoint(cp, tpos, tangles)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:1818-1894` |
| `Game:WriteHudNumber(px, py, number, r, g, b, a, bxsize, ysize)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:915-932` |
| `Game:WriteHudString(px, py, pszStr, r, g, b, a, bxsize, [ysize], [bCenter], [fWrapWidth])` | `px | void` | `mod_sdk` | `ScriptObjectGame.cpp:947-1015` |
| `Game:WriteHudStringFixed(px, py, pszStr, r, g, b, bxsize, ysize, fWidthScale, [fWidthScale])` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:1028-1079` |
| `Game:__RespawnEntity(id)` | `void` | `mod_sdk` | `ScriptObjectGame.cpp:452-468` |

---

## `Input` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `Input:BindAction(sAction, sKeys, sActionMap, iKeyPos)` | `nil | void` | `mod_sdk` | `ScriptObjectInput.cpp:149-172` |
| `Input:BindActionMultipleMaps(sAction, sKeys, iKeyPos)` | `nil | void` | `mod_sdk` | `ScriptObjectInput.cpp:180-202` |
| `Input:BindCommandToKey(sCmd, sRes, nCex)` | `nil | void` | `mod_sdk` | `ScriptObjectInput.cpp:113-140` |
| `Input:ClearAction(sAction)` | `m_pGame->ClearAction(sAction | nil | void` | `mod_sdk` | `ScriptObjectInput.cpp:209-219` |
| `Input:GetActionMaps()` | `Dumper.m_pObj | nil` | `mod_sdk` | `ScriptObjectInput.cpp:256-264` |
| `Input:GetBinding(pszActionMapName, nAction)` | `nil | pObj` | `mod_sdk` | `ScriptObjectInput.cpp:291-330` |
| `Input:GetInvertedMouse()` | `m_pGame->m_pIActionMapManage | nil` | `mod_sdk` | `ScriptObjectInput.cpp:536-541` |
| `Input:GetJoySensitivityHGain()` | `1 | fHGain` | `mod_sdk` | `ScriptObjectInput.cpp:436-444` |
| `Input:GetJoySensitivityHScale()` | `1 | fHScale` | `mod_sdk` | `ScriptObjectInput.cpp:445-453` |
| `Input:GetJoySensitivityVGain()` | `1 | fVGain` | `mod_sdk` | `ScriptObjectInput.cpp:454-462` |
| `Input:GetJoySensitivityVScale()` | `1 | fVScale` | `mod_sdk` | `ScriptObjectInput.cpp:463-471` |
| `Input:GetKeyR()` | `bDown ? 1 : 0` | `mod_sdk` | `ScriptObjectInput.cpp:594-604` |
| `Input:GetMouseLMB()` | `bDown ? 1 : 0` | `mod_sdk` | `ScriptObjectInput.cpp:570-580` |
| `Input:GetMouseRMB()` | `bDown ? 1 : 0` | `mod_sdk` | `ScriptObjectInput.cpp:582-592` |
| `Input:GetMouseSensitivity()` | `0 | fSensitivity` | `mod_sdk` | `ScriptObjectInput.cpp:349-358` |
| `Input:GetMouseSensitivityScale()` | `1 | fSensScale` | `mod_sdk` | `ScriptObjectInput.cpp:377-386` |
| `Input:GetMouseX()` | `400.0f | m_pInput->GetIMouse(` | `mod_sdk` | `ScriptObjectInput.cpp:543-548` |
| `Input:GetMouseY()` | `300.0f | m_pInput->GetIMouse(` | `mod_sdk` | `ScriptObjectInput.cpp:550-555` |
| `Input:GetXKeyDownName()` | `nil | pszKey` | `mod_sdk` | `ScriptObjectInput.cpp:490-497` |
| `Input:GetXKeyPressedName()` | `nil | pszKey` | `mod_sdk` | `ScriptObjectInput.cpp:477-484` |
| `Input:ResetAllBindings()` | `nil | void` | `mod_sdk` | `ScriptObjectInput.cpp:101-106` |
| `Input:ResetBinding(pszActionMapName, nAction)` | `nil | void` | `mod_sdk` | `ScriptObjectInput.cpp:270-282` |
| `Input:ResetKeyState(szKeyName)` | `nil | void` | `mod_sdk` | `ScriptObjectInput.cpp:499-519` |
| `Input:ResetToDefaults()` | `nil` | `mod_sdk` | `ScriptObjectInput.cpp:93-98` |
| `Input:SetActionMap(sMapName)` | `nil | void` | `mod_sdk` | `ScriptObjectInput.cpp:224-235` |
| `Input:SetInvertedMouse(bEnable)` | `nil | void` | `mod_sdk` | `ScriptObjectInput.cpp:523-531` |
| `Input:SetJoySensitivityHGain(fHGain)` | `nil | void` | `mod_sdk` | `ScriptObjectInput.cpp:388-399` |
| `Input:SetJoySensitivityHScale(fHScale)` | `nil | void` | `mod_sdk` | `ScriptObjectInput.cpp:400-411` |
| `Input:SetJoySensitivityVGain(fVGain)` | `nil | void` | `mod_sdk` | `ScriptObjectInput.cpp:412-423` |
| `Input:SetJoySensitivityVScale(fVScale)` | `nil | void` | `mod_sdk` | `ScriptObjectInput.cpp:424-435` |
| `Input:SetMousePos(fX, fY)` | `nil | void` | `mod_sdk` | `ScriptObjectInput.cpp:557-568` |
| `Input:SetMouseSensitivity(fSensitivity)` | `nil | void` | `mod_sdk` | `ScriptObjectInput.cpp:335-344` |
| `Input:SetMouseSensitivityScale(fSensScale)` | `nil | void` | `mod_sdk` | `ScriptObjectInput.cpp:363-372` |

---

## `Language` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `Language:GetEnglish(szKey)` | `&tmp[0] | nil` | `mod_sdk` | `ScriptObjectLanguage.cpp:78-98` |
| `Language:LoadStringTable(sString)` | `m_pMgr->LoadStringTable(sStr | nil` | `mod_sdk` | `ScriptObjectLanguage.cpp:105-121` |

---

## `Movie` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `Movie:PauseSequences()` | `void` | `reference_src` | `ScriptObjectMovie.cpp:111-117` |
| `Movie:PlaySequence(pszName, [bResetFx])` | `void` | `reference_src` | `ScriptObjectMovie.cpp:47-70` |
| `Movie:ResumeSequences()` | `void` | `reference_src` | `ScriptObjectMovie.cpp:119-125` |
| `Movie:StopAllCutScenes()` | `void` | `reference_src` | `ScriptObjectMovie.cpp:94-109` |
| `Movie:StopAllSequences()` | `void` | `reference_src` | `ScriptObjectMovie.cpp:86-91` |
| `Movie:StopSequence(pszName)` | `void` | `reference_src` | `ScriptObjectMovie.cpp:76-83` |

---

## `NewUbisoftClient` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `NewUbisoftClient:Client_AutoLogin()` | `m_pUbiSoftClient->Client_Aut` | `reference_src` | `ScriptObjectNewUbisoftClient.cpp:133-138` |
| `NewUbisoftClient:Client_ConnectedToGameServer()` | `m_pUbiSoftClient->Client_Con` | `reference_src` | `ScriptObjectNewUbisoftClient.cpp:181-185` |
| `NewUbisoftClient:Client_CreateAccount(szUsername, szPassword)` | `m_pUbiSoftClient->Client_Cre` | `reference_src` | `ScriptObjectNewUbisoftClient.cpp:205-215` |
| `NewUbisoftClient:Client_Disconnect()` | `m_pUbiSoftClient->Client_Dis` | `reference_src` | `ScriptObjectNewUbisoftClient.cpp:197-201` |
| `NewUbisoftClient:Client_IsConnected()` | `1 | nil` | `reference_src` | `ScriptObjectNewUbisoftClient.cpp:217-231` |
| `NewUbisoftClient:Client_JoinGameServer(iLobbyID, iRoomID)` | `m_pUbiSoftClient->Client_Joi` | `reference_src` | `ScriptObjectNewUbisoftClient.cpp:168-177` |
| `NewUbisoftClient:Client_LeaveGameServer()` | `m_pUbiSoftClient->Client_Lea` | `reference_src` | `ScriptObjectNewUbisoftClient.cpp:189-193` |
| `NewUbisoftClient:Client_Login(szUsername, szPassword, bSavePassword)` | `m_pUbiSoftClient->Client_Log` | `reference_src` | `ScriptObjectNewUbisoftClient.cpp:142-155` |
| `NewUbisoftClient:Client_RequestGameServers()` | `m_pUbiSoftClient->Client_Req` | `reference_src` | `ScriptObjectNewUbisoftClient.cpp:159-164` |
| `NewUbisoftClient:Client_RequestMOTD()` | `1 | nil` | `reference_src` | `ScriptObjectNewUbisoftClient.cpp:251-261` |
| `NewUbisoftClient:Client_SetCDKey(szCDKey)` | `1 | nil` | `reference_src` | `ScriptObjectNewUbisoftClient.cpp:233-249` |

---

## `Particle` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `Particle:Attach(nID, pObj, fSpawnRate, szBoneName, oVec, nFlags)` | `nil | pInstance->AddParticleEmitte` | `reference_src` | `ScriptObjectParticle.cpp:525-591` |
| `Particle:CreateDecal(oVec, oVec, Decal.fSize, Decal.fLifeTime, Decal.nTid, [nUD], [Decal.fAngle], [oVec], [ownerID], [Decal.nPartID], [ptr])` | `void` | `reference_src` | `ScriptObjectParticle.cpp:145-219` |
| `Particle:CreateParticle(oVec, oVec, pObj)` | `void` | `reference_src` | `ScriptObjectParticle.cpp:87-137` |
| `Particle:CreateParticleLine(oVec, oVec, pObj, fDensity)` | `void` | `reference_src` | `ScriptObjectParticle.cpp:221-347` |
| `Particle:Detach(nID, nHandle)` | `void` | `reference_src` | `ScriptObjectParticle.cpp:593-613` |
| `Particle:SpawnEffect(oVec, oVec, sEffectName, fScale)` | `void` | `reference_src` | `ScriptObjectParticle.cpp:616-644` |

---

## `Renderer` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `Renderer:Draw(tid)` | `void` | `mod_sdk` | `ScriptObjectRenderer.cpp:148-181` |
| `Renderer:PushQuad(x, y, w, h, pTI, r, g, b, a)` | `void` | `mod_sdk` | `ScriptObjectRenderer.cpp:59-146` |
| `Renderer:Reset()` | `void` | `mod_sdk` | `ScriptObjectRenderer.cpp:52-57` |

---

## `Script` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `Script:Debug()` | `void` | `reference_src` | `ScriptObjectScript.cpp:229-258` |
| `Script:DebugFull()` | `void` | `reference_src` | `ScriptObjectScript.cpp:261-280` |
| `Script:DumpLoadedScripts()` | `void` | `reference_src` | `ScriptObjectScript.cpp:372-376` |
| `Script:LoadScript(sScriptFile, iReload, bRaiseError)` | `1 | nil` | `reference_src` | `ScriptObjectScript.cpp:323-352` |
| `Script:ReloadScript(sFileName)` | `void` | `reference_src` | `ScriptObjectScript.cpp:306-318` |
| `Script:ReloadScripts()` | `void` | `reference_src` | `ScriptObjectScript.cpp:296-301` |
| `Script:UnloadScript(sScriptFile)` | `void` | `reference_src` | `ScriptObjectScript.cpp:360-367` |

---

## `Server` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `Server:AddTeam(pszName)` | `void` | `mod_sdk` | `ScriptObjectServer.cpp:454-463` |
| `Server:AddToTeam(pszName, id)` | `void` | `mod_sdk` | `ScriptObjectServer.cpp:488-510` |
| `Server:BroadcastCommand(cmd, tpos, tnormal, Id, iUserByte)` | `void` | `mod_sdk` | `ScriptObjectServer.cpp:807-857` |
| `Server:BroadcastText(sText, fLifeTime)` | `void` | `mod_sdk` | `ScriptObjectServer.cpp:267-279` |
| `Server:DebugTest(path, key)` | `nil` | `mod_sdk` | `ScriptObjectServer.cpp:764-805` |
| `Server:GetFirstRespawnPoint()` | `*pTagPoint | void` | `mod_sdk` | `ScriptObjectServer.cpp:574-589` |
| `Server:GetName()` | `m_pServer->GetName(` | `mod_sdk` | `ScriptObjectServer.cpp:757-761` |
| `Server:GetNextRespawnPoint()` | `*pTagPoint | nil` | `mod_sdk` | `ScriptObjectServer.cpp:598-613` |
| `Server:GetNumPlayers()` | `m_pServer->GetNumPlayers(` | `mod_sdk` | `ScriptObjectServer.cpp:79-83` |
| `Server:GetPrevRespawnPoint()` | `*pTagPoint | nil` | `mod_sdk` | `ScriptObjectServer.cpp:622-637` |
| `Server:GetRandomRespawnPoint(sFilter)` | `*pTagPoint | void` | `mod_sdk` | `ScriptObjectServer.cpp:647-667` |
| `Server:GetRespawnPoint(name)` | `*pTagPoint | void` | `mod_sdk` | `ScriptObjectServer.cpp:544-566` |
| `Server:GetServerSlotByEntityId(val)` | `bool(1/nil) | pRet->GetScriptObject(` | `mod_sdk` | `ScriptObjectServer.cpp:227-243` |
| `Server:GetServerSlotBySSId(nId)` | `bool(1/nil) | itor->second->GetScriptObjec` | `mod_sdk` | `ScriptObjectServer.cpp:87-102` |
| `Server:GetServerSlotMap()` | `m_pSlotMap` | `mod_sdk` | `ScriptObjectServer.cpp:185-199` |
| `Server:GetTeamMemberCount(pszName)` | `0 | m_pServer->m_pISystem->GetTe | pTeam->GetMemberCount(` | `mod_sdk` | `ScriptObjectServer.cpp:739-755` |
| `Server:ListBans()` | `nil` | `mod_sdk` | `ScriptObjectServer.cpp:143-179` |
| `Server:RemoveEntity(iEntity)` | `void` | `mod_sdk` | `ScriptObjectServer.cpp:287-307` |
| `Server:RemoveFromTeam(id)` | `void` | `mod_sdk` | `ScriptObjectServer.cpp:517-535` |
| `Server:RemoveTeam(pszName)` | `void` | `mod_sdk` | `ScriptObjectServer.cpp:470-480` |
| `Server:SetTeamFlags(team, flags)` | `nil` | `mod_sdk` | `ScriptObjectServer.cpp:721-732` |
| `Server:SetTeamScore(team, score)` | `nil` | `mod_sdk` | `ScriptObjectServer.cpp:702-713` |
| `Server:SetTeamScoreByEntity(val, nScore)` | `bool(1/nil) | void` | `mod_sdk` | `ScriptObjectServer.cpp:675-694` |
| `Server:SpawnEntity(pED, [oVec])` | `nil | pEntity->GetScriptObject(` | `mod_sdk` | `ScriptObjectServer.cpp:317-447` |
| `Server:Unban(iBanNumber)` | `nil` | `mod_sdk` | `ScriptObjectServer.cpp:104-141` |

---

## `Sound` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `Sound:AddMusicMoodEvent(pszMood, fTimeout)` | `m_pMusicSystem->AddMusicMood | nil` | `reference_src` | `ScriptObjectSound.cpp:1196-1208` |
| `Sound:AddToScaleGroup(arg1, nGroup)` | `void` | `reference_src` | `ScriptObjectSound.cpp:929-940` |
| `Sound:FXEnable(arg1, nEffectNumber)` | `void` | `reference_src` | `ScriptObjectSound.cpp:989-1002` |
| `Sound:GetDirectionalAttenuationMaxScale()` | `m_pSoundSystem->GetDirection | void` | `reference_src` | `ScriptObjectSound.cpp:1051-1058` |
| `Sound:GetListener(oVecParam1, oVecParam2, oVecParam3)` | `void` | `reference_src` | `ScriptObjectSound.cpp:759-772` |
| `Sound:GetMusicMoods(pszTheme)` | `nil | pTable | void` | `reference_src` | `ScriptObjectSound.cpp:1174-1193` |
| `Sound:GetMusicStatus()` | `void` | `reference_src` | `ScriptObjectSound.cpp:1256-1276` |
| `Sound:GetMusicThemes()` | `nil | pTable | void` | `reference_src` | `ScriptObjectSound.cpp:1154-1171` |
| `Sound:GetSoundLength(arg1)` | `(float | nil` | `reference_src` | `ScriptObjectSound.cpp:1240-1253` |
| `Sound:IsInMusicMood(pszMood)` | `stricmp(pStatus->sMood.c_str | void` | `reference_src` | `ScriptObjectSound.cpp:1226-1238` |
| `Sound:IsInMusicTheme(pszTheme)` | `nil | stricmp(pStatus->sTheme.c_st` | `reference_src` | `ScriptObjectSound.cpp:1211-1223` |
| `Sound:IsPlaying(arg1)` | `bRes` | `reference_src` | `ScriptObjectSound.cpp:124-141` |
| `Sound:Load3DSound(sSound, nFlags, fVolume, fMin, fClipDistance, nPriority, nGroups)` | `-1 | nil | ud` | `reference_src` | `ScriptObjectSound.cpp:200-278` |
| `Sound:LoadMusic(pszFilename)` | `bRes` | `reference_src` | `ScriptObjectSound.cpp:1061-1073` |
| `Sound:LoadSound(sSound, nFlags, fVolume)` | `nil | ud` | `reference_src` | `ScriptObjectSound.cpp:147-186` |
| `Sound:LoadStreamSound(sSound, nFlags)` | `nil | ud` | `reference_src` | `ScriptObjectSound.cpp:492-529` |
| `Sound:PlaySound(arg1, fVolumeScale)` | `void` | `reference_src` | `ScriptObjectSound.cpp:589-613` |
| `Sound:PlaySoundFadeUnderwater(arg1, fVolumeScale)` | `void` | `reference_src` | `ScriptObjectSound.cpp:616-638` |
| `Sound:RemoveFromScaleGroup(arg1, nGroup)` | `void` | `reference_src` | `ScriptObjectSound.cpp:943-954` |
| `Sound:ResetMusicThemeOverride()` | `bRes | void` | `reference_src` | `ScriptObjectSound.cpp:1109-1119` |
| `Sound:SetDefaultMusicMood(pszMood)` | `bRes | bool(1/nil) | void` | `reference_src` | `ScriptObjectSound.cpp:1138-1151` |
| `Sound:SetDirectionalAttenuation(oVec, oVec, fConeInRadians)` | `void` | `reference_src` | `ScriptObjectSound.cpp:1025-1048` |
| `Sound:SetEaxEnvironment(pObj, [nFlags])` | `void` | `reference_src` | `ScriptObjectSound.cpp:388-484` |
| `Sound:SetFXSetParamEQ(arg1, fCenter, fBandwidth, fGain)` | `void` | `reference_src` | `ScriptObjectSound.cpp:1005-1022` |
| `Sound:SetGroupScale(nGroup, fScale)` | `m_pSoundSystem->SetGroupScal | void` | `reference_src` | `ScriptObjectSound.cpp:957-969` |
| `Sound:SetLoopPoints(arg1, iLoopPt1, iLoopPt2)` | `void` | `reference_src` | `ScriptObjectSound.cpp:881-896` |
| `Sound:SetMasterVolumeScale(fScale)` | `void` | `reference_src` | `ScriptObjectSound.cpp:918-926` |
| `Sound:SetMinMaxDistance(arg1, fMinDist, fMaxDist)` | `void` | `reference_src` | `ScriptObjectSound.cpp:855-877` |
| `Sound:SetMusicMood(pszMood)` | `bRes | bool(1/nil) | void` | `reference_src` | `ScriptObjectSound.cpp:1122-1135` |
| `Sound:SetMusicTheme(pszTheme, [bOverride])` | `bRes | bool(1/nil) | void` | `reference_src` | `ScriptObjectSound.cpp:1087-1106` |
| `Sound:SetSoundFrequency(arg1, nFrequency)` | `void` | `reference_src` | `ScriptObjectSound.cpp:717-735` |
| `Sound:SetSoundLoop(arg1, nFlag)` | `void` | `reference_src` | `ScriptObjectSound.cpp:693-710` |
| `Sound:SetSoundPitching(arg1, fPitching)` | `void` | `reference_src` | `ScriptObjectSound.cpp:738-756` |
| `Sound:SetSoundPosition(arg1, oVec)` | `void` | `reference_src` | `ScriptObjectSound.cpp:800-823` |
| `Sound:SetSoundProperties(arg1, fFadingValue)` | `void` | `reference_src` | `ScriptObjectSound.cpp:972-986` |
| `Sound:SetSoundRatio(arg1, fRatio)` | `void` | `reference_src` | `ScriptObjectSound.cpp:1279-1290` |
| `Sound:SetSoundSpeed(arg1, oVec)` | `void` | `reference_src` | `ScriptObjectSound.cpp:830-848` |
| `Sound:SetSoundVolume(arg1, iVolume)` | `void` | `reference_src` | `ScriptObjectSound.cpp:667-686` |
| `Sound:StopSound(arg1)` | `void` | `reference_src` | `ScriptObjectSound.cpp:779-792` |
| `Sound:UnloadMusic()` | `void` | `reference_src` | `ScriptObjectSound.cpp:1076-1084` |

---

## `System` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `System:ActivateLight(pszLightName, bActive)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1767-1776` |
| `System:ActivatePortal(oPos, bActivate, nID)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:2157-2183` |
| `System:ApplyForceToEnvironment(oPos, radius, force)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1962-1979` |
| `System:Break()` | `void` | `reference_src` | `ScriptObjectSystem.cpp:2469-2475` |
| `System:BrowseURL(szURL)` | `nil` | `reference_src` | `ScriptObjectSystem.cpp:2625-2653` |
| `System:ClearConsole()` | `void` | `reference_src` | `ScriptObjectSystem.cpp:478-485` |
| `System:CreateDownload()` | `nil | pDL->GetScriptObject(` | `reference_src` | `ScriptObjectSystem.cpp:333-346` |
| `System:DebugStats(cp)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1838-1845` |
| `System:DeformTerrain(oVec, fSize, nTid, bDeform)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1111-1144` |
| `System:Draw2DLine(p1.x, p1.y, p2.x, p2.y, r, g, b, a)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1239-1263` |
| `System:DrawImage(nTid, nPx, nPy, w, h, nMode)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1288-1318` |
| `System:DrawImageColor(nTid, nPx, nPy, w, h, nMode, r, g, b, a)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1346-1380` |
| `System:DrawImageColorCoords(nTid, nPx, nPy, w, h, nMode, r, g, b, a, u1, v1, u2, v2)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1476-1515` |
| `System:DrawImageCoords(nTid, nPx, nPy, w, h, nMode, u1, v1, u2, v2)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1409-1443` |
| `System:DrawLabelImage(oVec, fSize, nTextureId)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:849-868` |
| `System:DrawLine(pPt1, pPt2, r, g, b, a)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1221-1236` |
| `System:DrawRectShader(pszShaderName, x, y, w, h, r, g, b, a)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1589-1614` |
| `System:DrawSprite(sImage, oVec, nMode)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1072-1102` |
| `System:DrawTriStrip(nTid, nMode, vtxs, r, g, b, a)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1518-1586` |
| `System:DumpCommandsVars(arg)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:2477-2483` |
| `System:DumpMMStats()` | `void` | `reference_src` | `ScriptObjectSystem.cpp:2211-2218` |
| `System:DumpMemStats()` | `void` | `reference_src` | `ScriptObjectSystem.cpp:318-322` |
| `System:DumpWinHeaps()` | `void` | `reference_src` | `ScriptObjectSystem.cpp:324-328` |
| `System:EnableHeatVision(nEnable)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:2396-2405` |
| `System:EnableMainView(bEnable)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1824-1836` |
| `System:EnableOceanRendering(bOcean, [bShore])` | `void` | `reference_src` | `ScriptObjectSystem.cpp:2458-2467` |
| `System:EnumAAFormats()` | `pAAArray` | `reference_src` | `ScriptObjectSystem.cpp:2299-2323` |
| `System:EnumDisplayFormats()` | `pDispArray` | `reference_src` | `ScriptObjectSystem.cpp:2222-2297` |
| `System:Error(sParam)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:463-474` |
| `System:ExecuteCommand(szCmd)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:392-404` |
| `System:FrameProfiler(on, display, prefix)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:297-316` |
| `System:FreeImage(nTid)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1199-1214` |
| `System:GetBFCount()` | `bfNumber` | `reference_src` | `ScriptObjectSystem.cpp:2055-2061` |
| `System:GetCPUQuality()` | `iSysSpec` | `reference_src` | `ScriptObjectSystem.cpp:2656-2691` |
| `System:GetConsoleKeyName()` | `m_pSystem->GetIInput( | nil` | `reference_src` | `ScriptObjectSystem.cpp:438-446` |
| `System:GetCurrAsyncTime()` | `fTime` | `reference_src` | `ScriptObjectSystem.cpp:603-608` |
| `System:GetCurrTime()` | `fTime` | `reference_src` | `ScriptObjectSystem.cpp:596-601` |
| `System:GetEntities()` | `*pObj` | `reference_src` | `ScriptObjectSystem.cpp:700-718` |
| `System:GetEntitiesInRadius(oVec, fRadius)` | `*pObj | nil` | `reference_src` | `ScriptObjectSystem.cpp:877-906` |
| `System:GetEntity(nID)` | `nil | pObject` | `reference_src` | `ScriptObjectSystem.cpp:678-694` |
| `System:GetEntityByName(sEntityName)` | `nil | pObject` | `reference_src` | `ScriptObjectSystem.cpp:947-962` |
| `System:GetFogColor()` | `*oColor` | `reference_src` | `ScriptObjectSystem.cpp:1946-1957` |
| `System:GetFogEnd()` | `fogEnd` | `reference_src` | `ScriptObjectSystem.cpp:1926-1932` |
| `System:GetFogStart()` | `fogStart` | `reference_src` | `ScriptObjectSystem.cpp:1936-1942` |
| `System:GetFrameTime()` | `fTime` | `reference_src` | `ScriptObjectSystem.cpp:612-617` |
| `System:GetGPUQuality()` | `s_iGPUQuality` | `reference_src` | `ScriptObjectSystem.cpp:2694-2894` |
| `System:GetGrasshopperCount()` | `bfNumber` | `reference_src` | `ScriptObjectSystem.cpp:2079-2085` |
| `System:GetLocalOSTime()` | `m_pScriptTimeTable` | `reference_src` | `ScriptObjectSystem.cpp:619-648` |
| `System:GetOutdoorAmbientColor()` | `*oColor` | `reference_src` | `ScriptObjectSystem.cpp:2012-2024` |
| `System:GetScreenFx(?)` | `?` | `reference_src` | `ScriptObjectSystem.cpp:211-211` |
| `System:GetScreenFxParamFloat(pszEffectName, pszEffectParam)` | `fValue | nil` | `reference_src` | `ScriptObjectSystem.cpp:1726-1746` |
| `System:GetScreenFxParamInt(pszEffectName, pszEffectParam)` | `iValue | nil` | `reference_src` | `ScriptObjectSystem.cpp:1703-1723` |
| `System:GetSystemMem()` | `iSysMemInMB` | `reference_src` | `ScriptObjectSystem.cpp:2897-2907` |
| `System:GetTeamMembers(nTeamId)` | `*pObj | nil` | `reference_src` | `ScriptObjectSystem.cpp:913-939` |
| `System:GetTerrainElevation(oVec)` | `elevation` | `reference_src` | `ScriptObjectSystem.cpp:2117-2128` |
| `System:GetVideoMem()` | `(int` | `reference_src` | `ScriptObjectSystem.cpp:2910-2944` |
| `System:GetViewCameraPos()` | `*oVec` | `reference_src` | `ScriptObjectSystem.cpp:2512-2519` |
| `System:GetWorldColor()` | `*oColor` | `reference_src` | `ScriptObjectSystem.cpp:1983-1995` |
| `System:IsDevModeEnable()` | `pGame->GetModuleState( EGame` | `reference_src` | `ScriptObjectSystem.cpp:2971-2982` |
| `System:IsHDRSupported()` | `(int | nil` | `reference_src` | `ScriptObjectSystem.cpp:2955-2968` |
| `System:IsPS20Supported()` | `false != bPS20 ? 1 : 0` | `reference_src` | `ScriptObjectSystem.cpp:2947-2952` |
| `System:IsPointIndoors(oVec)` | `bInside` | `reference_src` | `ScriptObjectSystem.cpp:2325-2339` |
| `System:IsValidMapPos(oVec)` | `bValid` | `reference_src` | `ScriptObjectSystem.cpp:1804-1821` |
| `System:LoadAnimatedTexture(sFormat, nCount)` | `nil | ud` | `reference_src` | `ScriptObjectSystem.cpp:980-994` |
| `System:LoadFont(pszName)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:351-389` |
| `System:LoadImage(sFileName, [bClamp], [bRemovable])` | `nil | ud | void` | `reference_src` | `ScriptObjectSystem.cpp:1160-1197` |
| `System:LoadObject(szFileName)` | `nil | ud` | `reference_src` | `ScriptObjectSystem.cpp:1044-1068` |
| `System:LoadTexture(szFileName, [nLoadAsCubeMap], [bClamp])` | `nTid | nil | ud` | `reference_src` | `ScriptObjectSystem.cpp:1001-1036` |
| `System:Log(arg1)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:493-500` |
| `System:LogAlways(sParam)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:424-436` |
| `System:LogToConsole(arg1)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:412-419` |
| `System:MeasureTime(sLabel)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:585-592` |
| `System:ProjectToScreen(pVec, nomodelview)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:2353-2394` |
| `System:RayTraceCheck(vPos, vPos, skipId1, skipId2)` | `(bool` | `reference_src` | `ScriptObjectSystem.cpp:2593-2620` |
| `System:RayWorldIntersection(vPos, vDir, nMaxHits, iEntTypes, skipId1, skipId2)` | `*pObj` | `reference_src` | `ScriptObjectSystem.cpp:2521-2588` |
| `System:SaveConfiguration()` | `void` | `reference_src` | `ScriptObjectSystem.cpp:2985-2992` |
| `System:ScanDirectory(pszFolderName, nScanMode, nInPack)` | `*pObj | nil` | `reference_src` | `ScriptObjectSystem.cpp:769-846` |
| `System:ScreenToTexture()` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1147-1152` |
| `System:SetBFCount(bfNumber)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:2043-2051` |
| `System:SetConsoleImage(pszName, bRemoveCurrent)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:562-580` |
| `System:SetFogColor(oColor)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1912-1922` |
| `System:SetFogEnd(fogEnd)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1873-1897` |
| `System:SetFogStart(fogStart)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1901-1908` |
| `System:SetGammaDelta(fDelta)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:2341-2351` |
| `System:SetGrasshopperCGF(nID)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:2090-2108` |
| `System:SetGrasshopperCount(bfNumber)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:2066-2075` |
| `System:SetOutdoorAmbientColor(oColor)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:2028-2039` |
| `System:SetScissor(x, y, w, h)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1749-1765` |
| `System:SetScreenFx(pszEffectName, iActive)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1631-1643` |
| `System:SetScreenFxParamFloat(pszEffectName, pszEffectParam, fValue)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1665-1681` |
| `System:SetScreenFxParamInt(pszEffectName, pszEffectParam, iValue)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1646-1662` |
| `System:SetScreenShader(pszShaderName)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1618-1628` |
| `System:SetSkyBox(pszShaderName, fBlendTime, bUseWorldBrAndColor)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1791-1802` |
| `System:SetSkyFade(m_SkyFadeStart, m_SkyFadeEnd)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:2133-2141` |
| `System:SetSystemShaderRenderFlags(pszShaderName, pszFlagName, bEnable)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:2996-3039` |
| `System:SetWaterVolumeOffset(pszWaterVolumeName, fWaterOffsetX, fWaterOffsetY, fWaterOffsetZ)` | `bool(1/nil) | void` | `reference_src` | `ScriptObjectSystem.cpp:2485-2510` |
| `System:SetWorldColor(oColor)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1999-2010` |
| `System:SetWorldColorRatio(vRatio)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:2190-2205` |
| `System:ShowConsole(nParam)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:651-659` |
| `System:ShowDebugger()` | `void` | `reference_src` | `ScriptObjectSystem.cpp:290-295` |
| `System:ViewDistanceGet()` | `fDist` | `reference_src` | `ScriptObjectSystem.cpp:1863-1868` |
| `System:ViewDistanceSet(viewDist)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:1850-1859` |
| `System:Warning(sParam)` | `void` | `reference_src` | `ScriptObjectSystem.cpp:449-460` |

---

## `_class` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `_class:_func(?)` | `?` | `mod_sdk` | `_ScriptableEx.h:428-428` |

---

## `advcam.cnt` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `advcam.cnt:GetPlayerA()` | `m_pAdvCamSystem->m_eiPlayerA` | `mod_sdk` | `ScriptObjectAdvCamSystem.cpp:57-62` |
| `advcam.cnt:GetPlayerB()` | `m_pAdvCamSystem->m_eiPlayerB` | `mod_sdk` | `ScriptObjectAdvCamSystem.cpp:77-82` |
| `advcam.cnt:SetMaxRadius(radius)` | `void` | `mod_sdk` | `ScriptObjectAdvCamSystem.cpp:85-94` |
| `advcam.cnt:SetMinRadius(radius)` | `void` | `mod_sdk` | `ScriptObjectAdvCamSystem.cpp:97-106` |
| `advcam.cnt:SetPlayerA(host)` | `void` | `mod_sdk` | `ScriptObjectAdvCamSystem.cpp:45-54` |
| `advcam.cnt:SetPlayerB(host)` | `void` | `mod_sdk` | `ScriptObjectAdvCamSystem.cpp:65-74` |

---

## `entity` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `entity:ActivatePhysics(active)` | `0` | `reference_src` | `ScriptObjectEntity.cpp:4301-4311` |
| `entity:AddDynamicLight(oVec, pDynLight, r, g, b, a, r, g, b, a, pDynLight, arg12, oVec, fAngl, nTid, nThisAreaOnly)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:3757-3975` |
| `entity:AddDynamicLight2(pObj)` | `-1 | ud | void` | `reference_src` | `ScriptObjectEntity.cpp:3585-3752` |
| `entity:AddImpulse(ipart, oVec, oVec, impulse, impulseScale)` | `nil` | `reference_src` | `ScriptObjectEntity.cpp:2183-2221` |
| `entity:AddImpulseObj(oVec, impulse)` | `nil` | `reference_src` | `ScriptObjectEntity.cpp:2223-2240` |
| `entity:ApplyForceToEnvironment(radius, force)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:3337-3347` |
| `entity:ApplyImpulseToEnvironment(pObj)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:4949-4980` |
| `entity:AttachObjectToBone(slot, boneName, [bMultipleAttachments], [bUseZOffset])` | `nil | ud` | `reference_src` | `ScriptObjectEntity.cpp:1039-1071` |
| `entity:AttachToBone(pObj, boneName)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:1100-1114` |
| `entity:AwakeCharacterPhysics(iSlot, pRootBoneName, aa.bAwake)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:1596-1612` |
| `entity:AwakeEnvironment()` | `void` | `reference_src` | `ScriptObjectEntity.cpp:5171-5186` |
| `entity:AwakePhysics(nAwake)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:1558-1580` |
| `entity:Bind(pObj, [cParam])` | `void` | `reference_src` | `ScriptObjectEntity.cpp:1116-1136` |
| `entity:BreakEntity(oVec, explosionForce, [bRigidBody], [fLifeTime], [fDensity])` | `void` | `reference_src` | `ScriptObjectEntity.cpp:2637-2731` |
| `entity:ChangeAIParameter(nParameter, fValue)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:4189-4259` |
| `entity:CheckCollisions(iEntTypes, iCollTypes)` | `psoRes | void` | `reference_src` | `ScriptObjectEntity.cpp:5067-5168` |
| `entity:CreateArticulatedBody()` | `void` | `reference_src` | `ScriptObjectEntity.cpp:814-817` |
| `entity:CreateLivingEntity(pTable, nSurfaceID)` | `nil` | `reference_src` | `ScriptObjectEntity.cpp:1199-1228` |
| `entity:CreateParticleEmitter(pObj, fTimeDelay)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:4328-4372` |
| `entity:CreateParticleEmitterEffect(nSlotId, sEffectName, fTimeDelay, oVec, oVec, fScale)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:4375-4428` |
| `entity:CreateParticleEntity(pTable)` | `nil` | `reference_src` | `ScriptObjectEntity.cpp:1170-1195` |
| `entity:CreateParticlePhys(fSize, fMass, [iSingleContact])` | `void` | `reference_src` | `ScriptObjectEntity.cpp:791-807` |
| `entity:CreateRigidBody()` | `void` | `reference_src` | `ScriptObjectEntity.cpp:809-812` |
| `entity:CreateRigidBodyPiece(fDensity, fMass, nSurfaceID)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:861-883` |
| `entity:CreateSoftEntity(fMass, fDensity, bCloth, idEnt, iPart)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:905-923` |
| `entity:CreateStaticEntity(fMass, nSurfaceID, [nSlotToUse])` | `void` | `reference_src` | `ScriptObjectEntity.cpp:886-902` |
| `entity:Damage(pObj)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:4128-4136` |
| `entity:DeleteParticleEmitter(nSlotId)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:4317-4326` |
| `entity:DestroyPhysics()` | `void` | `reference_src` | `ScriptObjectEntity.cpp:771-776` |
| `entity:DetachObjectToBone(boneName, [boneHandler])` | `void` | `reference_src` | `ScriptObjectEntity.cpp:1073-1096` |
| `entity:DisableAnimationEvent(idSource, sAnimation)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:3049-3065` |
| `entity:DoExpression(pszMorphTarget, MorphParams.fAmplitude, MorphParams.fBlendIn, MorphParams.fLength, MorphParams.fBlendOut)` | `(int | nil` | `reference_src` | `ScriptObjectEntity.cpp:4771-4799` |
| `entity:DoHam(oVec)` | `-1` | `reference_src` | `ScriptObjectEntity.cpp:3980-4014` |
| `entity:DoRandomExpressions(pszFilename, [bRaiseError])` | `(int | nil` | `reference_src` | `ScriptObjectEntity.cpp:4736-4762` |
| `entity:DrawCharacter(nPos, nMode)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:1526-1541` |
| `entity:DrawObject(nPos, nMode)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:750-766` |
| `entity:EnablePhysics(bEnable)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:782-789` |
| `entity:EnableProp(propertyID, enable)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:4073-4093` |
| `entity:EnableSave(bEnable)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:2300-2308` |
| `entity:EnableUpdate(bEnable)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:2950-2958` |
| `entity:ForceCharacterUpdate(pos)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:5045-5052` |
| `entity:GetAIName()` | `sName.c_str(` | `reference_src` | `ScriptObjectEntity.cpp:486-494` |
| `entity:GetAngles(...)` | `m_pObjectAngles` | `reference_src` | `ScriptObjectEntity.cpp:964-983` |
| `entity:GetAnimationLength(aniName, [pszAnimName])` | `fSecLen | m_pEntity->GetAnimationLengt | pAnimations->GetLen` | `reference_src` | `ScriptObjectEntity.cpp:4689-4721` |
| `entity:GetAnimationTime(nSlot, nLayer)` | `fTime` | `reference_src` | `ScriptObjectEntity.cpp:3097-3112` |
| `entity:GetBBox(phys)` | `res` | `reference_src` | `ScriptObjectEntity.cpp:2777-2812` |
| `entity:GetBoneDir(sBoneName)` | `m_memberSO[SOE_MEMBER_BONE_D | nil` | `reference_src` | `ScriptObjectEntity.cpp:3414-3454` |
| `entity:GetBoneNameFromTable(idx)` | `nil | pName` | `reference_src` | `ScriptObjectEntity.cpp:3458-3471` |
| `entity:GetBonePos(sBoneName)` | `m_memberSO[SOE_MEMBER_BONE_P | nil` | `reference_src` | `ScriptObjectEntity.cpp:3372-3407` |
| `entity:GetCameraAngles()` | `m_pCameraPosition | void` | `reference_src` | `ScriptObjectEntity.cpp:2601-2621` |
| `entity:GetCameraPosition()` | `m_pCameraPosition | void` | `reference_src` | `ScriptObjectEntity.cpp:2579-2599` |
| `entity:GetCenterOfMassPos()` | `*oVec | m_pGenVector` | `reference_src` | `ScriptObjectEntity.cpp:416-440` |
| `entity:GetCurAnimation(iPos)` | `pCharacter->GetCurAnimation( | void` | `reference_src` | `ScriptObjectEntity.cpp:3269-3287` |
| `entity:GetDirectionVector(dir)` | `m_pObjectAngles` | `reference_src` | `ScriptObjectEntity.cpp:988-1037` |
| `entity:GetDistanceFromPoint(oVec)` | `GetDistance(vPosition,m_pEnt` | `reference_src` | `ScriptObjectEntity.cpp:2282-2295` |
| `entity:GetEntitiesInContact()` | `nil | pObj` | `reference_src` | `ScriptObjectEntity.cpp:4628-4669` |
| `entity:GetHelperPos(helper, [bUseObjectSpace])` | `*oVec | m_memberSO[SOE_MEMBER_HELPER` | `reference_src` | `ScriptObjectEntity.cpp:1458-1484` |
| `entity:GetLocalBBox(arg1, arg2)` | `res` | `reference_src` | `ScriptObjectEntity.cpp:2814-2833` |
| `entity:GetMaterial()` | `m_pEntity->GetMaterial( | nil` | `reference_src` | `ScriptObjectEntity.cpp:4905-4913` |
| `entity:GetName()` | `sName.c_str(` | `reference_src` | `ScriptObjectEntity.cpp:501-507` |
| `entity:GetObjectAngles(nSlot)` | `m_pObjectAngles | void` | `reference_src` | `ScriptObjectEntity.cpp:707-723` |
| `entity:GetObjectPos(nSlot)` | `m_pObjectPos | void` | `reference_src` | `ScriptObjectEntity.cpp:668-684` |
| `entity:GetObjectStatus(nSlot)` | `*pTable | nil` | `reference_src` | `ScriptObjectEntity.cpp:2084-2120` |
| `entity:GetParticleCollisionStatus()` | `*pObj | nil` | `reference_src` | `ScriptObjectEntity.cpp:2005-2082` |
| `entity:GetPos()` | `*oVec | m_pObjectPos` | `reference_src` | `ScriptObjectEntity.cpp:390-410` |
| `entity:GetShader()` | `0 | m_pPlayer->GetEntity(` | `reference_src` | `ScriptObjectEntity.cpp:2568-2577` |
| `entity:GetState()` | `m_pEntity->GetState(` | `reference_src` | `ScriptObjectEntity.cpp:3262-3267` |
| `entity:GetTouchedPoint()` | `*oVec | -1` | `reference_src` | `ScriptObjectEntity.cpp:3500-3522` |
| `entity:GetTouchedSurfaceID()` | `-1 | hItem.idmat[1]` | `reference_src` | `ScriptObjectEntity.cpp:3476-3496` |
| `entity:GetUpdateRadius()` | `radius` | `reference_src` | `ScriptObjectEntity.cpp:2865-2873` |
| `entity:GetVelocity()` | `m_memberSO[SOE_MEMBER_OBJ_VE | nil` | `reference_src` | `ScriptObjectEntity.cpp:4934-4946` |
| `entity:GetViewDistRatio()` | `value` | `reference_src` | `ScriptObjectEntity.cpp:4994-4999` |
| `entity:GotoState(sState)` | `res` | `reference_src` | `ScriptObjectEntity.cpp:3224-3243` |
| `entity:Hide(hide)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:5056-5063` |
| `entity:InitDynamicLight(sTexName, sShaderName, nAsCubemap, fAnimSpeed, nLightStyle, fCoronaSize)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:3526-3565` |
| `entity:InsertSubpipe(iIdentifier, pName, nID)` | `res` | `reference_src` | `ScriptObjectEntity.cpp:3169-3221` |
| `entity:IsAffectedByExplosion()` | `f` | `reference_src` | `ScriptObjectEntity.cpp:621-631` |
| `entity:IsAnimationRunning(iAnimationPos)` | `bResult` | `reference_src` | `ScriptObjectEntity.cpp:2164-2181` |
| `entity:IsBound()` | `1 | nil` | `reference_src` | `ScriptObjectEntity.cpp:1159-1168` |
| `entity:IsInState(sState)` | `res` | `reference_src` | `ScriptObjectEntity.cpp:3246-3259` |
| `entity:IsPointWithinRadius(oVec)` | `GetDistance(vPosition,m_pEnt` | `reference_src` | `ScriptObjectEntity.cpp:2248-2275` |
| `entity:IsVisible()` | `int(bVis` | `reference_src` | `ScriptObjectEntity.cpp:3349-3365` |
| `entity:KillCharacter(nPos)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:576-588` |
| `entity:KillTimer()` | `void` | `reference_src` | `ScriptObjectEntity.cpp:3312-3316` |
| `entity:LoadBoat(sFileName, fMass, nSurfaceID)` | `0 | 1 | res` | `reference_src` | `ScriptObjectEntity.cpp:4029-4069` |
| `entity:LoadBreakable(sFileName)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:2624-2635` |
| `entity:LoadCharacter(sFileName, nPos)` | `bRes` | `reference_src` | `ScriptObjectEntity.cpp:514-540` |
| `entity:LoadObject(sFileName, nPos, fScale, sGeomName)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:595-619` |
| `entity:LoadObjectPiece(sFileName, idx)` | `0 | res` | `reference_src` | `ScriptObjectEntity.cpp:633-662` |
| `entity:LoadVehicle(pTable, [bDestroy])` | `nil` | `reference_src` | `ScriptObjectEntity.cpp:1230-1318` |
| `entity:NetPresent(bPresence)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:1320-1330` |
| `entity:NoExplosionCollision()` | `void` | `reference_src` | `ScriptObjectEntity.cpp:5188-5199` |
| `entity:PhysicalizeCharacter(mass, surface_idx, stiffness_scale, nPos)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:548-574` |
| `entity:PlaySound(arg1, fVolumeScale, oVec)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:2310-2349` |
| `entity:RegisterState(sState)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:3327-3334` |
| `entity:ReleaseLipSync()` | `1` | `reference_src` | `ScriptObjectEntity.cpp:4725-4731` |
| `entity:RemoveDecals()` | `void` | `reference_src` | `ScriptObjectEntity.cpp:5026-5031` |
| `entity:RemoveLight(nLightId)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:3568-3582` |
| `entity:RenderShadow(bRender, iEntityRender)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:1486-1520` |
| `entity:ResetAnimation(pos)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:1431-1441` |
| `entity:ResetHam()` | `-1` | `reference_src` | `ScriptObjectEntity.cpp:4020-4027` |
| `entity:ResetPhysics()` | `void` | `reference_src` | `ScriptObjectEntity.cpp:1582-1593` |
| `entity:SayDialog(pszFilename, nVol, fMin, fMax, [nFlags], [fClipDistance])` | `1 | nil` | `reference_src` | `ScriptObjectEntity.cpp:4808-4863` |
| `entity:SelectPipe(iIdentifier, pName, [nID])` | `void` | `reference_src` | `ScriptObjectEntity.cpp:3115-3166` |
| `entity:SetAICustomFloat(radius)` | `-1` | `reference_src` | `ScriptObjectEntity.cpp:4283-4295` |
| `entity:SetAIName(sName)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:461-469` |
| `entity:SetAngles(oVec)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:930-944` |
| `entity:SetAnimationEvent(idSource, sAnimation)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:2981-2995` |
| `entity:SetAnimationKeyEvent(szAnimation, nFrameID, udUserData)` | `nil | void` | `reference_src` | `ScriptObjectEntity.cpp:2998-3046` |
| `entity:SetAnimationSpeed(fSpeed)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:3068-3075` |
| `entity:SetAnimationTime(nSlot, nLayer, fTime)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:3078-3094` |
| `entity:SetBBox(minVec, maxVec, [phys])` | `void` | `reference_src` | `ScriptObjectEntity.cpp:2733-2775` |
| `entity:SetCharacterPhysicParams(iSlot, pRootBoneName, arg3, arg4)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:1614-1628` |
| `entity:SetColor(sName, fR, fG, fB, fA, dwMask)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:2921-2948` |
| `entity:SetDefaultIdleAnimations(pos, [animname])` | `nil` | `reference_src` | `ScriptObjectEntity.cpp:4672-4687` |
| `entity:SetHandsIKTarget(oVec)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:4919-4928` |
| `entity:SetMaterial(sMaterialName)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:4891-4901` |
| `entity:SetName(sName)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:474-481` |
| `entity:SetObjectAngles(nSlot, pAng)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:729-740` |
| `entity:SetObjectPos(nSlot, pPos)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:690-701` |
| `entity:SetObjectStatus(nSlot, pTable)` | `nil | void` | `reference_src` | `ScriptObjectEntity.cpp:2122-2157` |
| `entity:SetPhysicParams(arg1, arg2)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:1630-1638` |
| `entity:SetPos(oVec)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:447-456` |
| `entity:SetRadius(radius)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:2836-2849` |
| `entity:SetRegisterInSectors(bFlag)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:1543-1556` |
| `entity:SetScriptUpdateRate(msec)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:3318-3325` |
| `entity:SetSecondShader(pszName, iMask)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:2398-2481` |
| `entity:SetShader(pszName, iMask)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:2484-2566` |
| `entity:SetShaderFloat(sName, fFloat, dwMask, fFadeValue)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:2876-2919` |
| `entity:SetStatObjScale(fScale)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:949-956` |
| `entity:SetStateClientside(bEnable)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:1333-1343` |
| `entity:SetTimer(msec)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:3303-3310` |
| `entity:SetUpdateIfPotentiallyVisible(bEnable)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:2961-2968` |
| `entity:SetUpdateRadius(radius)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:2852-2862` |
| `entity:SetUpdateType(updateType)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:2971-2978` |
| `entity:SetViewDistRatio(value)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:5003-5011` |
| `entity:SetViewDistUnlimited()` | `void` | `reference_src` | `ScriptObjectEntity.cpp:5016-5022` |
| `entity:StartAnimation(pos, animname, [layer], [fBlendTime], [fAniSpeed], [bLooping])` | `bool(1/nil) | m_pEntity->StartAnimation(po | result | void` | `reference_src` | `ScriptObjectEntity.cpp:1352-1424` |
| `entity:StopDialog()` | `1 | nil` | `reference_src` | `ScriptObjectEntity.cpp:4867-4886` |
| `entity:SwitchLight(lightOn)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:5035-5042` |
| `entity:TrackColliders(bEnable)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:4983-4991` |
| `entity:TriggerEvent(eventType, fSuspendFireTimeout)` | `void` | `reference_src` | `ScriptObjectEntity.cpp:2353-2396` |
| `entity:Unbind(pObj, [cParam])` | `void` | `reference_src` | `ScriptObjectEntity.cpp:1138-1157` |

---

## `player.cnt` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `player.cnt:CalcDmgShakeAxis(pTable)` | `m_memberSO[SOP_MEMBER_SHAKE_` | `mod_sdk` | `ScriptObjectPlayer.cpp:725-746` |
| `player.cnt:CalculateAccuracyFactor(accuracy)` | `0.0f | m_pPlayer->CalculateAccuracy` | `mod_sdk` | `ScriptObjectPlayer.cpp:337-348` |
| `player.cnt:CanStand(oVec)` | `bCanStand` | `mod_sdk` | `ScriptObjectPlayer.cpp:2616-2625` |
| `player.cnt:CounterAdd(name, timeScale)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1608-1618` |
| `player.cnt:CounterGetValue(name)` | `m_pPlayer->CounterGetValue( ` | `mod_sdk` | `ScriptObjectPlayer.cpp:1632-1639` |
| `player.cnt:CounterIncrement(name, delta)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1620-1630` |
| `player.cnt:CounterSetEvent(name, value, eventName)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1653-1665` |
| `player.cnt:CounterSetValue(name, value)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1641-1651` |
| `player.cnt:DeselectWeapon()` | `nil | pDeselected->GetScriptObject` | `mod_sdk` | `ScriptObjectPlayer.cpp:805-815` |
| `player.cnt:DrawThirdPersonWeapon(bDraw)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:278-284` |
| `player.cnt:EnableAngleLimitH(bLimit)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:682-689` |
| `player.cnt:EnableAngleLimitV(bLimit)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:655-662` |
| `player.cnt:GetArmDamage()` | `m_pPlayer->GetArmDamage(` | `mod_sdk` | `ScriptObjectPlayer.cpp:985-990` |
| `player.cnt:GetBlindScreenPos()` | `m_pBlindScreenPos | nil` | `mod_sdk` | `ScriptObjectPlayer.cpp:1749-1764` |
| `player.cnt:GetBoneHitZone(bIdx)` | `m_pPlayer->GetBoneHitZone( b` | `mod_sdk` | `ScriptObjectPlayer.cpp:970-977` |
| `player.cnt:GetCameraOffset()` | `m_pCameraOffset` | `mod_sdk` | `ScriptObjectPlayer.cpp:784-792` |
| `player.cnt:GetCharacterAngles()` | `m_pTempAng` | `mod_sdk` | `ScriptObjectPlayer.cpp:1384-1394` |
| `player.cnt:GetColor()` | `m_pGetColor` | `mod_sdk` | `ScriptObjectPlayer.cpp:795-803` |
| `player.cnt:GetCrosshairState()` | `bResult` | `mod_sdk` | `ScriptObjectPlayer.cpp:2577-2585` |
| `player.cnt:GetCurVehicle()` | `nil | pEntity->GetScriptObject(` | `mod_sdk` | `ScriptObjectPlayer.cpp:1492-1500` |
| `player.cnt:GetCurrWeapon()` | `nil | weapon->GetScriptObject(` | `mod_sdk` | `ScriptObjectPlayer.cpp:401-409` |
| `player.cnt:GetCurrWeaponId()` | `m_pPlayer->GetSelectedWeapon` | `mod_sdk` | `ScriptObjectPlayer.cpp:719-723` |
| `player.cnt:GetFirePosAngles(pPos, pAng, pDir)` | `bool(1/nil) | nil` | `mod_sdk` | `ScriptObjectPlayer.cpp:1463-1489` |
| `player.cnt:GetHelperPos(helper, bUseObjectSpace)` | `m_memberSO[SOP_MEMBER_TV_HEL` | `mod_sdk` | `ScriptObjectPlayer.cpp:1353-1382` |
| `player.cnt:GetLegDamage()` | `m_pPlayer->GetLegDamage(` | `mod_sdk` | `ScriptObjectPlayer.cpp:1000-1005` |
| `player.cnt:GetName()` | `m_pPlayer->GetName(` | `mod_sdk` | `ScriptObjectPlayer.cpp:705-710` |
| `player.cnt:GetProjectedBloodPos(oVec, oVec, decalTableName, fDist)` | `nil` | `mod_sdk` | `ScriptObjectPlayer.cpp:2396-2493` |
| `player.cnt:GetTPVHelper(iPos, pszName)` | `m_memberSO[SOP_MEMBER_TV_HEL | nil` | `mod_sdk` | `ScriptObjectPlayer.cpp:1246-1350` |
| `player.cnt:GetTouchedMaterial()` | `nil | pObj` | `mod_sdk` | `ScriptObjectPlayer.cpp:1206-1243` |
| `player.cnt:GetTreadedOnMaterial()` | `nil | pObj` | `mod_sdk` | `ScriptObjectPlayer.cpp:1161-1204` |
| `player.cnt:GetViewIntersection(fMaxDist)` | `m_pTempObj | nil` | `mod_sdk` | `ScriptObjectPlayer.cpp:434-531` |
| `player.cnt:GetWeaponInfo()` | `m_pWeaponInfo | nil` | `mod_sdk` | `ScriptObjectPlayer.cpp:300-319` |
| `player.cnt:GetWeaponsSlots()` | `m_pWeaponSlots` | `mod_sdk` | `ScriptObjectPlayer.cpp:321-335` |
| `player.cnt:GiveBinoculars(value)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1737-1746` |
| `player.cnt:GiveFlashLight(value)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1725-1734` |
| `player.cnt:HasCollided()` | `m_pPlayer->HasCollided(` | `mod_sdk` | `ScriptObjectPlayer.cpp:1100-1104` |
| `player.cnt:HoldGun()` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1690-1694` |
| `player.cnt:HolsterGun()` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1684-1688` |
| `player.cnt:InitDynamicLight(sTexName, sShaderName)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1798-1815` |
| `player.cnt:InitStaminaTable(pTable)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1818-1844` |
| `player.cnt:InitWeapons()` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:712-717` |
| `player.cnt:IsSwimming()` | `bIsSwimming` | `mod_sdk` | `ScriptObjectPlayer.cpp:264-268` |
| `player.cnt:LoadPlayerElements()` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:2123-2331` |
| `player.cnt:MakeWeaponAvailable(nID, iMakeAvail)` | `m_pPlayer->MakeWeaponAvailab` | `mod_sdk` | `ScriptObjectPlayer.cpp:286-298` |
| `player.cnt:PlaySound(npSound, fVolumeScale, oVec)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1424-1460` |
| `player.cnt:RedirectInputTo(id, [angleDelta])` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:817-835` |
| `player.cnt:ResetCamera()` | `nil` | `mod_sdk` | `ScriptObjectPlayer.cpp:2588-2603` |
| `player.cnt:ResetRotateHead()` | `nil` | `mod_sdk` | `ScriptObjectPlayer.cpp:2606-2612` |
| `player.cnt:SavePlayerElements()` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1881-2120` |
| `player.cnt:SelectFirstWeapon()` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:271-276` |
| `player.cnt:SelectNextWeapon()` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1599-1603` |
| `player.cnt:SetAISpeedMult(pObj)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1769-1794` |
| `player.cnt:SetAngleLimitBase(oVec)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:619-633` |
| `player.cnt:SetAnimationRefSpeedCrouch(sFwd, sSide, sBack)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1585-1596` |
| `player.cnt:SetAnimationRefSpeedRun(sFwd, sSide, sBack)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1518-1529` |
| `player.cnt:SetAnimationRefSpeedWalk(sFwd, sSide, sBack)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1531-1542` |
| `player.cnt:SetAnimationRefSpeedWalkRelaxed(sFwd, sSide, sBack)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1544-1555` |
| `player.cnt:SetAnimationRefSpeedXRun(sFwd, sSide, sBack)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1571-1582` |
| `player.cnt:SetAnimationRefSpeedXWalk(sFwd, sSide, sBack)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1558-1569` |
| `player.cnt:SetBlendTime(?)` | `?` | `mod_sdk` | `ScriptObjectPlayer.cpp:159-159` |
| `player.cnt:SetCameraOffset(pTable)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:768-782` |
| `player.cnt:SetCurrWeapon(nWeaponIndex, [id])` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:364-399` |
| `player.cnt:SetDimCrouch(pObj)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:919-937` |
| `player.cnt:SetDimNormal(pObj)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:898-916` |
| `player.cnt:SetDimOverride(pObj)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:870-895` |
| `player.cnt:SetDimProne(pObj)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:940-958` |
| `player.cnt:SetDynamicsProperties(pTable)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1109-1159` |
| `player.cnt:SetGravity(fGravity)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:536-543` |
| `player.cnt:SetHeatVisionValues(sName, fFloat, dwMask, fFadeValue)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1667-1682` |
| `player.cnt:SetMaxAngleLimitH(fLimit)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:673-680` |
| `player.cnt:SetMaxAngleLimitV(fLimit)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:646-653` |
| `player.cnt:SetMinAngleLimitH(fLimit)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:664-671` |
| `player.cnt:SetMinAngleLimitV(fLimit)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:637-644` |
| `player.cnt:SetMoveParams(pObj)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1008-1095` |
| `player.cnt:SetName(szName)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:691-703` |
| `player.cnt:SetSmoothInput(input_accel, input_stop_accel, [input_accel_indoor], [input_stop_accel_indoor])` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:2628-2657` |
| `player.cnt:SetSwayAmp(fValue)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:411-418` |
| `player.cnt:SetSwayFreq(fValue)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:420-427` |
| `player.cnt:ShakeCamera(pTable, fDeg, fFreq, fTime)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:748-766` |
| `player.cnt:ShakeCameraL(ampl, freq, time)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1397-1413` |
| `player.cnt:StartDie(pTable, pTable, partid, deathType)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:838-868` |
| `player.cnt:StartFire()` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1417-1421` |
| `player.cnt:SwitchFlashLight(switchState)` | `void` | `mod_sdk` | `ScriptObjectPlayer.cpp:1712-1721` |
| `player.cnt:UseLadder(onLadder, oVec, oVec)` | `nil` | `mod_sdk` | `ScriptObjectPlayer.cpp:2496-2573` |
| `player.cnt:WaitForFireRelease(bVal)` | `m_pPlayer->GetWaitForFireRel` | `mod_sdk` | `ScriptObjectPlayer.cpp:350-362` |

---

## `serverslot` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `serverslot:BanByID()` | `nil` | `mod_sdk` | `ScriptObjectServerSlot.cpp:62-69` |
| `serverslot:BanByIP()` | `nil` | `mod_sdk` | `ScriptObjectServerSlot.cpp:71-78` |
| `serverslot:Disconnect(szCause)` | `nil` | `mod_sdk` | `ScriptObjectServerSlot.cpp:138-149` |
| `serverslot:GetColor()` | `sColor` | `mod_sdk` | `ScriptObjectServerSlot.cpp:232-241` |
| `serverslot:GetId()` | `(int` | `mod_sdk` | `ScriptObjectServerSlot.cpp:304-307` |
| `serverslot:GetModel()` | `sModel` | `mod_sdk` | `ScriptObjectServerSlot.cpp:217-226` |
| `serverslot:GetName()` | `sName` | `mod_sdk` | `ScriptObjectServerSlot.cpp:202-211` |
| `serverslot:GetPing()` | `(int` | `mod_sdk` | `ScriptObjectServerSlot.cpp:293-296` |
| `serverslot:GetPlayTime()` | `m_pSS->GetPlayTime(` | `mod_sdk` | `ScriptObjectServerSlot.cpp:299-302` |
| `serverslot:GetPlayerId()` | `nID` | `mod_sdk` | `ScriptObjectServerSlot.cpp:188-197` |
| `serverslot:IsContextReady()` | `m_pSS->IsContextReady(` | `mod_sdk` | `ScriptObjectServerSlot.cpp:282-285` |
| `serverslot:IsReady()` | `m_pSS->m_bReady` | `mod_sdk` | `ScriptObjectServerSlot.cpp:277-280` |
| `serverslot:Ready(bReady)` | `void` | `mod_sdk` | `ScriptObjectServerSlot.cpp:267-273` |
| `serverslot:ResetPlayTime()` | `void` | `mod_sdk` | `ScriptObjectServerSlot.cpp:287-291` |
| `serverslot:SendCommand(sString, tpos, tnormal, Id, iUserByte)` | `void` | `mod_sdk` | `ScriptObjectServerSlot.cpp:82-136` |
| `serverslot:SendText(sText, [lifetime])` | `void` | `mod_sdk` | `ScriptObjectServerSlot.cpp:247-262` |
| `serverslot:SetGameState(state, time)` | `void` | `mod_sdk` | `ScriptObjectServerSlot.cpp:155-167` |
| `serverslot:SetPlayerId(nID)` | `void` | `mod_sdk` | `ScriptObjectServerSlot.cpp:173-182` |

---

## `spectator.cnt` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `spectator.cnt:GetHost()` | `m_pSpectator->m_eiHost` | `mod_sdk` | `ScriptObjectSpectator.cpp:64-67` |
| `spectator.cnt:SetHost(host)` | `void` | `mod_sdk` | `ScriptObjectSpectator.cpp:52-61` |

---

## `stm` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `stm:ReadBool()` | `b | nil` | `mod_sdk` | `ScriptObjectStream.cpp:187-196` |
| `stm:ReadByte()` | `(int | nil` | `mod_sdk` | `ScriptObjectStream.cpp:154-163` |
| `stm:ReadFloat()` | `f | nil` | `mod_sdk` | `ScriptObjectStream.cpp:165-174` |
| `stm:ReadInt()` | `n | nil` | `mod_sdk` | `ScriptObjectStream.cpp:132-141` |
| `stm:ReadNumberInBits(nNumOfBits)` | `(int | nil` | `mod_sdk` | `ScriptObjectStream.cpp:198-212` |
| `stm:ReadShort()` | `(int | nil` | `mod_sdk` | `ScriptObjectStream.cpp:143-152` |
| `stm:ReadString()` | `nil | sTemp` | `mod_sdk` | `ScriptObjectStream.cpp:176-185` |
| `stm:WriteBool(b)` | `void` | `mod_sdk` | `ScriptObjectStream.cpp:112-119` |
| `stm:WriteByte(n)` | `void` | `mod_sdk` | `ScriptObjectStream.cpp:83-92` |
| `stm:WriteFloat(f)` | `void` | `mod_sdk` | `ScriptObjectStream.cpp:94-101` |
| `stm:WriteInt(n)` | `void` | `mod_sdk` | `ScriptObjectStream.cpp:63-70` |
| `stm:WriteNumberInBits(n, nNumOfBits)` | `void` | `mod_sdk` | `ScriptObjectStream.cpp:121-130` |
| `stm:WriteShort(n)` | `void` | `mod_sdk` | `ScriptObjectStream.cpp:72-81` |
| `stm:WriteString(s)` | `void` | `mod_sdk` | `ScriptObjectStream.cpp:103-110` |

---

## `synched2d.cnt` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `synched2d.cnt:GetColumnCount()` | `(int` | `mod_sdk` | `ScriptObjectSynched2DTable.cpp:144-149` |
| `synched2d.cnt:GetEntryFloatXY(iX, iY)` | `0.0f | ref.GetFloat( | void` | `mod_sdk` | `ScriptObjectSynched2DTable.cpp:91-108` |
| `synched2d.cnt:GetEntryXY(iX, iY)` | `ref.GetFloat( | szOutBuffer | void` | `mod_sdk` | `ScriptObjectSynched2DTable.cpp:111-134` |
| `synched2d.cnt:GetLineCount()` | `(int` | `mod_sdk` | `ScriptObjectSynched2DTable.cpp:137-142` |
| `synched2d.cnt:SetEntriesY(iY, fValue)` | `void` | `mod_sdk` | `ScriptObjectSynched2DTable.cpp:62-88` |
| `synched2d.cnt:SetEntryXY(iX, iY, fValue)` | `void` | `mod_sdk` | `ScriptObjectSynched2DTable.cpp:31-59` |

---

## `vehicle.cnt` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `vehicle.cnt:AnimateMountedWeapon(sanim_name)` | `void` | `mod_sdk` | `ScriptObjectVehicle.cpp:839-854` |
| `vehicle.cnt:AnimateUsers(aniId)` | `void` | `mod_sdk` | `ScriptObjectVehicle.cpp:824-837` |
| `vehicle.cnt:EnableLights(lights)` | `void` | `mod_sdk` | `ScriptObjectVehicle.cpp:786-795` |
| `vehicle.cnt:GetVehicleStatus()` | `m_GetVehicleStatus | void` | `mod_sdk` | `ScriptObjectVehicle.cpp:468-506` |
| `vehicle.cnt:GetVehicleVelocity()` | `fVelocity` | `mod_sdk` | `ScriptObjectVehicle.cpp:448-465` |
| `vehicle.cnt:GetVertDeviation()` | `res` | `mod_sdk` | `ScriptObjectVehicle.cpp:711-726` |
| `vehicle.cnt:GetWheelStatus(nWheel)` | `m_GetWheelStatus` | `mod_sdk` | `ScriptObjectVehicle.cpp:421-442` |
| `vehicle.cnt:HandBreak(bBreak)` | `nil` | `mod_sdk` | `ScriptObjectVehicle.cpp:546-555` |
| `vehicle.cnt:HasAccelerated()` | `m_pVehicle->HasAccelerated(` | `mod_sdk` | `ScriptObjectVehicle.cpp:529-533` |
| `vehicle.cnt:InitLights(szName, szName, szName, szName, szName, szName, szName, szName)` | `void` | `mod_sdk` | `ScriptObjectVehicle.cpp:731-783` |
| `vehicle.cnt:IsBreaking()` | `m_pVehicle->IsBreaking(` | `mod_sdk` | `ScriptObjectVehicle.cpp:538-542` |
| `vehicle.cnt:ReleaseUser(playerid, szHelperName, szAnimName, [angle], [iSlot])` | `void` | `mod_sdk` | `ScriptObjectVehicle.cpp:276-412` |
| `vehicle.cnt:SetCameraParameters(pTable)` | `m_pVehicle!=0` | `mod_sdk` | `ScriptObjectVehicle.cpp:606-633` |
| `vehicle.cnt:SetDrivingParameters(pTable)` | `m_pVehicle!=0` | `mod_sdk` | `ScriptObjectVehicle.cpp:557-603` |
| `vehicle.cnt:SetGravity()` | `void` | `mod_sdk` | `ScriptObjectVehicle.cpp:705-708` |
| `vehicle.cnt:SetUser(nPlayerid, szHelperName, szAnimName, arg4, iSlot)` | `void` | `mod_sdk` | `ScriptObjectVehicle.cpp:148-273` |
| `vehicle.cnt:SetVehicleEngineHealth(fEngineHealth)` | `void` | `mod_sdk` | `ScriptObjectVehicle.cpp:131-140` |
| `vehicle.cnt:SetWaterVehicleParameters(pTable)` | `m_pVehicle!=0` | `mod_sdk` | `ScriptObjectVehicle.cpp:638-702` |
| `vehicle.cnt:SetWeaponLimits(m_pVehicle, m_pVehicle, m_pVehicle, m_pVehicle)` | `void` | `mod_sdk` | `ScriptObjectVehicle.cpp:797-809` |
| `vehicle.cnt:SetWeaponName(wpnName, wpnName)` | `void` | `mod_sdk` | `ScriptObjectVehicle.cpp:811-820` |
| `vehicle.cnt:WakeUp()` | `void` | `mod_sdk` | `ScriptObjectVehicle.cpp:509-524` |

---

## `weapon.cnt` Methods

| Lua Call Signature | Return Hint | Source | C++ Implementation (`file:lines`) |
| :--- | :--- | :--- | :--- |
| `weapon.cnt:AttachObjectToBone(arg1, boneName)` | `nil | ud` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:862-882` |
| `weapon.cnt:CacheObject(geometryName)` | `void` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:918-926` |
| `weapon.cnt:DetachObjectToBone(boneName, boneHandler)` | `void` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:886-916` |
| `weapon.cnt:DrawScopeFlare(pObj)` | `-1 | void` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:928-1068` |
| `weapon.cnt:GetAnimationLength(aniName)` | `length` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:410-421` |
| `weapon.cnt:GetBonePos(sBoneName)` | `m_pMemberBonePos | nil` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:687-721` |
| `weapon.cnt:GetCurAnimation()` | `m_pWeaponClass->GetCharacter | void` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:423-435` |
| `weapon.cnt:GetInstantHit(pObj)` | `nil | pTable` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:567-669` |
| `weapon.cnt:GetPos()` | `*oVec` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:449-457` |
| `weapon.cnt:GetProjectileFiringAngle(v, g, x, y)` | `0 | RAD2DEG(-angle | RAD2DEG(angle` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:745-784` |
| `weapon.cnt:Hit(pHit)` | `void` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:787-837` |
| `weapon.cnt:IsAnimationRunning()` | `bResult` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:437-447` |
| `weapon.cnt:LoadObject(geometryName)` | `void` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:852-859` |
| `weapon.cnt:ResetAnimation(arg1, szAnim)` | `void` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:328-392` |
| `weapon.cnt:SetAnimationFrame(animname, nFrame)` | `bool(1/nil) | nil | res` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:394-408` |
| `weapon.cnt:SetAnimationKeyEvent(szAnimation, nFrameID, udUserData)` | `nil | void` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:228-251` |
| `weapon.cnt:SetBindBone(sBone)` | `void` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:218-225` |
| `weapon.cnt:SetFirstPersonWeaponPos(oVec, oVec)` | `void` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:546-558` |
| `weapon.cnt:SetHoldingType(type)` | `void` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:842-850` |
| `weapon.cnt:SetName(sName)` | `void` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:185-192` |
| `weapon.cnt:SetShaderFloat(sName, fFloat, dwMask, fFadeValue)` | `void` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:194-216` |
| `weapon.cnt:SetWeaponFireParams(pObj)` | `void` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:462-538` |
| `weapon.cnt:StartAnimation(pos, animname, layer, fBlendTime, fAniSpeed, bLooping)` | `bool(1/nil) | nil | result` | `mod_sdk` | `ScriptObjectWeaponClass.cpp:253-326` |

---

## C++-Injected Lua Global Constants (`SetGlobalValue`)

| Lua Global Constant | C++ Expression / Value | Module |
| :--- | :--- | :--- |
| `ADVCAMSYSTEM_CLASS_ID` | `ADVCAMSYSTEM_CLASS_ID` | `CryGame` |
| `AIEVENT_AGENTDIED` | `AIEVENT_AGENTDIED` | `CryGame` |
| `AIEVENT_CLEAR` | `AIEVENT_CLEAR` | `CryGame` |
| `AIEVENT_DISABLE` | `AIEVENT_DISABLE` | `CryGame` |
| `AIEVENT_DROPBEACON` | `AIEVENT_DROPBEACON` | `CryGame` |
| `AIEVENT_ENABLE` | `AIEVENT_ENABLE` | `CryGame` |
| `AIEVENT_ONBODYSENSOR` | `AIEVENT_ONBODYSENSOR` | `CryGame` |
| `AIEVENT_ONVISUALSTIMULUS` | `AIEVENT_ONVISUALSTIMULUS` | `CryGame` |
| `AIEVENT_PATHFINDOFF` | `AIEVENT_PATHFINDOFF` | `CryGame` |
| `AIEVENT_PATHFINDON` | `AIEVENT_PATHFINDON` | `CryGame` |
| `AIEVENT_REJECT` | `AIEVENT_REJECT` | `CryGame` |
| `AIEVENT_SLEEP` | `AIEVENT_SLEEP` | `CryGame` |
| `AIEVENT_WAKEUP` | `AIEVENT_WAKEUP` | `CryGame` |
| `AIOBJECT_ATTRIBUTE` | `AIOBJECT_ATTRIBUTE` | `CryGame` |
| `AIOBJECT_BOAT` | `AIOBJECT_BOAT` | `CryGame` |
| `AIOBJECT_CAR` | `AIOBJECT_CAR` | `CryGame` |
| `AIOBJECT_DUMMY` | `AIOBJECT_DUMMY` | `CryGame` |
| `AIOBJECT_HELICOPTER` | `AIOBJECT_HELICOPTER` | `CryGame` |
| `AIOBJECT_MOUNTEDWEAPON` | `AIOBJECT_MOUNTEDWEAPON` | `CryGame` |
| `AIOBJECT_NONE` | `AIOBJECT_NONE` | `CryGame` |
| `AIOBJECT_PLAYER` | `AIOBJECT_PLAYER` | `CryGame` |
| `AIOBJECT_PUPPET` | `AIOBJECT_PUPPET` | `CryGame` |
| `AIOBJECT_SNDSUPRESSOR` | `AIOBJECT_SNDSUPRESSOR` | `CryGame` |
| `AIOBJECT_WAYPOINT` | `AIOBJECT_WAYPOINT` | `CryGame` |
| `AIPARAM_ACCURACY` | `3` | `CryGame` |
| `AIPARAM_AGGRESION` | `4` | `CryGame` |
| `AIPARAM_ATTACKRANGE` | `2` | `CryGame` |
| `AIPARAM_COMMRANGE` | `8` | `CryGame` |
| `AIPARAM_FOV` | `7` | `CryGame` |
| `AIPARAM_FWDSPEED` | `9` | `CryGame` |
| `AIPARAM_GROUPID` | `5` | `CryGame` |
| `AIPARAM_RESPONSIVENESS` | `10` | `CryGame` |
| `AIPARAM_SIGHTRANGE` | `1` | `CryGame` |
| `AIPARAM_SOUNDRANGE` | `6` | `CryGame` |
| `AIPARAM_SPECIES` | `11` | `CryGame` |
| `AIREADIBILITY_INTERESTING` | `AIREADIBILITY_INTERESTING` | `CryGame` |
| `AIREADIBILITY_LOST` | `AIREADIBILITY_LOST` | `CryGame` |
| `AIREADIBILITY_NOPRORITY` | `AIREADIBILITY_NOPRIORITY` | `CryGame` |
| `AIREADIBILITY_NORMAL` | `AIREADIBILITY_NORMAL` | `CryGame` |
| `AIREADIBILITY_SEEN` | `AIREADIBILITY_SEEN` | `CryGame` |
| `BITMASK_OBJECT` | `BITMASK_OBJECT` | `CryGame` |
| `BITMASK_PLAYER` | `BITMASK_PLAYER` | `CryGame` |
| `BITMASK_WEAPON` | `BITMASK_WEAPON` | `CryGame` |
| `BODYPOS_CROUCH` | `BODYPOS_CROUCH` | `CryGame` |
| `BODYPOS_PRONE` | `BODYPOS_PRONE` | `CryGame` |
| `BODYPOS_RELAX` | `BODYPOS_RELAX` | `CryGame` |
| `BODYPOS_STAND` | `BODYPOS_STAND` | `CryGame` |
| `BODYPOS_STEALTH` | `BODYPOS_STEALTH` | `CryGame` |
| `CGS_COUNTDOWN` | `1` | `CryGame` |
| `CGS_INPROGRESS` | `0` | `CryGame` |
| `CGS_INTERMISSION` | `3` | `CryGame` |
| `CGS_PREWAR` | `2` | `CryGame` |
| `CMD_ATTACK` | `CMD_ATTACK` | `CryGame` |
| `CMD_BARRAGEFIRE` | `CMD_BARRAGEFIRE` | `CryGame` |
| `CMD_COVER` | `CMD_COVER` | `CryGame` |
| `CMD_DEFEND` | `CMD_DEFEND` | `CryGame` |
| `CMD_GO` | `CMD_GO` | `CryGame` |
| `CRYPARTICLE_ONE_TIME_SPAWN` | `CryParticleSpawnInfo::FLAGS_ONE_TIME_SPAWN` | `CrySystem` |
| `CRYPARTICLE_RAIN_MODE` | `CryParticleSpawnInfo::FLAGS_RAIN_MODE` | `CrySystem` |
| `Client` | `nil` | `CryGame` |
| `ClientStuff` | `nil` | `CryGame` |
| `DynamicMusic` | `nil` | `CrySoundSystem` |
| `EAXPresetDB` | `nil` | `Editor` |
| `ENTITYPROP_CASTSHADOWS` | `ENTITYPROP_CASTSHADOWS` | `CrySystem` |
| `ENTITYPROP_DONOTCHECKVIS` | `ENTITYPROP_DONOTCHECKVIS` | `CrySystem` |
| `ENTITYTYPE_OWNTEAM` | `ENTITYTYPE_OWNTEAM` | `CryGame` |
| `ENTITYTYPE_PLAYER` | `ENTITYTYPE_PLAYER` | `CryGame` |
| `ENTITYTYPE_WAYPOINT` | `ENTITYTYPE_WAYPOINT` | `CryGame` |
| `FireActivation_OnHold` | `eHolding` | `CryGame` |
| `FireActivation_OnPress` | `ePressing` | `CryGame` |
| `FireActivation_OnRelease` | `eReleasing` | `CryGame` |
| `GameRules` | `nil` | `CryGame` |
| `HM_FARTHEST_FROM_FORMATION` | `11` | `CryGame` |
| `HM_FARTHEST_FROM_GROUP` | `3` | `CryGame` |
| `HM_FARTHEST_FROM_LASTOPRESULT` | `21` | `CryGame` |
| `HM_FARTHEST_FROM_TARGET` | `1` | `CryGame` |
| `HM_FRONTLEFTMOST_FROM_TARGET` | `8` | `CryGame` |
| `HM_FRONTRIGHTMOST_FROM_TARGET` | `9` | `CryGame` |
| `HM_LEFTMOST_FROM_TARGET` | `5` | `CryGame` |
| `HM_NEAREST` | `0` | `CryGame` |
| `HM_NEAREST_TO_FORMATION` | `10` | `CryGame` |
| `HM_NEAREST_TO_GROUP` | `4` | `CryGame` |
| `HM_NEAREST_TO_LASTOPRESULT` | `20` | `CryGame` |
| `HM_NEAREST_TO_LASTOPRESULT_NOSAME` | `22` | `CryGame` |
| `HM_NEAREST_TO_TARGET` | `2` | `CryGame` |
| `HM_RANDOM` | `7` | `CryGame` |
| `HM_RIGHTMOST_FROM_TARGET` | `6` | `CryGame` |
| `Mission` | `nil` | `CryGame` |
| `PHYSICPARAM_ARTICULATED` | `PHYSICPARAM_ARTICULATED` | `CrySystem` |
| `PHYSICPARAM_BUOYANCY` | `PHYSICPARAM_BUOYANCY` | `CrySystem` |
| `PHYSICPARAM_CONSTRAINT` | `PHYSICPARAM_CONSTRAINT` | `CrySystem` |
| `PHYSICPARAM_FLAGS` | `PHYSICPARAM_FLAGS` | `CrySystem` |
| `PHYSICPARAM_JOINT` | `PHYSICPARAM_JOINT` | `CrySystem` |
| `PHYSICPARAM_PARTICLE` | `PHYSICPARAM_PARTICLE` | `CrySystem` |
| `PHYSICPARAM_PART_FLAGS` | `PHYSICPARAM_PART_FLAGS` | `CrySystem` |
| `PHYSICPARAM_PLAYERDIM` | `PHYSICPARAM_PLAYERDIM` | `CrySystem` |
| `PHYSICPARAM_PLAYERDYN` | `PHYSICPARAM_PLAYERDYN` | `CrySystem` |
| `PHYSICPARAM_REMOVE_CONSTRAINT` | `PHYSICPARAM_REMOVE_CONSTRAINT` | `CrySystem` |
| `PHYSICPARAM_ROPE` | `PHYSICPARAM_ROPE` | `CrySystem` |
| `PHYSICPARAM_SIMULATION` | `PHYSICPARAM_SIMULATION` | `CrySystem` |
| `PHYSICPARAM_SOFTBODY` | `PHYSICPARAM_SOFTBODY` | `CrySystem` |
| `PHYSICPARAM_VEHICLE` | `PHYSICPARAM_VEHICLE` | `CrySystem` |
| `PHYSICPARAM_VELOCITY` | `PHYSICPARAM_VELOCITY` | `CrySystem` |
| `PHYSICPARAM_WHEEL` | `PHYSICPARAM_WHEEL` | `CrySystem` |
| `PICK_SELADD` | `PICK_SELADD` | `CryGame` |
| `PICK_SELONLY` | `PICK_SELONLY` | `CryGame` |
| `PICK_SELSUB` | `PICK_SELSUB` | `CryGame` |
| `PLAYER_CLASS_ID` | `PLAYER_CLASS_ID` | `CryGame` |
| `PVS_DRIVER` | `CPlayer::PVS_DRIVER` | `CryGame` |
| `PVS_GUNNER` | `CPlayer::PVS_GUNNER` | `CryGame` |
| `PVS_OUT` | `CPlayer::PVS_OUT` | `CryGame` |
| `PVS_PASSENGER` | `CPlayer::PVS_PASSENGER` | `CryGame` |
| `SCANDIR_ALL` | `SCANDIR_ALL` | `CrySystem` |
| `SCANDIR_FILES` | `SCANDIR_FILES` | `CrySystem` |
| `SCANDIR_SUBDIRS` | `SCANDIR_SUBDIRS` | `CrySystem` |
| `SIGNALFILTER_ANYONEINCOMM` | `4` | `CryGame` |
| `SIGNALFILTER_GROUPONLY` | `2` | `CryGame` |
| `SIGNALFILTER_HALFOFGROUP` | `12` | `CryGame` |
| `SIGNALFILTER_LASTOP` | `1` | `CryGame` |
| `SIGNALFILTER_NEARESTGROUP` | `9` | `CryGame` |
| `SIGNALFILTER_NEARESTINCOMM` | `SIGNALFILTER_NEARESTINCOMM` | `CryGame` |
| `SIGNALFILTER_SPECIESONLY` | `3` | `CryGame` |
| `SIGNALFILTER_SUPERGROUP` | `6` | `CryGame` |
| `SIGNALFILTER_SUPERSPECIES` | `7` | `CryGame` |
| `SIGNALFILTER_SUPERTARGET` | `8` | `CryGame` |
| `SIGNALFILTER_TARGET` | `5` | `CryGame` |
| `SIGNALID_READIBILITY` | `100` | `CryGame` |
| `SIGNALID_THROWGRENADE` | `-10` | `CryGame` |
| `SOUNDSCALE_DEAFNESS` | `SOUNDSCALE_DEAFNESS` | `CrySystem` |
| `SOUNDSCALE_MASTER` | `SOUNDSCALE_MASTER` | `CrySystem` |
| `SOUNDSCALE_MISSIONHINT` | `SOUNDSCALE_MISSIONHINT` | `CrySystem` |
| `SOUNDSCALE_SCALEABLE` | `SOUNDSCALE_SCALEABLE` | `CrySystem` |
| `SOUNDSCALE_UNDERWATER` | `SOUNDSCALE_UNDERWATER` | `CrySystem` |
| `SOUND_DOPPLER` | `FLAG_SOUND_DOPPLER` | `CrySystem` |
| `SOUND_FADE_OUT_UNDERWATER` | `FLAG_SOUND_FADE_OUT_UNDERWATER` | `CrySystem` |
| `SOUND_INDOOR` | `FLAG_SOUND_INDOOR` | `CrySystem` |
| `SOUND_LOAD_SYNCHRONOUSLY` | `FLAG_SOUND_LOAD_SYNCHRONOUSLY` | `CrySystem` |
| `SOUND_LOOP` | `FLAG_SOUND_LOOP` | `CrySystem` |
| `SOUND_MUSIC` | `FLAG_SOUND_MUSIC` | `CrySystem` |
| `SOUND_NO_SW_ATTENUATION` | `FLAG_SOUND_NO_SW_ATTENUATION` | `CrySystem` |
| `SOUND_OCCLUSION` | `FLAG_SOUND_OCCLUSION` | `CrySystem` |
| `SOUND_OUTDOOR` | `FLAG_SOUND_OUTDOOR` | `CrySystem` |
| `SOUND_RADIUS` | `FLAG_SOUND_RADIUS` | `CrySystem` |
| `SOUND_RELATIVE` | `FLAG_SOUND_RELATIVE` | `CrySystem` |
| `SOUND_STEREO` | `FLAG_SOUND_STEREO` | `CrySystem` |
| `SOUND_STREAM` | `FLAG_SOUND_STREAM` | `CrySystem` |
| `SOUND_UNSCALABLE` | `FLAG_SOUND_UNSCALABLE` | `CrySystem` |
| `SOUND_VOLUMESCALEMISSIONHINT` | `0.45f` | `CrySystem` |
| `SPECTATOR_CLASS_ID` | `SPECTATOR_CLASS_ID` | `CryGame` |
| `SYNCHED2DTABLE_CLASS_ID` | `SYNCHED2DTABLE_CLASS_ID` | `CryGame` |
| `ScriptEvent_Activate` | `ScriptEvent_Activate` | `CryEntitySystem` |
| `ScriptEvent_AllClear` | `ScriptEvent_AllClear` | `CryEntitySystem` |
| `ScriptEvent_AnimationKey` | `ScriptEvent_AnimationKey` | `CryEntitySystem` |
| `ScriptEvent_Command` | `ScriptEvent_Command` | `CryEntitySystem` |
| `ScriptEvent_CycleGrenade` | `ScriptEvent_CycleGrenade` | `CryEntitySystem` |
| `ScriptEvent_CycleVehiclePos` | `ScriptEvent_CycleVehiclePos` | `CryEntitySystem` |
| `ScriptEvent_Deactivate` | `ScriptEvent_Deactivate` | `CryEntitySystem` |
| `ScriptEvent_Deafened` | `ScriptEvent_Deafened` | `CryEntitySystem` |
| `ScriptEvent_Die` | `ScriptEvent_Die` | `CryEntitySystem` |
| `ScriptEvent_DropItem` | `ScriptEvent_DropItem` | `CryEntitySystem` |
| `ScriptEvent_EndAnimation` | `ScriptEvent_EndAnimation` | `CryEntitySystem` |
| `ScriptEvent_EnterWater` | `ScriptEvent_EnterWater` | `CryEntitySystem` |
| `ScriptEvent_Expression` | `ScriptEvent_Expression` | `CryEntitySystem` |
| `ScriptEvent_Fire` | `ScriptEvent_Fire` | `CryEntitySystem` |
| `ScriptEvent_FireCancel` | `ScriptEvent_FireCancel` | `CryEntitySystem` |
| `ScriptEvent_FireGrenade` | `ScriptEvent_FireGrenade` | `CryEntitySystem` |
| `ScriptEvent_FireModeChange` | `ScriptEvent_FireModeChange` | `CryEntitySystem` |
| `ScriptEvent_FlashLightSwitch` | `ScriptEvent_FlashLightSwitch` | `CryEntitySystem` |
| `ScriptEvent_Hit` | `ScriptEvent_Hit` | `CryEntitySystem` |
| `ScriptEvent_InVehicleAmmo` | `ScriptEvent_InVehicleAmmo` | `CryEntitySystem` |
| `ScriptEvent_InVehicleAnimation` | `ScriptEvent_InVehicleAnimation` | `CryEntitySystem` |
| `ScriptEvent_ItemActivated` | `ScriptEvent_ItemActivated` | `CryEntitySystem` |
| `ScriptEvent_Jump` | `ScriptEvent_Jump` | `CryEntitySystem` |
| `ScriptEvent_Land` | `ScriptEvent_Land` | `CryEntitySystem` |
| `ScriptEvent_MeleeAttack` | `ScriptEvent_MeleeAttack` | `CryEntitySystem` |
| `ScriptEvent_PhysCollision` | `ScriptEvent_PhysCollision` | `CryEntitySystem` |
| `ScriptEvent_PhysicalizeOnDemand` | `ScriptEvent_PhysicalizeOnDemand` | `CryEntitySystem` |
| `ScriptEvent_ProcessCharacterEffects` | `ScriptEvent_ProcessCharacterEffects` | `CryEntitySystem` |
| `ScriptEvent_Reload` | `ScriptEvent_Reload` | `CryEntitySystem` |
| `ScriptEvent_Reset` | `ScriptEvent_Reset` | `CryEntitySystem` |
| `ScriptEvent_Respawn` | `ScriptEvent_Respawn` | `CryEntitySystem` |
| `ScriptEvent_SelectWeapon` | `ScriptEvent_SelectWeapon` | `CryEntitySystem` |
| `ScriptEvent_StanceChange` | `ScriptEvent_StanceChange` | `CryEntitySystem` |
| `ScriptEvent_StartAnimation` | `ScriptEvent_StartAnimation` | `CryEntitySystem` |
| `ScriptEvent_StopFiring` | `ScriptEvent_StopFiring` | `CryEntitySystem` |
| `ScriptEvent_Timer` | `ScriptEvent_Timer` | `CryEntitySystem` |
| `ScriptEvent_Use` | `ScriptEvent_Use` | `CryEntitySystem` |
| `ScriptEvent_ViewModeChange` | `ScriptEvent_ViewModeChange` | `CryEntitySystem` |
| `ScriptEvent_WeaponReady` | `ScriptEvent_WeaponReady` | `CryEntitySystem` |
| `ScriptEvent_ZoomIn` | `ScriptEvent_ZoomIn` | `CryEntitySystem` |
| `ScriptEvent_ZoomOut` | `ScriptEvent_ZoomOut` | `CryEntitySystem` |
| `ScriptEvent_ZoomToggle` | `ScriptEvent_ZoomToggle` | `CryEntitySystem` |
| `Server` | `nil` | `CryGame` |
| `SoundPresetDB` | `nil` | `Editor` |
| `UI` | `nil` | `CryGame` |
| `VF_REQUIRE_NET_SYNC` | `VF_REQUIRE_NET_SYNC` | `CryGame` |
| `_CheckpointRapidReloadCount` | `s_rapidReloadCount` | `CryGame` |
| `_CheckpointSpawnGrace` | `1` | `CryGame` |
| `__tz0` | `"3423"` | `CryGame` |
| `__tz1` | `"31337"` | `CryGame` |
| `_aitick` | `0` | `CrySystem` |
| `_frametime` | `0` | `CrySystem` |
| `_g_IsBulkReloadTeardown` | `1` | `CryGame` |
| `_localplayer` | `nil` | `CryGame` |
| `_time` | `0` | `CrySystem` |
| `cl_display_hud` | `1` | `CryGame` |
| `eUT_Always` | `eUT_Always` | `CrySystem` |
| `eUT_InViewRange` | `eUT_InViewRange` | `CrySystem` |
| `eUT_Never` | `eUT_Never` | `CrySystem` |
| `eUT_Physics` | `eUT_Physics` | `CrySystem` |
| `eUT_PhysicsPostStep` | `eUT_PhysicsPostStep` | `CrySystem` |
| `eUT_PhysicsVisible` | `eUT_PhysicsVisible` | `CrySystem` |
| `eUT_PotVisible` | `eUT_PotVisible` | `CrySystem` |
| `eUT_Unconditional` | `eUT_Unconditional` | `CrySystem` |
| `eUT_Visible` | `eUT_Visible` | `CrySystem` |
| `ent_independent` | `ent_independent` | `CrySystem` |
| `ent_living` | `ent_living` | `CrySystem` |
| `ent_rigid` | `ent_rigid` | `CrySystem` |
| `ent_sleeping_rigid` | `ent_sleeping_rigid` | `CrySystem` |
| `ent_static` | `ent_static` | `CrySystem` |
| `ent_terrain` | `ent_terrain` | `CrySystem` |
| `g_ArmorPlateJustTriggered` | `1` | `CryGame` |
| `g_InCutScene` | `0` | `CryGame` |
| `g_LevelName` | `"Intro"` | `CryGame` |
| `g_Menu3D` | `0` | `CryGame` |
| `g_NextArmorPlateConsumed` | `0` | `CryGame` |
| `g_PhoneFireClicked` | `g_bTacticalPhoneFireClicked ? 1 : 0` | `CryGame` |
| `g_PhoneObjClampedScroll` | `clampedScroll` | `CryGame` |
| `g_PhoneScrollDelta` | `g_nTacticalPhoneScrollDelta` | `CryGame` |
| `g_RepairPromptVehicleHealth` | `(pBestRepairVeh && pBestVehObj` | `CryGame` |
| `g_RepairingVehicleActive` | `0` | `CryGame` |
| `g_gore` | `szCleanVal` | `CryGame` |
| `geom_collides` | `geom_collides` | `CrySystem` |
| `geom_colltype0` | `geom_colltype0` | `CrySystem` |
| `geom_colltype_explosion` | `geom_colltype_explosion` | `CrySystem` |
| `geom_colltype_player` | `geom_colltype_player` | `CrySystem` |
| `geom_colltype_ray` | `geom_colltype_ray` | `CrySystem` |
| `geom_colltype_vehicle` | `geom_colltype3` | `CrySystem` |
| `geom_floats` | `geom_floats` | `CrySystem` |
| `hud_disableradar` | `0` | `CryGame` |
| `lef_push_objects` | `lef_push_objects` | `CrySystem` |
| `lef_push_players` | `lef_push_players` | `CrySystem` |
| `lef_snap_velocities` | `lef_snap_velocities` | `CrySystem` |
| `p_speed_run` | `vMoveDirA.Length(` | `CryGame` |
| `particle_constant_orientation` | `particle_constant_orientation` | `CrySystem` |
| `particle_no_path_alignment` | `particle_no_path_alignment` | `CrySystem` |
| `particle_no_roll` | `particle_no_roll` | `CrySystem` |
| `particle_no_spin` | `particle_no_spin` | `CrySystem` |
| `particle_single_contact` | `particle_single_contact` | `CrySystem` |
| `particle_traceable` | `particle_traceable` | `CrySystem` |
| `pef_fixed_damping` | `pef_fixed_damping` | `CrySystem` |
| `pef_monitor_collisions` | `pef_monitor_collisions` | `CrySystem` |
| `pef_monitor_state_changes` | `pef_monitor_state_changes` | `CrySystem` |
| `pef_never_affect_triggers` | `pef_never_affect_triggers` | `CrySystem` |
| `pef_pushable_by_players` | `pef_pushable_by_players` | `CrySystem` |
| `pef_traceable` | `pef_traceable` | `CrySystem` |
| `ref_use_simple_solver` | `ref_use_simple_solver` | `CrySystem` |
| `rope_collides` | `rope_collides` | `CrySystem` |
| `rope_traceable` | `rope_traceable` | `CrySystem` |
| `s_MasterVolume` | `1.0f` | `CryGame` |
