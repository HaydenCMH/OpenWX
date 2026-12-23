using Wx.Core;
using Wx.Sim;

namespace Wx.Cli;

/// <summary>Injects test strings, reads them back and reports the differences.</summary>
internal sealed class StringProbe(ProbeSession session, ProbeReport report, TimeSpan second)
{
    private const string Station = "QWXA";
    private const double SentElevationM = 200;

    public async Task RunAsync()
    {
        var home = session.Aircraft;
        await ShowExistingWeatherAsync(home);

        report.Heading("Custom mode and a Q station");
        ShowExceptions("set custom mode", await session.SendAsync(new SimCommand.SetModeCustom()));
        ShowExceptions("stop dynamic weather", await session.SendAsync(new SimCommand.SetDynamicUpdateRate(0)));
        var create = new SimCommand.CreateStation(Station, "Wx probe", home.LatitudeDeg, home.LongitudeDeg, SentElevationM);
        ShowExceptions($"create {Station} at {SentElevationM} m", await session.SendAsync(create));
        try
        {
            ShowExceptions("create it again", await session.SendAsync(create));
            foreach (var (name, text) in Cases())
            {
                await RunCaseAsync(name, text);
            }

            await ObserveWindChangeAsync();
            await RunGlobalAsync();
        }
        finally
        {
            report.Heading("Clean up");
            ShowExceptions("return to custom mode", await session.SendAsync(new SimCommand.SetModeCustom()));
            ShowExceptions($"remove {Station}", await session.SendAsync(new SimCommand.RemoveStation(Station)));
        }
    }

    internal static IReadOnlyList<(string Name, string Text)> Cases()
    {
        var minus = new ObservationEncoder(NegativeStyle.Minus);
        var letterM = new ObservationEncoder(NegativeStyle.LetterM);
        var basic = new SimObservation(Station)
        {
            SurfaceWind = new SurfaceWind(Wind(270, 15), DepthM: 300),
            Visibility = [new VisibilityLayer(50_000)],
            Clouds = [new CloudLayer(CloudType.CU, 2, Feet(4000))],
            Temperatures = [new TemperatureLayer(Celsius(15), Celsius(5))],
            PressurePa = 29.80 * Units.PascalsPerInchHg,
        };
        var cold = basic with { Temperatures = [new TemperatureLayer(Celsius(-5), Celsius(-10))] };
        var aloft = basic with
        {
            Aloft =
            [
                new AloftLayer(Feet(3000), Celsius(9), Wind(280, 25)),
                new AloftLayer(Feet(10000), Celsius(-5), Wind(290, 40)),
                new AloftLayer(Feet(18000), Celsius(-21), Wind(300, 60)),
                new AloftLayer(Feet(35000), Celsius(-54), Wind(310, 110)),
                new AloftLayer(Feet(45000), Celsius(-57), Wind(320, 70)),
            ],
        };

        return
        [
            ("Basic surface weather", minus.Encode(basic)),
            ("Negative temperature with a minus", minus.Encode(cold)),
            ("Negative temperature with M", letterM.Encode(cold)),
            ("Winds aloft, @@@ form, minus", minus.Encode(aloft)),
            ("Winds aloft, @@@ form, M", letterM.Encode(aloft)),
            ("Winds aloft, &A form with turbulence", minus.Encode(basic with
            {
                TurbulentWinds =
                [
                    new TurbulentWindLayer(1000, Wind(280, 25), Turbulence.Light, WindShear.Gradual),
                    new TurbulentWindLayer(3000, Wind(290, 40), Turbulence.Moderate, WindShear.Moderate),
                    new TurbulentWindLayer(10_700, Wind(310, 110), Turbulence.None, WindShear.Steep),
                ],
            })),
            ("Gusts, variable direction and turbulence", minus.Encode(basic with
            {
                SurfaceWind = new SurfaceWind(
                    Wind(230, 18), 30 * Units.MpsPerKnot, 300, Turbulence.Moderate, WindShear.Moderate,
                    Units.DegreesToRadians(200), Units.DegreesToRadians(260)),
            })),
            ("Fog, four-digit metres", minus.Encode(basic with
            {
                SurfaceWind = new SurfaceWind(default, DepthM: 300),
                Visibility = [new VisibilityLayer(800, 0, 100), new VisibilityLayer(20_000, 100, 5000)],
                Conditions = ["FG"],
            })),
            ("Five-digit metres", $"{Station} 000000Z 27015KT 05000NDV 2CU040 15/05 A2980"),
            ("Storm: rain, icing, three cloud layers", minus.Encode(basic with
            {
                Visibility = [new VisibilityLayer(6000)],
                Conditions = ["+TSRA"],
                Clouds =
                [
                    new CloudLayer(CloudType.ST, 4, Feet(1500)),
                    new CloudLayer(CloudType.CB, 6, Feet(3000), CloudTop.Anvil, Turbulence.Heavy, PrecipitationRate.Heavy, PrecipitationType.Rain, 0, Icing.Moderate),
                    new CloudLayer(CloudType.CI, 5, Feet(30000)),
                ],
            })),
            ("Temperature layers", minus.Encode(basic with
            {
                Temperatures =
                [
                    new TemperatureLayer(Celsius(15), Celsius(5), 0),
                    new TemperatureLayer(Celsius(-5), Celsius(-15), 3000),
                    new TemperatureLayer(Celsius(-54), Celsius(-70), 10_700),
                ],
            })),
            ("Pressure in hPa", $"{Station} 000000Z 27015KT 50KM 2CU040 15/05 Q1009"),
            ("Forty winds-aloft layers", minus.Encode(basic with
            {
                Aloft = [.. Enumerable.Range(1, 40).Select(i => new AloftLayer(Feet(i * 1000), Celsius(15 - (2 * i)), Wind(270 + i, 10 + (2 * i))))],
            })),
            ("Nonsense, which should be rejected", $"{Station} 000000Z THIS IS NOT WEATHER"),
        ];
    }

