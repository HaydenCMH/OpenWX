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

    public string CacheDirectory { get; init; } = Path.Combine(DefaultDirectory, "cache");

    /// <summary>Reads config.json if there is one, else uses the defaults.</summary>
    public static SourceOptions Load(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<SourceOptions>(File.ReadAllText(path)) ?? new SourceOptions() : new SourceOptions();
}
