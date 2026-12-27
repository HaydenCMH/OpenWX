namespace Wx.Core;

/// <summary>An airport or other place that reports weather.</summary>
public sealed record StationSite(string Id, GeoPoint Position, double ElevationM);

/// <param name="Weather">Its own weather. If it follows, only the clouds of this are used.</param>
/// <param name="Follows">Near enough to be felt at the aircraft, so it carries the aircraft's smoothed air.</param>
/// <param name="Synthetic">Ours to create, where the sim has no station of its own.</param>
public sealed record PlannedStation(StationSite Site, WeatherColumn Weather, bool Follows, bool Synthetic = false);

/// <param name="Air">What the weather at the aircraft should be, counted from sea level.</param>
/// <param name="Stations">The most urgent first.</param>
public sealed record StationPlan(WeatherColumn Air, IReadOnlyList<PlannedStation> Stations);

/// <param name="Starting">The first plan, or the first after the aircraft jumped. Nothing need be kept from before.</param>
/// <param name="NewData">The METARs or the model changed since the last plan.</param>
/// <param name="IsMissing">Whether the sim said it has no such station.</param>
/// <param name="CloudsAreCut">Whether P3D's settings let it draw thin flat cloud.</param>
public sealed record PlanRequest(
    WeatherField Field,
    GeoPoint Position,
    double GroundAltitudeM,
    double AltitudeM,
    double HeadingTrueRad,
    DateTimeOffset Time,
    bool Starting,
    bool NewData,
    Func<string, bool> IsMissing,
    bool CloudsAreCut = false);

/// <summary>How the weather is spread over P3D's stations.</summary>
public interface IDepictionStrategy
{
    /// <summary>P3D's global mode, where GLOB is the weather everywhere. Otherwise its custom mode, with stations.</summary>
    bool GlobalMode { get; }

    /// <summary>In custom mode a merge of zero freezes the sim for half a second.</summary>
    uint CloudMergeSeconds { get; }

    /// <summary>
    /// Volumetric clouds. They are drawn one change behind, so each new sky needs a near-copy sent before it, and our
    /// add-on can set all their layers. <see cref="VolumetricLayers"/> has the rules.
    /// </summary>
    bool AreVolumetric { get; }

    /// <summary>The clouds to put in the weather string, which is all P3D gets without our add-on.</summary>
    IReadOnlyList<CloudLayer> ForText(IReadOnlyList<CloudLayer> clouds);

    StationPlan Plan(PlanRequest request);
}

public static class CloudChange
{
    private const double SmallBaseChangeM = 300;
    private const double SmallBaseChangeShare = 0.25;
    private const double SmallTopChangeM = 1000;

    /// <summary>Whether a pilot would notice the difference.</summary>
    public static bool IsNoticeable(IReadOnlyList<CloudLayer> from, IReadOnlyList<CloudLayer> to) =>
        from.Count != to.Count || from.Zip(to).Any(pair =>
        {
            var (a, b) = pair;
            return a.Type != b.Type
                || a.PrecipitationType != b.PrecipitationType
                || (a.PrecipitationType != PrecipitationType.None && a.PrecipitationRate != b.PrecipitationRate)
                || Math.Abs(a.Oktas - b.Oktas) >= 2
                || Math.Abs(a.BaseM - b.BaseM) > Math.Max(SmallBaseChangeM, SmallBaseChangeShare * a.BaseM)
                || Math.Abs((a.TopM - b.TopM) ?? 0) > SmallTopChangeM;
        });
}

/// <summary>
/// One weather state that follows the aircraft. For volumetric clouds, which show one sky everywhere. So the sky is a
/// blend of those reported around, and changes in small steps: any change is seen from horizon to horizon.
/// </summary>
public sealed class SingleField(EngineOptions options) : IDepictionStrategy
{
    public const string StationId = "GLOB";

    public static readonly StationSite Everywhere = new(StationId, default, 0);

    private const int CeilingOktas = 5;
    private const double StormAboveM = 200;

    // Haze seldom reaches higher than the air that the ground stirs. In steps, as the ground below changes all the time.
    private const double HazeAboveGroundM = 3000;
    private const double HazeStepM = 500;

    private readonly SteadyHazards hazards = new(options.PlanInterval);
    private IReadOnlyList<CloudLayer>? shown;
    private DateTimeOffset changedUtc;
    private bool changing;

    public bool GlobalMode => true;

    public uint CloudMergeSeconds => 0;

    public bool AreVolumetric => true;

    public IReadOnlyList<CloudLayer> ForText(IReadOnlyList<CloudLayer> clouds) => MainLayerLowest(clouds);

