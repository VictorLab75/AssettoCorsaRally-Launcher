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

    static bool IsFinish(PacenoteCall c) => c.Tokens.Any(t => t.Contains("Finish", StringComparison.OrdinalIgnoreCase) || t.Equals("StopAtMarshals", StringComparison.OrdinalIgnoreCase));

    /// <summary>Where a stage's closing calls start (its Finish call, then Stop); the count when it has none. Only the
    /// last few calls are looked at.</summary>
    static int TailStart(IReadOnlyList<PacenoteCall> stock)
    {
        for (var i = Math.Max(0, stock.Count - 3); i < stock.Count; i++)
            if (IsFinish(stock[i])) return i;
        return stock.Count;
    }

    /// <summary>
    /// The target's calls with the source's calls copied in where the roads are shared; null when they share no call.
    /// The target keeps its own start, Finish and Stop calls: a part can start or end in the middle of the full road.
    /// When the game's notes of both say the same words along most of the target, each call is moved by what its
    /// game calls differ by; else its spot is looked up on the target's road. Copied counts the source calls that landed there.
    /// </summary>
    /// <param name="calls">the notes to copy</param>
    /// <param name="sourceStock">the game's notes of the stage they are for</param>
    /// <param name="targetCalls">what the target has now (kept where the roads part)</param>
    /// <param name="targetStock">the game's notes of the target</param>
    public static List<PacenoteCall>? Apply(StageRoad source, IReadOnlyList<PacenoteCall> calls, IReadOnlyList<PacenoteCall> sourceStock, StageRoad target,
                                            IReadOnlyList<PacenoteCall> targetCalls, IReadOnlyList<PacenoteCall> targetStock, out int copied)
    {
        copied = 0;
        if (calls.Count == 0 || targetStock.Count == 0 || source.Points.Count < 2 || target.Points.Count < 2) return null;
        return ByWords(source, calls, sourceStock, target, targetStock, out copied)
            ?? ByRoad(source, calls, sourceStock, target, targetCalls, targetStock, out copied);
    }

    /// <summary>The calls both have, word for word and in the same order: the longest run, then the same before and after it.</summary>
    static void Matches(IReadOnlyList<PacenoteCall> a, int a0, int a1, IReadOnlyList<PacenoteCall> b, int b0, int b1, List<(int A, int B)> found)
    {
        if (a0 >= a1 || b0 >= b1) return;
        int ba = 0, bb = 0, bn = 0;
        var before = new int[b1 - b0 + 1];
        for (var i = a0; i < a1; i++)
        {
            var now = new int[b1 - b0 + 1];
            for (var j = b0; j < b1; j++)
                if (a[i].Tokens.SequenceEqual(b[j].Tokens) && (now[j - b0 + 1] = before[j - b0] + 1) > bn)
                { bn = now[j - b0 + 1]; ba = i + 1 - bn; bb = j + 1 - bn; }
            before = now;
        }
        if (bn == 0) return;
        Matches(a, a0, ba, b, b0, bb, found);
        for (var k = 0; k < bn; k++) found.Add((ba + k, bb + k));
        Matches(a, ba + bn, a1, b, bb + bn, b1, found);
    }

    /// <summary>Most calls the target may have of its own at its start, and between the last matching call and its finish;
    /// with more, the roads part (or the words differ too much) and the road decides.</summary>
    const int OwnCalls = 3;

    static List<PacenoteCall>? ByWords(StageRoad source, IReadOnlyList<PacenoteCall> calls, IReadOnlyList<PacenoteCall> from, StageRoad target,
                                       IReadOnlyList<PacenoteCall> to, out int copied)
    {
        copied = 0;
        var same = new List<(int A, int B)>();
        Matches(from, 0, from.Count, to, 0, to.Count, same);
        // the same words at another place don't count, nor do the closing calls
        var ts = TailStart(to);
        same.RemoveAll(m =>
        {
            if (m.B >= ts || IsFinish(from[m.A])) return true;
            var (x, y, _) = source.At(from[m.A].DistanceM);
            return Project(target, x, y, HeadingAt(source, from[m.A].DistanceM)) is not { } d || Math.Abs(d - to[m.B].DistanceM) > 15;
        });
        var n = same.Count;
        if (n < 5 || n < to.Count * 0.6 || same[0].B > OwnCalls || ts - same[^1].B - 1 > OwnCalls) return null;
        int a = same[0].A, b = same[0].B;
        double Offset(double d)
        {
            double At(int i) => (double)to[same[i].B].DistanceM - from[same[i].A].DistanceM;
            if (d <= from[a].DistanceM) return At(0);
            for (var i = 0; i + 1 < n; i++)
            {
                double p = from[same[i].A].DistanceM, q = from[same[i + 1].A].DistanceM;
                if (d <= q) return At(i) + (At(i + 1) - At(i)) * (d - p) / Math.Max(q - p, 1e-9);
            }
            return At(n - 1);
        }
        var tail = to.Skip(same[^1].B + 1).Select(c => c.Copy()).ToList();
        double lo = a == 0 && b == 0 ? double.MinValue : from[a].DistanceM - 1;
        double hi = tail.Count > 0 ? tail[0].DistanceM - 1 : double.MaxValue;
        var result = to.Take(b).Select(c => c.Copy()).ToList();
        foreach (var c in calls)
        {
            var d = c.DistanceM + Offset(c.DistanceM);
            if (c.DistanceM < lo || d < 0 || d > hi || tail.Count > 0 && IsFinish(c)) continue;
            var m = c.Copy();
            m.DistanceM = (float)Math.Round(d, 3);
            // a length that wasn't edited is the target's own
            foreach (var (i, j) in same)
                if (Math.Abs(from[i].DistanceM - c.DistanceM) < 0.2 && Math.Abs(from[i].LengthM - c.LengthM) < 0.2) { m.LengthM = to[j].LengthM; break; }
            result.Add(m);
            copied++;
        }
        if (copied == 0) return null;
        result.AddRange(tail);
        return result.OrderBy(c => c.DistanceM).ToList();
    }

    static List<PacenoteCall>? ByRoad(StageRoad source, IReadOnlyList<PacenoteCall> calls, IReadOnlyList<PacenoteCall> sourceStock, StageRoad target,
                                      IReadOnlyList<PacenoteCall> targetCalls, IReadOnlyList<PacenoteCall> targetStock, out int copied)
    {
        copied = 0;
        // the target's own closing calls: the ones it has now when they are still there, else the game's
        var ts = TailStart(targetStock);
        double finish = ts < targetStock.Count ? targetStock[ts].DistanceM : double.MaxValue;
        var tail = targetStock.Skip(ts).ToList();
        var now = targetCalls.FirstOrDefault(c => IsFinish(c) && c.DistanceM > finish - 30);
        if (tail.Count > 0 && now != null && targetCalls.Count(c => c.DistanceM >= now.DistanceM) == tail.Count)
        {
            tail = targetCalls.Where(c => c.DistanceM >= now.DistanceM).ToList();
            finish = Math.Min(finish, now.DistanceM);
        }
        // both start at the same place: the source's first call takes the place of the target's; else the target's stays
        var first = targetStock[0];
        var sameStart = false;
        if (sourceStock.Count > 0)
        {
            var (x, y, _) = source.At(sourceStock[0].DistanceM);
            sameStart = Project(target, x, y, HeadingAt(source, sourceStock[0].DistanceM)) is { } s0 && Math.Abs(s0 - first.DistanceM) < 10;
        }
        // the target's driven stretch: from its first call (after it, when it stays) to its Finish, or the end of its last call
        double tlo = sameStart || targetStock.Count < 2 ? first.DistanceM - 1 : Math.Max(first.DistanceM + 0.5, targetStock[1].DistanceM - 5);
        double thi = ts < targetStock.Count ? finish - 1 : targetStock[^1].DistanceM + targetStock[^1].LengthM + 1;
        double lo = calls[0].DistanceM - 1, hi = calls[^1].DistanceM + calls[^1].LengthM + 1;
        var moved = new List<PacenoteCall>();
        foreach (var c in calls)
        {
            if (IsFinish(c)) continue; // the source's finish is not the target's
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
        var kept = targetCalls.Where(t => t.DistanceM <= thi && (t.DistanceM < mlo || t.DistanceM > mhi || !Shared(target, t.DistanceM, source, lo, hi)))
            .Select(t => t.Copy()).ToList();
        if (!sameStart && !kept.Any(t => Math.Abs(t.DistanceM - first.DistanceM) < 5)) kept.Add(first.Copy());
        return kept.Concat(moved).Concat(tail.Select(c => c.Copy())).OrderBy(c => c.DistanceM).ToList();
    }
}
