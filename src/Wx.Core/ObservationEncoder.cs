using System.Text;

namespace Wx.Core;

public enum NegativeStyle { Minus, LetterM }

/// <summary>
/// Turns a <see cref="SimObservation"/> into the string P3D's WeatherSetObservation takes.
/// The only place that knows how to write that format.
/// </summary>
public sealed class ObservationEncoder(NegativeStyle negativeTemperatures = NegativeStyle.Minus)
{
    public const int MaxLength = 2000;

    /// <summary>
    /// The most wind or temperature layers above the surface. With more temperatures P3D overwrites the surface
    /// temperature, and with more winds it loses the sections that follow. It raises no exception.
    /// </summary>
    public const int MaxLayers = 19;

    /// <exception cref="ArgumentException">The observation cannot be expressed as a valid string.</exception>
    public string Encode(SimObservation observation)
    {
        if (Math.Max(observation.TurbulentWinds.Count, observation.Temperatures.Count(t => t.AltitudeM is not null)) > MaxLayers)
        {
            throw new ArgumentException($"{observation.StationId}: more than {MaxLayers} wind or temperature layers.", nameof(observation));
        }

        if (observation.Aloft.Count > 0 && observation.TurbulentWinds.Count > 0)
        {
            throw new ArgumentException("Use one winds-aloft form, not both.", nameof(observation));
        }

        if (observation.StationId.Length is < 3 or > 4 || !observation.StationId.All(char.IsAsciiLetterOrDigit))
        {
            throw new ArgumentException($"Bad station ID '{observation.StationId}'.", nameof(observation));
        }

        var text = new StringBuilder(observation.StationId).Append(" 000000Z");

        if (observation.SurfaceWind is { } surface)
        {
            AppendSurfaceWind(text, surface);
        }

        foreach (var layer in observation.TurbulentWinds)
        {
            text.Append($" {Wind(layer.Wind)}KT&A{Round(layer.AltitudeM)}{(char)layer.Turbulence}{(char)layer.Shear}");
        }

        foreach (var layer in observation.Visibility)
        {
            AppendVisibility(text, layer);
        }

        foreach (var condition in observation.Conditions)
        {
            text.Append(' ').Append(condition);
        }

        foreach (var cloud in observation.Clouds)
        {
            AppendCloud(text, cloud);
        }

        if (observation.SkyClear && observation.Clouds.Count == 0)
        {
            text.Append(" CLR");
        }

        foreach (var layer in observation.Temperatures)
        {
            text.Append($" {Celsius(layer.TemperatureK)}/{Celsius(layer.DewPointK)}");
            if (layer.AltitudeM is { } altitudeM)
            {
                text.Append($"&A{Round(altitudeM)}");
            }
        }

        if (observation.PressurePa is { } pressurePa)
        {
            text.Append($" A{Round(pressurePa / Units.PascalsPerInchHg * 100):D4}");
        }

        if (observation.Aloft.Count > 0)
        {
            text.Append(" @@@");
            foreach (var layer in observation.Aloft)
            {
                var (directionDeg, speedKt) = DirectionAndSpeed(layer.Wind);
                text.Append($" {HundredsOfFeet(layer.TopAltitudeM)} {Celsius(layer.TemperatureK)} {directionDeg} {speedKt} |");
            }
        }

        if (text.Length > MaxLength)
        {
            throw new ArgumentException($"{observation.StationId}: {text.Length} characters exceeds the {MaxLength} limit. Drop layers first.", nameof(observation));
        }

        return text.ToString();
    }

    private static void AppendSurfaceWind(StringBuilder text, SurfaceWind surface)
    {
        text.Append(' ').Append(Wind(surface.Wind));
        if (surface.GustMps is { } gustMps && Knots(gustMps) > Knots(surface.Wind.SpeedMps))
        {
            text.Append($"G{Knots(gustMps):D2}");
        }

        text.Append("KT");
        if (surface.DepthM is { } depthM)
        {
            text.Append($"&D{Round(depthM)}{(char)surface.Turbulence}{(char)surface.Shear}");
        }

        if (surface is { VariableFromRad: { } fromRad, VariableToRad: { } toRad })
        {
            text.Append($" {Degrees(fromRad):D3}V{Degrees(toRad):D3}");
        }
    }

    private static void AppendVisibility(StringBuilder text, VisibilityLayer layer)
    {
        text.Append(layer.VisibilityM < 9999.5
            ? $" {Round(layer.VisibilityM):D4}NDV"
            : $" {Round(layer.VisibilityM / 1000)}KM");
        if (layer.BaseM is { } baseM)
        {
            text.Append($"&B{Round(baseM)}");
        }

        if (layer.DepthM is { } depthM)
        {
            text.Append($"&D{Round(depthM)}");
        }
    }

    private static void AppendCloud(StringBuilder text, CloudLayer cloud)
    {
        if (cloud.Oktas is < 1 or > 8)
        {
            throw new ArgumentException($"Cloud cover must be 1 to 8 oktas, not {cloud.Oktas}.", nameof(cloud));
        }

        text.Append($" {cloud.Oktas}{cloud.Type}{HundredsOfFeet(cloud.BaseM):D3}&{cloud.Type}000")
            .Append((char)cloud.Top)
            .Append((char)cloud.Turbulence)
            .Append((char)cloud.PrecipitationRate)
            .Append((char)cloud.PrecipitationType)
            .Append($"{HundredsOfFeet(cloud.PrecipitationBaseM):D3}")
            .Append((char)cloud.Icing);
    }

    private static string Wind(WindVector wind)
    {
        var (directionDeg, speedKt) = DirectionAndSpeed(wind);
        return $"{directionDeg:D3}{speedKt:D2}";
    }

    /// <summary>Calm is 0/0. A real wind from north is 360, so it is never mistaken for calm.</summary>
    private static (int DirectionDeg, int SpeedKt) DirectionAndSpeed(WindVector wind)
    {
        var speedKt = Knots(wind.SpeedMps);
        return speedKt == 0 ? (0, 0) : (Degrees(wind.FromRad), speedKt);
    }

    private static int Degrees(double radians)
    {
        var degrees = Round(Units.RadiansToDegrees(radians)) % 360;
        return degrees == 0 ? 360 : degrees;
    }

    private string Celsius(double kelvin)
    {
        var celsius = Round(kelvin - Units.ZeroCelsiusK);
        return celsius >= 0
            ? $"{celsius:D2}"
            : $"{(negativeTemperatures == NegativeStyle.Minus ? "-" : "M")}{-celsius:D2}";
    }

    private static int Knots(double mps) => Round(mps / Units.MpsPerKnot);

    private static int HundredsOfFeet(double metres) => Round(metres / Units.MetresPerFoot / 100);

    private static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
}
