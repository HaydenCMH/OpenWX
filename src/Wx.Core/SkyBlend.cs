namespace Wx.Core;

/// <summary>One sky out of several, for clouds that are the same everywhere. Heights are above sea level.</summary>
public static class SkyBlend
{
    // Layers this close, in height or as a share of it, are the same cloud reported by different airports.
    private const double SameLayerM = 400;
    private const double SameLayerShare = 0.25;

    // Enough for any METAR, and it leaves places for layers that are fading out.
    private const int MostLayers = 4;

    /// <summary>Each layer covers as much as the skies do on average. It rains if it does in at least half of them.</summary>
    /// <param name="skies">Weights need not add up to one.</param>
    public static IReadOnlyList<CloudLayer> Of(IReadOnlyList<(IReadOnlyList<CloudLayer> Clouds, double Weight)> skies)
    {
        var counted = skies.Where(s => s.Weight > 0).ToArray();
        if (counted.Length <= 1)
        {
            return counted.Length == 0 ? [] : counted[0].Clouds;
        }

        var total = counted.Sum(s => s.Weight);
        var groups = new List<List<(CloudLayer Layer, int Sky, double Share)>>();
        foreach (var item in counted.SelectMany((s, i) => s.Clouds.Select(c => (Layer: c, Sky: i, Share: s.Weight / total))).OrderBy(x => x.Layer.BaseM))
        {
            // Measured from the lowest in the group, or a row of layers would all become one. Storms stay apart.
            var group = groups.LastOrDefault(g => (g[0].Layer.Type == CloudType.CB) == (item.Layer.Type == CloudType.CB));
            if (group is not null && item.Layer.BaseM - group[0].Layer.BaseM <= Math.Max(SameLayerM, SameLayerShare * group[0].Layer.BaseM))
            {
                group.Add(item);
            }
            else
            {
                groups.Add([item]);
            }
        }

        var layers = groups.Select(Join).Where(l => l.Oktas > 0)
            .OrderByDescending(l => l.Type == CloudType.CB).ThenByDescending(l => l.Oktas).Take(MostLayers).OrderBy(l => l.BaseM).ToArray();

        var wet = counted.Where(s => s.Clouds.Any(IsWet)).ToArray();
        return wet.Sum(s => s.Weight) < total / 2 ? layers : Wet(layers, wet.MaxBy(s => s.Weight).Clouds);
    }

    internal static bool IsWet(CloudLayer layer) => layer.PrecipitationType != PrecipitationType.None;

    /// <summary>Lets the same fall from these as from the others. All layers up to the one it comes from must have it.</summary>
    internal static CloudLayer[] Wet(IReadOnlyList<CloudLayer> layers, IReadOnlyList<CloudLayer> like)
    {
        if (layers.Count == 0 || like.LastOrDefault(IsWet) is not { } source)
        {
            return [.. layers.Select(Dry)];
        }

        // The layer nearest to the one it falls from, as heights differ a little.
        var fromM = layers.MinBy(l => Math.Abs(l.BaseM - source.BaseM))!.BaseM;
        return [.. layers.Select(l => l.BaseM <= fromM ? l with { PrecipitationType = source.PrecipitationType, PrecipitationRate = source.PrecipitationRate } : Dry(l))];
    }

    private static CloudLayer Dry(CloudLayer layer) => layer with { PrecipitationType = PrecipitationType.None, PrecipitationRate = PrecipitationRate.VeryLight };

    private static CloudLayer Join(List<(CloudLayer Layer, int Sky, double Share)> group)
    {
        // Layers of one airport are not added up: 4 and 5 oktas may well be the same 5.
        var cover = group.GroupBy(x => x.Sky).Sum(g => g.Max(x => x.Layer.Oktas) * g.First().Share);
        var amount = group.Sum(x => x.Layer.Oktas * x.Share);
        var most = group.GroupBy(x => x.Layer.Type).MaxBy(g => g.Sum(x => x.Layer.Oktas * x.Share))!.First().Layer;
        var oktas = (int)Math.Round(cover, MidpointRounding.AwayFromZero);
        return Dry(most) with
        {
            // As in MetarConverter: broken low cloud is a deck, scattered cloud is heaps.
            Type = most.Type is CloudType.ST or CloudType.CU ? (oktas <= 4 ? CloudType.CU : CloudType.ST) : most.Type,
            Oktas = oktas,
            BaseM = group.Sum(x => x.Layer.BaseM * x.Layer.Oktas * x.Share) / amount,
        };
    }
}

/// <summary>
/// Takes the sky from what is shown to what it should be, in steps too small to notice much. Layers must have tops.
/// </summary>
public static class SkySteps
{
    private const int OktaStep = 1;
    private const double BaseStepM = 150;
    private const double BaseStepShare = 0.05;
    private const double TopStepM = 1000;

    // Closer than this is good enough, or the sky would be redrawn for ever as the aircraft moves.
    private const double BaseNearM = 150;
    private const double BaseNearShare = 0.1;
    private const double TopNearM = 600;

    // Layers further apart than this are different clouds: one goes and the other comes.
    private const double SameLayerM = 600;
    private const double SameLayerShare = 0.3;

    // Layers may not overlap, so there has to be room for a thin cloud and a gap.
    private const double RoomM = 90;
    private const double GapM = 30;

