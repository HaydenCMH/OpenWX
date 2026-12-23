using Wx.Core;
using Wx.Sim;

namespace Wx.App;

/// <summary>
/// Decides what to send to the sim, one step a second. It has no clock, no random numbers and does no I/O:
/// the same data, positions and times always give the same commands. Not safe for two callers at once.
/// </summary>
public sealed class WeatherEngine(EngineOptions options, IDepictionStrategy strategy)
{
    // In seconds of change at the fastest allowed rate. Half a second is half a knot, which is half of what the string can show.
    private const double WorthSendingNear = 0.5;
    private const double WorthSendingFar = 2;

    private const double JumpM = 10_000;
    private const double FastestAircraftMps = 700;

    private static readonly TimeSpan SendAnywayAfter = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ShortestStep = TimeSpan.FromSeconds(0.9);
    private static readonly TimeSpan LongestStep = TimeSpan.FromSeconds(2);

    private readonly ObservationEncoder encoder = new();
    private readonly Dictionary<string, Sent> sent = [];
    private readonly HashSet<string> missing = [];
    private IReadOnlyList<SurfaceReport>? reports;
    private ModelAtmosphere? model;
    private StationPlan? plan;
    private WeatherColumn? air;
    private bool newData;
    private bool started;
    private DateTimeOffset steppedUtc;
    private DateTimeOffset plannedUtc;
    private GeoPoint position;

    /// <summary>Set when something else changed the sim's weather mode. We then leave the weather alone.</summary>
    public WeatherMode? TakenOverBy { get; private set; }

    /// <summary>Stations the sim turned out not to have.</summary>
    public IReadOnlyCollection<string> MissingStations => missing;

    /// <summary>The smoothed air at the aircraft. Null until something was sent.</summary>
    public WeatherColumn? Air => air;

    private WeatherMode OurMode => strategy.GlobalMode ? WeatherMode.Global : WeatherMode.Custom;

    /// <summary>Gives it new weather data. Nothing is sent before the first call.</summary>
    public void Update(IReadOnlyList<SurfaceReport> newReports, ModelAtmosphere newModel) => (reports, model, newData) = (newReports, newModel, true);

    /// <summary>Tells it what the sim said. Only missing stations and mode changes matter.</summary>
    public void Handle(SimMessage message)
    {
        switch (message)
        {
            case SimException { Code: 14, Cause: SimCommand.SetObservation { Text: var text } }:
                // Choose others at once: a missing station leaves a gap in the weather.
                newData |= missing.Add(text[..text.IndexOf(' ', StringComparison.Ordinal)]);
                break;

            // Our own change is reported too, so only another mode means someone else did it.
            case WeatherModeChanged changed when started && changed.Mode != OurMode:
                TakenOverBy = changed.Mode;
                break;
        }
    }

    public IReadOnlyList<SimCommand> Step(DateTimeOffset now, AircraftState aircraft)
    {
        if (reports is null || model is null || TakenOverBy is not null || (started && now - steppedUtc < ShortestStep))
        {
            return [];
        }

        var elapsed = now - steppedUtc;
        var before = position;
        position = GeoPoint.FromDegrees(aircraft.LatitudeDeg, aircraft.LongitudeDeg);
        var starting = air is null || position.DistanceM(before) > JumpM + (FastestAircraftMps * elapsed.TotalSeconds);
        steppedUtc = now;
        if (starting || newData || now - plannedUtc >= options.PositionCheck)
        {
            var field = new WeatherField(reports, model, now);
            plan = strategy.Plan(new PlanRequest(field, position, aircraft.GroundAltitudeM, aircraft.HeadingTrueRad, now, starting, newData, missing.Contains));
            (plannedUtc, newData) = (now, false);
        }

        air = starting ? plan!.Air : ColumnSmoother.Step(air!, plan!.Air, Math.Min(elapsed.TotalSeconds, LongestStep.TotalSeconds), options.Limits);

        var commands = new List<SimCommand>();
        if (!started)
        {
            started = true;
            commands.Add(strategy.GlobalMode ? new SimCommand.SetModeGlobal() : new SimCommand.SetModeCustom());
            commands.Add(new SimCommand.SetDynamicUpdateRate(0));
        }

        if (starting && !strategy.GlobalMode)
        {
            // Stations we do not know of show this. Setting it freezes the sim, so do it only now.
            commands.Add(new SimCommand.SetObservation(strategy.CloudMergeSeconds, encoder.Encode(air.ToObservation(SingleField.StationId))));
        }

        foreach (var station in plan.Stations)
        {
            Send(station, now, commands);
        }

        return commands;
    }

    private void Send(PlannedStation station, DateTimeOffset now, List<SimCommand> commands)
    {
        var id = station.Site.Id;
        var old = sent.GetValueOrDefault(id);
        var create = station.Synthetic && old is null;
        if (missing.Contains(id) || commands.Count + (create ? 2 : 1) > options.CallsPerSecond)
        {
            return;
        }

        var column = station.Follows ? air!.Rebase(station.Site.ElevationM) : station.Weather;
        var newClouds = old is null || !old.Column.Clouds.SequenceEqual(station.Weather.Clouds);
        var nearCopy = newClouds && strategy.CloudsNeedNearCopy && old?.IsNearCopy != true;
        column = column with { Clouds = nearCopy ? NearCopy(station.Weather.Clouds) : station.Weather.Clouds };
        if (!newClouds)
        {
            var apart = ColumnSmoother.SecondsApart(old!.Column, column, options.Limits);
            if (apart < (station.Follows ? WorthSendingNear : WorthSendingFar) && (!station.Follows || now - old.TimeUtc < SendAnywayAfter))
            {
                return;
            }
        }

        var text = encoder.Encode(column.ToObservation(id));
        if (text == old?.Text)
        {
            return;
        }

        if (create)
        {
            var (latitudeDeg, longitudeDeg) = (station.Site.Position.LatitudeDeg, station.Site.Position.LongitudeDeg);
            commands.Add(new SimCommand.CreateStation(id, "P3D Live Weather", latitudeDeg, longitudeDeg, station.Site.ElevationM));
        }

        commands.Add(new SimCommand.SetObservation(strategy.CloudMergeSeconds, text));
        sent[id] = new Sent(column, text, now, nearCopy);
    }

    /// <summary>A sky that differs from the real one just enough for P3D to notice.</summary>
    private static CloudLayer[] NearCopy(IReadOnlyList<CloudLayer> clouds) => clouds.Count == 0
        ? [new CloudLayer(CloudType.CI, 1, 39_000 * Units.MetresPerFoot)]
        : [clouds[0] with { BaseM = clouds[0].BaseM + (100 * Units.MetresPerFoot) }, .. clouds.Skip(1)];

    private sealed record Sent(WeatherColumn Column, string Text, DateTimeOffset TimeUtc, bool IsNearCopy);
}
