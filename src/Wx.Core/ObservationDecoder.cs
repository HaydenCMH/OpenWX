using System.Globalization;
using System.Text.RegularExpressions;

namespace Wx.Core;

/// <param name="ElevationM">Station elevation, which P3D adds when a string is read back.</param>
/// <param name="Unrecognised">Tokens the decoder did not understand, in order.</param>
public sealed record DecodedObservation(SimObservation Observation, double? ElevationM, IReadOnlyList<string> Unrecognised);

/// <summary>
/// Reads P3D weather strings, including the extra groups P3D adds on read-back.
/// Never throws on odd input: what it cannot read is reported in <see cref="DecodedObservation.Unrecognised"/>.
/// </summary>
public static partial class ObservationDecoder
{
    public static DecodedObservation Decode(string text)
    {
        var halves = text.Split("@@@", 2);
        var tokens = halves[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var unrecognised = new List<string>();
        var stationId = "";
        double? elevationM = null;
        SurfaceWind? surfaceWind = null;
        double? pressurePa = null;
        var turbulentWinds = new List<TurbulentWindLayer>();
        var visibility = new List<VisibilityLayer>();
        var conditions = new List<string>();
        var clouds = new List<CloudLayer>();
        var temperatures = new List<TemperatureLayer>();
        string? wholeMiles = null;
        var skyClear = false;

        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            Match match;
            if (i == 0)
            {
                var parts = token.Split("&A", 2);
                stationId = parts[0];
                elevationM = parts.Length == 2 && double.TryParse(parts[1], CultureInfo.InvariantCulture, out var metres) ? metres : null;
            }
            else if (TimePattern().IsMatch(token))
            {
                // The sim ignores the time on write, so there is nothing to keep.
            }
            else if ((match = WindPattern().Match(token)).Success)
            {
                var wind = ToWind(Number(match, "dir"), Number(match, "speed"));
                var turbulence = Letter(match, "turb", Turbulence.None);
                var shear = Letter(match, "shear", WindShear.Gradual);
                if (match.Groups["alt"].Success)
                {
                    turbulentWinds.Add(new TurbulentWindLayer(Number(match, "alt"), wind, turbulence, shear));
                }
                else
                {
                    surfaceWind = new SurfaceWind(
                        wind,
                        match.Groups["gust"].Success ? Number(match, "gust") * Units.MpsPerKnot : null,
                        match.Groups["depth"].Success ? Number(match, "depth") : null,
                        turbulence,
                        shear);
                }
            }
            else if (surfaceWind is not null && (match = VariablePattern().Match(token)).Success)
            {
                surfaceWind = surfaceWind with
                {
                    VariableFromRad = Units.DegreesToRadians(Number(match, "from")),
                    VariableToRad = Units.DegreesToRadians(Number(match, "to")),
                };
            }
            else if (WholeMilesPattern().IsMatch(token) && i + 1 < tokens.Length && tokens[i + 1].Contains("SM", StringComparison.Ordinal))
            {
                wholeMiles = token;
            }
            else if ((match = VisibilityPattern().Match(token)).Success)
            {
                visibility.Add(new VisibilityLayer(
                    VisibilityMetres(match, wholeMiles),
                    match.Groups["base"].Success ? Number(match, "base") : null,
                    match.Groups["depth"].Success ? Number(match, "depth") : null));
                wholeMiles = null;
            }
            else if ((match = CloudPattern().Match(token)).Success)
            {
                clouds.Add(ToCloud(match));
            }
            else if ((match = TemperaturePattern().Match(token)).Success)
            {
                temperatures.Add(new TemperatureLayer(
                    Kelvin(match.Groups["temp"].Value),
                    Kelvin(match.Groups["dew"].Value),
                    match.Groups["alt"].Success ? Number(match, "alt") : null));
            }
            else if ((match = PressurePattern().Match(token)).Success)
            {
                var value = Number(match, "value");
                pressurePa = match.Groups["unit"].Value == "A"
                    ? value / 100 * Units.PascalsPerInchHg
                    : value * Units.PascalsPerHectopascal;
            }
            else if (ConditionPattern().IsMatch(token))
            {
                conditions.Add(token);
            }
            else if (token is "CLR" or "SKC")
            {
                skyClear = true;
            }
            else
            {
                unrecognised.Add(token);
            }
        }

        var aloft = halves.Length == 2 ? DecodeAloft(halves[1], unrecognised) : [];
        var observation = new SimObservation(stationId)
        {
            SurfaceWind = surfaceWind,
            TurbulentWinds = turbulentWinds,
            Visibility = visibility,
            Conditions = conditions,
            Clouds = clouds,
            SkyClear = skyClear,
            Temperatures = temperatures,
            PressurePa = pressurePa,
            Aloft = aloft,
        };
        return new DecodedObservation(observation, elevationM, unrecognised);
    }

