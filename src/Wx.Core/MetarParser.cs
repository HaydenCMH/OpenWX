using System.Globalization;
using System.Text.RegularExpressions;

namespace Wx.Core;

/// <summary>
/// Reads the body of a METAR or SPECI: everything before the remarks and the trend forecast.
/// Groups it does not know are reported, not guessed at.
/// </summary>
public static partial class MetarParser
{
    // "10 km or more", as reported by 9999 and CAVOK.
    private const double TenKilometresM = 10_000;

    public static (Metar Metar, IReadOnlyList<string> Unrecognised) Parse(string rawText)
    {
        var tokens = rawText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var i = 0;
        while (i < tokens.Length && tokens[i] is "METAR" or "SPECI" or "COR")
        {
            i++;
        }

        var metar = new Metar(i < tokens.Length ? tokens[i++] : "");
        var unrecognised = new List<string>();
        for (; i < tokens.Length && !EndOfBody().IsMatch(tokens[i]); i++)
        {
            // Visibility such as "1 1/2SM" spans two tokens.
            if (i + 1 < tokens.Length && WholeMiles().IsMatch(tokens[i]) && FractionMiles().IsMatch(tokens[i + 1]))
            {
                var miles = ParseNumber(tokens[i]) + ParseFraction(FractionMiles().Match(tokens[i + 1]).Groups["miles"].Value);
                metar = metar with { Visibility = new MetarVisibility(miles * Units.MetresPerStatuteMile, false) };
                i++;
            }
            else if (tokens[i] == "WS")
            {
                // Runway wind shear: "WS R26", "WS ALL RWY", "WS TKOF RWY26".
                while (i + 1 < tokens.Length && WindShearDetail().IsMatch(tokens[i + 1]))
                {
                    i++;
                }
            }
            else if (Apply(metar, tokens[i]) is { } updated)
            {
                metar = updated;
            }
            else
            {
                unrecognised.Add(tokens[i]);
            }
        }

        return (metar, unrecognised);
    }

    /// <returns>Null if the token is not a known group.</returns>
    private static Metar? Apply(Metar metar, string token)
    {
        if (Ignored().IsMatch(token))
        {
            return metar;
        }

        var match = WindGroup().Match(token);
        if (match.Success)
        {
            return ToWind(match) is { } wind ? metar with { Wind = wind } : IsMissing(match, "speed") ? metar : null;
        }

        match = VariableDirection().Match(token);
        if (match.Success)
        {
            return metar.Wind is null ? null : metar with
            {
                Wind = metar.Wind with
                {
                    VariableFromRad = Units.DegreesToRadians(Number(match, "from")),
                    VariableToRad = Units.DegreesToRadians(Number(match, "to")),
                },
            };
        }

        if (token == "CAVOK")
        {
            return metar with { Visibility = new MetarVisibility(TenKilometresM, true), Clouds = [] };
        }

        if (metar.Visibility is null && ToVisibility(token) is { } visibility)
        {
            return metar with { Visibility = visibility };
        }

        if (token is "CLR" or "SKC" or "NSC" or "NCD")
        {
            return metar with { Clouds = metar.Clouds ?? [] };
        }

        match = CloudGroup().Match(token);
        if (match.Success)
        {
            return AddCloud(metar, match);
        }

        match = TemperatureGroup().Match(token);
        if (match.Success)
        {
            return metar with { TemperatureK = Kelvin(match.Groups["temp"].Value), DewPointK = Kelvin(match.Groups["dew"].Value) };
        }

        match = PressureGroup().Match(token);
        if (match.Success)
        {
            var value = Number(match, "value");
            var pressurePa = match.Groups["unit"].Value == "A" ? value / 100 * Units.PascalsPerInchHg : value * Units.PascalsPerHectopascal;

            // Outside the range ever recorded at sea level means a typing error.
            return pressurePa is < 85_000 or > 109_000 ? null : metar with { PressurePa = metar.PressurePa ?? pressurePa };
        }

        return WeatherGroup().IsMatch(token) ? metar with { Weather = [.. metar.Weather, token] } : null;
    }

    private static MetarWind? ToWind(Match match)
    {
        if (IsMissing(match, "speed"))
        {
            return null;
        }

        var mpsPerUnit = match.Groups["unit"].Value switch { "KT" => Units.MpsPerKnot, "MPS" => 1.0, _ => 1 / 3.6 };
        double? fromDeg = match.Groups["dir"].Value is "VRB" or "///" ? null : Number(match, "dir");
        return fromDeg > 360 ? null : new MetarWind(
            fromDeg is { } degrees ? Units.DegreesToRadians(degrees) : null,
            Number(match, "speed") * mpsPerUnit,
            match.Groups["gust"].Success ? Number(match, "gust") * mpsPerUnit : null);
    }

