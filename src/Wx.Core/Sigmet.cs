using System.Text.Json;

namespace Wx.Core;

public enum SigmetHazard { Turbulence, MountainWave, Icing }

/// <summary>An official warning of severe weather for a part of the sky. Heights are above sea level.</summary>
/// <param name="Areas">Corners of each area. Together they are one warning.</param>
public sealed record Sigmet(string Name, SigmetHazard Hazard, DateTimeOffset FromUtc, DateTimeOffset ToUtc, double BaseM, double TopM, IReadOnlyList<IReadOnlyList<GeoPoint>> Areas)
{
    public bool Covers(GeoPoint point, DateTimeOffset time) => time >= FromUtc && time < ToUtc && Areas.Any(a => Contains(a, point));

    public bool Reaches(double altitudeM) => altitudeM >= BaseM && altitudeM <= TopM;

    /// <summary>Counts the edges north of the point. Longitudes count from the point, so the date line does not matter.</summary>
    private static bool Contains(IReadOnlyList<GeoPoint> corners, GeoPoint point)
    {
        var inside = false;
        for (var i = 0; i < corners.Count; i++)
        {
            var (a, b) = (corners[i], corners[(i + 1) % corners.Count]);
            var (east, nextEast) = (East(a), East(b));
            if (Math.Abs(east - nextEast) < 180 && (east > 0) != (nextEast > 0))
            {
                var crossingDeg = a.LatitudeDeg + ((b.LatitudeDeg - a.LatitudeDeg) * -east / (nextEast - east));
                inside ^= crossingDeg > point.LatitudeDeg;
            }
        }

        return inside;

        double East(GeoPoint corner) => Math.IEEERemainder(corner.LongitudeDeg - point.LongitudeDeg, 360);
    }
}

/// <summary>Reads aviationweather.gov's file of the world's SIGMETs. Keeps those for turbulence, mountain waves and icing.</summary>
public static class SigmetReader
{
    /// <exception cref="FormatException">This is not that file, or its form has changed.</exception>
    public static IReadOnlyList<Sigmet> Read(byte[] json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return [.. document.RootElement.EnumerateArray().Select(Read).OfType<Sigmet>()];
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentOutOfRangeException)
        {
            throw new FormatException($"The SIGMET file is not in the expected form: {exception.Message}", exception);
        }
    }

    private static Sigmet? Read(JsonElement item)
    {
        SigmetHazard? hazard = item.GetProperty("hazard").GetString() switch
        {
            "TURB" => SigmetHazard.Turbulence,
            "MTW" => SigmetHazard.MountainWave,
            "ICE" => SigmetHazard.Icing,
            _ => null,
        };

        // Some give no heights, and without a top we would have to guess. A missing base means the ground.
        var top = item.GetProperty("top");
        if (hazard is null || top.ValueKind != JsonValueKind.Number || IsCancelled(item.GetProperty("rawSigmet").GetString() ?? ""))
        {
            return null;
        }

        var bottom = item.GetProperty("base");
        var coordinates = item.GetProperty("coords").EnumerateArray().ToArray();
        IReadOnlyList<GeoPoint>[] areas = coordinates.Length > 0 && coordinates[0].ValueKind == JsonValueKind.Array
            ? [.. coordinates.Select(Corners)]
            : [Corners(item.GetProperty("coords"))];
        areas = [.. areas.Where(a => a.Count >= 3)];
        return areas.Length == 0
            ? null
            : new Sigmet(
                $"{item.GetProperty("firId").GetString()} {item.GetProperty("seriesId").GetString()}",
                hazard.Value,
                DateTimeOffset.FromUnixTimeSeconds(item.GetProperty("validTimeFrom").GetInt64()),
                DateTimeOffset.FromUnixTimeSeconds(item.GetProperty("validTimeTo").GetInt64()),
                bottom.ValueKind == JsonValueKind.Number ? bottom.GetDouble() * Units.MetresPerFoot : 0,
                top.GetDouble() * Units.MetresPerFoot,
                areas);
    }

    // "CNL SIGMET 3 ..." withdraws an earlier one.
    private static bool IsCancelled(string text) => text.Contains("CNL SIGMET", StringComparison.Ordinal) || text.Contains("CANCEL SIGMET", StringComparison.Ordinal);

    private static IReadOnlyList<GeoPoint> Corners(JsonElement area) =>
        [.. area.EnumerateArray().Select(c => GeoPoint.FromDegrees(c.GetProperty("lat").GetDouble(), c.GetProperty("lon").GetDouble()))];
}