    public StationPlan Plan(PlanRequest request)
    {
        var target = request.Field.ColumnAt(request.Position, request.GroundAltitudeM, 0);
        target = target with
        {
            Clouds = VolumetricLayers.WithLight(request.Field.WithTops(
                request.Position,
                request.GroundAltitudeM,
                VolumetricLayers.WithGaps(request.Field.SkyFor(request.Position, request.GroundAltitudeM, request.AltitudeM - request.GroundAltitudeM))), request.CloudsAreCut),
            HazeTopM = Math.Ceiling((request.GroundAltitudeM + HazeAboveGroundM) / HazeStepM) * HazeStepM,
        };
        if (shown is null || request.Starting)
        {
            (shown, changedUtc, changing) = (target.Clouds, request.Time, false);
        }
        else if ((request.Time - changedUtc).Duration() >= options.CloudInterval && (changing || SkySteps.IsNoticeable(shown, target.Clouds)))
        {
            // Once begun it goes on to the end, or the sky would stay just short of what is reported.
            var next = SkySteps.Next(shown, target.Clouds);
            changing = !next.SequenceEqual(shown);
            if (changing)
            {
                (shown, changedUtc) = (next, request.Time);
            }
        }

        target = target with { Levels = Hazards.WithClouds(target.Levels, shown) };
        var full = hazards.Of(StationId, shown, request.Time, c => [.. request.Field.WithHazards(request.Position, request.GroundAltitudeM, 0, c).Select(l => l with { Turbulence = Turbulence.None })]);
        return new StationPlan(target, [new PlannedStation(Everywhere, target with { Clouds = full }, Follows: true)]);
    }

    /// <summary>
    /// Without our add-on we have only seen the lowest layer drawn, so make that the one that matters: the ceiling, as
    /// thick as anything above it, or the thickest layer if there is no ceiling. Thinner layers below it are left out.
    /// </summary>
    public static IReadOnlyList<CloudLayer> MainLayerLowest(IReadOnlyList<CloudLayer> clouds)
    {
        if (clouds.Count < 2)
        {
            return clouds;
        }

        var sorted = clouds.OrderBy(c => c.BaseM).ToArray();
        var main = sorted.FirstOrDefault(c => c.Oktas >= CeilingOktas) ?? sorted.MaxBy(c => c.Oktas)!;
        var below = sorted.Where(c => c.BaseM < main.BaseM).ToArray();
        var above = sorted.Where(c => c.BaseM >= main.BaseM && c != main);
        var wet = sorted.FirstOrDefault(c => c.PrecipitationType != PrecipitationType.None);
        var drawn = main with
        {
            Oktas = sorted.Max(c => c.Oktas),
            PrecipitationType = wet?.PrecipitationType ?? main.PrecipitationType,
            PrecipitationRate = wet?.PrecipitationRate ?? main.PrecipitationRate,
        };

        // Thunder comes from a storm cloud, wherever it is, so keep that just above.
        var storms = below.Where(c => c.Type == CloudType.CB).Select(c => c with { BaseM = main.BaseM + StormAboveM });
        return [drawn, .. storms, .. above];
    }
}

/// <summary>
/// The sim's own stations around the aircraft, each with its own clouds. For legacy clouds.
/// P3D blends only the three nearest stations of the map tile it is in, so a few of those carry the
/// aircraft's smoothed air. The others carry their own METAR, for ATIS and other traffic.
/// Creating a station freezes the sim for a moment and removing one for longer, so it creates one
/// for each tile that has none, ahead of the aircraft, and never removes any.
/// </summary>
public sealed class StationGrid(EngineOptions options, IReadOnlyList<StationSite> sites) : IDepictionStrategy
{
    // Three count. The rest are in reserve, so that a station is ready before it becomes one of the three.
    private const int FollowersPerTile = 6;
    private const double LookAheadM = 60_000;
    private const double LookAroundM = 25_000;

    private readonly Dictionary<string, StationSite> synthetic = [];
    private readonly Dictionary<string, IReadOnlyList<CloudLayer>> skies = [];
    private readonly SteadyHazards hazards = new(options.PlanInterval);
    private readonly ILookup<MapTile, StationSite> sitesByTile = sites.ToLookup(s => MapTile.Of(s.Position));
    private IReadOnlyList<PlannedStation> others = [];
    private DateTimeOffset chosenUtc;
    private GeoPoint chosenAt;

    public bool GlobalMode => false;

    public uint CloudMergeSeconds => 15;

    public bool AreVolumetric => false;

    public IReadOnlyList<CloudLayer> ForText(IReadOnlyList<CloudLayer> clouds) => clouds;

