namespace Wx.Core;

/// <param name="Derived">What the METAR did not say and we filled in.</param>
/// <param name="LeftOut">Weather groups P3D cannot show. Fog and the like still act through visibility.</param>
public sealed record ConvertedMetar(SimObservation Observation, IReadOnlyList<string> Derived, IReadOnlyList<string> LeftOut);

/// <summary>
/// Expresses a METAR in the terms P3D understands. P3D ignores present-weather groups: it takes
/// precipitation from a cloud layer and all below it, thunder from a CB, and turns rain to freezing rain below 0 C.
/// </summary>
public static class MetarConverter
{
    // A METAR stops counting at 10 km or 10 miles; this is a typical clear-air value.
    private const double UnlimitedVisibilityM = 50_000;
    private const double DefaultDewPointSpreadK = 10;
    private const double CirrusBaseM = 6000;

    public static ConvertedMetar Convert(Metar metar)
    {
        var derived = new List<string>();

        // METARs list the main group first. Those with VC are only nearby.
        var here = metar.Weather.Where(w => !w.Contains("VC", StringComparison.Ordinal)).ToArray();
        var main = here.FirstOrDefault(w => ToPrecipitation(w, metar.TemperatureK) is not null);
        var thunder = here.FirstOrDefault(w => w.Contains("TS", StringComparison.Ordinal));
        var clouds = ToClouds(metar, main is null ? null : ToPrecipitation(main, metar.TemperatureK), thunder is not null, derived);
        string?[] shown = clouds.Count == 0 ? [] : [main, thunder];

        var observation = new SimObservation(metar.StationId)
        {
            SurfaceWind = ToSurfaceWind(metar.Wind, derived),
            Visibility = metar.Visibility is null ? [] : [new VisibilityLayer(ToVisibilityM(metar.Visibility, derived))],
            Clouds = clouds,
            SkyClear = metar.Clouds is { Count: 0 },
            Temperatures = ToTemperature(metar, derived),
            PressurePa = metar.PressurePa,
        };
        return new ConvertedMetar(observation, derived, [.. metar.Weather.Where(w => !shown.Contains(w))]);
    }

    private static SurfaceWind? ToSurfaceWind(MetarWind? wind, List<string> derived)
    {
        if (wind is null)
        {
            return null;
        }

        if (wind.FromRad is null && wind.SpeedMps > 0)
        {
            // Fusion will take this from the model; until then a light wind has to come from somewhere.
            derived.Add("wind direction (reported variable, north used)");
        }

        return new SurfaceWind(
            WindVector.FromDirection(wind.FromRad ?? 0, wind.SpeedMps),
            wind.GustMps,
            VariableFromRad: wind.VariableFromRad,
            VariableToRad: wind.VariableToRad);
    }

    private static double ToVisibilityM(MetarVisibility visibility, List<string> derived)
    {
        if (!visibility.IsAtLeast)
        {
            return visibility.DistanceM;
        }

        derived.Add("visibility beyond the reported minimum");
        return Math.Max(visibility.DistanceM, UnlimitedVisibilityM);
    }

    private static IReadOnlyList<TemperatureLayer> ToTemperature(Metar metar, List<string> derived)
    {
        if (metar.TemperatureK is not { } temperatureK)
        {
            return [];
        }

        if (metar.DewPointK is null)
        {
            derived.Add("dew point");
        }

        return [new TemperatureLayer(temperatureK, Math.Min(temperatureK, metar.DewPointK ?? temperatureK - DefaultDewPointSpreadK))];
    }

    private static List<CloudLayer> ToClouds(Metar metar, Precipitation? precipitation, bool thunder, List<string> derived)
    {
        var measured = (metar.Clouds ?? []).Where(c => c.BaseM is not null).ToArray();
        if (measured.Length == 0)
        {
            return [];
        }

        derived.Add("cloud types");
        var clouds = measured.Select(c => new CloudLayer(ToType(c), c.Oktas, c.BaseM!.Value, c.Convective == ConvectiveCloud.Cumulonimbus ? CloudTop.Anvil : CloudTop.Round)).ToList();

        // Storm cloud if there is one, else the thickest.
        var source = clouds.FindIndex(c => c.Type == CloudType.CB);
        if (source < 0)
        {
            source = clouds.IndexOf(clouds.MaxBy(c => c.Oktas)!);
        }

        if (thunder)
        {
            clouds[source] = clouds[source] with { Type = CloudType.CB, Top = CloudTop.Anvil };
        }

        if (precipitation is not null)
        {
            // P3D draws no rain under a dry layer, whatever falls from the ones above it.
            var baseM = clouds[source].BaseM;
            clouds = [.. clouds.Select(c => c.BaseM <= baseM ? c with { PrecipitationType = precipitation.Type, PrecipitationRate = precipitation.Rate } : c)];
        }

        return clouds;
    }

    private static CloudType ToType(MetarCloud cloud) => cloud switch
    {
        { Convective: ConvectiveCloud.Cumulonimbus } => CloudType.CB,
        { Convective: ConvectiveCloud.ToweringCumulus } => CloudType.CU,
        { BaseM: >= CirrusBaseM } => CloudType.CI,
        { Oktas: <= 4 } => CloudType.CU,
        _ => CloudType.ST,
    };

    private sealed record Precipitation(PrecipitationType Type, PrecipitationRate Rate);

    private static Precipitation? ToPrecipitation(string weather, double? temperatureK)
    {
        // Drifting and blowing snow is on the ground, not falling.
        if (weather.Contains("DR", StringComparison.Ordinal) || weather.Contains("BL", StringComparison.Ordinal))
        {
            return null;
        }

        // The kind named first is the heavier one. Hail and ice pellets fall as rain in P3D whatever we send.
        var snowAt = First("SN", "SG", "IC");
        var rainAt = First("RA", "DZ", "GR", "GS", "PL");
        if (weather.Contains("UP", StringComparison.Ordinal))
        {
            // Automatic stations report UP when they cannot tell rain from snow.
            (snowAt, rainAt) = temperatureK <= Units.ZeroCelsiusK ? (0, int.MaxValue) : (int.MaxValue, 0);
        }

        if (snowAt == rainAt)
        {
            return null;
        }

        var drizzle = weather.Contains("DZ", StringComparison.Ordinal) && !weather.Contains("RA", StringComparison.Ordinal);
        var rate = weather[0] switch
        {
            '-' => drizzle ? PrecipitationRate.VeryLight : PrecipitationRate.Light,
            '+' => drizzle ? PrecipitationRate.Moderate : PrecipitationRate.Heavy,
            _ => drizzle ? PrecipitationRate.Light : PrecipitationRate.Moderate,
        };
        return new Precipitation(snowAt < rainAt ? PrecipitationType.Snow : PrecipitationType.Rain, rate);

        int First(params string[] codes) =>
            codes.Select(c => weather.IndexOf(c, StringComparison.Ordinal)).Where(i => i >= 0).DefaultIfEmpty(int.MaxValue).Min();
    }
}
