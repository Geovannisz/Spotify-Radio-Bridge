#pragma once
#include "SpatialMix.h"
#include "SpatialSettings.h"

namespace spotify_radio {
inline constexpr float minimumSignalRms = 8.0f / 32768.0f;
inline constexpr float lowSignalRms = 0.01f;

inline float decibels(float amplitude) {
    return 20.0f * std::log10((std::max)(amplitude, 0.000001f));
}

struct SignalLevel {
    float peak = 0;
    double energy = 0;
    unsigned samples = 0;

    float rms() const { return samples ? static_cast<float>(std::sqrt(energy / samples)) : 0; }
};

struct Leveling {
    float minimumSignal = minimumSignalRms;
    float minimumGain = 0.55f;
    float maximumGain = 96.0f;
    float quietResponse = 4.0f;
};

inline constexpr Leveling spotifyLeveling{3.0f / 32768.0f, 0.10f, 512.0f, 0.60f};

class SpatialProcessor {
public:
    explicit SpatialProcessor(SpatialSettings config, float gainDb = 0.0f, Leveling limits = {}) : settings(config),
        leveling(limits),
        sourceGain(std::pow(10.0f, gainDb / 20.0f)),
        lowPass(1.0f - std::exp(-6.2831853f * settings.cutoff / 44100.0f)) {}

    bool render(const short* input, short* output, unsigned frames, StereoGain gain, LONG mode, SignalLevel* level = nullptr,
                float trackGain = 0.0f) {
        if (!frames) return false;
        const float volume = ((mode & 1) ? settings.interior : settings.exterior) * settings.radioVolume;
        const float duck = (mode & 4) ? settings.cinematic : ((mode & 2) ? settings.dialogue : 1.0f);
        gain = {gain.left * volume * duck, gain.right * volume * duck};
        if (quiet(gain) && quiet(previous)) {
            filtered = 0;
            return false;
        }

        float peak = 0;
        double energy = 0;
        if (input) {
            for (unsigned i = 0; i < 2 * frames; ++i) {
                const float sample = input[i] / 32768.0f;
                peak = (std::max)(peak, std::abs(sample));
                energy += sample * sample;
            }
        }
        if (level) *level = {peak, energy, 2 * frames};
        const float seconds = frames / 44100.0f;
        const float blockPower = static_cast<float>(energy / (2 * frames));
        float norm = trackGain > 0 ? trackGain : 1.0f;
        if (trackGain <= 0 && settings.targetRms > 0 && blockPower >= leveling.minimumSignal * leveling.minimumSignal) {
            if (power <= 0) power = blockPower;
            const float response = blockPower > power ? 0.15f : leveling.quietResponse;
            power += (1.0f - std::exp(-seconds / response)) * (blockPower - power);
            // Bound attenuation as well as boost. The peak limiter below still applies to each block.
            norm = std::clamp(settings.targetRms / std::sqrt(power), leveling.minimumGain, leveling.maximumGain);
        }
        norm *= sourceGain;
        const float blend = 1.0f - std::exp(-seconds * 1000.0f / settings.fadeMs);
        const StereoGain next{previous.left + (gain.left - previous.left) * blend,
                              previous.right + (gain.right - previous.right) * blend};
        const float nextCabin = cabin + (((mode & 1) ? 1.0f : 0.0f) - cabin) * blend;
        // A convex mix of the channels and the low-pass state stays below this bound.
        const float gainPeak = (std::max)({previous.left, previous.right, next.left, next.right});
        const float mixedPeak = (std::max)(peak, std::abs(filtered));
        const float scale = mixedPeak * gainPeak * norm > 0.94f
            ? 0.94f / (mixedPeak * gainPeak) : norm;

        for (unsigned i = 0; i < frames; ++i) {
            const float left = input ? input[2*i] / 32768.0f : 0;
            const float right = input ? input[2*i+1] / 32768.0f : 0;
            const float mono = (left + right) * 0.5f;
            filtered += (mono - filtered) * lowPass;
            const float t = float(i+1) / frames;
            const float dry = cabin + (nextCabin - cabin) * t;
            output[2*i] = pcm((filtered + (left-filtered)*dry) *
                              (previous.left + (next.left-previous.left)*t) * scale);
            output[2*i+1] = pcm((filtered + (right-filtered)*dry) *
                                (previous.right + (next.right-previous.right)*t) * scale);
        }
        previous = next;
        cabin = nextCabin;
        return true;
    }

private:
    static short pcm(float value) { return static_cast<short>(std::clamp(value, -0.98f, 0.98f) * 32767); }
    static bool quiet(StereoGain gain) { return gain.left < 0.0001f && gain.right < 0.0001f; }
    SpatialSettings settings;
    Leveling leveling;
    float sourceGain, lowPass, filtered = 0, power = 0, cabin = 0;
    StereoGain previous{};
};
}
