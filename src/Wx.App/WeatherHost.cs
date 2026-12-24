using Wx.Core;
using Wx.Sim;
using Wx.Sources;

namespace Wx.App;

/// <summary>
/// Keeps a sim's weather live: connects, and connects again when the sim restarts, passes messages in and
/// commands out, and keeps the data fresh. Trouble with the sim or the data is logged, never thrown.
/// </summary>
/// <param name="connect">Throws <see cref="SimDisconnectedException"/> while there is no sim.</param>
/// <param name="load">Gets the newest data. Called again and again, off the engine's thread.</param>
/// <param name="syncTime">Whether to keep the sim's clock on real time. Asked every second, so it can change at any time.</param>
public sealed class WeatherHost(Func<Task<ISimLink>> connect, WeatherEngine engine, Func<CancellationToken, Task<WeatherData>> load, TimeProvider clock, Action<string> log, Func<bool>? syncTime = null)
    : IAsyncDisposable
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ConnectInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LoadInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Forgotten = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource stopLoading = new();
    private readonly ClockSync clockSync = new();
    private ISimLink? link;
    private Task<WeatherData>? loading;
    private bool waiting;
    private string lastProblem = "";

    // Timestamps rather than times of day, so that setting the PC's clock does not matter.
    private long connectAt = clock.GetTimestamp();
    private long loadAt = clock.GetTimestamp();
    private long seenAt;

    /// <summary>Where the aircraft was last seen, and the weather there. Null without a sim.</summary>
    public AircraftState? Aircraft { get; private set; }

    public bool IsConnected => link is not null;

    /// <summary>The weather in use. Null until the first download.</summary>
    public WeatherData? Data { get; private set; }

    /// <summary>What is wrong with the newest data, or nothing.</summary>
    public string Problem { get; private set; } = "";

    /// <summary>Whether our add-on in P3D answers. Null while that is not known.</summary>
    public bool? AddOnWorks { get; private set; }

    /// <summary>True while data is on its way.</summary>
    public bool IsLoading => loading is { IsCompleted: false };

    /// <summary>Runs until cancelled, however often the sim comes and goes.</summary>
    /// <param name="onTick">Called after each step.</param>
    public async Task RunAsync(Action? onTick, CancellationToken cancellation)
    {
        using var timer = new PeriodicTimer(TickInterval, clock);
        try
        {
            do
            {
                await TickAsync(cancellation).ConfigureAwait(false);
                onTick?.Invoke();
            }
            while (await timer.WaitForNextTickAsync(cancellation).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Asked to stop.
        }
    }

    /// <summary>One second's work.</summary>
    public async Task TickAsync(CancellationToken cancellation)
    {
        if (link is null && IsDue(connectAt))
        {
            await ConnectAsync(cancellation).ConfigureAwait(false);
        }

        await TakeDataAsync().ConfigureAwait(false);
        if (link is null)
        {
            return;
        }

        // Without a sim there is no need for data, but a download that has begun may finish.
        if (loading is null && IsDue(loadAt))
        {
            loading = Task.Run(() => load(stopLoading.Token), stopLoading.Token);
        }

        try
        {
            var before = engine.TakenOverBy;
            while (link.Messages.TryRead(out var message))
            {
                Handle(message);
            }

            // Loading a flight changes the mode too, and is reported right after. That is no takeover.
            if (before is null && engine.TakenOverBy is { } mode)
            {
                log($"Something else set the sim's weather to {mode}, so we leave it alone until the next flight is loaded.");
            }

            if (link.Messages.Completion.IsCompleted)
            {
                await LoseSimAsync().ConfigureAwait(false);
                return;
            }

            // The sim reports every second, so silence means it is busy. Then it can wait.
            if (Aircraft is not null && clock.GetElapsedTime(seenAt) < Forgotten)
            {
                foreach (var command in engine.Step(clock.GetUtcNow(), Aircraft))
                {
                    await link.SendAsync(command).WaitAsync(cancellation).ConfigureAwait(false);
                }

                await SyncTimeAsync(link, Aircraft.SimRate, cancellation).ConfigureAwait(false);
            }
        }
        catch (SimDisconnectedException)
        {
            await LoseSimAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await stopLoading.CancelAsync().ConfigureAwait(false);
        if (loading is not null)
        {
            // Not interested in the outcome, only in leaving nothing running.
            await ((Task)loading).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        if (link is not null)
        {
            await link.DisposeAsync().ConfigureAwait(false);
            link = null;
        }

        stopLoading.Dispose();
    }

    private bool IsDue(long timestamp) => clock.GetTimestamp() >= timestamp;

    private long After(TimeSpan time) => clock.GetTimestamp() + (long)(time.TotalSeconds * clock.TimestampFrequency);

    private async Task ConnectAsync(CancellationToken cancellation)
    {
        try
        {
            link = await connect().WaitAsync(cancellation).ConfigureAwait(false);
            engine.Restart();
            clockSync.Restart();
            waiting = false;
            log("Connected to Prepar3D.");
        }
        catch (SimDisconnectedException)
        {
            connectAt = After(ConnectInterval);
            if (!waiting)
            {
                waiting = true;
                log("Waiting for Prepar3D.");
            }
        }
    }

    private async Task SyncTimeAsync(ISimLink sim, double simRate, CancellationToken cancellation)
    {
        if (syncTime?.Invoke() != true)
        {
            clockSync.Restart();
            return;
        }

        var hadGivenUp = clockSync.GaveUp;
        if (clockSync.Step(clock.GetUtcNow(), simRate) is { } set)
        {
            await sim.SendAsync(set).WaitAsync(cancellation).ConfigureAwait(false);
            log($"Set the sim's clock from {set.From:yyyy-MM-dd HH:mm:ss}Z to {set.To:yyyy-MM-dd HH:mm}Z.");
        }
        else if (clockSync.GaveUp && !hadGivenUp)
        {
            log("The sim's clock does not stay on real time, so we leave it alone until the next flight is loaded.");
        }
    }

    private async Task LoseSimAsync()
    {
        log("The sim has closed.");
        await link!.DisposeAsync().ConfigureAwait(false);
        (link, Aircraft, AddOnWorks, connectAt) = (null, null, null, After(ConnectInterval));
    }

    private void Handle(SimMessage message)
    {
        engine.Handle(message);
        clockSync.Handle(message);
        switch (message)
        {
            case AircraftState state:
                (Aircraft, seenAt) = (state, clock.GetTimestamp());
                break;
            case CloudTopsChanged tops:
                AddOnWorks = tops.AreOurs;
                log(tops.AreOurs ? "Setting the height of cloud tops." : "Our cloud add-on in P3D does not answer, so P3D decides how high clouds reach.");
                break;
            case FlightLoaded:
                log("A flight was loaded, so the weather is set again.");
                break;
            case SimException { Code: 14, Cause: SimCommand.SetObservation { Text: var text } } when text.StartsWith(SingleField.StationId, StringComparison.Ordinal):
                log($"The sim refused this weather: {text}");
                break;
        }
    }

    private async Task TakeDataAsync()
    {
        if (loading is not { IsCompleted: true })
        {
            return;
        }

        string problem, summary;
        try
        {
            var data = await loading.ConfigureAwait(false);
            engine.Update(data.Reports, data.Model, data.Sigmets);
            Data = data;
            problem = string.Join("; ", data.Problems);
            summary = string.Join("; ", data.Problems.Select(p => p.Split(": ")[0]));
        }
        catch (SourceUnavailableException exception)
        {
            (problem, summary) = ($"No weather data: {exception.Message}", "none");
        }
        catch (Exception exception)
        {
            // A fault of ours. The weather we have is still better than none.
            (problem, summary) = ($"Unexpected error, keeping the weather we have: {exception}", exception.Message);
        }

        loading = null;
        Problem = problem;
        loadAt = After(problem.Length == 0 ? LoadInterval : RetryInterval);
        // The reason often differs from one try to the next, which is not worth a line each.
        if (summary != lastProblem)
        {
            log(problem.Length > 0 ? problem : "All weather sources work again.");
            lastProblem = summary;
        }
    }
}
