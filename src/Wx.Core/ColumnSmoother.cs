namespace Wx.Core;

/// <summary>Moves a column toward another, value by value, no faster than the limits allow.</summary>
public static class ColumnSmoother
{
    /// <summary>How many seconds the whole change needs at full speed. Clouds do not count, as P3D merges them, nor does turbulence, which is sent along with the rest.</summary>
    public static double SecondsApart(WeatherColumn from, WeatherColumn to, RateLimits limits)
    {
        var seconds = Math.Max(Wind(from.SurfaceWind, to.SurfaceWind), Math.Abs(to.GustExcessMps - from.GustExcessMps) / limits.WindMps);
        seconds = Math.Max(seconds, Temperature(from.SurfaceTemperatureK, to.SurfaceTemperatureK));
        seconds = Math.Max(seconds, Temperature(from.SurfaceDewPointK, to.SurfaceDewPointK));
        seconds = Math.Max(seconds, Math.Abs(to.PressurePa - from.PressurePa) / limits.PressurePa);
        seconds = Math.Max(seconds, Math.Abs(Math.Log(to.VisibilityM / from.VisibilityM)) / limits.VisibilityLog);
        for (var i = 0; i < from.Levels.Count; i++)
        {
            var (a, b) = (from.Levels[i], to.Levels[i]);
            seconds = Math.Max(seconds, Math.Max(Wind(a.Wind, b.Wind), Math.Max(Temperature(a.TemperatureK, b.TemperatureK), Temperature(a.DewPointK, b.DewPointK))));
        }

        return seconds;

        double Wind(WindVector a, WindVector b) => new WindVector(b.UMps - a.UMps, b.VMps - a.VMps).SpeedMps / limits.WindMps;

        double Temperature(double a, double b) => Math.Abs(b - a) / limits.TemperatureK;
    }

    /// <summary>The column after changing for this many seconds. Clouds stay as they are.</summary>
    public static WeatherColumn Step(WeatherColumn from, WeatherColumn to, double seconds, RateLimits limits)
    {
        return to with
        {
            SurfaceWind = Wind(from.SurfaceWind, to.SurfaceWind),
            GustExcessMps = Toward(from.GustExcessMps, to.GustExcessMps, limits.WindMps),
            SurfaceTurbulence = Toward(from.SurfaceTurbulence, to.SurfaceTurbulence, limits.Turbulence),
            SurfaceTemperatureK = Temperature(from.SurfaceTemperatureK, to.SurfaceTemperatureK),
            SurfaceDewPointK = Temperature(from.SurfaceDewPointK, to.SurfaceDewPointK),
            PressurePa = Toward(from.PressurePa, to.PressurePa, limits.PressurePa),
            VisibilityM = Math.Exp(Toward(Math.Log(from.VisibilityM), Math.Log(to.VisibilityM), limits.VisibilityLog)),
            Clouds = from.Clouds,
            Levels =
            [
                .. from.Levels.Zip(to.Levels, (a, b) => new AirLevel(
                    b.AltitudeM, Wind(a.Wind, b.Wind), Temperature(a.TemperatureK, b.TemperatureK), Temperature(a.DewPointK, b.DewPointK), Turbulence: Toward(a.Turbulence, b.Turbulence, limits.Turbulence))),
            ],
        };

        double Toward(double a, double b, double perSecond) => a + Math.Clamp(b - a, -perSecond * seconds, perSecond * seconds);

        double Temperature(double a, double b) => Toward(a, b, limits.TemperatureK);

        WindVector Wind(WindVector a, WindVector b)
        {
            var apartMps = new WindVector(b.UMps - a.UMps, b.VMps - a.VMps).SpeedMps;
            return apartMps <= limits.WindMps * seconds ? b : WindVector.Lerp(a, b, limits.WindMps * seconds / apartMps);
        }
    }
}
