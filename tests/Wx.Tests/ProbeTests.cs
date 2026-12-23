using System.Runtime.CompilerServices;
using Wx.Cli;
using Wx.Core;
using Wx.Sim;

namespace Wx.Tests;

/// <summary>Runs the probes against the fake, to prove the tool works before it meets the sim.</summary>
public class ProbeTests
{
    private static readonly AircraftState Aircraft = new(47.45, -122.31, 132, 130, 5, 1, 288, 101325);

    [Fact]
    public async Task StringProbeReportsMatchesAndRejections()
    {
        var (link, report) = await RunAsync((session, report) => new StringProbe(session, report, TimeSpan.FromMilliseconds(1)).RunAsync());

        Assert.Equal(13, Count(report, "\nMATCH"));
        Assert.Equal(0, Count(report, "\nDIFFERENT"));
        Assert.Contains("create it again: WEATHER_UNABLE_TO_CREATE_STATION", report, StringComparison.Ordinal);
        Assert.Contains("result: WEATHER_INVALID_METAR", report, StringComparison.Ordinal);
        Assert.IsType<SimCommand.RemoveStation>(link.Sent[^1]);
    }

    [Fact]
    public async Task CloudProbeRemovesEveryStationItCreates()
    {
        var (link, _) = await RunAsync((session, report) => new CloudProbe(session, report, TimeSpan.FromMilliseconds(1)).RunAsync());

        var created = link.Sent.OfType<SimCommand.CreateStation>().Select(c => c.Id).ToArray();
        Assert.Equal(9, created.Length);
        Assert.Equal(created, link.Sent.OfType<SimCommand.RemoveStation>().Select(c => c.Id));
    }

    [Fact]
    public async Task AirportProbeSetsTheNearestFiveAndFindsThemMatching()
    {
        var airports = AirportProbe.ChooseNearest(MetarTests.Captured(), GeoPoint.FromDegrees(Aircraft.LatitudeDeg, Aircraft.LongitudeDeg), 5);
        var (link, report) = await RunAsync((session, report) => new AirportProbe(session, report, TimeSpan.FromMilliseconds(5), airports).RunAsync());

        Assert.Equal("KSEA", airports[0].Metar.StationId);
        Assert.Equal(5, link.Sent.OfType<SimCommand.SetObservation>().Count());
        Assert.Contains("5 of 5 airports match", report, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeMessageMatchesTheBridgeLayout() => Assert.Equal(64, Unsafe.SizeOf<NativeMessage>());

    private static async Task<(FakeSimLink Link, string Report)> RunAsync(Func<ProbeSession, ProbeReport, Task> probe)
    {
        await using var link = new FakeSimLink(Aircraft);
        var session = new ProbeSession(link, TimeSpan.FromMilliseconds(20));
        var report = new ProbeReport(TextWriter.Null);
        _ = session.PumpAsync();
        await session.PostAsync(new SimCommand.SetDynamicUpdateRate(0));
        await session.FirstState;
        await probe(session, report);
        return (link, report.Text.ReplaceLineEndings("\n"));
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;
}
