cmake_minimum_required(VERSION 3.22)
project(golem_pc_mod LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

# Change OUTPUT_NAME to the DLL the game loads (e.g. dinput8, version, winmm)
# or a custom mod DLL loaded cleanly by a proxy/launcher.
set(GOLEM_MOD_NAME "dinput8" CACHE STRING "Output DLL base name (without .dll)")

add_library(${PROJECT_NAME} SHARED
    src/mod_main.cpp
)

set_target_properties(${PROJECT_NAME} PROPERTIES
    PREFIX ""
    OUTPUT_NAME "${GOLEM_MOD_NAME}"
    RUNTIME_OUTPUT_DIRECTORY "${CMAKE_CURRENT_SOURCE_DIR}/out"
    RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_CURRENT_SOURCE_DIR}/out"
    RUNTIME_OUTPUT_DIRECTORY_DEBUG "${CMAKE_CURRENT_SOURCE_DIR}/out"
    LIBRARY_OUTPUT_DIRECTORY "${CMAKE_CURRENT_SOURCE_DIR}/out"
)

# Optional MinHook integration from Golem's managed toolchain
get_filename_component(GOLEM_ROOT "${CMAKE_CURRENT_SOURCE_DIR}/../.." ABSOLUTE)
set(MINHOOK_DIR "${GOLEM_ROOT}/toolchain/pc/minhook")
if(EXISTS "${MINHOOK_DIR}/include/MinHook.h")
    target_include_directories(${PROJECT_NAME} PRIVATE "${MINHOOK_DIR}/include")
    target_compile_definitions(${PROJECT_NAME} PRIVATE GOLEM_USE_MINHOOK=1)
    file(GLOB_RECURSE MINHOOK_SOURCES "${MINHOOK_DIR}/src/*.c")
    if(MINHOOK_SOURCES)
        target_sources(${PROJECT_NAME} PRIVATE ${MINHOOK_SOURCES})
    endif()
endif()

target_link_libraries(${PROJECT_NAME} PRIVATE user32)
