using System.Text.Json;

namespace Wx.Core;

/// <summary>Reads aviationweather.gov's station file, once decompressed.</summary>
public static class StationSiteReader
{
    // The highest airport on earth is at 4,411 m. The file says 9999 for "unknown", and gives a few heights in feet.
    private const double HighestM = 4500;
    private const int Neighbours = 3;

    /// <exception cref="FormatException">The text is not a station file.</exception>
    public static IReadOnlyList<StationSite> Read(Stream json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var found = new List<(string, GeoPoint, double?)>();
            foreach (var row in document.RootElement.EnumerateArray())
            {
                // Those without an ICAO code are buoys and the like. P3D knows none of them.
                if (row.GetProperty("icaoId").GetString() is { Length: 4 } id)
                {
                    var elevation = row.GetProperty("elev");
                    found.Add((
                        id,
                        GeoPoint.FromDegrees(row.GetProperty("lat").GetDouble(), row.GetProperty("lon").GetDouble()),
                        elevation.ValueKind == JsonValueKind.Number ? elevation.GetDouble() : null));
                }
            }

            return Complete(found);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new FormatException("The station file is not in the expected form.", exception);
        }
    }

    /// <summary>
    /// Estimates unknown elevations from the nearest stations. Leaving those stations out would be worse:
    /// if P3D has them, they would go on showing its default weather.
    /// </summary>
    public static IReadOnlyList<StationSite> Complete(IEnumerable<(string Id, GeoPoint Position, double? ElevationM)> stations)
    {
        var all = stations.DistinctBy(s => s.Id).ToArray();
        var known = all.Where(s => s.ElevationM <= HighestM).ToArray();
        return
        [
            .. all.Select(s => new StationSite(
                s.Id,
                s.Position,
                s.ElevationM <= HighestM
                    ? s.ElevationM.Value
                    : known.OrderBy(k => k.Position.DistanceM(s.Position)).Take(Neighbours).Select(k => k.ElevationM!.Value).DefaultIfEmpty(0).Average())),
        ];
    }
}
