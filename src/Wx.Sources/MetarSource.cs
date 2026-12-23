using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Wx.Core;

namespace Wx.Sources;

/// <summary>Every current METAR in the world, from aviationweather.gov.</summary>
public sealed class MetarSource(CachedDownloader downloader, SourceOptions options)
{
    /// <exception cref="SourceUnavailableException">There is no data at all, not even an old copy.</exception>
    public Task<Download<MetarSnapshot>> GetAsync(CancellationToken cancellation = default) =>
        downloader.GetAsync(options.MetarUrl, options.MetarInterval, Parse, cancellation);

    public static HttpClient CreateHttpClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("P3DLiveWeather/0.1 (flight simulator weather client)");
        return http;
    }

    private MetarSnapshot Parse(byte[] compressed)
    {
        using var reader = new StreamReader(new MemoryStream(Decompress(compressed)), Encoding.UTF8);
        var snapshot = MetarCsvReader.Read(reader);
        return snapshot.Reports.Count >= options.MinimumMetarCount
            ? snapshot
            : throw new FormatException($"Only {snapshot.Reports.Count} METARs in the file, so it looks incomplete.");
    }

    /// <summary>GZipStream reads a cut-off file without complaint, so check the length stored at its end.</summary>
    private static byte[] Decompress(byte[] compressed)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(new MemoryStream(compressed), CompressionMode.Decompress))
        {
            gzip.CopyTo(output);
        }

        return compressed.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(compressed.AsSpan(^4..)) == output.Length
            ? output.ToArray()
            : throw new InvalidDataException("The compressed file is cut off.");
    }
}
