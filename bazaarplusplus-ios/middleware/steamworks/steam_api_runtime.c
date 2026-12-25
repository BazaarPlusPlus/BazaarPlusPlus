// Steamworks.NET uses SteamInternal_SteamAPI_Init (EResult 0). Older callers use bool.
#include <stdbool.h>
#include <stdint.h>
#define API __attribute__((visibility("default"), used))

API bool SteamAPI_Init(void) { return true; }
API bool SteamAPI_InitSafe(void) { return true; }
API bool SteamAPI_ISteamUser_BLoggedOn(void *self) { return false; }
API uint64_t SteamAPI_ISteamUser_GetSteamID(void *self) { return 0; }
API uint32_t SteamAPI_ISteamUtils_GetAppID(void *self) { return 0; }
API uint32_t SteamAPI_ISteamUser_GetAuthTicketForWebApi(void *self, const char *identity) { return 0; }
API void SteamAPI_ISteamUser_CancelAuthTicket(void *self, uint32_t handle) {}
API void SteamAPI_ManualDispatch_Init(void) {}
API void SteamAPI_ManualDispatch_RunFrame(int32_t pipe) {}
API bool SteamAPI_ManualDispatch_GetNextCallback(int32_t pipe, void *out) { return false; }
API void SteamAPI_ManualDispatch_FreeLastCallback(int32_t pipe) {}