    /// <summary>Whether a pilot would notice the difference.</summary>
    public static bool IsNoticeable(IReadOnlyList<CloudLayer> shown, IReadOnlyList<CloudLayer> target)
    {
        var pairs = Pair(shown, target);
        return shown.Where((c, i) => pairs[i] < 0 && IsSeen(c)).Any()
            || target.Where((c, i) => !pairs.Contains(i) && IsSeen(c)).Any()
            || pairs.Where((to, i) => to >= 0 && CloudChange.IsNoticeable([shown[i]], [target[to]])).Any();

        static bool IsSeen(CloudLayer layer) => layer.Oktas > 1 || layer.Type == CloudType.CB;
    }

    /// <summary>The next sky to show. The same as before once there is nothing left to do.</summary>
    public static IReadOnlyList<CloudLayer> Next(IReadOnlyList<CloudLayer> shown, IReadOnlyList<CloudLayer> target)
    {
        var pairs = Pair(shown, target);
        var layers = new List<CloudLayer>();
        for (var i = 0; i < shown.Count; i++)
        {
            if (pairs[i] >= 0)
            {
                layers.Add(Toward(shown[i], target[pairs[i]]));
            }
            else if (shown[i].Oktas > OktaStep)
            {
                layers.Add(shown[i] with { Oktas = shown[i].Oktas - OktaStep });
            }
        }

        // Bases move only where there is room. What is in the way is going, or will move too.
        for (var i = 0; i < shown.Count; i++)
        {
            var at = pairs[i] < 0 ? -1 : layers.FindIndex(l => l.BaseM == shown[i].BaseM);
            if (at >= 0)
            {
                var goal = target[pairs[i]].BaseM;
                var step = Math.Max(BaseStepM, BaseStepShare * shown[i].BaseM);
                var baseM = Math.Abs(goal - shown[i].BaseM) <= Math.Max(BaseNearM, BaseNearShare * shown[i].BaseM) ? shown[i].BaseM : Math.Clamp(goal, shown[i].BaseM - step, shown[i].BaseM + step);
                if (layers.Where((_, j) => j != at).All(l => HasRoom(l.BaseM, baseM)))
                {
                    layers[at] = layers[at] with { BaseM = baseM };
                }
            }
        }

        for (var i = 0; i < target.Count; i++)
        {
            // A layer comes only once those below are nearly down to it, or it would cut them off at once.
            if (!pairs.Contains(i) && layers.Count < VolumetricLayers.MostPlaces
                && layers.All(l => HasRoom(l.BaseM, target[i].BaseM) && (l.BaseM > target[i].BaseM || (l.TopM ?? 0) <= target[i].BaseM + TopNearM)))
            {
                layers.Add(target[i] with { Oktas = Math.Min(OktaStep, target[i].Oktas) });
            }
        }

        layers = [.. SkyBlend.Wet([.. layers.OrderBy(l => l.BaseM)], target)];
        for (var i = 0; i < layers.Count; i++)
        {
            var topM = Math.Max(layers[i].TopM ?? 0, layers[i].BaseM + RoomM - GapM);
            layers[i] = layers[i] with { TopM = i + 1 < layers.Count ? Math.Min(topM, layers[i + 1].BaseM - GapM) : topM };
        }

        return layers;
    }

    private static bool HasRoom(double oneM, double otherM) => Math.Abs(oneM - otherM) >= RoomM;

    private static CloudLayer Toward(CloudLayer from, CloudLayer to)
    {
        var oktas = Math.Clamp(to.Oktas, from.Oktas - OktaStep, from.Oktas + OktaStep);
        var (fromM, toM) = (from.TopM ?? from.BaseM, to.TopM ?? to.BaseM);
        var topM = Math.Abs(toM - fromM) <= TopNearM ? fromM : Math.Clamp(toM, fromM - TopStepM, fromM + TopStepM);

        // Flat and heaped cloud look alike only when nearly overcast, so that is where one becomes the other.
        // Other kinds change when the rest nearly fits.
        var early = from.Type == CloudType.ST && to.Type == CloudType.CU;
        var late = from.Type == CloudType.CU && to.Type == CloudType.ST;
        return (early || (!late && Math.Abs(to.Oktas - oktas) <= OktaStep) || oktas == to.Oktas ? to : from) with { Oktas = oktas, BaseM = from.BaseM, TopM = topM };
    }

    /// <summary>For each layer shown, the target it becomes, or -1. The nearest first, and none may pass another.</summary>
    private static int[] Pair(IReadOnlyList<CloudLayer> shown, IReadOnlyList<CloudLayer> target)
    {
        var pairs = Enumerable.Repeat(-1, shown.Count).ToArray();
        var possible =
            from i in Enumerable.Range(0, shown.Count)
            from j in Enumerable.Range(0, target.Count)
            let apartM = Math.Abs(shown[i].BaseM - target[j].BaseM)
            where apartM <= Math.Max(SameLayerM, SameLayerShare * shown[i].BaseM)
            orderby apartM, i, j
            select (I: i, J: j);
        foreach (var (i, j) in possible)
        {
            if (pairs[i] < 0 && !pairs.Contains(j) && !pairs.Where((to, k) => to >= 0 && (k < i) != (to < j)).Any())
            {
                pairs[i] = j;
            }
        }

        return pairs;
    }
}