    public StationPlan Plan(PlanRequest request)
    {
        var air = request.Field.ColumnAt(request.Position, request.GroundAltitudeM, 0);
        var followers = Followers(request, air);
        if (request.Starting || request.NewData || request.Time - chosenUtc >= options.PlanInterval || request.Position.DistanceM(chosenAt) >= options.PlanDistanceM)
        {
            (chosenUtc, chosenAt) = (request.Time, request.Position);
            others =
            [
                .. sites.Where(s => !request.IsMissing(s.Id) && Math.Abs(s.Position.LatitudeRad - request.Position.LatitudeRad) * 6_400_000 < options.StationRadiusM)
                    .Select(s => (Site: s, DistanceM: s.Position.DistanceM(request.Position)))
                    .Where(s => s.DistanceM < options.StationRadiusM)
                    .OrderBy(s => s.DistanceM)
                    .Take(options.MaxStations)
                    .Select(s => new PlannedStation(s.Site, Weather(s.Site, request), Follows: false)),
            ];
        }

        var following = followers.Select(f => f.Site.Id).ToHashSet();
        return new StationPlan(air, [.. followers, .. others.Where(o => !following.Contains(o.Site.Id))]);
    }

    private List<PlannedStation> Followers(PlanRequest request, WeatherColumn air)
    {
        GeoPoint[] points =
        [
            request.Position,
            request.Position.Toward(request.HeadingTrueRad, LookAheadM),
            .. Enumerable.Range(0, 4).Select(i => request.Position.Toward(i * Math.PI / 2, LookAroundM)),
        ];
        var followers = new List<PlannedStation>();
        foreach (var point in points.DistinctBy(MapTile.Of))
        {
            var tile = MapTile.Of(point);
            var near = sitesByTile[tile].Where(s => !request.IsMissing(s.Id)).OrderBy(s => s.Position.DistanceM(point)).Take(FollowersPerTile).ToArray();
            followers.AddRange(near.Select(s => new PlannedStation(s, Weather(s, request), Follows: true)));
            if (near.Length == 0)
            {
                // One station is the whole tile's weather, so it shows the sky above the aircraft.
                var site = synthetic.GetValueOrDefault(tile.SyntheticId) ?? new StationSite(tile.SyntheticId, tile.Centre, 0);
                synthetic[site.Id] = site;
                var sky = hazards.Of(site.Id, Settle(site.Id, air.Clouds), request.Time, c => request.Field.WithHazards(request.Position, request.GroundAltitudeM, 0, c));
                followers.Add(new PlannedStation(site, air with { Clouds = sky }, Follows: true, Synthetic: true));
            }
        }

        return followers;
    }

    private WeatherColumn Weather(StationSite site, PlanRequest request)
    {
        var weather = request.Field.ColumnAt(site.Position, site.ElevationM, site.ElevationM);
        return weather with { Clouds = hazards.Of(site.Id, Settle(site.Id, weather.Clouds), request.Time, c => request.Field.WithHazards(site.Position, site.ElevationM, site.ElevationM, c)) };
    }

    /// <summary>Keeps a station's sky until the new one is noticeably different.</summary>
    private IReadOnlyList<CloudLayer> Settle(string id, IReadOnlyList<CloudLayer> clouds) =>
        skies.TryGetValue(id, out var shown) && !CloudChange.IsNoticeable(shown, clouds) ? shown : skies[id] = clouds;
}

/// <summary>
/// The map tiles P3D sorts weather stations into. Stations of other tiles do not count, however near.
/// See "How stations blend" in docs/sim-findings.md.
/// </summary>
public readonly record struct MapTile(int Row, int Column)
{
    private const double HeightDeg = 5.625;
    private const double WidthDeg = 7.5;
    private const int Rows = (int)(180 / HeightDeg);
    private const int Columns = (int)(360 / WidthDeg);

    public GeoPoint Centre => GeoPoint.FromDegrees(((Row + 0.5) * HeightDeg) - 90, ((Column + 0.5) * WidthDeg) - 180);

    /// <summary>No ICAO region uses Q. Each tile on earth has its own ID.</summary>
    public string SyntheticId
    {
        get
        {
            var number = (Row * Columns) + Column;
            return $"Q{(char)('A' + (number / 676))}{(char)('A' + (number / 26 % 26))}{(char)('A' + (number % 26))}";
        }
    }

    public static MapTile Of(GeoPoint point) => new(
        Math.Clamp((int)Math.Floor((point.LatitudeDeg + 90) / HeightDeg), 0, Rows - 1),
        (int)Math.Floor((point.LongitudeDeg + 180) / WidthDeg) % Columns);

    /// <summary>Whether two tiles are the same or touch.</summary>
    public bool Touches(MapTile other) =>
        Math.Abs(Row - other.Row) <= 1 && (Math.Abs(Column - other.Column) is <= 1 or Columns - 1);
}
