// LARP native-loader prototype. New runtime entry; no archive or save writes.
#include <windows.h>
#include <array>
#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <intrin.h>
#include <thread>

#include "RadioHost.h"
#include "DesktopBridge.h"
#include "ControllerBindings.h"
#include "PlaybackControls.h"
#include "RadioSource.h"
#include "WorldRadio.h"
#include "../spatial-radio/SpatialSettings.h"
namespace {
constexpr uint32_t xboxBuild = 1794606036;
constexpr uint32_t spotifyKey = 0x8aa15692; // WKTT
constexpr uint32_t spotifyIndex = 20;
uintptr_t replacementStation = 0;
constexpr uint32_t templateKey = 0xc774fde1;
constexpr uint32_t templateCategory = 0x10;
constexpr uint32_t templateTracks = 0;
constexpr size_t templateSize = 80;
constexpr uint32_t noStation = 255;
constexpr uint32_t stockCount = 141;
constexpr uint32_t stockUnlocked = 22;
constexpr uint32_t categoryMask = 0x3c;

constexpr uintptr_t managerGlobal = 0xab5cdf8;
constexpr uintptr_t nativeLock = 0xaad44e0;
constexpr uintptr_t enterLockCode = 0x4b40;
constexpr uintptr_t leaveLockCode = 0x4d9dab0;
constexpr uintptr_t stationAllocator = 0x4f97130;
constexpr uintptr_t stationConstructor = 0x1984410;
constexpr uintptr_t stationInitializer = 0x242ecb0;
constexpr size_t tableOffset = 0x40;
constexpr size_t tableCountOffset = 0x840;
constexpr size_t unlockedOffset = 0x964;
constexpr size_t tableCapacity = (tableCountOffset - tableOffset) / sizeof(uintptr_t);
static_assert(stockCount + 1 <= tableCapacity);
constexpr size_t stationMetadataOffset = 0x360;
constexpr size_t metadataFlagsOffset = 1;
constexpr size_t metadataKeyOffset = 8;
constexpr size_t metadataOrderOffset = 12;
constexpr size_t metadataTrackCountOffset = 0x3c;
constexpr size_t stationSize = 0x660;
constexpr uint64_t countNative = 0xAF1FE2180E9DF134ull;
constexpr uint64_t indexNative = 0x3F95236C1750883Bull;
// AUDIO::_GET_PLAYER_RADIO_STATION_HAS_STARTED in the local 1.0.2.1 native profile.
// Its boolean argument selects the receiver's enabled bit without consulting its track list.
constexpr uint64_t playerRadioStartedNative = 0x53342055DCF38688ull;
constexpr uint64_t carriedEntityNative = 0xB0D3D66927F932D5ull;
constexpr uint64_t nameNative = 0xFB9357464D7135EAull;
constexpr uint64_t retuningNative = 0xB5DEB19A5EAE58C6ull;
constexpr uint64_t pedNative = 0x6471F11FF69D8A77ull;
// PED::IS_PED_ON_FOOT, also used by upstream v2.0.1 on this game image.
constexpr uint64_t onFootNative = 0x4C80A64DFE011982ull;
constexpr uint64_t seatedNative = 0x124601077D955A79ull;

template <class T>
bool read(uintptr_t address, T& result) {
    SIZE_T got = 0;
    return address && ReadProcessMemory(GetCurrentProcess(), reinterpret_cast<const void*>(address),
                                         &result, sizeof(result), &got) && got == sizeof(result);
}

template <size_t N>
bool matches(uintptr_t address, const uint8_t (&wanted)[N]) {
    uint8_t actual[N]{};
    return read(address, actual) && std::memcmp(actual, wanted, N) == 0;
}

#include "MetadataPreview.h"

bool supported(uintptr_t base) {
    constexpr uint8_t count[]{0x48,0x8b,0x05,0x61,0x4a,0xf5,0x05,0x8b,0x80,0x64,0x09,0,0,0xc3};
    constexpr uint8_t lookup[]{0x39,0x91,0x40,0x08,0,0,0x76,0x08,0x89,0xd0,0x48,0x8b,0x44,0xc1,0x40,0xc3,0x31,0xc0,0xc3};
    constexpr uint8_t allocate[]{0xba,0x10,0,0,0,0xe9,0x36,0x50,0xe0,0xff};
    constexpr uint8_t construct[]{0x41,0x56,0x56,0x57,0x53,0x48,0x83,0xec,0x38,0xc5,0xf8,0x29,0x74,0x24,0x20,0x48,0x89,0xd7,0x48,0x89,0xce,0xe8};
    constexpr uint8_t initialize[]{0x41,0x57,0x41,0x56,0x41,0x54,0x56,0x57,0x55,0x53,0x48,0x81,0xec,0x80,0,0,0,0xc5,0xf9,0x7f,0x7c,0x24,0x70,0xc5};
    constexpr uint8_t append[]{0x48,0x63,0x87,0x40,0x08,0,0,0x8d,0x48,0x01,0x89,0x8f,0x40,0x08,0,0,0x4c,0x89,0x64,0xc7,0x40};
    constexpr uint8_t enter[]{0x41,0x57,0x41,0x56,0x56,0x57,0x55,0x53,0x48,0x83,0xec,0x28,0x8b,0x69,0x1c,0x48};
    constexpr uint8_t leave[]{0x48,0x8b,0x01,0xff,0x49,0x10,0x75,0x2a,0x49,0xb8,0,0,0,0,0xff,0xff};
    return base && getGameVersion() == xboxBuild &&
        matches(base + 0x4c08390, count) && matches(base + 0x5335960, lookup) &&
        matches(base + stationAllocator, allocate) && matches(base + stationConstructor, construct) &&
        matches(base + stationInitializer, initialize) && matches(base + 0x19843c9, append) &&
        matches(base + enterLockCode, enter) && matches(base + leaveLockCode, leave) &&
        nativeExists(countNative) && nativeExists(indexNative) && nativeExists(nameNative) &&
        nativeExists(retuningNative) && nativeExists(pedNative) && nativeExists(seatedNative);
}

#include "PauseSignal.h"

uint32_t call(uint64_t id) {
    nativeInit(id);
    return static_cast<uint32_t>(nativeCall()[0]);
}

uint32_t selectedName(uint32_t index) {
    nativeInit(nameNative);
    nativePush64(index);
    return static_cast<uint32_t>(nativeCall()[0]);
}

using LockRoutine = void (*)(void*);
using Allocate = void* (*)(size_t);
using Construct = void* (*)(void*, const void*);
using Initialize = void (*)(void*);

class RadioLock {
public:
    explicit RadioLock(uintptr_t base)
        : release(reinterpret_cast<LockRoutine>(base + leaveLockCode)),
          object(reinterpret_cast<void*>(base + nativeLock)) {
        reinterpret_cast<LockRoutine>(base + enterLockCode)(object);
    }
    ~RadioLock() { release(object); }
    RadioLock(const RadioLock&) = delete;
    RadioLock& operator=(const RadioLock&) = delete;
private:
    LockRoutine release;
    void* object;
};

struct MetadataHeader {
    uint32_t flags;
    uint32_t key;
    uint32_t order;
};

bool readHeader(uintptr_t station, uintptr_t& address, MetadataHeader& out) {
    uint8_t classId = 0;
    return read(station + stationMetadataOffset, address) && address &&
        read(address, classId) && classId == 0x10 &&
        read(address + metadataFlagsOffset, out.flags) &&
        read(address + metadataKeyOffset, out.key) &&
        read(address + metadataOrderOffset, out.order);
}

template <class T>
void store(void* address, size_t offset, const T& value) {
    std::memcpy(static_cast<uint8_t*>(address) + offset, &value, sizeof(value));
}

bool replaceWktt(uintptr_t base, uintptr_t manager) {
    RadioLock guard(base);
    uintptr_t currentManager = 0;
    uint32_t total = 0, unlocked = 0;
    std::array<uintptr_t, stockCount> stations{};
    if (!read(base + managerGlobal, currentManager) || currentManager != manager) {
        logLine("[RadioTrial] Radio manager changed while entering the native lock.");
        return false;
    }
    if (!read(manager + tableCountOffset, total) || total != stockCount ||
        !read(manager + unlockedOffset, unlocked) || unlocked != stockUnlocked) {
        logLine("[RadioTrial] Station counts changed while entering the native lock.");
        return false;
    }
    if (!read(manager + tableOffset, stations)) {
        logLine("[RadioTrial] Could not read the active station pointers.");
        return false;
    }

    std::array<uint8_t, templateSize> descriptor{};
    uintptr_t templateAddress = 0;
    uint32_t order = 0;
    for (uint32_t i = 0; i < total; ++i) {
        uintptr_t data = 0;
        MetadataHeader header{};
        if (!stations[i] || !readHeader(stations[i], data, header) || (header.key == spotifyKey) != (i == spotifyIndex) ||
            (i < unlocked && (header.flags & categoryMask) != 0)) {
            char detail[160]{};
            std::snprintf(detail, sizeof(detail),
                "[RadioTrial] Registry identity/category check failed: index=%u key=%08x flags=%08x.",
                i, header.key, header.flags);
            logLine(detail);
            return false;
        }
        if (i == spotifyIndex) order = header.order;
        if (header.key == templateKey && (header.flags & categoryMask) == templateCategory) {
            uint32_t tracks = UINT32_MAX;
            if (read(data + metadataTrackCountOffset, tracks) && tracks == templateTracks &&
                read(data, descriptor)) {
                templateAddress = data;
            }
        }
    }
    if (!templateAddress || order != 22000) return false;

    // Keep our descriptor alive until process exit, including after script reload.
    void* metadata = VirtualAlloc(nullptr, descriptor.size(), MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    if (!metadata) return false;
    std::memcpy(metadata, descriptor.data(), descriptor.size());
    uint32_t flags = 0;
    std::memcpy(&flags, descriptor.data() + metadataFlagsOffset, sizeof(flags));
    flags &= ~categoryMask; // use the same broadcast category as the 22 originals
    store(metadata, metadataFlagsOffset, flags);
    store(metadata, metadataKeyOffset, spotifyKey);
    store(metadata, metadataOrderOffset, order);

    void* station = reinterpret_cast<Allocate>(base + stationAllocator)(stationSize);
    if (!station) {
        VirtualFree(metadata, 0, MEM_RELEASE);
        return false;
    }
    reinterpret_cast<Construct>(base + stationConstructor)(station, metadata);
    reinterpret_cast<Initialize>(base + stationInitializer)(station);

    auto* table = reinterpret_cast<uintptr_t*>(manager + tableOffset);
    replacementStation = reinterpret_cast<uintptr_t>(station);
    table[spotifyIndex] = replacementStation;
    return true;
}

bool isSeated(vehicle_position::Entity ped) {
    if (!ped) return false;
    nativeInit(seatedNative);
    nativePush64(ped.a);
    nativePush64(ped.b);
    return (nativeCall()[0] & 0xff) != 0;
}

constexpr uintptr_t resolveRadioEntity = 0x350170;
constexpr uintptr_t resolveEntityReceiver = 0x1be5130;
constexpr uintptr_t vehicleRadioCanPlay = 0x51235f0;
constexpr uintptr_t vehicleEngineAudioBit = 0x260400;

struct EntryRadioSample {
    int engineAudio = -1;
    int receiverEnabled = -1;
    int powerRequest = -1;
    int stockCanPlay = -1;
    uint32_t stationKey = 0;
    bool spotifyReceiver = false;
    bool receiverAllowed = false;
};

bool receiverSupported(uintptr_t base) {
    constexpr uint8_t entity[]{0x56,0x48,0x83,0xec,0x20,0xe8,0x56,0x71,0x0e,0x00};
    constexpr uint8_t receiver[]{0x0f,0xb6,0x41,0x30,0x49,0x89,0xc8,0x83,0xf8,0x02,0x75,0x08};
    constexpr uint8_t enabled[]{0x8a,0x80,0xd7,0x03,0,0};
    constexpr uint8_t station[]{0x48,0x8b,0x80,0xc0,0x01,0,0,0x48,0x85,0xc0};
    return matches(base + resolveRadioEntity, entity) && matches(base + resolveEntityReceiver, receiver) &&
           matches(base + 0x4c083d2, enabled) && matches(base + 0x4c087fe, station);
}

bool playerReceiverSupported(uintptr_t base) {
    // Xbox Series image b99f876b74d4a77f. The index native and the enabled query
    // both resolve the player's active receiver, independent of vehicle position.
    constexpr uint8_t entry[]{0x56,0x57,0x48,0x83,0xec,0x28,0x83,0x79,0x10,0x00,0x48,0x89,0xce};
    constexpr uint8_t enabled[]{0x8a,0x90,0xd7,0x03,0x00,0x00,0x48,0x89,0xc1,0x89,0xd8,0x20,0xd0};
    return nativeExists(playerRadioStartedNative) && matches(base + 0x4bf4860, entry) &&
           matches(base + 0x4c07f38, enabled);
}

bool vehicleRadioPowerSupported(uintptr_t base) {
    constexpr uint8_t stockCall[]{0xe8,0x6b,0xe0,0x0c,0x05,0x84,0xc0,0x74,0x38};
    constexpr uint8_t predicate[]{0x56,0x57,0x48,0x83,0xec,0x28,0x48,0x85,0xc9,0x74,0x3f};
    constexpr uint8_t powerPath[]{0x8b,0x80,0x00,0x02,0x00,0x00,0x85,0xc0,0x0f,0x45,0xf8};
    return matches(base + 0x55580, stockCall) && matches(base + vehicleRadioCanPlay, predicate) &&
           matches(base + 0x5123651, powerPath);
}

bool spotifyReceiverOn(uintptr_t base, const vehicle_position::Entity& handle, bool& off,
                       bool seated, bool canCheckVehiclePower, bool canReadEngineAudio,
                       bool& powerSuppressed, EntryRadioSample& sample, bool portable = false) {
    // These are the same read-only lookups used by the title's per-entity radio query.
    RadioLock guard(base);
    uintptr_t manager = 0;
    if (!read(base + managerGlobal, manager) || !manager) return false;
    using ResolveEntity = uintptr_t (*)(const vehicle_position::Entity*);
    using ResolveReceiver = uintptr_t (*)(uintptr_t);
    const auto entity = reinterpret_cast<ResolveEntity>(base + resolveRadioEntity)(&handle);
    if (!entity) return false;
    uint8_t entityType = 0;
    if (portable && (!read(entity + 0x30, entityType) || entityType != 4)) return false;
    using Query = uint8_t (*)(uintptr_t);
    if (seated && canReadEngineAudio) {
        sample.engineAudio = reinterpret_cast<Query>(base + vehicleEngineAudioBit)(entity) != 0;
    }
    if (seated && canCheckVehiclePower) {
        sample.stockCanPlay = reinterpret_cast<Query>(base + vehicleRadioCanPlay)(entity) != 0;
    }
    const auto receiver = reinterpret_cast<ResolveReceiver>(base + resolveEntityReceiver)(entity);
    uint8_t enabled = 0;
    if (!receiver || !read(receiver + 0x3d7, enabled)) return false;
    sample.receiverEnabled = enabled;
    uint32_t powerRequest = 0;
    if (seated && read(receiver + 0x200, powerRequest) && powerRequest <= 2) {
        sample.powerRequest = static_cast<int>(powerRequest);
    }
    off = portable ? (enabled & 1) == 0 : enabled != 1;
    uintptr_t station = 0, descriptor = 0;
    uint32_t key = 0;
    const bool hasStation = read(receiver + 0x1c0, station) && station &&
        read(station + stationMetadataOffset, descriptor) && descriptor &&
        read(descriptor + metadataKeyOffset, key);
    if (hasStation) sample.stationKey = key;
    sample.spotifyReceiver = hasStation && station == replacementStation && key == spotifyKey;
    if (off || !sample.spotifyReceiver) return false;
    if (seated) {
        // The station and enabled flag can be retained while the stock
        // receiver is unable to emit. Require a definite positive sample.
        powerSuppressed = sample.stockCanPlay != 1;
    } else if (canCheckVehiclePower) {
        powerSuppressed = !reinterpret_cast<Query>(base + vehicleRadioCanPlay)(entity);
    }
    sample.receiverAllowed = !powerSuppressed;
    return sample.receiverAllowed;
}


SpatialBridge* createSpatialBridge() {
    const auto name = L"Local\\LarpSpotifySpatial-" + std::to_wstring(GetCurrentProcessId());
    HANDLE mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0,
                                        sizeof(SpatialBridge), name.c_str());
    if (!mapping) return nullptr;
    if (GetLastError() == ERROR_ALREADY_EXISTS) { CloseHandle(mapping); return nullptr; }
    auto* bridge = static_cast<SpatialBridge*>(MapViewOfFile(mapping, FILE_MAP_WRITE, 0, 0, sizeof(SpatialBridge)));
    if (!bridge) CloseHandle(mapping);
    return bridge;
}

class SourceProcesses {
public:
    explicit SourceProcesses(const std::wstring& folder) : directory(folder),
        stop(CreateEventW(nullptr, TRUE, FALSE, sourceStopName(GetCurrentProcessId()).c_str())) {}
    ~SourceProcesses() {
        if (stop) { SetEvent(stop); CloseHandle(stop); }
        if (stationWake) CloseHandle(stationWake);
        if (routeWake) CloseHandle(routeWake);
        if (audio) CloseHandle(audio);
        if (metadata) CloseHandle(metadata);
    }
    SourceProcesses(const SourceProcesses&) = delete;
    SourceProcesses& operator=(const SourceProcesses&) = delete;

