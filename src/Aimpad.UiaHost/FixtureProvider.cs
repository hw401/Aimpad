using Aimpad.Core;
using Aimpad.Scanning;

internal static class FixtureProvider
{
    private sealed class Node(int id)
    {
        internal int Id = id;
        internal Node? Parent;
        internal List<Node> Children = new();
        internal void Add(Node node) { node.Parent = this; Children.Add(node); }
    }

    private static Node? FindByRuntimeId(Node current, string runtimeId)
    {
        if ("fixture:" + current.Id == runtimeId) return current;
        foreach (var child in current.Children)
            if (FindByRuntimeId(child, runtimeId) is { } found) return found;
        return null;
    }

    internal static bool TryCreate(ScanRoot root, string behavior, NodeRecovery? recovery, Action<NodeProgress> progress,
        string? subtreeRuntimeId, string[]? subtreeAncestors, out IScanSession? session)
    {
        recovery ??= NodeRecovery.Empty();
        var tree = new Node(-1);
        if (behavior == "nested")
        {
            // Document container (10) holds a wrapper ListItem (20) with a near-identical inner Button (21),
            // plus an empty Document container (30) with no actionable children.
            var doc = new Node(10);
            var wrapper = new Node(20);
            wrapper.Add(new(21));
            doc.Add(wrapper);
            tree.Add(doc);
            tree.Add(new(30));
        }
        else
        {
            for (var index = 0; index < (behavior == "slow-progress" ? 18 : 3); index++) tree.Add(new(index));
            tree.Children[1].Add(new(100));
            if (behavior.StartsWith("branches", StringComparison.Ordinal))
            {
                tree.Children[0].Add(new(10));
                tree.Children[0].Add(new(11));
                tree.Children[1].Add(new(101));
            }
            if (behavior == "subtree-v2") tree.Children[1].Add(new(101));
            if (behavior == "shift-after-hang" && recovery.Failures.ContainsKey("fixture:1|Read")) tree.Children.RemoveAt(0);
        }
        Node? start = tree;
        if (!string.IsNullOrWhiteSpace(subtreeRuntimeId))
        {
            if (behavior == "missing-subtree") { session = null; return false; }
            start = FindByRuntimeId(tree, subtreeRuntimeId);
            if (start is null) { session = null; return false; }
        }
        var failures = new Dictionary<int, int>();
        NodeReadResult Read(Node node)
        {
            if (node.Id < 0 || behavior == "zero") return new(Rejection: NodeRejection.Type);
            if (behavior == "disabled" && node.Id == 2) return new(Rejection: NodeRejection.Disabled);
            if (behavior == "slow-progress") Thread.Sleep(200);
            if (behavior == "slow-rescan") Thread.Sleep(160);
            if (behavior.StartsWith("branches-slow", StringComparison.Ordinal)) Thread.Sleep(85);
            if (node.Id == 1)
            {
                var calls = failures.GetValueOrDefault(node.Id); failures[node.Id] = calls + 1;
                if (behavior is "hang" or "shift-after-hang" || behavior == "hang-once" && !recovery.Failures.ContainsKey("fixture:1|Read")) Thread.Sleep(Timeout.Infinite);
                if (behavior == "crash") Environment.Exit(7);
                if (behavior == "throw" || behavior == "throw-once" && calls == 0) throw new InvalidOperationException("Fixture node failure");
                if (behavior == "slow-retry") { Thread.Sleep(800); if (calls == 0) throw new InvalidOperationException("Fixture retry"); }
            }
            if (behavior == "nested")
            {
                return node.Id switch
                {
                    10 => new(new("fixture-doc", "doc-with-children", 0, 0, 800, 600, root.HitWindow), IsContainer: true),
                    20 => new(new("fixture-wrapper", "wrapper-item", 100, 100, 200, 40, root.HitWindow)),
                    21 => new(new("fixture-inner", "inner-btn", 101, 101, 198, 38, root.HitWindow)),
                    30 => new(new("fixture-empty-doc", "empty-doc", 820, 0, 200, 200, root.HitWindow), IsContainer: true),
                    _ => new(Rejection: NodeRejection.Type)
                };
            }
            var unknown = behavior == "undefined" && node.Id == 1;
            var name = behavior.StartsWith("branches", StringComparison.Ordinal) ? behavior + "-" + node.Id :
                behavior == "subtree-v2" && node.Id == 100 ? "fixture-100-v2" :
                behavior == "slow-rescan" ? "rescan-" + node.Id :
                unknown ? null : "fixture";
            var label = NodeRetryPolicy.Label(name, unknown ? null : "ControlType.Button");
            var x = node.Id * 30 + (behavior == "shifted" ? 22 : 0);
            return new(new("fixture-" + node.Id, label, x, 10, 20, 20, root.HitWindow), UnknownType: unknown);
        }
        session = new NodeScanSession<Node>(root, recovery, progress, () => start, Read,
            node =>
            {
                if (behavior == "first-child-hang" && node.Id == 1) Thread.Sleep(Timeout.Infinite);
                return node.Children.Count == 0 ? null : node.Children[0];
            }, node =>
            {
                if (behavior == "next-sibling-hang" && node.Id == 1) Thread.Sleep(Timeout.Infinite);
                if (node.Parent is not { } parent || ReferenceEquals(node, start)) return null;
                var index = parent.Children.IndexOf(node) + 1;
                return index < parent.Children.Count ? parent.Children[index] : null;
            }, node => "fixture:" + node.Id, subtreeAncestors);
        return true;
    }
}
