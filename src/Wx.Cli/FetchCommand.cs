using Wx.Core;
using Wx.Sources;

namespace Wx.Cli;

internal static class FetchCommand
{
    /// <summary>Gets the METARs, prints a summary and saves the reports that did not fully parse.</summary>
    public static async Task<MetarSnapshot> LoadAsync(SourceOptions options, TextWriter output)
    {
        using var http = MetarSource.CreateHttpClient();
        var source = new MetarSource(new CachedDownloader(http, options.CacheDirectory, TimeProvider.System, Random.Shared), options);
        var download = await source.GetAsync();
        var snapshot = download.Value;
        var now = DateTimeOffset.UtcNow;
        if (download.Error is { } error)
        {
            output.WriteLine($"WARNING: using saved data, because the download failed: {error}");
        }

        output.WriteLine($"{snapshot.RowCount} METARs, {(now - (download.Entry.ModifiedUtc ?? download.Entry.CheckedUtc)).TotalMinutes:F0} minutes old");
        var logPath = Path.Combine(options.CacheDirectory, "metar-problems.log");
        await File.WriteAllLinesAsync(logPath, snapshot.Problems.Select(p => $"{string.Join(' ', p.Groups)}\t{p.RawText}"));
        output.WriteLine($"{100.0 * (snapshot.RowCount - snapshot.Problems.Count) / snapshot.RowCount:F2}% parsed in full; {snapshot.Problems.Count} listed in {logPath}");
        return snapshot;
    }

    public static bool Show(MetarSnapshot snapshot, IEnumerable<string> stationIds, TextWriter output)
    {
        var allFound = true;
        foreach (var id in stationIds)
        {
            output.WriteLine();
            if (snapshot.Reports.FirstOrDefault(r => r.Metar.StationId == id) is not { } report)
            {
                output.WriteLine($"{id}: no current METAR");
                allFound = false;
                continue;
            }

            var weather = MetarConverter.Convert(report.Metar);
            output.WriteLine($"METAR:   {report.RawText}");
            output.WriteLine($"P3D:     {new ObservationEncoder().Encode(weather.Observation)}");
            output.WriteLine($"derived: {(weather.Derived.Count == 0 ? "nothing" : string.Join("; ", weather.Derived))}");
            output.WriteLine($"left out: {(weather.LeftOut.Count == 0 ? "nothing" : string.Join(' ', weather.LeftOut))}");
        }

        return allFound;
    }
}
