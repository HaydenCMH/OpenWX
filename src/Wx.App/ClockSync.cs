using Wx.Sim;

namespace Wx.App;

/// <summary>
/// Keeps the sim's clock on real time. Only UTC is set: P3D works out the local time where the aircraft is.
/// P3D stops for a second or more when the hour or the day is set, but not for minutes and seconds, so a small
/// correction sets only those. It has no clock of its own.
/// </summary>
public sealed class ClockSync
{
    /// <summary>Less than this is left alone. A busy sim falls behind a little all the time.</summary>
    private static readonly TimeSpan CloseEnough = TimeSpan.FromSeconds(30);

    // From here it does not wait for a full minute, the only moment at which the seconds can be put right.
    private static readonly TimeSpan FarOff = TimeSpan.FromSeconds(90);
    private const int FullMinuteS = 2;

    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan BetweenTries = TimeSpan.FromSeconds(5);
    private const int MostTries = 5;

    private DateTimeOffset? simUtc;
    private DateTimeOffset? settledUtc;
    private DateTimeOffset triedUtc;
    private int tries;
    private bool paused;
    private bool inMenu;

    /// <summary>True when the sim's clock does not stay where we set it. Then we leave it alone until the next flight.</summary>
    public bool GaveUp { get; private set; }

    /// <summary>Starts over: with a new sim or flight, or when the user turns this on.</summary>
    public void Restart() => (simUtc, settledUtc, tries, GaveUp) = (null, null, 0, false);

    public void Handle(SimMessage message)
    {
        switch (message)
        {
            case SimTime time:
                simUtc = time.Utc;
                break;
            case PauseChanged change:
                paused = change.Paused;
                break;
            case SimRunningChanged change:
                inMenu = !change.Running;
                break;
            case SimOpened:
                (paused, inMenu) = (false, false);
                Restart();
                break;
            case FlightLoaded:
                Restart();
                break;
        }
    }

    /// <param name="simRate">Whoever speeds up the sim wants its time to run ahead, until it is back at 1.</param>
    /// <returns>The correction to send, if one is needed now.</returns>
    public SimCommand.SetClock? Step(DateTimeOffset now, double simRate)
    {
        // Each report is used once, so that an old one never counts as the time now.
        var reported = simUtc;
        simUtc = null;
        if (reported is not { } sim || GaveUp || paused || inMenu || simRate != 1)
        {
            return null;
        }

        settledUtc ??= now + SettleTime;
        if (now < settledUtc && settledUtc - now <= SettleTime)
        {
            return null;
        }

        var off = (sim - now).Duration();
        if (off < CloseEnough)
        {
            tries = 0;
            return null;
        }

        var isFullMinute = now.Second < FullMinuteS;
        if ((tries > 0 && (now - triedUtc).Duration() < BetweenTries) || (off < FarOff && (!isFullMinute || sim.Hour != now.Hour)))
        {
            return null;
        }

        if (tries == MostTries)
        {
            GaveUp = true;
            return null;
        }

        (tries, triedUtc) = (tries + 1, now);
        return new SimCommand.SetClock(sim, now, isFullMinute);
    }
}
