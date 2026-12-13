using MagicJoystick.Core;
using MagicJoystick.Scanning;

// Read-only diagnostics. The benchmark uses a simulated desktop without injecting input.
if (args.FirstOrDefault() == "--benchmark")
    return PerformanceCheck.Run();
if (args.FirstOrDefault() == "--probe-scan-exception" && args.Length >= 3)
    return ScanExceptionProbe.Run((nint)Convert.ToInt64(args[1], 16), args[2]);
if (args.FirstOrDefault() == "--verify-retry")
    return await RetryCheck.Run(args.Length > 1 ? args[1] : "artifacts/diagnostics/node-retry.json");
if (args.FirstOrDefault() == "--verify-isolation")
    return await ScannerIsolationCheck.Run(args.Length > 1 ? args[1] : "artifacts/diagnostics/scanner-isolation.json");
if (args.FirstOrDefault() == "--verify-cache-policy")
    return CachePolicyCheck.Run(args.Length > 1 ? args[1] : "artifacts/diagnostics/cache-policy.json");
if (args.FirstOrDefault() == "--probe-process" && args.Length >= 3)
    return ProcessWindowProbe.Run(args[1], args[2]);
var output = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.Combine(AppContext.BaseDirectory, "scan-investigation.json");
var sampleCount = args.Length > 1 && int.TryParse(args[1], out var requestedSamples) ? Math.Clamp(requestedSamples, 4, 100) : 4;
var callbackReason = ScanRefreshReason.None;
var sink = new AutomationEventSink(change => callbackReason |= change.Reason);
var nullRuntimeIdHandled = sink.HandleStructureChangedEvent(0, 2, 0) == 0 && callbackReason == ScanRefreshReason.Structure;
if (!nullRuntimeIdHandled) throw new InvalidOperationException("A structure event without runtimeId was lost.");
using var scanner = new TargetScanner();
var samples = new List<object>();
for (var i = 0; i < sampleCount; i++)
{
    await Task.Delay(1200);
    var snapshot = scanner.Snapshot;
    samples.Add(new
    {
        snapshot.Status,
        ForegroundClass = NativeWindows.WindowClass(snapshot.Foreground),
        Diagnostics = scanner.Diagnostics,
        Roots = snapshot.Roots.Select(root => new
        {
            Handle = $"0x{root.Root.Handle:X}", Window = $"0x{root.Root.HitWindow:X}",
            Scope = root.Root.Scope.ToString(), root.Complete, root.Visited, root.PendingDepth,
            root.NodeRetries, root.SkippedNodes, root.SkippedBranches, root.UndefinedTargets, root.Failure,
            root.FailureKind, root.FailureOperation, root.FailurePhase,
            DesktopFocusAllowed = ScanRoots.DesktopHasFocus(root.Root.HitWindow), root.Updated,
            TargetCount = root.Targets.Length, root.RejectedType, root.RejectedVisibility, root.RejectedHit, root.Errors, root.ElapsedMs
        }).ToArray()
    });
}
var result = new { GeneratedUtc = DateTimeOffset.UtcNow, NullRuntimeIdHandled = nullRuntimeIdHandled, Samples = samples, InjectedInput = false };
DiagnosticHelpers.WriteJson(output, result);
return 0;
