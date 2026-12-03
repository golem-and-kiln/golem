#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include <cstdio>
#include <mutex>

#ifdef GOLEM_USE_MINHOOK
#include "MinHook.h"
#endif

namespace {

HMODULE g_self_module = nullptr;
HANDLE g_init_thread = nullptr;
std::once_flag g_log_once;
FILE* g_log_file = nullptr;

void WriteModLog(const char* msg) {
    std::call_once(g_log_once, []() {
        g_log_file = std::fopen("golem_mod.log", "w");
    });
    if (g_log_file) {
        std::fprintf(g_log_file, "[golem_mod] %s\n", msg);
        std::fflush(g_log_file);
    }
}

DWORD WINAPI ModInitWorker(LPVOID) {
    WriteModLog("Mod initialized inside game process.");

#ifdef GOLEM_USE_MINHOOK
    if (MH_Initialize() == MH_OK) {
        WriteModLog("MinHook initialized.");
        // Register hooks using verified addresses from semantic/<Game>/ here:
        // MH_CreateHook(reinterpret_cast<LPVOID>(0x00401000), &DetourFn, reinterpret_cast<LPVOID*>(&OrigFn));
        // MH_EnableHook(MH_ALL_HOOKS);
    }
#endif

    return 0;
}

void ShutdownMod() {
#ifdef GOLEM_USE_MINHOOK
    MH_DisableHook(MH_ALL_HOOKS);
    MH_Uninitialize();
#endif
    WriteModLog("Mod unloaded cleanly.");
    if (g_log_file) {
        std::fclose(g_log_file);
        g_log_file = nullptr;
    }
}

}  // namespace

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_self_module = module;
        DisableThreadLibraryCalls(module);
        g_init_thread = CreateThread(nullptr, 0, ModInitWorker, nullptr, 0, nullptr);
    } else if (reason == DLL_PROCESS_DETACH) {
        if (g_init_thread) {
            CloseHandle(g_init_thread);
            g_init_thread = nullptr;
        }
        ShutdownMod();
    }
    return TRUE;
}
