using Wx.Core;

namespace Wx.Sources;

/// <summary>The world's current warnings of turbulence and icing, from aviationweather.gov.</summary>
public sealed class SigmetSource(CachedDownloader downloader, SourceOptions options)
{
    /// <exception cref="SourceUnavailableException">There is no data at all, not even an old copy.</exception>
    public Task<Download<IReadOnlyList<Sigmet>>> GetAsync(CancellationToken cancellation = default) =>
        downloader.GetAsync(options.SigmetUrl, options.SigmetInterval, bytes => SigmetReader.Read(Gzip.Decompress(bytes)), cancellation);
}
