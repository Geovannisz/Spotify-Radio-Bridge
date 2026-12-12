#pragma once
#include <algorithm>
#include <charconv>
#include <cmath>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <string>
#include <string_view>

namespace replay_gain {
inline uint32_t number(std::string_view bytes, bool little, unsigned bits = 8) {
    uint32_t value = 0;
    for (size_t i = 0; i < bytes.size(); ++i) {
        const auto byte = static_cast<uint8_t>(bytes[little ? bytes.size() - i - 1 : i]);
        value = (value << bits) | (byte & ((1u << bits) - 1));
    }
    return value;
}

inline float multiplier(std::string_view key, std::string_view value) {
    constexpr std::string_view expected = "REPLAYGAIN_TRACK_GAIN";
    if (key.size() != expected.size()) return 0;
    for (size_t i = 0; i < key.size(); ++i) {
        const char ch = key[i];
        if ((ch >= 'a' && ch <= 'z' ? ch - ('a' - 'A') : ch) != expected[i]) return 0;
    }
    const auto start = value.find_first_not_of(" \t+");
    if (start == std::string_view::npos) return 0;
    value.remove_prefix(start);
    float db = 0.0f;
    const auto reading = std::from_chars(value.data(), value.data() + value.size(), db);
    if (reading.ec != std::errc{} || !std::isfinite(db)) return 0;
    const std::string_view units(reading.ptr, value.data() + value.size() - reading.ptr);
    const auto unit = units.find_first_not_of(" \t");
    if (unit != std::string_view::npos && units.substr(unit) != "dB" && units.substr(unit) != "db") return 0;
    return std::pow(10.0f, std::clamp(db, -24.0f, 18.0f) / 20.0f);
}

inline float vorbis(std::string_view data) {
    const auto vendor = data.size() < 4 ? UINT32_MAX : number(data.substr(0,4),true);
    if (vendor > data.size() || data.size()-vendor < 8) return 0;
    data.remove_prefix(4 + vendor);
    const auto count = number(data.substr(0,4),true);
    data.remove_prefix(4);
    for (uint32_t i = 0; i < count && data.size() >= 4; ++i) {
        const auto size = number(data.substr(0,4),true);
        data.remove_prefix(4);
        if (size > data.size()) break;
        const auto field = data.substr(0,size);
        const auto split = field.find('=');
        if (split != std::string_view::npos)
            if (const auto value = multiplier(field.substr(0,split),field.substr(split+1))) return value;
        data.remove_prefix(size);
    }
    return 0;
}

inline float id3(std::string_view data, bool versionFour) {
    while (data.size() >= 10) {
        const auto name = data.substr(0,4);
        const auto size = number(data.substr(4,4),false,versionFour ? 7 : 8);
        const bool plain = data[9] == 0;
        data.remove_prefix(10);
        if (!size || size > data.size()) break;
        const auto field = data.substr(0,size);
        if (name == "TXXX" && size > 2 && plain && (field[0] == 0 || field[0] == 3)) {
            const auto split = field.find('\0',1);
            if (split != std::string_view::npos) {
                auto value = field.substr(split+1);
                const auto end = value.find('\0');
                if (end != std::string_view::npos) value = value.substr(0,end);
                if (const auto gain = multiplier(field.substr(1,split-1),value)) return gain;
            }
        }
        data.remove_prefix(size);
    }
    return 0;
}

inline float read(const std::filesystem::path& path) {
    std::ifstream file(path,std::ios::binary);
    char magic[4]{};
    constexpr uint32_t limit = 1024 * 1024;
    if (!file.read(magic,sizeof(magic))) return 0;
    if (std::string_view(magic,4) == "fLaC") {
        uint32_t remaining = limit;
        char header[4]{};
        while (remaining >= sizeof(header) && file.read(header,sizeof(header))) {
            remaining -= sizeof(header);
            const auto size = number(std::string_view(header+1,3),false);
            if (size > remaining) break;
            if ((header[0]&0x7f)==4) {
                std::string data(size,'\0');
                if (file.read(data.data(),size)) return vorbis(data);
                break;
            }
            if (header[0]&0x80) break;
            file.seekg(size,std::ios::cur);
            remaining -= size;
        }
    } else if (std::string_view(magic,3)=="ID3" && (magic[3]==3 || magic[3]==4)) {
        char header[6]{};
        if (!file.read(header,sizeof(header)) || (header[1]&0xc0)) return 0;
        const auto size=number(std::string_view(header+2,4),false,7);
        if (size > limit) return 0;
        std::string data(size,'\0');
        if (file.read(data.data(),size)) return id3(data,magic[3]==4);
    }
    return 0;
}
}
