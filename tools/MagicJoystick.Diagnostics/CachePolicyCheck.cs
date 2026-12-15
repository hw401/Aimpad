using System.Text.Json;
using MagicJoystick.Core;
using MagicJoystick.Scanning;

internal static class CachePolicyCheck
{
    internal static int Run(string output)
    {
        const long capturedAt = 100;
        var now = Environment.TickCount64 + 600000;
        static RootScanSnapshot Root(ScanScope scope, nint window, string name) => new(
            new(window, window, scope), [new(name, name, new Box((int)window, 0, 20, 20), window)],
            capturedAt, 10, true, 1, 0, 0, 0, 0, 0, 0);
        var snapshot = new ScanSnapshot([
            Root(ScanScope.Foreground, 10, "app"), Root(ScanScope.Desktop, 20, "desktop"), Root(ScanScope.Taskbar, 30, "taskbar")
        ], capturedAt, 10, "Fixture");
        string[] Names(nint foreground, bool desktopFocused) => snapshot.UsableTargets(foreground, now, desktopFocused)
            .Select(target => target.Name).Order().ToArray();
        var app = Names(10, false);
        var desktop = Names(20, true);
        var switched = Names(40, false);
        var taskbar = Names(30, false);
        var appDoesNotExpire = app.Contains("app");
        var desktopDisabledWhileAppFocused = app.SequenceEqual(new[] { "app", "taskbar" });
        var desktopRestoredOnFocus = desktop.SequenceEqual(new[] { "desktop", "taskbar" });
        var taskbarAlwaysAvailable = switched.SequenceEqual(new[] { "taskbar" }) && taskbar.SequenceEqual(new[] { "taskbar" });
        var desktopCacheNotDeleted = snapshot.Roots.Single(root => root.Root.Scope == ScanScope.Desktop).Targets.Single().Name == "desktop";
        var nearby = new List<Target>();
        bool NearbyMatches(nint foreground, bool focused, Vec origin, double radius)
        {
            static nint Hit(Vec point) => point.X == 30 ? 0 : (nint)(point.X - 10);
            snapshot.CollectNearby(foreground, focused, origin, radius, Hit, nearby);
            return nearby.SequenceEqual(snapshot.UsableTargets(foreground, now, focused)
                .Where(t => t.Bounds.EdgeDistance(origin) <= radius && Hit(t.Bounds.Center) == t.Window));
        }
        var nearbyMatches = NearbyMatches(10, false, default, 30) && NearbyMatches(20, true, default, 40)
            && NearbyMatches(40, false, new(27, -4), 5) && NearbyMatches(10, false, new(7, -4), 4);
        var indexedFilter = CheckNestedFilter();
        var random = new Random(17);
        var dense = Enumerable.Range(0, 3000).Select(i => new Target(i.ToString(), "",
            new(random.Next(-1800, 1800), random.Next(-1080, 1080), i % 97 == 0 ? 5000 : random.Next(4, 200),
                random.Next(4, 240)), 10)).ToArray();
        var grid = new ScanSnapshot([snapshot.Roots[0] with { Targets = dense }], 0, 10, "");
        for (int i = 0; i < 150; ++i)
        {
            var origin = new Vec(random.Next(-2000, 2000), random.Next(-1200, 1200));
            var radius = i % 6 == 0 ? 512 : random.Next(0, 600);
            static nint Visible(Vec p) => p.X < -600 ? 0 : 10;
            grid.CollectNearby(10, false, origin, radius, Visible, nearby);
            nearbyMatches &= nearby.SequenceEqual(dense.Where(t => t.Bounds.EdgeDistance(origin) <= radius && Visible(t.Bounds.Center) == 10));
        }
        var message = new UiaMessage("event", Change: new(ScanRefreshReason.Structure, StructureChangeType: 0,
            IsEnabled: false, X: 0), SubtreeResolved: false);
        var wireRoundTrip = JsonSerializer.Deserialize<UiaMessage>(message.Serialize()) == message;
        wireRoundTrip &= CheckFrames(message);
        var passed = appDoesNotExpire && desktopDisabledWhileAppFocused && desktopRestoredOnFocus && taskbarAlwaysAvailable
            && desktopCacheNotDeleted && nearbyMatches && indexedFilter && wireRoundTrip;
        var result = new
        {
            Passed = passed, NearbyMatches = nearbyMatches, IndexedFilter = indexedFilter, WireRoundTrip = wireRoundTrip,
            AppCacheDoesNotExpire = appDoesNotExpire,
            DesktopDisabledWhileAppFocused = desktopDisabledWhileAppFocused, DesktopRestoredOnDesktopFocus = desktopRestoredOnFocus,
            TaskbarAlwaysAvailable = taskbarAlwaysAvailable, DesktopCacheNotDeleted = desktopCacheNotDeleted,
            AppForegroundCandidates = app, DesktopForegroundCandidates = desktop, SwitchedAppCandidates = switched, InjectedInput = false
        };
        DiagnosticHelpers.WriteJson(output, result);
        return passed ? 0 : 1;
    }

    private static bool CheckFrames(UiaMessage change)
    {
        var target = new WireTarget("控件", "名字🎮" + new string('测', 8192), -300, 4, 22.5, 12, -1);
        var read = new NodeReadResult(target, UnknownType: true, RuntimeId: "id", Ancestors: ["父", "id"], IsContainer: true);
        UiaMessage[] messages =
        [
            change,
            new("progress", 500, -12, Node: new("id|Read", "GetUpdatedCache", 2, true), Phase: "GetUpdatedCache", Cycle: 32768),
            new("progress", 500, -12, Node: new("id|Read", "GetUpdatedCache", 0, false, ReadCompleted: true, Read: read), Phase: "GetUpdatedCache", Cycle: 32768),
            new("reply", 501, Scan: new(true, 1, 0, 0, 0, 0, 0, 9, Entries: [new(target, "id", ["父"], true)]))
        ];
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        foreach (var item in messages) HostFrames.Write(writer, item);
        stream.Position = 0;
        using var reader = new BinaryReader(stream);
        return messages.All(item => HostFrames.Read(reader).Serialize() == item.Serialize()) && stream.Position == stream.Length;
    }

    private static bool CheckNestedFilter()
    {
        // Exercise either sort axis, negative coordinates, inclusive tolerance and original output order.
        foreach (var horizontal in new[] { true, false })
        {
            CachedTarget Entry(string id, double start, double size, bool container = false, params string[] ancestors)
            {
                var box = horizontal ? new Box(start, 0, size, 20) : new Box(0, start, 20, size);
                return new(new(id, id, box, 1), id, ancestors, container);
            }
            var entries = new[]
            {
                Entry("empty", 500, 60, true), Entry("outer", -100, 100), Entry("inner", -102, 90),
                Entry("pane", 100, 200, true), Entry("button", 150, 20),
                Entry("wrapper", 350, 60), Entry("deep", 350, 60, false, "wrapper"),
                Entry("outside", -105, 86)
            };
            if (!NestedTargetFilter.Filter(entries).Select(t => t.Id).SequenceEqual(["empty", "inner", "button", "deep", "outside"]))
                return false;
        }
        return true;
    }
}
