#pragma once

#include <stdint.h>

// Gives the client plain RGBA8 eye pictures where the OpenXR runtime only has
// sRGB ones. Does nothing on a Quest.
void dn_arm_eye_colors();

// The slot a loaded library calls an imported function through; null if it has none.
void **dn_import_slot(uintptr_t base, const char *import);

// Points an import slot at a hook. False if the memory can't be made writable.
bool dn_replace_import(void **slot, void *hook);
