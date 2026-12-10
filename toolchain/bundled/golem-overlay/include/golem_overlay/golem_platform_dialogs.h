#pragma once

#include <cstddef>

#ifdef __cplusplus
extern "C" {
#endif

/* Opens a native OS file picker (UTF-8 paths). Returns true if a file was selected. */
bool GolemDialog_OpenFile(const char* title,
                          const char* filter_desc,
                          const char* filter_pattern,
                          char* out_path,
                          size_t out_cap);

/* Opens a folder in the OS file manager (Explorer on Windows, xdg-open on Linux). */
bool GolemDialog_OpenFolder(const char* folder_path);

#ifdef __cplusplus
}
#endif
