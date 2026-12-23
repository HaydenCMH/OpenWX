using Wx.Core;

namespace Wx.Sources;

/// <summary>Where the world's weather stations are, from aviationweather.gov.</summary>
public sealed class StationSource(CachedDownloader downloader, SourceOptions options)
{
    /// <exception cref="SourceUnavailableException">There is no data at all, not even an old copy.</exception>
    public Task<Download<IReadOnlyList<StationSite>>> GetAsync(CancellationToken cancellation = default) =>
        downloader.GetAsync(options.StationUrl, options.StationInterval, Parse, cancellation);

    private IReadOnlyList<StationSite> Parse(byte[] compressed)
    {
        var sites = StationSiteReader.Read(new MemoryStream(Gzip.Decompress(compressed)));
        return sites.Count >= options.MinimumStationCount
            ? sites
            : throw new FormatException($"Only {sites.Count} stations in the file, so it looks incomplete.");
    }
}
