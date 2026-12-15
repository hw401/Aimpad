using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MagicJoystick.App;

public sealed partial class MainWindow
{
    private Task? startupLoadTask;

    private void InitializeStartup()
    {
        if (!smokeTest) Root.Loaded += FirstRun;
        if (smokeTest)
        {
            StartupSwitch.IsOn = false;
            StartupSwitch.Toggled += StartupToggled;
            return;
        }
        if (PackageIdentity.IsPackaged)
        {
            StartupSwitch.IsEnabled = false;
            startupLoadTask = InitializePackagedStartupAsync();
            return;
        }
        try
        {
            StartupSwitch.IsOn = StartupRegistration.Load();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            startupError = "读取自启动设置失败，" + ex.Message;
            StartupSwitch.IsEnabled = false;
            return;
        }
        StartupSwitch.Toggled += StartupToggled;
    }

    private async Task InitializePackagedStartupAsync()
    {
        try
        {
            var enabled = await StartupRegistration.LoadPackagedAsync();
            if (closed) return;
            updatingStartup = true;
            try { StartupSwitch.IsOn = enabled; }
            finally { updatingStartup = false; }
            StartupSwitch.IsEnabled = true;
            StartupSwitch.Toggled += StartupToggled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or COMException)
        {
            if (closed) return;
            startupError = "读取自启动设置失败，" + ex.Message;
            StartupSwitch.IsEnabled = false;
        }
    }

    private void FirstRun(object sender, RoutedEventArgs args)
    {
        Root.Loaded -= FirstRun;
        if (!settings.TutorialCompleted) ShowTutorial();
        else AskAboutStartup();
    }

    private void PracticeClick(object sender, RoutedEventArgs args) => ShowTutorial();

    private void ShowTutorial()
    {
        if (tutorial is not null) return;
        runtime?.SetLesson(true);
        snapRing?.Hide();
        Navigation.Visibility = Visibility.Collapsed;
        tutorial = new TutorialView();
        tutorial.Finished += FinishTutorial;
        Grid.SetRow(tutorial, 1);
        Root.Children.Add(tutorial);
    }

    private void FinishTutorial()
    {
        if (tutorial is null) return;
        tutorial.Finished -= FinishTutorial;
        Root.Children.Remove(tutorial);
        tutorial = null;
        runtime?.SetLesson(false);
        snapRing?.Hide();
        Navigation.Visibility = Visibility.Visible;
        if (smokeTest || settings.TutorialCompleted) return;
        settings.TutorialCompleted = true;
        SaveSettings();
        // Let Esc or the final controller press finish before opening a dialog.
        DispatcherQueue.TryEnqueue(AskAboutStartup);
    }

    private ContentDialog StartupDialog() => new()
    {
        XamlRoot = Root.XamlRoot,
        Title = "登录 Windows 时自动启动 MagicJoystick？",
        Content = "开启后，MagicJoystick 将在系统托盘中运行。稍后也可以在“应用设置”中更改。",
        PrimaryButtonText = "开启自启动",
        CloseButtonText = "暂不开启",
        DefaultButton = ContentDialogButton.Close
    };

    private async void AskAboutStartup()
    {
        if (startupLoadTask is not null) await startupLoadTask;
        if (closed || exitRequested || settings.StartupPrompted || !StartupSwitch.IsEnabled || StartupSwitch.IsOn) return;
        var choice = await StartupDialog().ShowAsync();
        if (closed || exitRequested) return;
        if (choice == ContentDialogResult.Primary) StartupSwitch.IsOn = true;
        settings.StartupPrompted = true;
        SaveSettings();
    }

    private async void StartupToggled(object sender, RoutedEventArgs args)
    {
        if (updatingStartup) return;
        var desired = StartupSwitch.IsOn;
        try
        {
            if (!smokeTest)
            {
                if (PackageIdentity.IsPackaged)
                {
                    StartupSwitch.IsEnabled = false;
                    try { await StartupRegistration.SetPackagedAsync(desired); }
                    finally { if (!closed) StartupSwitch.IsEnabled = true; }
                }
                else StartupRegistration.Set(desired);
            }
            startupError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or COMException)
        {
            if (closed) return;
            startupError = "更改自启动设置失败，" + ex.Message;
            updatingStartup = true;
            try { StartupSwitch.IsOn = !desired; }
            finally { updatingStartup = false; }
        }
    }
}
