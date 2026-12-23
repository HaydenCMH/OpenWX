using System.Globalization;
using Wx.Core;
using Wx.Sim;

namespace Wx.Cli;

/// <summary>
/// Sets METARs with model winds above them, then compares the wind at the aircraft with the model.
/// With <paramref name="lift"/> it takes a parked aircraft up through several altitudes and puts it back.
/// </summary>
internal sealed class AloftProbe(
    ProbeSession session, ProbeReport report, TimeSpan second, IReadOnlyList<SurfaceReport> airports, Func<GeoPoint, AtmosphereProfile> model, bool lift)
{
    public const int CheckAltitudeFt = 35_000;
    private const double SpeedToleranceKt = 5;
    private const double DirectionToleranceDeg = 10;

    // Below this a small error in U or V swings the direction widely, so it says little.
    private const double LeastSpeedForDirectionKt = 10;

    // Between model levels as well as near them, to show how the sim fills the gaps.
    private static readonly int[] AltitudesFt = [6_000, 10_000, 14_000, 18_000, 24_000, 30_000, CheckAltitudeFt, 39_000];

    /// <summary>The nearest reports with a known height. What else they lack comes from the model.</summary>
    public static IReadOnlyList<SurfaceReport> ChooseNearest(MetarSnapshot snapshot, GeoPoint position, int count) =>
    [
        .. snapshot.Reports
            .Where(r => r.ElevationM is not null)
            .OrderBy(r => r.Position.DistanceM(position))
            .ThenBy(r => r.Metar.StationId, StringComparer.Ordinal)
            .Take(count),
    ];

    /// <returns>True if the wind matched at every altitude tried.</returns>
    public async Task<bool> RunAsync()
    {
        var start = session.Aircraft;
        if (lift && !start.OnGround)
        {
            report.Line("STOPPED: --lift moves the aircraft, so it only works when parked on the ground.");
            return false;
        }

        await SetStationsAsync();
        report.Heading("Wind at the aircraft");
        report.Line("altitude    sim           model         verdict");
        if (!lift)
        {
            return Sample();
        }

        var allMatch = true;
        try
        {
            await session.PostAsync(new SimCommand.FreezeAircraft(true));
            foreach (var altitudeFt in AltitudesFt)
            {
                await session.PostAsync(new SimCommand.MoveAircraft(
                    start.LatitudeDeg, start.LongitudeDeg, altitudeFt * Units.MetresPerFoot, start.HeadingTrueRad, OnGround: false));
                await Task.Delay(second * 4);
                allMatch &= Sample();
            }
        }
        finally
        {
            await session.PostAsync(new SimCommand.MoveAircraft(
                start.LatitudeDeg, start.LongitudeDeg, start.AltitudeM, start.HeadingTrueRad, OnGround: true));
            await session.PostAsync(new SimCommand.FreezeAircraft(false));
        }

        await Task.Delay(second * 3);
        report.Line();
        report.Line($"aircraft put back: {session.Aircraft.AltitudeM:F0} m, was {start.AltitudeM:F0} m, {(session.Aircraft.OnGround ? "on the ground" : "NOT on the ground")}");
        return allMatch;
    }

    private async Task SetStationsAsync()
    {
        var encoder = new ObservationEncoder();
        await session.SendAsync(new SimCommand.SetModeCustom());
        await session.SendAsync(new SimCommand.SetDynamicUpdateRate(0));
        var sent = new List<(string Id, ConvertedMetar Weather, string Text, uint PacketId)>();
        foreach (var airport in airports)
        {
            var id = airport.Metar.StationId;
            var weather = StationWeather.Build(airport, model(airport.Position));
            var text = encoder.Encode(weather.Observation);
            await session.PostAsync(new SimCommand.CreateStation(id, id, airport.Position.LatitudeDeg, airport.Position.LongitudeDeg, airport.ElevationM ?? 0));
            sent.Add((id, weather, text, await session.PostAsync(new SimCommand.SetObservation(0, text))));
        }

        await Task.Delay(second * 5);
        report.Heading("Stations");
        foreach (var (id, weather, text, packetId) in sent)
        {
            var read = await session.ReadAsync(request => new SimCommand.RequestStation(request, id));
            var problems = session.ExceptionsFor([packetId]).Select(e => e.Name)
                .Concat(read is null ? ["no read-back"] : AirportProbe.Compare(text, read))
                .ToArray();
            report.Line($"{id}: {(problems.Length == 0 ? "MATCH" : "DIFFERENT")}, {text.Length} characters, derived: {(weather.Derived.Count == 0 ? "nothing" : string.Join("; ", weather.Derived))}");
            foreach (var problem in problems)
            {
                report.Line($"  - {problem}");
            }

            // One example in full, or any that differ.
            if (problems.Length > 0 || id == sent[0].Id)
            {
                report.Line($"  sent: {text}");
                report.Line($"  read: {read}");
            }
        }
    }

    private bool Sample()
    {
        var state = session.Aircraft;
        var expected = model(GeoPoint.FromDegrees(state.LatitudeDeg, state.LongitudeDeg)).At(state.AltitudeM);
        var expectedKt = expected.Wind.SpeedMps / Units.MpsPerKnot;
        var actualKt = state.AmbientWindMps / Units.MpsPerKnot;
        var turnDeg = Math.Abs(Units.RadiansToDegrees(Math.IEEERemainder(state.AmbientWindFromRad - expected.Wind.FromRad, 2 * Math.PI)));
        var matches = Math.Abs(actualKt - expectedKt) <= SpeedToleranceKt && (turnDeg <= DirectionToleranceDeg || expectedKt < LeastSpeedForDirectionKt);
        var verdict = state.AltitudeM - state.GroundAltitudeM < StationWeather.BlendEndM ? "too low to compare, climb above 3,000 ft"
            : matches ? "MATCH"
            : $"DIFFERENT by {actualKt - expectedKt:F0} kt and {turnDeg:F0} degrees";
        report.Line(string.Create(CultureInfo.InvariantCulture,
            $"{state.AltitudeM / Units.MetresPerFoot,6:F0} ft   {Show(state.AmbientWindFromRad, actualKt, state.AmbientTemperatureK)}   {Show(expected.Wind.FromRad, expectedKt, expected.TemperatureK)}   {verdict}"));
        return verdict == "MATCH";
    }

    private static string Show(double fromRad, double speedKt, double temperatureK) => string.Create(CultureInfo.InvariantCulture,
        $"{Units.RadiansToDegrees(fromRad):000}/{speedKt:000} {temperatureK - Units.ZeroCelsiusK,3:F0}C");
}
