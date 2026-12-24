namespace Wx.Core;

/// <summary>
/// The weather above one station, on heights that are the same for every station and never change.
/// That lets each value be smoothed on its own and columns be compared.
/// </summary>
public sealed record WeatherColumn
{
    /// <summary>P3D holds the surface wind up to here above the station, then goes linearly to the first layer.</summary>
    public const double SurfaceLayerM = 304;

    // P3D puts the bottom of the haze this far below the station, whatever we ask, and counts its depth from there.
    private const double HazeStartsBelowM = 1500;

    // Layers this close above the surface layer would only add a kink.
    private const double SmallestStepM = 100;

    /// <summary>
    /// Above sea level. P3D takes no more than <see cref="ObservationEncoder.MaxLayers"/>, so they are close
    /// together only where METARs blend into the model, and around jet streams, whose peak a coarse step would cut off.
    /// </summary>
    public static IReadOnlyList<double> LevelsM { get; } =
        [600, 900, 1200, 1600, 2000, 2500, 3000, 4000, 5000, 6500, 8000, 9000, 9750, 10_500, 11_250, 12_000, 13_000, 14_500, 16_000];

    /// <summary>What P3D counts the station's heights from. Zero for GLOB.</summary>
    public required double BaseM { get; init; }

    public required WindVector SurfaceWind { get; init; }

    /// <summary>How far gusts exceed the surface wind.</summary>
    public double GustExcessMps { get; init; }

    /// <summary>Up to <see cref="SurfaceLayerM"/>. See <see cref="Hazards"/> for the scale.</summary>
    public double SurfaceTurbulence { get; init; }

    public required double SurfaceTemperatureK { get; init; }

    public required double SurfaceDewPointK { get; init; }

    public required double PressurePa { get; init; }

    public required double VisibilityM { get; init; }

    /// <summary>Lowest first, with bases above <see cref="BaseM"/>. Empty means clear.</summary>
    public IReadOnlyList<CloudLayer> Clouds { get; init; } = [];

    /// <summary>P3D fills the air with haze up to the lowest cloud. If that is higher than this, the haze ends here. Null leaves it to P3D.</summary>
    public double? HazeTopM { get; init; }

    /// <summary>One for each of <see cref="LevelsM"/>.</summary>
    public required IReadOnlyList<AirLevel> Levels { get; init; }

    /// <summary>The air as P3D will show it at a height above sea level.</summary>
    public AirLevel At(double altitudeM)
    {
        var below = new AirLevel(BaseM, SurfaceWind, SurfaceTemperatureK, SurfaceDewPointK);
        if (altitudeM <= BaseM)
        {
            return below with { AltitudeM = altitudeM };
        }

        foreach (var above in Used())
        {
            if (altitudeM <= above.AltitudeM)
            {
                // Wind starts to change at the top of the surface layer, temperature at the ground.
                var windFromM = below.AltitudeM == BaseM ? BaseM + SurfaceLayerM : below.AltitudeM;
                var windWeight = Math.Clamp((altitudeM - windFromM) / (above.AltitudeM - windFromM), 0, 1);
                var weight = (altitudeM - below.AltitudeM) / (above.AltitudeM - below.AltitudeM);
                return new AirLevel(
                    altitudeM,
                    WindVector.Lerp(below.Wind, above.Wind, windWeight),
                    double.Lerp(below.TemperatureK, above.TemperatureK, weight),
                    double.Lerp(below.DewPointK, above.DewPointK, weight));
            }

            below = above;
        }

        return below with { AltitudeM = altitudeM };
    }

    /// <summary>
    /// The same air, but with exactly this temperature at a height between two layers, where P3D would show a value on
    /// the straight line between them. Both layers take part of the difference, the nearer one more.
    /// </summary>
    public WeatherColumn Through(double altitudeM, double temperatureK, double dewPointK)
    {
        var used = Used().ToArray();
        var next = Array.FindIndex(used, l => l.AltitudeM >= altitudeM);
        if (altitudeM <= BaseM || next < 0)
        {
            return this;
        }

        var lowerM = next == 0 ? BaseM : used[next - 1].AltitudeM;
        var share = (altitudeM - lowerM) / (used[next].AltitudeM - lowerM);
        var now = At(altitudeM);
        var scale = 1 / ((share * share) + ((1 - share) * (1 - share)));
        var (offK, offDewPointK) = (scale * (temperatureK - now.TemperatureK), scale * (dewPointK - now.DewPointK));
        var surfacePart = next == 0 ? 1 - share : 0;
        var surfaceK = SurfaceTemperatureK + (surfacePart * offK);
        return this with
        {
            SurfaceTemperatureK = surfaceK,
            SurfaceDewPointK = Math.Min(surfaceK, SurfaceDewPointK + (surfacePart * offDewPointK)),
            Levels =
            [
                .. Levels.Select(l =>
                {
                    var part = l.AltitudeM == used[next].AltitudeM ? share : next > 0 && l.AltitudeM == lowerM ? 1 - share : 0;
                    var layerK = l.TemperatureK + (part * offK);
                    return part == 0 ? l : l with { TemperatureK = layerK, DewPointK = Math.Min(layerK, l.DewPointK + (part * offDewPointK)) };
                }),
            ],
        };
    }

    /// <summary>The same air seen from a station at another height. Clouds stay where they are, but not below ground.</summary>
    public WeatherColumn Rebase(double baseM)
    {
        var surface = At(baseM);
        return this with
        {
            BaseM = baseM,
            SurfaceWind = surface.Wind,
            SurfaceTemperatureK = surface.TemperatureK,
            SurfaceDewPointK = surface.DewPointK,
            Clouds = [.. Clouds.Select(c => c with { BaseM = Math.Max(0, c.BaseM + BaseM - baseM) })],
        };
    }

    public SimObservation ToObservation(string stationId)
    {
        var used = Used().ToArray();
        var surface = Hazards.ToTurbulence(SurfaceTurbulence);
        return new SimObservation(stationId)
        {
            SurfaceWind = new SurfaceWind(SurfaceWind, GustExcessMps > 0 ? SurfaceWind.SpeedMps + GustExcessMps : null, surface == Turbulence.None ? null : SurfaceLayerM, surface),
            TurbulentWinds = [.. used.Select(l => new TurbulentWindLayer(l.AltitudeM - BaseM, l.Wind, Hazards.ToTurbulence(l.Turbulence), WindShear.Gradual))],
            Visibility = [new VisibilityLayer(VisibilityM, DepthM: HazeDepthM)],
            Clouds = Clouds,
            SkyClear = Clouds.Count == 0,
            Temperatures =
            [
                new TemperatureLayer(SurfaceTemperatureK, SurfaceDewPointK),
                .. used.Select(l => new TemperatureLayer(l.TemperatureK, l.DewPointK, l.AltitudeM - BaseM)),
            ],
            PressurePa = PressurePa,
        };
    }

    private double? HazeDepthM => HazeTopM is { } topM && Clouds.Count > 0 && Clouds.Min(c => c.BaseM) + BaseM > topM ? topM - BaseM + HazeStartsBelowM : null;

    private IEnumerable<AirLevel> Used() => Levels.Where(l => l.AltitudeM > BaseM + SurfaceLayerM + SmallestStepM);
}
