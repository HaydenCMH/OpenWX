using System.Collections.Concurrent;
using System.Net;

namespace Wx.Sources;

/// <summary>Sends requests, and tries again after a passing failure, with growing and slightly random delays.</summary>
public sealed class RetryingHttp(HttpClient http, TimeProvider clock, Random random)
{
    private const int Attempts = 4;
    private readonly ConcurrentDictionary<string, DateTimeOffset> notBefore = [];
    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LongestRetryDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan LongestWait = TimeSpan.FromHours(6);

    public static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("P3DLiveWeather/0.1 (flight simulator weather client)");
        return http;
    }

    /// <param name="createRequest">Called once per attempt, since a request cannot be sent twice.</param>
    public async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> createRequest, CancellationToken cancellation)
    {
        for (var attempt = 1; ; attempt++)
        {
            TimeSpan? serverDelay = null;
            try
            {
                using var request = createRequest();
                RespectWait(request.RequestUri!.Host);
                var response = await http.SendAsync(request, cancellation).ConfigureAwait(false);
                serverDelay = response.Headers.RetryAfter?.Delta;
                if (serverDelay > LongestRetryDelay && IsTransient(response.StatusCode))
                {
                    response.Dispose();
                    notBefore[request.RequestUri!.Host] = clock.GetUtcNow() + (serverDelay.Value < LongestWait ? serverDelay.Value : LongestWait);
                    RespectWait(request.RequestUri.Host);
                }

                if (attempt == Attempts || !IsTransient(response.StatusCode))
                {
                    return response;
                }

                response.Dispose();
            }
            catch (Exception exception) when (attempt < Attempts && !cancellation.IsCancellationRequested
                && exception is (HttpRequestException and not ServerBusyException) or OperationCanceledException)
            {
                cancellation.ThrowIfCancellationRequested();
            }

            // Between half and all of 2, 4, 8 s, so that many clients do not retry in step.
            var backoff = FirstRetryDelay * Math.Pow(2, attempt - 1) * (0.5 + (NextDouble() / 2));
            var delay = serverDelay > backoff ? serverDelay.Value : backoff;
            await Task.Delay(delay, clock, cancellation).ConfigureAwait(false);
        }
    }

    private void RespectWait(string host)
    {
        // More than we ever store means that the PC's clock was set back.
        if (notBefore.TryGetValue(host, out var time) && time - clock.GetUtcNow() is var wait && wait > TimeSpan.Zero && wait <= LongestWait)
        {
            throw new ServerBusyException($"The server asked us to wait another {wait.TotalSeconds:F0} s.");
        }
    }

    private sealed class ServerBusyException(string message) : HttpRequestException(message);

    /// <summary>True for trouble with the network, the server or its data, as opposed to a bug or a cancelled call.</summary>
    internal static bool IsSourceFailure(Exception exception, CancellationToken cancellation) =>
        exception is HttpRequestException or FormatException or InvalidDataException or IOException
        || (exception is OperationCanceledException && !cancellation.IsCancellationRequested);

    private static bool IsTransient(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500;

    private double NextDouble()
    {
        // Downloads run in parallel, and Random is not thread-safe.
        lock (random)
        {
            return random.NextDouble();
        }
    }
}
