#pragma once
#include "../spatial-radio/ModuleDirectory.h"

// Keep the loader import for ASI hosts. When two providers share the
// basename, resolve the entire API against the resident sibling in Jaxe.
namespace imported {
extern "C" {
__declspec(dllimport) void scriptRegister(HMODULE, void (*)());
__declspec(dllimport) void scriptWait(DWORD);
__declspec(dllimport) uint32_t getGameVersion();
__declspec(dllimport) void* getGameBase();
__declspec(dllimport) BOOL nativeExists(uint64_t);
__declspec(dllimport) void nativeInit(uint64_t);
__declspec(dllimport) void nativePush64(uint64_t);
__declspec(dllimport) uint64_t* nativeCall();
__declspec(dllimport) void logLine(const char*);
__declspec(dllimport) void showNotification(const char*);
}

}

static decltype(&imported::scriptRegister) scriptRegister = &imported::scriptRegister;
static decltype(&imported::scriptWait) scriptWait = &imported::scriptWait;
static decltype(&imported::getGameVersion) getGameVersion = &imported::getGameVersion;
static decltype(&imported::getGameBase) getGameBase = &imported::getGameBase;
static decltype(&imported::nativeExists) nativeExists = &imported::nativeExists;
static decltype(&imported::nativeInit) nativeInit = &imported::nativeInit;
static decltype(&imported::nativePush64) nativePush64 = &imported::nativePush64;
static decltype(&imported::nativeCall) nativeCall = &imported::nativeCall;
static decltype(&imported::logLine) hostLog = &imported::logLine;
static decltype(&imported::showNotification) hostNotification = &imported::showNotification;
static bool notificationsEnabled = false;

static void showNotification(const char* text) {
    if (notificationsEnabled) hostNotification(text);
}

static std::wstring startupPath;
static void startupLog(const char* message) {
    HANDLE file = CreateFileW(startupPath.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                              nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return;
    char line[2048]{};
    DWORD written{};
    std::snprintf(line, sizeof(line), "[%lu %llu] %s\r\n", GetCurrentProcessId(), GetTickCount64(), message);
    WriteFile(file, line, static_cast<DWORD>(std::strlen(line)), &written, nullptr);
    CloseHandle(file);
}

static std::atomic<bool> booting{true};
static void logLine(const char* message) {
    if (booting) startupLog(message);
    hostLog(message);
}

template<class T> static bool bindApi(HMODULE host, T& slot, const char* name) {
    const auto proc = GetProcAddress(host, name);
    if (!proc) { startupLog(name); return false; }
    static_assert(sizeof(slot) == sizeof(proc));
    std::memcpy(&slot, &proc, sizeof(slot));
    return true;
}

static bool selectHost(HMODULE self) {
    const auto dir = moduleDirectory(self);
    if (dir.empty()) return false;
    startupPath = dir + L"SpotifyRadioStartup.log";
    const auto host = GetModuleHandleW((dir + L"ViceHook.dll").c_str());
    if (!host) {
        startupLog("1.9.7 attach: using loader imports");
        return true;
    }
    startupLog("1.9.7 attach: resident sibling ViceHook.dll");
    return bindApi(host, scriptRegister, "scriptRegister") &&
           bindApi(host, scriptWait, "scriptWait") &&
           bindApi(host, getGameVersion, "getGameVersion") &&
           bindApi(host, getGameBase, "getGameBase") &&
           bindApi(host, nativeExists, "nativeExists") &&
           bindApi(host, nativeInit, "nativeInit") &&
           bindApi(host, nativePush64, "nativePush64") &&
           bindApi(host, nativeCall, "nativeCall") &&
           bindApi(host, hostLog, "logLine") &&
           bindApi(host, hostNotification, "showNotification");
}
