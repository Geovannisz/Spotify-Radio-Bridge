#include <string>
#include "DesktopBridgeLayout.h"

HMODULE radioModule;

DesktopBridge* createDesktopBridge() {
    const auto pid = std::to_wstring(GetCurrentProcessId());
    const auto name = L"Local\\LarpSpotifyRadio-" + pid;
    HANDLE mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0,
                                        sizeof(DesktopBridge), name.c_str());
    if (!mapping) return nullptr;
    if (GetLastError() == ERROR_ALREADY_EXISTS) {
        CloseHandle(mapping);
        return nullptr;
    }

    auto* bridge = static_cast<DesktopBridge*>(MapViewOfFile(mapping, FILE_MAP_WRITE, 0, 0,
                                                              sizeof(DesktopBridge)));
    if (!bridge) {
        CloseHandle(mapping);
        return nullptr;
    }

    bridge->magic = desktopBridgeMagic;
    // The native station and its named mapping both live until game exit.
    return bridge;
}

void showNowPlaying(const DesktopBridge& bridge, const char* stationLabel, LONG& previous) {
    const LONG sequence = bridge.sequence;
    if (!sequence || (sequence & 1) || sequence == previous) return;
    MemoryBarrier();
    const auto titleSize = bridge.titleSize, artistSize = bridge.artistSize;
    if (titleSize >= textCapacity || artistSize >= textCapacity) return;
    char title[textCapacity]{}, artist[textCapacity]{};
    std::memcpy(title, bridge.title, titleSize);
    std::memcpy(artist, bridge.artist, artistSize);
    MemoryBarrier();
    if (bridge.sequence != sequence) return;
    previous = sequence;
    if (!titleSize) return;

    char notice[420]{};
    std::snprintf(notice, sizeof(notice), "%s | %s%s%s",
                  stationLabel, title, artistSize ? " - " : "", artist);
    showNotification(notice);
}
