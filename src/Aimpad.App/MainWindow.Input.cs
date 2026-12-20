using Aimpad.Core;
using Aimpad.Scanning;
using Microsoft.UI.Xaml;

namespace Aimpad.App;

public sealed partial class MainWindow
{
    private AppFilterMode FilterMode(nint window, out string? name)
    {
        (name, var path) = window != 0 ? NativeWindows.TryGetProcessInfo(window) : (null, null);
        return AppFilterPolicy.Evaluate(name, path, filterSnapshot);
    }

    private string? FindFilteredFullscreen()
    {
        var filter = filterSnapshot;
        if (filter.DisabledApps.Count == 0 && filter.GameFolders.Count == 0 &&
            !filter.AutoDetectGameFolders) return null;
        string? blocked = null;
        NativeWindows.EnumWindows((window, parameter) =>
        {
            if (window != handle && Native.IsFullscreen(window) && FilterMode(window, out var name) == AppFilterMode.Pause)
                blocked = name ?? L.Get("UnknownProcess");
            return blocked is null;
        }, 0);
        return blocked;
    }

    private void PresentInput()
    {
        if (closed || runtime is null) return;
        var frame = runtime.ReadFrame();
        if (frame.Name is null) return;
        var now = clock.Elapsed.TotalMilliseconds;
        var dt = (now - lastTick) / 1000;
        lastTick = now;
        if (frame.Foreground != cachedFilterWindow)
        {
            cachedFilterWindow = frame.Foreground;
            UpdateInputAccess(frame.Foreground, frame.Process);
        }
        if (frame.ResetVersion != resetVersion)
        {
            resetVersion = frame.ResetVersion;
            tutorial?.Pause();
        }
        wheelOverlay?.Update(frame.Wheel, frame.Foreground, frame.EditorBounds, frame.DualSense, Root.ActualTheme == ElementTheme.Dark);
        if (frame.WheelTutorialCompleted && !settings.WheelTutorialCompleted)
        {
            settings.WheelTutorialCompleted = true;
            SaveSettings();
        }
        if (tutorial is not null && !smokeTest && frame.Practicing)
        {
            tutorial.Tick(frame.Connected ? frame.State : default, now, dt);
            return;
        }
        if (frame.Connected && !frame.Paused && !smokeTest && taskManagerRestricted && !accessNotified) NotifyInputAccess();
        snapRing?.Update(frame.Visual, frame.Scale);
        if (now - lastUi < 150) return;
        lastUi = now;
        var name = frame.Name;
        filterMessage = frame.BlockingApp is { } app ? L.Format("FilterStatusActive", app) :
            frame.DesktopActive ? L.Get("DesktopInputActive") : null;
        var action = frame.Paused ? L.Get("ActionPaused") : frame.Connected ? frame.Action : L.Get("ActionWaiting");
        var scan = frame.Paused ? L.Get("ScanPaused") : scanner.Snapshot.Status;
        var warning = accessWarning ?? startupError ?? frame.Error ?? saveWarning ?? (startupWarnings.Count > 0 ? string.Join(" ", startupWarnings) : null);
        if (name != lastStatus.Controller) ControllerStatus.Text = name;
        if (action != lastStatus.Action) ActionStatus.Text = action;
        if (scan != lastStatus.Scan) ScanStatus.Text = scan;
        if (filterMessage != lastStatus.Filter)
        {
            UpdateSnapStatus();
            FilterStatus.Visibility = filterMessage is null ? Visibility.Collapsed : Visibility.Visible;
            if (filterMessage is not null) FilterStatus.Text = filterMessage;
        }
        if (warning != lastStatus.Warning)
        {
            WarningBar.Message = warning ?? "";
            WarningBar.IsOpen = !string.IsNullOrEmpty(warning);
            WarningBar.Visibility = WarningBar.IsOpen ? Visibility.Visible : Visibility.Collapsed;
        }
        lastStatus = (name, action, scan, filterMessage, warning);
    }
}
