#include <windows.h>
#include <avrt.h>
#pragma comment(lib, "avrt.lib")
#include <audioclient.h>
#include <audiopolicy.h>
#include <audioclientactivationparams.h>
#include <mmdeviceapi.h>
#include <functiondiscoverykeys_devpkey.h>
#include <xaudio2.h>
#include <wrl.h>
#include <cstdio>
#include <climits>
#include <memory>
#include <io.h>
#include <share.h>
#include <cmath>
#include <array>
#include <algorithm>
#include <vector>
#include <string_view>
#include <atomic>
#include <thread>
#include <tlhelp32.h>
#include "SpatialMix.h"
#include "SpatialBridge.h"
#include "SpatialProcessor.h"
#include "LocalMusic.h"

using Microsoft::WRL::ComPtr;
using Microsoft::WRL::RuntimeClass;
using Microsoft::WRL::RuntimeClassFlags;
using Microsoft::WRL::ClassicCom;

class Completion final : public RuntimeClass<RuntimeClassFlags<ClassicCom>,
    IActivateAudioInterfaceCompletionHandler, Microsoft::WRL::FtmBase> {
public:
    HANDLE event = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    HRESULT result = E_PENDING;
    ComPtr<IAudioClient> client;
    ~Completion() { if (event) CloseHandle(event); }
    HRESULT STDMETHODCALLTYPE ActivateCompleted(IActivateAudioInterfaceAsyncOperation* operation) override {
        ComPtr<IUnknown> device;
        HRESULT activation = E_FAIL;
        const HRESULT status = operation->GetActivateResult(&activation, &device);
        result = FAILED(status) ? status : activation;
        if (SUCCEEDED(result)) result = device.As(&client);
        SetEvent(event);
        return S_OK;
    }
};

bool checkMutedCapture(IAudioClient* capture, IMMDeviceEnumerator* devices, const wchar_t* sink = nullptr) {
    ComPtr<IMMDevice> endpoint;
    ComPtr<IAudioClient> render;
    const HRESULT endpointStatus = sink ? devices->GetDevice(sink, &endpoint)
                                        : devices->GetDefaultAudioEndpoint(eRender, eMultimedia, &endpoint);
    if (FAILED(endpointStatus) ||
        FAILED(endpoint->Activate(__uuidof(IAudioClient), CLSCTX_INPROC_SERVER, nullptr,
                                 reinterpret_cast<void**>(render.GetAddressOf())))) return false;
    WAVEFORMATEX format{WAVE_FORMAT_PCM, 2, 44100, 176400, 4, 16, 0};
    constexpr DWORD convert = AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
    GUID session{};
    CoCreateGuid(&session);
    HRESULT status = render->Initialize(AUDCLNT_SHAREMODE_SHARED, convert, 2000000, 0, &format, &session);
    if (SUCCEEDED(status)) status = capture->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK,
                                                      2000000, 0, &format, nullptr);
    std::printf("PCM stream initialization=%08lx\n", status);
    if (FAILED(status)) return false;
    ComPtr<IAudioRenderClient> writer;
    ComPtr<IAudioCaptureClient> reader;
    ComPtr<ISimpleAudioVolume> volume;
    if (FAILED(render->GetService(IID_PPV_ARGS(&writer))) || FAILED(capture->GetService(IID_PPV_ARGS(&reader))) ||
        FAILED(render->GetService(IID_PPV_ARGS(&volume)))) return false;
    UINT32 capacity = 0;
    if (FAILED(render->GetBufferSize(&capacity)) || !capacity) return false;
    if (FAILED(capture->Start())) return false;
    if (FAILED(render->Start())) {
        capture->Stop();
        return false;
    }
    unsigned phase = 0;
    bool audibleCapture = false;
    constexpr BOOL muteStates[]{FALSE, TRUE};
    for (BOOL muted : muteStates) {
        if (sink && muted) break;
        double energy = 0;
        unsigned packets = 0;
        if (FAILED(volume->SetMute(muted, nullptr))) break;
        for (unsigned step=0; step<65; ++step) {
            UINT32 padding = 0;
            BYTE* data = nullptr;
            if (SUCCEEDED(render->GetCurrentPadding(&padding)) && padding <= capacity) {
                const auto queued = capacity-padding;
                if (queued && SUCCEEDED(writer->GetBuffer(queued, &data))) {
                    auto* pcm = reinterpret_cast<short*>(data);
                    for (UINT32 i=0; i<queued; ++i) {
                        const auto sample = static_cast<short>(64.0 * std::sin(phase++ * (6.283185307179586 / 100.0)));
                        pcm[2*i]=pcm[2*i+1]=sample;
                    }
                    writer->ReleaseBuffer(queued, 0);
                }
            }
            UINT32 frames = 0;
            while (SUCCEEDED(reader->GetNextPacketSize(&frames)) && frames) {
                DWORD flags = 0;
                if (FAILED(reader->GetBuffer(&data, &frames, &flags, nullptr, nullptr))) break;
                if (step >= 20) {
                    ++packets;
                    if (!(flags & AUDCLNT_BUFFERFLAGS_SILENT) && data) {
                        const auto* pcm = reinterpret_cast<const short*>(data);
                        for (UINT32 i=0;i<2*frames;++i) energy += double(pcm[i])*pcm[i];
                    }
                }
                if (FAILED(reader->ReleaseBuffer(frames))) break;
            }
            Sleep(10);
        }
        std::printf("Session muted=%d packets=%u captured energy=%.0f\n", muted, packets, energy);
        if (!muted) audibleCapture = packets && energy > 1000000.0;
    }
    render->Stop();
    capture->Stop();
    return audibleCapture;
}

