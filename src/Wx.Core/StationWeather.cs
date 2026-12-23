namespace Wx.Core;

/// <summary>Joins an airport's METAR to the model's winds and temperatures above it.</summary>
public static class StationWeather
{
    /// <summary>Above ground: all METAR up to here. P3D's own surface wind layer is this deep too.</summary>
    public const double BlendStartM = 1000 * Units.MetresPerFoot;

    /// <summary>Above ground: all model from here up.</summary>
    public const double BlendEndM = 3000 * Units.MetresPerFoot;

    // Closer than this to the top of the blend, a model level adds nothing.
    private const double SmallestStepM = 100;

    public static ConvertedMetar Build(SurfaceReport report, AtmosphereProfile profile)
    {
        if (report.ElevationM is not { } elevationM)
        {
            // Layers are given above the station, so without its height they cannot be placed.
            return MetarConverter.Convert(report.Metar);
        }

        var derived = new List<string>();
        var metar = Fill(report.Metar, profile, elevationM, derived);
        var surface = MetarConverter.Convert(metar);
        var ground = profile.At(elevationM);
        var surfaceWind = WindVector.FromDirection(metar.Wind!.FromRad ?? 0, metar.Wind.SpeedMps);

        double[] heightsM =
        [
            (BlendStartM + BlendEndM) / 2,
            BlendEndM,
            .. profile.Levels.Select(l => l.AltitudeM - elevationM).Where(h => h > BlendEndM + SmallestStepM),
        ];
        var winds = new List<TurbulentWindLayer>();
        var temperatures = new List<TemperatureLayer>(surface.Observation.Temperatures);
        foreach (var heightM in heightsM)
        {
            var model = profile.At(elevationM + heightM);
            var weight = Math.Clamp((heightM - BlendStartM) / (BlendEndM - BlendStartM), 0, 1);
            winds.Add(new TurbulentWindLayer(heightM, WindVector.Lerp(surfaceWind, model.Wind, weight), Turbulence.None, WindShear.Gradual));

            // Carry the METAR's difference from the model upward, fading out over the blend.
            var temperatureK = model.TemperatureK + ((1 - weight) * (metar.TemperatureK!.Value - ground.TemperatureK));
            var dewPointK = model.DewPointK + ((1 - weight) * (metar.DewPointK!.Value - ground.DewPointK));
            temperatures.Add(new TemperatureLayer(temperatureK, Math.Min(temperatureK, dewPointK), heightM));
        }

        return surface with
        {
            Observation = surface.Observation with { TurbulentWinds = winds, Temperatures = temperatures },
            Derived = [.. derived, .. surface.Derived],
        };
    }

    /// <summary>Takes from the model what the METAR left out, except visibility and cloud.</summary>
    private static Metar Fill(Metar metar, AtmosphereProfile profile, double elevationM, List<string> derived)
    {
        if (metar.Wind is not { } wind)
        {
            derived.Add("surface wind (model)");
            wind = new MetarWind(profile.SurfaceWind.FromRad, profile.SurfaceWind.SpeedMps, null, null, null);
        }
        else if (wind.FromRad is null && wind.SpeedMps > 0)
        {
            derived.Add("wind direction (reported variable, model used)");
            wind = wind with { FromRad = profile.SurfaceWind.FromRad };
        }

        if (metar.PressurePa is null)
        {
            derived.Add("pressure (model)");
        }

        var ground = profile.At(elevationM);
        if (metar.TemperatureK is null)
        {
            derived.Add("temperature (model)");
        }
        else if (metar.DewPointK is null)
        {
            derived.Add("dew point (model)");
        }

        var temperatureK = metar.TemperatureK ?? ground.TemperatureK;
        return metar with
        {
            Wind = wind,
            PressurePa = metar.PressurePa ?? profile.SeaLevelPressurePa,
            TemperatureK = temperatureK,
            DewPointK = metar.DewPointK ?? temperatureK - (ground.TemperatureK - ground.DewPointK),
        };
    }
}
