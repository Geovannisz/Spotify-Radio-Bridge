#pragma once
#include <algorithm>
#include <cmath>
#include <cstring>
#include "../spatial-radio/VehiclePosition.h"

namespace world_radio {
using vehicle_position::call;
using vehicle_position::CameraFrame;
using vehicle_position::Entity;
using vehicle_position::Vector;
using spotify_radio::StereoGain;

// ENTITY, ITEMSETS, MISC and AUDIO handlers in the local Xbox Series 1.0.2.1 profile.
inline constexpr uint64_t getNearbyEntities = 0xF9ACE1E1A64A83B4ull;
inline constexpr uint64_t createItemset = 0xCCDFF9A55E50E9F7ull;
inline constexpr uint64_t destroyItemset = 0xEFAB646D8ED43960ull;
inline constexpr uint64_t getIndexedItem = 0xF05489EDD8A5D1D3ull;
inline constexpr uint64_t getEntityFromItem = 0x2B1050F111FB3F50ull;
inline constexpr uint64_t getEntityRadioStation = 0x383462BD52AD0E50ull;
inline constexpr uint64_t getEntityRadioOn = 0x2D6C7D8A73506B74ull;
inline constexpr uint64_t getEntityRadioLoudness = 0x93D7D93C96518E53ull;
inline constexpr uint64_t getEntityType = 0x5B994B1F68096953ull;
inline constexpr uint64_t objectsOnly = 3;
inline constexpr int objectType = 3;
inline constexpr int itemsetCapacity = 256;

template<class Match>
bool available(uintptr_t base, Match match) {
    for (const auto id : {getNearbyEntities, createItemset, destroyItemset, getIndexedItem,
                          getEntityFromItem, getEntityRadioStation, getEntityRadioOn, getEntityType}) {
        if (!nativeExists(id)) return false;
    }
    constexpr uint8_t nearby[]{0xc5,0xf8,0x10,0x00,0x44,0x8b,0x48,0x20,0x44,0x8b,0x40,0x18,0xc5,0xf8,0x29,0x01};
    constexpr uint8_t create[]{0x48,0x8b,0x06,0x83,0x38,0x00,0x0f,0x95,0xc1,0xe8,0x24,0x80,0xeb,0xfc};
    constexpr uint8_t destroy[]{0x48,0x8b,0x06,0x8b,0x08,0xe8,0x38,0x12,0xbd,0xfc};
    constexpr uint8_t item[]{0x48,0x8b,0x06,0x8b,0x08,0x8b,0x50,0x08,0xe8,0x45,0xb7,0xbd,0xfc};
    constexpr uint8_t entity[]{0x48,0x8b,0x06,0x48,0x8d,0x5c,0x24,0x20,0x48,0x89,0xd9,0x8b,0x10};
    constexpr uint8_t radioOn[]{0x48,0x8d,0x4c,0x24,0x20,0xc5,0xf8,0x10,0x00,0x83,0x78,0x10,0x00,0x0f,0x95,0xc2};
    constexpr uint8_t station[]{0x48,0x8d,0x5c,0x24,0x2c,0x48,0x8d,0x54,0x24,0x30,0x48,0x89,0xd9};
    return match(base + 0x3c096db, nearby) && match(base + 0x3e838ae, create) &&
           match(base + 0x3e83b1e, destroy) && match(base + 0x3e85c3e, item) &&
           match(base + 0x3e8549f, entity) && match(base + 0x4bf4011, radioOn) &&
           match(base + 0x4bf40f2, station);
}

inline bool tuned(const Entity& entity, uint32_t station) {
    return entity && call<uint32_t>(getEntityRadioStation, entity.a, entity.b) == station;
}

inline bool powered(const Entity& entity) {
    // True asks for the power state even when the station has no stock audio tracks.
    return (call<uint32_t>(getEntityRadioOn, entity.a, entity.b, 1ull) & 1) != 0;
}

template<class Match>
bool volumeAvailable(uintptr_t base, Match match) {
    constexpr uint8_t output[]{0x48,0xc7,0x00,0x00,0x00,0x00,0x00,0x48,0x8b,0x46,0x08,0xc5,0xfa,0x11,0x00};
    return nativeExists(getEntityRadioLoudness) && match(base + 0x4bf409a, output);
}

inline float volume(const Entity& entity) {
    const float value = call<float>(getEntityRadioLoudness, entity.a, entity.b);
    return std::isfinite(value) ? std::clamp(value, 0.0f, 1.0f) : 1.0f;
}

class Itemset {
public:
    Itemset() : id(call<int32_t>(createItemset, 1ull)) {}
    ~Itemset() {
        if (valid()) call<uint32_t>(destroyItemset, static_cast<uint32_t>(id));
    }
    Itemset(const Itemset&) = delete;
    Itemset& operator=(const Itemset&) = delete;
    bool valid() const { return id != 0 && id != -1; }