DWORD spotifyParent(DWORD first, DWORD second) {
    const HANDLE snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snapshot == INVALID_HANDLE_VALUE) return 0;
    std::vector<std::pair<DWORD, DWORD>> parents;
    PROCESSENTRY32W process{};
    process.dwSize = sizeof(process);
    for (BOOL more = Process32FirstW(snapshot, &process); more; more = Process32NextW(snapshot, &process)) {
        if (!_wcsicmp(process.szExeFile, L"Spotify.exe")) {
            parents.emplace_back(process.th32ProcessID, process.th32ParentProcessID);
        }
    }
    CloseHandle(snapshot);
    const auto root = [&](DWORD pid) {
        for (size_t depth = 0; depth < parents.size(); ++depth) {
            auto current = std::find_if(parents.begin(), parents.end(), [pid](const auto& entry) {
                return entry.first == pid;
            });
            if (current == parents.end()) return DWORD{0};
            auto parent = std::find_if(parents.begin(), parents.end(), [current](const auto& entry) {
                return entry.first == current->second;
            });
            if (parent == parents.end()) return pid;
            pid = parent->first;
        }
        return DWORD{0};
    };
    const DWORD rootPid = root(first);
    return rootPid == root(second) ? rootPid : 0;
}

DWORD spotifySession(IMMDevice* endpoint, HRESULT& failure) {
    ComPtr<IAudioSessionManager2> manager;
    ComPtr<IAudioSessionEnumerator> sessions;
    failure = endpoint->Activate(__uuidof(IAudioSessionManager2), CLSCTX_INPROC_SERVER, nullptr,
                                 reinterpret_cast<void**>(manager.GetAddressOf()));
    if (SUCCEEDED(failure)) failure = manager->GetSessionEnumerator(&sessions);
    if (FAILED(failure)) return 0xffffffff;
    int count = 0;
    failure = sessions->GetCount(&count);
    if (FAILED(failure)) return 0xffffffff;
    DWORD result = 0;
    for (int i = 0; i < count; ++i) {
        ComPtr<IAudioSessionControl> session;
        ComPtr<IAudioSessionControl2> process;
        DWORD pid = 0, size = MAX_PATH;
        wchar_t path[MAX_PATH]{};
        AudioSessionState state{};
        if (FAILED(sessions->GetSession(i, &session)) || FAILED(session->GetState(&state)) ||
            state != AudioSessionStateActive || FAILED(session.As(&process)) ||
            FAILED(process->GetProcessId(&pid)) || !pid) continue;
        const HANDLE handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
        if (!handle) continue;
        const BOOL found = QueryFullProcessImageNameW(handle, 0, path, &size);
        CloseHandle(handle);
        if (!found) continue;
        const wchar_t* slash = wcsrchr(path, L'\\');
        if (slash && _wcsicmp(slash + 1, L"Spotify.exe") == 0) {
            result = result && result != pid ? spotifyParent(result, pid) : pid;
            if (!result) return 0xffffffff;
        }
    }
    return result;
}

#include "AudioRouting.h"
#include "AudioDiagnostics.h"

HRESULT openProcessCapture(DWORD pid, ComPtr<IAudioClient>& capture) {
    AUDIOCLIENT_ACTIVATION_PARAMS params{};
    params.ActivationType = AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK;
    params.ProcessLoopbackParams = {pid, PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE};
    PROPVARIANT args{};
    args.vt = VT_BLOB;
    args.blob = {sizeof(params), reinterpret_cast<BYTE*>(&params)};
    auto completion = Microsoft::WRL::Make<Completion>();
    if (!completion || !completion->event) return E_OUTOFMEMORY;
    ComPtr<IActivateAudioInterfaceAsyncOperation> operation;
    HRESULT status = ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, __uuidof(IAudioClient),
                                                  &args, completion.Get(), &operation);
    if (SUCCEEDED(status)) {
        const DWORD wait = WaitForSingleObject(completion->event, 5000);
        if (wait != WAIT_OBJECT_0) std::printf("[diag] WASAPI activation wait=%lu\n", wait);
        status = wait == WAIT_OBJECT_0 ? completion->result : E_ABORT;
    }
    if (SUCCEEDED(status)) capture = completion->client;
    return status;
}