    private async Task ShowExistingWeatherAsync(AircraftState home)
    {
        report.Heading("Weather before the probe");
        var nearest = await session.ReadAsync(id => new SimCommand.RequestNearestStation(id, home.LatitudeDeg, home.LongitudeDeg));
        report.Line($"nearest station: {nearest ?? "no answer"}");
        var here = await session.ReadAsync(id => new SimCommand.RequestInterpolated(id, home.LatitudeDeg, home.LongitudeDeg, home.AltitudeM));
        report.Line($"interpolated:    {here ?? "no answer"}");
        ShowAmbient("ambient");
    }

    private async Task RunCaseAsync(string name, string text)
    {
        report.Heading(name);
        report.Line($"sent: {text}");
        var exceptions = await session.SendAsync(new SimCommand.SetObservation(0, text));
        ShowExceptions("result", exceptions);
        var read = await session.ReadAsync(id => new SimCommand.RequestStation(id, Station));
        report.Line($"read: {read ?? "no answer"}");
        if (read is null || exceptions.Count > 0)
        {
            return;
        }

        var sent = ObservationDecoder.Decode(text);
        if (sent.Unrecognised.Count > 0)
        {
            report.Line("NOT REJECTED: the sim took an invalid string without an exception");
            return;
        }

        var decoded = ObservationDecoder.Decode(read);
        report.Line($"elevation read back: {decoded.ElevationM?.ToString("F0") ?? "none"} (sent {SentElevationM:F0} m)");
        if (decoded.Unrecognised.Count > 0)
        {
            report.Line($"NOT UNDERSTOOD: {string.Join(' ', decoded.Unrecognised)}");
        }

        var differences = ObservationComparer.Compare(sent.Observation, decoded.Observation);
        report.Line(differences.Count == 0 ? "MATCH" : "DIFFERENT");
        foreach (var difference in differences)
        {
            report.Line($"  - {difference}");
        }
    }

    /// <summary>Shows whether the sim smooths a wind change at the aircraft or steps it.</summary>
    private async Task ObserveWindChangeAsync()
    {
        report.Heading("Wind at the aircraft after a change from 270/15 to 090/30");
        await session.SendAsync(new SimCommand.SetObservation(0, $"{Station} 000000Z 27015KT 50KM 15/05 A2980"));
        await Task.Delay(second * 15);
        ShowAmbient("settled on 270/15");
        await session.PostAsync(new SimCommand.SetObservation(0, $"{Station} 000000Z 09030KT 50KM 05/00 A3010"));
        for (var elapsed = 1; elapsed <= 30; elapsed++)
        {
            await Task.Delay(second);
            ShowAmbient($"{elapsed,2} s");
        }
    }

    private async Task RunGlobalAsync()
    {
        report.Heading("Global mode");
        const string text = "GLOB 000000Z 18020KT 50KM 2CU040 10/02 A2990 @@@ 100 -5 200 40 | 350 -54 220 90 |";
        ShowExceptions("set global mode", await session.SendAsync(new SimCommand.SetModeGlobal()));
        report.Line($"sent: {text}");
        ShowExceptions("result", await session.SendAsync(new SimCommand.SetObservation(0, text)));
        report.Line($"read: {await session.ReadAsync(id => new SimCommand.RequestStation(id, "GLOB")) ?? "no answer"}");
        await Task.Delay(second * 15);
        ShowAmbient("after 15 s");
    }

    private void ShowExceptions(string action, IReadOnlyList<SimException> exceptions) =>
        report.Line($"{action}: {(exceptions.Count == 0 ? "accepted" : string.Join(", ", exceptions.Select(e => $"{e.Name} (parameter {e.ParameterIndex})")))}");

    private void ShowAmbient(string label)
    {
        var state = session.Aircraft;
        report.Line(
            $"{label}: wind {Units.RadiansToDegrees(state.AmbientWindFromRad):F0}/{state.AmbientWindMps / Units.MpsPerKnot:F1} kt, "
            + $"{state.AmbientTemperatureK - Units.ZeroCelsiusK:F1} C, {state.SeaLevelPressurePa / Units.PascalsPerHectopascal:F1} hPa");
    }

    private static WindVector Wind(double fromDeg, double speedKt) =>
        WindVector.FromDirection(Units.DegreesToRadians(fromDeg), speedKt * Units.MpsPerKnot);

    private static double Celsius(double celsius) => celsius + Units.ZeroCelsiusK;

    private static double Feet(double feet) => feet * Units.MetresPerFoot;
}
