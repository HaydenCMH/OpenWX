using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Wx.Sim;

internal enum NativeMessageKind : uint { Other, Open, Quit, Exception, Event, Observation, UserData }

/// <summary>Mirrors WxMessage in native/WxBridge/WxBridge.h.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativeMessage
{
    public NativeMessageKind Kind;
    public uint Id;
    public uint Value;
    public uint SendId;
    public uint Index;
    public fixed uint Version[4];
    public uint TextLength;
    public uint DoubleCount;
    public uint Reserved;
    public byte* Text;
    public byte* Doubles;
}

internal static unsafe partial class NativeMethods
{
    private const string Library = "WxBridge";

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int WxOpen(string name, SafeWaitHandle eventHandle, out nint handle);

    [LibraryImport(Library)]
    public static partial int WxClose(nint handle);

    [LibraryImport(Library)]
    public static partial int WxGetNextMessage(nint handle, out NativeMessage message);

    [LibraryImport(Library)]
    public static partial int WxGetLastPacketId(nint handle, out uint packetId);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int WxDefineDouble(nint handle, uint definitionId, string variable, string unit);

    [LibraryImport(Library)]
    public static partial int WxRequestUserDataEverySecond(nint handle, uint requestId, uint definitionId);

    [LibraryImport(Library)]
    public static partial int WxDefineInitialPosition(nint handle, uint definitionId);

    [LibraryImport(Library)]
    public static partial int WxSetInitialPosition(nint handle, uint definitionId, double latDeg, double lonDeg, double altitudeFt, double headingTrueDeg, uint onGround);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int WxMapEvent(nint handle, uint eventId, string eventName);

    [LibraryImport(Library)]
    public static partial int WxSendUserEvent(nint handle, uint eventId, uint data);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int WxSubscribeSystemEvent(nint handle, uint eventId, string eventName);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int WxShowText(nint handle, float seconds, string text);

    [LibraryImport(Library)]
    public static partial int WxSetModeCustom(nint handle);

    [LibraryImport(Library)]
    public static partial int WxSetModeGlobal(nint handle);

    [LibraryImport(Library)]
    public static partial int WxSetDynamicUpdateRate(nint handle, uint rate);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int WxCreateStation(nint handle, uint requestId, string icao, string name, float latDeg, float lonDeg, float altitude);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int WxRemoveStation(nint handle, uint requestId, string icao);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int WxSetObservation(nint handle, uint seconds, string observation);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int WxRequestObservationAtStation(nint handle, uint requestId, string icao);

    [LibraryImport(Library)]
    public static partial int WxRequestObservationAtNearestStation(nint handle, uint requestId, float latDeg, float lonDeg);

    [LibraryImport(Library)]
    public static partial int WxRequestInterpolatedObservation(nint handle, uint requestId, float latDeg, float lonDeg, float altitude);
}
