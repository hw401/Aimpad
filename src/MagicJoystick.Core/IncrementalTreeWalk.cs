namespace MagicJoystick.Core;

public enum TreeOperationKind { Read, FirstChild, NextSibling }
public readonly record struct TreeOperation(string Path, TreeOperationKind Kind)
{
    public string Key => Path + "|" + Kind;
}

// One step reads one element or one tree edge. Siblings are discovered lazily, so a
// time slice cannot consume its whole budget merely enqueuing a wide level.
public sealed class IncrementalTreeWalk<T> where T : class
{
    private sealed class Frame(T node, string path)
    {
        public T Node { get; } = node;
        public string Path { get; } = path;
        public bool Visited, ChildrenStarted;
        public T? LastChild;
        public int LastChildIndex = -1;
    }
    private readonly Stack<Frame> frames = new();
    public IncrementalTreeWalk(T root) => frames.Push(new(root, "r"));
    public bool Complete => frames.Count == 0;
    public int Visited { get; private set; }
    public int PendingDepth => frames.Count;
    public IEnumerable<T> ActivePath => frames.Reverse().Select(frame => frame.Node);
    public TreeOperation PendingOperation
    {
        get
        {
            var frame = frames.Peek();
            return !frame.Visited ? new(frame.Path, TreeOperationKind.Read) : !frame.ChildrenStarted ?
                new(frame.Path, TreeOperationKind.FirstChild) : new(frame.Path + "/" + frame.LastChildIndex, TreeOperationKind.NextSibling);
        }
    }

    public bool Step(Action<T> visit, Func<T, T?> firstChild, Func<T, T?> nextSibling)
    {
        if (Complete) return false;
        var frame = frames.Peek();
        if (!frame.Visited)
        {
            frame.Visited = true; Visited++;
            visit(frame.Node);
            return true;
        }
        var child = !frame.ChildrenStarted ? firstChild(frame.Node) :
            frame.LastChild is not null ? nextSibling(frame.LastChild) : null;
        frame.ChildrenStarted = true;
        if (child is null) frames.Pop();
        else { frame.LastChild = child; frame.LastChildIndex++; frames.Push(new(child, frame.Path + "/" + frame.LastChildIndex)); }
        return true;
    }
}
