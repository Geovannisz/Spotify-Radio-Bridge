#pragma once
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <shobjidl.h>
#include <propkey.h>
#include <xaudio2.h>
#include <wrl/client.h>
#include <array>
#include <climits>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <memory>
#include <random>
#include <sstream>
#include <vector>
#include "../radio-trial/DesktopBridgeLayout.h"
#include "../radio-trial/PlaybackControls.h"
#include "../radio-trial/RadioSource.h"
#include "SpatialBridge.h"
#include "SpatialProcessor.h"
#include "ReplayGain.h"

#pragma comment(lib, "mfuuid.lib")
#pragma comment(lib, "shell32.lib")

namespace local_music {
namespace fs = std::filesystem;
using Microsoft::WRL::ComPtr;

constexpr DWORD audioStream = static_cast<DWORD>(MF_SOURCE_READER_FIRST_AUDIO_STREAM);
constexpr WAVEFORMATEX pcmFormat{WAVE_FORMAT_PCM, 2, 44100, 176400, 4, 16, 0};
constexpr size_t chunkSamples = 882 * 2;
constexpr size_t queuedBuffers = 4;

template <typename Function>
Function loadFunction(HMODULE module, const char* name) {
    const FARPROC address = module ? GetProcAddress(module, name) : nullptr;
    Function function{};
    static_assert(sizeof(function) == sizeof(address));
    std::memcpy(&function, &address, sizeof(function));
    return function;
}

class MediaFoundation {
public:
    ~MediaFoundation() {
        if (started) shutdown();
        if (readerModule) FreeLibrary(readerModule);
        if (platform) FreeLibrary(platform);
    }

    bool start() {
        // Spotify mode does not import these optional Windows components.
        platform = LoadLibraryExW(L"mfplat.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
        readerModule = LoadLibraryExW(L"mfreadwrite.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
        const auto startup = loadFunction<decltype(&MFStartup)>(platform, "MFStartup");
        shutdown = loadFunction<decltype(&MFShutdown)>(platform, "MFShutdown");
        createFile = loadFunction<decltype(&MFCreateFile)>(platform, "MFCreateFile");
        createType = loadFunction<decltype(&MFCreateMediaType)>(platform, "MFCreateMediaType");
        createReader = loadFunction<decltype(&MFCreateSourceReaderFromByteStream)>(
            readerModule, "MFCreateSourceReaderFromByteStream");
        createReaderFromPath = loadFunction<decltype(&MFCreateSourceReaderFromURL)>(
            readerModule, "MFCreateSourceReaderFromURL");
        started = startup && shutdown && createFile && createType && createReader &&
                  SUCCEEDED(startup(MF_VERSION, MFSTARTUP_LITE));
        return started;
    }

    ComPtr<IMFSourceReader> open(const fs::path& file) const {
        ComPtr<IMFByteStream> stream;
        ComPtr<IMFSourceReader> reader;
        ComPtr<IMFMediaType> requested;
        auto result = createFile(MF_ACCESSMODE_READ, MF_OPENMODE_FAIL_IF_NOT_EXIST, MF_FILEFLAGS_NONE,
                                 file.c_str(), &stream);
        if (SUCCEEDED(result)) {
            result = createReader(stream.Get(), nullptr, &reader);
            // A path lets Media Foundation choose a handler by extension.
            if (FAILED(result) && createReaderFromPath && file.is_absolute())
                result = createReaderFromPath(file.c_str(), nullptr, reader.ReleaseAndGetAddressOf());
        }
        if (FAILED(result) ||
            FAILED(reader->SetStreamSelection(static_cast<DWORD>(MF_SOURCE_READER_ALL_STREAMS), FALSE)) ||
            FAILED(reader->SetStreamSelection(audioStream, TRUE)) ||
            FAILED(createType(&requested)) ||
            FAILED(requested->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio)) ||
            FAILED(requested->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM)) ||
            FAILED(requested->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, pcmFormat.nChannels)) ||
            FAILED(requested->SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, pcmFormat.nSamplesPerSec)) ||
            FAILED(requested->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, pcmFormat.wBitsPerSample)) ||
            FAILED(reader->SetCurrentMediaType(audioStream, nullptr, requested.Get())) ||
            !isPcm(*reader.Get())) return {};
        return reader;
    }

    static bool isPcm(IMFSourceReader& reader) {
        ComPtr<IMFMediaType> actual;
        GUID subtype{};
        UINT32 channels = 0, rate = 0, bits = 0, alignment = 0;
        return SUCCEEDED(reader.GetCurrentMediaType(audioStream, &actual)) &&
               SUCCEEDED(actual->GetGUID(MF_MT_SUBTYPE, &subtype)) && subtype == MFAudioFormat_PCM &&
               SUCCEEDED(actual->GetUINT32(MF_MT_AUDIO_NUM_CHANNELS, &channels)) && channels == pcmFormat.nChannels &&
               SUCCEEDED(actual->GetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, &rate)) && rate == pcmFormat.nSamplesPerSec &&
               SUCCEEDED(actual->GetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, &bits)) && bits == pcmFormat.wBitsPerSample &&
               SUCCEEDED(actual->GetUINT32(MF_MT_AUDIO_BLOCK_ALIGNMENT, &alignment)) && alignment == pcmFormat.nBlockAlign;
    }

