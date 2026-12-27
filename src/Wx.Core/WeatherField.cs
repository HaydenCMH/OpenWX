namespace Wx.Core;

/// <summary>
/// The fused weather: what it is like at any place and height at one time.
/// Surface weather comes from METARs, weighted by distance and age, and gives way to the model
/// where they are far or old. Winds aloft always come from the model.
/// </summary>
public sealed class WeatherField
{
    /// <summary>METARs further than this do not count.</summary>
    private const double ReachM = 300_000;

    /// <summary>At this distance a METAR and the model count the same.</summary>
    private const double ModelDistanceM = 150_000;

    /// <summary>Clouds come from METARs this close, or from the model. A station's own are those of one METAR.</summary>
    private const double CloudReachM = 100_000;

    // For a sky that is the same everywhere: this close to an airport and this low, it is that airport's alone.
    private const double AtAirportM = 9_000;
    private const double AwayFromAirportM = 19_000;
    private const double LowM = 900;

    // From this high, a pilot sees so far that no airport counts much more than another.
    private const double HighM = 3_000;
    private const double SeenFromLowM = 1_000;
    private const double SeenFromHighM = 40_000;

    // Nearer than this a METAR is simply here.
    private const double SmallestDistanceM = 100;
    private const double UnlimitedVisibilityM = 50_000;
    private const double StandardLapseKPerM = 0.0065;
    private const double HighCloudM = 6000;
    private const double MiddleCloudM = 2000;
    private const double CloudyCover = 0.2;
    private const double LowestCloudM = 60;

    private static readonly TimeSpan FreshFor = TimeSpan.FromHours(3);
    private static readonly TimeSpan FadeFor = TimeSpan.FromHours(3);

    private readonly ModelAtmosphere model;
    private readonly DateTimeOffset time;
    private readonly IReadOnlyList<Sigmet> sigmets;
    private readonly (SurfaceReport Report, double Freshness)[] reports;

    public WeatherField(IReadOnlyList<SurfaceReport> reports, ModelAtmosphere model, DateTimeOffset time, IReadOnlyList<Sigmet>? sigmets = null)
    {
        this.sigmets = sigmets ?? [];
        this.model = model;
        this.time = time;

        // Without its height a report's temperature and cloud cannot be placed.
        this.reports =
        [
            .. reports.Where(r => r.ElevationM is not null)
                .Select(r => (r, Freshness(r)))
                .Where(r => r.Item2 > 0),
        ];
    }

    /// <param name="groundM">Height of the ground here, used where no METAR is near.</param>
    /// <param name="baseM">What the column's heights count from: the station's elevation, or zero for GLOB.</param>
    public WeatherColumn ColumnAt(GeoPoint point, double groundM, double baseM)
    {
        var near = Near(point);
        var profile = model.ProfileAt(point, time);
        const double ModelWeight = 1 / (ModelDistanceM * ModelDistanceM);

        var elevationM = Mean(r => r.ElevationM, groundM);
        var air = profile.At(elevationM);
        var wind = new WindVector(
            Mean(r => Wind(r.Metar, profile)?.UMps, profile.SurfaceWind.UMps),
            Mean(r => Wind(r.Metar, profile)?.VMps, profile.SurfaceWind.VMps));
        var temperatureK = Mean(r => r.Metar.TemperatureK is { } k ? k + (StandardLapseKPerM * (r.ElevationM!.Value - elevationM)) : null, air.TemperatureK);
        var spreadK = Mean(r => r.Metar.TemperatureK - r.Metar.DewPointK, air.TemperatureK - air.DewPointK);
        var visibilityM = Math.Exp(Mean(r => r.Metar.Visibility is { } v ? Math.Log(v.IsAtLeast ? UnlimitedVisibilityM : Math.Max(v.DistanceM, 50)) : null, Math.Log(UnlimitedVisibilityM)));

        AirLevel At(double altitudeM) => StationWeather.Blend(wind, temperatureK, temperatureK - Math.Max(0, spreadK), elevationM, profile, altitudeM);

        var surface = At(baseM);
        var gustExcessMps = Math.Max(0, Mean(r => r.Metar.Wind is { } w ? Math.Max(0, (w.GustMps ?? 0) - w.SpeedMps) : null, 0));
        var warnings = SigmetsAt(point).Where(s => s.Hazard != SigmetHazard.Icing).ToArray();
        var clearAir = Hazards.ClearAir(p => model.ProfileAt(p, time), point, profile, WeatherColumn.LevelsM);
        var column = new WeatherColumn
        {
            BaseM = baseM,
            SurfaceWind = surface.Wind,
            GustExcessMps = gustExcessMps,
            SurfaceTurbulence = Turbulence(elevationM, 0),
            SurfaceTemperatureK = surface.TemperatureK,
            SurfaceDewPointK = surface.DewPointK,
            PressurePa = Mean(r => r.Metar.PressurePa, profile.SeaLevelPressurePa),
            VisibilityM = visibilityM,
            Clouds = Clouds(near, profile, elevationM, baseM),
            Levels = [.. WeatherColumn.LevelsM.Select((h, i) => At(h) with { Turbulence = Turbulence(h, clearAir[i]) })],
        };

        // GLOB counts from the sea, so the ground is somewhere between two layers. There it has to be what is reported.
        return column.Through(elevationM, temperatureK, temperatureK - Math.Max(0, spreadK));

        double Turbulence(double altitudeM, double inClearAir)
        {
            var estimate = Math.Max(inClearAir, Hazards.NearGround(wind.SpeedMps, gustExcessMps, altitudeM - elevationM));
            return warnings.Any(s => s.Reaches(Math.Max(altitudeM, 0))) ? Hazards.Warned(estimate) : estimate;
        }

        double Mean(Func<SurfaceReport, double?> value, double modelValue)
        {
            var (sum, total) = (modelValue * ModelWeight, ModelWeight);
            foreach (var (report, _, weight) in near)
            {
                if (value(report) is { } reported)
                {
                    sum += reported * weight;
                    total += weight;
                }
            }

            return sum / total;
        }
    }