struct RouteAttempt {
    std::wstring testedSink;
    bool sinkCaptures = false;
    ULONGLONG requestedAt = 0;
    bool direct = false;
    ULONGLONG retryAt = 0;

    static bool canResume(const AudioRouting::Endpoints& state) {
        return state.sessionsComplete && !state.output.empty() && !state.sink.empty() &&
               state.output != state.sink && state.targetProcess && !state.otherProcess;
    }
};

int checkSpotifyRoute(AudioRouting& routing, SpatialBridge* spatial, HANDLE game, int& previousStatus,
                      RouteAttempt& attempt, PlaybackControls* controls, HANDLE stop) {
    const auto direct = [&](const char* reason) {
        if (!routing.restore()) return 3;
        InterlockedExchange(&spatial->transport, static_cast<LONG>(SpotifyTransport::Direct));
        attempt.direct = true;
        attempt.requestedAt = 0;
        attempt.retryAt = GetTickCount64() + 3000;
        std::printf("Direct Spotify playback: %s. Windows handles playback; the radio controls pause and resume.\n", reason);
        return 3;
    };
    if (attempt.direct && GetTickCount64() < attempt.retryAt) return 3;
    ComPtr<IMMDeviceEnumerator> devices;
    if (FAILED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_INPROC_SERVER,
                                IID_PPV_ARGS(&devices)))) return attempt.direct ? 3 : direct("Windows audio could not be inspected");
    const auto endpoints = routing.inspect(*devices.Get());
    // Observe only after fallback so a manual switch cannot trigger another redirect.
    if (attempt.direct && !RouteAttempt::canResume(endpoints)) return 3;
    if (!endpoints.sessionsComplete) {
        if (previousStatus != 4) std::printf("Audio endpoint sessions could not be verified (%08lx).\n",
                                            endpoints.scanError);
        previousStatus = 4;
        return direct("audio endpoint sessions could not be verified");
    }
    if (!routing.releaseIfDifferent(endpoints.sink)) return 3;
    if (endpoints.output.empty() || endpoints.sink.empty()) return direct("no verified silent output");
    if (endpoints.otherProcess || !endpoints.targetProcess) {
        if (attempt.requestedAt && GetTickCount64() - attempt.requestedAt >= 5000)
            return direct("Spotify did not move to the isolated output");
        if (endpoints.otherProcess && !endpoints.targetProcess && !attempt.requestedAt) {
            if (attempt.testedSink != endpoints.sink) {
                attempt.testedSink = endpoints.sink;
                ComPtr<IAudioClient> capture;
                attempt.sinkCaptures = SUCCEEDED(openProcessCapture(GetCurrentProcessId(), capture)) &&
                    checkMutedCapture(capture.Get(), devices.Get(), endpoints.sink.c_str());
            }
            if (!attempt.sinkCaptures) return direct("the isolated output did not preserve audio capture");
            const auto confirmed = routing.inspect(*devices.Get());
            if (confirmed.sessionsComplete && confirmed.sink == endpoints.sink &&
                confirmed.otherProcess == endpoints.otherProcess && !confirmed.targetProcess &&
                waitPlayback(game, stop, 0) == WAIT_TIMEOUT) {
                if (!routing.redirect(endpoints.otherProcess, endpoints.sink))
                    return direct("Windows declined the per-app output change");
                attempt.requestedAt = GetTickCount64();
            }
        } else if (endpoints.otherProcess && endpoints.targetProcess && !attempt.requestedAt) {
            return direct("Spotify has audio sessions on multiple outputs");
        }
        if (previousStatus != 2)
            std::printf("Waiting for an exclusive Spotify session on the silent endpoint.\n");
        previousStatus = 2;
        return 3;
    }
    const DWORD spotify = endpoints.targetProcess;
    if (attempt.direct) std::printf("Spatial Spotify playback: isolated session detected again.\n");
    attempt.direct = false;
    attempt.requestedAt = 0;
    previousStatus = 0;
    InterlockedExchange(&spatial->transport, static_cast<LONG>(SpotifyTransport::Spatial));
    logMixFormat(*devices.Get(), endpoints.output, "output");
    logMixFormat(*devices.Get(), endpoints.sink, "alternate");
    ComPtr<IXAudio2> audio;
    IXAudio2MasteringVoice* master = nullptr;
    HRESULT status = XAudio2Create(&audio);
    if (SUCCEEDED(status)) status = audio->CreateMasteringVoice(&master, 2, 44100, 0, endpoints.output.c_str());
    if (FAILED(status)) {
        std::printf("Could not open the main Windows output for XAudio2 (%08lx).\n", status);
        return direct("the main output rejected spatial playback");
    }
    WAVEFORMATEX format{WAVE_FORMAT_PCM, 2, 44100, 176400, 4, 16, 0};
    IXAudio2SourceVoice* source = nullptr;
    status = audio->CreateSourceVoice(&source, &format);
    unsigned captured = 0, submitted = 0;
    double energy = 0;
    if (SUCCEEDED(status)) {
        ComPtr<IAudioClient> capture;
        status = openProcessCapture(spotify, capture);
        ComPtr<IAudioCaptureClient> reader;
        if (SUCCEEDED(status)) status = capture->Initialize(AUDCLNT_SHAREMODE_SHARED,
            AUDCLNT_STREAMFLAGS_LOOPBACK, 2000000, 0, &format, nullptr);
        if (SUCCEEDED(status)) status = capture->GetService(IID_PPV_ARGS(&reader));
        if (SUCCEEDED(status)) {
            UINT32 bufferFrames = 0;
            REFERENCE_TIME devicePeriod = 0, minimumPeriod = 0;
            const auto bufferResult = capture->GetBufferSize(&bufferFrames);
            const auto periodResult = capture->GetDevicePeriod(&devicePeriod, &minimumPeriod);
            std::printf("[diag] capture_pcm hz=%lu channels=%u bits=%u master_input_hz=44100 "
                "captureBufferFrames=%u bufferHr=%08lx period100ns=%lld periodHr=%08lx "
                "renderQueueLimit=16 renderSlotFrames=8192\n", format.nSamplesPerSec, format.nChannels,
                format.wBitsPerSample, bufferFrames, bufferResult, devicePeriod, periodResult);
            status = capture->Start();
        }
        if (SUCCEEDED(status)) status = source->Start();
        if (SUCCEEDED(status)) std::printf("Spatial Spotify active: verified alternate source and main Windows output.\n");
        std::array<std::array<short, 16384>, 17> buffers{};
        spotify_radio::StereoGain previous{};
        auto settings = spotify_radio::SpatialSettings::load();
        settings.targetRms = settings.spotifyTargetRms;
        spotify_radio::SpatialProcessor processor(settings, settings.spotifyGainDb, spotify_radio::spotifyLeveling);
        bool receiverMuted = false;
        AudioDiagnostics diagnostics;
        const HANDLE spotifyProcess = OpenProcess(SYNCHRONIZE, FALSE, spotify);
        const HANDLE stopRouteCheck = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        std::atomic<bool> routeValid{true};
        std::atomic<UINT64> lastRouteUs{0};
        std::thread routeCheck;
        if (SUCCEEDED(status) && stopRouteCheck) {
            try {
                routeCheck = std::thread([&] {
                    if (FAILED(RoInitialize(RO_INIT_MULTITHREADED))) {
                        routeValid.store(false, std::memory_order_release);
                        return;
                    }
                    {
                        ComPtr<IMMDeviceEnumerator> routeDevices;
                        if (FAILED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_INPROC_SERVER,
                                                   IID_PPV_ARGS(&routeDevices)))) {
                            routeValid.store(false, std::memory_order_release);
                        } else {
                            ULONGLONG inactiveSince = 0;
                            do {
                                const auto start = AudioDiagnostics::now();
                                const auto current = routing.inspect(*routeDevices.Get());
                                const auto elapsed = diagnostics.micros(AudioDiagnostics::now() - start);
                                lastRouteUs.store(elapsed, std::memory_order_relaxed);
                                const bool spotifyIdle = !current.targetProcess && !current.otherProcess;
                                const auto now = GetTickCount64();
                                if (!spotifyIdle) inactiveSince = 0;
                                else if (!inactiveSince) inactiveSince = now;
                                const bool idleGrace = spotifyIdle && now - inactiveSince < 1500;
                                const bool sameRoute = current.sink == endpoints.sink && current.targetProcess == spotify;
                                if (!current.sessionsComplete || current.output != endpoints.output ||
                                    current.otherProcess || (!sameRoute && !idleGrace)) {
                                    routeValid.store(false, std::memory_order_release);
                                    std::printf("[diag] route_abort scanComplete=%d scanHr=%08lx sinkChanged=%d outputChanged=%d "
                                        "spotifyMissing=%d spotifyChanged=%d otherSpotify=%d scanUs=%llu\n",
                                        current.sessionsComplete, current.scanError, current.sink != endpoints.sink,
                                        current.output != endpoints.output, !current.targetProcess,
                                        current.targetProcess && current.targetProcess != spotify, !!current.otherProcess, elapsed);
                                    break;
                                }
                            } while (WaitForSingleObject(stopRouteCheck, 150) == WAIT_TIMEOUT);
                        }
                    }
                    RoUninitialize();
                });
            } catch (...) {
                status = E_FAIL;
            }
        } else if (SUCCEEDED(status)) {
            status = HRESULT_FROM_WIN32(GetLastError());
        }
        DWORD taskIndex = 0;
        HANDLE audioTask = AvSetMmThreadCharacteristicsW(L"Audio", &taskIndex);
        std::printf("[diag] mmcss=%d prebufferMs=80\n", audioTask != nullptr);
        for (unsigned step = 0; SUCCEEDED(status) &&
             (game ? waitPlayback(game, stop, 0) == WAIT_TIMEOUT : step < 650); ++step) {
            diagnostics.beginLoop(spatial);
            const auto scanUs = lastRouteUs.exchange(0, std::memory_order_relaxed);
            diagnostics.count.maxRouteUs = (std::max)(diagnostics.count.maxRouteUs, scanUs);
            diagnostics.report();
            const bool powerOff = spatial &&
                ((InterlockedCompareExchange(&spatial->mode, 0, 0) & receiverOffMode) != 0 ||
                 InterlockedCompareExchange(&spatial->pauseStatus, 0, 0) == 2);
            if (powerOff != receiverMuted) {
                source->SetVolume(powerOff ? 0.0f : 1.0f);
                receiverMuted = powerOff;
            }
            if (spotifyProcess && WaitForSingleObject(spotifyProcess, 0) != WAIT_TIMEOUT) {
                std::printf("[diag] Spotify process exited; capture will be reopened.\n");
                break;
            }
            if (!routeValid.load(std::memory_order_acquire)) {
                status = E_ABORT;
                break;
            }
            UINT32 frames = 0;
            HRESULT nextPacket = S_OK;
            while (SUCCEEDED(nextPacket = reader->GetNextPacketSize(&frames)) && frames) {
                BYTE* data = nullptr;
                DWORD flags = 0;
                UINT64 position = 0;
                status = reader->GetBuffer(&data, &frames, &flags, &position, nullptr);
                if (FAILED(status)) {
                    ++diagnostics.count.captureErrors;
                    std::printf("[diag] WASAPI GetBuffer failed hr=%08lx\n", status);
                    break;
                }
                diagnostics.packet(position, frames, flags);
                ++captured;
                XAUDIO2_VOICE_STATE voice{};
                source->GetState(&voice, XAUDIO2_VOICE_NOSAMPLESPLAYED);
                auto& pcm = buffers[submitted % buffers.size()];
                if (voice.BuffersQueued < buffers.size() - 1 && frames <= pcm.size()/2) {
                    auto gain = spatial ? currentSpatial(*spatial) : spotify_radio::spatialGain(
                        {step < 325 ? -5.0f : 5.0f, 2, 0}, {}, {}, {1,0,0}, false, true);
                    if (controls) {
                        const auto volume = readControl(controls->paused) ? 0.0f
                            : std::clamp(readControl(controls->volume), 0L, 100L) / 100.0f;
                        gain.left *= volume;
                        gain.right *= volume;
                    }
                    const bool silent = !data || (flags & AUDCLNT_BUFFERFLAGS_SILENT);
                    const auto* input = reinterpret_cast<const short*>(data);
                    if (spatial) {
                        spotify_radio::SignalLevel inputLevel;
                        if (!processor.render(silent ? nullptr : input, pcm.data(), frames, gain,
                                              InterlockedCompareExchange(&spatial->mode, 0, 0), &inputLevel)) {
                            ++diagnostics.count.quiet;
                            if (FAILED(reader->ReleaseBuffer(frames))) ++diagnostics.count.captureErrors;
                            continue;
                        }
                        diagnostics.sampled(inputLevel);
                    } else for (UINT32 frame = 0; frame < frames; ++frame) {
                        const float mono = silent ? 0.0f : (float(input[2*frame]) + input[2*frame+1]) * 0.5f;
                        energy += mono * mono;
                        const float mix = float(frame + 1) / frames;
                        const float left = previous.left + (gain.left - previous.left) * mix;
                        const float right = previous.right + (gain.right - previous.right) * mix;
                        pcm[2*frame] = static_cast<short>(mono * left * 0.15f);
                        pcm[2*frame+1] = static_cast<short>(mono * right * 0.15f);
                    }
                    previous = gain;
                    XAUDIO2_BUFFER buffer{};
                    buffer.AudioBytes = frames * 4;
                    buffer.pAudioData = reinterpret_cast<const BYTE*>(pcm.data());
                    diagnostics.queued(voice.BuffersQueued, powerOff);
                    // Restore 80 ms of lead after starvation without delaying the capture thread.
                    if (!voice.BuffersQueued && !powerOff) {
                        static const short lead[3528 * 2]{};
                        XAUDIO2_BUFFER pad{};
                        pad.AudioBytes = sizeof(lead);
                        pad.pAudioData = reinterpret_cast<const BYTE*>(lead);
                        if (FAILED(source->SubmitSourceBuffer(&pad))) ++diagnostics.count.submitErrors;
                    }
                    if (SUCCEEDED(source->SubmitSourceBuffer(&buffer))) {
                        ++submitted;
                        diagnostics.accepted();
                    } else {
                        ++diagnostics.count.submitErrors;
                        diagnostics.count.droppedFrames += frames;
                    }
                } else {
                    diagnostics.queued(voice.BuffersQueued, powerOff);
                    if (voice.BuffersQueued >= buffers.size() - 1) ++diagnostics.count.queueFull;
                    else ++diagnostics.count.oversized;
                    diagnostics.count.droppedFrames += frames;
                }
                if (FAILED(reader->ReleaseBuffer(frames))) ++diagnostics.count.captureErrors;
            }
            if (FAILED(nextPacket)) ++diagnostics.count.captureErrors;
            Sleep(5);
        }
        if (audioTask) AvRevertMmThreadCharacteristics(audioTask);
        if (stopRouteCheck) SetEvent(stopRouteCheck);
        if (spotifyProcess) CloseHandle(spotifyProcess);
        if (capture) capture->Stop();
        source->DestroyVoice();
        if (routeCheck.joinable()) routeCheck.join();
        if (stopRouteCheck) CloseHandle(stopRouteCheck);
        diagnostics.report(true);
    }
    master->DestroyVoice();
    std::printf("Spotify WASAPI -> XAudio2: hr=%08lx capture=%u output=%u energy=%.0f\n",
                status, captured, submitted, energy);
    if (FAILED(status) && status != E_ABORT && waitPlayback(game, stop, 0) == WAIT_TIMEOUT)
        return direct("the spatial audio stream failed");
    return SUCCEEDED(status) && submitted && (spatial || energy > 0) ? 0 : 5;
}

