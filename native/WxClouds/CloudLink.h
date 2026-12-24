// What WxClouds.dll and its caller share, and the logic that needs no simulator. The caller creates the memory.
#pragma once
#include <cmath>
#include <cstdint>
#include <cstring>

namespace wx
{
    constexpr wchar_t MappingName[] = L"Local\\P3DLiveWeather.Clouds";
    constexpr uint32_t Magic = 0x43585750; // "PWXC"
    constexpr uint32_t Version = 1;
    constexpr int MaxLayers = 8;
    constexpr float MaxHeightM = 25000;

    enum Command : int32_t { Read = 0, Replace = 1, ReplaceAndReload = 2 };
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
    };

    struct Reply
    {
        int32_t result, enhancedAtmospherics, weatherMode, count;
        Layer layers[MaxLayers];
    };

    // The caller fills request, then raises requestId. The module fills reply, then sets doneId to match.
    struct Shared
    {
        uint32_t magic, version;
        volatile long requestId, doneId;
        Request request;
        Reply reply;
    };

    static_assert(sizeof(Layer) == 44 && sizeof(Shared) == 16 + 16 + 8 * 44 + 16 + 8 * 44, "The layout is shared with other languages.");

    inline bool InRange(int32_t value, int32_t low, int32_t high) { return value >= low && value <= high; }
    inline bool IsHeight(float value) { return std::isfinite(value) && value >= -1000 && value <= MaxHeightM; }

    inline bool IsValid(const Layer& l)
    {
        return InRange(l.type, 1, 4) && InRange(l.cover, 1, 8) && InRange(l.top, 0, 2) && InRange(l.turbulence, 0, 4)
            && InRange(l.precipType, 0, 2) && InRange(l.precipRate, 0, 4) && InRange(l.icing, 0, 4)
            && IsHeight(l.baseM) && IsHeight(l.topsM) && IsHeight(l.precipBaseM)
            && l.topsM > l.baseM && std::isfinite(l.deviationM) && l.deviationM >= 0 && l.deviationM <= 3000;
    }

    inline bool IsValid(const Request& r)
    {
        if (!InRange(r.command, Read, ReplaceAndReload) || !InRange(r.count, 0, MaxLayers) || std::memchr(r.station, 0, sizeof r.station) == nullptr || r.station[0] == 0)
        {
            return false;
        }

        for (auto i = 0; i < r.count; i++)
        {
            if (!IsValid(r.layers[i])) { return false; }
        }

        return true;
    }

    // Station has Clear(), Add(layer), Count() and Get(index, layer), each but Count returning false if refused.
    template <typename Station>
    int32_t Run(const Request& request, Station& station, Reply& reply)
    {
        auto accepted = true;
        if (request.command != Read)
        {
            accepted = station.Clear();
            for (auto i = 0; accepted && i < request.count; i++) { accepted = station.Add(request.layers[i]); }
        }

        const auto count = station.Count();
        reply.count = count < 0 ? 0 : count > MaxLayers ? MaxLayers : count;
        for (auto i = 0; i < reply.count; i++)
        {
            if (!station.Get(i, reply.layers[i])) { accepted = false; }
        }

        return accepted ? Ok : SimRefused;
    }
}
