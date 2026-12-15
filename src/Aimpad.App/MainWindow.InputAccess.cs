using System;
using System.ComponentModel;
using Aimpad.Core;
using Microsoft.UI.Xaml;
using Forms = System.Windows.Forms;

namespace Aimpad.App;

public sealed partial class MainWindow
{
    private bool taskManagerRestricted, accessNotified, restarting;
    private string? accessWarning;

    private void InitializeInputAccess()
    {
        if (InputAccess.Elevated)
        {
            RestartAdmin.Visibility = Visibility.Collapsed;
            AccessDescription.Text = L.Get("AdminAccessElevatedDesc");
        }
        else if (!smokeTest)
        {
            trayAdminItem = new Forms.ToolStripMenuItem(L.Get("TrayRestartAdmin"), null,
                (_, _) => DispatcherQueue.TryEnqueue(RestartAsAdmin));
            trayMenu.Items.Add(trayAdminItem);
        }
        else RestartAdmin.IsEnabled = false;
    }

    private void UpdateInputAccess(nint foreground, string? processName)
    {
        var elevated = !InputAccess.Elevated && AppFilterPolicy.IsTaskManager(processName)
            ? InputAccess.IsWindowElevated(foreground) : false;
        taskManagerRestricted = elevated != false;
        accessWarning = elevated switch
        {
            true => L.Get("TaskManagerElevatedWarning"),
            null => L.Get("TaskManagerUnknownWarning"),
            false => null
        };
    }

    private void NotifyInputAccess()
    {
        accessNotified = true;
        tray?.ShowBalloonTip(6000, L.Get("TaskManagerBalloonTitle"),
            L.Get("TaskManagerBalloonBody"), Forms.ToolTipIcon.Info);
    }

    private void RestartAdminClick(object sender, RoutedEventArgs args) => RestartAsAdmin();

    private void RestartAsAdmin()
    {
        if (smokeTest || closed || restarting || InputAccess.Elevated) return;
        restarting = true;
        try
        {
            if (saveTimer.IsRunning || saveWarning is not null) SaveSettings();
            saveWarning = store.Flush();
            if (saveWarning is not null) { RestoreWindow(); return; }
            // Never elevate automatically on focus changes. Only the explicit
            // tray command or settings button may display the Windows UAC prompt.
            if (InputAccess.StartElevated()) ExitApplication();
            else accessWarning = L.Get("RestartAdminFailed");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { } // UAC cancelled, keep running.
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            accessWarning = L.Format("RestartAdminError", ex.Message);
        }
        finally { restarting = false; }
    }
}