    private static MetarVisibility? ToVisibility(string token)
    {
        var match = MetricVisibility().Match(token);
        if (match.Success)
        {
            var metres = Number(match, "metres");
            return metres == 9999 ? new MetarVisibility(TenKilometresM, true) : new MetarVisibility(metres, false);
        }

        match = KilometreVisibility().Match(token);
        if (match.Success)
        {
            return new MetarVisibility(Number(match, "km") * 1000, false);
        }

        match = FractionMiles().Match(token);
        if (!match.Success)
        {
            return null;
        }

        var miles = ParseFraction(match.Groups["miles"].Value);
        return new MetarVisibility(miles * Units.MetresPerStatuteMile, match.Groups["prefix"].Value == "P" || miles >= 10);
    }

    private static Metar AddCloud(Metar metar, Match match)
    {
        var cover = match.Groups["cover"].Value;
        double? baseM = IsMissing(match, "base") ? null : Number(match, "base") * 100 * Units.MetresPerFoot;
        if (cover == "VV")
        {
            return metar with { VerticalVisibilityM = baseM, Clouds = metar.Clouds ?? [new MetarCloud(8, baseM)] };
        }

        var convective = match.Groups["type"].Value switch
        {
            "CB" => ConvectiveCloud.Cumulonimbus,
            "TCU" => ConvectiveCloud.ToweringCumulus,
            _ => ConvectiveCloud.None,
        };
        int? oktas = cover switch { "FEW" => 2, "SCT" => 4, "BKN" => 6, "OVC" => 8, _ => null };

        // "//////CB" says there is convective cloud but not how much; "//////" says nothing.
        return oktas is null && convective == ConvectiveCloud.None
            ? metar
            : metar with { Clouds = [.. metar.Clouds ?? [], new MetarCloud(oktas ?? 2, baseM, convective)] };
    }

    private static bool IsMissing(Match match, string group) => match.Groups[group].Value.StartsWith('/');

    private static double Number(Match match, string group) => ParseNumber(match.Groups[group].Value);

    private static double ParseNumber(string text) => double.Parse(text, CultureInfo.InvariantCulture);

    private static double ParseFraction(string text)
    {
        var parts = text.Split('/');
        return parts.Length == 1 ? ParseNumber(parts[0]) : ParseNumber(parts[0]) / ParseNumber(parts[1]);
    }

    private static double? Kelvin(string celsius) =>
        celsius.Length == 0 || celsius[0] == '/' ? null : ParseNumber(celsius.Replace('M', '-')) + Units.ZeroCelsiusK;

    [GeneratedRegex(@"^(RMK|TEMPO|BECMG|NOSIG|INTER|PROB\d\d)$")]
    private static partial Regex EndOfBody();

    // Report time and flags, placeholders, runway range and state, recent weather, sea state,
    // military colour codes, and the lower visibility in one direction.
    [GeneratedRegex(@"^(\d{6}Z|AUTO|COR|CC[A-Z]|/+|/+(SM|KM)|[AQ]/+|M|R\d\d[LRC]?(/\S*)?|RE[A-Z/]+|W(\d\d|M\d\d|//)/[SH/][\d/]+|(BLACK)?(BLU|WHT|GRN|YLO|AMB|RED)\+?|\d{4}(N|NE|E|SE|S|SW|W|NW))$")]
    private static partial Regex Ignored();

    [GeneratedRegex(@"^R(WY)?\d\d[LRC]?$|^(ALL|RWY|TKOF|LDG)$")]
    private static partial Regex WindShearDetail();

    [GeneratedRegex(@"^(?<dir>\d{3}|VRB|///)P?(?<speed>\d{2,3}|//)(GP?(?<gust>\d{2,3}))?(?<unit>KT|MPS|KMH)$")]
    private static partial Regex WindGroup();

    [GeneratedRegex(@"^(?<from>\d{3})V(?<to>\d{3})$")]
    private static partial Regex VariableDirection();

    [GeneratedRegex(@"^M?(?<metres>\d{4})(NDV)?$")]
    private static partial Regex MetricVisibility();

    [GeneratedRegex(@"^(?<km>\d{1,2})KM$")]
    private static partial Regex KilometreVisibility();

    [GeneratedRegex(@"^\d$")]
    private static partial Regex WholeMiles();

    [GeneratedRegex(@"^(?<prefix>[MP])?(?<miles>\d{1,2}(/[1-9]\d?)?)SM$")]
    private static partial Regex FractionMiles();

    [GeneratedRegex(@"^(?<cover>FEW|SCT|BKN|OVC|VV|///)(?<base>\d{3}|///)(?<type>CB|TCU|///)?$")]
    private static partial Regex CloudGroup();

    [GeneratedRegex(@"^(?<temp>M?\d\d|//)/(?<dew>M?\d\d|/+|)$")]
    private static partial Regex TemperatureGroup();

    [GeneratedRegex(@"^(?<unit>[AQ])(?<value>\d{4})$")]
    private static partial Regex PressureGroup();

    [GeneratedRegex(@"^[-+]?(VC)?(MI|PR|BC|DR|BL|SH|TS|FZ|DZ|RA|SN|SG|IC|PL|GR|GS|UP|BR|FG|FU|VA|DU|SA|HZ|PY|PO|SQ|FC|SS|DS)+$")]
    private static partial Regex WeatherGroup();
}
