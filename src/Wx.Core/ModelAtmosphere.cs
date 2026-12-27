namespace Wx.Core;

/// <summary>The air at one height, from the weather model.</summary>
/// <param name="AltitudeM">Above sea level.</param>
/// <param name="CloudCover">Share of the sky covered at this height, from 0 to 1.</param>
/// <param name="Turbulence">Ours, not the model's. See <see cref="Hazards"/> for the scale.</param>
public sealed record AirLevel(double AltitudeM, WindVector Wind, double TemperatureK, double DewPointK, double CloudCover = 0, double Turbulence = 0);

/// <param name="Levels">From the lowest up.</param>
/// <param name="SurfaceWind">10 m above ground.</param>
public sealed record AtmosphereProfile(IReadOnlyList<AirLevel> Levels, WindVector SurfaceWind, double SeaLevelPressurePa)
{
    /// <summary>Interpolates by height. Beyond either end it repeats the last level.</summary>
    public AirLevel At(double altitudeM)
    {
        if (altitudeM <= Levels[0].AltitudeM)
        {
            return Levels[0] with { AltitudeM = altitudeM };
        }

        for (var i = 1; i < Levels.Count; i++)
        {
            var (below, above) = (Levels[i - 1], Levels[i]);
            if (altitudeM <= above.AltitudeM)
            {
                var weight = (altitudeM - below.AltitudeM) / (above.AltitudeM - below.AltitudeM);
                return new AirLevel(
                    altitudeM,
                    WindVector.Lerp(below.Wind, above.Wind, weight),
                    double.Lerp(below.TemperatureK, above.TemperatureK, weight),
                    double.Lerp(below.DewPointK, above.DewPointK, weight),
                    double.Lerp(below.CloudCover, above.CloudCover, weight));
            }
        }

        return Levels[^1] with { AltitudeM = altitudeM };
    }
}

/// <summary>One model forecast hour, for the whole world or a part of it.</summary>
public sealed class ModelState
{
    private readonly IReadOnlyList<PressureLevel> levels;
    private readonly GribMessage surfaceU;
    private readonly GribMessage surfaceV;
    private readonly GribMessage seaLevelPressure;

    /// <exception cref="FormatException">A field is absent, or the fields do not belong together.</exception>
    public ModelState(IReadOnlyList<GribMessage> messages, IReadOnlyList<int> levelsHpa)
    {
        surfaceU = Find(GribVariable.WindUMps, GribSurface.AboveGround, 10);
        surfaceV = Find(GribVariable.WindVMps, GribSurface.AboveGround, 10);
        seaLevelPressure = Find(GribVariable.SeaLevelPressurePa, GribSurface.SeaLevel, 0);
        levels =
        [
            .. levelsHpa.Select(hpa => new PressureLevel(
                OnLevel(GribVariable.HeightM, hpa),
                OnLevel(GribVariable.TemperatureK, hpa),
                OnLevel(GribVariable.RelativeHumidityPercent, hpa),
                OnLevel(GribVariable.WindUMps, hpa),
                OnLevel(GribVariable.WindVMps, hpa),
                OnLevel(GribVariable.CloudCoverPercent, hpa))),
        ];

        GribMessage OnLevel(GribVariable variable, int hpa) => Find(variable, GribSurface.Pressure, hpa * Units.PascalsPerHectopascal);

        GribMessage Find(GribVariable variable, GribSurface surface, double level)
        {
            var found = messages.FirstOrDefault(m => m.Variable == variable && m.Surface == surface && Math.Abs(m.Level - level) < 0.01)
                ?? throw new FormatException($"The model data has no {variable} at {surface} {level}.");
            return found.Grid == messages[0].Grid && found.ValidUtc == messages[0].ValidUtc && found.CycleUtc == messages[0].CycleUtc
                ? found
                : throw new FormatException("The model data mixes grids or times.");
        }
    }

    public DateTimeOffset CycleUtc => seaLevelPressure.CycleUtc;

    public DateTimeOffset ValidUtc => seaLevelPressure.ValidUtc;

