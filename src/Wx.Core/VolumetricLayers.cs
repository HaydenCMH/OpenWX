namespace Wx.Core;

/// <summary>
/// How to get volumetric clouds drawn. P3D draws each layer one change behind, and remembers it by its place in the
/// list, even through a clear sky, until something else takes that place. See "Volumetric clouds" in docs/sim-findings.md.
/// </summary>
public static class VolumetricLayers
{
    /// <summary>P3D may remember layers from before us, so this many places are always taken.</summary>
    public const int FewestPlaces = 4;

    /// <summary>What our add-on takes.</summary>
    public const int MostPlaces = 8;

    /// <summary>Above every aircraft and nearly every storm.</summary>
    public const double FillerBaseM = 60_000 * Units.MetresPerFoot;

    private const int Overcast = 8;

    // Measured in P3D for heaps. See "height steps" in docs/sim-findings.md. A base just above a step still counts as below it.
    private const double HeightStepM = 625;
    private const double StepMarginM = 60;

    // Up to about 1,500 m heaps are drawn 2,000 m deep, then much deeper at once. Real towers may have that.
    private const double LowestDrawnDepthM = 1400;
    private const double TowerDepthM = 2500;

    // Flat cloud is drawn at least this deep. It turns blue when much deeper, unless the upper part is thin.
    private const double DrawnDepthM = 6600 * Units.MetresPerFoot;
    private const double DeepDeckM = 9000 * Units.MetresPerFoot;
    private const double LowDeckDepthM = 4900 * Units.MetresPerFoot;
    private const double ThinDeckDepthM = 2000 * Units.MetresPerFoot;
    private const double DeckStepM = 5500 * Units.MetresPerFoot;
    private const int TopDeckOktas = 3;
    private const int MiddleDeckOktas = 2;
    private const int CutMiddleDeckOktas = 5;
    private const int MostMiddleDecks = 2;

    // With its upper part cut off in P3D's settings (CloudCut), flat cloud can be drawn 2,500 or 5,000 ft deep.
    private const double LeastCutDepthM = 2500 * Units.MetresPerFoot;
    private const double MostCutDepthM = 5000 * Units.MetresPerFoot;
    private const double ThinAskedM = 7000 * Units.MetresPerFoot;
    private const double DeepAskedM = 12_000 * Units.MetresPerFoot;
    private const double FilledAtSteps = 0.06;
    private const double UpperDeckRiseM = 200 * Units.MetresPerFoot;
    private const double SolidPart = 0.18;

    // Layers may not overlap.
    private const double RoomM = 90;
    private const double GapM = 30;

    private const double FillerDepthM = 500 * Units.MetresPerFoot;
    private const double FillerStepM = 1000 * Units.MetresPerFoot;
    private const double ShiftM = 100 * Units.MetresPerFoot;
    private const double ClearCopyBaseM = 39_000 * Units.MetresPerFoot;

    /// <summary>
    /// Broken cloud as heaps. Flat cloud is drawn without gaps whatever its cover, and heaps show them only from 5 oktas
    /// down. P3D draws heaps taller than asked, which is the price.
    /// </summary>
    public static IReadOnlyList<CloudLayer> WithGaps(IReadOnlyList<CloudLayer> clouds) =>
        [.. clouds.Select(c => c is { Type: CloudType.ST, Oktas: < Overcast } ? c with { Type = CloudType.CU, Oktas = Math.Min(c.Oktas, c.Oktas == Overcast - 1 ? 6 : 5) } : c)];

    /// <summary>
    /// Deep overcast as a solid deck with thin ones above. P3D draws a single deep deck as blue as a clear sky, from
    /// below and inside. Thin flat cloud still looks solid from above, and lets the light through. The highest is drawn
    /// up to the real top, though it is asked for lower. See "The thicker an overcast" in docs/sim-findings.md.
    /// </summary>
    /// <param name="areCut">Whether P3D cuts flat cloud. Then each deck has the depth it is drawn with, see <see cref="ForCut"/>.</param>
    public static IReadOnlyList<CloudLayer> WithLight(IReadOnlyList<CloudLayer> clouds, bool areCut = false)
    {
        var (deepestM, drawnM, stepM, lowM, thinM) = areCut
            ? (MostCutDepthM, LeastCutDepthM, MostCutDepthM, MostCutDepthM, LeastCutDepthM)
            : (DeepDeckM, DrawnDepthM, DeckStepM, LowDeckDepthM, ThinDeckDepthM);
        var (middleOktas, topOktas) = areCut ? (CutMiddleDeckOktas, Overcast) : (MiddleDeckOktas, TopDeckOktas);
        var layers = new List<CloudLayer>();
        foreach (var cloud in clouds)
        {
            if (cloud.Type != CloudType.ST || cloud.TopM is not { } topM || topM - cloud.BaseM <= deepestM)
            {
                layers.Add(cloud);
                continue;
            }

            var riseM = topM - drawnM - cloud.BaseM;
            var steps = Math.Min((int)Math.Ceiling(riseM / stepM), MostMiddleDecks + 1);
            var bases = Enumerable.Range(1, steps).Select(n => cloud.BaseM + (riseM * n / steps)).Select(b => areCut ? Math.Round(b / HeightStepM) * HeightStepM : b).ToArray();
            layers.Add(cloud with { TopM = Math.Min(cloud.BaseM + lowM, bases[0] - GapM) });
            for (var i = 0; i < steps; i++)
            {
                layers.Add(cloud with { Oktas = i == steps - 1 ? topOktas : middleOktas, BaseM = bases[i], TopM = bases[i] + thinM });
            }
        }

        return layers;
    }

