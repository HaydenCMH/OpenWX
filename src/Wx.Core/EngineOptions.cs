using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wx.Core;

public enum Depiction
{
    /// <summary>One weather state for the aircraft's surroundings. For volumetric clouds.</summary>
    SingleField,

    /// <summary>Many stations, each with its own weather. For legacy clouds.</summary>
    StationGrid,
}

/// <summary>The fastest the weather may change at the aircraft, per second.</summary>
/// <param name="VisibilityLog">Change of the natural logarithm, so 0.05 is about 5% a second.</param>
/// <param name="Turbulence">In steps such as light to moderate, so 0.05 is 20 seconds for one.</param>
public sealed record RateLimits(double WindMps = Units.MpsPerKnot, double PressurePa = 10, double TemperatureK = 0.2, double VisibilityLog = 0.05, double Turbulence = 0.05);

/// <summary>How the weather is shown and how fast it may change. Any value can be overridden in config.json.</summary>
public sealed record EngineOptions
{
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    /// <summary>SimConnect cannot tell which clouds are on, so the user has to.</summary>
    public Depiction Depiction { get; init; } = Depiction.SingleField;

    public double StationRadiusM { get; init; } = 120 * Units.MetresPerNauticalMile;

    public int MaxStations { get; init; } = 60;

    public TimeSpan PositionCheck { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan PlanInterval { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Choose stations again after flying this far. The nearest 60 can all lie within 50 NM.</summary>
    public double PlanDistanceM { get; init; } = 10 * Units.MetresPerNauticalMile;

    public int CallsPerSecond { get; init; } = 10;

    /// <summary>With one sky for everything, the least time between the small steps in which it changes.</summary>
    public TimeSpan CloudInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Keeps the sim's clock on real time, so that it is the real local time wherever the aircraft is.</summary>
    public bool SyncTime { get; init; }

    /// <summary>Lets P3D draw thinner clouds, by changing its own cloud settings while it is closed.</summary>
    public bool ThinClouds { get; init; } = true;

    public RateLimits Limits { get; init; } = new();

    /// <summary>Reads config.json if there is one, else uses the defaults.</summary>
    /// <exception cref="JsonException">The file is not valid.</exception>
    public static EngineOptions Load(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<EngineOptions>(File.ReadAllText(path), Json) ?? new EngineOptions() : new EngineOptions();
}
