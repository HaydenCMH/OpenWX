using Wx.Core;
using Wx.Sources;

namespace Wx.App;

/// <summary>Everything the engine needs from outside.</summary>
/// <param name="Problems">Sources that failed, where older data is used in their place.</param>
public sealed record WeatherData(IReadOnlyList<SurfaceReport> Reports, ModelAtmosphere Model, IReadOnlyList<string> Problems)
{
    /// <summary>Empty if they could not be had. The rest works without them.</summary>
    public IReadOnlyList<Sigmet> Sigmets { get; init; } = [];
}

/// <summary>Gets the newest METARs and model data, or the last good ones. Not safe for two callers at once.</summary>
public sealed class WeatherLoader(MetarSource metars, GfsSource gfs, SigmetSource sigmets)
{
    /// <exception cref="SourceUnavailableException">The METARs or the model have no data at all, not even an old copy.</exception>
    public async Task<WeatherData> LoadAsync(CancellationToken cancellation)
    {
        var surface = await metars.GetAsync(cancellation).ConfigureAwait(false);
        var model = await gfs.GetAsync(cancellation).ConfigureAwait(false);
        var problems = new List<string>();
        if (surface.Error is { } metarError)
        {
            problems.Add($"using METARs of {surface.Entry.ModifiedUtc ?? surface.Entry.CheckedUtc:ddd HH:mm}Z: {metarError}");
        }

        if (model.Error is { } modelError)
        {
            problems.Add($"using the GFS run of {model.Model.Later.CycleUtc:ddd HH}Z: {modelError}");
        }

        // They carry their own times, so old ones do no harm.
        IReadOnlyList<Sigmet> warnings = [];
        try
        {
            var download = await sigmets.GetAsync(cancellation).ConfigureAwait(false);
            warnings = download.Value;
            if (download.Error is { } sigmetError)
            {
                problems.Add($"using SIGMETs of {download.Entry.ModifiedUtc ?? download.Entry.CheckedUtc:ddd HH:mm}Z: {sigmetError}");
            }
        }
        catch (SourceUnavailableException exception)
        {
            problems.Add($"no SIGMETs: {exception.Message}");
        }

        return new WeatherData(surface.Value.Reports, model.Model, problems) { Sigmets = warnings };
    }
}
