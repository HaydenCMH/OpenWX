using System.Text.Json;

namespace Wx.Sources;

/// <summary>Where weather data comes from. Any value can be overridden in config.json.</summary>
public sealed record SourceOptions
{
    /// <summary>Our folder for settings and cached data.</summary>
    public static string DefaultDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "P3DLiveWeather");

    public Uri MetarUrl { get; init; } = new("https://aviationweather.gov/data/cache/metars.cache.csv.gz");

    /// <summary>The least time between METAR requests.</summary>
    public TimeSpan MetarInterval { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>A file with fewer reports than this is treated as damaged. A normal one has about 5,000.</summary>
    public int MinimumMetarCount { get; init; } = 1000;

    public Uri StationUrl { get; init; } = new("https://aviationweather.gov/data/cache/stations.cache.json.gz");

    /// <summary>The least time between requests for station positions, which are rebuilt daily.</summary>
    public TimeSpan StationInterval { get; init; } = TimeSpan.FromDays(1);

    /// <summary>A file with fewer stations than this is treated as damaged. A normal one has about 9,000.</summary>
    public int MinimumStationCount { get; init; } = 5000;

    public Uri SigmetUrl { get; init; } = new("https://aviationweather.gov/data/cache/sigmets.cache.json.gz");

    /// <summary>The least time between SIGMET requests.</summary>
    public TimeSpan SigmetInterval { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Servers that hold the GFS files in NOAA's folder layout, in order of preference.</summary>
    public IReadOnlyList<GfsServer> GfsServers { get; init; } =
    [
        new(new Uri("https://noaa-gfs-bdp-pds.s3.amazonaws.com/")),

        // NOMADS asks scripts to go slowly, so make few, larger requests with a pause between them.
        new(new Uri("https://nomads.ncep.noaa.gov/pub/data/nccf/com/gfs/prod/"), Parallel: 1, PauseSeconds: 10, LargestGapBytes: 1_000_000),
    ];

    /// <summary>Pressure levels to download, in hectopascals.</summary>
    public IReadOnlyList<int> GfsLevelsHpa { get; init; } =
        [1000, 975, 950, 925, 900, 850, 800, 750, 700, 650, 600, 550, 500, 450, 400, 350, 300, 250, 200, 150, 100];

    public string CacheDirectory { get; init; } = Path.Combine(DefaultDirectory, "cache");

    /// <summary>Reads config.json if there is one, else uses the defaults.</summary>
    public static SourceOptions Load(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<SourceOptions>(File.ReadAllText(path)) ?? new SourceOptions() : new SourceOptions();
}

/// <param name="LargestGapBytes">Records this close together are fetched in one request, along with what lies between.</param>
public sealed record GfsServer(Uri BaseUrl, int Parallel = 6, double PauseSeconds = 0, int LargestGapBytes = 0);