    /// <summary>The profile at a point, interpolated between the four grid points around it.</summary>
    public AtmosphereProfile ProfileAt(GeoPoint point)
    {
        var grid = seaLevelPressure.Grid;
        var row = Math.Clamp((grid.NorthDeg - point.LatitudeDeg) / grid.RowStepDeg, 0, grid.Rows - 1);
        var top = Math.Min((int)row, grid.Rows - 2);
        var south = row - top;

        // On a world grid the last column borders on the first. On a part of one, stay inside its edges.
        var around = 360 / grid.ColumnStepDeg;
        var column = (point.LongitudeDeg - grid.WestDeg) / grid.ColumnStepDeg;
        column -= Math.Floor(column / around) * around;
        var wraps = grid.Columns >= around - 0.5;
        if (!wraps && column > grid.Columns - 1)
        {
            column = column - (grid.Columns - 1) < around - column ? grid.Columns - 1 : 0;
        }

        var left = (int)column % grid.Columns;
        var right = wraps ? (left + 1) % grid.Columns : Math.Min(left + 1, grid.Columns - 1);
        var east = column - Math.Floor(column);

        return new AtmosphereProfile(
            [
                .. levels.Select(level => new AirLevel(
                    Value(level.Height),
                    new WindVector(Value(level.WindU), Value(level.WindV)),
                    Value(level.Temperature),
                    Humidity.DewPointK(Value(level.Temperature), Value(level.RelativeHumidity) / 100),
                    Math.Clamp(Value(level.CloudCover) / 100, 0, 1)))
                    .OrderBy(level => level.AltitudeM),
            ],
            new WindVector(Value(surfaceU), Value(surfaceV)),
            Value(seaLevelPressure));

        double Value(GribMessage field) => double.Lerp(
            double.Lerp(field.Values[(top * grid.Columns) + left], field.Values[(top * grid.Columns) + right], east),
            double.Lerp(field.Values[((top + 1) * grid.Columns) + left], field.Values[((top + 1) * grid.Columns) + right], east),
            south);
    }

    private sealed record PressureLevel(GribMessage Height, GribMessage Temperature, GribMessage RelativeHumidity, GribMessage WindU, GribMessage WindV, GribMessage CloudCover);
}

/// <summary>The model between two forecast hours. Outside them it holds the nearer one.</summary>
public sealed record ModelAtmosphere(ModelState Earlier, ModelState Later)
{
    public AtmosphereProfile ProfileAt(GeoPoint point, DateTimeOffset time)
    {
        var span = Later.ValidUtc - Earlier.ValidUtc;
        var weight = span > TimeSpan.Zero ? Math.Clamp((time - Earlier.ValidUtc) / span, 0, 1) : 0;
        var (a, b) = (Earlier.ProfileAt(point), Later.ProfileAt(point));
        return new AtmosphereProfile(
            [
                .. a.Levels.Zip(b.Levels, (x, y) => new AirLevel(
                    double.Lerp(x.AltitudeM, y.AltitudeM, weight),
                    WindVector.Lerp(x.Wind, y.Wind, weight),
                    double.Lerp(x.TemperatureK, y.TemperatureK, weight),
                    double.Lerp(x.DewPointK, y.DewPointK, weight),
                    double.Lerp(x.CloudCover, y.CloudCover, weight))),
            ],
            WindVector.Lerp(a.SurfaceWind, b.SurfaceWind, weight),
            double.Lerp(a.SeaLevelPressurePa, b.SeaLevelPressurePa, weight));
    }
}

public static class Humidity
{
    /// <summary>Dew point over water, by the Magnus formula with the WMO's coefficients (17.62 and 243.12 C).</summary>
    /// <param name="relativeHumidity">From 0 to 1. Below 1% counts as 1%, since a dew point needs some moisture.</param>
    public static double DewPointK(double temperatureK, double relativeHumidity)
    {
        var celsius = temperatureK - Units.ZeroCelsiusK;
        var gamma = Math.Log(Math.Clamp(relativeHumidity, 0.01, 1)) + (17.62 * celsius / (243.12 + celsius));
        return (243.12 * gamma / (17.62 - gamma)) + Units.ZeroCelsiusK;
    }

    /// <summary>From 0 to 1, over water: the inverse of <see cref="DewPointK"/>.</summary>
    public static double Relative(double temperatureK, double dewPointK) => VapourPressurePa(dewPointK) / VapourPressurePa(temperatureK);

    /// <summary>Kilograms of water vapour per kilogram of dry air, when saturated at this temperature.</summary>
    public static double MixingRatio(double dewPointK, double pressurePa)
    {
        var vapourPa = VapourPressurePa(dewPointK);
        return 0.622 * vapourPa / Math.Max(pressurePa - vapourPa, 1);
    }

    private static double VapourPressurePa(double dewPointK)
    {
        var celsius = dewPointK - Units.ZeroCelsiusK;
        return 611.2 * Math.Exp(17.62 * celsius / (243.12 + celsius));
    }
}