private:
    HMODULE platform = nullptr, readerModule = nullptr;
    decltype(&MFShutdown) shutdown = nullptr;
    decltype(&MFCreateFile) createFile = nullptr;
    decltype(&MFCreateMediaType) createType = nullptr;
    decltype(&MFCreateSourceReaderFromByteStream) createReader = nullptr;
    decltype(&MFCreateSourceReaderFromURL) createReaderFromPath = nullptr;
    bool started = false;
};

fs::path configuredFolder(const std::wstring& settings) {
    // Hex-encoded UTF-8 paths work with any encoding already used by the INI.
    std::wstring encoded(65536, L'\0');
    const auto length = GetPrivateProfileStringW(L"Radio", L"MusicFolderUtf8", L"",
        encoded.data(), static_cast<DWORD>(encoded.size()), settings.c_str());
    if (!length || length >= encoded.size() - 1 || length % 2) return {};
    const auto digit = [](wchar_t c) {
        if (c >= L'0' && c <= L'9') return c - L'0';
        if (c >= L'a' && c <= L'f') return c - L'a' + 10;
        if (c >= L'A' && c <= L'F') return c - L'A' + 10;
        return -1;
    };
    std::string bytes;
    bytes.reserve(length / 2);
    for (DWORD i = 0; i < length; i += 2) {
        const int high = digit(encoded[i]), low = digit(encoded[i + 1]);
        if (high < 0 || low < 0 || high * 16 + low < 32) return {};
        bytes.push_back(static_cast<char>(high * 16 + low));
    }
    const auto size = static_cast<int>(bytes.size());
    const auto count = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, bytes.data(), size, nullptr, 0);
    if (!count) return {};
    std::wstring result(count, L'\0');
    if (!MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, bytes.data(), size, result.data(), count)) return {};
    fs::path folder(result);
    return folder.is_absolute() ? folder : fs::path{};
}

std::vector<fs::path> scanFolder(const fs::path& folder, bool subfolders = false) {
    std::vector<fs::path> tracks;
    std::error_code error;
    for (fs::recursive_directory_iterator entry(folder, fs::directory_options::skip_permission_denied, error), end;
         !error && entry != end; entry.increment(error)) {
        std::error_code fileError;
        const auto attrs = GetFileAttributesW(entry->path().c_str());
        if (!subfolders || attrs == INVALID_FILE_ATTRIBUTES || (attrs & FILE_ATTRIBUTE_REPARSE_POINT))
            entry.disable_recursion_pending();
        if (attrs == INVALID_FILE_ATTRIBUTES || !fs::is_regular_file(entry->symlink_status(fileError)) || fileError)
            continue;
        const auto extension = entry->path().extension();
        if (!_wcsicmp(extension.c_str(), L".mp3") || !_wcsicmp(extension.c_str(), L".wav") ||
            !_wcsicmp(extension.c_str(), L".m4a") || !_wcsicmp(extension.c_str(), L".mp4") ||
            !_wcsicmp(extension.c_str(), L".flac") || !_wcsicmp(extension.c_str(), L".aac") ||
            !_wcsicmp(extension.c_str(), L".wma"))
            tracks.push_back(entry->path());
    }
    std::sort(tracks.begin(), tracks.end());
    return tracks;
}

