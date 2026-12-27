namespace Wx.Core;

/// <summary>
/// Estimates turbulence and icing, which no METAR says. Both are derived, not observed, except inside a SIGMET.
/// Turbulence is a number: 1 is light, 2 moderate, 3 heavy, as a pilot would call it. It gets a level only when sent, so
/// that it can change gradually.
/// </summary>
public static class Hazards
{
    public const double Heaviest = 3;

    // Ellrod and Knapp (1992): from 4 light to moderate turbulence, from 8 moderate, in 1e-7 per second squared.
    private const double EllrodUnit = 4e-7;
    private const double LowestShearLayerM = 4000;
    private const double ShearDepthM = 1000;
    private const double NeighbourM = 110_000;
    private const double FurthestNorthDeg = 85;

    // Without a SIGMET it does not get worse than moderate.
    private const double WorstDerived = 2.4;

    // Light from 20 kt of surface wind and moderate from 30, where the US issues its warnings for low-level turbulence.
    private const double CalmGroundKt = 15;
    private const double KtPerStep = 10;
    private const double RoughUpToM = 600;
    private const double SmoothFromM = 1800;

    private const double TowerDepthM = 2500;
    private const double FewestCount = 0.4;
    private const double DeepIcingM = 1500;
    private const double SampleM = 100;

    /// <summary>Clear-air turbulence at each height, from how the model's wind shears and stretches there.</summary>
    public static IReadOnlyList<double> ClearAir(Func<GeoPoint, AtmosphereProfile> profileAt, GeoPoint point, AtmosphereProfile here, IReadOnlyList<double> altitudesM)
    {
        if (Math.Abs(point.LatitudeDeg) > FurthestNorthDeg)
        {
            return [.. altitudesM.Select(_ => 0.0)];
        }

        var around = Enumerable.Range(0, 4).Select(i => profileAt(point.Toward(i * Math.PI / 2, NeighbourM))).ToArray();
        return [.. altitudesM.Select(h => h < LowestShearLayerM ? 0 : Math.Clamp((Ellrod(around, here, h) / EllrodUnit) - 0.5, 0, WorstDerived))];
    }

    /// <summary>The Ellrod index, version 1: vertical wind shear times the deformation of the flow.</summary>
    /// <param name="around">North, east, south and west, <see cref="NeighbourM"/> away.</param>
    private static double Ellrod(AtmosphereProfile[] around, AtmosphereProfile here, double altitudeM)
    {
        var (north, east, south, west) = (around[0].At(altitudeM).Wind, around[1].At(altitudeM).Wind, around[2].At(altitudeM).Wind, around[3].At(altitudeM).Wind);
        var stretching = ((east.UMps - west.UMps) - (north.VMps - south.VMps)) / (2 * NeighbourM);
        var shearing = ((east.VMps - west.VMps) + (north.UMps - south.UMps)) / (2 * NeighbourM);
        var (above, below) = (here.At(altitudeM + (ShearDepthM / 2)).Wind, here.At(altitudeM - (ShearDepthM / 2)).Wind);
        var vertical = new WindVector(above.UMps - below.UMps, above.VMps - below.VMps).SpeedMps / ShearDepthM;
        return vertical * Math.Sqrt((stretching * stretching) + (shearing * shearing));
    }

    /// <summary>Turbulence from wind over rough ground.</summary>
    /// <param name="gustExcessMps">How far gusts exceed the wind. Half of it counts.</param>
    public static double NearGround(double windMps, double gustExcessMps, double heightM)
    {
        var knots = (windMps + (gustExcessMps / 2)) / Units.MpsPerKnot;
        return Math.Clamp((knots - CalmGroundKt) / KtPerStep, 0, WorstDerived) * Math.Clamp((SmoothFromM - heightM) / (SmoothFromM - RoughUpToM), 0, 1);
    }

    /// <summary>
    /// What a SIGMET makes of the estimate. It warns of severe turbulence somewhere in a large area, not of an hour of
    /// it. So it is moderate all over, and worse only where the estimate agrees.
    /// </summary>
    public static double Warned(double turbulence) => Math.Min(Math.Max(turbulence + 1, 2), Heaviest);

    /// <summary>
    /// The level that feels like this. P3D's are much weaker than their names: in a light aircraft the peaks were 0.03 g
    /// at light, 0.05 at moderate, 0.13 at heavy and 0.2 at severe.
    /// </summary>
    public static Turbulence ToTurbulence(double intensity) => intensity switch
    {
        < 0.5 => Turbulence.None,
        < 1 => Turbulence.Light,
        < 1.75 => Turbulence.Moderate,
        < 2.5 => Turbulence.Heavy,
        _ => Turbulence.Severe,
    };

