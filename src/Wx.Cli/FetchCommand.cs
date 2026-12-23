using Wx.Core;
using Wx.Sources;

namespace Wx.Cli;

internal static class FetchCommand
{
    private static readonly int[] ShownAltitudesFt = [5_000, 10_000, 18_000, 24_000, 30_000, 35_000, 39_000];

    /// <summary>Gets the METARs, prints a summary and saves the reports that did not fully parse.</summary>
    public static async Task<MetarSnapshot> LoadAsync(SourceOptions options, TextWriter output)
    {
        using var http = RetryingHttp.CreateClient();
        var source = new MetarSource(new CachedDownloader(new RetryingHttp(http, TimeProvider.System, Random.Shared), options.CacheDirectory, TimeProvider.System), options);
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

    /// <summary>Gets the model for now and prints which run it is.</summary>
    public static async Task<ModelAtmosphere> LoadModelAsync(SourceOptions options, TextWriter output)
    {
        using var http = RetryingHttp.CreateClient();
        var download = await new GfsSource(new RetryingHttp(http, TimeProvider.System, Random.Shared), options, TimeProvider.System).GetAsync();
        if (download.Error is { } error)
        {
            output.WriteLine($"WARNING: not the newest model data, because of a failure: {error}");
        }

        var (earlier, later) = (download.Model.Earlier, download.Model.Later);
        output.WriteLine($"GFS run {earlier.CycleUtc:yyyy-MM-dd HH}Z, between its forecasts for {earlier.ValidUtc:HH}Z and {later.ValidUtc:HH}Z");
        return download.Model;
    }

    public static bool Show(MetarSnapshot snapshot, ModelAtmosphere model, IEnumerable<string> stationIds, TextWriter output)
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

            var profile = model.ProfileAt(report.Position, DateTimeOffset.UtcNow);
            var weather = StationWeather.Build(report, profile);
            output.WriteLine($"METAR:   {report.RawText}");
            output.WriteLine($"P3D:     {new ObservationEncoder().Encode(weather.Observation)}");
            output.WriteLine($"derived: {(weather.Derived.Count == 0 ? "nothing" : string.Join("; ", weather.Derived))}");
            output.WriteLine($"aloft:   {string.Join(", ", ShownAltitudesFt.Select(ft => Describe(ft, profile.At(ft * Units.MetresPerFoot))))}");
            output.WriteLine($"left out: {(weather.LeftOut.Count == 0 ? "nothing" : string.Join(' ', weather.LeftOut))}");
        }

        return allFound;
    }

    private static string Describe(int altitudeFt, AirLevel air) =>
        $"{altitudeFt} ft {Units.RadiansToDegrees(air.Wind.FromRad):000}/{air.Wind.SpeedMps / Units.MpsPerKnot:F0} {air.TemperatureK - Units.ZeroCelsiusK:F0}C";
}