    void notifyStation(LONG before, LONG after) const {
        if (source != RadioSource::Spotify || before == after) return;
        if (stationWake) SetEvent(stationWake);
        if (routeWake && (after & 3) == 3) SetEvent(routeWake);
    }

    bool update(RadioSource requested, PlaybackControls& controls, DesktopBridge& desktop, SpatialBridge& spatial) {
        if (!stop) return false;
        if (attempted && requested == source && !stopping) {
            const bool ready = readControl(controls.activeSource) >= 0 && running(audio) &&
                (source != RadioSource::Spotify || running(metadata));
            if (!ready) {
                InterlockedExchange(&desktop.active, 0);
                InterlockedExchange(&controls.activeSource, -2);
                SetEvent(stop);
            }
            return ready;
        }
        if (!stopping && (audio || metadata)) {
            stopping = true;
            InterlockedExchange(&desktop.active, 0);
            InterlockedExchange(&controls.activeSource, -1);
            SetEvent(stop);
        }
        if (running(audio) || running(metadata)) return false;
        if (audio) { CloseHandle(audio); audio = nullptr; }
        if (metadata) { CloseHandle(metadata); metadata = nullptr; }
        ResetEvent(stop);
        stopping = false;
        attempted = true;
        source = requested;
        InterlockedExchange64(&controls.positionMs, 0);
        InterlockedExchange64(&controls.durationMs, 0);
        InterlockedExchange64(&controls.seekMs, 0);
        InterlockedExchange(&controls.next, 0);
        InterlockedExchange(&controls.previous, 0);
        InterlockedExchange(&controls.forward, 0);
        InterlockedExchange(&controls.backward, 0);
        InterlockedExchange(&controls.seekSerial, 0);
        InterlockedExchange(&controls.paused, 0);
        InterlockedExchange(&spatial.transport, static_cast<LONG>(SpotifyTransport::Automatic));
        InterlockedOr(&desktop.sequence, 1);
        desktop.titleSize = desktop.artistSize = 0;
        desktop.title[0] = desktop.artist[0] = 0;
        InterlockedIncrement(&desktop.sequence);
        if (source == RadioSource::Spotify) metadata = start(L"SpotifyRadioMetadata.exe", L"");
        audio = start(L"SpotifySpatialAudio.exe", sourceArgument(source));
        if (!audio || (source == RadioSource::Spotify && !metadata)) {
            InterlockedExchange(&controls.activeSource, -2);
            SetEvent(stop);
            logLine("[RadioTrial] Could not start the selected source.");
            return false;
        }
        metadata_preview::stationLabel = stationLabel(source);
        InterlockedExchange(&controls.activeSource, static_cast<LONG>(source));
        return true;
    }
private:
    static bool running(HANDLE child) { return child && WaitForSingleObject(child, 0) == WAIT_TIMEOUT; }

