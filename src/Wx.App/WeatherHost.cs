using Wx.Core;
using Wx.Sim;
using Wx.Sources;

namespace Wx.App;

/// <summary>Everything the engine needs from outside.</summary>
/// <param name="Problems">Sources that failed, where older data is used in their place.</param>
public sealed record WeatherData(IReadOnlyList<SurfaceReport> Reports, ModelAtmosphere Model, IReadOnlyList<string> Problems);

/// <summary>Runs the engine against a sim: passes messages in and commands out, and keeps the data fresh.</summary>
/// <param name="load">Gets the newest data. Called again and again, off the engine's thread.</param>
public sealed class WeatherHost(ISimLink link, WeatherEngine engine, Func<CancellationToken, Task<WeatherData>> load, TimeProvider clock, Action<string> log)
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LoadInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(1);

    private string lastProblem = "";

    /// <summary>Where the aircraft was last seen, and the weather there.</summary>
    public AircraftState? Aircraft { get; private set; }

    /// <summary>Runs until cancelled, or until the sim is gone.</summary>
    /// <param name="onTick">Called after each step.</param>
    public async Task RunAsync(Action? onTick, CancellationToken cancellation)
    {
        using var timer = new PeriodicTimer(Tick, clock);
        using var stopLoading = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        Task<WeatherData>? loading = null;
        var nextLoadUtc = clock.GetUtcNow();
        try
        {
            do
            {
                if (loading is { IsCompleted: true })
                {
                    nextLoadUtc = clock.GetUtcNow() + (await TakeAsync(loading).ConfigureAwait(false) ? LoadInterval : RetryInterval);
                    loading = null;
                }
                else if (loading is null && clock.GetUtcNow() >= nextLoadUtc)
                {
                    loading = Task.Run(() => load(stopLoading.Token), stopLoading.Token);
                }

                while (link.Messages.TryRead(out var message))
                {
                    if (message is AircraftState state)
                    {
                        Aircraft = state;
                    }

                    var before = engine.TakenOverBy;
                    engine.Handle(message);
                    if (engine.TakenOverBy is { } mode && before is null)
                    {
                        log($"Something else set the sim's weather to {mode}, so we stopped changing it.");
                    }
                }

                if (link.Messages.Completion.IsCompleted)
                {
                    log("The sim has closed.");
                    return;
                }

                if (Aircraft is not null)
                {
                    foreach (var command in engine.Step(clock.GetUtcNow(), Aircraft))
                    {
                        await link.SendAsync(command).ConfigureAwait(false);
                    }
                }

                onTick?.Invoke();
            }
            while (await timer.WaitForNextTickAsync(cancellation).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Asked to stop.
        }
        catch (SimDisconnectedException)
        {
            log("The sim has closed.");
        }
        finally
        {
            await stopLoading.CancelAsync().ConfigureAwait(false);
        }
    }

    private async Task<bool> TakeAsync(Task<WeatherData> loading)
    {
        string problem;
        try
        {
            var data = await loading.ConfigureAwait(false);
            engine.Update(data.Reports, data.Model);
            problem = string.Join("; ", data.Problems);
        }
        catch (SourceUnavailableException exception)
        {
            problem = $"No weather data: {exception.Message}";
        }

        if (problem != lastProblem)
        {
            log(problem.Length > 0 ? problem : "All weather sources work again.");
            lastProblem = problem;
        }

        return problem.Length == 0;
    }
}
