using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Threading.Channels;
using Wx.Core;

namespace Wx.Sim;

/// <summary>Our add-on inside P3D, which can set cloud tops. One call at a time.</summary>
public interface ICloudAddOn : IDisposable
{
    /// <summary>True once it has answered an <see cref="Ask"/>.</summary>
    bool HasAnswered { get; }

    /// <summary>Asks for a sign of life, without waiting. Does nothing while the last one is still open.</summary>
    void Ask();

    /// <summary>Gives GLOB the weather in the text, with these clouds instead of the text's.</summary>
    /// <returns>False if it was refused or not done in time. It will then not be done later either.</returns>
    Task<bool> SetAsync(string text, IReadOnlyList<CloudLayer> clouds);
}

/// <summary>
/// A connection that sets cloud tops too. Weather with tops goes through our add-on, everything else through SimConnect.
/// While the add-on is missing, silent or refuses, all of it goes through SimConnect and P3D chooses the tops.
/// </summary>
public sealed class CloudTopLink : ISimLink
{
    // While P3D loads a flight it can already report the aircraft half a minute before it runs our add-on.
    private static readonly TimeSpan SayMissingAfter = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RestAfterFailure = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim oneAtATime = new(1);
    private readonly ISimLink inner;
    private readonly ICloudAddOn addOn;
    private readonly TimeProvider clock;
    private readonly Reader reader;
    private long? firstAskedAt;
    private bool works;
    private bool saidMissing;
    private long? failedAt;

    public CloudTopLink(ISimLink inner, ICloudAddOn addOn, TimeProvider clock)
    {
        (this.inner, this.addOn, this.clock) = (inner, addOn, clock);
        reader = new Reader(this);
    }

    public ChannelReader<SimMessage> Messages => reader;

    public async Task<uint> SendAsync(SimCommand command)
    {
        if (command is SimCommand.SetObservation { Clouds.Count: > 0 } weather)
        {
            await oneAtATime.WaitAsync().ConfigureAwait(false);
            try
            {
                if (works)
                {
                    if (await addOn.SetAsync(weather.Text, weather.Clouds).ConfigureAwait(false))
                    {
                        return 0;
                    }

                    (works, saidMissing, failedAt) = (false, true, clock.GetTimestamp());
                    reader.Add(new CloudTopsChanged(false));
                }
            }
            finally
            {
                oneAtATime.Release();
            }
        }

        return await inner.SendAsync(command).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await inner.DisposeAsync().ConfigureAwait(false);
        await oneAtATime.WaitAsync().ConfigureAwait(false);
        addOn.Dispose();
    }

    private void LookForAddOn()
    {
        // If it is taken, the add-on is being used or is gone.
        if (!oneAtATime.Wait(0))
        {
            return;
        }

        try
        {
            if (works || (failedAt is { } at && clock.GetElapsedTime(at) < RestAfterFailure))
            {
                return;
            }

            if (addOn.HasAnswered)
            {
                works = true;
                reader.Add(new CloudTopsChanged(true));
                return;
            }

            addOn.Ask();
            firstAskedAt ??= clock.GetTimestamp();
            if (!saidMissing && clock.GetElapsedTime(firstAskedAt.Value) > SayMissingAfter)
            {
                saidMissing = true;
                reader.Add(new CloudTopsChanged(false));
            }
        }
        finally
        {
            oneAtATime.Release();
        }
    }

    /// <summary>The sim's own messages with ours among them, without delay.</summary>
    private sealed class Reader(CloudTopLink link) : ChannelReader<SimMessage>
    {
        private readonly ConcurrentQueue<SimMessage> ours = new();

        public override Task Completion => link.inner.Messages.Completion;

        public void Add(SimMessage message) => ours.Enqueue(message);

        public override bool TryRead([MaybeNullWhen(false)] out SimMessage item)
        {
            if (ours.TryDequeue(out item))
            {
                return true;
            }

            if (!link.inner.Messages.TryRead(out item))
            {
                return false;
            }

            // The sim sends one every second, which makes it a good clock.
            if (item is AircraftState)
            {
                link.LookForAddOn();
            }

            return true;
        }

        public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default) =>
            ours.IsEmpty ? link.inner.Messages.WaitToReadAsync(cancellationToken) : ValueTask.FromResult(true);
    }
}

/// <summary>A stand-in for tests and replay. It gives the sim the text, and can fall silent.</summary>
public sealed class FakeCloudAddOn(FakeSimLink sim) : ICloudAddOn
{
    private bool asked;

    public bool Silent { get; set; }

    /// <summary>How often it set the weather.</summary>
    public int Count { get; private set; }

    public bool HasAnswered => asked && !Silent;

    public void Ask() => asked = true;

    public async Task<bool> SetAsync(string text, IReadOnlyList<CloudLayer> clouds)
    {
        if (Silent)
        {
            asked = false;
            return false;
        }

        await sim.SendAsync(new SimCommand.SetObservation(0, text, clouds)).ConfigureAwait(false);
        Count++;
        return true;
    }

    public void Dispose()
    {
    }
}
