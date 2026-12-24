using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Wx.Core;

namespace Wx.Sim;

/// <summary>
/// The real sim, through WxBridge.dll. One background thread owns the SimConnect handle:
/// it sends queued commands and pumps incoming messages.
/// </summary>
public sealed class SimConnectLink : ISimLink
{
    // SimConnect reports "nothing waiting" and most failures alike as E_FAIL.
    private const int NothingWaiting = unchecked((int)0x80004005);
    private const int RememberedPackets = 1024;
    private const string SimProcess = "Prepar3D";
    private static readonly TimeSpan SuspiciousSilence = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestGoodbye = TimeSpan.FromSeconds(5);
    private const uint UserStateId = 1;
    private const uint StationRequestId = 2;
    private const uint WeatherModeEventId = 1;
    private const uint FrameEventId = 2;
    private const uint PauseEventId = 3;
    private const uint SimEventId = 4;
    private const uint FlightLoadedEventId = 5;
    private const uint InitialPositionId = 2;
    private const uint ParkingBrakeEventId = 9;
    private const uint FirstFreezeEventId = 10;
    private const uint TimeId = 3;
    private const uint FirstClockEventId = 20;

    private static readonly string[] FreezeEvents = ["FREEZE_LATITUDE_LONGITUDE_SET", "FREEZE_ALTITUDE_SET", "FREEZE_ATTITUDE_SET"];

    private static readonly string[] ClockEvents = ["ZULU_YEAR_SET", "ZULU_DAY_SET", "ZULU_HOURS_SET", "ZULU_MINUTES_SET", "CLOCK_SECONDS_ZERO"];

    // Asked for apart from the rest, so that trouble with one cannot spoil the other.
    private static readonly (string Name, string Unit)[] TimeVariables = [("ZULU YEAR", "number"), ("ZULU DAY OF YEAR", "number"), ("ZULU TIME", "seconds")];

    private static readonly (string Name, string Unit)[] UserVariables =
    [
        ("PLANE LATITUDE", "degrees"),
        ("PLANE LONGITUDE", "degrees"),
        ("PLANE ALTITUDE", "meters"),
        ("GROUND ALTITUDE", "meters"),
        ("AMBIENT WIND VELOCITY", "knots"),
        ("AMBIENT WIND DIRECTION", "degrees"),
        ("AMBIENT TEMPERATURE", "celsius"),
        ("SEA LEVEL PRESSURE", "millibars"),
        ("PLANE HEADING DEGREES TRUE", "degrees"),
        ("SIM ON GROUND", "bool"),
        ("GROUND VELOCITY", "knots"),
        ("BRAKE PARKING POSITION", "bool"),
        ("SIMULATION RATE", "number"),
        ("IS SLEW ACTIVE", "bool"),
    ];

    private readonly Channel<SimMessage> messages = Channel.CreateUnbounded<SimMessage>(new UnboundedChannelOptions { SingleWriter = true });
    private readonly ConcurrentQueue<(SimCommand Command, TaskCompletionSource<uint> Sent)> queue = new();
    private readonly Dictionary<uint, SimCommand> recent = [];
    private readonly Queue<uint> recentOrder = new();
    private readonly AutoResetEvent simSignal = new(false);
    private readonly AutoResetEvent queueSignal = new(false);
    private readonly TaskCompletionSource connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread thread;
    private readonly string clientName;
    private readonly Lock gate = new();
    private int[] simProcesses = [];
    private long heardAt;
    private volatile bool stopping;
    private bool ended;
    private nint handle;

    private SimConnectLink(string clientName)
    {
        this.clientName = clientName;
        thread = new Thread(Run) { IsBackground = true, Name = "SimConnect" };
    }

    public ChannelReader<SimMessage> Messages => messages.Reader;

    /// <exception cref="SimDisconnectedException">P3D is not running or refused the connection.</exception>
    /// <exception cref="DllNotFoundException">WxBridge.dll was not built.</exception>
    public static async Task<SimConnectLink> ConnectAsync(string clientName)
    {
        var link = new SimConnectLink(clientName);
        link.thread.Start();
        await link.connected.Task.ConfigureAwait(false);
        return link;
    }

    public Task<uint> SendAsync(SimCommand command)
    {
        var sent = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (ended)
            {
                return Task.FromException<uint>(new SimDisconnectedException("The sim connection has ended."));
            }

            queue.Enqueue((command, sent));
        }

