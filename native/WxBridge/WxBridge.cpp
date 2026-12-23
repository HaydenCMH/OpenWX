#include <windows.h>
#include <cstring>
#include "SimConnect.h"
#include "WxBridge.h"

WXAPI WxOpen(const char* name, void* eventHandle, void** handle)
{
    return SimConnect_Open(handle, name, nullptr, 0, eventHandle, 0);
}

WXAPI WxClose(void* handle) { return SimConnect_Close(handle); }

WXAPI WxGetNextMessage(void* handle, WxMessage* message)
{
    *message = {};
    SIMCONNECT_RECV* received = nullptr;
    DWORD size = 0;
    const HRESULT hr = SimConnect_GetNextDispatch(handle, &received, &size);
    if (FAILED(hr) || received == nullptr)
        return FAILED(hr) ? hr : E_FAIL;

    switch (received->dwID)
    {
    case SIMCONNECT_RECV_ID_OPEN:
    {
        const auto* open = static_cast<SIMCONNECT_RECV_OPEN*>(received);
        message->kind = WxMessageOpen;
        message->text = open->szApplicationName;
        message->textLength = static_cast<uint32_t>(strnlen(open->szApplicationName, sizeof open->szApplicationName));
        message->version[0] = open->dwApplicationVersionMajor;
        message->version[1] = open->dwApplicationVersionMinor;
        message->version[2] = open->dwApplicationBuildMajor;
        message->version[3] = open->dwApplicationBuildMinor;
        break;
    }
    case SIMCONNECT_RECV_ID_QUIT:
        message->kind = WxMessageQuit;
        break;
    case SIMCONNECT_RECV_ID_EXCEPTION:
    {
        const auto* exception = static_cast<SIMCONNECT_RECV_EXCEPTION*>(received);
        message->kind = WxMessageException;
        message->value = exception->dwException;
        message->sendId = exception->dwSendID;
        message->index = exception->dwIndex;
        break;
    }
    case SIMCONNECT_RECV_ID_EVENT:
    case SIMCONNECT_RECV_ID_EVENT_FRAME:
    case SIMCONNECT_RECV_ID_EVENT_FILENAME:
    case SIMCONNECT_RECV_ID_EVENT_WEATHER_MODE:
    {
        const auto* event = static_cast<SIMCONNECT_RECV_EVENT_BASE*>(received);
        message->kind = WxMessageEvent;
        message->id = event->uEventID;
        message->value = event->dwData;
        break;
    }
    case SIMCONNECT_RECV_ID_WEATHER_OBSERVATION:
    {
        const auto* observation = static_cast<SIMCONNECT_RECV_WEATHER_OBSERVATION*>(received);
        const size_t capacity = size - offsetof(SIMCONNECT_RECV_WEATHER_OBSERVATION, szMetar);
        message->kind = WxMessageObservation;
        message->id = observation->dwRequestID;
        message->text = observation->szMetar;
        message->textLength = static_cast<uint32_t>(strnlen(observation->szMetar, capacity));
        break;
    }
    case SIMCONNECT_RECV_ID_SIMOBJECT_DATA:
    {
        const auto* data = static_cast<SIMCONNECT_RECV_SIMOBJECT_DATA*>(received);
        message->kind = WxMessageUserData;
        message->id = data->dwRequestID;
        message->doubles = &data->dwData;
        message->doubleCount = data->dwDefineCount;
        break;
    }
    default:
        message->value = received->dwID;
        break;
    }
    return S_OK;
}

WXAPI WxGetLastPacketId(void* handle, uint32_t* packetId)
{
    DWORD id = 0;
    const HRESULT hr = SimConnect_GetLastSentPacketID(handle, &id);
    *packetId = id;
    return hr;
}

WXAPI WxDefineDouble(void* handle, uint32_t definitionId, const char* variable, const char* unit)
{
    return SimConnect_AddToDataDefinition(handle, definitionId, variable, unit, SIMCONNECT_DATATYPE_FLOAT64);
}

