using System;
using System.Collections.Generic;
using System.Linq;

namespace AlData.AiUsage.Core;

/// <summary>The order the user dragged things into: sources by a list of provider keys, the gauges of
/// a source by a list of gauge keys. Only keys: nothing here knows a particular source.</summary>
public static class Order
{
    /// <summary>What a list names comes first, in its order; the rest follows in the order of the data.
    /// Unknown keys and repeats are skipped: the first one counts.</summary>
    public static List<Gauge> Apply(IReadOnlyList<Gauge> gauges, IReadOnlyList<string> sources,
                                    Func<string, IReadOnlyList<string>> keys)
    {
        var sourceRank = Ranks(sources);
        var natural = gauges.Select(g => g.Provider).Distinct().ToList();
        var keyRanks = natural.ToDictionary(p => p, p => Ranks(keys(p)));
        return gauges.OrderBy(g => sourceRank.TryGetValue(g.Provider, out var rank) ? rank : sources.Count + natural.IndexOf(g.Provider))
                     .ThenBy(g => keyRanks[g.Provider].TryGetValue(g.Key, out var rank) ? rank : int.MaxValue)
                     .ToList();
    }

    static Dictionary<string, int> Ranks(IReadOnlyList<string> list)
    {
        var ranks = new Dictionary<string, int>();
        for (var i = 0; i < list.Count; i++)
            ranks.TryAdd(list[i], i);
        return ranks;
    }

    /// <summary>The list to write after a drag: the saved one and every key of the data, the moved key
    /// taken out and put before the one that now follows it on screen, or after the one before it when it
    /// is last. Keys not on screen (hidden, another account's, a disabled source) keep their places.</summary>
    public static List<string> Insert(IEnumerable<string> saved, IEnumerable<string> data, List<string> shown, string moved)
    {
        var list = saved.Concat(data).Distinct().Where(k => k != moved).ToList();
        var at = shown.IndexOf(moved);
        var next = at >= 0 && at + 1 < shown.Count ? list.IndexOf(shown[at + 1]) : -1;
        var previous = at > 0 ? list.IndexOf(shown[at - 1]) : -1;
        list.Insert(next >= 0 ? next : previous >= 0 ? previous + 1 : list.Count, moved);
        return list;
    }
}
