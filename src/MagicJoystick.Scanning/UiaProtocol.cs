using MagicJoystick.Core;

namespace MagicJoystick.Scanning;

public sealed record UiaRequest(long Id, string Operation, long Handle = 0, long HitWindow = 0,
    ScanScope Scope = ScanScope.Foreground, long Foreground = 0, bool ShellOnly = false,
    bool VerifyOcclusion = true, int OwnerProcessId = 0, string? TestBehavior = null, NodeRecovery? Recovery = null, long Cycle = 0,
    string? SubtreeRuntimeId = null, string[]? SubtreeAncestors = null);

public enum NodeRejection { None, Type, Visibility, Hit, Failed }

public sealed record NodeReadResult(WireTarget? Target = null, NodeRejection Rejection = NodeRejection.None, bool UnknownType = false,
    string? RuntimeId = null, string[]? Ancestors = null, bool IsContainer = false);

public sealed record NodeProgress(string Key, string Phase, int Attempt, bool Pending,
    bool Failed = false, bool ReadCompleted = false, NodeReadResult? Read = null, string? ErrorType = null);

public sealed record UiChangeEvent(ScanRefreshReason Reason, string? RuntimeId = null, string? RemovedRuntimeId = null,
    int PropertyId = 0, int StructureChangeType = -1, int EventId = 0,
    string? Name = null, bool? IsEnabled = null, bool? IsOffscreen = null,
    double? X = null, double? Y = null, double? Width = null, double? Height = null);

public sealed record CachedTarget(Target Target, string? RuntimeId, string[] Ancestors, bool IsContainer = false);

public sealed record WireCachedTarget(WireTarget Target, string? RuntimeId, string[] Ancestors, bool IsContainer = false)
{
    public static WireCachedTarget From(CachedTarget value) => new(WireTarget.From(value.Target), value.RuntimeId, value.Ancestors, value.IsContainer);
    public CachedTarget ToCachedTarget() => new(Target.ToTarget(), RuntimeId, Ancestors, IsContainer);
}

public sealed record NodeRecovery(Dictionary<string, int> Failures, Dictionary<string, NodeReadResult> Reads)
{
    public static NodeRecovery Empty() => new(new(), new());

    public void Apply(NodeProgress node)
    {
        if (node.Failed) Failures[node.Key] = Math.Max(Failures.GetValueOrDefault(node.Key), node.Attempt);
        if (node.ReadCompleted && node.Read is not null) Reads[node.Key] = node.Read;
    }

    public int Retries => Failures.Count;
    public int TargetCount => Reads.Values.Count(value => value.Target is not null);

    public Target[] CollectTargets() => CollectCachedTargets().Select(entry => entry.Target).ToArray();

    public CachedTarget[] CollectCachedTargets() => Reads.Values
        .Where(value => value.Target is not null)
        .Select(value => new CachedTarget(value.Target!.ToTarget(), value.RuntimeId, value.Ancestors ?? Array.Empty<string>(), value.IsContainer))
        .DistinctBy(entry => entry.Target.Bounds)
        .ToArray();

    public int SkippedNodes => Failures.Where(pair => pair.Value >= NodeRetryPolicy.MaximumAttempts)
        .Select(pair => pair.Key.Split('|')[0]).Distinct().Count();

    public int SkippedBranches => Failures.Count(pair => pair.Value >= NodeRetryPolicy.MaximumAttempts &&
        (pair.Key.EndsWith("|FirstChild", StringComparison.Ordinal) || pair.Key.EndsWith("|NextSibling", StringComparison.Ordinal) ||
         pair.Key.EndsWith("|FromHandle", StringComparison.Ordinal)));
}

public sealed record WireTarget(string Id, string Name, double X, double Y, double Width, double Height, long Window)
{
    public static WireTarget From(Target value) => new(value.Id, value.Name, value.Bounds.X, value.Bounds.Y,
        value.Bounds.Width, value.Bounds.Height, value.Window);
    public Target ToTarget() => new(Id, Name, new(X, Y, Width, Height), (nint)Window);
}

public sealed record WireScan(WireTarget[] Targets, bool Complete, int Visited, int PendingDepth,
    int RejectedType, int RejectedVisibility, int RejectedHit, int Errors, long ElapsedMs,
    int NodeRetries = 0, int SkippedNodes = 0, int SkippedBranches = 0, int UndefinedTargets = 0,
    WireCachedTarget[]? Entries = null, string? RootRuntimeId = null)
{
    public static WireScan From(RootScanSnapshot value) => new(Array.ConvertAll(value.Targets, WireTarget.From),
        value.Complete, value.Visited, value.PendingDepth, value.RejectedType, value.RejectedVisibility,
        value.RejectedHit, value.Errors, value.ElapsedMs,
        value.NodeRetries, value.SkippedNodes, value.SkippedBranches, value.UndefinedTargets,
        value.Entries is { Length: > 0 } entries ? Array.ConvertAll(entries, WireCachedTarget.From) : null,
        value.RootRuntimeId);

    public RootScanSnapshot ToSnapshot(ScanRoot root, nint foreground) => new(root,
        Array.ConvertAll(Targets, value => value.ToTarget()), Environment.TickCount64, foreground, Complete,
        Visited, PendingDepth, RejectedType, RejectedVisibility, RejectedHit, Errors, ElapsedMs)
    {
        NodeRetries = NodeRetries,
        SkippedNodes = SkippedNodes,
        SkippedBranches = SkippedBranches,
        UndefinedTargets = UndefinedTargets,
        Entries = Entries is not null ? Array.ConvertAll(Entries, value => value.ToCachedTarget()) : Array.Empty<CachedTarget>(),
        RootRuntimeId = RootRuntimeId
    };
}

public sealed record UiaMessage(string Kind, long Id = 0, long Handle = 0,
    ScanRefreshReason Reason = ScanRefreshReason.None, WireScan? Scan = null,
    long Attention = 0, bool FocusSubscribed = false, string? Error = null, string? Phase = null,
    NodeProgress? Node = null, bool EventsSubscribed = false, long Cycle = 0,
    UiChangeEvent? Change = null, bool SubtreeResolved = true);
