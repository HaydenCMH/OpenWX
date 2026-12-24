namespace Wx.App;

/// <summary>Runs until cancelled. May throw, and is then tried again.</summary>
public delegate Task RunWeather(Action<WeatherStatus> report, CancellationToken stop);

/// <summary>Starts and stops live weather for a user interface. Call it from one thread.</summary>
public sealed class LiveRunner(RunWeather run, Action<string> log, TimeSpan retryAfter) : IAsyncDisposable
{
    private CancellationTokenSource? stop;
    private Task running = Task.CompletedTask;
    private volatile WeatherStatus status = new(WeatherState.Stopped);

    /// <summary>Can be read from any thread.</summary>
    public WeatherStatus Status => status;

    public bool IsOn => stop is not null;

    public void Start()
    {
        if (stop is null)
        {
            stop = new CancellationTokenSource();
            status = new WeatherStatus(WeatherState.WaitingForSim);
            var token = stop.Token;
            running = Task.Run(() => KeepRunningAsync(token), CancellationToken.None);
        }
    }

    public async Task StopAsync()
    {
        if (stop is { } source)
        {
            // Only forgotten once it has ended, so that a new start cannot overlap with it.
            await source.CancelAsync();
            await running;
            source.Dispose();
            (stop, status) = (null, new WeatherStatus(WeatherState.Stopped));
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    private async Task KeepRunningAsync(CancellationToken token)
    {
        var last = "";
        while (!token.IsCancellationRequested)
        {
            try
            {
                await run(s => status = s, token).ConfigureAwait(false);
            }
            catch (Exception exception) when (!token.IsCancellationRequested)
            {
                // Whatever it is, the user should see it and the app should stay.
                status = new WeatherStatus(WeatherState.Failed) { Problem = exception.Message };
                if (exception.Message != last)
                {
                    log(exception.Message);
                    last = exception.Message;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await Task.Delay(retryAfter, token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}
