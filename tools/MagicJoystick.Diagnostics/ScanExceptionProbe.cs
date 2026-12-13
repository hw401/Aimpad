using System.Diagnostics;
using System.Windows.Automation;
using MagicJoystick.Core;
using MagicJoystick.Scanning;

// Read-only, process-bounded investigation of one explicitly selected HWND.
internal static class ScanExceptionProbe
{
    internal static int Run(nint handle, string path)
    {
        var phase = "Initialize";
        object? result = null;
        object? typeAnalysis = null;
        var thread = new Thread(() =>
        {
            try
            {
                var scan = new ScanSession(new(handle, NativeWindows.GetAncestor(handle, NativeWindows.GaRoot), ScanScope.Foreground),
                    verifyOcclusion: false, nodeProgress: value => phase = value.Phase);
                var timer = Stopwatch.StartNew();
                while (!scan.Complete && timer.ElapsedMilliseconds < 4000) scan.Advance(40);
                var snapshot = scan.Capture(handle);
                result = new { snapshot.Complete, Count = snapshot.Targets.Length, snapshot.Visited, snapshot.Errors,
                    snapshot.RejectedType, snapshot.RejectedVisibility, snapshot.RejectedHit, snapshot.ElapsedMs,
                    snapshot.NodeRetries, snapshot.SkippedNodes, snapshot.SkippedBranches, snapshot.UndefinedTargets };
            }
            catch (Exception ex) { result = new { Exception = ex.GetType().FullName, ex.Message, ex.HResult, ex.StackTrace, Phase = phase }; }
            try
            {
                var cache = ScanSession.CreateElementCacheRequest();
                var walk = new IncrementalTreeWalk<AutomationElement>(AutomationElement.FromHandle(handle));
                var timer = Stopwatch.StartNew(); var unknown = 0; var blankUnknown = 0; var errors = 0;
                var childWindow = 0;
                var unknownDetails = new List<object>();
                while (!walk.Complete && timer.ElapsedMilliseconds < 3000)
                    walk.Step(element =>
                    {
                        try
                        {
                            var cached = element.GetUpdatedCache(cache);
                            var info = cached.Cached;
                            if (info.ControlType is null)
                            {
                                unknown++; var blank = string.IsNullOrWhiteSpace(info.Name); if (blank) blankUnknown++;
                                var (action, value) = ScanSession.ReadPatterns(cached, info.IsKeyboardFocusable);
                                var rect = info.BoundingRectangle;
                                unknownDetails.Add(new { NameBlank = blank, info.IsOffscreen, info.IsEnabled, info.IsKeyboardFocusable,
                                    Actionable = ScanPolicy.IsActionable(false, false, action, value, info.IsKeyboardFocusable, false),
                                    UsableGeometry = !rect.IsEmpty && rect.Width >= 4 && rect.Height >= 4 });
                            }
                            if (info.ControlType == ControlType.Window) childWindow++;
                        }
                        catch (Exception) { errors++; }
                    }, element => TreeWalker.ControlViewWalker.GetFirstChild(element), element => TreeWalker.ControlViewWalker.GetNextSibling(element));
                typeAnalysis = new { Visited = walk.Visited, UnknownTypes = unknown, UnnamedUnknownTypes = blankUnknown, WindowNodes = childWindow,
                    Errors = errors, UnknownDetails = unknownDetails, SemanticZoomLookupIsNull = ControlType.LookupById(50039) is null, AppBarLookupIsNull = ControlType.LookupById(50040) is null };
            }
            catch (Exception ex) { typeAnalysis = new { Exception = ex.GetType().FullName, ex.StackTrace }; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.MTA); thread.Start();
        if (!thread.Join(8000)) result = new { TimedOut = true, Phase = phase };
        DiagnosticHelpers.WriteJson(path, new { Handle = $"0x{handle:X}", Class = NativeWindows.WindowClass(handle),
            GeneratedUtc = DateTimeOffset.UtcNow, Result = result, TypeAnalysis = typeAnalysis, ExportControlNamesOrText = false, InjectedInput = false });
        return 0;
    }
}
