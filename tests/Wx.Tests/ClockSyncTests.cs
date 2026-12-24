using Wx.App;
using Wx.Core;
using Wx.Sim;

namespace Wx.Tests;

public class ClockSyncTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 24, 19, 46, 20, TimeSpan.Zero);

    [Theory]
    [InlineData(-5 * 3600)]
    [InlineData(9 * 3600)] // The next day there.
    [InlineData(200 * 86_400)] // Another year.
    [InlineData(-45)]
    [InlineData(100)]
    public void BringsTheSimToRealTime(int offS)
    {
        var (worstAtEndS, sent) = Fly(offS, 300);
        Assert.InRange(worstAtEndS, 0, 30);
        Assert.InRange(sent.Count, 1, 2);
    }

    [Fact]
    public void LeavesASmallDifferenceAlone() => Assert.Empty(Fly(20, 600).Sent);

    [Fact]
    public void FollowsASimThatRunsSlow()
    {
        // It loses a second in twenty: 180 s in an hour, so one correction for each 30 s or more.
        var (offS, sent) = Fly(0, 3600, simSpeed: 0.95);
        Assert.InRange(offS, 0, 90);
        Assert.InRange(sent.Count, 2, 6);
        Assert.All(sent, c => Assert.True(c.IsFullMinute));

        // Setting the hour stops P3D for a second.
        Assert.All(sent, c => Assert.DoesNotContain(c.Events(), e => e.Name == "ZULU_HOURS_SET"));
    }

    [Fact]
    public void WaitsWithASmallCorrectionUntilBothAreInTheSameHour()
    {
        // 13 minutes and 40 seconds before 20:00. The sim is 40 s behind all the time.
        var sync = new ClockSync();
        var first = Enumerable.Range(780, 180).Select(i =>
        {
            sync.Handle(new SimTime(Start.AddSeconds(i - 40)));
            return sync.Step(Start.AddSeconds(i), 1);
        }).First(c => c is not null)!;
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 20, 1, 0, TimeSpan.Zero), first.To);
    }

    [Fact]
    public void GivesUpOnAClockThatDoesNotFollowUntilTheNextFlight()
    {
        var sync = new ClockSync();
        var sent = 0;
        for (var i = 0; i < 600; i++)
        {
            Tick(i);
        }

        Assert.Equal(5, sent);
        Assert.True(sync.GaveUp);
        sync.Handle(new FlightLoaded());
        Assert.False(sync.GaveUp);
        for (var i = 600; i < 620; i++)
        {
            Tick(i);
        }

        Assert.True(sent > 5);

        void Tick(int second)
        {
            sync.Handle(new SimTime(Start.AddHours(-3)));
            sent += sync.Step(Start.AddSeconds(second), 1) is null ? 0 : 1;
        }
    }

    [Fact]
    public void WaitsWhileNobodyFliesAtNormalSpeed()
    {
        var sync = new ClockSync();
        Assert.False(Corrects(20, 4));
        sync.Handle(new PauseChanged(true));
        Assert.False(Corrects(40, 1));
        sync.Handle(new PauseChanged(false));
        sync.Handle(new SimRunningChanged(false));
        Assert.False(Corrects(60, 1));
        sync.Handle(new SimRunningChanged(true));
        Assert.True(Corrects(80, 1));

        // Without a new report from the sim it does nothing.
        Assert.Null(sync.Step(Start.AddSeconds(200), 1));

        bool Corrects(int from, double rate) => Enumerable.Range(from, 15).Count(second =>
        {
            sync.Handle(new SimTime(Start.AddHours(-3)));
            return sync.Step(Start.AddSeconds(second), rate) is not null;
        }) > 0;
    }

    /// <summary>31 December is day 365 of 2026 and day 366 of 2028, a leap year. 24 December 2026 is day 358.</summary>
    [Theory]
    [InlineData(2026, 365, 86_399, "2026-12-31T23:59:59Z")]
    [InlineData(2028, 366, 0, "2028-12-31T00:00:00Z")]
    [InlineData(2026, 358, 71_180, "2026-12-24T19:46:20Z")]
    public void ReadsTheSimsDate(double year, double day, double seconds, string expected) =>
        Assert.Equal(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), SimTime.From(year, day, seconds)!.Utc);

    [Fact]
    public void ADateThatCannotBeIsNoDate()
    {
        Assert.Null(SimTime.From(0, 0, 0));
        Assert.Null(SimTime.From(2026, 400, 0));
        Assert.Null(SimTime.From(2026, 1, double.NaN));
    }

    [Fact]
    public void SendsOnlyWhatDiffers()
    {
        // From 20:46:20 on the 23rd to 19:47:00 on the 24th of December, day 358.
        var set = new SimCommand.SetClock(Start.AddDays(-1).AddHours(1), Start.AddSeconds(40), IsFullMinute: true);
        Assert.Equal([("ZULU_DAY_SET", 358u), ("ZULU_HOURS_SET", 19u), ("ZULU_MINUTES_SET", 47u), ("CLOCK_SECONDS_ZERO", 0u)], set.Events());
        Assert.Equal([("ZULU_HOURS_SET", 19u)], new SimCommand.SetClock(Start.AddHours(1), Start, IsFullMinute: false).Events());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheHostDoesItOnlyIfAsked(bool wanted)
    {
        var clock = new Cli.VirtualClock(Start);
        var aircraft = new AircraftState(40, -90, 200, 200, 0, 0, 288, 101_325);
        var sim = new FakeSimLink(aircraft);
        var engine = new WeatherEngine(new EngineOptions(), new SingleField(new EngineOptions()));
        await using var host = new WeatherHost(() => Task.FromResult<ISimLink>(sim), engine, NeverLoads, clock, _ => { }, () => wanted);
        for (var i = 0; i < 20; i++)
        {
            sim.Say(aircraft);
            sim.Say(new SimTime(clock.GetUtcNow().AddHours(-3)));
            await host.TickAsync(CancellationToken.None);
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(wanted, sim.Sent.OfType<SimCommand.SetClock>().Any());
    }

    private static async Task<WeatherData> NeverLoads(CancellationToken stop)
    {
        await Task.Delay(Timeout.Infinite, stop);
        throw new InvalidOperationException("never");
    }

    /// <summary>A sim whose clock starts this far off and obeys, one second after it is told.</summary>
    private static (double OffS, IReadOnlyList<SimCommand.SetClock> Sent) Fly(double offS, int seconds, double simSpeed = 1)
    {
        var sync = new ClockSync();
        var sim = Start.AddSeconds(offS);
        var sent = new List<SimCommand.SetClock>();
        for (var i = 0; i < seconds; i++)
        {
            sync.Handle(new SimTime(sim));
            sim = sim.AddSeconds(simSpeed);
            if (sync.Step(Start.AddSeconds(i), 1) is { } set)
            {
                sent.Add(set);
                var to = set.To;
                sim = new DateTimeOffset(to.Year, to.Month, to.Day, to.Hour, to.Minute, set.IsFullMinute ? 0 : sim.Second, TimeSpan.Zero);
            }
        }

        return ((sim - Start.AddSeconds(seconds)).Duration().TotalSeconds, sent);
    }
}
