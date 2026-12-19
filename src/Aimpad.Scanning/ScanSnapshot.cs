using Aimpad.Core;

namespace Aimpad.Scanning;

public sealed record ScanSnapshot(RootScanSnapshot[] Roots, long Created, nint Foreground, string Status)
{
    public Target[] Targets
    {
        get
        {
            var now = Environment.TickCount64;
            return Roots.SelectMany(root => root.Candidates(now)).ToArray();
        }
    }

    public IEnumerable<Target> UsableTargets(nint foreground, long now) => UsableTargets(foreground, now, ScanRoots.DesktopHasFocus(foreground));

    public IEnumerable<Target> UsableTargets(nint foreground, long now, bool desktopHasFocus) => Roots
        .Where(root => ScanPolicy.IsUsable(root.Root.Scope, root.Foreground, foreground, desktopHasFocus))
        .SelectMany(root => root.Candidates(now));

    public bool ContainsTarget(Target target, nint foreground, bool desktopHasFocus)
    {
        foreach (var root in Roots)
        {
            if (!ScanPolicy.IsUsable(root.Root.Scope, root.Foreground, foreground, desktopHasFocus)) continue;
            foreach (var current in root.Targets)
                if (current.Window == target.Window && current.Bounds == target.Bounds && current.Id == target.Id)
                    return true;
        }
        return false;
    }

    public void CollectNearby(nint foreground, bool desktopHasFocus, Vec origin, double radius,
        Func<Vec, nint> rootAt, List<Target> result)
    {
        result.Clear();
        var left = origin.X - radius;
        var right = origin.X + radius;
        var top = origin.Y - radius;
        var bottom = origin.Y + radius;
        foreach (var root in Roots)
        {
            if (!ScanPolicy.IsUsable(root.Root.Scope, root.Foreground, foreground, desktopHasFocus)) continue;
            if (root.Complete && radius is >= 0 and <= 512 && SpatialIndex.For(root.Targets) is { } index)
            {
                index.Collect(origin, radius, rootAt, result);
                continue;
            }
            foreach (var target in root.Targets)
            {
                var box = target.Bounds;
                if (box.X > right || box.Y > bottom || box.X + box.Width < left || box.Y + box.Height < top) continue;
                if (box.EdgeDistance(origin) <= radius && rootAt(box.Center) == target.Window) result.Add(target);
            }
        }
    }
}
