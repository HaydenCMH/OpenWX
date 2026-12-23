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
public sealed class CachedDownloader(HttpClient http, string cacheDirectory, TimeProvider clock, Random random)
{
    private const int Attempts = 4;
    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LongestRetryDelay = TimeSpan.FromMinutes(1);

    /// <param name="parse">Turns the bytes into data. If it throws <see cref="FormatException"/> or
    /// <see cref="InvalidDataException"/>, the download is discarded and the previous copy kept.</param>
    /// <exception cref="SourceUnavailableException">There is neither a good download nor a cached copy.</exception>
    public async Task<Download<T>> GetAsync<T>(Uri url, TimeSpan minimumInterval, Func<byte[], T> parse, CancellationToken cancellation = default)
    {
        var dataPath = Path.Combine(cacheDirectory, Path.GetFileName(url.LocalPath));
        var cached = ReadCache(dataPath, parse);
        if (cached is { } fresh && clock.GetUtcNow() - fresh.Entry.CheckedUtc < minimumInterval)
        {
            return new Download<T>(fresh.Value, fresh.Entry, null);
        }

        try
        {
            using var response = await SendAsync(url, cached?.Entry, cancellation).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotModified && cached is { } current)
            {
                var entry = current.Entry with { CheckedUtc = clock.GetUtcNow() };
                WriteAtomically(EntryPath(dataPath), JsonSerializer.SerializeToUtf8Bytes(entry));
                return new Download<T>(current.Value, entry, null);
            }

            response.EnsureSuccessStatusCode();
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false);
            var value = parse(bytes);
            var newEntry = new CacheEntry(response.Headers.ETag?.ToString(), response.Content.Headers.LastModified, clock.GetUtcNow());
            Directory.CreateDirectory(cacheDirectory);

            // Drop the old entry first: a crash in between must not pair it with the new data.
            File.Delete(EntryPath(dataPath));
            WriteAtomically(dataPath, bytes);
            WriteAtomically(EntryPath(dataPath), JsonSerializer.SerializeToUtf8Bytes(newEntry));
            return new Download<T>(value, newEntry, null);
        }
        catch (Exception exception) when (IsSourceFailure(exception, cancellation))
        {
            return cached is { } old
                ? new Download<T>(old.Value, old.Entry, exception.Message)
                : throw new SourceUnavailableException($"{url.Host}: {exception.Message}", exception);
        }
    }

    private static string EntryPath(string dataPath) => dataPath + ".json";

    private static bool IsSourceFailure(Exception exception, CancellationToken cancellation) =>
        exception is HttpRequestException or FormatException or InvalidDataException or IOException
        || (exception is OperationCanceledException && !cancellation.IsCancellationRequested);

    private static (T Value, CacheEntry Entry)? ReadCache<T>(string dataPath, Func<byte[], T> parse)
    {
        try
        {
            return JsonSerializer.Deserialize<CacheEntry>(File.ReadAllBytes(EntryPath(dataPath))) is { } entry
                ? (parse(File.ReadAllBytes(dataPath)), entry)
                : null;
        }
        catch (Exception exception) when (exception is IOException or JsonException or FormatException or InvalidDataException)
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

    private async Task<HttpResponseMessage> SendAsync(Uri url, CacheEntry? entry, CancellationToken cancellation)
    {
        for (var attempt = 1; ; attempt++)
        {
            TimeSpan? serverDelay = null;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (entry?.ETag is { } etag)
                {
                    request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Parse(etag));
                }

                request.Headers.IfModifiedSince = entry?.ModifiedUtc;
                var response = await http.SendAsync(request, cancellation).ConfigureAwait(false);
                if (attempt == Attempts || !IsTransient(response.StatusCode))
                {
                    return response;
                }

                serverDelay = response.Headers.RetryAfter?.Delta;
                response.Dispose();
            }
            catch (Exception exception) when (attempt < Attempts && !cancellation.IsCancellationRequested
                && exception is HttpRequestException or OperationCanceledException)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            // Between half and all of 2, 4, 8 s, so that many clients do not retry in step.
            var backoff = FirstRetryDelay * Math.Pow(2, attempt - 1) * (0.5 + (random.NextDouble() / 2));
            var delay = serverDelay > backoff ? serverDelay.Value : backoff;
            if (delay > LongestRetryDelay)
            {
                throw new HttpRequestException($"The server asked us to wait {delay.TotalSeconds:F0} s.");
            }

            await Task.Delay(delay, clock, cancellation).ConfigureAwait(false);
        }
    }

    private static bool IsTransient(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500;
}
