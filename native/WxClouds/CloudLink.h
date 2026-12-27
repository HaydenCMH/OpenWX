// What WxClouds.dll and its caller share, and the logic that needs no simulator. The caller creates the memory.
#pragma once
#include <cmath>
#include <cstdint>
#include <cstring>

namespace wx
{
    constexpr wchar_t MappingName[] = L"Local\\P3DLiveWeather.Clouds.2"; // The number goes up when the layout changes.
    constexpr uint32_t Magic = 0x43585750; // "PWXC"
    constexpr int MaxLayers = 8;
    constexpr int MaxText = 2048;
    constexpr float MaxHeightM = 25000;

    // The caller fills request while Idle or Done and sets Asked. The module takes it by changing that to Serving,
    // fills reply and sets Done. A caller tired of waiting changes Asked back to Idle, so nothing old is served late.
    enum State : long { Idle = 0, Asked = 1, Serving = 2, Done = 3 };

    // Set gives a station all the weather in the text, but with these clouds instead of the text's.
    enum Command : int32_t { Read = 0, Set = 1 };
    enum Result : int32_t { Ok = 0, BadRequest = 1, NoStation = 2, SimRefused = 3, Faulted = 4 };

    // Heights are metres. The other numbers are the SDK's enumerations.
    struct Layer
    {
        int32_t type, cover, top, turbulence, precipType, precipRate, icing;
        float baseM, topsM, deviationM, precipBaseM;
    };

    struct Request
    {
        int32_t command;
        char station[8];
        int32_t count;
        Layer layers[MaxLayers];
        char text[MaxText];
    };

    struct Reply
    {
        int32_t result, enhancedAtmospherics, weatherMode, count;
        Layer layers[MaxLayers];
    };

    struct Shared
    {
        uint32_t magic;
        volatile long state;
        Request request;
        Reply reply;
    };

    static_assert(sizeof(Layer) == 44 && sizeof(Shared) == 8 + 16 + 8 * 44 + 2048 + 16 + 8 * 44, "The layout is shared with other languages.");

    inline bool InRange(int32_t value, int32_t low, int32_t high) { return value >= low && value <= high; }
    inline bool IsHeight(float value) { return std::isfinite(value) && value >= -1000 && value <= MaxHeightM; }

    inline bool IsValid(const Layer& l)
    {
        return InRange(l.type, 1, 4) && InRange(l.cover, 1, 8) && InRange(l.top, 0, 2) && InRange(l.turbulence, 0, 4)
            && InRange(l.precipType, 0, 2) && InRange(l.precipRate, 0, 4) && InRange(l.icing, 0, 4)
            && IsHeight(l.baseM) && IsHeight(l.topsM) && IsHeight(l.precipBaseM)
            && l.topsM > l.baseM && std::isfinite(l.deviationM) && l.deviationM >= 0 && l.deviationM <= 3000;
    }

    // Plain characters, and about this station.
    inline bool IsTextFor(const char (&text)[MaxText], const char* station)
    {
        const auto length = strnlen(text, MaxText);
        const auto idLength = std::strlen(station);
        if (length == MaxText || length <= idLength || std::strncmp(text, station, idLength) != 0 || text[idLength] != ' ') { return false; }
        for (size_t i = 0; i < length; i++)
        {
            if (text[i] < ' ' || text[i] > '~') { return false; }
        }

        return true;
    }

    inline bool IsValid(const Request& r)
    {
        if (!InRange(r.command, Read, Set) || !InRange(r.count, 0, MaxLayers) || std::memchr(r.station, 0, sizeof r.station) == nullptr || r.station[0] == 0)
        {
            return false;
        }

        for (auto i = 0; i < r.count; i++)
        {
            if (!IsValid(r.layers[i])) { return false; }
        }

        return r.command == Read || IsTextFor(r.text, r.station);
    }

    // Station has SetText(text), Clear(), Add(layer), Count() and Get(index, layer), each but Count returning false if refused.
    template <typename Station>
    int32_t Run(const Request& request, Station& station, Reply& reply)
    {
        auto accepted = true;
        if (request.command != Read)
        {
            accepted = station.SetText(request.text) && station.Clear();
            for (auto i = 0; accepted && i < request.count; i++) { accepted = station.Add(request.layers[i]); }
        }

        const auto count = station.Count();
        reply.count = count < 0 ? 0 : count > MaxLayers ? MaxLayers : count;
        for (auto i = 0; i < reply.count; i++)
        {
            if (!station.Get(i, reply.layers[i])) { accepted = false; }
        }

        return accepted && (request.command == Read || count == request.count) ? Ok : SimRefused;
    }
}
