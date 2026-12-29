using System;
using System.Collections.Generic;
using System.Linq;

namespace DBreeze.TextBM25;

public static partial class BM25
{
    internal static int Compare(BM25Hit a, BM25Hit b) =>
        a.Score == b.Score ? a.Id.CompareTo(b.Id) : b.Score.CompareTo(a.Score);

    internal static void Trim(List<BM25Hit> hits, int limit)
    {
        hits.Sort(Compare);
        if (hits.Count > limit) hits.RemoveRange(limit, hits.Count - limit);
    }

    /// <summary>Fuse independent lists, applying eligibility and deduplication before the window.</summary>
    public static List<BM25Hit> FuseRRF(IEnumerable<RRFChannel> channels, ISet<long> allowed = null, int c = 60, int limit = 10)
    {
        Require(c > 0 && limit >= 0);
        var scores = new Dictionary<long, double>();
        foreach (var list in channels)
        {
            Require(list != null && list.Ids != null && double.IsFinite(list.Weight) && list.Weight >= 0 && list.Window >= 0);
            if (list.Weight == 0) continue;
            var seen = new HashSet<long>();
            foreach (long id in list.Ids)
            {
                if (seen.Count >= list.Window) break;
                if (id < 0 || allowed != null && !allowed.Contains(id) || !seen.Add(id)) continue;
                scores[id] = scores.GetValueOrDefault(id) + list.Weight / ((double)c + seen.Count);
                Require(double.IsFinite(scores[id]));
            }
        }
        var result = scores.Select(p => new BM25Hit(p.Key, p.Value)).ToList();
        Trim(result, limit);
        return result;
    }
}
