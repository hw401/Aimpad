namespace MagicJoystick.Core;

public enum TriggerEvent { None, LeftClick, RightClick, DragStarted, DragEnded }

public sealed class TriggerGesture
{
    private bool down, fired, dragging;
    private double started;
    public bool IsDragging => dragging;

    public bool? Update(double pressure, double nowMs, double longPressMs)
    {
        var ev = UpdateWithDrag(pressure, nowMs, longPressMs, false);
        return ev switch { TriggerEvent.LeftClick => false, TriggerEvent.RightClick => true, _ => null };
    }

    public TriggerEvent UpdateWithDrag(double pressure, double nowMs, double longPressMs, bool startDrag)
    {
        if (!down && pressure >= 0.25) { down = true; fired = false; dragging = false; started = nowMs; }
        if (!down) return TriggerEvent.None;

        if (dragging)
        {
            if (pressure <= 0.12)
            {
                down = false;
                dragging = false;
                return TriggerEvent.DragEnded;
            }
            return TriggerEvent.None;
        }

        if (!fired && startDrag && pressure >= 0.25)
        {
            dragging = true;
            fired = true;
            return TriggerEvent.DragStarted;
        }

        // Check duration before release, so a delayed polling tick cannot turn a long press into a left click.
        if (!fired && nowMs - started >= longPressMs)
        {
            fired = true;
            if (pressure <= 0.12) down = false;
            return TriggerEvent.RightClick;
        }
        if (pressure <= 0.12)
        {
            down = false;
            if (!fired) return TriggerEvent.LeftClick;
        }
        return TriggerEvent.None;
    }

    public void Reset() { down = false; fired = false; dragging = false; }
}
