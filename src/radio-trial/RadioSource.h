#pragma once
#include <windows.h>
#include <cwchar>
#include <string>

enum class RadioSource : LONG { Spotify, Local, YouTube, Plex };

inline RadioSource sourceFromName(const wchar_t* name) {
    if (!_wcsicmp(name, L"Local")) return RadioSource::Local;
    if (!_wcsicmp(name, L"YouTube")) return RadioSource::YouTube;
    if (!_wcsicmp(name, L"Plex")) return RadioSource::Plex;
    return RadioSource::Spotify;
}

inline const char* stationLabel(RadioSource source) {
    switch (source) {
    case RadioSource::Local: return "Local Radio";
    case RadioSource::YouTube: return "YouTube Radio";
    case RadioSource::Plex: return "Plex Radio";
    default: return "Spotify Radio";
    }
}

inline const wchar_t* sourceArgument(RadioSource source) {
    switch (source) {
    case RadioSource::Local: return L" local";
    case RadioSource::YouTube: return L" youtube";
    case RadioSource::Plex: return L" plex";
    default: return L"";
    }
}

inline std::wstring sourceStopName(DWORD pid) {
    return L"Local\\JaxeRadioSourceStop-" + std::to_wstring(pid);
}

inline std::wstring routeWakeName(DWORD pid) {
    return L"Local\\SpotifyRadioRouteWake-" + std::to_wstring(pid);
}

inline DWORD waitPlayback(HANDLE game, HANDLE stop, DWORD timeout) {
    if (!game) return WAIT_FAILED;
    if (!stop) return WaitForSingleObject(game, timeout);
    HANDLE handles[]{game, stop};
    return WaitForMultipleObjects(2, handles, FALSE, timeout);
}
