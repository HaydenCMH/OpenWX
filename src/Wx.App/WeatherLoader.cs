using Wx.Core;
using Wx.Sources;

namespace Wx.App;

/// <summary>Everything the engine needs from outside.</summary>
/// <param name="Problems">Sources that failed, where older data is used in their place.</param>
public sealed record WeatherData(IReadOnlyList<SurfaceReport> Reports, ModelAtmosphere Model, IReadOnlyList<string> Problems);

/// <summary>Gets the newest METARs and model data, or the last good ones. Not safe for two callers at once.</summary>
public sealed class WeatherLoader(MetarSource metars, GfsSource gfs)
{
    /// <exception cref="SourceUnavailableException">One of the two has no data at all, not even an old copy.</exception>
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

        return new WeatherData(surface.Value.Reports, model.Model, problems);
    }
}
