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

    // Layers nearer than this look like one deck.
    private const double SameDeckM = 300;
    private const double GapBelowStormM = 30;
    private const double LeastStormAboveDeckM = 1500;

    private const double GravityMps2 = 9.80665;
    private const double DryAirJPerKgK = 287.05;
    private const double HeatCapacityJPerKgK = 1004;
    private const double VaporisationJPerKg = 2.501e6;
    private const double WaterToAir = 0.622;

    /// <summary>
    /// Gives each layer a top, and joins layers that touch into the lower one: P3D draws only the lowest,
    /// so that one has to be as deep as the whole deck.
    /// </summary>
    /// <param name="clouds">Lowest first.</param>
    /// <param name="groundM">Where the air that feeds a storm comes from.</param>
    public static IReadOnlyList<CloudLayer> Add(IReadOnlyList<CloudLayer> clouds, AtmosphereProfile profile, double groundM)
    {
        var layers = new List<CloudLayer>();
        foreach (var cloud in clouds)
        {
            var layer = cloud with { TopM = TopM(cloud, profile, groundM) };
            if (layers.Count == 0 || layers[^1].TopM + SameDeckM < layer.BaseM)
            {
                layers.Add(layer);
            }
            else if (layer.Type == CloudType.CB && layers[^1].Type != CloudType.CB)
            {
                // A storm stays a layer of its own, or there would be no thunder. It stands on the deck, as layers may not overlap.
                var deck = layers[^1];
                var topM = Math.Max(layer.TopM!.Value, deck.BaseM + GapBelowStormM + LeastStormAboveDeckM + ThinnestRainM);
                var deckTopM = Math.Min(deck.TopM!.Value, topM - LeastStormAboveDeckM - GapBelowStormM);
                layers[^1] = deck with { TopM = deckTopM };
                layers.Add(layer with { BaseM = deckTopM + GapBelowStormM, TopM = topM });
            }
            else
            {
                layers[^1] = layers[^1] with { TopM = Math.Max(layers[^1].TopM!.Value, layer.TopM!.Value) };
            }
        }

        return layers;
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
