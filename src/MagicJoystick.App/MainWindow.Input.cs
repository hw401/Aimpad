using MagicJoystick.Core;
using MagicJoystick.Scanning;
using Microsoft.UI.Xaml;

namespace MagicJoystick.App;

public sealed partial class MainWindow
{
    private bool IsFiltered(nint window, out string? name)
    {
        (name, var path) = window != 0 ? NativeWindows.TryGetProcessInfo(window) : (null, null);
        return AppFilterPolicy.IsSnapDisabled(name, path, filterSnapshot, detectedGameFolders);
    }

    private bool HasFilteredFullscreen()
    {
        var filter = filterSnapshot;
        if (!filter.FilterSteam && filter.DisabledApps.Count == 0 && filter.GameFolders.Count == 0 &&
            (!filter.AutoDetectGameFolders || detectedGameFolders.Length == 0)) return false;
        var blocked = false;
        NativeWindows.EnumWindows((window, parameter) =>
        {
            if (window != handle && Native.IsFullscreen(window) && IsFiltered(window, out _))
                blocked = true;
            return !blocked;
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
        if (tutorial is not null && !smokeTest && frame.Practicing)
        {
            tutorial.Tick(frame.Connected ? frame.State : default, now, dt);
            return;
        }
        if (frame.Connected && !smokeTest && taskManagerRestricted && !accessNotified) NotifyInputAccess();
        snapRing?.Update(frame.Visual, frame.Scale);
        if (now - lastUi < 150) return;
        lastUi = now;
        var name = frame.Name;
        filterMessage = frame.Filtered ? $"当前应用（{frame.Process ?? "未知"}）命中白名单，已禁用吸附和手柄唤起控制台" : null;
        var action = frame.Connected ? frame.Action : "等待连接 Xbox / DualSense 手柄";
        var scan = scanner.Snapshot.Status;
        var warning = accessWarning ?? startupError ?? frame.Error ?? saveWarning ?? (startupWarnings.Count > 0 ? string.Join(" ", startupWarnings) : null);
        if (name != lastStatus.Controller) ControllerStatus.Text = name;
        if (action != lastStatus.Action) ActionStatus.Text = action;
        if (scan != lastStatus.Scan) ScanStatus.Text = scan;
        if (filterMessage != lastStatus.Filter)
        {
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