    /// <summary>Estimates how high these clouds reach here. Their heights must count from sea level.</summary>
    public IReadOnlyList<CloudLayer> WithTops(GeoPoint point, double groundM, IReadOnlyList<CloudLayer> clouds) =>
        clouds.Count == 0 ? clouds : CloudTops.Add(clouds, model.ProfileAt(point, time), groundM);

    /// <summary>The warnings in force here, at any height.</summary>
    public IEnumerable<Sigmet> SigmetsAt(GeoPoint point) => sigmets.Where(s => s.Covers(point, time));

    /// <summary>Estimates icing and turbulence in these clouds.</summary>
    /// <param name="baseM">What their heights count from.</param>
    public IReadOnlyList<CloudLayer> WithHazards(GeoPoint point, double groundM, double baseM, IReadOnlyList<CloudLayer> clouds)
    {
        if (clouds.Count == 0)
        {
            return clouds;
        }

        var profile = model.ProfileAt(point, time);
        var warnings = SigmetsAt(point).Where(s => s.Hazard == SigmetHazard.Icing).ToArray();
        var surfaceK = Near(point).Where(n => n.Report.Metar.TemperatureK is not null).OrderByDescending(n => n.Weight).FirstOrDefault().Report?.Metar.TemperatureK ?? profile.At(groundM).TemperatureK;
        return Hazards.InClouds(clouds, baseM, profile, surfaceK, h => warnings.Any(s => s.Reaches(h)));
    }

    /// <summary>The METAR that gives the clouds here. Null when they are derived from the model.</summary>
    public SurfaceReport? CloudSource(GeoPoint point) => CloudReport(Near(point));

    /// <summary>The one sky that suits an aircraft here best. Heights are above sea level, and there are no tops yet.</summary>
    /// <param name="heightM">The aircraft's, above the ground.</param>
    public IReadOnlyList<CloudLayer> SkyFor(GeoPoint point, double groundM, double heightM)
    {
        var sources = SkySources(point, heightM);
        return sources.Count == 0
            ? DeriveClouds(model.ProfileAt(point, time), groundM, 0)
            : SkyBlend.Of([.. sources.Select(s => (CloudsOf(s.Report, 0), s.Share))]);
    }

    /// <summary>The METARs that sky is made of, and how much each counts, the most important first. None if it is from the model.</summary>
    public IReadOnlyList<(SurfaceReport Report, double Share)> SkySources(GeoPoint point, double heightM)
    {
        var near = Near(point).Where(n => n.DistanceM < CloudReachM && HasSky(n.Report.Metar)).OrderBy(n => n.DistanceM).ToArray();
        if (near.Length == 0)
        {
            return [];
        }

        var high = Math.Clamp((heightM - LowM) / (HighM - LowM), 0, 1);
        var away = Math.Clamp((near[0].DistanceM - AtAirportM) / (AwayFromAirportM - AtAirportM), 0, 1);
        var seenM = double.Lerp(SeenFromLowM, SeenFromHighM, high);
        var others = Math.Max(Math.Max(high, away), 1 - Freshness(near[0].Report));
        var weights = near.Select((n, i) =>
        {
            var edge = 1 - (n.DistanceM / CloudReachM * (n.DistanceM / CloudReachM));
            return (n.Report, Weight: Freshness(n.Report) * edge * edge / ((n.DistanceM * n.DistanceM) + (seenM * seenM)) * (i == 0 ? 1 : others));
        }).ToArray();
        var total = weights.Sum(w => w.Weight);
        return [.. weights.Where(w => w.Weight > 0).Select(w => (w.Report, w.Weight / total)).OrderByDescending(w => w.Item2)];
    }