    /// <summary>
    /// Flat cloud as to be asked for, so that P3D draws about the one it is. P3D fills whole height steps. With the cut a
    /// step is solid only if it lies in the lowest part of what was asked for, or the deck has holes or is gone. So the base
    /// goes up to just below the first step that is filled anyway. If a layer above is in the way, more depth does it too,
    /// but puts lumps on top. See "Where the base is in its step" in docs/sim-findings.md. What is asked for may reach into
    /// the layer above, which P3D takes.
    /// Flat cloud above other flat cloud goes a little higher than the step. It is still closed there, but lets much more
    /// light through. Exactly on the step, two decks or more turn the sky below them blue.
    /// </summary>
    public static IReadOnlyList<CloudLayer> ForCut(IReadOnlyList<CloudLayer> clouds) =>
        [.. clouds.Select((c, i) => c is { Type: CloudType.ST, TopM: { } topM } ? ForCut(c, topM, clouds.Take(i).Any(l => l.Type == CloudType.ST) ? UpperDeckRiseM : 0, i + 1 < clouds.Count ? clouds[i + 1].BaseM : double.MaxValue) : c)];

    private static CloudLayer ForCut(CloudLayer cloud, double topM, double riseM, double aboveM)
    {
        var baseM = (Math.Ceiling((cloud.BaseM / HeightStepM) - FilledAtSteps) * HeightStepM) + riseM;
        baseM = Math.Max(baseM, cloud.BaseM);
        if (baseM + RoomM < aboveM)
        {
            return cloud with { BaseM = baseM, TopM = baseM + (topM - baseM > (LeastCutDepthM + MostCutDepthM) / 2 ? DeepAskedM : ThinAskedM) };
        }

        return cloud with { TopM = cloud.BaseM + Math.Max(ThinAskedM, (baseM - cloud.BaseM) / SolidPart) };
    }

    /// <summary>
    /// The same heaps with their tops drawn as low as P3D can. It draws their bottom in the middle of the step the base
    /// is in, wherever in that step, but counts the height from the base itself. So the lowest base in the step takes up
    /// to 2,000 ft off the tops and moves nothing else. Heights are above sea level, as the steps are.
    /// </summary>
    public static IReadOnlyList<CloudLayer> WithLowTops(IReadOnlyList<CloudLayer> clouds)
    {
        var layers = new List<CloudLayer>();
        foreach (var cloud in clouds)
        {
            var depthM = cloud.TopM - cloud.BaseM;
            if (cloud.Type != CloudType.CU || depthM is null or > TowerDepthM)
            {
                layers.Add(cloud);
                continue;
            }

            // Two layers in one step stay as they are, one above the other.
            var lowestM = Math.Min(cloud.BaseM, (Math.Floor(cloud.BaseM / HeightStepM) * HeightStepM) + StepMarginM);
            var baseM = layers.Count > 0 && lowestM < layers[^1].BaseM + RoomM ? cloud.BaseM : lowestM;
            layers.Add(cloud with { BaseM = baseM, TopM = baseM + Math.Min(depthM.Value, LowestDrawnDepthM) });
        }

        for (var i = 0; i + 1 < layers.Count; i++)
        {
            layers[i] = layers[i] with { TopM = Math.Min(layers[i].TopM ?? double.MaxValue, layers[i + 1].BaseM - GapM) };
        }

        return layers;
    }

    /// <summary>A sky in which every layer differs from the real one, just enough for P3D to notice.</summary>
    public static IReadOnlyList<CloudLayer> NearCopy(IReadOnlyList<CloudLayer> clouds) => clouds.Count == 0
        ? [new CloudLayer(CloudType.CI, 1, ClearCopyBaseM, TopM: ClearCopyBaseM + (20 * ShiftM))]
        : [.. clouds.Select(c => c with { BaseM = c.BaseM + ShiftM, TopM = c.TopM + ShiftM })];

    /// <summary>Takes the places that are left with faint cloud far above everything, so that no old layer stays.</summary>
    public static IReadOnlyList<CloudLayer> Fill(IReadOnlyList<CloudLayer> clouds, int places, bool nearCopy)
    {
        var kept = clouds.Take(MostPlaces).ToList();
        var baseM = Math.Max(FillerBaseM, kept.Max(c => c.TopM ?? c.BaseM) + FillerStepM);
        if (nearCopy)
        {
            baseM += ShiftM;
        }

        while (kept.Count < Math.Min(places, MostPlaces))
        {
            kept.Add(new CloudLayer(CloudType.CI, 1, baseM, TopM: baseM + FillerDepthM));
            baseM += FillerStepM;
        }

        return kept;
    }
}