bool checkSpatialProcessor() {
    using namespace spotify_radio;
    const auto config = SpatialSettings::load();
    const auto left = spatialGain({-3, 0, 0}, {}, {}, {1, 0, 0}, false, true, config.range);
    const auto right = spatialGain({3, 0, 0}, {}, {}, {1, 0, 0}, false, true, config.range);
    const auto distant = spatialGain({config.range * 0.8f, 0, 0}, {}, {}, {1, 0, 0}, false, true, config.range);
    if (!(left.left > left.right && right.right > right.left && distant.right < right.right)) return false;
    if (spatialGain({config.range, 0, 0}, {}, {}, {1, 0, 0}, false, true, config.range).right != 0) return false;

    std::array<short, 882> input{}, output{};
    for (size_t i = 0; i < input.size(); i += 2) {
        input[i] = 32767;
        input[i + 1] = -32767;
    }
    auto stressSettings = config;
    stressSettings.interior = 2;
    stressSettings.radioVolume = 1;
    SpatialProcessor processor(stressSettings);
    if (processor.render(input.data(), output.data(), 441, {}, 1)) return false;
    if (!processor.render(input.data(), output.data(), 441, {1, 1}, 1) ||
        std::abs(output[0]) >= std::abs(output[880])) return false;
    for (int block = 0; block < 200; ++block) {
        if (!processor.render(input.data(), output.data(), 441, {1, 1}, 1)) return false;
        if (std::any_of(output.begin(), output.end(), [](short sample) { return std::abs(sample) > 30802; })) return false;
    }
    if (!(output[880] > 0 && output[881] < 0)) return false;
    bool faded = false;
    for (int block = 0; block < 360; ++block) {
        if (!processor.render(input.data(), output.data(), 441, {}, 0)) {
            faded = true;
            break;
        }
    }
    if (!faded) return false;

    auto quietSettings = config;
    quietSettings.targetRms = 0.126f;
    quietSettings.interior = 0.277f;
    quietSettings.radioVolume = 1.0f;
    SpatialProcessor normalized(quietSettings);
    quietSettings.targetRms = 0;
    SpatialProcessor unnormalized(quietSettings);
    input.fill(40);
    std::array<short, 882> rawOutput{};
    for (int sample = 0; sample < 120; ++sample) {
        normalized.render(input.data(), output.data(), 441, {1, 1}, 1);
        unnormalized.render(input.data(), rawOutput.data(), 441, {1, 1}, 1);
    }
    if (output.back() < 900 || rawOutput.back() > 12) return false;
    input.fill(1);
    normalized.render(input.data(), output.data(), 441, {1, 1}, 1);
    if (output.back() != 0) return false;
    input.fill(32767);
    normalized.render(input.data(), output.data(), 441, {1, 1}, 1);
    if (!std::all_of(output.begin(), output.end(), [](short value) { return std::abs(value) <= 30802; })) return false;

    SpatialSettings spotifySettings;
    spotifySettings.targetRms = spotifySettings.spotifyTargetRms;
    spotifySettings.interior = 0.277f;
    spotifySettings.radioVolume = 1.0f;
    SpatialProcessor spotify(spotifySettings, 0.0f, spotifyLeveling);
    const auto renderAtLevel = [&](int amplitude) {
        for (size_t frame = 0; frame < input.size() / 2; ++frame) {
            const auto sample = static_cast<short>(std::lround(amplitude * std::sin(frame * 6.283185307179586 / 49)));
            input[2 * frame] = input[2 * frame + 1] = sample;
        }
        for (int block = 0; block < 900; ++block) spotify.render(input.data(), output.data(), 441, {1, 1}, 1);
        double energy = 0;
        for (const auto sample : output) energy += double(sample) * sample;
        return std::sqrt(energy / output.size()) / 32768.0;
    };
    const double full = renderAtLevel(24000);
    const double low = renderAtLevel(240);
    const double nearSilent = renderAtLevel(28);
    if (full <= 0 || std::abs(20 * std::log10(low / full)) > 0.5 ||
        std::abs(20 * std::log10(nearSilent / full)) > 0.5) return false;
    spotify.render(nullptr, output.data(), 441, {1, 1}, 1);
    return std::all_of(output.begin(), output.end(), [](short value) { return value == 0; });
}

