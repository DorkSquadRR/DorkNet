using DorkNet.Server.Data.Entities;

namespace DorkNet.Server.Services.Operations;

/// <summary>Answer times counted per range. Rows can be added together, which
/// is what lets several replicas and time slots share one median.</summary>
public static class LatencyHistogram
{
    private static readonly int[] Bounds = [10, 25, 50, 75, 100, 150, 250, 500, 1000, 2500];

    public static void Add(RequestMetricEntity row, long ms)
    {
        switch (ms)
        {
            case <= 10: row.Ms10++; break;
            case <= 25: row.Ms25++; break;
            case <= 50: row.Ms50++; break;
            case <= 75: row.Ms75++; break;
            case <= 100: row.Ms100++; break;
            case <= 150: row.Ms150++; break;
            case <= 250: row.Ms250++; break;
            case <= 500: row.Ms500++; break;
            case <= 1000: row.Ms1000++; break;
            case <= 2500: row.Ms2500++; break;
            default: row.MsOver++; break;
        }
    }

    public static int[] Counts(RequestMetricEntity r) =>
        [r.Ms10, r.Ms25, r.Ms50, r.Ms75, r.Ms100, r.Ms150, r.Ms250, r.Ms500, r.Ms1000, r.Ms2500, r.MsOver];

    /// <summary>The time half of the requests were faster than, read off the
    /// range it falls in. Null when there were no requests.</summary>
    public static int? Median(IReadOnlyList<int> counts)
    {
        var total = counts.Sum(c => (long)c);
        if (total == 0) return null;
        var half = total / 2.0;
        long before = 0;
        for (var i = 0; i < counts.Count; i++)
        {
            if (counts[i] > 0 && before + counts[i] >= half)
            {
                // Above the last bound there is no upper edge to read against.
                if (i == Bounds.Length) return Bounds[^1];
                var low = i == 0 ? 0 : Bounds[i - 1];
                return (int)Math.Round(low + (Bounds[i] - low) * ((half - before) / counts[i]));
            }
            before += counts[i];
        }
        return Bounds[^1];
    }

    public static RequestMetricEntity Copy(RequestMetricEntity r) => new()
    {
        Id = r.Id, At = r.At, Route = r.Route, Count = r.Count, Failed = r.Failed, Refused = r.Refused,
        Ms10 = r.Ms10, Ms25 = r.Ms25, Ms50 = r.Ms50, Ms75 = r.Ms75, Ms100 = r.Ms100, Ms150 = r.Ms150,
        Ms250 = r.Ms250, Ms500 = r.Ms500, Ms1000 = r.Ms1000, Ms2500 = r.Ms2500, MsOver = r.MsOver,
    };
}
