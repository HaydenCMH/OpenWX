using Wx.App;
using Wx.Core;
using Wx.Sim;
using Wx.Sources;

namespace Wx.Cli;

/// <summary>
/// Four hours of flight in which everything that can go wrong does: the network, the servers' data, the disk, the clock
/// and the sim. Uses the real host, downloads and decoders. Only the sim, the servers and the clock are stand-ins.
/// </summary>
internal sealed class EnduranceCommand(string prefix, SourceOptions sources, int seed)
{
    private static readonly TimeSpan Length = TimeSpan.FromHours(4);
    private static readonly TimeSpan RecoveryTime = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan LongestFirstDownload = TimeSpan.FromMinutes(6);
    private static readonly TimeSpan LongestGoodbye = TimeSpan.FromSeconds(10);
    private const double LargestGrowthMB = 5;
    private const double LeastShareWithTops = 0.7; // Clear skies need none, and the add-on is silent for a while.
    private const double Hour = 3600;

    private readonly Recording recording = new(prefix, sources.GfsLevelsHpa);
    private readonly List<string> problems = [];
    private int calls;
    private bool mustBeSilent;

    public sealed record Result(bool Passed, IReadOnlyList<string> Problems);

    /// <param name="checkMemory">Only meaningful if nothing else runs in this process.</param>
    public async Task<Result> RunAsync(EngineOptions options, TextWriter output, bool checkMemory)
    {
        var folder = Directory.CreateTempSubdirectory("wx-endurance-");
        var unobserved = 0;
        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e) => Interlocked.Increment(ref unobserved);
        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            await FlyAsync(options, output, folder.FullName, checkMemory);
        }
        finally
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
            folder.Delete(recursive: true);
        }

        if (checkMemory && unobserved > 0)
        {
            problems.Add($"{unobserved} errors that nothing handled");
        }

        foreach (var problem in problems.Take(12))
        {
            output.WriteLine($"  PROBLEM {problem}");
        }

        output.WriteLine(problems.Count == 0 ? "  passed" : $"  FAILED with {problems.Count} problems");
        return new Result(problems.Count == 0, problems);
    }

    private async Task FlyAsync(EngineOptions options, TextWriter output, string folder, bool checkMemory)
    {
        var start = recording.Track[0].Time;
        var clock = new VirtualClock(start);
        using var server = new RecordedServer(recording, clock, new Random(seed));
        using var http = new HttpClient(server);
        var retrying = new RetryingHttp(http, clock, new Random(seed + 1));
        var chosen = sources with { CacheDirectory = folder, MinimumMetarCount = 50 };
        var downloader = new CachedDownloader(retrying, folder, clock);
        var loader = new WeatherLoader(new MetarSource(downloader, chosen), new GfsSource(retrying, chosen, clock), new SigmetSource(downloader, chosen));
        var engine = new WeatherEngine(options, options.Depiction == Depiction.SingleField ? new SingleField(options) : new StationGrid(options, recording.Sites));
        FakeSimLink? sim = null;
        FakeCloudAddOn? addOn = null;
        var (skies, skiesWithTops) = (0, 0);
        var (flownS, row, connections, second) = (0.0, 0, 0, 0);
        var simUp = true;
        var state = recording.StateAt(start, 0);
        void Log(string text)
        {
            output.WriteLine($"  {clock.GetUtcNow():HH:mm:ss}Z {(text.Length > 200 ? text[..200] + "..." : text)}");
            if (text.StartsWith("Unexpected", StringComparison.Ordinal) || text.StartsWith("The sim refused", StringComparison.Ordinal))
            {
                problems.Add(text);
            }
        }

        var host = new WeatherHost(Connect, engine, loader.LoadAsync, clock, Log);
        Task<ISimLink> Connect()
        {
            if (!simUp)
            {
                throw new SimDisconnectedException("not running");
            }

            connections++;
            sim = NewSim(state);
            addOn = new FakeCloudAddOn(sim);
            return Task.FromResult<ISimLink>(new WatchedLink(options.Depiction == Depiction.SingleField ? new CloudTopLink(sim, addOn, clock) : sim, Watch));
        }

        var check = new SmoothnessCheck(options.Limits);
        var (busiest, lastTroubleS, comparedS) = (0, 0, 0);
        var memoryMB = new List<double>();
        var locks = new List<FileStream>();
        var (before, hadData) = (Trouble.None, false);
        for (; second <= Length.TotalSeconds; second++)
        {
            var trouble = TroubleAt(second);
            var (happening, began, ended) = (trouble, trouble & ~before, before & ~trouble);
            before = trouble;

            // The world outside.
            server.Network = happening.HasFlag(Trouble.NetworkDown) ? NetworkState.Down : happening.HasFlag(Trouble.NetworkBroken) ? NetworkState.Broken : NetworkState.Normal;
            clock.Offset = happening.HasFlag(Trouble.ClockSetBack) ? TimeSpan.FromMinutes(-10) : TimeSpan.Zero;
            if (began.HasFlag(Trouble.DiskLocked))
            {
                locks.AddRange(Directory.GetFiles(folder).Select(f => new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None)));
            }
            else if (ended.HasFlag(Trouble.DiskLocked))
            {
                locks.ForEach(f => f.Dispose());
                locks.Clear();
            }

            // The sim.
            if ((began & (Trouble.SimClosed | Trouble.SimCrashed)) != 0)
            {
                simUp = false;
                sim?.Quit(crashed: began.HasFlag(Trouble.SimCrashed));
            }
            else if ((happening & (Trouble.SimClosed | Trouble.SimCrashed)) == 0)
            {
                simUp = true;
            }

            if (addOn is not null)
            {
                addOn.Silent = happening.HasFlag(Trouble.AddOnSilent);
            }

            var paused = happening.HasFlag(Trouble.Paused);
            var menu = happening.HasFlag(Trouble.Menu);
            var frozen = happening.HasFlag(Trouble.Frozen);
            var slewing = happening.HasFlag(Trouble.Slewing);
            var simRate = happening.HasFlag(Trouble.Rate2) ? 2 : happening.HasFlag(Trouble.Rate4) ? 4 : happening.HasFlag(Trouble.Rate16) ? 16 : 1;
            flownS += !simUp || paused || menu || frozen ? 0 : slewing ? 15 : simRate;
            var time = start.AddSeconds(flownS);
            while (row < recording.Track.Count - 2 && recording.Track[row + 1].Time <= time)
            {
                row++;
            }

            state = recording.StateAt(time, row) with { SimRate = simRate, Slewing = slewing };
            if (sim is not null && simUp && !frozen)
            {
                if ((began | ended).HasFlag(Trouble.Paused))
                {
                    sim.Say(new PauseChanged(paused));
                }

                if ((began | ended).HasFlag(Trouble.Menu))
                {
                    sim.Say(new SimRunningChanged(!menu));
                }

                if (began.HasFlag(Trouble.TakenOver))
                {
                    sim.Say(new WeatherModeChanged(WeatherMode.Theme));
                }

                if (began.HasFlag(Trouble.FlightLoad) || ended.HasFlag(Trouble.TakenOver))
                {
                    // As far as we know the flight brings its own weather, and the stations we made are gone.
                    sim.LoadFlight(NewAirspace());
                    sim.Say(new WeatherModeChanged(WeatherMode.Theme));
                    sim.Say(new FlightLoaded());
                }

                state = sim.Fly(state);
                sim.Say(state);
            }

            // Ours.
            var setBefore = (addOn, addOn?.Count ?? 0);
            (calls, mustBeSilent) = (0, paused || menu || slewing || happening.HasFlag(Trouble.TakenOver));
            clock.Advance(TimeSpan.FromSeconds(1));
            await host.TickAsync(CancellationToken.None);
            busiest = Math.Max(busiest, calls);
            if (options.Depiction == Depiction.SingleField && calls > 0 && second - lastTroubleS > RecoveryTime.TotalSeconds)
            {
                skies++;
                skiesWithTops += addOn == setBefore.addOn && addOn!.Count > setBefore.Item2 ? 1 : 0;
            }

            while (host.IsLoading && !clock.HasTimers)
            {
                // Let a download get as far as it can before time moves on.
                await Task.Delay(1);
            }

            if (engine.Air is null && !hadData)
            {
                // Nothing to show until the first download succeeds.
                lastTroubleS = second;
                check.Restart();
                if (second == (int)LongestFirstDownload.TotalSeconds)
                {
                    problems.Add("no weather yet, though the network has long been back");
                }

                continue;
            }

            hadData = true;
            if ((happening & ~(Trouble.NetworkDown | Trouble.NetworkBroken | Trouble.DiskLocked | Trouble.AddOnSilent | Trouble.Rate2 | Trouble.Rate4 | Trouble.Rate16 | Trouble.Paused)) != 0)
            {
                lastTroubleS = second;
                check.Restart();
            }
            else if (second - lastTroubleS > RecoveryTime.TotalSeconds)
            {
                // Whatever else is going on, the weather is there, is what we meant, and changes gently.
                check.Add(start.AddSeconds(second), state);
                comparedS++;
                var felt = WindVector.FromDirection(state.AmbientWindFromRad, state.AmbientWindMps);
                var meant = engine.Air?.At(state.AltitudeM).Wind;
                if (meant is not { } wind || new WindVector(felt.UMps - wind.UMps, felt.VMps - wind.VMps).SpeedMps > 8 * simRate * Units.MpsPerKnot)
                {
                    problems.Add($"{clock.GetUtcNow():HH:mm:ss}Z the wind is {felt} and should be {meant?.ToString() ?? "set"}");
                }
            }

            if (checkMemory && second % 900 == 0)
            {
                memoryMB.Add(GC.GetTotalMemory(forceFullCollection: true) / 1e6);
            }
        }

        // By now the data is fresh again, so the sim must show the model's wind.
        var truth = recording.ModelAt(clock.GetUtcNow()).ProfileAt(GeoPoint.FromDegrees(state.LatitudeDeg, state.LongitudeDeg), clock.GetUtcNow()).At(state.AltitudeM).Wind;
        var last = WindVector.FromDirection(state.AmbientWindFromRad, state.AmbientWindMps);
        var offKt = new WindVector(last.UMps - truth.UMps, last.VMps - truth.VMps).SpeedMps / Units.MpsPerKnot;
        if (offKt > 5)
        {
            problems.Add($"at the end the wind is {offKt:F1} kt from the model");
        }

        try
        {
            await host.DisposeAsync().AsTask().WaitAsync(LongestGoodbye);
        }
        catch (TimeoutException)
        {
            problems.Add("it did not stop when asked");
        }

        problems.AddRange(check.Breaches);
        if (busiest > options.CallsPerSecond)
        {
            problems.Add($"{busiest} weather calls in one second");
        }

        output.WriteLine($"  {Length.TotalHours:F0} h, seed {seed}: {connections} connections, {server.Requests} requests of which {server.Faults} failed, at most {busiest} calls in a second");
        output.WriteLine($"  weather checked for {comparedS / Hour:F1} h; at the end the wind is {offKt:F1} kt from the model");
        foreach (var (name, worst) in check.Worst)
        {
            output.WriteLine($"  fastest {name}: {worst.Change:F2} in {worst.Seconds} s at {worst.Time:HH:mm:ss}Z, {worst.Share:P0} of what is allowed");
        }

        if (options.Depiction == Depiction.SingleField)
        {
            output.WriteLine($"  cloud tops set in {skiesWithTops} of {skies} seconds with a change of weather");
            if (skiesWithTops < skies * LeastShareWithTops)
            {
                problems.Add("cloud tops were left to the sim too often");
            }
        }

        if (checkMemory)
        {
            // The first hour fills the caches.
            var (early, late) = (memoryMB[4..9].Average(), memoryMB[^5..].Average());
            output.WriteLine($"  memory: {early:F1} MB in the second hour, {late:F1} MB in the last");
            if (late - early > LargestGrowthMB)
            {
                problems.Add($"memory grew by {late - early:F1} MB");
            }
        }
    }

    private void Watch(SimCommand command)
    {
        calls++;
        if (mustBeSilent)
        {
            problems.Add($"sent while it should not: {command}");
        }
    }

    private SimAirspace NewAirspace() => new(recording.Sites.Where(s => Recording.IsInSim(s.Id)));

    private FakeSimLink NewSim(AircraftState state)
    {
        var sim = new FakeSimLink(state, airspace: NewAirspace(), keepSent: false);
        sim.Say(new PauseChanged(false));
        sim.Say(new SimRunningChanged(true));
        return sim;
    }

    [Flags]
    private enum Trouble
    {
        None = 0,
        NetworkDown = 1,
        NetworkBroken = 2,
        DiskLocked = 4,
        ClockSetBack = 8,
        SimClosed = 16,
        SimCrashed = 32,
        Frozen = 64,
        Paused = 128,
        Menu = 256,
        Slewing = 512,
        FlightLoad = 1024,
        TakenOver = 2048,
        Rate2 = 4096,
        Rate4 = 8192,
        Rate16 = 16384,
        AddOnSilent = 32768,
    }

    /// <summary>What goes wrong when, in minutes. Every kind happens at least once, some of them together.</summary>
    private static readonly (double From, double To, Trouble Trouble)[] Script =
    [
        (0, 1, Trouble.SimClosed), // Started before the sim.
        (0, 3, Trouble.NetworkDown), // And without a network.
        (10, 13, Trouble.Paused),
        (18, 23, Trouble.Rate2),
        (25, 28, Trouble.AddOnSilent),
        (30, 33, Trouble.SimClosed),
        (40, 42, Trouble.Slewing), // Some 240 NM.
        (50, 100, Trouble.NetworkDown),
        (65, 67, Trouble.SimCrashed),
        (75, 76, Trouble.Menu),
        (84, 84.2, Trouble.Slewing), // Too short to count as a new place.
        (90, 90.7, Trouble.Frozen),
        (105, 113, Trouble.Rate4),
        (116, 116.1, Trouble.FlightLoad),
        (116, 116.4, Trouble.Menu),
        (122, 125, Trouble.TakenOver),
        (130, 150, Trouble.NetworkBroken),
        (140, 170, Trouble.DiskLocked),
        (152, 155, Trouble.Rate16),
        (158, 160, Trouble.ClockSetBack),
        (165, 180, Trouble.NetworkBroken),
        (172, 173, Trouble.SimCrashed),
        (174, 175, Trouble.SimClosed),
        (182, 200, Trouble.Paused),
        (205, 205.1, Trouble.FlightLoad),
        (210, 211, Trouble.SimClosed),
    ];

    private static Trouble TroubleAt(int second) =>
        Script.Where(s => second >= s.From * 60 && second < s.To * 60).Aggregate(Trouble.None, (all, s) => all | s.Trouble);

    /// <summary>Passes everything on, and shows each command to the check.</summary>
    private sealed class WatchedLink(ISimLink inner, Action<SimCommand> watch) : ISimLink
    {
        public System.Threading.Channels.ChannelReader<SimMessage> Messages => inner.Messages;

        public Task<uint> SendAsync(SimCommand command)
        {
            watch(command);
            return inner.SendAsync(command);
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
