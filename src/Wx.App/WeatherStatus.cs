using Wx.Core;

namespace Wx.App;

public enum WeatherState
{
    Stopped,

    /// <summary>It cannot run now, and tries again by itself.</summary>
    Failed,
    WaitingForSim,
    GettingWeather,
    WaitingForFlight,

    /// <summary>Something else changed the sim's weather, so we do nothing until the next flight.</summary>
    LeftAlone,
    Live,
}

/// <summary>What the user is shown. Values that are not known are null.</summary>
public sealed record WeatherStatus(WeatherState State)
{
    /// <summary>The report nearest to the aircraft.</summary>
    public SurfaceReport? Nearest { get; init; }

    public double NearestDistanceM { get; init; }

    /// <summary>When the model run behind the winds aloft began.</summary>
    public DateTimeOffset? ModelCycleUtc { get; init; }

    /// <summary>Whether our add-on in P3D sets the clouds. Null with legacy clouds, or before we know.</summary>
    public bool? AddOnWorks { get; init; }

    /// <summary>Wind, temperature and pressure that the sim reports at the aircraft.</summary>
    public string? AtAircraft { get; init; }

    public string Problem { get; init; } = "";

    /// <summary>Whether the user should look at it.</summary>
    public bool NeedsAttention => State is WeatherState.Failed or WeatherState.LeftAlone || Problem.Length > 0 || AddOnWorks == false;

    public string Headline => State switch
    {
        WeatherState.Stopped => "Stopped. The sim keeps the last weather.",
        WeatherState.Failed => "Not working. Trying again soon.",
        WeatherState.WaitingForSim => "Waiting for Prepar3D",
        WeatherState.GettingWeather => "Getting the weather",
        WeatherState.WaitingForFlight => "Waiting for the flight",
        WeatherState.LeftAlone => "Something else changed the weather. Load a flight to continue.",
        _ => "Live weather is on",
    };

    public static WeatherStatus Of(WeatherHost host, WeatherEngine engine)
    {
        var state = !host.IsConnected ? WeatherState.WaitingForSim
            : engine.TakenOverBy is not null ? WeatherState.LeftAlone
            : host.Data is null ? WeatherState.GettingWeather
            : engine.Air is null || host.Aircraft is null ? WeatherState.WaitingForFlight
            : WeatherState.Live;
        var status = new WeatherStatus(state)
        {
            ModelCycleUtc = host.Data?.Model.Later.CycleUtc,
            AddOnWorks = host.AddOnWorks,
            Problem = host.Problem,
        };
        if (host.Aircraft is not { } aircraft)
        {
            return status;
        }

        var here = GeoPoint.FromDegrees(aircraft.LatitudeDeg, aircraft.LongitudeDeg);
        var nearest = host.Data?.Reports.MinBy(r => r.Position.DistanceM(here));
        var fromDeg = Units.RadiansToDegrees(aircraft.AmbientWindFromRad);
        return status with
        {
            Nearest = nearest,
            NearestDistanceM = nearest?.Position.DistanceM(here) ?? 0,
            AtAircraft = $"wind {fromDeg:000} at {aircraft.AmbientWindMps / Units.MpsPerKnot:F0} kt, " +
                $"{aircraft.AmbientTemperatureK - Units.ZeroCelsiusK:F0} °C, {aircraft.SeaLevelPressurePa / Units.PascalsPerHectopascal:F0} hPa",
        };
    }

    /// <summary>One line per subject, for the window.</summary>
    public IReadOnlyList<(string Name, string Value)> Lines(DateTimeOffset now) =>
    [
        ("Nearest report", Nearest is null ? "–" : $"{Nearest.RawText}\n{NearestDistanceM / Units.MetresPerNauticalMile:F0} NM away, {Age(now - Nearest.ObservedUtc)} old"),
        ("At the aircraft", AtAircraft ?? "–"),
        ("Winds aloft", ModelCycleUtc is { } cycle ? $"GFS run of {cycle:ddd HH}Z" : "–"),
        ("Cloud add-on", AddOnWorks switch { true => "Working", false => "Not answering, so there is one cloud layer and P3D decides how high it reaches", null => State == WeatherState.Stopped ? "–" : "Waiting for its first answer" }),
        ("Problem", Problem.Length > 0 ? Problem.Split('\n')[0].Trim() : "None"),
    ];

    private static string Age(TimeSpan age) => age < TimeSpan.FromHours(2) ? $"{Math.Max(0, age.TotalMinutes):F0} min" : $"{age.TotalHours:F0} h";
}
