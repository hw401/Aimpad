namespace MagicJoystick.Scanning;

// One schedule per taskbar. Only completed scans are observations. A slow scan
// must not invalidate itself just because another sampling deadline passed.
internal sealed class TaskbarLayoutCheck
{
    private long? changedAt;
    private bool lateSample;
    internal long? NextAt { get; private set; }
    internal bool Checking => changedAt.HasValue;

    internal void Start(long now)
    {
        changedAt = now;
        lateSample = false;
        NextAt = null;
    }

    internal void SampleStarted() => NextAt = null;

    internal void Stop() => changedAt = NextAt = null;

    internal void Completed(long started, long now, CachedTarget[] previous, CachedTarget[] current, bool probe)
    {
        var same = SameLayout(previous, current);
        if (probe && !same && !Checking) Start(started);
        if (changedAt is not { } at) return;
        var elapsed = now - at;
        if (elapsed >= 3000 || (lateSample && same))
        {
            Stop();
            return;
        }
        lateSample = started >= at + 1000;
        NextAt = at + (elapsed switch
        {
            < 150 => 150,
            < 500 => 500,
            < 750 => 750,
            < 1000 => 1000,
            _ => Math.Min(3000, elapsed + 200)
        });
    }

    private static bool SameLayout(CachedTarget[] a, CachedTarget[] b)
    {
        if (a.Length != b.Length) return false;
        for (var i = 0; i < a.Length; i++)
            if (a[i].RuntimeId != b[i].RuntimeId || a[i].Target.Bounds != b[i].Target.Bounds) return false;
        return true;
    }
}
