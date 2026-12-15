using System.Numerics;
using System.Runtime.CompilerServices;
using MagicJoystick.Core;

namespace MagicJoystick.Scanning;

// Key by the array, not by HWND. Replacing Targets in a record copy cannot
// leave a stale index attached. The coordinator prepares it before publication.
internal sealed class SpatialIndex
{
    private static readonly ConditionalWeakTable<Target[], SpatialIndex> cache = new();
    private readonly Dictionary<(int X, int Y), List<int>> cells = new();
    private readonly List<int> large = new();
    private readonly Target[] targets;
    internal static SpatialIndex? For(Target[] targets) => targets.Length is >= 1024 and <= 32768
        ? cache.GetValue(targets, static array => new(array)) : null;

    private static int Cell(double value) => (int)Math.Clamp(Math.Floor(value / 128), -1000000, 1000000);

    private SpatialIndex(Target[] targets)
    {
        this.targets = targets;
        for (var i = 0; i < targets.Length; i++)
        {
            var b = targets[i].Bounds;
            int left = Cell(b.X), right = Cell(b.X + b.Width), top = Cell(b.Y), bottom = Cell(b.Y + b.Height);
            if ((long)(right - left + 1) * (bottom - top + 1) > 32) { large.Add(i); continue; }
            for (var y = top; y <= bottom; y++)
                for (var x = left; x <= right; x++)
                {
                    if (!cells.TryGetValue((x, y), out var bucket)) cells[(x, y)] = bucket = new();
                    bucket.Add(i);
                }
        }
    }

    internal void Collect(Vec origin, double radius, Func<Vec, nint> hit, List<Target> result)
    {
        // Deduplicate overlapping cells and retain original order for ties.
        Span<ulong> bits = stackalloc ulong[(targets.Length + 63) / 64];
        bits.Clear();
        foreach (var i in large) bits[i >> 6] |= 1UL << (i & 63);
        var right = Cell(origin.X + radius);
        var bottom = Cell(origin.Y + radius);
        for (var y = Cell(origin.Y - radius); y <= bottom; y++)
            for (var x = Cell(origin.X - radius); x <= right; x++)
                if (cells.TryGetValue((x, y), out var bucket))
                    foreach (var i in bucket) bits[i >> 6] |= 1UL << (i & 63);
        for (var word = 0; word < bits.Length; word++)
            for (var mask = bits[word]; mask != 0; mask &= mask - 1)
            {
                var target = targets[word * 64 + BitOperations.TrailingZeroCount(mask)];
                if (target.Bounds.EdgeDistance(origin) <= radius && hit(target.Bounds.Center) == target.Window)
                    result.Add(target);
            }
    }
}
