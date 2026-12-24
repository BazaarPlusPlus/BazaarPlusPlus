// Silent demo only. Opaque handles are passed back to managed code and never dereferenced.
#include <stdint.h>
#define API __attribute__((visibility("default"), used))
static int system_handle;
static int handle(void **out) { *out = &system_handle; return 0; }

API int FMOD_Studio_System_Create(void **out, unsigned version) { return handle(out); }
API int FMOD5_System_Create(void **out, unsigned version) { return handle(out); }
API int FMOD_Studio_System_GetCoreSystem(void *system, void **out) { return handle(out); }
API int FMOD5_System_GetVersion(void *system, unsigned *out) { *out = 0x00020233; return 0; }
API int FMOD_Studio_System_IsValid(void *system) { return system == &system_handle; }
API int FMOD_Studio_System_LoadBankFile(void *system, const char *file, int flags, void **out) { return handle(out); }
API int FMOD_Studio_System_LoadBankMemory(void *system, void *bytes, int size, int mode, int flags, void **out) { return handle(out); }
API int FMOD_Studio_Bank_GetLoadingState(void *bank, int *out) { *out = 3; return 0; }
API int FMOD_Studio_Bank_GetSampleLoadingState(void *bank, int *out) { *out = 3; return 0; }
API int FMOD_Studio_Bank_IsValid(void *bank) { return bank == &system_handle; }

API int bpp_fmod_selftest(void) { return 0; } // No real audio engine to test.
API int bpp_fmod_register_resonance(void *system) { return 0; }
API int bpp_fmod_studio_initialize(void *system, int channels, unsigned studio, unsigned flags, void *extra) { return 0; }
API int bpp_fmod_studio_release(void *system) { return 0; }
API int bpp_fmod_mixer_suspend(void *system) { return 0; }
API int bpp_fmod_mixer_resume(void *system) { return 0; }
