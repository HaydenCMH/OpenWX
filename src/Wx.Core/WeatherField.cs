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

    /// <summary>Clouds are not averaged. They come from one METAR this close, or from the model.</summary>
    private const double CloudReachM = 100_000;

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
    private readonly (SurfaceReport Report, double Freshness)[] reports;

    public WeatherField(IReadOnlyList<SurfaceReport> reports, ModelAtmosphere model, DateTimeOffset time)
    {
        this.model = model;
        this.time = time;

        // Without its height a report's temperature and cloud cannot be placed.
        this.reports =
        [
            .. reports.Where(r => r.ElevationM is not null)
                .Select(r => (r, 1 - Math.Clamp((time - r.ObservedUtc - FreshFor) / FadeFor, 0, 1)))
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
        return new WeatherColumn
        {
            BaseM = baseM,
            SurfaceWind = surface.Wind,
            GustExcessMps = Math.Max(0, Mean(r => r.Metar.Wind is { } w ? Math.Max(0, (w.GustMps ?? 0) - w.SpeedMps) : null, 0)),
            SurfaceTemperatureK = surface.TemperatureK,
            SurfaceDewPointK = surface.DewPointK,
            PressurePa = Mean(r => r.Metar.PressurePa, profile.SeaLevelPressurePa),
            VisibilityM = visibilityM,
            Clouds = Clouds(near, profile, elevationM, baseM),
            Levels = [.. WeatherColumn.LevelsM.Select(At)],
        };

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

    /// <summary>The METAR that gives the clouds here. Null when they are derived from the model.</summary>
    public SurfaceReport? CloudSource(GeoPoint point) => CloudReport(Near(point));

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
            var clouds = MetarConverter.Convert(report.Metar).Observation.Clouds;
            return [.. clouds.Select(c => c with { BaseM = Math.Max(0, c.BaseM + report.ElevationM!.Value - baseM) })];
        }

        return DeriveClouds(profile, elevationM, baseM);
    }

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