std::vector<fs::path> readPlaylist(const fs::path& folder, const std::vector<fs::path>& library) {
    std::ifstream file(folder / L"playlist.m3u8", std::ios::binary);
    if (!file) return {};
    constexpr size_t maxPlaylistBytes = 1024 * 1024;
    std::string bytes(maxPlaylistBytes + 1, '\0');
    file.read(bytes.data(), static_cast<std::streamsize>(bytes.size()));
    if (file.bad() || file.gcount() > maxPlaylistBytes) return {};
    bytes.resize(static_cast<size_t>(file.gcount()));
    if (bytes.compare(0, 3, "\xef\xbb\xbf") == 0) bytes.erase(0, 3);

    const auto byFilename = [](const fs::path& left, const fs::path& right) {
        return CompareStringOrdinal(left.c_str(), -1, right.c_str(), -1, TRUE) == CSTR_LESS_THAN;
    };
    auto sorted = library;
    std::sort(sorted.begin(), sorted.end(), byFilename);
    std::vector<fs::path> tracks;
    std::istringstream lines(std::move(bytes));
    for (std::string line; std::getline(lines, line);) {
        const auto start = line.find_first_not_of(" \t\r");
        if (start == std::string::npos || line[start] == '#') continue;
        const auto end = line.find_last_not_of(" \t\r");
        const auto entry = line.substr(start, end - start + 1);
        if (entry.find(':') != std::string::npos || entry.find('\0') != std::string::npos) continue;
        const auto length = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, entry.data(),
                                               static_cast<int>(entry.size()), nullptr, 0);
        if (length <= 0) continue;
        std::wstring filename(length, L'\0');
        if (!MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, entry.data(),
                                 static_cast<int>(entry.size()), filename.data(), length)) continue;
        auto relative = fs::path(filename).make_preferred();
        if (relative.has_root_path() || std::any_of(relative.begin(), relative.end(), [](const fs::path& part) {
            return part == L"..";
        })) continue;
        const auto path = folder / relative.lexically_normal();
        const auto match = std::lower_bound(sorted.begin(), sorted.end(), path, byFilename);
        if (match != sorted.end() && !byFilename(path, *match)) tracks.push_back(*match);
    }
    return tracks;
}

class Track {
public:
    bool open(const MediaFoundation& media, const fs::path& path) {
        reader = media.open(path);
        position = 0;
        samples.clear();
        ended = false;
        skipUntil = 0;
        durationMs = positionMs = 0;
        PROPVARIANT duration{};
        if (reader && SUCCEEDED(reader->GetPresentationAttribute(
            static_cast<DWORD>(MF_SOURCE_READER_MEDIASOURCE), MF_PD_DURATION, &duration)) &&
            duration.vt == VT_UI8 && duration.uhVal.QuadPart <= LLONG_MAX)
            durationMs = static_cast<LONG64>(duration.uhVal.QuadPart / 10000);
        PropVariantClear(&duration);
        return static_cast<bool>(reader);
    }

    bool seek(LONG64 targetMs) {
        if (!reader || durationMs <= 0) return false;
        PROPVARIANT target{};
        target.vt = VT_I8;
        target.hVal.QuadPart = std::clamp(targetMs, 0LL, durationMs - 1) * 10000;
        if (FAILED(reader->SetCurrentPosition(GUID_NULL, target))) return false;
        positionMs = target.hVal.QuadPart / 10000;
        skipUntil = target.hVal.QuadPart;
        samples.clear();
        position = 0;
        ended = false;
        return true;
    }