    HANDLE start(const wchar_t* name, const wchar_t* arguments) const {
        const auto executable = directory + name;
        auto command = L"\"" + executable + L"\" " + std::to_wstring(GetCurrentProcessId()) + arguments;
        STARTUPINFOW startup{sizeof(STARTUPINFOW)};
        PROCESS_INFORMATION process{};
        if (!CreateProcessW(executable.c_str(), command.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW,
                            nullptr, directory.c_str(), &startup, &process)) {
            const DWORD error = GetLastError();
            char detail[160]{};
            std::snprintf(detail, sizeof(detail), "CreateProcess %ls failed, Win32=%lu", name, error);
            startupLog(detail);
            return nullptr;
        }
        CloseHandle(process.hThread);
        return process.hProcess;
    }

    std::wstring directory;
    HANDLE stop = nullptr, audio = nullptr, metadata = nullptr;
    HANDLE stationWake = CreateEventW(nullptr, FALSE, FALSE,
        (L"Local\\SpotifyRadioStationWake-" + std::to_wstring(GetCurrentProcessId())).c_str());
    HANDLE routeWake = CreateEventW(nullptr, FALSE, FALSE, routeWakeName(GetCurrentProcessId()).c_str());
    RadioSource source = RadioSource::Spotify;
    bool stopping = false, attempted = false;
};

void openPlaybackPanel(const std::wstring& directory) {
    const auto executable = directory + L"RadioControlPanel.exe";
    auto command = L"\"" + executable + L"\" " + std::to_wstring(GetCurrentProcessId());
    STARTUPINFOW startup{sizeof(STARTUPINFOW)};
    PROCESS_INFORMATION process{};
    if (CreateProcessW(executable.c_str(), command.data(), nullptr, nullptr, FALSE, 0,
                       nullptr, directory.c_str(), &startup, &process)) {
        CloseHandle(process.hThread);
        CloseHandle(process.hProcess);
    } else {
        logLine("[RadioTrial] Could not open the radio controls.");
    }
}

class PlaybackKeys {
public:
    explicit PlaybackKeys(const std::wstring& settings) : controller(settings) {}

