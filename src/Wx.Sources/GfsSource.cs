using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Wx.Core;

namespace Wx.Sources;

/// <param name="Error">Why newer data could not be had, when this is older data used in its place.</param>
public sealed record ModelDownload(ModelAtmosphere Model, string? Error);

/// <summary>
/// The two GFS forecast hours around a time, from the newest model run that has both.
/// Fetches only the records we use and keeps them on disk. Not safe for two callers at once.
/// </summary>
public sealed partial class GfsSource(RetryingHttp http, SourceOptions options, TimeProvider clock)
{
    private const int CycleHours = 6;
    private const int StepHours = 3;

    // A run usually appears 3.5 to 5 hours after its nominal time. Two days covers a long outage at NOAA.
    private const int CyclesToTry = 8;

    // One bad run may be half published, so try the one before. More than that means the servers are down.
    private const int RunsToGiveUpAfter = 2;

    private readonly Dictionary<string, ModelState> loaded = [];

    /// <exception cref="SourceUnavailableException">There is no data at all, not even an old copy.</exception>
    public async Task<ModelDownload> GetAsync(CancellationToken cancellation = default)
    {
        var now = clock.GetUtcNow();
        var earlier = Floor(now, StepHours);
        var newest = Floor(now, CycleHours);
        string? error = null;
        var failures = 0;
        for (var i = 0; i < CyclesToTry; i++)
        {
            var cycle = newest.AddHours(-CycleHours * i);
            string[] names = [Name(cycle, earlier), Name(cycle, earlier.AddHours(StepHours))];

            // The later hour is published last, so if it is there the earlier one is too.
            var states = new ModelState?[2];
            foreach (var index in (int[])[1, 0])
            {
                states[index] = Load(names[index]);
                if (states[index] is null && failures < RunsToGiveUpAfter)
                {
                    (states[index], var problem) = await DownloadAsync(names[index], cycle, earlier.AddHours(StepHours * index), cancellation).ConfigureAwait(false);
                    failures += problem is null ? 0 : 1;
                    error ??= problem;
                }

                if (states[index] is null)
                {
                    break;
                }
            }

            if (states is [{ } first, { } second])
            {
                KeepOnly(names);
                return new ModelDownload(new ModelAtmosphere(first, second), error);
            }
        }

        // Nothing covers this time: use whichever saved hour is nearest to it.
        foreach (var name in SavedNames().Union(loaded.Keys).ToArray().OrderBy(n => (ValidUtc(n) - now).Duration()))
        {
            if (Load(name) is { } state)
            {
                return new ModelDownload(new ModelAtmosphere(state, state), error ?? "No recent model run is complete.");
            }
        }

        throw new SourceUnavailableException(error ?? "No recent GFS run was found.");
    }

    private static DateTimeOffset Floor(DateTimeOffset time, int hours) =>
        new(time.Year, time.Month, time.Day, time.Hour / hours * hours, 0, 0, TimeSpan.Zero);

    private static string Name(DateTimeOffset cycle, DateTimeOffset valid) =>
        string.Create(CultureInfo.InvariantCulture, $"gfs-{cycle:yyyyMMddHH}-f{(valid - cycle).TotalHours:000}.grib2");

    private static DateTimeOffset ValidUtc(string name) =>
        DateTimeOffset.ParseExact(name.AsSpan(4, 10), "yyyyMMddHH", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal)
            .AddHours(int.Parse(name.AsSpan(16, 3), CultureInfo.InvariantCulture));

    [GeneratedRegex(@"^gfs-\d{10}-f\d{3}\.grib2$")]
    private static partial Regex SavedName();

    private IEnumerable<string> SavedNames() => Directory.Exists(options.CacheDirectory)
        ? Directory.EnumerateFiles(options.CacheDirectory, "gfs-*.grib2").Select(p => Path.GetFileName(p)).Where(n => SavedName().IsMatch(n)).ToArray()
        : [];

    private ModelState? Load(string name)
    {
        if (loaded.TryGetValue(name, out var known))
        {
            return known;
        }

        try
        {
            return loaded[name] = Decode(File.ReadAllBytes(Path.Combine(options.CacheDirectory, name)), ValidUtc(name));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException)
        {
            // Missing or damaged: the same as not having it.
            return null;
        }
    }

