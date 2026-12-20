namespace Aimpad.Core;

// All desktop coordinates are physical pixels, including on mixed-DPI displays.
public static class PointerCoordinates
{
    // SendInput maps 65536 units across the virtual desktop. Aim at pixel
    // centers so truncation on the return trip doesn't cost a pixel each tick.
    public static int Absolute(int pixel, int origin, int extent)
    {
        if (extent <= 0) throw new ArgumentOutOfRangeException(nameof(extent));
        var offset = Math.Clamp((long)pixel - origin, 0, extent - 1);
        return (int)((offset * 65536 + 32768) / extent);
    }
}

public readonly record struct Vec(double X, double Y)
{
    public override string ToString() => FormattableString.Invariant($"({X}, {Y})");
    public double Length => Math.Sqrt(X * X + Y * Y);
    public static Vec operator +(Vec a, Vec b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec operator -(Vec a, Vec b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec operator *(Vec a, double scale) => new(a.X * scale, a.Y * scale);
    public double Dot(Vec b) => X * b.X + Y * b.Y;
    public Vec Normalized => Length > 0 ? this * (1 / Length) : default;
    public Vec WithDeadZone(double zone)
    {
        var length = Length;
        return length <= zone ? default : Normalized * ((Math.Min(length, 1) - zone) / (1 - zone));
    }
}

public readonly record struct Box(double X, double Y, double Width, double Height)
{
    public override string ToString() => FormattableString.Invariant($"({X}, {Y}, {Width}, {Height})");
    public Vec Center => new(X + Width / 2, Y + Height / 2);
    public bool IsValid => Width > 0 && Height > 0 && double.IsFinite(X) && double.IsFinite(Y) &&
        double.IsFinite(X + Width) && double.IsFinite(Y + Height);
    public double Area => Math.Max(0, Width) * Math.Max(0, Height);
    public bool Contains(Vec point) => point.X >= X && point.X <= X + Width && point.Y >= Y && point.Y <= Y + Height;
    public const double ContainmentTolerance = 2.0;
    public bool Contains(Box inner, double tolerance = ContainmentTolerance) =>
        inner.X >= X - tolerance && inner.Y >= Y - tolerance &&
        inner.X + inner.Width <= X + Width + tolerance &&
        inner.Y + inner.Height <= Y + Height + tolerance;
    public Vec ClosestPoint(Vec point) => new(Math.Clamp(point.X, X, X + Width), Math.Clamp(point.Y, Y, Y + Height));
    public double EdgeDistance(Vec point) => (ClosestPoint(point) - point).Length;

    // Slab ray-AABB intersection for a normalized direction vector; returns hit distance t > 0 if hit.
    public double? RayDistance(Vec origin, Vec unit)
    {
        double txMin, txMax, tyMin, tyMax;
        if (Math.Abs(unit.X) < 1e-9)
        {
            if (origin.X < X || origin.X > X + Width) return null;
            txMin = double.NegativeInfinity; txMax = double.PositiveInfinity;
        }
        else
        {
            var t1 = (X - origin.X) / unit.X;
            var t2 = (X + Width - origin.X) / unit.X;
            txMin = Math.Min(t1, t2); txMax = Math.Max(t1, t2);
        }
        if (Math.Abs(unit.Y) < 1e-9)
        {
            if (origin.Y < Y || origin.Y > Y + Height) return null;
            tyMin = double.NegativeInfinity; tyMax = double.PositiveInfinity;
        }
        else
        {
            var t1 = (Y - origin.Y) / unit.Y;
            var t2 = (Y + Height - origin.Y) / unit.Y;
            tyMin = Math.Min(t1, t2); tyMax = Math.Max(t1, t2);
        }
        var tEnter = Math.Max(txMin, tyMin);
        var tExit = Math.Min(txMax, tyMax);
        return tExit >= Math.Max(0, tEnter) && tEnter > 0 ? tEnter : null;
    }
}

public sealed record Target(string Id, string Name, Box Bounds, nint Window, int SliderHeaderHeight = 0);

public static class SnapSelector
{
    private const double StickWeight = 4, DPadWeight = 12, DPadDistanceLimit = 3;
    internal readonly record struct Candidate(Target Target, int Tier, double Score, double Distance, double Alignment, double Area);

    private static double CosDegrees(double degrees) => Math.Cos(degrees * Math.PI / 180);

    // Use the nearest edge for both inputs. Normalize the input once per search
    // so diagonal D-pad presses have exactly the same angular limits as axial ones.
    private static bool InCone(Box bounds, Vec origin, Vec unit, double minCos, double radius,
        out double distance, out double alignment)
    {
        var delta = bounds.ClosestPoint(origin) - origin;
        distance = delta.Length;
        alignment = distance > 0 ? delta.Dot(unit) / distance : 0;
        return distance > 0 && distance <= radius && alignment > 0 && alignment + 1e-12 >= minCos;
    }

    // d * (1 + k * sin²(theta)), with no per-target trigonometry.
    private static double DirectionScore(double distance, double alignment, double weight) =>
        distance * (1 + weight * Math.Max(0, 1 - alignment * alignment));

    private static bool Better(Candidate a, Candidate b)
    {
        if (a.Tier != b.Tier) return a.Tier < b.Tier;
        if (a.Score < b.Score - 0.01) return true;
        if (a.Score > b.Score + 0.01) return false;
        if (a.Alignment > b.Alignment + 0.0001) return true;
        if (a.Alignment < b.Alignment - 0.0001) return false;
        if (a.Area != b.Area) return a.Area < b.Area;
        return string.CompareOrdinal(a.Target.Id, b.Target.Id) < 0;
    }

    public static Target? Find(Vec origin, Vec direction, IEnumerable<Target> targets, double radius, double coneDegrees,
        string? excludedId = null, double nestingPadding = 16.0, double corridorHalfWidth = 6.0)
        => Find(origin, direction, targets, radius, coneDegrees,
            excludedId, nestingPadding, corridorHalfWidth, new());

    internal static Target? Find(Vec origin, Vec direction, IEnumerable<Target> targets, double radius, double coneDegrees,
        string? excludedId, double nestingPadding, double corridorHalfWidth, List<Candidate> candidates)
    {
        if (direction.Length == 0 || radius <= 0) return null;
        var unit = direction.Normalized;
        var minCos = CosDegrees(coneDegrees);
        var corridor = Math.Max(0, corridorHalfWidth);
        if (targets is IReadOnlyList<Target> list)
        {
            for (var i = 0; i < list.Count; i++) Consider(list[i]);
        }
        else
        {
            foreach (var target in targets) Consider(target);
        }

        void Consider(Target target)
        {
            if (excludedId is not null && target.Id == excludedId) return;
            if (!InCone(target.Bounds, origin, unit, minCos, radius, out var distance, out var alignment)) return;
            var rayHit = target.Bounds.RayDistance(origin, unit);

            int tier;
            double score;
            if (rayHit is { } hitDist && hitDist <= radius)
            {
                // Tier 0: direct forward ray intersection — always beats off-axis targets.
                tier = 0;
                score = hitDist;
            }
            else
            {
                // The narrow corridor gets priority only inside the configured cone.
                var lateralSquared = distance * distance * Math.Max(0, 1 - alignment * alignment);
                tier = lateralSquared <= corridor * corridor + 1e-9 ? 1 : 2;
                score = DirectionScore(distance, alignment, StickWeight);
            }

            candidates.Add(new(target, tier, score, distance, alignment, target.Bounds.Area));
        }
        if (candidates.Count == 0) return null;

        // Step 1: pick the best candidate deterministically by tier, then directional score, alignment, and smaller area.
        var best = candidates[0];
        for (var i = 1; i < candidates.Count; i++)
            if (Better(candidates[i], best)) best = candidates[i];

        // Step 2: if a smaller control is nested inside the winner within the padding tolerance, prefer the inner control.
        var maxDistance = best.Distance + Math.Max(0, nestingPadding);
        while (true)
        {
            Candidate? nested = null;
            foreach (var candidate in candidates)
            {
                if (ReferenceEquals(candidate.Target, best.Target)) continue;
                if (candidate.Distance > maxDistance) continue;
                if (candidate.Area >= best.Area - 0.01 || !best.Target.Bounds.Contains(candidate.Target.Bounds)) continue;
                if (nested is null || Better(candidate, nested.Value)) nested = candidate;
            }
            if (nested is null) break;
            best = nested.Value;
        }
        return best.Target;
    }

    internal static Target? FindDirectional(Vec origin, Vec direction, IReadOnlyList<Target> targets,
        double coneDegrees, double scale, Func<Vec, nint>? rootAt, List<Candidate> candidates, out Vec landing)
    {
        landing = origin;
        var unit = direction.Normalized;
        var innerCos = CosDegrees(coneDegrees / 3);
        var middleCos = CosDegrees(coneDegrees * 2 / 3);
        var minCos = CosDegrees(coneDegrees);
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            if (target.Bounds.Area <= 0 || !InCone(target.Bounds, origin, unit, minCos, double.PositiveInfinity,
                out var distance, out var alignment)) continue;
            var hit = target.Bounds.RayDistance(origin, unit);
            var tier = hit.HasValue ? 0 : alignment + 1e-12 >= innerCos ? 1 : alignment + 1e-12 >= middleCos ? 2 : 3;
            var score = hit ?? DirectionScore(distance, alignment, DPadWeight);
            candidates.Add(new(target, tier, score, distance, alignment, target.Bounds.Area));
        }
        // Establish the relative distance guard from the first *visible* candidate.
        // An occluded neighbor must not rule out a distant, unobstructed destination.
        candidates.Sort(static (a, b) =>
        {
            var order = a.Distance.CompareTo(b.Distance);
            return order != 0 ? order : string.CompareOrdinal(a.Target.Id, b.Target.Id);
        });
        Candidate? best = null;
        var limit = double.PositiveInfinity;
        foreach (var candidate in candidates)
        {
            if (candidate.Distance > limit) break;
            if (best is { } winner && !Better(candidate, winner)) continue;
            // Skip covered controls before traversing possible nested children.
            var center = candidate.Target.Bounds.Center;
            if (rootAt is not null && rootAt(center) != candidate.Target.Window) continue;
            var goal = LandingPoint(origin, candidate.Target, targets, scale);
            if (goal != center && rootAt is not null && rootAt(goal) != candidate.Target.Window) continue;
            if (best is null) limit = candidate.Distance * DPadDistanceLimit;
            best = candidate;
            landing = goal;
        }
        return best?.Target;
    }

    public static Vec LandingPoint(Vec origin, Target target, IReadOnlyList<Target> allTargets, double dpiScale = 1.0)
    {
        var scale = double.IsFinite(dpiScale) && dpiScale > 0 ? dpiScale : 1.0;
        var bounds = target.Bounds;
        // WinUI reports the header and track as one element. Keep its full
        // bounds for navigation, but land below the non-interactive label.
        if (target.SliderHeaderHeight > 0 && bounds.Height > target.SliderHeaderHeight + 4)
            bounds = bounds with { Y = bounds.Y + target.SliderHeaderHeight, Height = bounds.Height - target.SliderHeaderHeight };
        var center = bounds.Center;
        var area = bounds.Area;

        List<Box>? children = null;
        for (var i = 0; i < allTargets.Count; i++)
        {
            var other = allTargets[i];
            if (ReferenceEquals(other, target) || other.Id == target.Id) continue;
            var otherArea = other.Bounds.Area;
            if (otherArea > 0 && otherArea < area - 0.01 && bounds.Contains(other.Bounds))
                (children ??= new()).Add(other.Bounds);
        }

        bool Covered(Vec point)
        {
            if (children is null) return false;
            foreach (var child in children)
                if (child.Contains(point)) return true;
            return false;
        }

        var isLarge = bounds.Width > 160 * scale || bounds.Height > 80 * scale;
        if (!isLarge && !Covered(center)) return center;

        var insetX = Math.Min(20 * scale, bounds.Width / 2);
        var insetY = Math.Min(20 * scale, bounds.Height / 2);
        Vec ClampInside(Vec point) => new(
            Math.Clamp(point.X, bounds.X + insetX, bounds.X + bounds.Width - insetX),
            Math.Clamp(point.Y, bounds.Y + insetY, bounds.Y + bounds.Height - insetY));

        var preferred = isLarge ? ClampInside(bounds.ClosestPoint(origin)) : center;
        if (!Covered(preferred)) return preferred;

        var probes = new List<Vec>(16)
        {
            center,
            ClampInside(new(bounds.X + insetX, center.Y)),
            ClampInside(new(bounds.X + bounds.Width - insetX, center.Y)),
            ClampInside(new(center.X, bounds.Y + insetY)),
            ClampInside(new(center.X, bounds.Y + bounds.Height - insetY)),
            ClampInside(new(bounds.X + insetX, bounds.Y + insetY)),
            ClampInside(new(bounds.X + bounds.Width - insetX, bounds.Y + insetY)),
            ClampInside(new(bounds.X + insetX, bounds.Y + bounds.Height - insetY)),
            ClampInside(new(bounds.X + bounds.Width - insetX, bounds.Y + bounds.Height - insetY))
        };
        if (children is not null)
        {
            var gap = 6 * scale;
            foreach (var child in children)
            {
                if (!child.Contains(preferred) && !child.Contains(center)) continue;
                probes.Add(ClampInside(new(child.X - gap, preferred.Y)));
                probes.Add(ClampInside(new(child.X + child.Width + gap, preferred.Y)));
                probes.Add(ClampInside(new(preferred.X, child.Y - gap)));
                probes.Add(ClampInside(new(preferred.X, child.Y + child.Height + gap)));
            }
        }

        Vec? bestSafe = null;
        var bestDist = double.MaxValue;
        foreach (var probe in probes)
        {
            if (Covered(probe)) continue;
            var dist = (probe - preferred).Length;
            if (dist < bestDist)
            {
                bestSafe = probe;
                bestDist = dist;
            }
        }
        return bestSafe ?? preferred;
    }
}
