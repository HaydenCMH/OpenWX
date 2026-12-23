namespace Wx.Core;

/// <param name="Derived">What the METAR did not say and we filled in.</param>
public sealed record ConvertedMetar(SimObservation Observation, IReadOnlyList<string> Derived);

/// <summary>Expresses a METAR in the terms P3D understands.</summary>
public static class MetarConverter
{
    // A METAR stops counting at 10 km or 10 miles; this is a typical clear-air value.
    private const double UnlimitedVisibilityM = 50_000;
    private const double DefaultDewPointSpreadK = 10;
    private const double CirrusBaseM = 6000;

    public static ConvertedMetar Convert(Metar metar)
    {
        var derived = new List<string>();
        var weather = metar.Weather
            .Where(w => !w.Contains("VC", StringComparison.Ordinal))
            .Select(w => Resolve(w, metar.TemperatureK))
            .ToArray();
        var clouds = ToClouds(metar, weather, derived);

        var observation = new SimObservation(metar.StationId)
        {
            SurfaceWind = ToSurfaceWind(metar.Wind, derived),
            Visibility = metar.Visibility is null ? [] : [new VisibilityLayer(ToVisibilityM(metar.Visibility, derived))],
            Conditions = [.. weather.Select(ToSimSpelling)],
            Clouds = clouds,
            SkyClear = metar.Clouds is { Count: 0 },
            Temperatures = ToTemperature(metar, derived),
            PressurePa = metar.PressurePa,
        };
        return new ConvertedMetar(observation, derived);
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

    private static List<CloudLayer> ToClouds(Metar metar, string[] weather, List<string> derived)
    {
        var measured = (metar.Clouds ?? []).Where(c => c.BaseM is not null).ToArray();
        if (measured.Length == 0)
        {
            return [];
        }

        derived.Add("cloud types");
        var clouds = measured.Select(c => new CloudLayer(ToType(c), c.Oktas, c.BaseM!.Value, c.Convective == ConvectiveCloud.Cumulonimbus ? CloudTop.Anvil : CloudTop.Round)).ToList();

        // P3D draws precipitation from a cloud layer: storm cloud if there is one, else the thickest.
        if (weather.Select(ToPrecipitation).FirstOrDefault(p => p is not null) is { } precipitation)
        {
            var source = clouds.FindIndex(c => c.Type == CloudType.CB);
            if (source < 0)
            {
                source = clouds.IndexOf(clouds.MaxBy(c => c.Oktas)!);
            }

            clouds[source] = clouds[source] with { PrecipitationType = precipitation.Type, PrecipitationRate = precipitation.Rate };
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

    private static Precipitation? ToPrecipitation(string weather)
    {
        // Drifting and blowing snow is on the ground, not falling.
        if (weather.Contains("DR", StringComparison.Ordinal) || weather.Contains("BL", StringComparison.Ordinal))
        {
            return null;
        }

        PrecipitationType? type =
            Has("GR") || Has("GS") || Has("PL") ? PrecipitationType.Hail
            : Has("FZRA") || Has("FZDZ") ? PrecipitationType.FreezingRain
            : Has("SN") || Has("SG") || Has("IC") ? PrecipitationType.Snow
            : Has("RA") || Has("DZ") ? PrecipitationType.Rain
            : null;
        var rate = weather[0] switch
        {
            '-' => PrecipitationRate.Light,
            '+' => PrecipitationRate.Heavy,
            _ => PrecipitationRate.Moderate,
        };
        return type is null ? null : new Precipitation(type.Value, rate);

        bool Has(string code) => weather.Contains(code, StringComparison.Ordinal);
    }

    /// <summary>Automatic stations report UP when they cannot tell rain from snow.</summary>
    private static string Resolve(string weather, double? temperatureK) =>
        weather.Replace("UP", temperatureK <= Units.ZeroCelsiusK ? "SN" : "RA", StringComparison.Ordinal);

    /// <summary>P3D spells patches DC and ice pellets PE.</summary>
    private static string ToSimSpelling(string weather) =>
        weather.Replace("BC", "DC", StringComparison.Ordinal).Replace("PL", "PE", StringComparison.Ordinal);
}