    /// <summary>
    /// Clouds' turbulence as part of the air at their heights. Our add-on cannot give it to the clouds themselves, since
    /// P3D drops it. The air is as rough between the clouds then, so few clouds count for less.
    /// </summary>
    /// <param name="clouds">With heights above sea level.</param>
    public static IReadOnlyList<AirLevel> WithClouds(IReadOnlyList<AirLevel> levels, IReadOnlyList<CloudLayer> clouds)
    {
        var rough = clouds.Where(c => RoughnessOf(c) > 0).ToArray();
        return rough.Length == 0 ? levels : [.. levels.Select((l, i) => l with { Turbulence = Math.Max(l.Turbulence, rough.Max(c => At(c, i))) })];

        double At(CloudLayer cloud, int i)
        {
            // P3D gives each height the turbulence of the nearest layer.
            var fromM = i == 0 ? 0 : (levels[i - 1].AltitudeM + levels[i].AltitudeM) / 2;
            var toM = i == levels.Count - 1 ? double.PositiveInfinity : (levels[i].AltitudeM + levels[i + 1].AltitudeM) / 2;
            var sharedM = Math.Min(toM, cloud.BaseM + DepthM(cloud)) - Math.Max(fromM, cloud.BaseM);
            return sharedM < Math.Min(toM - fromM, DepthM(cloud)) / 2 ? 0 : RoughnessOf(cloud) * (FewestCount + ((1 - FewestCount) * cloud.Oktas / 8));
        }
    }

    /// <summary>The same clouds with icing and turbulence.</summary>
    /// <param name="baseM">What the clouds' heights count from.</param>
    /// <param name="isWarned">Whether a SIGMET warns of icing at a height.</param>
    public static IReadOnlyList<CloudLayer> InClouds(IReadOnlyList<CloudLayer> clouds, double baseM, AtmosphereProfile profile, double surfaceTemperatureK, Func<double, bool> isWarned) =>
        [.. clouds.Select(c => c with { Turbulence = ToTurbulence(RoughnessOf(c)), Icing = IcingIn(c, baseM, profile, surfaceTemperatureK, isWarned) })];

    private static double RoughnessOf(CloudLayer cloud) => cloud.Type switch
    {
        CloudType.CB => Heaviest,
        CloudType.CU => DepthM(cloud) > TowerDepthM ? 2 : 1,
        _ => 0,
    };

    /// <summary>
    /// Ice forms on an aircraft where drops are below freezing but not yet ice: from 0 to -20 C, and most between
    /// -2 and -15. Heaped and deep cloud holds more water. Freezing rain is the worst that flat cloud brings.
    /// </summary>
    private static Icing IcingIn(CloudLayer cloud, double baseM, AtmosphereProfile profile, double surfaceTemperatureK, Func<double, bool> isWarned)
    {
        if (cloud.Type == CloudType.CI)
        {
            return Icing.None;
        }

        var (possibleM, likelyM, warned) = (0.0, 0.0, false);
        var bottomM = cloud.BaseM + baseM;
        for (var altitudeM = bottomM; altitudeM <= bottomM + DepthM(cloud); altitudeM += SampleM)
        {
            var celsius = profile.At(altitudeM).TemperatureK - Units.ZeroCelsiusK;
            possibleM += celsius is <= 0 and >= -20 ? SampleM : 0;
            likelyM += celsius is <= -2 and >= -15 ? SampleM : 0;
            warned |= celsius <= 0 && isWarned(altitudeM);
        }

        var freezingRain = cloud.PrecipitationType == PrecipitationType.Rain && surfaceTemperatureK < Units.ZeroCelsiusK;
        var icing = possibleM == 0 ? Icing.None
            : likelyM == 0 ? Icing.Trace
            : cloud.Type switch
            {
                CloudType.CB => Icing.Moderate,
                CloudType.CU => DepthM(cloud) > TowerDepthM ? Icing.Moderate : Icing.Light,
                _ => freezingRain || likelyM >= DeepIcingM ? Icing.Moderate : Icing.Light,
            };
        return !warned ? icing : icing == Icing.Moderate ? Icing.Severe : Icing.Moderate;
    }

    /// <summary>Where the top is not known, a usual depth.</summary>
    private static double DepthM(CloudLayer cloud) => cloud.TopM - cloud.BaseM ?? cloud.Type switch { CloudType.CB => 8000, CloudType.CU => 1500, _ => 1000 };
}

/// <summary>
/// Keeps the icing and turbulence of a sky for a while. They depend on the temperature, which drifts all the time,
/// and P3D redraws the clouds for every change.
/// </summary>
public sealed class SteadyHazards(TimeSpan interval)
{
    private readonly Dictionary<string, (IReadOnlyList<CloudLayer> Plain, IReadOnlyList<CloudLayer> Full, DateTimeOffset Time)> known = [];

    public IReadOnlyList<CloudLayer> Of(string id, IReadOnlyList<CloudLayer> clouds, DateTimeOffset time, Func<IReadOnlyList<CloudLayer>, IReadOnlyList<CloudLayer>> add)
    {
        var isKnown = known.TryGetValue(id, out var old);
        if (isKnown && old.Plain.SequenceEqual(clouds) && (time - old.Time).Duration() < interval)
        {
            return old.Full;
        }

        var full = add(clouds);
        full = isKnown && old.Full.SequenceEqual(full) ? old.Full : full;
        known[id] = (clouds, full, time);
        return full;
    }
}