struct HandleCloser {
    void operator()(void* handle) const { if (handle) CloseHandle(handle); }
};

int main(int argc, char** argv) {
    const auto directory = moduleDirectory();
    if (directory.empty()) return 1;
    DWORD pid = 0;
    const std::string_view sourceName = argc == 3 ? argv[2] : "";
    const auto selected = sourceName == "local" ? RadioSource::Local :
                          sourceName == "youtube" ? RadioSource::YouTube :
                          sourceName == "plex" ? RadioSource::Plex : RadioSource::Spotify;
    const bool local = selected != RadioSource::Spotify;
    if ((argc == 2 || local) && argv[1][0] >= '0' && argv[1][0] <= '9') {
        char* end = nullptr;
        const auto number = std::strtoul(argv[1], &end, 10);
        if (end && !*end && number && number != ULONG_MAX) pid = static_cast<DWORD>(number);
    }
    std::unique_ptr<void, HandleCloser> owner;
    std::unique_ptr<void, HandleCloser> handoff;
    if (pid && !local) {
        owner.reset(CreateMutexW(nullptr, FALSE, L"Local\\LarpSpotifyAudioRouteOwner"));
        handoff.reset(CreateEventW(nullptr, FALSE, FALSE, L"Local\\LarpSpotifyAudioRouteHandoff"));
        if (!owner || !handoff) return 3;
        DWORD acquired = WaitForSingleObject(owner.get(), 0);
        if (acquired == WAIT_TIMEOUT) {
            SetEvent(handoff.get());
            acquired = WaitForSingleObject(owner.get(), 4000);
        }
        if (acquired != WAIT_OBJECT_0 && acquired != WAIT_ABANDONED) return 3;
        ResetEvent(handoff.get());
    }
    const auto logPath = directory + L"SpotifySpatialAudio.log";
    FILE* output = _wfsopen(logPath.c_str(), L"w", _SH_DENYWR);
    if (!output) return 1;
    FILE* consolePlaceholder = nullptr;
    const int redirected = _wfreopen_s(&consolePlaceholder, L"NUL", L"w", stdout)
        ? -1 : _dup2(_fileno(output), _fileno(stdout));
    fclose(output);
    if (redirected != 0) return 1;
    setvbuf(stdout, nullptr, _IONBF, 0);
    if (argc == 2 && std::string_view(argv[1]) == "--self-test-spatial") {
        AudioRouting::Endpoints sample{};
        sample.sink = L"VAC";
        sample.output = L"Speakers";
        sample.sessionsComplete = true;
        sample.targetProcess = 42;
        if (!RouteAttempt::canResume(sample)) return 1;
        sample.otherProcess = 7;
        if (RouteAttempt::canResume(sample)) return 1;
        sample.otherProcess = 0;
        sample.sessionsComplete = false;
        if (RouteAttempt::canResume(sample)) return 1;
        if (AudioRouting::rolesToChange({L"VAC", L"vac"}, L"VAC") != 0 ||
            AudioRouting::rolesToChange({L"", L"VAC"}, L"VAC") != 1 ||
            AudioRouting::rolesToChange({L"VAC", L""}, L"VAC") != 2 ||
            AudioRouting::rolesToChange({L"", L"speakers"}, L"VAC") != 3) return 1;
        const bool verified = checkSpatialProcessor();
        std::printf("Spatial DSP: stereo, distance, peak limit, fade and Spotify leveling: %s\n", verified ? "PASS" : "FAIL");
        return verified ? 0 : 1;
    }
    if (FAILED(RoInitialize(RO_INIT_MULTITHREADED))) return 1;
    const auto ini = directory + L"SpotifyRadio.ini";
    if (argc == 2 && std::string_view(argv[1]) == "--probe-mixer") {
        ComPtr<IMMDeviceEnumerator> devices;
        ComPtr<IAudioClient> capture;
        if (SUCCEEDED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_INPROC_SERVER,
                                       IID_PPV_ARGS(&devices))) &&
            SUCCEEDED(openProcessCapture(GetCurrentProcessId(), capture))) checkMutedCapture(capture.Get(), devices.Get());
        capture.Reset();
        devices.Reset();
        RoUninitialize();
        return 0;
    }
    const auto option = argc == 2 ? std::string_view(argv[1]) : std::string_view{};
    if (option == "--probe-route" || option == "--list-endpoints" || option == "--confirm-silent-route") {
        int result = 1;
        {
            AudioRouting routing(ini.c_str(), false);
            ComPtr<IMMDeviceEnumerator> devices;
            if (SUCCEEDED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_INPROC_SERVER,
                                           IID_PPV_ARGS(&devices)))) {
                result = 0;
                if (option == "--list-endpoints") AudioRouting::listEndpoints(*devices.Get());
                else if (option == "--confirm-silent-route") {
                    result = routing.confirmAssignedRoute(*devices.Get(), ini.c_str()) ? 0 : 3;
                }
                else {
                    const auto endpoints = routing.inspect(*devices.Get());
                    std::printf("ManualRoute=%d Output=%d verifiedSilentEndpoint=%d SpotifyOnSink=%d otherSpotify=%d policyAvailable=%d renderDevices=%u sessionsComplete=%d scanError=%08lx\n",
                        !routing.autoRouting(), !endpoints.output.empty(), !endpoints.sink.empty(), endpoints.targetProcess != 0,
                        endpoints.otherProcess != 0, routing.activatePolicy(), endpoints.renderDevices, endpoints.sessionsComplete,
                        endpoints.scanError);
                }
            }
        }
        RoUninitialize();
        return result;
    }
    if (!pid) {
        RoUninitialize();
        return 2;
    }
    const HANDLE game = OpenProcess(SYNCHRONIZE, FALSE, pid);
    std::unique_ptr<void, HandleCloser> sourceStop(OpenEventW(SYNCHRONIZE, FALSE, sourceStopName(pid).c_str()));
    wchar_t name[70]{};
    swprintf_s(name, L"Local\\LarpSpotifySpatial-%lu", pid);
    const HANDLE mapping = OpenFileMappingW(FILE_MAP_WRITE, FALSE, name);
    auto* spatial = mapping ? static_cast<SpatialBridge*>(MapViewOfFile(mapping, FILE_MAP_WRITE, 0, 0,
                                                                         sizeof(SpatialBridge))) : nullptr;
    int result = (game && spatial) ? 0 : 3;
    if (game && spatial && local) {
        try {
            result = local_music::play(pid, game, sourceStop.get(), *spatial, directory, selected);
        } catch (const std::exception& error) {
            std::printf("Local Radio: playback could not continue (%s).\n", error.what());
            result = 5;
        }
    } else if (game && spatial) {
        AudioRouting routing(ini.c_str());
        PlaybackMapping controls(pid, false);
        wchar_t playback[16]{};
        GetPrivateProfileStringW(L"AudioRouting", L"Playback", L"Auto", playback, ARRAYSIZE(playback), ini.c_str());
        const bool preferDirect = _wcsicmp(playback, L"Direct") == 0;
        int previousStatus = 0;
        std::unique_ptr<void, HandleCloser> routeWake(OpenEventW(SYNCHRONIZE, FALSE, routeWakeName(pid).c_str()));
        RouteAttempt attempt;
        ULONGLONG fastUntil = GetTickCount64() + 2500;
        while (waitPlayback(game, sourceStop.get(), 0) == WAIT_TIMEOUT) {
            if (!attempt.direct && preferDirect && routing.restore()) {
                InterlockedExchange(&spatial->transport, static_cast<LONG>(SpotifyTransport::Direct));
                attempt.direct = true;
                std::printf("Direct Spotify playback: selected in Spotify Radio setup.\n");
            }
            if (!preferDirect)
                checkSpotifyRoute(routing, spatial, game, previousStatus, attempt, controls.get(), sourceStop.get());
            // Brief fast discovery after tuning. Keep idle scans and the capture loop unchanged.
            const auto now = GetTickCount64();
            const DWORD delay = !preferDirect && (now < fastUntil || attempt.requestedAt) ? 200 : 1500;
            if (preferDirect || !routeWake || !sourceStop) {
                if (waitPlayback(game, sourceStop.get(), delay) != WAIT_TIMEOUT) break;
            } else {
                HANDLE signals[]{game, sourceStop.get(), routeWake.get()};
                const DWORD wakeResult = WaitForMultipleObjects(3, signals, FALSE, delay);
                if (wakeResult == WAIT_OBJECT_0 + 2) fastUntil = GetTickCount64() + 2500;
                else if (wakeResult != WAIT_TIMEOUT) break;
            }
        }
        if (routing.hasPendingRestore()) {
            // Pause playback started by the station while the output is still isolated.
            const auto until = GetTickCount64() + 2700;
            while (InterlockedCompareExchange(&spatial->exitPausePending, 0, 0) &&
                   GetTickCount64() < until && WaitForSingleObject(handoff.get(), 25) == WAIT_TIMEOUT) {}
        }
        if (routing.hasPendingRestore() && !routing.restore()) {
            // The app may have closed before the game. Let a newer game helper take over the journal.
            while (WaitForSingleObject(handoff.get(), 2000) == WAIT_TIMEOUT && !routing.restore()) {}
        }
        if (!routing.hasPendingRestore())
            std::printf("Game host exited; no pending changes to Spotify's Windows audio assignment.\n");
    }
    if (spatial) UnmapViewOfFile(spatial);
    if (mapping) CloseHandle(mapping);
    if (game) CloseHandle(game);
    RoUninitialize();
    std::fclose(stdout);
    if (owner) ReleaseMutex(owner.get());
    return result;
}
