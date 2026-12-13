using System.Buffers;
using MagicJoystick.Core;

namespace MagicJoystick.Scanning;

// Filters raw ancestor-indexed scan entries into clean snap targets:
// 1. Suppresses interactive containers (Pane/Group/Document) or huge wrapper elements
//    that already contain actionable descendants, while keeping empty ones usable.
// 2. Deduplicates near-identical parent/child wrappers (>= 85% area overlap),
//    preferring the inner child control.
public static class NestedTargetFilter
{
    private const double HugeContainerArea = 180_000.0;
    private const double WrapperAreaRatio = 0.85;

    public static Target[] Filter(IReadOnlyList<CachedTarget> entries)
    {
        if (entries.Count == 0) return Array.Empty<Target>();
        if (entries.Count == 1) return [entries[0].Target];

        var buffer = ArrayPool<(double Position, int Index)>.Shared.Rent(entries.Count);
        try { return Filter(entries, buffer.AsSpan(0, entries.Count)); }
        finally { ArrayPool<(double, int)>.Shared.Return(buffer); }
    }

    private static Target[] Filter(IReadOnlyList<CachedTarget> entries, Span<(double Position, int Index)> positions)
    {
        var ancestorsWithChildren = new HashSet<string>(StringComparer.Ordinal);
        var minX = double.MaxValue;
        var minY = double.MaxValue;
        var maxX = double.MinValue;
        var maxY = double.MinValue;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var bounds = entry.Target.Bounds;
            minX = Math.Min(minX, bounds.X);
            maxX = Math.Max(maxX, bounds.X);
            minY = Math.Min(minY, bounds.Y);
            maxY = Math.Max(maxY, bounds.Y);
            foreach (var ancestor in entry.Ancestors)
                if (!string.Equals(ancestor, entry.RuntimeId, StringComparison.Ordinal))
                    ancestorsWithChildren.Add(ancestor);
        }

        // Index only the search order. Suppression and output must follow the original tree order.
        var useX = maxX - minX > maxY - minY;
        for (var i = 0; i < entries.Count; i++)
        {
            var bounds = entries[i].Target.Bounds;
            positions[i] = (useX ? bounds.X : bounds.Y, i);
        }
        positions.Sort();
        var suppressed = new bool[entries.Count];
        var remaining = entries.Count;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var hasTreeChild = entry.RuntimeId is not null && ancestorsWithChildren.Contains(entry.RuntimeId);
            var bounds = entry.Target.Bounds;
            if (entry.IsContainer ? hasTreeChild || HasStrictlySmallerGeometricChild(entries, bounds, Within(positions, bounds, useX))
                : hasTreeChild && bounds.Area >= HugeContainerArea)
            {
                suppressed[i] = true;
                remaining--;
            }
        }

        // Second pass: deduplicate near-identical wrappers (prefer inner / smaller / deeper child).
        for (var i = 0; i < entries.Count; i++)
        {
            if (suppressed[i]) continue;
            var outer = entries[i];
            var outerBounds = outer.Target.Bounds;
            var outerArea = outerBounds.Area;
            if (outerArea <= 0) continue;
            foreach (var (_, j) in Within(positions, outerBounds, useX))
            {
                if (i == j || suppressed[j]) continue;
                var inner = entries[j];
                var innerBounds = inner.Target.Bounds;
                if (!outerBounds.Contains(innerBounds)) continue;
                var innerArea = innerBounds.Area;
                if (innerArea < outerArea * WrapperAreaRatio) continue;
                var isOuter = innerArea < outerArea - 0.01 ||
                    (Math.Abs(innerArea - outerArea) <= 0.01 && IsProperAncestorOrShallower(outer, inner));
                if (isOuter)
                {
                    suppressed[i] = true;
                    remaining--;
                    break;
                }
            }
        }

        var result = new Target[remaining];
        for (int i = 0, dest = 0; i < entries.Count; i++)
            if (!suppressed[i]) result[dest++] = entries[i].Target;
        return result;
    }

    private static ReadOnlySpan<(double, int)> Within(ReadOnlySpan<(double, int)> positions, Box bounds, bool useX)
    {
        // A contained rectangle must start inside this interval, including both tolerance edges.
        var start = useX ? bounds.X : bounds.Y;
        var end = start + (useX ? bounds.Width : bounds.Height);
        var first = ~positions.BinarySearch((start - Box.ContainmentTolerance, -1));
        var pastLast = ~positions.BinarySearch((end + Box.ContainmentTolerance, int.MaxValue));
        return positions[first..pastLast];
    }

    private static bool HasStrictlySmallerGeometricChild(IReadOnlyList<CachedTarget> entries, Box bounds,
        ReadOnlySpan<(double, int)> candidates)
    {
        var area = bounds.Area;
        foreach (var (_, j) in candidates)
        {
            var other = entries[j].Target.Bounds;
            if (other.Area > 0 && other.Area < area - 0.01 && bounds.Contains(other)) return true;
        }
        return false;
    }

    private static bool IsProperAncestorOrShallower(CachedTarget outer, CachedTarget inner)
    {
        if (outer.RuntimeId is not null && Array.IndexOf(inner.Ancestors, outer.RuntimeId) >= 0 &&
            !string.Equals(outer.RuntimeId, inner.RuntimeId, StringComparison.Ordinal))
            return true;
        return outer.Ancestors.Length < inner.Ancestors.Length;
    }
}
