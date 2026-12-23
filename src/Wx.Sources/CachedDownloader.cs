using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Wx.Sources;

/// <param name="ModifiedUtc">When the server last changed the file.</param>
/// <param name="CheckedUtc">When the server last confirmed that this copy is current.</param>
public sealed record CacheEntry(string? ETag, DateTimeOffset? ModifiedUtc, DateTimeOffset CheckedUtc);

/// <param name="Error">Why the server could not be reached, when this is older data kept in its place.</param>
public sealed record Download<T>(T Value, CacheEntry Entry, string? Error);

public sealed class SourceUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Downloads files politely: conditional requests, a minimum interval, backoff with jitter,
/// and a disk copy that outlives restarts and outages. Not safe for two callers of one file at once.
/// </summary>
public sealed class CachedDownloader(RetryingHttp http, string cacheDirectory, TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, (object Value, CacheEntry Entry)> remembered = [];

    /// <param name="parse">Turns the bytes into data. If it throws <see cref="FormatException"/> or
    /// <see cref="InvalidDataException"/>, the download is discarded and the previous copy kept.</param>
    /// <exception cref="SourceUnavailableException">There is neither a good download nor a cached copy.</exception>
    public async Task<Download<T>> GetAsync<T>(Uri url, TimeSpan minimumInterval, Func<byte[], T> parse, CancellationToken cancellation = default)
    {
        var dataPath = Path.Combine(cacheDirectory, Path.GetFileName(url.LocalPath));
        var cached = remembered.TryGetValue(dataPath, out var known) ? ((T)known.Value, known.Entry) : ReadCache(dataPath, parse);
        if (cached is { } fresh && (clock.GetUtcNow() - fresh.Entry.CheckedUtc).Duration() < minimumInterval)
        {
            return new Download<T>(fresh.Value, fresh.Entry, null);
        }

        try
        {
            using var response = await http.SendAsync(() => CreateRequest(url, cached?.Entry), cancellation).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotModified && cached is { } current)
            {
                var entry = current.Entry with { CheckedUtc = clock.GetUtcNow() };
                Keep(dataPath, null, current.Value!, entry);
                return new Download<T>(current.Value, entry, null);
            }

            response.EnsureSuccessStatusCode();
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false);
            var value = parse(bytes);
            var newEntry = new CacheEntry(response.Headers.ETag?.ToString(), response.Content.Headers.LastModified, clock.GetUtcNow());
            Keep(dataPath, bytes, value!, newEntry);
            return new Download<T>(value, newEntry, null);
        }
        catch (Exception exception) when (RetryingHttp.IsSourceFailure(exception, cancellation))
        {
            return cached is { } old
                ? new Download<T>(old.Value, old.Entry, exception.Message)
                : throw new SourceUnavailableException($"{url.Host}: {exception.Message}", exception);
        }
    }

    /// <param name="bytes">Null if the file on disk is still right.</param>
    private void Keep(string dataPath, byte[]? bytes, object value, CacheEntry entry)
    {
        remembered[dataPath] = (value, entry);
        try
        {
            if (bytes is not null)
            {
                // Drop the old entry first: a crash in between must not pair it with the new data.
                Directory.CreateDirectory(cacheDirectory);
                File.Delete(EntryPath(dataPath));
                WriteAtomically(dataPath, bytes);
            }

            WriteAtomically(EntryPath(dataPath), JsonSerializer.SerializeToUtf8Bytes(entry));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A full or locked disk costs us the copy for the next start, not the data we just got.
        }
    }

    private static string EntryPath(string dataPath) => dataPath + ".json";

    private static (T Value, CacheEntry Entry)? ReadCache<T>(string dataPath, Func<byte[], T> parse)
    {
        try
        {
            return JsonSerializer.Deserialize<CacheEntry>(File.ReadAllBytes(EntryPath(dataPath))) is { } entry
                ? (parse(File.ReadAllBytes(dataPath)), entry)
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidDataException)
        {
            // Missing or damaged: the same as having no cache.
            return null;
        }
    }

    private static void WriteAtomically(string path, byte[] bytes)
    {
        File.WriteAllBytes(path + ".tmp", bytes);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    private static HttpRequestMessage CreateRequest(Uri url, CacheEntry? entry)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (entry?.ETag is { } etag)
        {
            request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Parse(etag));
        }

        request.Headers.IfModifiedSince = entry?.ModifiedUtc;
        return request;
    }
}
