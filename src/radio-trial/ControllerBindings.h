#pragma once
#include <windows.h>
#include <Xinput.h>
#include <array>
#include <cwchar>
#include <string>

#pragma comment(lib, "Xinput9_1_0.lib")

class ControllerBindings {
public:
    enum Action : size_t { Toggle, Next, Previous, Forward, Backward, Louder, Quieter, Info, Shuffle, Clock, Panel, Count };

    explicit ControllerBindings(const std::wstring& file) {
        enabled = GetPrivateProfileIntW(L"Controller", L"Enabled", 0, file.c_str()) == 1;
        const auto number = GetPrivateProfileIntW(L"Controller", L"Slot", 0, file.c_str());
        slot = number < XUSER_MAX_COUNT ? number : 0;
        first = read(file, L"Modifier1", L"LB");
        second = read(file, L"Modifier2", L"RB");
        constexpr const wchar_t* keys[]{L"PlayPause", L"Next", L"Previous", L"SeekForward", L"SeekBackward",
            L"VolumeUp", L"VolumeDown", L"NowPlaying", L"Shuffle", L"RadioClock", L"Panel"};
        constexpr const wchar_t* defaults[]{L"A", L"RIGHT", L"LEFT", L"OFF", L"OFF",
            L"UP", L"DOWN", L"X", L"Y", L"OFF", L"OFF"};
        for (size_t i = 0; i < Count; ++i) actions[i] = read(file, keys[i], defaults[i]);
    }

    WORD poll(bool focused) {
        XINPUT_STATE state{};
        const WORD previous = last;
        last = 0;
        if (!enabled || !focused || !first || !second || first == second ||
            XInputGetState(slot, &state) != ERROR_SUCCESS) return 0;
        const WORD modifiers = first | second;
        const WORD buttons = state.Gamepad.wButtons;
        // Require a fresh action press after the modifiers are held.
        last = buttons;
        if ((buttons & modifiers) != modifiers || (previous & modifiers) != modifiers) return 0;
        const WORD pressed = buttons & ~previous & ~modifiers;
        for (size_t i = 0; i < Count; ++i) {
            if (pressed & actions[i]) return static_cast<WORD>(1u << i);
        }
        return 0;
    }

private:
    static WORD read(const std::wstring& file, const wchar_t* key, const wchar_t* fallback) {
        wchar_t value[16]{};
        GetPrivateProfileStringW(L"Controller", key, fallback, value, ARRAYSIZE(value), file.c_str());
        struct Button { const wchar_t* name; WORD mask; };
        constexpr Button buttons[]{
            {L"A", XINPUT_GAMEPAD_A}, {L"B", XINPUT_GAMEPAD_B}, {L"X", XINPUT_GAMEPAD_X}, {L"Y", XINPUT_GAMEPAD_Y},
            {L"LB", XINPUT_GAMEPAD_LEFT_SHOULDER}, {L"RB", XINPUT_GAMEPAD_RIGHT_SHOULDER},
            {L"LS", XINPUT_GAMEPAD_LEFT_THUMB}, {L"RS", XINPUT_GAMEPAD_RIGHT_THUMB},
            {L"UP", XINPUT_GAMEPAD_DPAD_UP}, {L"DOWN", XINPUT_GAMEPAD_DPAD_DOWN},
            {L"LEFT", XINPUT_GAMEPAD_DPAD_LEFT}, {L"RIGHT", XINPUT_GAMEPAD_DPAD_RIGHT},
            {L"START", XINPUT_GAMEPAD_START}, {L"BACK", XINPUT_GAMEPAD_BACK},
        };
        for (const auto& button : buttons) {
            if (!_wcsicmp(value, button.name)) return button.mask;
        }
        return 0;
    }

    std::array<WORD, Count> actions{};
    DWORD slot = 0;
    WORD first = 0, second = 0, last = 0;
    bool enabled = false;
};
