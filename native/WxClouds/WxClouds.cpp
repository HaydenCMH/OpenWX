// A Prepar3D add-on that sets the weather of one station with cloud tops, which SimConnect cannot do.
// Text and clouds go in together, so that no frame shows the clouds the text would give.
// It runs inside the simulator, so it stays idle until asked, checks all it is given, and stops for good after any fault.
#include <windows.h>
#include <atlcomcli.h>
#include <initguid.h>
#include <Pdk.h>
#include <ICallback.h>
#include <IEventService.h>
#include <IWeatherSystem.h>
#include "CloudLink.h"

namespace
{
    class SimStation
    {
    public:
        SimStation(P3D::IWeatherSystemV500& weather, P3D::IWeatherStationV430& station) : weather(weather), station(station) {}

        bool SetText(const char* text)
        {
            wchar_t wide[wx::MaxText]{};
            for (auto i = 0; text[i] != 0; i++) { wide[i] = static_cast<wchar_t>(text[i]); }
            return SUCCEEDED(weather.SetMetarData(wide, 0));
        }

        bool Clear() { return SUCCEEDED(station.ClearAllCloudsAtTower()); }

        bool Add(const wx::Layer& l)
        {
            P3D::CloudLayer c{};
            c.eCloudType = static_cast<P3D::CLOUD_TYPE>(l.type);
            c.fCloudBase = l.baseM;
            c.fCloudTops = l.topsM;
            c.fCloudDeviation = l.deviationM;
            c.eCloudCover = static_cast<P3D::CLOUD_COVER>(l.cover);
            c.eCloudTop = static_cast<P3D::CLOUD_TOP>(l.top);
            c.eTurbulance = static_cast<P3D::TURBULANCE>(l.turbulence);
            c.ePrecipType = static_cast<P3D::PRECIPTYPE>(l.precipType);
            c.fPrecipBase = l.precipBaseM;
            c.ePrecipRate = static_cast<P3D::PRECIPRATE>(l.precipRate);
            c.eIcingRate = static_cast<P3D::ICINGRATE>(l.icing);
            return SUCCEEDED(station.AddNewCloudToTower(c));
        }

        int32_t Count() { return station.GetCloudLayerCount(); }

        bool Get(int32_t index, wx::Layer& l)
        {
            P3D::CloudLayer c{};
            if (FAILED(station.GetCloudAtIndex(static_cast<UINT>(index), c))) { return false; }
            l = { c.eCloudType, c.eCloudCover, c.eCloudTop, c.eTurbulance, c.ePrecipType, c.ePrecipRate, c.eIcingRate,
                  c.fCloudBase, c.fCloudTops, c.fCloudDeviation, c.fPrecipBase };
            return true;
        }

    private:
        P3D::IWeatherSystemV500& weather;
        P3D::IWeatherStationV430& station;
    };

    // Static storage, and never deleted: the simulator may still hold a reference when it unloads us.
    class FrameCallback final : public P3D::ICallbackV400
    {
    public:
        void Start(P3D::IPdk* pdk)
        {
            if (FAILED(pdk->QueryService(P3D::SID_WeatherSystem, P3D::IID_IWeatherSystemV500, reinterpret_cast<void**>(&weather)))
                || FAILED(pdk->QueryService(P3D::SID_EventService, P3D::IID_IEventServiceV400, reinterpret_cast<void**>(&events)))
                || FAILED(events->RegisterCallback(P3D::EVENTID_Frame, this)))
            {
                events.Release();
                weather.Release();
            }
        }

        void Stop()
        {
            if (events) { events->UnregisterCallback(P3D::EVENTID_Frame, this); }
            events.Release();
            weather.Release();
            if (shared) { UnmapViewOfFile(shared); shared = nullptr; }
            if (mapping) { CloseHandle(mapping); mapping = nullptr; }
        }

        void Invoke(P3D::IParameterListV400*) override
        {
            if (!faulted && !Guarded(this)) { faulted = true; }
        }

        STDMETHODIMP QueryInterface(REFIID id, void** result) override
        {
            if (!result) { return E_POINTER; }
            *result = id == IID_IUnknown || id == P3D::IID_ICallbackV400 ? this : nullptr;
            return *result ? S_OK : E_NOINTERFACE;
        }

        STDMETHODIMP_(ULONG) AddRef() override { return 2; }
        STDMETHODIMP_(ULONG) Release() override { return 1; }

    private:
        // Apart from Frame, because a function with __try cannot hold objects that clean up after themselves.
        static bool Guarded(FrameCallback* self)
        {
            __try
            {
                self->Frame();
                return true;
            }
            __except (EXCEPTION_EXECUTE_HANDLER)
            {
                return false;
            }
        }

        void Frame()
        {
            if (!shared && !Attach()) { return; }

            if (InterlockedCompareExchange(&shared->state, wx::Serving, wx::Asked) != wx::Asked) { return; }

            // Copied, so that nothing can change it after the checks.
            request = shared->request;
            wx::Reply reply{};
            reply.result = wx::IsValid(request) ? Serve(reply) : wx::BadRequest;
            shared->reply = reply;
            InterlockedExchange(&shared->state, wx::Done);
        }

        bool Attach()
        {
            // Look about once a second at most, as there is usually nobody to serve.
            const auto now = GetTickCount64();
            if (now - lastLookMs < 1000) { return false; }
            lastLookMs = now;

            mapping = OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, wx::MappingName);
            if (!mapping) { return false; }
            shared = static_cast<wx::Shared*>(MapViewOfFile(mapping, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, sizeof(wx::Shared)));
            if (shared && shared->magic == wx::Magic)
            {
                // Left over from a simulator that crashed.
                InterlockedCompareExchange(&shared->state, wx::Idle, wx::Serving);
                return true;
            }

            if (shared) { UnmapViewOfFile(shared); shared = nullptr; }
            CloseHandle(mapping);
            mapping = nullptr;
            return false;
        }

        int32_t Serve(wx::Reply& reply)
        {
            reply.enhancedAtmospherics = weather->GetEnhancedAtmospherics() ? 1 : 0;
            reply.weatherMode = weather->GetWeatherMode();

            CComPtr<P3D::IWeatherStationV430> station;
            if (FAILED(weather->GetWeatherStation(request.station, &station)) || !station || !station->IsValid()) { return wx::NoStation; }

            SimStation simStation(*weather, *station);
            return wx::Run(request, simStation, reply);
        }

        CComPtr<P3D::IWeatherSystemV500> weather;
        CComPtr<P3D::IEventServiceV400> events;
        HANDLE mapping = nullptr;
        wx::Shared* shared = nullptr;
        wx::Request request{};
        ULONGLONG lastLookMs = 0;
        bool faulted = false;
    };

    FrameCallback callback;
}

extern "C" void __stdcall DLLStart(P3D::IPdk* pdk)
{
    if (pdk) { callback.Start(pdk); }
}

extern "C" void __stdcall DLLStop()
{
    callback.Stop();
}
