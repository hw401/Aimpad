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
        var message = new UiaMessage("event", Change: new(ScanRefreshReason.Structure, StructureChangeType: 0,
            IsEnabled: false, X: 0), SubtreeResolved: false);
        var wireRoundTrip = JsonSerializer.Deserialize<UiaMessage>(message.Serialize()) == message;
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
