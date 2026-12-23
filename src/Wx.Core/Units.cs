namespace Wx.Core;

/// <summary>Conversions to and from SI, for use only when parsing and encoding.</summary>
public static class Units
{
    public const double MpsPerKnot = 1852.0 / 3600.0;
    public const double MetresPerFoot = 0.3048;
    public const double MetresPerNauticalMile = 1852;
    public const double MetresPerStatuteMile = 1609.344;
    public const double PascalsPerInchHg = 3386.389;
    public const double PascalsPerHectopascal = 100.0;
    public const double ZeroCelsiusK = 273.15;

    public static double DegreesToRadians(double degrees) => degrees * (Math.PI / 180.0);

    public static double RadiansToDegrees(double radians) => radians * (180.0 / Math.PI);
}
