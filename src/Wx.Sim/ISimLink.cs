using System.Threading.Channels;
using Wx.Core;

namespace Wx.Sim;

/// <summary>A connection to the simulator. Safe to call from any thread.</summary>
public interface ISimLink : IAsyncDisposable
{
    /// <summary>Everything the sim reports, in order. Completes when the connection ends.</summary>
    ChannelReader<SimMessage> Messages { get; }

    /// <summary>
    /// Queues a command and returns its packet ID once it has been sent. Rejections arrive
    /// later, as a <see cref="SimException"/> with the same packet ID.
    /// </summary>
    /// <exception cref="SimDisconnectedException">The sim is no longer there.</exception>
    Task<uint> SendAsync(SimCommand command);
}

public sealed class SimDisconnectedException(string message) : Exception(message);

public enum WeatherMode { Theme = 0, RealWorld = 1, Custom = 2, Global = 3 }

public abstract record SimCommand
{
    public sealed record SetModeCustom : SimCommand;

    public sealed record SetModeGlobal : SimCommand;

    /// <summary>How fast the sim changes weather by itself; 0 stops it.</summary>
    public sealed record SetDynamicUpdateRate(uint Rate) : SimCommand;

    public sealed record CreateStation(string Id, string Name, double LatitudeDeg, double LongitudeDeg, double AltitudeM) : SimCommand;

    public sealed record RemoveStation(string Id) : SimCommand;

    /// <param name="CloudMergeSeconds">Merges clouds only, and only in custom mode.</param>
    /// <param name="Clouds">The text's clouds with their tops, for a link that can set those. Empty leaves them to P3D.</param>
    public sealed record SetObservation(uint CloudMergeSeconds, string Text, IReadOnlyList<CloudLayer> Clouds) : SimCommand
    {
        public SetObservation(uint cloudMergeSeconds, string text) : this(cloudMergeSeconds, text, [])
        {
        }

        public bool Equals(SetObservation? other) =>
            other is not null && CloudMergeSeconds == other.CloudMergeSeconds && Text == other.Text && Clouds.SequenceEqual(other.Clouds);

        public override int GetHashCode() => HashCode.Combine(CloudMergeSeconds, Text);
    }

    public sealed record RequestStation(uint RequestId, string Id) : SimCommand;

    public sealed record RequestNearestStation(uint RequestId, double LatitudeDeg, double LongitudeDeg) : SimCommand;

    public sealed record RequestInterpolated(uint RequestId, double LatitudeDeg, double LongitudeDeg, double AltitudeM) : SimCommand;

    /// <summary>Holds the user's aircraft still in the air, or lets it go. For probes only.</summary>
    public sealed record FreezeAircraft(bool Frozen) : SimCommand;

    /// <summary>Sets the parking brake if it is off, and releases it if it is on. For probes only.</summary>
    public sealed record ToggleParkingBrake : SimCommand;

    /// <summary>Puts the user's aircraft somewhere, level and at zero airspeed. P3D releases the parking brake. For probes only.</summary>
    public sealed record MoveAircraft(double LatitudeDeg, double LongitudeDeg, double AltitudeM, double HeadingTrueRad, bool OnGround) : SimCommand;

    /// <summary>Prints a line at the top of the sim window.</summary>
    public sealed record ShowText(double Seconds, string Text) : SimCommand;

    /// <summary>Reports every rendered frame, so stutters can be measured.</summary>
    public sealed record SubscribeFrames : SimCommand;
}

public abstract record SimMessage;

public sealed record SimOpened(string Application, Version Version) : SimMessage;

/// <param name="Cause">The command that was rejected, when it is recent enough to be remembered.</param>
public sealed record SimException(uint Code, uint PacketId, uint ParameterIndex, SimCommand? Cause) : SimMessage
{
    public string Name => Code switch
    {
        13 => "WEATHER_INVALID_PORT",
        14 => "WEATHER_INVALID_METAR",
        15 => "WEATHER_UNABLE_TO_GET_OBSERVATION",
        16 => "WEATHER_UNABLE_TO_CREATE_STATION",
        17 => "WEATHER_UNABLE_TO_REMOVE_STATION",
        _ => $"exception {Code}",
    };
}

public sealed record WeatherModeChanged(WeatherMode Mode) : SimMessage;

/// <summary>Whether we set the height of cloud tops, through our add-on inside P3D, or P3D does.</summary>
public sealed record CloudTopsChanged(bool AreOurs) : SimMessage;

/// <summary>The user paused the sim or let it go on. Reported once at the start too.</summary>
public sealed record PauseChanged(bool Paused) : SimMessage;

/// <summary>False while the sim shows a menu or loads, so nobody is flying. Reported once at the start too.</summary>
public sealed record SimRunningChanged(bool Running) : SimMessage;

/// <summary>A flight was loaded, which may replace the weather.</summary>
public sealed record FlightLoaded : SimMessage;

public sealed record ObservationReceived(uint RequestId, string Text) : SimMessage;

/// <param name="Timestamp">From <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>.</param>
public sealed record FrameRendered(long Timestamp) : SimMessage;

/// <param name="SimRate">How much faster than real time the sim runs.</param>
/// <param name="Slewing">The user is moving the aircraft about by hand, so it does not feel the air.</param>
public sealed record AircraftState(
    double LatitudeDeg,
    double LongitudeDeg,
    double AltitudeM,
    double GroundAltitudeM,
    double AmbientWindMps,
    double AmbientWindFromRad,
    double AmbientTemperatureK,
    double SeaLevelPressurePa,
    double HeadingTrueRad = 0,
    bool OnGround = true,
    double GroundSpeedMps = 0,
    bool ParkingBrakeSet = true,
    double SimRate = 1,
    bool Slewing = false) : SimMessage;
