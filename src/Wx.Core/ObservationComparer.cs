namespace Wx.Core;

/// <summary>Describes how a read-back observation differs from the one sent, beyond rounding.</summary>
public static class ObservationComparer
{
    private const double SpeedToleranceMps = 0.6 * Units.MpsPerKnot;
    private const double DirectionToleranceRad = 1.1 * Math.PI / 180;
    private const double TemperatureToleranceK = 0.6;
    private const double PressureTolerancePa = 20; // half of 0.01 inHg, and a little
    private const double AltitudeToleranceM = 55 * Units.MetresPerFoot;

    public static IReadOnlyList<string> Compare(SimObservation sent, SimObservation read)
    {
        var differences = new List<string>();

        if (sent.SurfaceWind is { } sentWind)
        {
            if (read.SurfaceWind is not { } readWind)
            {
                differences.Add("surface wind missing");
            }
            else
            {
                CompareWind("surface wind", sentWind.Wind, readWind.Wind);
                Check("gust (kt)", Kt(sentWind.GustMps), Kt(readWind.GustMps), 0.6);
                if (sentWind.DepthM is not null)
                {
                    Same("surface turbulence", sentWind.Turbulence, readWind.Turbulence);
                    Same("surface shear", sentWind.Shear, readWind.Shear);
                }
            }
        }

        Each("&A wind", sent.TurbulentWinds, read.TurbulentWinds, (name, a, b) =>
        {
            Check($"{name} altitude (m)", a.AltitudeM, b.AltitudeM, AltitudeToleranceM);
            CompareWind(name, a.Wind, b.Wind);
            Same($"{name} turbulence", a.Turbulence, b.Turbulence);
            Same($"{name} shear", a.Shear, b.Shear);
        });
        Each("visibility", sent.Visibility, read.Visibility, (name, a, b) =>
            Check($"{name} (m)", a.VisibilityM, b.VisibilityM, Math.Max(100, a.VisibilityM * 0.05)));
        if (sent.Conditions.Count > 0)
        {
            Same("conditions", string.Join(' ', sent.Conditions), string.Join(' ', read.Conditions));
        }

        if (sent.SkyClear && read.Clouds.Count > 0)
        {
            differences.Add($"cloud layers: sent clear sky, read {read.Clouds.Count}");
        }

        Each("cloud", sent.Clouds, read.Clouds, (name, a, b) =>
        {
            Check($"{name} base (m)", a.BaseM, b.BaseM, AltitudeToleranceM);
            Same(name, a with { BaseM = 0, PrecipitationBaseM = 0 }, b with { BaseM = 0, PrecipitationBaseM = 0 });
        });

        // The sim derives extra temperature layers from winds aloft, so compare only the surface one then.
        var readTemperatures = sent.Aloft.Count > 0 ? [.. read.Temperatures.Take(sent.Temperatures.Count)] : read.Temperatures;
        Each("temperature", sent.Temperatures, readTemperatures, (name, a, b) =>
        {
            Check($"{name} (K)", a.TemperatureK, b.TemperatureK, TemperatureToleranceK);
            Check($"{name} dew point (K)", a.DewPointK, b.DewPointK, TemperatureToleranceK);
        });
        if (sent.PressurePa is not null)
        {
            // The sim reads pressure back in whole hPa with the decimals dropped. Its conversion runs
            // about 1 Pa below ours, so 1000.00 hPa comes back as 999.
            var droppedPa = sent.PressurePa - read.PressurePa;
            var isWholeHpa = read.PressurePa % Units.PascalsPerHectopascal == 0;
            if (!(isWholeHpa && droppedPa is >= 0 and <= 101))
            {
                Check("pressure (Pa)", sent.PressurePa, read.PressurePa, PressureTolerancePa);
            }
        }

        Each("aloft", sent.Aloft, read.Aloft, (name, a, b) =>
        {
            Check($"{name} altitude (m)", a.TopAltitudeM, b.TopAltitudeM, AltitudeToleranceM);
            Check($"{name} temperature (K)", a.TemperatureK, b.TemperatureK, TemperatureToleranceK);
            CompareWind(name, a.Wind, b.Wind);
        });
        return differences;

        void CompareWind(string name, WindVector a, WindVector b)
        {
            Check($"{name} speed (kt)", Kt(a.SpeedMps), Kt(b.SpeedMps), SpeedToleranceMps / Units.MpsPerKnot);
            var turn = Math.Abs(Math.IEEERemainder(a.FromRad - b.FromRad, 2 * Math.PI));
            if (a.SpeedMps > 0 && b.SpeedMps > 0 && turn > DirectionToleranceRad)
            {
                differences.Add($"{name} direction: sent {Units.RadiansToDegrees(a.FromRad):F0}, read {Units.RadiansToDegrees(b.FromRad):F0}");
            }
        }

        void Check(string name, double? a, double? b, double tolerance)
        {
            if (a is null != b is null || Math.Abs((a ?? 0) - (b ?? 0)) > tolerance)
            {
                differences.Add($"{name}: sent {Show(a)}, read {Show(b)}");
            }
        }

        void Same<T>(string name, T a, T b)
        {
            if (!EqualityComparer<T>.Default.Equals(a, b))
            {
                differences.Add($"{name}: sent [{a}], read [{b}]");
            }
        }

        void Each<T>(string name, IReadOnlyList<T> a, IReadOnlyList<T> b, Action<string, T, T> compare)
        {
            if (a.Count == 0)
            {
                return;
            }

            if (a.Count != b.Count)
            {
                differences.Add($"{name} layers: sent {a.Count}, read {b.Count}");
            }

            for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
            {
                compare($"{name} {i + 1}", a[i], b[i]);
            }
        }
    }

    private static double? Kt(double? mps) => mps / Units.MpsPerKnot;

    private static string Show(double? value) => value is { } number ? $"{number:F1}" : "nothing";
}