        queueSignal.Set();
        return sent.Task;
    }

    public ValueTask DisposeAsync()
    {
        stopping = true;
        queueSignal.Set();

        // A frozen sim can hold the thread inside a call. It is a background thread, so it cannot keep us from exiting.
        return new ValueTask(Task.Run(() => thread.Join(LongestGoodbye)));
    }

    private void Run()
    {
        try
        {
            var result = NativeMethods.WxOpen(clientName, simSignal.SafeWaitHandle, out handle);
            if (result < 0)
            {
                throw new SimDisconnectedException($"Could not connect to Prepar3D (0x{result:X8}). Is it running?");
            }

            Subscribe();
            (simProcesses, heardAt) = (SimProcesses(), Stopwatch.GetTimestamp());
            connected.SetResult();
            WaitHandle[] signals = [simSignal, queueSignal];
            while (!stopping)
            {
                SendQueued();
                if (!PumpMessages())
                {
                    break;
                }

                // The timeout is a safety net in case a signal is ever missed.
                WaitHandle.WaitAny(signals, 250);
                if (HasSimDied())
                {
                    break;
                }
            }

            // Let commands queued just before disposal, such as cleanup, reach the sim.
            if (stopping)
            {
                SendQueued();
            }
        }
        catch (Exception exception)
        {
            connected.TrySetException(exception);
        }
        finally
        {
            End();
        }
    }

    private void Subscribe()
    {
        foreach (var (name, unit) in UserVariables)
        {
            Check(NativeMethods.WxDefineDouble(handle, UserStateId, name, unit));
        }

        foreach (var (name, unit) in TimeVariables)
        {
            Check(NativeMethods.WxDefineDouble(handle, TimeId, name, unit));
        }

        for (var i = 0; i < ClockEvents.Length; i++)
        {
            Check(NativeMethods.WxMapEvent(handle, FirstClockEventId + (uint)i, ClockEvents[i]));
        }

        Check(NativeMethods.WxDefineInitialPosition(handle, InitialPositionId));
        Check(NativeMethods.WxMapEvent(handle, ParkingBrakeEventId, "PARKING_BRAKES"));
        for (var i = 0; i < FreezeEvents.Length; i++)
        {
            Check(NativeMethods.WxMapEvent(handle, FirstFreezeEventId + (uint)i, FreezeEvents[i]));
        }

        Check(NativeMethods.WxRequestUserDataEverySecond(handle, UserStateId, UserStateId));
        Check(NativeMethods.WxRequestUserDataEverySecond(handle, TimeId, TimeId));
        Check(NativeMethods.WxSubscribeSystemEvent(handle, WeatherModeEventId, "WeatherModeChanged"));
        Check(NativeMethods.WxSubscribeSystemEvent(handle, PauseEventId, "Pause"));
        Check(NativeMethods.WxSubscribeSystemEvent(handle, SimEventId, "Sim"));
        Check(NativeMethods.WxSubscribeSystemEvent(handle, FlightLoadedEventId, "FlightLoaded"));
    }

    private void SendQueued()
    {
        while (queue.TryDequeue(out var item))
        {
            try
            {
                Check(Send(item.Command));
                Check(NativeMethods.WxGetLastPacketId(handle, out var packetId));
                Remember(packetId, item.Command);
                item.Sent.SetResult(packetId);
            }
            catch (SimDisconnectedException exception)
            {
                item.Sent.SetException(exception);
            }
        }
    }

    private int Send(SimCommand command) => command switch
    {
        SimCommand.SetModeCustom => NativeMethods.WxSetModeCustom(handle),
        SimCommand.SetModeGlobal => NativeMethods.WxSetModeGlobal(handle),
        SimCommand.SetDynamicUpdateRate c => NativeMethods.WxSetDynamicUpdateRate(handle, c.Rate),
        SimCommand.CreateStation c => NativeMethods.WxCreateStation(handle, StationRequestId, c.Id, c.Name, (float)c.LatitudeDeg, (float)c.LongitudeDeg, (float)c.AltitudeM),
        SimCommand.RemoveStation c => NativeMethods.WxRemoveStation(handle, StationRequestId, c.Id),
        SimCommand.SetObservation c => NativeMethods.WxSetObservation(handle, c.CloudMergeSeconds, c.Text),
        SimCommand.RequestStation c => NativeMethods.WxRequestObservationAtStation(handle, c.RequestId, c.Id),
        SimCommand.RequestNearestStation c => NativeMethods.WxRequestObservationAtNearestStation(handle, c.RequestId, (float)c.LatitudeDeg, (float)c.LongitudeDeg),
        SimCommand.RequestInterpolated c => NativeMethods.WxRequestInterpolatedObservation(handle, c.RequestId, (float)c.LatitudeDeg, (float)c.LongitudeDeg, (float)c.AltitudeM),
        SimCommand.FreezeAircraft c => FreezeEvents
            .Select((_, i) => NativeMethods.WxSendUserEvent(handle, FirstFreezeEventId + (uint)i, c.Frozen ? 1u : 0u))
            .Min(),
        SimCommand.ToggleParkingBrake => NativeMethods.WxSendUserEvent(handle, ParkingBrakeEventId, 0),
        SimCommand.MoveAircraft c => NativeMethods.WxSetInitialPosition(
            handle, InitialPositionId, c.LatitudeDeg, c.LongitudeDeg, c.AltitudeM / Units.MetresPerFoot, Units.RadiansToDegrees(c.HeadingTrueRad), c.OnGround ? 1u : 0u),
        SimCommand.SetClock c => c.Events()
            .Select(e => NativeMethods.WxSendUserEvent(handle, FirstClockEventId + (uint)Array.IndexOf(ClockEvents, e.Name), e.Value))
            .DefaultIfEmpty(0)
            .Min(),
        SimCommand.ShowText c => NativeMethods.WxShowText(handle, (float)c.Seconds, c.Text),
        SimCommand.SubscribeFrames => NativeMethods.WxSubscribeSystemEvent(handle, FrameEventId, "Frame"),
        _ => throw new ArgumentOutOfRangeException(nameof(command), command, "Unknown command"),
    };

    /// <returns>False once the sim has gone.</returns>
    private unsafe bool PumpMessages()
    {
        while (true)
        {
            var result = NativeMethods.WxGetNextMessage(handle, out var native);
            if (result < 0)
            {
                return result == NothingWaiting;
            }

            heardAt = Stopwatch.GetTimestamp();
            switch (native.Kind)
            {
                case NativeMessageKind.Quit:
                    return false;
                case NativeMessageKind.Open:
                    messages.Writer.TryWrite(new SimOpened(
                        Text(native),
                        new Version((int)native.Version[0], (int)native.Version[1], (int)native.Version[2], (int)native.Version[3])));
                    break;
                case NativeMessageKind.Exception:
                    messages.Writer.TryWrite(new SimException(native.Value, native.SendId, native.Index, recent.GetValueOrDefault(native.SendId)));
                    break;
                case NativeMessageKind.Event when native.Id == WeatherModeEventId:
                    messages.Writer.TryWrite(new WeatherModeChanged((WeatherMode)native.Value));
                    break;
                case NativeMessageKind.Event when native.Id == PauseEventId:
                    messages.Writer.TryWrite(new PauseChanged(native.Value != 0));
                    break;
                case NativeMessageKind.Event when native.Id == SimEventId:
                    messages.Writer.TryWrite(new SimRunningChanged(native.Value != 0));
                    break;
                case NativeMessageKind.Event when native.Id == FlightLoadedEventId:
                    messages.Writer.TryWrite(new FlightLoaded());
                    break;
                case NativeMessageKind.Event when native.Id == FrameEventId:
                    messages.Writer.TryWrite(new FrameRendered(Stopwatch.GetTimestamp()));
                    break;
                case NativeMessageKind.Observation:
                    messages.Writer.TryWrite(new ObservationReceived(native.Id, Text(native)));
                    break;
                case NativeMessageKind.UserData when native.Id == TimeId && native.DoubleCount == TimeVariables.Length:
                    var time = Doubles(native);
                    if (SimTime.From(time[0], time[1], time[2]) is { } simTime)
                    {
                        messages.Writer.TryWrite(simTime);
                    }

                    break;
                case NativeMessageKind.UserData when native.Id == UserStateId && native.DoubleCount == UserVariables.Length:
                    messages.Writer.TryWrite(ToAircraftState(native));
                    break;
            }
        }
    }

    /// <summary>A sim that crashes says no goodbye, and its silence looks the same as having nothing to say.</summary>
    private bool HasSimDied()
    {
        if (Stopwatch.GetElapsedTime(heardAt) < SuspiciousSilence)
        {
            return false;
        }

        heardAt = Stopwatch.GetTimestamp();
        return simProcesses.Length > 0 && !SimProcesses().Intersect(simProcesses).Any();
    }

    private static int[] SimProcesses()
    {
        var found = Process.GetProcessesByName(SimProcess);
        var ids = Array.ConvertAll(found, p => p.Id);
        Array.ForEach(found, p => p.Dispose());
        return ids;
    }

    private static unsafe string Text(in NativeMessage native) => Encoding.Latin1.GetString(native.Text, (int)native.TextLength);

    private static unsafe double[] Doubles(in NativeMessage native)
    {
        var values = new double[native.DoubleCount];
        new ReadOnlySpan<byte>(native.Doubles, values.Length * sizeof(double))
            .CopyTo(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()));
        return values;
    }

    private static AircraftState ToAircraftState(in NativeMessage native)
    {
        var values = Doubles(native);
        return new AircraftState(
            values[0],
            values[1],
            values[2],
            values[3],
            values[4] * Units.MpsPerKnot,
            Units.DegreesToRadians(values[5]),
            values[6] + Units.ZeroCelsiusK,
            values[7] * Units.PascalsPerHectopascal,
            Units.DegreesToRadians(values[8]),
            values[9] != 0,
            values[10] * Units.MpsPerKnot,
            values[11] != 0,
            values[12],
            values[13] != 0);
    }

    private void Remember(uint packetId, SimCommand command)
    {
        recent[packetId] = command;
        recentOrder.Enqueue(packetId);
        if (recentOrder.Count > RememberedPackets)
        {
            recent.Remove(recentOrder.Dequeue());
        }
    }

    private void End()
    {
        if (handle != 0)
        {
            _ = NativeMethods.WxClose(handle);
            handle = 0;
        }

        lock (gate)
        {
            ended = true;
        }

        while (queue.TryDequeue(out var item))
        {
            item.Sent.SetException(new SimDisconnectedException("The sim connection has ended."));
        }

        messages.Writer.TryComplete();
        simSignal.Dispose();
    }

    private static void Check(int result)
    {
        if (result < 0)
        {
            throw new SimDisconnectedException($"SimConnect call failed (0x{result:X8}).");
        }
    }
}
