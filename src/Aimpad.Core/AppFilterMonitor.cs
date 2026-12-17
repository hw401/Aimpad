namespace Aimpad.Core;

// Owned by the input thread. A game can enter or leave fullscreen on a
// different monitor without changing the foreground HWND.
public sealed class AppFilterMonitor(Func<nint, (AppFilterMode Mode, string? Name)> match, Func<string?> findFullscreen)
{
    private nint foreground = -1;
    private long nextCheck;
    public string? ForegroundName { get; private set; }
    public string? BlockingApp { get; private set; }
    public bool Paused => BlockingApp is not null;

    public void Invalidate() => foreground = -1;

    public void Poll(nint current, long now)
    {
        if (current == foreground && now < nextCheck) return;
        foreground = current;
        nextCheck = now + 120;
        var (mode, name) = match(current);
        ForegroundName = name;
        BlockingApp = mode == AppFilterMode.Pause ? name ?? L.Get("UnknownProcess") : findFullscreen();
    }
}
