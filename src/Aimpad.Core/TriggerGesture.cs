namespace Aimpad.Core;

public enum TriggerEvent { None, LeftClick, RightClick, DragStarted, DragEnded }

public sealed class TriggerGesture
{
    private bool down, fired, dragging;
    private double started;
    public bool IsDragging => dragging;

    public TriggerEvent Update(double pressure, double nowMs, double longPressMs, bool startDrag = false)
    {
        if (!down && pressure >= ControllerState.PressThreshold) { down = true; fired = false; dragging = false; started = nowMs; }
        if (!down) return TriggerEvent.None;

        if (dragging)
        {
            if (pressure <= ControllerState.ReleaseThreshold)
            {
                down = false;
                dragging = false;
                return TriggerEvent.DragEnded;
            }
            return TriggerEvent.None;
        }

        if (!fired && startDrag && pressure >= ControllerState.PressThreshold)
        {
            dragging = true;
            fired = true;
            return TriggerEvent.DragStarted;
        }

        // Check duration before release, so a delayed polling tick cannot turn a long press into a left click.
        if (!fired && nowMs - started >= longPressMs)
        {
            fired = true;
            if (pressure <= ControllerState.ReleaseThreshold) down = false;
            return TriggerEvent.RightClick;
        }
        if (pressure <= ControllerState.ReleaseThreshold)
        {
            down = false;
            if (!fired) return TriggerEvent.LeftClick;
        }
        return TriggerEvent.None;
    }

    public void Reset() { down = false; fired = false; dragging = false; }
}