    int findObjects(Vector center, float radius) const {
        center.padding = 0;
        uint64_t cells[2]{};
        uint32_t radiusBits = 0;
        std::memcpy(cells, &center, sizeof(cells));
        std::memcpy(&radiusBits, &radius, sizeof(radiusBits));
        return std::clamp(call<int32_t>(getNearbyEntities, cells[0], cells[1],
                                      radiusBits, static_cast<uint32_t>(id), objectsOnly), 0, itemsetCapacity);
    }

    Entity entityAt(int index) const {
        const auto item = call<uint32_t>(getIndexedItem, static_cast<uint32_t>(index), static_cast<uint32_t>(id));
        return item ? call<Entity>(getEntityFromItem, item) : Entity{};
    }
private:
    int32_t id;
};

class Receiver {
public:
    template<class ReadCamera, class ReadVolume>
    StereoGain update(Entity player, Entity carried, uint32_t station, float range,
                      ReadCamera readCamera, ReadVolume readVolume) {
        const auto listener = call<Vector>(vehicle_position::coords, player.a, player.b, 1ull);
        auto gain = output(radio, carried, listener, station, range, readCamera);
        const auto now = GetTickCount64();
        if (gain.left <= 0 && gain.right <= 0 && now >= nextScan) {
            nextScan = now + 750;
            radio = find(carried, listener, station, range);
            gain = output(radio, carried, listener, station, range, readCamera);
        }
        if (gain.left <= 0 && gain.right <= 0) return {};
        const float level = readVolume(radio);
        return {gain.left * level, gain.right * level};
    }

private:
    static Entity find(Entity carried, Vector listener, uint32_t station, float range) {
        Itemset nearby;
        if (!nearby.valid()) return {};
        // A small discovery radius keeps the object list below its game-side cap in dense interiors.
        float nearest = (std::min)(range, 5.0f);
        Entity radio{};
        const int count = nearby.findObjects(listener, nearest);
        for (int index = 0; index < count; ++index) {
            const auto candidate = nearby.entityAt(index);
            if (candidate == carried || !tuned(candidate, station) || !powered(candidate)) continue;
            const auto position = call<Vector>(vehicle_position::coords, candidate.a, candidate.b, 1ull);
            const auto distance = std::hypot(position.x - listener.x, position.y - listener.y, position.z - listener.z);
            if (distance < nearest) {
                nearest = distance;
                radio = candidate;
            }
        }
        return radio;
    }

    template<class ReadCamera>
    static StereoGain output(Entity candidate, Entity carried, Vector listener, uint32_t station, float range,
                             ReadCamera readCamera) {
        if (!candidate || candidate == carried ||
            !(call<uint32_t>(vehicle_position::exists, candidate.a, candidate.b) & 1) ||
            !tuned(candidate, station) || !powered(candidate)) return {};
        const auto position = call<Vector>(vehicle_position::coords, candidate.a, candidate.b, 1ull).xyz();
        const CameraFrame camera = readCamera();
        return spotify_radio::spatialGain(position, listener.xyz(), camera.position.xyz(), camera.right.xyz(),
                                          false, true, range);
    }

    Entity radio{};
    ULONGLONG nextScan = 0;
};
}
