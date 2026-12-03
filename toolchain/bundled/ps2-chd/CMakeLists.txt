cmake_minimum_required(VERSION 3.16)
project(ps2_chd LANGUAGES C)

set(CMAKE_C_STANDARD 11)
set(CMAKE_C_STANDARD_REQUIRED ON)

set(BUILD_SHARED_LIBS OFF CACHE BOOL "" FORCE)
set(WITH_SYSTEM_ZLIB OFF CACHE BOOL "" FORCE)
set(WITH_SYSTEM_ZSTD OFF CACHE BOOL "" FORCE)
set(CHDR_WANT_TESTS OFF CACHE BOOL "" FORCE)
set(CHDR_WANT_RAW_DATA_SECTOR ON CACHE BOOL "" FORCE)
set(CHDR_WANT_SUBCODE ON CACHE BOOL "" FORCE)
set(CHDR_VERIFY_BLOCK_CRC ON CACHE BOOL "" FORCE)

add_subdirectory(libchdr EXCLUDE_FROM_ALL)

add_executable(chd2iso chd2iso.c)
target_link_libraries(chd2iso PRIVATE chdr-static)
target_include_directories(chd2iso PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}/libchdr/include")

add_executable(chd_iso_peek chd_iso_peek.c)
target_link_libraries(chd_iso_peek PRIVATE chdr-static)
target_include_directories(chd_iso_peek PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}/libchdr/include")
