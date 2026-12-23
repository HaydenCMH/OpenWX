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

    // After a jump in height the sim's wind speed and temperature lag by 3 to more than 6 s (docs/sim-findings.md).
    private const int LongestWaitSeconds = 20;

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
            return await SampleAsync(LongestWaitSeconds);
        }

        var allMatch = true;
        try
        {
            await session.PostAsync(new SimCommand.FreezeAircraft(true));
            foreach (var altitudeFt in AltitudesFt)
            {
                await session.PostAsync(new SimCommand.MoveAircraft(
                    start.LatitudeDeg, start.LongitudeDeg, altitudeFt * Units.MetresPerFoot, start.HeadingTrueRad, OnGround: false));
                allMatch &= await SampleAsync(LongestWaitSeconds);
            }
        }
        finally
        {
            await session.PostAsync(new SimCommand.MoveAircraft(
                start.LatitudeDeg, start.LongitudeDeg, start.AltitudeM, start.HeadingTrueRad, OnGround: true));
            await session.PostAsync(new SimCommand.FreezeAircraft(false));

            // Moving the aircraft releases its parking brake, and then it rolls away.
            await Task.Delay(second * 2);
            if (start.ParkingBrakeSet && !session.Aircraft.ParkingBrakeSet)
            {
                await session.PostAsync(new SimCommand.ToggleParkingBrake());
            }
        }

        await Task.Delay(second * 4);
        return CheckPutBack(start, session.Aircraft) && allMatch;
    }

    private bool CheckPutBack(AircraftState start, AircraftState end)
    {
        var movedM = GeoPoint.FromDegrees(start.LatitudeDeg, start.LongitudeDeg).DistanceM(GeoPoint.FromDegrees(end.LatitudeDeg, end.LongitudeDeg));
        var isBack = end.OnGround && movedM < 10 && Math.Abs(end.AltitudeM - start.AltitudeM) < 1
            && end.ParkingBrakeSet == start.ParkingBrakeSet && end.GroundSpeedMps < start.GroundSpeedMps + 0.2;
        report.Line();
        report.Line($"aircraft {(isBack ? "is back where it was" : "is NOT as it was, please check it")}: {movedM:F1} m away, {end.AltitudeM - start.AltitudeM:F1} m higher, "
            + $"{(end.OnGround ? "on the ground" : "in the air")}, parking brake {(end.ParkingBrakeSet ? "on" : "off")} (was {(start.ParkingBrakeSet ? "on" : "off")}), {end.GroundSpeedMps:F1} m/s");
        return isBack;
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

    /// <summary>Waits for two matching readings in a row, a second apart, and reports the last reading either way.</summary>
    private async Task<bool> SampleAsync(int longestWaitSeconds)
    {
        var (matched, line) = (false, "");
        for (var waited = 1; waited <= longestWaitSeconds; waited++)
        {
            await Task.Delay(second);
            var before = matched;
            (matched, line) = Judge(session.Aircraft);
            if (before && matched)
            {
                report.Line($"{line} after {waited} s");
                return true;
            }
        }

        report.Line($"{line} after {longestWaitSeconds} s");
        return false;
    }

    private (bool Matches, string Line) Judge(AircraftState state)
    {
        var expected = model(GeoPoint.FromDegrees(state.LatitudeDeg, state.LongitudeDeg)).At(state.AltitudeM);
        var expectedKt = expected.Wind.SpeedMps / Units.MpsPerKnot;
        var actualKt = state.AmbientWindMps / Units.MpsPerKnot;
        var turnDeg = Math.Abs(Units.RadiansToDegrees(Math.IEEERemainder(state.AmbientWindFromRad - expected.Wind.FromRad, 2 * Math.PI)));
        var matches = Math.Abs(actualKt - expectedKt) <= SpeedToleranceKt && (turnDeg <= DirectionToleranceDeg || expectedKt < LeastSpeedForDirectionKt);
        var verdict = state.AltitudeM - state.GroundAltitudeM < StationWeather.BlendEndM ? "too low to compare, climb above 3,000 ft"
            : matches ? "MATCH"
            : $"DIFFERENT by {actualKt - expectedKt:F0} kt and {turnDeg:F0} degrees";
        return (verdict == "MATCH", string.Create(CultureInfo.InvariantCulture,
            $"{state.AltitudeM / Units.MetresPerFoot,6:F0} ft   {Show(state.AmbientWindFromRad, actualKt, state.AmbientTemperatureK)}   {Show(expected.Wind.FromRad, expectedKt, expected.TemperatureK)}   {verdict}"));
    }

    private static string Show(double fromRad, double speedKt, double temperatureK) => string.Create(CultureInfo.InvariantCulture,
        $"{Units.RadiansToDegrees(fromRad):000}/{speedKt:000} {temperatureK - Units.ZeroCelsiusK,3:F0}C");
}
