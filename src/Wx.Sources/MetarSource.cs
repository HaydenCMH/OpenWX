using System.Text;
using Wx.Core;

namespace Wx.Sources;

/// <summary>Every current METAR in the world, from aviationweather.gov.</summary>
public sealed class MetarSource(CachedDownloader downloader, SourceOptions options)
{
    /// <exception cref="SourceUnavailableException">There is no data at all, not even an old copy.</exception>
    public Task<Download<MetarSnapshot>> GetAsync(CancellationToken cancellation = default) =>
        downloader.GetAsync(options.MetarUrl, options.MetarInterval, Parse, cancellation);

    private MetarSnapshot Parse(byte[] compressed)
    {
        using var reader = new StreamReader(new MemoryStream(Gzip.Decompress(compressed)), Encoding.UTF8);
        var snapshot = MetarCsvReader.Read(reader);
        return snapshot.Reports.Count >= options.MinimumMetarCount
            ? snapshot
            : throw new FormatException($"Only {snapshot.Reports.Count} METARs in the file, so it looks incomplete.");
    }
}