    bool next() {
        for (unsigned attempt = 0; !ended && attempt < 64; ++attempt) {
            DWORD flags = 0;
            LONGLONG timestamp = 0;
            ComPtr<IMFSample> sample;
            if (FAILED(reader->ReadSample(audioStream, 0, nullptr, &flags, &timestamp, &sample)) ||
                (flags & MF_SOURCE_READERF_ERROR) ||
                ((flags & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED) && !MediaFoundation::isPcm(*reader.Get())))
                return false;
            ended = (flags & MF_SOURCE_READERF_ENDOFSTREAM) != 0;
            if (!sample) continue;

            ComPtr<IMFMediaBuffer> buffer;
            BYTE* bytes = nullptr;
            DWORD length = 0;
            if (FAILED(sample->ConvertToContiguousBuffer(&buffer)) ||
                FAILED(buffer->GetCurrentLength(&length))) return false;
            if (!length) continue;
            constexpr DWORD maxSampleBytes = pcmFormat.nAvgBytesPerSec * 10;
            if (length % pcmFormat.nBlockAlign || length > maxSampleBytes) return false;
            samples.resize(length / sizeof(short));
            DWORD actual = 0;
            if (FAILED(buffer->Lock(&bytes, nullptr, &actual))) return false;
            const bool valid = bytes && length == actual;
            if (valid) std::memcpy(samples.data(), bytes, length);
            buffer->Unlock();
            if (!valid) return false;
            const auto frames = length / pcmFormat.nBlockAlign;
            const auto span = frames * 10000000LL / pcmFormat.nSamplesPerSec;
            const auto skip = std::clamp(skipUntil - (std::max)(0LL, timestamp), 0LL, span);
            if (skip > 0 && skip == span) continue;
            position = static_cast<size_t>(skip * pcmFormat.nSamplesPerSec / 10000000LL) * 2;
            positionMs = ((std::max)(0LL, timestamp) + skip) / 10000;
            skipUntil = 0;
            return true;
        }
        return false;
    }

    ComPtr<IMFSourceReader> reader;
    std::vector<short> samples;
    size_t position = 0;
    LONG64 durationMs = 0, positionMs = 0;
private:
    LONG64 skipUntil = 0;
    bool ended = false;
};

void publishTitle(DWORD pid, const fs::path& file) {
    std::wstring title = file.stem().wstring(), artist;
    ComPtr<IPropertyStore> properties;
    if (SUCCEEDED(SHGetPropertyStoreFromParsingName(file.c_str(), nullptr, GPS_BESTEFFORT,
                                                    IID_PPV_ARGS(&properties)))) {
        const auto readTag = [&](REFPROPERTYKEY key) {
            PROPVARIANT value{};
            std::wstring result;
            if (SUCCEEDED(properties->GetValue(key, &value))) {
                if (value.vt == VT_LPWSTR && value.pwszVal) result = value.pwszVal;
                if (value.vt == (VT_VECTOR | VT_LPWSTR) && value.calpwstr.cElems && value.calpwstr.pElems[0])
                    result = value.calpwstr.pElems[0];
            }
            PropVariantClear(&value);
            return result;
        };
        auto tag = readTag(PKEY_Title);
        if (!tag.empty()) title = std::move(tag);
        artist = readTag(PKEY_Music_Artist);
    }
    wchar_t name[70]{};
    swprintf_s(name, L"Local\\LarpSpotifyRadio-%lu", pid);
    const HANDLE mapping = OpenFileMappingW(FILE_MAP_WRITE, FALSE, name);
    if (!mapping) return;
    auto* bridge = static_cast<DesktopBridge*>(MapViewOfFile(mapping, FILE_MAP_WRITE, 0, 0, sizeof(DesktopBridge)));
    CloseHandle(mapping);
    if (!bridge) return;
    if (bridge->magic == desktopBridgeMagic) {
        const auto writeText = [](std::wstring& text, char (&field)[textCapacity]) {
            if (text.size() >= textCapacity) text.resize(textCapacity - 1);
            for (auto& ch : text)
                if (ch < 32 || ch == 127 || ch == L'~') ch = L' ';
            int size = 0;
            while (!text.empty()) {
                size = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, text.data(),
                    static_cast<int>(text.size()), field, static_cast<int>(textCapacity - 1), nullptr, nullptr);
                if (size > 0) break;
                text.pop_back();
            }
            field[size] = '\0';
            return static_cast<uint32_t>(size);
        };
        InterlockedIncrement(&bridge->sequence);
        bridge->titleSize = writeText(title, bridge->title);
        bridge->artistSize = writeText(artist, bridge->artist);
        InterlockedIncrement(&bridge->sequence);
    }
    UnmapViewOfFile(bridge);
}

