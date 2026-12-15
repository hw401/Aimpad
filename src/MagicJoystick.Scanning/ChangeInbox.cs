namespace MagicJoystick.Scanning;

// Swap the entire batch under a short lock. A producer cannot keep the
// coordinator indefinitely in DrainChanges. Overflow requests reconciliation.
internal sealed class ChangeInbox
{
    internal sealed class Batch
    {
        internal readonly List<(nint Handle, UiChangeEvent Change)> Items = new();
        internal bool Overflow;
    }

    private readonly object gate = new();
    private Batch pending = new(), spare = new();
    internal long Overflows;

    internal void Enqueue(nint handle, UiChangeEvent change)
    {
        lock (gate)
        {
            if (pending.Overflow) return;
            if (pending.Items.Count == 2048)
            {
                pending.Overflow = true;
                Interlocked.Increment(ref Overflows);
                return;
            }
            pending.Items.Add((handle, change));
        }
    }

    internal Batch? Take()
    {
        lock (gate)
        {
            if (pending.Items.Count == 0) return null;
            spare.Items.Clear();
            spare.Overflow = false;
            (pending, spare) = (spare, pending);
            return spare;
        }
    }
}
