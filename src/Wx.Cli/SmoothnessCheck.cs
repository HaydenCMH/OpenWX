using Wx.Core;
using Wx.Sim;

namespace Wx.Cli;

/// <summary>Watches the weather at the aircraft for anything that changes faster than the limits.</summary>
internal sealed class SmoothnessCheck(RateLimits limits)
{
    // Rounding hides or adds up to one step of the string, so a single second says little. Ten say more.
    private static readonly int[] WindowsS = [1, 10];

    private const double PressureStepPa = Units.PascalsPerInchHg / 100;
    private const double TemperatureStepK = 1;

    private readonly Queue<(DateTimeOffset Time, AircraftState State)> recent = [];

    public Dictionary<string, (double Share, DateTimeOffset Time, double Change, int Seconds)> Worst { get; } = [];

    public List<string> Breaches { get; } = [];

    /// <summary>Forgets what came before, as after a jump.</summary>
    public void Restart() => recent.Clear();

    public void Add(DateTimeOffset time, AircraftState state)
    {
        foreach (var (earlier, old) in recent)
        {
            var seconds = (int)Math.Round((time - earlier).TotalSeconds);
            if (!WindowsS.Contains(seconds))
            {
                continue;
            }

            // The limits hold for the aircraft's own time. Above 4 times the engine does not try to keep up.
            var simRate = Math.Clamp(Math.Max(old.SimRate, state.SimRate), 1, 4);
            var (a, b) = (WindVector.FromDirection(old.AmbientWindFromRad, old.AmbientWindMps), WindVector.FromDirection(state.AmbientWindFromRad, state.AmbientWindMps));

            // Directions are sent in whole degrees, which is more than a knot in a strong wind.
            var windStepMps = double.Hypot(Units.MpsPerKnot, Math.Max(a.SpeedMps, b.SpeedMps) * Units.DegreesToRadians(1));
            Check("wind, kt", new WindVector(b.UMps - a.UMps, b.VMps - a.VMps).SpeedMps, limits.WindMps, windStepMps, Units.MpsPerKnot);
            Check("pressure, hPa", Math.Abs(state.SeaLevelPressurePa - old.SeaLevelPressurePa), limits.PressurePa, PressureStepPa, Units.PascalsPerHectopascal);
            Check("temperature, C", Math.Abs(state.AmbientTemperatureK - old.AmbientTemperatureK), limits.TemperatureK, TemperatureStepK, 1);

            void Check(string name, double change, double perSecond, double step, double unit)
            {
                var share = change / ((perSecond * seconds * simRate) + step);
                if (share > Worst.GetValueOrDefault(name).Share)
                {
                    Worst[name] = (share, time, change / unit, seconds);
                }

                if (share > 1)
                {
                    Breaches.Add($"{time:HH:mm:ss}Z {name}: {change / unit:F2} in {seconds} s at {state.AltitudeM / Units.MetresPerFoot:F0} ft");
                }
            }
        }

        recent.Enqueue((time, state));
        while (recent.Count > WindowsS[^1])
        {
            recent.Dequeue();
        }
    }
}
