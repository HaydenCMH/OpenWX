namespace Wx.Core;

/// <summary>
/// Estimates how high clouds reach, which no METAR says. Heights here are above sea level.
/// Layers end where the model's air turns dry; storms where rising surface air is no longer warmer than its surroundings.
/// </summary>
public static class CloudTops
{
    private const double StepM = 100;

    // A METAR's cloud need not start exactly where the model turns moist, and thin dry sheets do not end a cloud.
    private const double DryAtBaseM = 600;
    private const double DryWithinM = 300;

    // Air this humid holds cloud. Over ice it takes less, as the humidity here is counted over water.
    private const double CloudyWhenWarm = 0.88;
    private const double CloudyWhenCold = 0.68;
    private const double WarmK = Units.ZeroCelsiusK - 5;
    private const double ColdK = Units.ZeroCelsiusK - 45;

    // Rain and snow need some depth of cloud to form.
    private const double ThinnestRainM = 1500;
    private const double ThinnestStormM = 6000;
    private const double HighestStormM = 16_500;

    private const double SameLayerM = 60;
    private const double GapM = 30;
    private const double LeastStormAboveDeckM = 1500;

    private const double GravityMps2 = 9.80665;
    private const double DryAirJPerKgK = 287.05;
    private const double HeatCapacityJPerKgK = 1004;
    private const double VaporisationJPerKg = 2.501e6;
    private const double WaterToAir = 0.622;

    /// <summary>
    /// Gives each layer a top. Layers may not overlap, so each ends below the next. A storm goes on above the layers
    /// it grows through, as a second storm layer.
    /// </summary>
    /// <param name="groundM">Where the air that feeds a storm comes from.</param>
    public static IReadOnlyList<CloudLayer> Add(IReadOnlyList<CloudLayer> clouds, AtmosphereProfile profile, double groundM)
    {
        var layers = new List<CloudLayer>();
        foreach (var cloud in clouds.OrderBy(c => c.BaseM))
        {
            if (layers.Count > 0 && cloud.BaseM - layers[^1].BaseM < SameLayerM)
            {
                layers[^1] = Join(layers[^1], cloud);
            }
            else
            {
                layers.Add(cloud);
            }
        }

        layers = [.. layers.Select(c => c with { TopM = TopM(c, profile, groundM) })];

        // Thinner cloud reported inside a deck, by an airport where the deck is not, is part of it and must not end it.
        for (var i = 0; i + 1 < layers.Count;)
        {
            var (deck, above) = (layers[i], layers[i + 1]);
            if (deck.Type == CloudType.ST && above.Type != CloudType.CB && above.Oktas < deck.Oktas && above.BaseM < deck.TopM)
            {
                layers.RemoveAt(i + 1);
            }
            else
            {
                i++;
            }
        }

        var stormAt = layers.FindIndex(c => c.Type == CloudType.CB);
        var stormTopM = stormAt < 0 ? 0 : layers[stormAt].TopM!.Value;
        for (var i = 0; i < layers.Count - 1; i++)
        {
            layers[i] = layers[i] with { TopM = Math.Min(layers[i].TopM!.Value, layers[i + 1].BaseM - GapM) };
        }

        // The first layer above the storm's own is where it was cut.
        var last = layers.FindLastIndex(c => c.BaseM < stormTopM);
        if (stormAt >= 0 && last > stormAt && layers[last].Type != CloudType.CB && stormTopM - layers[last].TopM > LeastStormAboveDeckM)
        {
            layers.Insert(last + 1, layers[stormAt] with { BaseM = layers[last].TopM!.Value + GapM, TopM = stormTopM });
        }

        return layers;
    }

    private static CloudLayer Join(CloudLayer low, CloudLayer high)
    {
        var kind = high.Type == CloudType.CB || (low.Type != CloudType.CB && high.Oktas > low.Oktas) ? high : low;
        var wet = low.PrecipitationType != PrecipitationType.None ? low : high;
        return kind with { BaseM = low.BaseM, Oktas = Math.Max(low.Oktas, high.Oktas), PrecipitationType = wet.PrecipitationType, PrecipitationRate = wet.PrecipitationRate };
    }

    private static double TopM(CloudLayer cloud, AtmosphereProfile profile, double groundM)
    {
        if (cloud.Type == CloudType.CB)
        {
            return Math.Max(cloud.BaseM + ThinnestStormM, StormTopM(profile, groundM));
        }

        var (thinnestM, thickestM) = cloud.Type switch
        {
            CloudType.CU => (600, 4000),
            CloudType.CI => (300, 3000),
            _ => (300, 9000),
        };
        if (cloud.PrecipitationType != PrecipitationType.None)
        {
            thinnestM = Math.Max(thinnestM, (int)ThinnestRainM);
        }

        return cloud.BaseM + Math.Clamp(MoistTopM(cloud.BaseM, profile, thickestM) - cloud.BaseM, thinnestM, thickestM);
    }

    private static double MoistTopM(double baseM, AtmosphereProfile profile, double thickestM)
    {
        var (topM, allowedM) = (baseM, DryAtBaseM);
        for (var altitudeM = baseM; altitudeM <= baseM + thickestM && altitudeM - topM <= allowedM; altitudeM += StepM)
        {
            var air = profile.At(altitudeM);
            var cold = Math.Clamp((WarmK - air.TemperatureK) / (WarmK - ColdK), 0, 1);
            if (Humidity.Relative(air.TemperatureK, air.DewPointK) >= double.Lerp(CloudyWhenWarm, CloudyWhenCold, cold))
            {
                (topM, allowedM) = (altitudeM, DryWithinM);
            }
        }

        return topM;
    }

    /// <summary>The highest place where air lifted from the ground is still warmer than the air around it. The ground, if nowhere.</summary>
    public static double StormTopM(AtmosphereProfile profile, double groundM)
    {
        var ground = profile.At(groundM);
        var (parcelK, topM) = (ground.TemperatureK, groundM);
        var pressurePa = profile.SeaLevelPressurePa * Math.Exp(-GravityMps2 * groundM / (DryAirJPerKgK * ground.TemperatureK));
        var mixingRatio = Humidity.MixingRatio(ground.DewPointK, pressurePa);
        for (var altitudeM = groundM + StepM; altitudeM <= HighestStormM; altitudeM += StepM)
        {
            var aroundK = profile.At(altitudeM).TemperatureK;
            pressurePa *= Math.Exp(-GravityMps2 * StepM / (DryAirJPerKgK * aroundK));
            var saturated = Humidity.MixingRatio(parcelK, pressurePa);
            parcelK -= (saturated <= mixingRatio ? MoistLapseKPerM(parcelK, saturated) : GravityMps2 / HeatCapacityJPerKgK) * StepM;
            if (parcelK > aroundK)
            {
                topM = altitudeM;
            }
        }

        return topM;
    }

    /// <summary>How fast rising air cools while its water condenses (the AMS Glossary's moist-adiabatic lapse rate).</summary>
    public static double MoistLapseKPerM(double temperatureK, double mixingRatio) =>
        GravityMps2 * (1 + (VaporisationJPerKg * mixingRatio / (DryAirJPerKgK * temperatureK)))
        / (HeatCapacityJPerKgK + (VaporisationJPerKg * VaporisationJPerKg * mixingRatio * WaterToAir / (DryAirJPerKgK * temperatureK * temperatureK)));
}
