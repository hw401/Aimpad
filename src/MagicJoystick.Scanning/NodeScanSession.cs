using System.Diagnostics;
using MagicJoystick.Core;

namespace MagicJoystick.Scanning;

public interface IScanSession
{
    bool Complete { get; }
    void Advance(int milliseconds, int maxSteps = 180);
    RootScanSnapshot Capture(nint foreground);
}

// Both real providers and fault-injection providers use this exact traversal,
// retry and recovery implementation. The checkpoint contains no COM references.
public sealed class NodeScanSession<T> : IScanSession where T : class
{
    private readonly ScanRoot root;
    private readonly NodeRecovery recovery;
    private readonly Action<NodeProgress>? progress;
    private readonly Func<T, NodeReadResult> read;
    private readonly Func<T, T?> first, next;
    private readonly Func<T, string> identify;
    private readonly string[] baseAncestors;
    private readonly Action<string, T>? onNodeResolved;
    private readonly Dictionary<T, string?> identities = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> seenReads = new();
    private readonly IncrementalTreeWalk<T>? walk;
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    private string? rootRuntimeId;

    public NodeScanSession(ScanRoot root, NodeRecovery? recovery, Action<NodeProgress>? progress,
        Func<T?> create, Func<T, NodeReadResult> read, Func<T, T?> first, Func<T, T?> next, Func<T, string> identify,
        string[]? baseAncestors = null, Action<string, T>? onNodeResolved = null)
    {
        this.root = root; this.recovery = recovery ?? NodeRecovery.Empty(); this.progress = progress;
        this.read = read; this.first = first; this.next = next;
        this.identify = identify;
        this.baseAncestors = baseAncestors ?? Array.Empty<string>();
        this.onNodeResolved = onNodeResolved;
        var node = Execute("r|FromHandle", "FromHandle", create, null);
        if (node is not null) walk = new(node);
    }

    public bool Complete => walk is null || walk.Complete;

    private string? Identity(T node, string path)
    {
        if (identities.TryGetValue(node, out var known)) return known;
        var id = Execute(path + "|Identity", "GetRuntimeId", () => identify(node), null);
        var normalized = string.IsNullOrWhiteSpace(id) ? null : id;
        identities[node] = normalized;
        if (normalized is not null)
        {
            if (path == "r") rootRuntimeId ??= normalized;
            onNodeResolved?.Invoke(normalized, node);
        }
        return normalized;
    }

    private string[] CollectAncestors()
    {
        if (walk is null) return baseAncestors;
        var list = new List<string>(baseAncestors.Length + walk.PendingDepth);
        list.AddRange(baseAncestors);
        foreach (var ancestor in walk.ActivePath)
            if (identities.TryGetValue(ancestor, out var id) && id is not null) list.Add(id);
        return list.ToArray();
    }

    private TResult Execute<TResult>(string key, string phase, Func<TResult> action, TResult fallback)
    {
        var failed = recovery.Failures.GetValueOrDefault(key);
        for (var attempt = failed + 1; attempt <= NodeRetryPolicy.MaximumAttempts; attempt++)
        {
            progress?.Invoke(new(key, phase, attempt, true));
            try
            {
                var value = action();
                progress?.Invoke(new(key, phase, attempt, false));
                return value;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                recovery.Failures[key] = attempt;
                progress?.Invoke(new(key, phase, attempt, false, Failed: true, ErrorType: ex.GetType().Name));
            }
        }
        return fallback;
    }

    public void Advance(int milliseconds, int maxSteps = 180)
    {
        if (walk is null) return;
        var timer = Stopwatch.StartNew();
        for (var step = 0; !walk.Complete && step < maxSteps && timer.ElapsedMilliseconds < milliseconds; step++)
        {
            var operation = walk.PendingOperation;
            walk.Step(node =>
            {
                var id = Identity(node, operation.Path);
                var key = (id ?? operation.Path) + "|Read"; seenReads.Add(key);
                if (recovery.Reads.ContainsKey(key)) return;
                var ancestors = CollectAncestors();
                var result = id is null ? new NodeReadResult(Rejection: NodeRejection.Failed) :
                    Execute(key, "GetUpdatedCache", () => read(node), new NodeReadResult(Rejection: NodeRejection.Failed));
                result = result with { RuntimeId = id, Ancestors = ancestors };
                recovery.Reads[key] = result;
                progress?.Invoke(new(key, "GetUpdatedCache", 0, false, ReadCompleted: true, Read: result));
            }, node => Execute((Identity(node, operation.Path) ?? operation.Path) + "|FirstChild", "GetFirstChild", () => first(node), null),
                node => Execute((Identity(node, operation.Path) ?? operation.Path) + "|NextSibling", "GetNextSibling", () => next(node), null));
        }
    }

    public RootScanSnapshot Capture(nint foreground)
    {
        // Replaying navigation validates runtime identities. At completion, stale
        // memoized controls removed during recovery must not survive in the tree.
        if (Complete)
            foreach (var key in recovery.Reads.Keys.Where(key => !seenReads.Contains(key)).ToArray()) recovery.Reads.Remove(key);
        var reads = recovery.Reads.Values.ToArray();
        var entries = recovery.CollectCachedTargets();
        return new(root, entries.Select(entry => entry.Target).ToArray(), Environment.TickCount64, foreground, Complete,
            walk?.Visited ?? 0, walk?.PendingDepth ?? 0, reads.Count(value => value.Rejection == NodeRejection.Type),
            reads.Count(value => value.Rejection == NodeRejection.Visibility), reads.Count(value => value.Rejection == NodeRejection.Hit),
            recovery.Failures.Values.Sum(), elapsed.ElapsedMilliseconds)
        {
            NodeRetries = recovery.Retries, SkippedNodes = recovery.SkippedNodes, SkippedBranches = recovery.SkippedBranches,
            UndefinedTargets = reads.Count(value => value.UnknownType && value.Target is not null),
            Entries = entries,
            RootRuntimeId = rootRuntimeId
        };
    }
}
