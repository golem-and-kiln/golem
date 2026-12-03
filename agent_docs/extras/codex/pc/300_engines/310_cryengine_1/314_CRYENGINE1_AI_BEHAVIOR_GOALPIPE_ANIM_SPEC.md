# 314 — CryEngine 1 AI Sensory, Behavior, GoalPipe & Animation Proxy Spec

> **Dewey Shelf:** `300_engines/310_cryengine_1`
> **Primary Files:** `utilities/src/CryGame/XPuppetProxy.h/.cpp`, `AIHandler.cpp`, `CryAISystem/`, `Scripts/AI/Behaviors/*.lua`

---

## 1. The 3-Layer AI Control Loop (`CryAISystem` $\rightarrow$ `XPuppetProxy` $\rightarrow$ Lua Behavior)

1. **`CryAISystem.dll` (`CPuppet` / `CPipeUser`)**:
   - Computes vision/hearing stimulus events (`OnPlayerSeen`, `OnInterestingSoundHeard`, `OnBulletRain`, `OnThreateningSoundHeard`) and steps atomic **GoalOps** inside the active **GoalPipe** (`approach`, `backoff`, `firecmd`, `bodypos`, `run`, `locate`, `signal`).
2. **`CXPuppetProxy` (`XPuppetProxy.cpp`) & `CAIHandler` (`AIHandler.cpp`)**:
   - Bridges C++ `CPuppet` decisions to Lua `Scripts/AI/Behaviors/<Behavior>.lua` (`CAIHandler::AIMind` / `AISignal`) and drives `ICryCharInstance` skeletal animation layers (`Layer 0` idle/upper/action vs movement animation state):
     - **T-Pose / Sliding Guardrail**: `m_bPrevMoving` tracks transitions between stationary and moving states so `StartAnimation(0, ...)` properly starts walk/run locomotion animations (`ACT_WALK` / `ACT_RUN`) whenever horizontal velocity / `SOP` movement state begins, and `BasicAI` initializes valid `AnimTable` / default idle animations on spawn/reset.
3. **Lua Behavior Tables (`Scripts/AI/Behaviors/*.lua`)**:
   - Every AI entity has a `JOB` behavior, a current `Behaviour` table (`Idle`, `Alert`, `Attack`, `Hunt`), and a fallback `DEFAULT` behavior (`Scripts/AI/Behaviors/DEFAULT.lua`).
   - Calling `entity:SelectPipe(0, "pipe_name", target)` switches the C++ GoalPipe; `AI:Signal(SIGNALFILTER_*, 1, "SIGNAL_NAME", entity.id)` coordinates squadmates.
   - **Lua 4.0 Rule in `Behaviors/*.lua`**: `AIBehaviour.lua` loads all behavior files dynamically via `Script:ReloadScript(...)`. **Never** place file-local helper functions (`local Foo = ...`) at the top of a behavior `.lua` file and call them from behavior callbacks — Lua 4.0 rejects outer-local access (`cannot access a variable in outer function`)! Put shared helpers on `AIBehaviour` or `AI_*` global helper tables.
