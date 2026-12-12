#pragma once
#include <windows.h>
#include <cstddef>
#include <cwchar>

struct PlaybackControls {
    volatile LONG paused;
    volatile LONG volume;
    volatile LONG next;
    volatile LONG previous;
    volatile LONG forward;
    volatile LONG backward;
    volatile LONG64 positionMs;
    volatile LONG64 durationMs;
    volatile LONG shuffle;
    volatile LONG radioClock;
    volatile LONG64 seekMs;
    volatile LONG seekSerial;
    volatile LONG activeSource;
    volatile LONG requestedSource;
};
static_assert(sizeof(PlaybackControls) == 72 && offsetof(PlaybackControls, positionMs) == 24 &&
              offsetof(PlaybackControls, seekMs) == 48 && offsetof(PlaybackControls, seekSerial) == 56);

inline void playbackMappingName(wchar_t (&name)[64], DWORD pid) {
    swprintf_s(name, L"Local\\JaxeRadioControls-%lu", pid);
}

class PlaybackMapping {
public:
    PlaybackMapping(DWORD pid, bool create) {
        wchar_t name[64]{};
        playbackMappingName(name, pid);
        HANDLE mapping = create
            ? CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, sizeof(PlaybackControls), name)
            : OpenFileMappingW(FILE_MAP_WRITE, FALSE, name);
        if (!mapping) return;
        const bool initialize = create && GetLastError() != ERROR_ALREADY_EXISTS;
        value = static_cast<PlaybackControls*>(MapViewOfFile(mapping, FILE_MAP_WRITE, 0, 0, sizeof(PlaybackControls)));
        if (value) owner = mapping;
        else CloseHandle(mapping);
        if (value && initialize) InterlockedExchange(&value->volume, 100);
    }
    ~PlaybackMapping() {
        if (value) UnmapViewOfFile(value);
        if (owner) CloseHandle(owner);
    }
    PlaybackMapping(const PlaybackMapping&) = delete;
    PlaybackMapping& operator=(const PlaybackMapping&) = delete;
    PlaybackControls* get() const { return value; }
private:
    PlaybackControls* value = nullptr;
    HANDLE owner = nullptr;
};

inline LONG readControl(volatile LONG& field) { return InterlockedCompareExchange(&field, 0, 0); }
