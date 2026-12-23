using Wx.Core;
using Wx.Sim;

namespace Wx.Cli;

/// <summary>Sets real METARs at airports, reads them back, and compares them and the weather at the aircraft.</summary>
internal sealed class AirportProbe(ProbeSession session, ProbeReport report, TimeSpan second, IReadOnlyList<SurfaceReport> airports)
{
    /// <summary>The nearest reports that state everything the check compares.</summary>
    public static IReadOnlyList<SurfaceReport> ChooseNearest(MetarSnapshot snapshot, GeoPoint position, int count) =>
    [
        .. snapshot.Reports
            .Where(r => r is { ElevationM: not null, Metar: { Wind: not null, Visibility: not null, Clouds: not null, TemperatureK: not null, DewPointK: not null, PressurePa: not null } })
            .OrderBy(r => r.Position.DistanceM(position))
            .ThenBy(r => r.Metar.StationId, StringComparer.Ordinal)
            .Take(count),
    ];

    /// <returns>True if every airport read back what was sent.</returns>
    public async Task<bool> RunAsync()
    {
        var encoder = new ObservationEncoder();
        var home = GeoPoint.FromDegrees(session.Aircraft.LatitudeDeg, session.Aircraft.LongitudeDeg);
        await session.SendAsync(new SimCommand.SetModeCustom());
        await session.SendAsync(new SimCommand.SetDynamicUpdateRate(0));

        var sent = new List<(SurfaceReport Airport, ConvertedMetar Weather, string Text, uint PacketId)>();
        foreach (var airport in airports)
        {
            var weather = MetarConverter.Convert(airport.Metar);
            var text = encoder.Encode(weather.Observation);

            // Most airports already exist in the sim, and then this is refused. That is harmless.
            await session.PostAsync(new SimCommand.CreateStation(
                airport.Metar.StationId, airport.Metar.StationId, airport.Position.LatitudeDeg, airport.Position.LongitudeDeg, airport.ElevationM ?? 0));
            sent.Add((airport, weather, text, await session.PostAsync(new SimCommand.SetObservation(0, text))));
        }

        await Task.Delay(second * 5);
        var matches = 0;
        foreach (var (airport, weather, text, packetId) in sent)
        {
            report.Heading($"{airport.Metar.StationId}, {airport.Position.DistanceM(home) / 1852:F0} NM away");
            report.Line($"METAR:   {airport.RawText}");
            report.Line($"derived: {(weather.Derived.Count == 0 ? "nothing" : string.Join("; ", weather.Derived))}");
            report.Line($"left out: {(weather.LeftOut.Count == 0 ? "nothing" : string.Join(' ', weather.LeftOut))}");
            report.Line($"sent:    {text}");
            var read = await session.ReadAsync(id => new SimCommand.RequestStation(id, airport.Metar.StationId));
            report.Line($"read:    {read ?? "no answer"}");
            var problems = session.ExceptionsFor([packetId]).Select(e => e.Name).ToList();
            problems.AddRange(read is null ? ["no read-back"] : Compare(text, read));
            matches += problems.Count == 0 ? 1 : 0;
            report.Line(problems.Count == 0 ? "MATCH" : "DIFFERENT");
            foreach (var problem in problems)
            {
                report.Line($"  - {problem}");
            }
        }

        report.Heading("At the aircraft");
        var state = session.Aircraft;
        report.Line($"wind {Units.RadiansToDegrees(state.AmbientWindFromRad):F0}/{state.AmbientWindMps / Units.MpsPerKnot:F0} kt, "
            + $"{state.AmbientTemperatureK - Units.ZeroCelsiusK:F1} C, {state.SeaLevelPressurePa / Units.PascalsPerHectopascal:F1} hPa. "
            + $"Nearest airport set: {sent.MinBy(s => s.Airport.Position.DistanceM(home)).Airport.Metar.StationId}");
        report.Line();
        report.Line($"{matches} of {sent.Count} airports match");
        return matches == sent.Count;
    }

    private static IEnumerable<string> Compare(string sent, string read)
    {
        // The sim replaces cloud turbulence "none" with a random light or moderate (docs/sim-findings.md).
        var decoded = ObservationDecoder.Decode(read);
        return ObservationComparer.Compare(WithoutCloudTurbulence(ObservationDecoder.Decode(sent).Observation), WithoutCloudTurbulence(decoded.Observation))
            .Concat(decoded.Unrecognised.Select(u => $"not understood: {u}"));
    }

    private static SimObservation WithoutCloudTurbulence(SimObservation observation) =>
        observation with { Clouds = [.. observation.Clouds.Select(c => c with { Turbulence = Turbulence.None })] };
}