    private ModelState Decode(byte[] bytes, DateTimeOffset validUtc)
    {
        var state = new ModelState(GribDecoder.DecodeAll(bytes), options.GfsLevelsHpa);
        return state.ValidUtc == validUtc ? state : throw new FormatException($"The model data is for {state.ValidUtc:u}, not {validUtc:u}.");
    }

    /// <returns>No state and no error means this run is not published yet.</returns>
    private async Task<(ModelState? State, string? Error)> DownloadAsync(string name, DateTimeOffset cycle, DateTimeOffset valid, CancellationToken cancellation)
    {
        var path = string.Create(CultureInfo.InvariantCulture, $"gfs.{cycle:yyyyMMdd}/{cycle:HH}/atmos/gfs.t{cycle:HH}z.pgrb2.1p00.f{(valid - cycle).TotalHours:000}");
        var errors = new List<string>();
        foreach (var server in options.GfsServers)
        {
            try
            {
                if (await DownloadAsync(server, new Uri(server.BaseUrl, path), cancellation).ConfigureAwait(false) is not { } bytes)
                {
                    return (null, null);
                }

                var state = Decode(bytes, valid);
                Save(name, bytes);
                return (loaded[name] = state, null);
            }
            catch (Exception exception) when (RetryingHttp.IsSourceFailure(exception, cancellation))
            {
                errors.Add($"{server.BaseUrl.Host}: {exception.Message}");
            }
        }

        return (null, string.Join("; ", errors));
    }

    private void Save(string name, byte[] bytes)
    {
        try
        {
            Directory.CreateDirectory(options.CacheDirectory);
            var target = Path.Combine(options.CacheDirectory, name);
            File.WriteAllBytes(target + ".tmp", bytes);
            File.Move(target + ".tmp", target, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A full or locked disk costs us the copy for the next start, not the data we just got.
        }
    }

    private async Task<byte[]?> DownloadAsync(GfsServer server, Uri url, CancellationToken cancellation)
    {
        string index;
        using (var response = await http.SendAsync(() => new HttpRequestMessage(HttpMethod.Get, url + ".idx"), cancellation).ConfigureAwait(false))
        {
            index = await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);

            // For a run that is not out yet NOMADS says "forbidden", with a page about future data.
            if (response.StatusCode == HttpStatusCode.NotFound
                || (response.StatusCode == HttpStatusCode.Forbidden && index.Contains("Future Data", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            response.EnsureSuccessStatusCode();
        }

        var groups = GfsIndex.Group(GfsIndex.Select(GfsIndex.Parse(index), options.GfsLevelsHpa), server.LargestGapBytes);
        var parts = new byte[groups.Count][];
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = server.Parallel, CancellationToken = cancellation };
        await Parallel.ForEachAsync(Enumerable.Range(0, groups.Count), parallel, async (i, token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(server.PauseSeconds), clock, token).ConfigureAwait(false);
            parts[i] = await DownloadGroupAsync(url, groups[i], token).ConfigureAwait(false);
        }).ConfigureAwait(false);
        return [.. parts.SelectMany(p => p)];
    }

    /// <summary>Fetches one byte range and returns the wanted records from it.</summary>
    private async Task<byte[]> DownloadGroupAsync(Uri url, IReadOnlyList<GfsRecord> records, CancellationToken cancellation)
    {
        var start = records[0].Offset;
        var length = records[^1].Offset + records[^1].Length!.Value - start;
        using var response = await http.SendAsync(
            () => new HttpRequestMessage(HttpMethod.Get, url) { Headers = { Range = new RangeHeaderValue(start, start + length - 1) } },
            cancellation).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        // A server that ignores the range would send the whole 45 MB.
        if (response.StatusCode != HttpStatusCode.PartialContent)
        {
            throw new InvalidDataException("The server ignored the byte range.");
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false);
        return bytes.Length == length
            ? [.. records.SelectMany(r => new ArraySegment<byte>(bytes, (int)(r.Offset - start), (int)r.Length!.Value))]
            : throw new InvalidDataException($"The server sent {bytes.Length} of {length} bytes.");
    }

    private void KeepOnly(string[] names)
    {
        foreach (var name in SavedNames().Union(loaded.Keys).Except(names).ToArray())
        {
            loaded.Remove(name);
            try
            {
                File.Delete(Path.Combine(options.CacheDirectory, name));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Open elsewhere: it will go next time.
            }
        }
    }
}