    private double Freshness(SurfaceReport report) => 1 - Math.Clamp((time - report.ObservedUtc - FreshFor) / FadeFor, 0, 1);

    private List<(SurfaceReport Report, double DistanceM, double Weight)> Near(GeoPoint point)
    {
        var near = new List<(SurfaceReport, double, double)>();
        foreach (var (report, freshness) in reports)
        {
            // A degree of latitude is 111 km everywhere, so this skips most of the world cheaply.
            if (Math.Abs(report.Position.LatitudeDeg - point.LatitudeDeg) > ReachM / 111_000)
            {
                continue;
            }

            var distanceM = Math.Max(point.DistanceM(report.Position), SmallestDistanceM);
            if (distanceM < ReachM)
            {
                // The second factor brings the weight to zero at the edge without a step.
                var edge = 1 - (distanceM / ReachM * (distanceM / ReachM));
                near.Add((report, distanceM, freshness * edge * edge / (distanceM * distanceM)));
            }
        }

        return near;
    }

    private static WindVector? Wind(Metar metar, AtmosphereProfile profile) =>
        metar.Wind is { } wind ? WindVector.FromDirection(wind.FromRad ?? profile.SurfaceWind.FromRad, wind.SpeedMps) : null;

    private static SurfaceReport? CloudReport(List<(SurfaceReport Report, double DistanceM, double Weight)> near) =>
        near.Where(n => n.DistanceM < CloudReachM && HasSky(n.Report.Metar)).OrderByDescending(n => n.Weight).FirstOrDefault().Report;

    // An empty list is a clear sky. A list with no measured base says nothing we can use.
    private static bool HasSky(Metar metar) => metar.Clouds is { } clouds && (clouds.Count == 0 || clouds.Any(c => c.BaseM is not null));

    private static IReadOnlyList<CloudLayer> Clouds(List<(SurfaceReport Report, double DistanceM, double Weight)> near, AtmosphereProfile profile, double elevationM, double baseM)
    {
        if (CloudReport(near) is { } report)
        {
            return CloudsOf(report, baseM);
        }

        return DeriveClouds(profile, elevationM, baseM);
    }

    private static IReadOnlyList<CloudLayer> CloudsOf(SurfaceReport report, double baseM) =>
        [.. MetarConverter.Convert(report.Metar).Observation.Clouds.Select(c => c with { BaseM = Math.Max(0, c.BaseM + report.ElevationM!.Value - baseM) })];

    /// <summary>Turns each run of cloudy model levels into a layer, at most one low, one middle and one high.</summary>
    private static List<CloudLayer> DeriveClouds(AtmosphereProfile profile, double elevationM, double baseM)
    {
        var layers = new List<CloudLayer>();
        double? bottomM = null;
        var cover = 0.0;
        foreach (var level in profile.Levels.Append(new AirLevel(double.MaxValue, default, 0, 0)))
        {
            if (level.AltitudeM < elevationM + LowestCloudM)
            {
                continue;
            }

            if (level.CloudCover >= CloudyCover)
            {
                bottomM ??= level.AltitudeM;
                cover = Math.Max(cover, level.CloudCover);
            }
            else if (bottomM is { } baseAltitudeM)
            {
                var oktas = Math.Clamp((int)Math.Round(cover * 8), 1, 8);
                var type = baseAltitudeM >= HighCloudM ? CloudType.CI : oktas <= 4 ? CloudType.CU : CloudType.ST;
                layers.Add(new CloudLayer(type, oktas, baseAltitudeM - baseM));
                (bottomM, cover) = (null, 0);
            }
        }

        return
        [
            .. layers.GroupBy(l => (l.BaseM + baseM) switch { >= HighCloudM => 2, >= MiddleCloudM => 1, _ => 0 })
                .OrderBy(g => g.Key)
                .Select(g => g.MaxBy(l => l.Oktas)!),
        ];
    }
}