struct VoiceCloser {
    void operator()(IXAudio2Voice* voice) const { if (voice) voice->DestroyVoice(); }
};

class BufferWake final : public IXAudio2VoiceCallback {
public:
    ~BufferWake() { if (ready) CloseHandle(ready); }
    bool available() const { return ready != nullptr; }
    HRESULT error() { return InterlockedCompareExchange(&failure, S_OK, S_OK); }

    bool wait(HANDLE game, HANDLE stop, DWORD timeout) const {
        HANDLE handles[]{game, stop ? stop : ready, ready};
        const auto result = WaitForMultipleObjects(stop ? 3 : 2, handles, FALSE, timeout);
        return result == WAIT_TIMEOUT || result == WAIT_OBJECT_0 + (stop ? 2 : 1);
    }

    void STDMETHODCALLTYPE OnBufferEnd(void*) override { SetEvent(ready); }
    void STDMETHODCALLTYPE OnVoiceProcessingPassStart(UINT32) override {}
    void STDMETHODCALLTYPE OnVoiceProcessingPassEnd() override {}
    void STDMETHODCALLTYPE OnStreamEnd() override {}
    void STDMETHODCALLTYPE OnBufferStart(void*) override {}
    void STDMETHODCALLTYPE OnLoopEnd(void*) override {}
    void STDMETHODCALLTYPE OnVoiceError(void*, HRESULT result) override {
        InterlockedExchange(&failure, result);
        SetEvent(ready);
    }

private:
    HANDLE ready = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    volatile LONG failure = S_OK;
};

