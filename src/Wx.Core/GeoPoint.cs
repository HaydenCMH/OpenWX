namespace Wx.Core;

public readonly record struct GeoPoint(double LatitudeRad, double LongitudeRad)
{
    private const double EarthRadiusM = 6_371_009;

    public double LatitudeDeg => Units.RadiansToDegrees(LatitudeRad);

    public double LongitudeDeg => Units.RadiansToDegrees(LongitudeRad);

    public static GeoPoint FromDegrees(double latitudeDeg, double longitudeDeg) =>
        new(Units.DegreesToRadians(latitudeDeg), Units.DegreesToRadians(longitudeDeg));

    /// <summary>Great-circle distance on a spherical earth.</summary>
    public double DistanceM(GeoPoint other)
    {
        var sinLat = Math.Sin((other.LatitudeRad - LatitudeRad) / 2);
        var sinLon = Math.Sin((other.LongitudeRad - LongitudeRad) / 2);
        var a = (sinLat * sinLat) + (Math.Cos(LatitudeRad) * Math.Cos(other.LatitudeRad) * sinLon * sinLon);
        return 2 * EarthRadiusM * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }
}
