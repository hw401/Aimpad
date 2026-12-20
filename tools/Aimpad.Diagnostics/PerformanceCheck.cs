using System.Diagnostics;
using Aimpad.Core;
using Aimpad.Scanning;

internal static class PerformanceCheck
{
    private static readonly ScanRoot Root = new(1, 1, ScanScope.Foreground);

    private sealed class Desktop : IDesktopInput
    {
        public Vec Cursor => new(30, 10);
        public void Move(Vec position) { }
        public void Click(bool right) => throw new InvalidOperationException();
        public void MouseButton(bool right, bool down) => throw new InvalidOperationException();
        public void Scroll(int vertical, int horizontal) => throw new InvalidOperationException();
        public void NavigateBack() => throw new InvalidOperationException();
        public void TaskView() => throw new InvalidOperationException();
        public void VoiceTyping() => throw new InvalidOperationException();
    }

    internal static int Run()
    {
        var entries = Enumerable.Range(0, 3000).Select(i => new CachedTarget(
            new($"item-{i}", "Button", new((i % 50) * 40, (i / 50) * 32, 24, 20), 1),
            $"id-{i}", ["root", $"id-{i}"])).ToArray();
        var root = new RootScanSnapshot(Root, entries.Select(e => e.Target).ToArray(), 0, 1, true, entries.Length, 0, 0, 0, 0, 0, 0);
        var snapshot = new ScanSnapshot([root], 1, "");
        var desktop = new Desktop();
        var engine = new InputEngine(desktop, new());
        engine.Tick(default, [], 0, 0);
        double now = 0;
        var nearby = new List<Target>();
        Func<Vec, double, IReadOnlyList<Target>> query = (origin, radius) =>
        {
            snapshot.CollectNearby(1, false, origin, radius, static _ => 1, nearby);
            return nearby;
        };
        void Tick(double x)
        {
            now += 8;
            engine.Tick(new() { Left = new(x, 0) }, query, now, 0.008);
            nearby.Clear();
        }
        Measure("held stick / tick", 2000, () => Tick(1));
        Measure("reversal / tick", 2000, () => Tick(now % 16 == 0 ? 1 : -1));
        Measure("filter / 3000 targets", 3, () =>
        {
            if (NestedTargetFilter.Filter(entries).Length != entries.Length) throw new InvalidOperationException();
        });
        Measure("nearby / 3000 targets", 2000, () => query(new(850, 750), 80));
        var bytes = 0;
        Measure("cold scan / 1200 targets", 1, () => bytes = Scan(entries[..1200]));
        Console.WriteLine($"Host bytes per scan = {bytes}, progress = {progressCount}");
        // Deterministic size guard. Time depends on the build machine.
        if (bytes > 512000) throw new InvalidOperationException("Cold scan exceeded 500 KiB");
        return 0;
    }

    // Fixed 180-step slices, including host frame encoding/decoding and cold publication.
    // Excludes UIA provider latency, pipe waits and OS hit testing.
    private static int progressCount;
    private static int Scan(CachedTarget[] entries)
    {
        var bytes = 0;
        progressCount = 0;
        var recovery = NodeRecovery.Empty();
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        using var reader = new BinaryReader(stream);
        UiaMessage Exchange(UiaMessage message)
        {
            stream.SetLength(0);
            HostFrames.Write(writer, message);
            bytes += (int)stream.Length;
            stream.Position = 0;
            return HostFrames.Read(reader);
        }
        void Progress(NodeProgress node)
        {
            progressCount++;
            var received = Exchange(new("progress", 1, Handle: 1, Phase: node.Phase, Node: node, Cycle: 1)).Node;
            if (received is { Failed: true } or { ReadCompleted: true }) recovery.Apply(received);
        }
        var indices = entries.Select((entry, i) => (entry, i)).ToDictionary(p => p.entry, p => p.i);
        var parent = entries[0] with { RuntimeId = "root" };
        var session = new NodeScanSession<CachedTarget>(Root, null, Progress, () => parent,
            e => e == parent ? new(Rejection: NodeRejection.Type) : new(WireTarget.From(e.Target)),
            e => e == parent ? entries[0] : null,
            e => indices[e] + 1 < entries.Length ? entries[indices[e] + 1] : null,
            e => e.RuntimeId!);
        var count = 0;
        while (!session.Complete)
        {
            session.Advance(int.MaxValue);
            var scan = Exchange(new("reply", 1, Scan: WireScan.Capture(session, 1))).Scan!;
            var batch = scan.GetEntries(recovery);
            var snapshot = scan.ToSnapshot(Root, 1, batch, NestedTargetFilter.Filter(batch));
            count = snapshot.Targets.Length;
            if (count != snapshot.Visited - 1) throw new InvalidOperationException("Missing incremental targets");
        }
        if (count != entries.Length) throw new InvalidOperationException("Incomplete scan");
        return bytes;
    }

    private static void Measure(string label, int iterations, Action operation)
    {
        var times = new double[9];
        var allocations = new long[times.Length];
        for (var sample = -4; sample < times.Length; sample++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < iterations; i++) operation();
            var elapsed = Stopwatch.GetElapsedTime(start);
            if (sample < 0) continue;
            times[sample] = elapsed.TotalMicroseconds / iterations;
            allocations[sample] = (GC.GetAllocatedBytesForCurrentThread() - before) / iterations;
        }
        Array.Sort(times);
        Array.Sort(allocations);
        Console.WriteLine($"{label,-28} {times[4],12:F2} us/op {allocations[4],12} B/op");
    }
}
