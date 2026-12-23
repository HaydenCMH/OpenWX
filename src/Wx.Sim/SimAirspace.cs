using Wx.Core;

namespace Wx.Sim;

/// <summary>
/// Works out the weather at a point from the strings that were sent, the way P3D was measured to.
/// See "How stations blend" in docs/sim-findings.md. It is a model of the sim, not proof of what the sim does.
/// </summary>
/// <param name="builtIn">Stations the sim has from the start. Until set, they show the background.</param>
public sealed class SimAirspace(IEnumerable<StationSite> builtIn)
{
    private readonly Dictionary<string, Station> stations = builtIn.DistinctBy(s => s.Id).ToDictionary(s => s.Id, s => new Station(s));
    private const int StationsBlended = 3;
    private Sounding? background;
    private bool global;

    public bool Has(string id) => stations.ContainsKey(id);

    public void SetMode(bool isGlobal) => global = isGlobal;

    public bool Create(string id, GeoPoint position, double elevationM) => stations.TryAdd(id, new Station(new StationSite(id, position, elevationM)));

    public bool Set(SimObservation observation)
    {
        if (observation.StationId == SingleField.StationId)
        {
            background = new Sounding(observation, 0);
            return true;
        }

        if (!stations.TryGetValue(observation.StationId, out var station))
        {
            return false;
        }

        station.Weather = new Sounding(observation, station.Site.ElevationM);
        return true;
    }

    public AircraftState Fill(AircraftState aircraft)
    {
        if (background is null)
        {
            return aircraft;
        }

        var here = GeoPoint.FromDegrees(aircraft.LatitudeDeg, aircraft.LongitudeDeg);
        var (wind, temperatureK, pressurePa, total) = (default(WindVector), 0.0, 0.0, 0.0);
        foreach (var (station, distanceM) in Nearest(here))
        {
            var weather = station.Weather ?? background;
            var weight = 1 / (Math.Max(distanceM, 100) * Math.Max(distanceM, 100));
            var (w, k) = weather.At(aircraft.AltitudeM);
            wind = new WindVector(wind.UMps + (w.UMps * weight), wind.VMps + (w.VMps * weight));
            temperatureK += k * weight;
            pressurePa += weather.PressurePa * weight;
            total += weight;
        }

        if (total == 0)
        {
            ((wind, temperatureK), pressurePa, total) = (background.At(aircraft.AltitudeM), background.PressurePa, 1);
        }

        wind = new WindVector(wind.UMps / total, wind.VMps / total);
        return aircraft with
        {
            AmbientWindMps = wind.SpeedMps,
            AmbientWindFromRad = wind.FromRad,
            AmbientTemperatureK = temperatureK / total,
            SeaLevelPressurePa = pressurePa / total,
        };
    }

    /// <summary>The stations that count: the three nearest in this tile or, if it has none, in the tiles around it.</summary>
    private IEnumerable<(Station Station, double DistanceM)> Nearest(GeoPoint here)
    {
        if (global)
        {
            return [];
        }

        var tile = MapTile.Of(here);
        var candidates = stations.Values.Where(s => s.Tile == tile).ToArray();
        if (candidates.Length == 0)
        {
            candidates = [.. stations.Values.Where(s => s.Tile.Touches(tile))];
        }

        return candidates.Select(s => (s, s.Site.Position.DistanceM(here))).OrderBy(s => s.Item2).Take(StationsBlended);
    }

    private sealed class Station(StationSite site)
    {
        public StationSite Site { get; } = site;

        public MapTile Tile { get; } = MapTile.Of(site.Position);

        public Sounding? Weather { get; set; }
    }

    private sealed class Sounding
    {
        private const double SurfaceLayerM = 304;
        private const double LapseAboveTopKPerM = 0.0065;
        private readonly (double AltitudeM, WindVector Wind)[] winds;
        private readonly (double AltitudeM, double TemperatureK)[] temperatures;

        public Sounding(SimObservation observation, double elevationM)
        {
            var surface = observation.SurfaceWind?.Wind ?? default;
            winds = [(elevationM + SurfaceLayerM, surface), .. observation.TurbulentWinds.Select(l => (elevationM + l.AltitudeM, l.Wind))];
            temperatures = [.. observation.Temperatures.Select(l => (elevationM + (l.AltitudeM ?? 0), l.TemperatureK))];
            PressurePa = observation.PressurePa ?? 101_325;
        }

        public double PressurePa { get; }

        public (WindVector Wind, double TemperatureK) At(double altitudeM)
        {
            var (i, windWeight) = Find(winds.Length, n => winds[n].AltitudeM);
            var (j, weight) = Find(temperatures.Length, n => temperatures[n].AltitudeM);
            var aboveTopM = Math.Max(0, altitudeM - temperatures[^1].AltitudeM);
            return (
                WindVector.Lerp(winds[i].Wind, winds[Math.Min(i + 1, winds.Length - 1)].Wind, windWeight),
                double.Lerp(temperatures[j].TemperatureK, temperatures[Math.Min(j + 1, temperatures.Length - 1)].TemperatureK, weight) - (aboveTopM * LapseAboveTopKPerM));

            (int Below, double Weight) Find(int count, Func<int, double> altitudeOf)
            {
                var below = 0;
                while (below < count - 1 && altitudeOf(below + 1) <= altitudeM)
                {
                    below++;
                }

                return below == count - 1 ? (below, 0) : (below, Math.Clamp((altitudeM - altitudeOf(below)) / (altitudeOf(below + 1) - altitudeOf(below)), 0, 1));
            }
        }
    }
}
