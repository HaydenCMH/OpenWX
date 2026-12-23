using System.Net;

namespace Wx.Sources;

/// <summary>Sends requests, and tries again after a passing failure, with growing and slightly random delays.</summary>
public sealed class RetryingHttp(HttpClient http, TimeProvider clock, Random random)
{
    private const int Attempts = 4;
    private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LongestRetryDelay = TimeSpan.FromMinutes(1);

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
            var backoff = FirstRetryDelay * Math.Pow(2, attempt - 1) * (0.5 + (NextDouble() / 2));
            var delay = serverDelay > backoff ? serverDelay.Value : backoff;
            if (delay > LongestRetryDelay)
            {
                throw new HttpRequestException($"The server asked us to wait {delay.TotalSeconds:F0} s.");
            }

            await Task.Delay(delay, clock, cancellation).ConfigureAwait(false);
        }
    }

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
