using System;
using System.ComponentModel;
using MagicJoystick.Core;
using Microsoft.UI.Xaml;
using Forms = System.Windows.Forms;

namespace MagicJoystick.App;

public sealed partial class MainWindow
{
    private bool taskManagerRestricted, accessNotified, restarting;
    private string? accessWarning;

    private void InitializeInputAccess()
    {
        if (InputAccess.Elevated)
        {
            RestartAdmin.Visibility = Visibility.Collapsed;
            AccessDescription.Text = "当前以管理员身份运行。退出程序后正常启动即可恢复普通权限。";
        }
        else if (!smokeTest)
        {
            trayMenu.Items.Add("以管理员身份重启（仅本次）", null,
                (_, _) => DispatcherQueue.TryEnqueue(RestartAsAdmin));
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
            true => "任务管理器的权限更高，Windows 会限制输入。请在应用设置中选择“以管理员身份重启”。",
            null => "无法确认任务管理器的权限。如无法操作，可在应用设置中选择“以管理员身份重启”。",
            false => null
        };
    }

    private void NotifyInputAccess()
    {
        accessNotified = true;
        tray?.ShowBalloonTip(6000, "任务管理器可能限制手柄操作",
            "如无法操作，请用手柄打开控制台，在“应用设置”中选择“以管理员身份重启”。也可右键单击托盘图标。", Forms.ToolTipIcon.Info);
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
            else accessWarning = "无法以管理员身份重启，请手动重新打开程序。";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { } // UAC cancelled, keep running.
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            accessWarning = "无法以管理员身份重启，" + ex.Message;
        }
        finally { restarting = false; }
    }
}
