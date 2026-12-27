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

    // However long we were not told, a move further than an aircraft flies in this time is a new place.
    private static readonly TimeSpan LongestFlown = TimeSpan.FromSeconds(30);

    // After loading a flight the sim is still setting its own weather and busy with scenery.
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(5);

    // Beyond this the weather lags behind. Following faster would mean steps of more than 4 kt.
    private const double FastestSimRate = 4;

    private readonly ObservationEncoder encoder = new();
    private readonly Dictionary<string, Sent> sent = [];
    private readonly HashSet<string> missing = [];
    private IReadOnlyList<SurfaceReport>? reports;
    private ModelAtmosphere? model;
    private IReadOnlyList<Sigmet> sigmets = [];
    private StationPlan? plan;
    private WeatherColumn? air;
    private bool newData;
    private bool started;
    private bool paused;
    private bool inMenu;
    private bool settling;
    private bool topsAreOurs;
    private bool redrawClouds;
    private int places = VolumetricLayers.FewestPlaces;
    private DateTimeOffset? settledUtc;
    private DateTimeOffset steppedUtc;
    private DateTimeOffset plannedUtc;
    private GeoPoint position;

    /// <summary>Set when something else changed the sim's weather mode. We then leave the weather alone.</summary>
    public WeatherMode? TakenOverBy { get; private set; }

    /// <summary>Whether P3D cuts its volumetric clouds, see <see cref="CloudCut"/>. That can only change when it starts, so set it before <see cref="Restart"/>.</summary>
    public bool CloudsAreCut { get; set; }

    /// <summary>Stations the sim turned out not to have.</summary>
    public IReadOnlyCollection<string> MissingStations => missing;

    /// <summary>The smoothed air at the aircraft. Null until something was sent.</summary>
    public WeatherColumn? Air => air;

    private WeatherMode OurMode => strategy.GlobalMode ? WeatherMode.Global : WeatherMode.Custom;

    /// <summary>Gives it new weather data. Nothing is sent before the first call.</summary>
    public void Update(IReadOnlyList<SurfaceReport> newReports, ModelAtmosphere newModel, IReadOnlyList<Sigmet>? newSigmets = null) =>
        (reports, model, sigmets, newData) = (newReports, newModel, newSigmets ?? [], true);

    /// <summary>Forgets what was sent, because the sim has: it was restarted or loaded a flight. Keeps the data.</summary>
    public void Restart()
    {
        sent.Clear();
        (air, plan, TakenOverBy, started, paused, inMenu) = (null, null, null, false, false, false);
        (settling, settledUtc) = (true, null);
    }

    /// <summary>Tells it what the sim said.</summary>
    public void Handle(SimMessage message)
    {
        switch (message)
        {
            case SimException { Code: 14, Cause: SimCommand.SetObservation { Text: var text } } when !text.StartsWith(SingleField.StationId, StringComparison.Ordinal):
                // Choose others at once: a missing station leaves a gap in the weather.
                newData |= missing.Add(text[..text.IndexOf(' ', StringComparison.Ordinal)]);
                break;

            // Our own change is reported too, so only another mode means someone else did it.
            case WeatherModeChanged changed when started && changed.Mode != OurMode:
                TakenOverBy = changed.Mode;
                break;

            // The add-on starts anew with the sim, and says so when it does.
            case SimOpened:
                topsAreOurs = false;
                break;

            // Until now the sky was drawn with other tops, and P3D redraws it only when told twice.
            case CloudTopsChanged change:
                redrawClouds |= change.AreOurs != topsAreOurs && strategy.GlobalMode;
                topsAreOurs = change.AreOurs;
                break;

            case PauseChanged change:
                paused = change.Paused;
                break;
            case SimRunningChanged change:
                inMenu = !change.Running;
                break;
            case FlightLoaded:
                // Neither pause nor menus change with it. The sim reports those by themselves.
                var (wasPaused, wasInMenu) = (paused, inMenu);
                Restart();
                (paused, inMenu) = (wasPaused, wasInMenu);
                break;
        }
    }

    public IReadOnlyList<SimCommand> Step(DateTimeOffset now, AircraftState aircraft)
    {
        var elapsed = now - steppedUtc;
        if (reports is null || model is null || TakenOverBy is not null || (started && elapsed >= TimeSpan.Zero && elapsed < ShortestStep))
        {
            return [];
        }

        // Nobody flies through the air in these, so nothing may change. It goes on from where it was.
        if (paused || inMenu || aircraft.Slewing)
        {
            return [];
        }

        if (settling)
        {
            settledUtc ??= now + SettleTime;
            if (now < settledUtc && settledUtc - now <= SettleTime)
            {
                return [];
            }

            settling = false;
        }

        // The limits are for the time the aircraft lives in. A negative time means the PC's clock was set back.
        var simRate = Math.Clamp(aircraft.SimRate, 0, FastestSimRate);
        var stepS = Math.Clamp(elapsed.TotalSeconds, 0, LongestStep.TotalSeconds) * simRate;
        var flownS = Math.Clamp(elapsed.TotalSeconds, 0, LongestFlown.TotalSeconds) * Math.Max(aircraft.SimRate, 1);
        var before = position;
        position = GeoPoint.FromDegrees(aircraft.LatitudeDeg, aircraft.LongitudeDeg);
        var starting = air is null || position.DistanceM(before) > JumpM + (FastestAircraftMps * flownS);
        steppedUtc = now;
        if (starting || newData || now < plannedUtc || now - plannedUtc >= options.PositionCheck)
        {
            var field = new WeatherField(reports, model, now, sigmets);
            plan = strategy.Plan(new PlanRequest(field, position, aircraft.GroundAltitudeM, aircraft.AltitudeM, aircraft.HeadingTrueRad, now, starting, newData, missing.Contains, CloudsAreCut));
            (plannedUtc, newData) = (now, false);
        }

        air = starting ? plan!.Air : ColumnSmoother.Step(air!, plan!.Air, stepS, options.Limits);

        var commands = new List<SimCommand>();
        if (!started)
        {
            started = true;
            commands.Add(strategy.GlobalMode ? new SimCommand.SetModeGlobal() : new SimCommand.SetModeCustom());
            commands.Add(new SimCommand.SetDynamicUpdateRate(0));
            if (strategy.GlobalMode)
            {
                // The add-on that sets cloud tops could overtake the change of mode, so the weather waits a step.
                return commands;
            }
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
        var newClouds = old is null || (redrawClouds && station.Weather.Clouds.Count > 0) || !old.Column.Clouds.SequenceEqual(station.Weather.Clouds);
        var nearCopy = newClouds && strategy.AreVolumetric && old?.IsNearCopy != true;
        column = column with { Clouds = nearCopy ? VolumetricLayers.NearCopy(station.Weather.Clouds) : station.Weather.Clouds, HazeTopM = station.Weather.HazeTopM };
        if (!newClouds)
        {
            var apart = ColumnSmoother.SecondsApart(old!.Column, column, options.Limits);
            if (apart < (station.Follows ? WorthSendingNear : WorthSendingFar) && (!station.Follows || now - old.TimeUtc < SendAnywayAfter))
            {
                return;
            }
        }

        var text = encoder.Encode((column with { Clouds = strategy.ForText(column.Clouds) }).ToObservation(id));
        if (text == old?.Text && !newClouds)
        {
            return;
        }

        if (create)
        {
            var (latitudeDeg, longitudeDeg) = (station.Site.Position.LatitudeDeg, station.Site.Position.LongitudeDeg);
            commands.Add(new SimCommand.CreateStation(id, "P3D Live Weather", latitudeDeg, longitudeDeg, station.Site.ElevationM));
        }

        redrawClouds = false;
        commands.Add(new SimCommand.SetObservation(strategy.CloudMergeSeconds, text, ForAddOn(station.Weather.Clouds, nearCopy)));
        sent[id] = new Sent(column, text, now, nearCopy);
    }

    /// <summary>All layers with their tops, or none if this is not for our add-on. A clear sky needs no add-on.</summary>
    private IReadOnlyList<CloudLayer> ForAddOn(IReadOnlyList<CloudLayer> clouds, bool nearCopy)
    {
        if (!strategy.AreVolumetric || clouds.Count == 0)
        {
            return [];
        }

        places = Math.Max(places, clouds.Count);
        var layers = VolumetricLayers.WithLowTops(clouds);
        layers = CloudsAreCut ? VolumetricLayers.ForCut(layers) : layers;
        return VolumetricLayers.Fill(nearCopy ? VolumetricLayers.NearCopy(layers) : layers, places, nearCopy);
    }

    private sealed record Sent(WeatherColumn Column, string Text, DateTimeOffset TimeUtc, bool IsNearCopy);
}
