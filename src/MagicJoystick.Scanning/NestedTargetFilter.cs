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

        var ancestorsWithChildren = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            foreach (var ancestor in entry.Ancestors)
                if (!string.Equals(ancestor, entry.RuntimeId, StringComparison.Ordinal))
                    ancestorsWithChildren.Add(ancestor);
        }

        // First pass: suppress containers / huge wrappers that have actionable descendants.
        var kept = new List<CachedTarget>(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var hasTreeChild = entry.RuntimeId is not null && ancestorsWithChildren.Contains(entry.RuntimeId);
            if (entry.IsContainer)
            {
                if (hasTreeChild || HasStrictlySmallerGeometricChild(entries, i)) continue;
            }
            else if (hasTreeChild && entry.Target.Bounds.Area >= HugeContainerArea)
            {
                continue;
            }
            kept.Add(entry);
        }

        // Second pass: deduplicate near-identical wrappers (prefer inner / smaller / deeper child).
        var suppressed = new bool[kept.Count];
        for (var i = 0; i < kept.Count; i++)
        {
            var outer = kept[i];
            var outerBounds = outer.Target.Bounds;
            var outerArea = outerBounds.Area;
            if (outerArea <= 0) continue;
            for (var j = 0; j < kept.Count; j++)
            {
                if (i == j || suppressed[j]) continue;
                var inner = kept[j];
                var innerBounds = inner.Target.Bounds;
                var innerArea = innerBounds.Area;
                if (innerArea < outerArea * WrapperAreaRatio || !outerBounds.Contains(innerBounds)) continue;
                var isOuter = innerArea < outerArea - 0.01 ||
                    (Math.Abs(innerArea - outerArea) <= 0.01 && IsProperAncestorOrShallower(outer, inner));
                if (isOuter)
                {
                    suppressed[i] = true;
                    break;
                }
            }
        }

        var result = new List<Target>(kept.Count);
        for (var i = 0; i < kept.Count; i++)
            if (!suppressed[i]) result.Add(kept[i].Target);
        return result.ToArray();
    }

    private static bool HasStrictlySmallerGeometricChild(IReadOnlyList<CachedTarget> entries, int index)
    {
        var bounds = entries[index].Target.Bounds;
        var area = bounds.Area;
        for (var j = 0; j < entries.Count; j++)
        {
            if (j == index) continue;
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
