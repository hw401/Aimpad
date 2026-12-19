using System.Text.Json;
using System.Text.Json.Serialization;
using Aimpad.Core;

namespace Aimpad.Scanning;

public sealed record UiaRequest(long Id, string Operation, long Handle = 0, long HitWindow = 0,
    ScanScope Scope = ScanScope.Foreground, long Foreground = 0, bool ShellOnly = false,
    bool VerifyOcclusion = true, int OwnerProcessId = 0, string? TestBehavior = null, NodeRecovery? Recovery = null, long Cycle = 0,
    string? SubtreeRuntimeId = null, string[]? SubtreeAncestors = null, long[]? CancelCycles = null,
    long? ExplorerTab = null);

public enum NodeRejection { None, Type, Visibility, Hit, Failed, Disabled }

public sealed record NodeReadResult(WireTarget? Target = null, NodeRejection Rejection = NodeRejection.None, bool UnknownType = false,
    string? RuntimeId = null, string[]? Ancestors = null, bool IsContainer = false);

public sealed record NodeProgress(string Key, string Phase, int Attempt, bool Pending,
    bool Failed = false, bool ReadCompleted = false, NodeReadResult? Read = null, string? ErrorType = null);

public sealed record UiChangeEvent(ScanRefreshReason Reason, string? RuntimeId = null, string? RemovedRuntimeId = null,
    int PropertyId = 0, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int StructureChangeType = -1, int EventId = 0,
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

    // Only the receiving side requests partial snapshots. Keep success order
    // and first-bounds-wins identical to CollectCachedTargets, even on replay.
    private sealed class ColdBuffer
    {
        private readonly HashSet<Box> seen = new();
        internal readonly List<CachedTarget> Entries = new();
        internal void Add(NodeReadResult read)
        {
            if (read.Target is not { } wire) return;
            var target = wire.ToTarget();
            if (seen.Add(target.Bounds)) Entries.Add(new(target, read.RuntimeId, read.Ancestors ?? [], read.IsContainer));
        }
    }

    private ColdBuffer? partial;
    internal CachedTarget[] PartialEntries()
    {
        if (partial is null)
        {
            partial = new();
            foreach (var read in Reads.Values) partial.Add(read);
        }
        return partial.Entries.ToArray();
    }

    public void Apply(NodeProgress node)
    {
        if (node.Failed) Failures[node.Key] = Math.Max(Failures.GetValueOrDefault(node.Key), node.Attempt);
        if (node.ReadCompleted && node.Read is not null)
        {
            if (!Reads.TryAdd(node.Key, node.Read))
            {
                Reads[node.Key] = node.Read;
                partial = null;
            }
            else partial?.Add(node.Read);
        }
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

public sealed record WireScan(bool Complete, int Visited, int PendingDepth,
    int RejectedType, int RejectedVisibility, int RejectedHit, int Errors, long ElapsedMs,
    int NodeRetries = 0, int SkippedNodes = 0, int SkippedBranches = 0, int UndefinedTargets = 0,
    WireCachedTarget[]? Entries = null, string? RootRuntimeId = null, string? ActiveTabRuntimeId = null)
{
    public static WireScan Capture(IScanSession session, nint foreground)
    {
        // ReadCompleted already sent the incremental data before this reply. Only the final
        // snapshot is authoritative after replay, which may have dropped stale runtime IDs.
        var value = session.Capture(foreground, includeTargets: session.Complete);
        return new(value.Complete, value.Visited, value.PendingDepth, value.RejectedType, value.RejectedVisibility,
            value.RejectedHit, value.Errors, value.ElapsedMs,
            value.NodeRetries, value.SkippedNodes, value.SkippedBranches, value.UndefinedTargets,
            value.Complete ? Array.ConvertAll(value.Entries, WireCachedTarget.From) : null, value.RootRuntimeId,
            (session as ScanSession)?.ActiveTabRuntimeId);
    }

    public CachedTarget[] GetEntries(NodeRecovery recovery) => Complete
        ? Array.ConvertAll(Entries ?? throw new InvalidDataException("Missing final scan entries"), value => value.ToCachedTarget())
        : recovery.PartialEntries();

    public RootScanSnapshot ToSnapshot(ScanRoot root, nint foreground, CachedTarget[] entries, Target[] targets) => new(root,
        targets, Environment.TickCount64, foreground, Complete,
        Visited, PendingDepth, RejectedType, RejectedVisibility, RejectedHit, Errors, ElapsedMs)
    {
        NodeRetries = NodeRetries,
        SkippedNodes = SkippedNodes,
        SkippedBranches = SkippedBranches,
        UndefinedTargets = UndefinedTargets,
        Entries = entries,
        RootRuntimeId = RootRuntimeId
    };
}

public sealed record UiaMessage(string Kind, long Id = 0, long Handle = 0,
    ScanRefreshReason Reason = ScanRefreshReason.None, WireScan? Scan = null,
    long Attention = 0, bool FocusSubscribed = false, string? Error = null, string? Phase = null,
    NodeProgress? Node = null, bool EventsSubscribed = false, long Cycle = 0,
    UiChangeEvent? Change = null, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool SubtreeResolved = true)
{
    // Most progress fields are empty. Keep explicit values for parameters whose constructor
    // defaults differ from the CLR defaults (ChildAdded = 0 and unresolved subtree = false).
    private static readonly JsonSerializerOptions Options = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };
    public string Serialize() => JsonSerializer.Serialize(this, Options);
}
