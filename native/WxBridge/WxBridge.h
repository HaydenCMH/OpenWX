// Plain C ABI over the Prepar3D SimConnect static library, for P/Invoke.
// No logic belongs here: each call forwards to one SimConnect function, and
// WxGetNextMessage flattens the received record so callers never depend on
// the SDK's packed struct layouts. All calls must come from one thread.
#pragma once
#include <cstdint>

#define WXAPI extern "C" __declspec(dllexport) int32_t

enum WxMessageKind : uint32_t
{
    WxMessageOther = 0,
    WxMessageOpen = 1,
    WxMessageQuit = 2,
    WxMessageException = 3,
    WxMessageEvent = 4,       // id = event ID, value = event data
    WxMessageObservation = 5, // id = request ID, text = observation string
    WxMessageUserData = 6,    // id = request ID, doubles = requested variables
};

// Pointers stay valid only until the next WxGetNextMessage or WxClose call.
struct WxMessage
{
    uint32_t kind;
    uint32_t id;
    uint32_t value;           // event data, or exception code
    uint32_t sendId;          // exceptions: packet that caused it
    uint32_t index;           // exceptions: offending parameter
    uint32_t version[4];      // open: application major, minor, build major, build minor
    uint32_t textLength;
    uint32_t doubleCount;
    uint32_t reserved;
    const char* text;
    const void* doubles;      // may be unaligned
};
static_assert(sizeof(WxMessage) == 64, "layout is mirrored in Wx.Sim/NativeMethods.cs");

WXAPI WxOpen(const char* name, void* eventHandle, void** handle);
WXAPI WxClose(void* handle);
WXAPI WxGetNextMessage(void* handle, WxMessage* message);
WXAPI WxGetLastPacketId(void* handle, uint32_t* packetId);

WXAPI WxDefineDouble(void* handle, uint32_t definitionId, const char* variable, const char* unit);
WXAPI WxRequestUserDataEverySecond(void* handle, uint32_t requestId, uint32_t definitionId);
WXAPI WxDefineInitialPosition(void* handle, uint32_t definitionId);
WXAPI WxSetInitialPosition(void* handle, uint32_t definitionId, double latDeg, double lonDeg, double altitudeFt, double headingTrueDeg, uint32_t onGround);
WXAPI WxMapEvent(void* handle, uint32_t eventId, const char* eventName);
WXAPI WxSendUserEvent(void* handle, uint32_t eventId, uint32_t data);
WXAPI WxSubscribeSystemEvent(void* handle, uint32_t eventId, const char* eventName);

WXAPI WxShowText(void* handle, float seconds, const char* text);

WXAPI WxSetModeCustom(void* handle);
WXAPI WxSetModeGlobal(void* handle);
WXAPI WxSetDynamicUpdateRate(void* handle, uint32_t rate);
WXAPI WxCreateStation(void* handle, uint32_t requestId, const char* icao, const char* name, float latDeg, float lonDeg, float altitude);
WXAPI WxRemoveStation(void* handle, uint32_t requestId, const char* icao);
WXAPI WxSetObservation(void* handle, uint32_t seconds, const char* observation);
WXAPI WxRequestObservationAtStation(void* handle, uint32_t requestId, const char* icao);
WXAPI WxRequestObservationAtNearestStation(void* handle, uint32_t requestId, float latDeg, float lonDeg);
WXAPI WxRequestInterpolatedObservation(void* handle, uint32_t requestId, float latDeg, float lonDeg, float altitude);