int play(DWORD pid, HANDLE game, HANDLE stop, SpatialBridge& spatial, const std::wstring& directory, RadioSource selected) {
    const auto root = fs::path(directory);
    const bool imported = selected != RadioSource::Local;
    const auto settings = directory + L"SpotifyRadio.ini";
    const auto customFolder = imported ? fs::path{} : configuredFolder(settings);
    const auto folder = selected == RadioSource::YouTube ? root / L"Music Sources" / L"YouTube" :
                        selected == RadioSource::Plex ? root / L"Music Sources" / L"Plex" :
                        customFolder.empty() ? root / L"User Music" : customFolder;
    const bool subfolders = !imported &&
        GetPrivateProfileIntW(L"Radio", L"IncludeSubfolders", 0, settings.c_str()) == 1;
    if (customFolder.empty()) {
        std::error_code createError;
        fs::create_directories(folder, createError);
    }
    auto library = scanFolder(folder, subfolders);
    if (library.empty() && !imported) {
        std::printf("Local Radio: no supported audio files found in the selected folder.\n");
    }
    auto tracks = readPlaylist(folder, library);
    bool usePlaylist = imported || !tracks.empty();
    PlaybackMapping commands(pid, false);
    auto* controls = commands.get();
    bool shuffle = controls ? readControl(controls->shuffle) != 0
                            : GetPrivateProfileIntW(L"Radio", L"Shuffle", 0, settings.c_str()) != 0;
    std::mt19937 random(static_cast<std::mt19937::result_type>(GetTickCount64()) ^ pid);
    auto playlist = tracks;
    const auto useLibrary = [&] {
        tracks = usePlaylist ? playlist : library;
        if (shuffle && (imported || !usePlaylist)) std::shuffle(tracks.begin(), tracks.end(), random);
    };
    useLibrary();
    MediaFoundation media;
    if (!media.start()) {
        std::printf("Local Radio: Windows Media Foundation could not start.\n");
        return 5;
    }
    ComPtr<IXAudio2> output;
    IXAudio2MasteringVoice* masterVoice = nullptr;
    IXAudio2SourceVoice* sourceVoice = nullptr;
    HRESULT status = XAudio2Create(&output);
    if (SUCCEEDED(status)) status = output->CreateMasteringVoice(&masterVoice, 2, pcmFormat.nSamplesPerSec);
    std::unique_ptr<IXAudio2MasteringVoice, VoiceCloser> master(masterVoice);
    BufferWake wake;
    std::array<std::array<short, chunkSamples>, queuedBuffers + 1> buffers{};
    if (SUCCEEDED(status)) {
        status = wake.available()
            ? output->CreateSourceVoice(&sourceVoice, &pcmFormat, 0, XAUDIO2_DEFAULT_FREQ_RATIO, &wake)
            : HRESULT_FROM_WIN32(GetLastError());
    }
    std::unique_ptr<IXAudio2SourceVoice, VoiceCloser> source(sourceVoice);
    if (FAILED(status)) {
        std::printf("Local Radio: the default Windows output could not be opened (%08lx).\n", status);
        return 5;
    }

    std::printf("Local Radio ready: %zu file(s), %s.\n", tracks.size(),
                shuffle && (imported || !usePlaylist) ? "shuffle" : usePlaylist ? "playlist order" : "filename order");
    InterlockedExchange(&spatial.transport, static_cast<LONG>(SpotifyTransport::Spatial));
    spotify_radio::SpatialProcessor processor(spotify_radio::SpatialSettings::load());
    size_t next = 0, submitted = 0, emptyTracks = 0;
    bool running = false, trackStarted = false;
    float trackGain = 0;
    const bool useReplayGain = GetPrivateProfileIntW(L"Radio", L"ReplayGain", 1, settings.c_str()) != 0;
    Track track;
    fs::path playing;
    LONG nextKey = 0, previousKey = 0, forwardKey = 0, backwardKey = 0, seekSerial = 0;
    auto scanAt = GetTickCount64() + 2000;
    auto clockNext = GetTickCount64();
    bool clockRunning = false;
    const auto discardQueue = [&] {
        status = source->Stop();
        if (SUCCEEDED(status)) status = source->FlushSourceBuffers();
        running = false;
    };
    DWORD waitMs = 0;
    while (wake.wait(game, stop, waitMs)) {
        const HRESULT voiceError = wake.error();
        if (FAILED(voiceError)) { status = voiceError; break; }
        // Poll control changes while idle. When the queue needs audio, fill it
        // immediately so playback does not depend on the host timer resolution.
        waitMs = 10;
        const auto now = GetTickCount64();
        const bool shuffleChanged = controls && shuffle != (readControl(controls->shuffle) != 0);
        if (now >= scanAt || shuffleChanged) {
            scanAt = now + 2000;
            auto scanned = scanFolder(folder, subfolders);
            auto order = readPlaylist(folder, scanned);
            if (shuffleChanged || scanned != library || order != playlist) {
                if (controls) shuffle = readControl(controls->shuffle) != 0;
                library = std::move(scanned);
                playlist = std::move(order);
                usePlaylist = imported || !playlist.empty();
                useLibrary();
                const auto current = std::find(tracks.begin(), tracks.end(), playing);
                next = current == tracks.end() ? 0 : (static_cast<size_t>(current - tracks.begin()) + 1) % tracks.size();
                emptyTracks = 0;
                std::printf("Local Radio refreshed: %zu file(s).\n", tracks.size());
            }
        }
        auto gain = currentSpatial(spatial);
        const bool receiving = gain.left > 0 || gain.right > 0;
        if (controls) {
            if (tracks.size() && (readControl(controls->next) != nextKey || readControl(controls->previous) != previousKey)) {
                const bool goBack = readControl(controls->previous) != previousKey;
                nextKey = readControl(controls->next);
                previousKey = readControl(controls->previous);
                const auto current = std::find(tracks.begin(), tracks.end(), playing);
                if (goBack && current != tracks.end())
                    next = (static_cast<size_t>(current - tracks.begin()) + tracks.size() - 1) % tracks.size();
                track.reader.Reset();
                emptyTracks = 0;
                discardQueue();
            }
            const auto advance = readControl(controls->forward), rewind = readControl(controls->backward);
            const auto seek = readControl(controls->seekSerial);
            if (track.reader && seek != seekSerial) {
                if (track.seek(InterlockedCompareExchange64(&controls->seekMs, 0, 0))) discardQueue();
            } else if (track.reader && (advance != forwardKey || rewind != backwardKey)) {
                if (track.seek(track.positionMs + (advance != forwardKey ? 10000 : -10000))) discardQueue();
            }
            seekSerial = seek;
            forwardKey = advance;
            backwardKey = rewind;
            const auto volume = std::clamp(readControl(controls->volume), 0L, 100L) / 100.0f;
            gain.left *= volume;
            gain.right *= volume;
            InterlockedExchange64(&controls->positionMs, track.reader ? track.positionMs : 0);
            InterlockedExchange64(&controls->durationMs, track.reader ? track.durationMs : 0);
        }
        if (FAILED(status)) break;
        const LONG mode = InterlockedCompareExchange(&spatial.mode, 0, 0);
        const LONG pause = InterlockedCompareExchange(&spatial.pauseStatus, 0, 0);
        const bool manualPause = controls && readControl(controls->paused);
        const bool audible = receiving && !manualPause && !(mode & receiverOffMode) && pause != 2;
        const bool clockOnly = !audible && controls && readControl(controls->radioClock) && !manualPause && pause == 1;
        if (clockOnly && !clockRunning && running) discardQueue();
        if (clockRunning != clockOnly) clockNext = now;
        clockRunning = clockOnly;
        if (audible != running) {
            status = audible ? source->Start() : source->Stop();
            if (FAILED(status)) break;
            running = audible;
        }
        if (!audible && (!clockOnly || now < clockNext)) continue;
        XAUDIO2_VOICE_STATE voice{};
        source->GetState(&voice, XAUDIO2_VOICE_NOSAMPLESPLAYED);
        if (voice.BuffersQueued >= queuedBuffers) continue;

        if (!track.reader || (track.position == track.samples.size() && !track.next())) {
            if (tracks.empty()) { track.reader.Reset(); continue; }
            if (track.reader && !trackStarted) ++emptyTracks;
            if (emptyTracks >= tracks.size()) {
                if (!usePlaylist) {
                    std::printf("Local Radio: none of the music files could be played.\n");
                    track.reader.Reset();
                    if (waitPlayback(game, stop, 500) != WAIT_TIMEOUT) break;
                    emptyTracks = 0;
                    continue;
                }
                std::printf("Local Radio: playlist could not play. Using the entire music library.\n");
                useLibrary();
                usePlaylist = false;
                emptyTracks = next = 0;
            }
            playing = tracks[next];
            if (!track.open(media, playing)) ++emptyTracks;
            trackGain = track.reader && useReplayGain ? replay_gain::read(playing) : 0;
            trackStarted = false;
            next = (next + 1) % tracks.size();
            if (track.reader && audible) waitMs = 0;
            continue;
        }

        auto& pcm = buffers[submitted % buffers.size()];
        const auto count = (std::min)(pcm.size(), track.samples.size() - track.position);
        if (clockOnly) {
            track.position += count;
            if (now - clockNext > 200) clockNext = now;
            clockNext += (std::max)(1ull, count * 1000ull / (2 * pcmFormat.nSamplesPerSec));
            if (clockNext <= now) waitMs = 0;
            if (!trackStarted) {
                publishTitle(pid, playing);
                trackStarted = true;
                emptyTracks = 0;
            }
            continue;
        }
        if (!processor.render(track.samples.data() + track.position, pcm.data(),
                              static_cast<unsigned>(count / 2), gain, mode, nullptr, trackGain)) pcm.fill(0);
        XAUDIO2_BUFFER buffer{};
        buffer.AudioBytes = static_cast<UINT32>(count * sizeof(short));
        buffer.pAudioData = reinterpret_cast<const BYTE*>(pcm.data());
        status = source->SubmitSourceBuffer(&buffer);
        if (FAILED(status)) break;
        waitMs = 0;
        track.position += count;
        ++submitted;
        if (!trackStarted) {
            const size_t current = next ? next - 1 : tracks.size() - 1;
            publishTitle(pid, playing);
            std::printf("Local Radio: playing track %zu.\n", current + 1);
            trackStarted = true;
            emptyTracks = 0;
        }
    }
    std::printf("Local Radio closed: buffers=%zu hr=%08lx.\n", submitted, status);
    return FAILED(status) ? 5 : 0;
}
}
