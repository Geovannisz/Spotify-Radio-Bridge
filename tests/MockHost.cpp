#include <windows.h>
#include <cstdint>
#define API extern "C" __declspec(dllexport)
static void (*callback)();
API void scriptRegister(HMODULE,void (*fn)()){callback=fn;}
API int runTest(){if(!callback)return 0;callback();return 1;}
API void scriptWait(DWORD){}
API uint32_t getGameVersion(){return 42;}
API void* getGameBase(){return nullptr;}
API BOOL nativeExists(uint64_t){return FALSE;}
API void nativeInit(uint64_t){}
API void nativePush64(uint64_t){}
API uint64_t* nativeCall(){return nullptr;}
API void logLine(const char*){}
API void showNotification(const char*){}
