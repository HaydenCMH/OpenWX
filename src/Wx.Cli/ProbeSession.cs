using System.Collections.Concurrent;
using Wx.Sim;

namespace Wx.Cli;

/// <summary>Turns the sim's asynchronous messages into simple calls the probe can await.</summary>
/// <param name="settle">How long to wait for the sim to react to a command.</param>
internal sealed class ProbeSession(ISimLink link, TimeSpan settle)
{
    private readonly ConcurrentQueue<SimException> exceptions = new();
    private readonly ConcurrentQueue<long> frames = new();
    private readonly ConcurrentQueue<WeatherMode> modes = new();
    private readonly ConcurrentDictionary<uint, TaskCompletionSource<string>> requests = new();
    private readonly TaskCompletionSource<SimOpened> opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<AircraftState> firstState = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile AircraftState? aircraft;
    private uint lastRequestId = 100;

    public Task<SimOpened> Opened => opened.Task;

    public Task<AircraftState> FirstState => firstState.Task;

    public AircraftState Aircraft => aircraft ?? throw new InvalidOperationException("No aircraft state yet.");

    public IReadOnlyCollection<long> Frames => frames;

    /// <summary>Exceptions that no command of the probe's caused, such as a rejected variable.</summary>
    public IEnumerable<SimException> Unattributed => exceptions.Where(e => e.Cause is null);

    public IReadOnlyCollection<WeatherMode> Modes => modes;

    public async Task PumpAsync()
    {
        await foreach (var message in link.Messages.ReadAllAsync())
        {
            switch (message)
            {
                case SimOpened open:
                    opened.TrySetResult(open);
                    break;
                case AircraftState state:
                    aircraft = state;
                    firstState.TrySetResult(state);
                    break;
                case SimException exception:
                    exceptions.Enqueue(exception);
                    break;
                case WeatherModeChanged change:
                    modes.Enqueue(change.Mode);
                    break;
                case FrameRendered frame:
                    frames.Enqueue(frame.Timestamp);
                    break;
                case ObservationReceived observation when requests.TryRemove(observation.RequestId, out var request):
                    request.TrySetResult(observation.Text);
                    break;
            }
        }
    }

    /// <summary>Sends a command, waits, and returns the exceptions it caused.</summary>
    public async Task<IReadOnlyList<SimException>> SendAsync(SimCommand command)
    {
        var packetId = await link.SendAsync(command);
        await Task.Delay(settle);
        return ExceptionsFor([packetId]);
    }

    public IReadOnlyList<SimException> ExceptionsFor(IReadOnlyCollection<uint> packetIds) =>
        [.. exceptions.Where(e => packetIds.Contains(e.PacketId))];

    /// <summary>Asks for an observation. Null if the sim did not answer.</summary>
    public async Task<string?> ReadAsync(Func<uint, SimCommand> request)
    {
        var requestId = ++lastRequestId;
        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        requests[requestId] = answer;
        await link.SendAsync(request(requestId));
        var finished = await Task.WhenAny(answer.Task, Task.Delay(settle * 5));
        return finished == answer.Task ? await answer.Task : null;
    }

    /// <summary>Sends without waiting for a reaction. Check <see cref="ExceptionsFor"/> later.</summary>
    public Task<uint> PostAsync(SimCommand command) => link.SendAsync(command);
}