WXAPI WxRequestUserDataEverySecond(void* handle, uint32_t requestId, uint32_t definitionId)
{
    return SimConnect_RequestDataOnSimObject(handle, requestId, definitionId, SIMCONNECT_OBJECT_ID_USER, SIMCONNECT_PERIOD_SECOND);
}

WXAPI WxDefineInitialPosition(void* handle, uint32_t definitionId)
{
    return SimConnect_AddToDataDefinition(handle, definitionId, "Initial Position", nullptr, SIMCONNECT_DATATYPE_INITPOSITION);
}

WXAPI WxSetInitialPosition(void* handle, uint32_t definitionId, double latDeg, double lonDeg, double altitudeFt, double headingTrueDeg, uint32_t onGround)
{
    SIMCONNECT_DATA_INITPOSITION position{};
    position.Latitude = latDeg;
    position.Longitude = lonDeg;
    position.Altitude = altitudeFt;
    position.Heading = headingTrueDeg;
    position.OnGround = onGround;
    return SimConnect_SetDataOnSimObject(handle, definitionId, SIMCONNECT_OBJECT_ID_USER, 0, 0, sizeof position, &position);
}

WXAPI WxMapEvent(void* handle, uint32_t eventId, const char* eventName)
{
    return SimConnect_MapClientEventToSimEvent(handle, eventId, eventName);
}

WXAPI WxSendUserEvent(void* handle, uint32_t eventId, uint32_t data)
{
    return SimConnect_TransmitClientEvent(handle, SIMCONNECT_OBJECT_ID_USER, eventId, data, SIMCONNECT_GROUP_PRIORITY_HIGHEST, SIMCONNECT_EVENT_FLAG_GROUPID_IS_PRIORITY);
}

WXAPI WxSubscribeSystemEvent(void* handle, uint32_t eventId, const char* eventName)
{
    return SimConnect_SubscribeToSystemEvent(handle, eventId, eventName);
}

WXAPI WxShowText(void* handle, float seconds, const char* text)
{
    return SimConnect_Text(handle, SIMCONNECT_TEXT_TYPE_PRINT_WHITE, seconds, 0, static_cast<DWORD>(strlen(text) + 1), const_cast<char*>(text));
}

WXAPI WxSetModeCustom(void* handle) { return SimConnect_WeatherSetModeCustom(handle); }
WXAPI WxSetModeGlobal(void* handle) { return SimConnect_WeatherSetModeGlobal(handle); }

WXAPI WxSetDynamicUpdateRate(void* handle, uint32_t rate)
{
    return SimConnect_WeatherSetDynamicUpdateRate(handle, rate);
}

WXAPI WxCreateStation(void* handle, uint32_t requestId, const char* icao, const char* name, float latDeg, float lonDeg, float altitude)
{
    return SimConnect_WeatherCreateStation(handle, requestId, icao, name, latDeg, lonDeg, altitude);
}

WXAPI WxRemoveStation(void* handle, uint32_t requestId, const char* icao)
{
    return SimConnect_WeatherRemoveStation(handle, requestId, icao);
}

WXAPI WxSetObservation(void* handle, uint32_t seconds, const char* observation)
{
    return SimConnect_WeatherSetObservation(handle, seconds, observation);
}

WXAPI WxRequestObservationAtStation(void* handle, uint32_t requestId, const char* icao)
{
    return SimConnect_WeatherRequestObservationAtStation(handle, requestId, icao);
}

WXAPI WxRequestObservationAtNearestStation(void* handle, uint32_t requestId, float latDeg, float lonDeg)
{
    return SimConnect_WeatherRequestObservationAtNearestStation(handle, requestId, latDeg, lonDeg);
}

WXAPI WxRequestInterpolatedObservation(void* handle, uint32_t requestId, float latDeg, float lonDeg, float altitude)
{
    return SimConnect_WeatherRequestInterpolatedObservation(handle, requestId, latDeg, lonDeg, altitude);
}