    void update(PlaybackControls& controls, const DesktopBridge* bridge, const char* label, bool tuned, bool local,
                bool direct, const std::wstring& directory) {
        DWORD pid = 0;
        GetWindowThreadProcessId(GetForegroundWindow(), &pid);
        const auto down = [](int key) { return (GetAsyncKeyState(key) & 0x8000) != 0; };
        const bool focused = pid == GetCurrentProcessId();
        const bool chord = focused && down(VK_CONTROL) && down(VK_SHIFT);
        const WORD pad = controller.poll(focused);
        constexpr int keys[]{VK_SPACE, VK_RIGHT, VK_LEFT, VK_PRIOR, VK_NEXT, VK_UP, VK_DOWN, 'I', 'J', 'K', 'O'};
        static_assert(std::size(keys) == ControllerBindings::Count);
        for (size_t i = 0; i < std::size(keys); ++i) {
            const bool pressed = chord && down(keys[i]);
            const bool activate = ((pressed && !held[i]) || (pad & (1u << i))) &&
                (tuned || i == ControllerBindings::Panel);
            held[i] = pressed;
            if (!activate) continue;
            switch (i) {
            case 0: InterlockedXor(&controls.paused, 1); break;
            case 1: InterlockedIncrement(&controls.next); break;
            case 2: InterlockedIncrement(&controls.previous); break;
            case 3: InterlockedIncrement(&controls.forward); break;
            case 4: InterlockedIncrement(&controls.backward); break;
            case 5:
            case 6: {
                if (direct) {
                    showNotification("Adjust direct playback volume in Spotify or Windows.");
                    break;
                }
                const LONG volume = std::clamp(readControl(controls.volume) + (i == 5 ? 5L : -5L), 0L, 100L);
                InterlockedExchange(&controls.volume, volume);
                char text[60]{};
                std::snprintf(text, sizeof(text), "Radio volume %ld%%", volume);
                showNotification(text);
                break;
            }
            case 8:
                if (local) showNotification(InterlockedXor(&controls.shuffle, 1) ? "Local Radio: file order" : "Local Radio: shuffle");
                break;
            case 9:
                if (local) showNotification(InterlockedXor(&controls.radioClock, 1) ? "Local Radio clock off" : "Local Radio clock on");
                break;
            case 10: openPlaybackPanel(directory); break;
            case 7: {
                LONG previous = 0;
                if (bridge) showNowPlaying(*bridge, label, previous);
                const auto position = InterlockedCompareExchange64(&controls.positionMs, 0, 0) / 1000;
                const auto duration = InterlockedCompareExchange64(&controls.durationMs, 0, 0) / 1000;
                if (duration > 0) {
                    char text[80]{};
                    std::snprintf(text, sizeof(text), "%lld:%02lld / %lld:%02lld",
                                  position / 60, position % 60, duration / 60, duration % 60);
                    showNotification(text);
                }
                break;
            }
            }
        }
    }
private:
    ControllerBindings controller;
    bool held[ControllerBindings::Count]{};
};

std::wstring radioDirectory() {
    const auto loaded = moduleDirectory(radioModule);
    const auto exists = [](const std::wstring& filename) {
        const auto attributes = GetFileAttributesW(filename.c_str());
        return attributes != INVALID_FILE_ATTRIBUTES && !(attributes & FILE_ATTRIBUTE_DIRECTORY);
    };
    const auto hasSettings = [&](const auto& folder) {
        return !folder.empty() && exists(folder + L"SpotifyRadio.ini") &&
            exists(folder + L"SpotifySpatialAudio.exe");
    };
    if (hasSettings(loaded)) return loaded;
    // Some ASI loaders execute a temporary copy of the plugin.
    auto host = moduleDirectory();
    while (!host.empty()) {
        for (const auto* subdir : {L"plugins\\", L"mods\\"}) {
            const auto folder = host + subdir;
            if (hasSettings(folder) && exists(folder + L"zSpotifyRadioTrial.asi")) return folder;
        }
        if (host.size() < 5 || _wcsicmp(host.c_str() + host.size() - 5, L"\\bin\\")) break;
        host.resize(host.size() - 4);
    }
    return {};
}

void trial() {
    startupLog("trial entered");
    const auto base = reinterpret_cast<uintptr_t>(getGameBase());
    if (!supported(base)) {
        char details[120]{};
        std::snprintf(details, sizeof(details), "[RadioTrial] Game build observed=%u expected=%u.",
                      getGameVersion(), xboxBuild);
        logLine(details);
        logLine("[RadioTrial] Build/signature check failed. Registry unchanged.");
        return;
    }
    if (!vehicle_position::available() || !receiverSupported(base)) {
        logLine("[RadioSpatial] Camera, vehicle or receiver check failed.");
        return;
    }
    const auto directory = radioDirectory();
    const auto settings = directory + L"SpotifyRadio.ini";
    wchar_t source[32]{};
    if (!directory.empty()) {
        GetPrivateProfileStringW(L"Radio", L"Source", L"Spotify", source, ARRAYSIZE(source), settings.c_str());
    }
    const auto startupSource = sourceFromName(source);
    const bool entryDiagnostics = GetPrivateProfileIntW(L"Diagnostics", L"VehicleEntry", 0, settings.c_str()) != 0;
    // Old INIs shipped with StationNotifications=1. Require an explicit opt-in on upgrades too.
    notificationsEnabled = GetPrivateProfileIntW(L"UI", L"Notifications", 0, settings.c_str()) == 1;
    const bool stationNotices = notificationsEnabled && GetPrivateProfileIntW(L"UI", L"StationNotifications", 0, settings.c_str()) != 0;
    const bool trackNotices = notificationsEnabled && GetPrivateProfileIntW(L"UI", L"TrackNotifications", 0, settings.c_str()) != 0;
    metadata_preview::stationLabel = stationLabel(startupSource);
    vehicle_position::Emitter emitter;
    vehicle_position::PortableEmitter portableEmitter;
    world_radio::Receiver worldReceiver;
    constexpr uint8_t cameraFrameSignature[]{
        0xc5,0xf9,0x6f,0x15,0xd8,0x11,0xe2,0x04,0xc5,0xfc,0x10,0x05,0xb0,0x11,0xe2,0x04,
        0xc5,0xfc,0x10,0x1d,0x98,0x11,0xe2,0x04
    };
    const bool hasCameraFrame = matches(base + vehicle_position::cameraFrameCode, cameraFrameSignature);
    if (!hasCameraFrame) logLine("[RadioSpatial] Camera transform unavailable. Exterior pan is centered.");
    const auto readCamera = [base, hasCameraFrame] {
        vehicle_position::CameraFrame frame{};
        if (hasCameraFrame) {
            // Match the game's camera native, which holds this lock around the accessor.
            RadioLock guard(base);
            using GetFrame = void (*)(vehicle_position::CameraFrame*);
            reinterpret_cast<GetFrame>(base + vehicle_position::cameraFrameCode)(&frame);
        }
        return frame;
    };
    bool lastReceiverOff = false;
    bool lastPowerSuppressed = false;
    const bool canCheckVehiclePower = vehicleRadioPowerSupported(base);
    const bool canCheckPlayerReceiver = playerReceiverSupported(base);
    const bool canCheckOnFoot = nativeExists(onFootNative) != FALSE;
    // PED::_GET_FIRST_ENTITY_PED_IS_CARRYING takes and returns a two-cell entity handle.
    constexpr uint8_t carryEntry[]{0x56,0x57,0x48,0x83,0xec,0x38,0x83,0x79,0x10,0x00,0x48,0x89,0xce};
    const bool canCheckCarried = nativeExists(carriedEntityNative) && matches(base + 0x4bcad20, carryEntry);
    const auto matchSignature = [](auto address, const auto& signature) {
        return matches(address, signature);
    };
    const bool canFindWorldRadios = world_radio::available(base, matchSignature);
    const bool canReadRadioVolume = world_radio::volumeAvailable(base, matchSignature);
    int lastRadioVolume = -1;
    const auto readRadioVolume = [&](const vehicle_position::Entity& radio) {
        if (!canReadRadioVolume) return 1.0f;
        const float volume = world_radio::volume(radio);
        const auto percent = static_cast<int>(std::lround(volume * 100));
        if (percent != lastRadioVolume) {
            lastRadioVolume = percent;
            char detail[100]{};
            std::snprintf(detail, sizeof(detail), "[RadioSpatial] Portable radio volume %d%%.", percent);
            logLine(detail);
        }
        return volume;
    };
    if (!canFindWorldRadios) logLine("[RadioSpatial] Nearby radio query did not pass build verification.");
    if (!canCheckPlayerReceiver) logLine("[RadioSpatial] Portable receiver verification failed.");
    constexpr uint8_t engineBitSignature[]{
        0x8a,0x40,0x10,0x24,0x04,0xc0,0xe8,0x02
    };
    const bool canReadEngineAudio = matches(base + 0x260419, engineBitSignature);
    if (!canCheckVehiclePower) logLine("[RadioSpatial] Vehicle radio power predicate unavailable.");
    const float radioRange = spotify_radio::SpatialSettings::fromFile(settings).range;
    constexpr uint64_t dialogueNative = 0x0FE6A1905D353621ull;
    constexpr uint64_t cinematicNative = 0xCE552407408387F8ull;
    const bool canReadDialogue = nativeExists(dialogueNative) != FALSE;
    const bool canReadCinematic = nativeExists(cinematicNative) != FALSE;
    logLine(canReadDialogue && canReadCinematic ? "[RadioSpatial] Dialogue and cinematic signals available."
                                               : "[RadioSpatial] A dialogue or cinematic signal is unavailable.");

    logLine("[RadioTrial] Armed. Waiting for the original registry and no active station.");
    const auto armedAt = GetTickCount64();
    auto reportAt = armedAt + 10000;
    for (;;) {
        uintptr_t manager = 0;
        uint32_t total = 0;
        const bool registry = read(base + managerGlobal, manager) && manager &&
                              read(manager + tableCountOffset, total);
        if (registry && total == stockCount && call(countNative) == stockUnlocked && call(indexNative) == noStation) {
            if (selectedName(spotifyIndex) != spotifyKey || !replaceWktt(base, manager)) {
                logLine("[RadioTrial] Registration refused; no entry published.");
                return;
            }
            break;
        }
        if (GetTickCount64() >= reportAt) {
            char details[160]{};
            std::snprintf(details, sizeof(details), "[RadioTrial] Registration waiting: registry=%u total=%u expected=%u unlocked=%u index=%u.",
                          registry ? 1u : 0u, total, stockCount, registry ? call(countNative) : 0u, registry ? call(indexNative) : noStation);
            logLine(details);
            reportAt = GetTickCount64() + 60000;
        }
        scriptWait(250);
    }

    char message[128]{};
    std::snprintf(message, sizeof(message), "[RadioTrial] Replaced WKTT at runtime (0x%08x), index %u, native unlocked=%u.",
                  spotifyKey, spotifyIndex, call(countNative));
    logLine(message);
    PlaybackMapping playbackControls(GetCurrentProcessId(), true);
    auto* controls = playbackControls.get();
    auto* spatial = createSpatialBridge();
    auto* bridge = createDesktopBridge();
    if (!controls || !spatial || !bridge || directory.empty()) {
        logLine("[RadioTrial] Could not initialize the radio shared state.");
        return;
    }
    InterlockedExchange(&controls->shuffle, GetPrivateProfileIntW(L"Radio", L"Shuffle", 0, settings.c_str()) != 0);
    InterlockedExchange(&controls->radioClock, GetPrivateProfileIntW(L"Radio", L"RadioClock", 0, settings.c_str()) != 0);
    InterlockedExchange(&controls->activeSource, -1);
    InterlockedExchange(&controls->requestedSource, static_cast<LONG>(startupSource));
    SourceProcesses processes(directory);
    PlaybackKeys keys(settings);
    if (!metadata_preview::install(base)) {
        logLine("[SpotifyMetadataPreview] Native UI verification failed.");
    } else if (!metadata_preview::installUiPass(base)) {
        logLine("[SpotifyMetadataPreview] Live refresh unavailable on this executable.");
    }
    metadata_preview::desktop.store(bridge, std::memory_order_release);
    if (bridge && pause_signal::supported(base)) {
        try {
            std::thread(pause_signal::run, base, bridge, spatial).detach();
        } catch (...) {
            logLine("[RadioTrial] Could not start pause synchronization.");
        }
    }
    LONG displayedSequence = 0;
    bool wasSelected = false;
    bool wasSeated = false;
    bool wasPersonal = false;
    bool wasHeldRadio = false, wasPlacedRadio = false;
    uint32_t lastStationIndex = noStation;
    std::array<int64_t, 11> previousEntryState{};
    for (;;) {
        const auto requested = static_cast<RadioSource>(std::clamp(readControl(controls->requestedSource), 0L, 3L));
        const bool sourceReady = processes.update(requested, *controls, *bridge, *spatial);
        if (booting) { startupLog(sourceReady ? "source processes started" : "source not ready"); booting = false; }
        const auto activeSource = readControl(controls->activeSource);
        const uint32_t index = call(indexNative);
        const bool selected = index == spotifyIndex && selectedName(index) == spotifyKey;
        const auto player = vehicle_position::call<vehicle_position::Entity>(pedNative);
        const bool seated = isSeated(player);
        bool receiverOff = false;
        bool powerSuppressed = false;
        EntryRadioSample sample;
        const bool retuning = (call(retuningNative) & 0xff) != 0;
        const bool personalSelected = !seated && selected && canCheckPlayerReceiver;
        const auto ped = !seated && (personalSelected || canCheckCarried || canFindWorldRadios)
            ? player : vehicle_position::Entity{};
        const bool personal = personalSelected && !retuning &&
            (!canCheckOnFoot || (ped && (vehicle_position::call<uint32_t>(onFootNative, ped.a, ped.b) & 0xff))) &&
            (vehicle_position::call<uint32_t>(playerRadioStartedNative, 1ull) & 1) != 0;
        if (personal != wasPersonal) {
            logLine(personal ? "[RadioSpatial] Personal radio receiver active." :
                               "[RadioSpatial] Personal radio receiver inactive.");
            wasPersonal = personal;
        }
        auto gain = emitter.update(player, seated, selected, retuning, radioRange, receiverOff,
            [&](const auto& vehicle, bool& off) {
                return spotifyReceiverOn(base, vehicle, off, seated, canCheckVehiclePower, canReadEngineAudio,
                    powerSuppressed, sample);
            }, readCamera);
        bool heldRadio = false;
        bool placedRadio = false;
        if (ped && (canCheckCarried || canFindWorldRadios) && !personal) {
            const auto carried = canCheckCarried
                ? vehicle_position::call<vehicle_position::Entity>(carriedEntityNative, ped.a, ped.b)
                : vehicle_position::Entity{};
            const auto portableGain = portableEmitter.update(carried, ped, radioRange, heldRadio,
                [&](const auto& prop, bool& playing) {
                    if (canFindWorldRadios) {
                        const bool tuned = vehicle_position::call<uint32_t>(world_radio::getEntityType,
                            prop.a, prop.b) == world_radio::objectType && world_radio::tuned(prop, spotifyKey);
                        playing = tuned && world_radio::powered(prop);
                        return tuned;
                    }
                    EntryRadioSample propSample;
                    bool off = false, power = false;
                    playing = spotifyReceiverOn(base, prop, off, false, false, false, power, propSample, true);
                    return propSample.spotifyReceiver;
                }, readCamera, readRadioVolume);
            if (portableGain.left > 0 || portableGain.right > 0) {
                gain = {(std::max)(gain.left, portableGain.left), (std::max)(gain.right, portableGain.right)};
                receiverOff = false;
                placedRadio = !heldRadio;
            }
            if (canFindWorldRadios && !heldRadio && !placedRadio) {
                const auto sceneGain = worldReceiver.update(ped, carried, spotifyKey, radioRange, readCamera, readRadioVolume);
                if (sceneGain.left > 0 || sceneGain.right > 0) {
                    gain = {(std::max)(gain.left, sceneGain.left), (std::max)(gain.right, sceneGain.right)};
                    receiverOff = false;
                    placedRadio = true;
                }
            }
        }
        if (personal) {
            // A personal receiver has the same dry stereo path as the cabin.
            gain = {1, 1};
            receiverOff = false;
            powerSuppressed = false;
        }
        if (heldRadio && !wasHeldRadio) logLine("[RadioSpatial] Carried radio receiver active.");
        if (placedRadio && !wasPlacedRadio) logLine("[RadioSpatial] Placed radio receiver in range.");
        wasHeldRadio = heldRadio;
        wasPlacedRadio = placedRadio;
        if (powerSuppressed && !lastPowerSuppressed) {
            logLine(seated ? "[RadioSpatial] Stock vehicle radio predicate blocked cabin playback."
                           : "[RadioSpatial] Stock vehicle radio predicate blocked exterior playback.");
        }
        lastPowerSuppressed = powerSuppressed;
        metadata_preview::receiverOff.store(receiverOff, std::memory_order_relaxed);
        if (receiverOff != lastReceiverOff) {
            logLine(receiverOff ? "[RadioSpatial] Native receiver off; Spotify output muted."
                                : "[RadioSpatial] Native receiver mute cleared.");
            lastReceiverOff = receiverOff;
        }
        if (!sourceReady) gain = {};
        const bool audible = gain.left > 0 || gain.right > 0;
        const auto* label = metadata_preview::stationLabel.load(std::memory_order_relaxed);
        keys.update(*controls, bridge, label, sourceReady && (audible || (selected && seated)),
                    activeSource > 0, readControl(spatial->transport) == static_cast<LONG>(SpotifyTransport::Direct), directory);
        if (entryDiagnostics && seated) {
            const std::array<int64_t, 11> state{sample.engineAudio, sample.receiverEnabled,
                sample.powerRequest, sample.stockCanPlay, sample.stationKey, index, selected,
                sample.spotifyReceiver, sample.receiverAllowed, retuning, audible};
            if (!wasSeated || state != previousEntryState) {
                char entryLog[480]{};
                std::snprintf(entryLog, sizeof(entryLog),
                    "[RadioEntryDiag] %s lastIndex=%u engineAudio=%d receiverEnabled=%d powerRequest=%d "
                    "stockCanPlay=%d receiverKey=%08x nativeIndex=%u selected=%d spotifyReceiver=%d allowed=%d "
                    "retuning=%d spatial=%d bridgeActive=%d Emitter::update=%s",
                    wasSeated ? "state" : "entry", lastStationIndex, sample.engineAudio, sample.receiverEnabled,
                    sample.powerRequest, sample.stockCanPlay, sample.stationKey, index, selected,
                    sample.spotifyReceiver, sample.receiverAllowed, retuning, audible, bridge && audible,
                    audible ? "cabin_gain_1: receiverAllowed+selected+notRetuning" : "silent");
                logLine(entryLog);
                previousEntryState = state;
            }
        }
        if (index != noStation) lastStationIndex = index;
        wasSeated = seated;
        const bool dialogue = audible && canReadDialogue &&
            (vehicle_position::call<uint32_t>(dialogueNative, 0ull) & 0xff) != 0;
        const bool cinematic = audible && canReadCinematic && (call(cinematicNative) & 0xff) != 0;
        publishSpatial(*spatial, gain, seated || personal || heldRadio, dialogue, cinematic, receiverOff);
        if (bridge) {
            metadata_preview::diagnosticSelected.store(selected, std::memory_order_relaxed);
            const bool playerListening = sourceReady && !receiverOff &&
                (heldRadio || placedRadio || (selected && (seated || personal)));
            metadata_preview::queueTrackChange(*bridge, playerListening);
            // The desktop helper starts playback only when the local receiver is tuned and audible.
            const LONG stationState = (audible ? 1 : 0) | (playerListening ? 2 : 0);
            const LONG previousStation = InterlockedExchange(&bridge->active, stationState);
            InterlockedExchange64(&bridge->tick, static_cast<LONG64>(GetTickCount64()));
            processes.notifyStation(previousStation, stationState);
            if (audible && trackNotices) showNowPlaying(*bridge, label, displayedSequence);
            else if (!selected) displayedSequence = 0;
        }
        if (selected && !wasSelected) {
            logLine("[RadioTrial] Confirmed selection: spotify_radio.");
            if (stationNotices) showNotification(label);
        } else if (!selected && wasSelected) {
            logLine("[RadioTrial] Left spotify_radio.");
        }
        wasSelected = selected;
        scriptWait(50);
    }
}
}

BOOL WINAPI DllMain(HINSTANCE module, DWORD reason, void*) {
    if (reason == DLL_PROCESS_ATTACH) {
        radioModule = module;
        if (!selectHost(module)) return FALSE;
        scriptRegister(module, trial);
        startupLog("scriptRegister returned");
    }
    return TRUE;
}
