using AcrLauncher.Core;

namespace AcrLauncher.Content;

/// <summary>
/// Copies a stage's calls onto another variant that drives over the same road: each call's spot on the source road is
/// found on the target road (within a few metres, driven the same way: a forward stage never lands on a reverse one),
/// and the target's own calls on the shared road are replaced. The target keeps its calls where the roads part.
/// </summary>
public static class PacenoteCopy
{
    /// <summary>How far apart two road lines can be and still be the same road (metres).</summary>
    const double Near = 6;
    /// <summary>The roads must run the same way: the cosine of the angle between them.</summary>
    const double SameWay = 0.7;

    /// <summary>Where a point of the road lies on another road (its distance there), or null when it isn't on it or
    /// that road runs the other way.</summary>
    public static double? Project(StageRoad road, double x, double y, double heading)
    {
        double hx = Math.Cos(heading), hy = Math.Sin(heading);
        double best = Near * Near;
        double? at = null;
        var pts = road.Points;
        for (var i = 0; i + 1 < pts.Count; i++)
        {
            var a = pts[i]; var b = pts[i + 1];
            double dx = b[0] - a[0], dy = b[1] - a[1], len2 = dx * dx + dy * dy;
            if (len2 < 1e-6) continue;
            // quick reject: the segment's box, grown by Near
            if (x < Math.Min(a[0], b[0]) - Near || x > Math.Max(a[0], b[0]) + Near ||
                y < Math.Min(a[1], b[1]) - Near || y > Math.Max(a[1], b[1]) + Near) continue;
            var len = Math.Sqrt(len2);
            if ((dx * hx + dy * hy) / len < SameWay) continue;
            var t = Math.Clamp(((x - a[0]) * dx + (y - a[1]) * dy) / len2, 0, 1);
            double px = a[0] + dx * t - x, py = a[1] + dy * t - y, d2 = px * px + py * py;
            if (d2 < best) { best = d2; at = a[3] + (b[3] - a[3]) * t; }
        }
        return at;
    }

    static double HeadingAt(StageRoad road, double d)
    {
        var (ax, ay, h) = road.At(d - 3);
        var (bx, by, _) = road.At(d + 3);
        return Math.Abs(bx - ax) + Math.Abs(by - ay) < 0.01 ? h : Math.Atan2(by - ay, bx - ax);
    }

    /// <summary>Is the target road's point at this distance on the source road (same way), inside the source's calls?</summary>
    static bool Shared(StageRoad target, double d, StageRoad source, double lo, double hi)
    {
        var (x, y, _) = target.At(d);
        return Project(source, x, y, HeadingAt(target, d)) is { } s && s >= lo && s <= hi;
    }

    /// <summary>
    /// The target's calls with the source's calls copied in where the roads are shared; null when they share no call.
    /// Only the part of the target's road it drives counts: the stretch its own game calls cover (a variant's road line
    /// can be the whole road, longer than the stage). Copied counts the source calls that landed there.
    /// </summary>
    public static List<PacenoteCall>? Apply(StageRoad source, IReadOnlyList<PacenoteCall> calls, StageRoad target,
                                            IReadOnlyList<PacenoteCall> targetCalls, IReadOnlyList<PacenoteCall> targetStock, out int copied)
    {
        copied = 0;
        if (calls.Count == 0 || targetStock.Count == 0 || source.Points.Count < 2 || target.Points.Count < 2) return null;
        // the target's driven stretch: from its first call to the end of its last
        double tlo = targetStock[0].DistanceM - 1, thi = targetStock[^1].DistanceM + targetStock[^1].LengthM + 1;
        double lo = calls[0].DistanceM - 1, hi = calls[^1].DistanceM + calls[^1].LengthM + 1;
        var moved = new List<PacenoteCall>();
        foreach (var c in calls)
        {
            var (x, y, _) = source.At(c.DistanceM);
            if (Project(target, x, y, HeadingAt(source, c.DistanceM)) is not { } d || d < tlo || d > thi) continue;
            var n = c.Copy();
            n.DistanceM = (float)Math.Round(d, 1);
            // the length: where the call's end lands, when it lands on the road just after
            var (ex, ey, _) = source.At(c.DistanceM + c.LengthM);
            if (Project(target, ex, ey, HeadingAt(source, c.DistanceM + c.LengthM)) is { } e && e >= d && e - d < c.LengthM * 1.5 + 5)
                n.LengthM = (float)Math.Round(e - d, 1);
            moved.Add(n);
        }
        if (moved.Count == 0) return null;
        copied = moved.Count;
        // the target's own calls on the shared road give way to the copied ones
        double mlo = moved.Min(c => c.DistanceM) - 1, mhi = moved.Max(c => c.DistanceM + c.LengthM) + 1;
        var kept = targetCalls.Where(t => t.DistanceM < mlo || t.DistanceM > mhi || !Shared(target, t.DistanceM, source, lo, hi))
            .Select(t => t.Copy());
        return kept.Concat(moved).OrderBy(c => c.DistanceM).ToList();
    }
}