    private static List<AloftLayer> DecodeAloft(string text, List<string> unrecognised)
    {
        var layers = new List<AloftLayer>();
        foreach (var group in text.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = AloftPattern().Match(group);
            if (match.Success)
            {
                layers.Add(new AloftLayer(
                    Number(match, "alt") * 100 * Units.MetresPerFoot,
                    Kelvin(match.Groups["temp"].Value),
                    ToWind(Number(match, "dir"), Number(match, "speed"))));
            }
            else
            {
                unrecognised.Add(group);
            }
        }

        return layers;
    }

    private static CloudLayer ToCloud(Match match)
    {
        var cover = match.Groups["cover"].Value;
        var oktas = cover switch { "FEW" => 2, "SCT" => 4, "BKN" => 6, "OVC" => 8, _ => cover[0] - '0' };
        var typeText = match.Groups["type"].Success ? match.Groups["type"].Value : cover.Length == 3 && char.IsDigit(cover[0]) ? cover[1..] : "CU";
        return new CloudLayer(
            Enum.Parse<CloudType>(typeText),
            oktas,
            Number(match, "base") * 100 * Units.MetresPerFoot,
            Letter(match, "top", CloudTop.Round),
            Letter(match, "turb", Turbulence.None),
            Letter(match, "rate", PrecipitationRate.VeryLight),
            Letter(match, "precip", PrecipitationType.None),
            match.Groups["precipBase"].Success ? Number(match, "precipBase") * 100 * Units.MetresPerFoot : 0,
            Letter(match, "icing", Icing.None));
    }

    private static double VisibilityMetres(Match match, string? wholeMiles)
    {
        if (match.Groups["km"].Success)
        {
            return Number(match, "km") * 1000;
        }

        if (match.Groups["metres"].Success)
        {
            return Number(match, "metres");
        }

        var fraction = match.Groups["sm"].Value.Split('/');
        var miles = double.Parse(fraction[0], CultureInfo.InvariantCulture);
        if (fraction.Length == 2)
        {
            miles /= double.Parse(fraction[1], CultureInfo.InvariantCulture);
        }

        return (miles + (wholeMiles is null ? 0 : double.Parse(wholeMiles, CultureInfo.InvariantCulture))) * Units.MetresPerStatuteMile;
    }

    private static WindVector ToWind(double fromDeg, double speedKt) =>
        WindVector.FromDirection(Units.DegreesToRadians(fromDeg), speedKt * Units.MpsPerKnot);

    private static double Number(Match match, string group) => double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    private static T Letter<T>(Match match, string group, T fallback)
        where T : struct, Enum =>
        match.Groups[group].Success ? (T)Enum.ToObject(typeof(T), match.Groups[group].Value[0]) : fallback;

    private static double Kelvin(string celsius) =>
        double.Parse(celsius.Replace('M', '-'), CultureInfo.InvariantCulture) + Units.ZeroCelsiusK;

    [GeneratedRegex(@"^\d{6}Z$")]
    private static partial Regex TimePattern();

    [GeneratedRegex(@"^(?<dir>\d{3})(?<speed>\d{2,3})(G(?<gust>\d{2,3}))?KT(&(A(?<alt>-?\d+)|D(?<depth>-?\d+))(?<turb>[NLMHS])(?<shear>[GMSI]))?$")]
    private static partial Regex WindPattern();

    [GeneratedRegex(@"^(?<from>\d{3})V(?<to>\d{3})$")]
    private static partial Regex VariablePattern();

    [GeneratedRegex(@"^\d$")]
    private static partial Regex WholeMilesPattern();

    [GeneratedRegex(@"^(?:(?<km>\d+)KM|(?<sm>\d+(?:/\d+)?)SM|(?<metres>\d{4,5})(?:NDV)?)(?:&B(?<base>-?\d+))?(?:&D(?<depth>-?\d+))?$")]
    private static partial Regex VisibilityPattern();

    [GeneratedRegex(@"^(?<cover>FEW|SCT|BKN|OVC|[1-8](?:CI|ST|CU|CB))(?<base>\d{3})(?:&(?<type>CI|ST|CU|CB)\d{3}(?<top>[FRA])(?<turb>[NLMHS])(?<rate>[VLMHD])(?<precip>[NRFHS])(?<precipBase>-?\d{2,3})(?<icing>[NTLMS]))?$")]
    private static partial Regex CloudPattern();

    [GeneratedRegex(@"^(?<temp>[-M]?\d+)/(?<dew>[-M]?\d+)(?:&A(?<alt>-?\d+))?$")]
    private static partial Regex TemperaturePattern();

    [GeneratedRegex(@"^(?<unit>[AQ])(?<value>\d{3,4})$")]
    private static partial Regex PressurePattern();

    [GeneratedRegex(@"^(?:[-+]|VC)?(?:MI|PR|DC|DR|BL|SH|TS|FZ|DZ|RA|SN|SG|IC|PE|GR|GS|UP|BR|FG|FU|VA|DU|SA|HZ|PY|PO|SQ|FC|SS|DS)+$")]
    private static partial Regex ConditionPattern();

    [GeneratedRegex(@"^(?<alt>\d+)\s+(?<temp>[-M]?\d+)\s+(?<dir>\d+)\s+(?<speed>\d+)$")]
    private static partial Regex AloftPattern();
}
